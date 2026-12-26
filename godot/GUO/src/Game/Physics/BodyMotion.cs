// SPDX-License-Identifier: BSD-2-Clause
using System;
using NVector3 = System.Numerics.Vector3;
using NQuaternion = System.Numerics.Quaternion;
using Uohd.Physics;

namespace GUO.Game.Physics
{
    // How a moving body turns on screen. The shared simulation only knows a body's yaw, so its
    // tumbling is a client-side effect: it spins freely in the air, rolls with its travel on the
    // ground, and tips back upright as it stops (items rest upright; a lump of coal stays as it rolled).
    internal struct BodyMotion
    {
        private const float Tick = SpherePhysics.TickMs / 1000f;
        private const float MinAirSpin = 2.5f, MaxSpin = 11f; // radians per second
        // On the ground, a body due to stop within this time starts to tip upright.
        private const float SettleSeconds = .35f;

        internal NQuaternion Tumble;
        // The same turning as one angle, for items drawn as sprites.
        internal float Angle;
        private NVector3 _axis;
        private float _spin, _angleSpin;
        private bool _anyWayUp;

        internal readonly bool Settled => _anyWayUp ? _spin == 0 : Tumble == NQuaternion.Identity && Angle == 0;

        internal static BodyMotion Start(uint serial, in BodyState state)
        {
            var motion = new BodyMotion { Tumble = NQuaternion.Identity };
            if (state.Asleep) return motion;
            // Dropped straight down: each item falls over its own way.
            float heading = serial * 2.399963f;
            motion.Turn(state, new System.Numerics.Vector2(MathF.Cos(heading), MathF.Sin(heading)));
            motion._spin = Math.Max(motion._spin, MinAirSpin);
            if (motion._angleSpin == 0) motion._angleSpin = (serial & 1) == 0 ? motion._spin : -motion._spin;
            // A little off the axis, so a box shows all its sides.
            motion._axis = NVector3.Normalize(motion._axis + NVector3.UnitZ * ((serial & 2) == 0 ? .3f : -.3f));
            return motion;
        }

        // A body without an upright, from however it lies.
        internal static BodyMotion Start(uint serial, in BodyState state, NQuaternion pose)
        {
            var motion = Start(serial, state);
            motion.Tumble = pose;
            motion._anyWayUp = true;
            return motion;
        }

        // Set moving again, from however it lies.
        internal static BodyMotion Kick(in BodyMotion from, uint serial, in BodyState state)
        {
            var motion = Start(serial, state);
            motion.Tumble = from.Tumble;
            motion.Angle = from.Angle;
            motion._anyWayUp = from._anyWayUp;
            return motion;
        }

        private static System.Numerics.Vector2 Velocity(in BodyState s) => new System.Numerics.Vector2(s.VX, s.VY) / SpherePhysics.One / Tick;

        // The distance a body travels in one radian of rolling.
        internal static float RollRadius(BodyShape shape)
        {
            if (shape < BodyShape.GiftCube) return .22f;
            SpherePhysics.GiftDimensions(shape, out long length, out long width, out long height);
            return (length + width + height) / 6f / SpherePhysics.One;
        }

        // Rolling along the velocity, or a slow turn along `idle` without one.
        private void Turn(in BodyState state, System.Numerics.Vector2 idle)
        {
            var velocity = Velocity(state);
            float speed = velocity.Length();
            var along = speed > .05f ? velocity / speed : idle;
            _axis = new NVector3(-along.Y, along.X, 0);
            _spin = Math.Min(MaxSpin, speed / RollRadius(state.Shape));
            // Across the screen, x - y grows to the right.
            float across = along.X - along.Y;
            _angleSpin = MathF.Abs(across) < .05f ? 0 : MathF.Sign(across) * _spin;
        }

        internal void Step(in BodyState state)
        {
            if (state.Grounded || state.Asleep)
            {
                float speed = Velocity(state).Length();
                float friction = (state.Shape >= BodyShape.GiftCube ? SpherePhysics.SlideFriction : SpherePhysics.RollFriction)
                    / (float)SpherePhysics.One / Tick / Tick;
                if (state.Asleep || !_anyWayUp && speed < friction * SettleSeconds)
                {
                    Settle();
                    return;
                }
                Turn(state, System.Numerics.Vector2.UnitX);
            }
            Tumble = NQuaternion.Normalize(NQuaternion.CreateFromAxisAngle(_axis, _spin * Tick) * Tumble);
            Angle = MathF.IEEERemainder(Angle + _angleSpin * Tick, MathF.Tau);
        }

        private void Settle()
        {
            _spin = _angleSpin = 0;
            if (_anyWayUp) return;
            if (Tumble.W < 0) Tumble = -Tumble;
            float left = 2 * MathF.Acos(Math.Min(1, Tumble.W));
            float step = Math.Max(left * .35f, .12f);
            Tumble = left <= step ? NQuaternion.Identity : NQuaternion.Slerp(Tumble, NQuaternion.Identity, step / left);
            step = Math.Max(MathF.Abs(Angle) * .35f, .12f);
            Angle = MathF.Abs(Angle) <= step ? 0 : Angle - MathF.Sign(Angle) * step;
        }

        internal static BodyMotion Between(in BodyMotion from, in BodyMotion to, float t) => new()
        {
            Tumble = NQuaternion.Slerp(from.Tumble, to.Tumble, t),
            Angle = from.Angle + MathF.IEEERemainder(to.Angle - from.Angle, MathF.Tau) * t
        };
    }
}
