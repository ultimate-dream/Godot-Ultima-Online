// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using GUO.Game.GameObjects;
using NVector3 = System.Numerics.Vector3;
using Uohd.Physics;

namespace GUO.Game.Physics
{
    // Items moving under the shared body physics (0xFE). The same fixed-tick simulation the server
    // runs carries each item between snapshots; a snapshot replaces the local state, and the
    // difference on screen fades out. A body that has come to rest upright becomes a plain item.
    internal sealed class BodySimulation
    {
        private const float ErrorDecayMs = 120f, SnapDistanceTiles = 2f;
        // 0xFE may arrive just before its item does.
        private const uint MissingItemMs = 1000;
        // With this many moving, the server knocks nothing more into motion.
        internal const int MaxMoving = 256;
        // A knock predicted here is undone if the server hasn't confirmed it by then.
        internal const uint UnconfirmedMs = 1000;
        // Resting gifts and coal within this many tiles of a moving body can be knocked, as on the server.
        private const int CollisionRange = 2;

        private sealed class Body
        {
            public uint Serial;
            public BodyState State, Previous;
            public BodyMotion Motion, PreviousMotion;
            public NVector3 Error; // tiles, still to fade out after a correction
            public uint Seen;
            public bool Frozen;
            public BodyState? Unconfirmed; // where it lay before a knock only predicted here
            public uint Knocked;
            public BodyState Rest; // a resting one's state, before the step
            public bool Resting; // only a neighbour of a moving one, not simulated itself
        }

        private readonly World _world;
        private readonly ISphereTerrain _terrain;
        private readonly List<Body> _bodies = new(); // in serial order, as the server steps them
        private readonly List<Body> _stepped = new();
        private BodyState[] _states = new BodyState[16];
        private bool[] _notify = new bool[16];
        private uint _lastTicks;
        private float _accumulator;

        public BodySimulation(World world, ISphereTerrain terrain = null)
        {
            _world = world;
            _terrain = terrain;
        }

        // Building the terrain reads the shape data, which a session without bodies never needs.
        private ISphereTerrain _loaded;
        private ISphereTerrain Terrain => _loaded ??= _terrain ?? new ClientSphereTerrain(_world, bodies: true);

        internal int Count => _bodies.Count;

        internal static NVector3 ToTiles(in BodyState s) => new NVector3(s.X, s.Y, s.Z) / SpherePhysics.One;

        internal bool TryGetState(uint serial, out BodyState state)
        {
            var body = _bodies.Find(b => b.Serial == serial);
            state = body?.State ?? default;
            return body != null;
        }

        public void Receive(uint serial, in BodyState state)
        {
            if (!SerialHelper.IsItem(serial)) return;
            var body = _bodies.Find(b => b.Serial == serial);
            if (body == null)
            {
                // An item already at rest needs no simulation, only its exact place.
                if (state.Asleep)
                {
                    if (_world.Items.TryGetValue(serial, out var resting) && resting.OnGround && !resting.IsMulti)
                        resting.EndMotion(ToTiles(state), Yaw(state));
                    return;
                }
                body = new Body
                {
                    Serial = serial,
                    Motion = _world.Items.TryGetValue(serial, out var item) && item.IsCoal
                        ? BodyMotion.Start(serial, state, item.BodyRotation) : BodyMotion.Start(serial, state)
                };
                body.PreviousMotion = body.Motion;
                int at = _bodies.FindIndex(b => b.Serial > serial);
                _bodies.Insert(at < 0 ? _bodies.Count : at, body);
            }
            else
            {
                body.Error = Position(body) - ToTiles(state);
                if (body.Error.Length() > SnapDistanceTiles) body.Error = NVector3.Zero;
                // Kicked again after it had settled.
                if (body.State.Asleep && !state.Asleep) body.Motion = BodyMotion.Kick(body.Motion, serial, state);
            }
            body.State = body.Previous = state;
            body.Unconfirmed = null;
            body.Seen = Time.Ticks;
        }

        // A fixed moment of a fall, for the offline screenshot harness.
        internal BodyState Preview(uint serial, BodyState state, int ticks)
        {
            Remove(serial);
            Receive(serial, state);
            var body = _bodies.Find(b => b.Serial == serial);
            if (body == null) return state;
            body.Frozen = true;
            for (int i = 0; i < ticks; i++)
            {
                SpherePhysics.Step(ref body.State, Terrain);
                body.Motion.Step(body.State);
            }
            body.Previous = body.State;
            body.PreviousMotion = body.Motion;
            return body.State;
        }

        public void Update()
        {
            uint elapsed = _lastTicks == 0 ? 0 : Math.Min(Time.Ticks - _lastTicks, 250u);
            _lastTicks = Time.Ticks;
            if (_bodies.Count == 0)
            {
                _accumulator = 0;
                return;
            }

            _bodies.RemoveAll(Gone);
            _bodies.RemoveAll(Undo);
            _accumulator += elapsed;
            while (_accumulator >= SpherePhysics.TickMs)
            {
                _accumulator -= SpherePhysics.TickMs;
                Step();
            }

            float decay = MathF.Exp(-elapsed / ErrorDecayMs);
            for (int i = _bodies.Count - 1; i >= 0; i--)
            {
                var body = _bodies[i];
                body.Error *= decay;
                if (!_world.Items.TryGetValue(body.Serial, out var item)) continue;
                if (!body.Frozen && body.State.Asleep && body.Motion.Settled && body.PreviousMotion.Settled
                    && body.Error.LengthSquared() < 1e-4f && body.Unconfirmed == null)
                {
                    item.EndMotion(ToTiles(body.State), Yaw(body.State));
                    _bodies.RemoveAt(i);
                    continue;
                }
                float t = _accumulator / SpherePhysics.TickMs;
                item.Move(Position(body), Yaw(body, t), BodyMotion.Between(body.PreviousMotion, body.Motion, t));
            }
        }

        private void Step()
        {
            // Every moving body and the resting gifts and coal near it, in serial order, as the server does.
            _stepped.Clear();
            foreach (var body in _bodies)
                if (!body.Frozen) _stepped.Add(body);
            for (int i = 0, moving = _stepped.Count; i < moving; i++)
                if (!_stepped[i].State.Asleep) GatherResting(_stepped[i].State);
            _stepped.Sort(static (a, b) => a.Serial.CompareTo(b.Serial));
            int count = _stepped.Count;
            if (_states.Length < count)
            {
                _states = new BodyState[count * 2];
                _notify = new bool[count * 2];
            }
            for (int i = 0; i < count; i++) _states[i] = _stepped[i].State;
            SpherePhysics.StepWorld(_states, count, Terrain, _notify);
            for (int i = 0; i < count; i++)
            {
                var body = _stepped[i];
                if (body.Resting)
                {
                    if (!_states[i].Asleep) Knock(body.Serial, body.Rest, _states[i]);
                    continue;
                }
                body.Previous = body.State;
                body.PreviousMotion = body.Motion;
                body.State = _states[i];
                body.Motion.Step(body.State);
            }
        }

        private void GatherResting(in BodyState near)
        {
            var map = _world.Map;
            if (map == null) return;
            int x = SpherePhysics.TileOf(near.X), y = SpherePhysics.TileOf(near.Y);
            for (int ty = Math.Max(0, y - CollisionRange); ty <= y + CollisionRange; ty++)
            for (int tx = Math.Max(0, x - CollisionRange); tx <= x + CollisionRange; tx++)
            for (var obj = map.GetTile(tx, ty, false); obj != null; obj = obj.TNext)
            {
                if (obj is not Item { InMotion: false, CanBeKnocked: true, MeshShape: { } shape } item) continue;
                uint serial = item.Serial;
                if (!_stepped.Exists(b => b.Serial == serial))
                {
                    var rest = RestState(item, shape);
                    _stepped.Add(new Body { Serial = serial, State = rest, Rest = rest, Resting = true });
                }
            }
        }

        private BodyState RestState(Item item, BodyShape shape) => SpherePhysics.Rest(Terrain, shape,
            SpherePhysics.FromTile(item.X, item.SubX), SpherePhysics.FromTile(item.Y, item.SubY), SpherePhysics.ZToQ(item.Z),
            (int)MathF.Round((item.RestYaw ?? 0) / YawUnit));

        // Predicted locally; the server's snapshot follows, unless it knows better.
        internal void Knock(uint serial, in BodyState rest, in BodyState state)
        {
            if (_bodies.Count >= MaxMoving) return;
            Receive(serial, state);
            var body = _bodies.Find(b => b.Serial == serial);
            if (body == null) return;
            body.Unconfirmed = rest;
            body.Knocked = Time.Ticks;
        }

        // Back to where the server still has it.
        private bool Undo(Body body)
        {
            if (body.Unconfirmed is not { } rest || Time.Ticks - body.Knocked < UnconfirmedMs) return false;
            if (_world.Items.TryGetValue(body.Serial, out var item)) item.EndMotion(ToTiles(rest), Yaw(rest));
            return true;
        }

        /// <summary>Predicts the kick of the local player's step, as the server will apply it.</summary>
        public void OnLocalStep(int x, int y, sbyte z, sbyte subX, sbyte subY, byte fineFacing, bool running)
        {
            // A flyer would kick what it has just let go of.
            if (_world.Player.IsDead || _world.Player.Flight.Active) return;
            SpherePhysics.MobilePosition(x, y, subX, subY, z, out long mx, out long my, out long mz);
            int yaw = SpherePhysics.YawOfFineFacing(fineFacing);
            _stepped.Clear();
            foreach (var body in _bodies)
                if (!body.Frozen && _world.Items.TryGetValue(body.Serial, out var item) && item.CanBeKnocked)
                    _stepped.Add(body);
            GatherResting(new BodyState { X = mx, Y = my });
            foreach (var body in _stepped)
            {
                if (!SpherePhysics.TryKick(ref body.State, mx, my, mz, SpherePhysics.Cos(yaw), SpherePhysics.Sin(yaw), running)) continue;
                if (body.Resting) Knock(body.Serial, body.Rest, body.State);
                else body.Motion = BodyMotion.Kick(body.Motion, body.Serial, body.State);
            }
        }

        private bool Gone(Body body)
        {
            if (!_world.Items.TryGetValue(body.Serial, out var item) || item.IsDestroyed)
                return Time.Ticks - body.Seen > MissingItemMs;
            body.Seen = Time.Ticks;
            // Picked up, or put in a container.
            if (item.OnGround && !item.IsMulti) return false;
            item.StopMotion();
            return true;
        }

        private NVector3 Position(Body body) =>
            NVector3.Lerp(ToTiles(body.Previous), ToTiles(body.State), _accumulator / SpherePhysics.TickMs) + body.Error;

        private const float YawUnit = MathF.PI * 2 / SpherePhysics.Turn;

        // Only a gift has a front; the server spins it as it slides.
        private static float Yaw(in BodyState state) => state.Shape >= BodyShape.GiftCube ? state.Yaw * YawUnit : 0;

        private static float Yaw(Body body, float t) =>
            Yaw(body.Previous) + MathF.IEEERemainder(Yaw(body.State) - Yaw(body.Previous), MathF.Tau) * t;

        internal void Remove(uint serial)
        {
            _bodies.RemoveAll(b => b.Serial == serial);
            if (_world.Items.TryGetValue(serial, out var item)) item.StopMotion();
        }

        public void Clear()
        {
            foreach (var body in _bodies)
                if (_world.Items.TryGetValue(body.Serial, out var item)) item.StopMotion();
            _bodies.Clear();
            _lastTicks = 0;
            _accumulator = 0;
        }
    }
}
