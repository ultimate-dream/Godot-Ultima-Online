// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Numerics;
using Uohd.Physics;

namespace GUO.Renderer.Uohd.Skeletal
{
    // These actions are private to the GLBs. Classic art keeps its own group and clock.
    // Action and Frame name the dominant clip. LaunchFrame is negative once airborne;
    // Weight is this whole pose over the ordinary (idle or walking) one.
    internal readonly record struct FlightPose(byte Action, float Frame, float GlideFrame, float BeatFrame,
        float Power, float Flare, float Roll, float Pitch, float LaunchFrame = -1, float Weight = 1,
        float Tuck = 1)
    {
        internal const byte Glide = 230, Launch = 231, Land = 232, Beat = 233;
        internal const int MaxLayers = 3;

        // Clips to blend in order, each over the result so far. The first has weight one.
        internal int Layers(Span<(byte Action, float Frame, float Weight)> layers)
        {
            int count = 0;
            if (Action == Land && Flare >= 1)
            {
                layers[count++] = (Land, Frame, 1);
                return count;
            }
            if (LaunchFrame >= 0)
            {
                layers[count++] = (Launch, LaunchFrame, 1);
            }
            else
            {
                layers[count++] = (Glide, GlideFrame, 1);
                if (Power > 0) layers[count++] = (Beat, BeatFrame, Power);
            }
            if (Action == Land && Flare > 0) layers[count++] = (Land, Frame, Flare);
            return count;
        }

        internal Matrix4x4 Attitude(float center, bool mirrored)
        {
            // Model space is +Z forward, +X left. Bank about the torso so the
            // feet can swing without making the entire body orbit the anchor.
            var pivot = new System.Numerics.Vector3(0, center, 0);
            return Matrix4x4.CreateRotationZ((mirrored ? -Roll : Roll) * MathF.PI / 180f, pivot)
                 * Matrix4x4.CreateRotationX(-Pitch * MathF.PI / 180f, pivot);
        }

        internal void Apply(Skeleton skeleton, Matrix4x4[] globals, bool mirrored)
        {
            // During a steep turn the inside wing carries less load. Raise
            // it relative to the torso, keeping the outside stroke intact.
            float bank = mirrored ? -Roll : Roll;
            bool right = bank > 0;
            bool small = skeleton.Index.ContainsKey("wingl");
            var tilt = Attitude(small ? 1.5f : 2.1f, mirrored);
            if (!small && Math.Abs(bank) > 15)
            {
                bool dragon = skeleton.Index.ContainsKey("Wing_Arm_L");
                string name = dragon ? (right ? "Wing_Arm_R" : "Wing_Arm_L")
                                     : (right ? "Bone_031" : "Bone_029");
                if (skeleton.Index.TryGetValue(name, out int shoulder))
                {
                    float unload = (Math.Abs(bank) - 15) * (dragon ? .87f : .55f);
                    var lift = Matrix4x4.CreateRotationZ((right ? -unload : unload) * MathF.PI / 180f,
                        globals[shoulder].Translation);
                    Span<bool> inside = skeleton.Names.Length <= 256 ? stackalloc bool[skeleton.Names.Length] : new bool[skeleton.Names.Length];
                    foreach (int i in skeleton.Order)
                    {
                        int parent = skeleton.Parent[i];
                        inside[i] = i == shoulder || parent >= 0 && inside[parent];
                        if (inside[i]) globals[i] *= lift;
                    }
                }
            }
            for (int i = 0; i < skeleton.Names.Length; i++) globals[i] *= tilt;
        }
    }

    internal struct CreatureFlightMotion
    {
        // The launch clip is authored over 500 ms. On contact the feet reach the ground
        // (land key 4) after the world position has settled, compress until key 10, then
        // cross-fade into the idle. Walking off cuts that short.
        internal const int LaunchMs = 500, TouchdownMs = 100, SettleStartMs = 450, SettledMs = 650;
        private const float FlareMs = 180, ExitMs = 150, KeysPerMs = .012f, ContactKey = 4, StandKey = 10;

        private uint _start, _received, _brake, _contact, _exit;
        private bool _active, _launch, _braking, _fold, _exiting;
        private float _phase, _power, _heading, _roll, _pitch, _flare, _contactFrame, _tuck;
        private FlightFrame _target;
        internal bool Perched { get; private set; }
        internal readonly bool Approaching => _active && _braking && !Perched;
        internal readonly bool Airborne(uint now) => _active && AirTime(now) > 0;

        private static float Ramp(uint elapsed, float duration) => Math.Min(1f, elapsed / duration);
        private static float Smooth(float t) => t * t * (3 - 2 * t);

        private readonly uint AirTime(uint now) =>
            (uint)Math.Max(0L, (long)unchecked(now - _start) - (_launch ? LaunchMs : 0));

        private readonly float Phase(uint now) =>
            (_phase + (AirTime(now) - AirTime(_received)) * FlightWire.WingKeysPerMs(_target.Speed)) % 10;

        private readonly float Power(uint now)
        {
            float delta = (AirTime(now) - AirTime(_received)) / 220f;
            return _target.Flapping ? Math.Min(1, _power + delta) : Math.Max(0, _power - delta);
        }

        private readonly float Flare(uint now)
        {
            float delta = unchecked(now - _received) / FlareMs;
            return _braking ? Math.Min(1, _flare + delta) : Math.Max(0, _flare - delta);
        }

        // Relax the limbs in a powered hover. Launch also reports speed zero,
        // but the launch clip is already bringing the legs up into the glide.
        private readonly float Tuck(uint now)
        {
            if (_braking || _fold) return _tuck;
            float delta = (AirTime(now) - AirTime(_received)) / 320f;
            return _target.Flapping && _target.Speed < FlightWire.MinimumGlideSpeed
                ? Math.Max(0, _tuck - delta) : Math.Min(1, _tuck + delta);
        }

        // Legs extend for the approach and hold at the contact key.
        private readonly float Approach(uint now) => Math.Min(ContactKey, unchecked(now - _brake) * KeysPerMs);

        private readonly float Angle(float from, float to, uint now) =>
            from + (to - from) * Ramp(unchecked(now - _received), FlightWire.TickMs);

        // Follow the short arc through north, on the same clock as the bank.
        // An early packet starts at the angle actually reached on screen.
        internal readonly float Heading(uint now) =>
            Angle(_heading, _heading + MathF.IEEERemainder(_target.Heading - _heading, 360f), now);

        internal void Receive(FlightFrame frame, uint now, bool perched = false)
        {
            if (Perched)
            {
                if (perched) return;
                // The feet are planted. Play a fresh crouch and push-off.
                this = default;
            }
            if (!_active)
            {
                // A landing is reported twice. Repeats must not restart or erase it.
                if (!frame.Active) return;
                this = default;
                _start = _received = now;
                _launch = frame.Flapping && frame.Speed == 0;
                _heading = frame.Heading;
                _roll = frame.Roll;
                _pitch = frame.Pitch;
                _power = frame.Flapping && !_launch ? 1 : 0;
                _tuck = 1;
            }
            else
            {
                float flare = Flare(now);
                _phase = Phase(now);
                _power = Power(now);
                _tuck = Tuck(now);
                _heading = MathF.IEEERemainder(Heading(now), 360f);
                _roll = Angle(_roll, _target.Roll, now);
                _pitch = Angle(_pitch, _target.Pitch, now);
                _flare = flare;
            }

            if (!frame.Active || perched)
            {
                Perched = perched;
                _fold = true;
                _contact = now;
                _contactFrame = _flare > 0 || _braking ? Approach(now) : 0;
            }
            // Flapping or gaining speed abandons an approach (a blocked path, or a
            // landing that did not happen). A steep climb slows below level cruise, so
            // only the landing brake can cross the minimum glide speed or take a full step.
            else if (frame.Flapping || frame.Speed > _target.Speed)
            {
                _braking = false;
            }
            else if (!_braking && (_target.Speed - frame.Speed >= FlightWire.BrakeStep ||
                frame.Speed < FlightWire.MinimumGlideSpeed && (frame.Speed < _target.Speed || frame.Speed == 0)))
            {
                if (_flare <= 0) _brake = now;
                _braking = true;
            }
            _active = frame.Active;
            _received = now;
            _target = frame;
        }

        // Movement after touchdown takes over from the compression.
        internal void Interrupt(uint now)
        {
            if (!_fold || _exiting) return;
            _exiting = true;
            _exit = now;
        }

        internal readonly FlightPose Sample(uint now)
        {
            uint contact = unchecked(now - _contact);
            if (!_active && (!_fold || contact >= SettledMs)) return default;
            uint elapsed = unchecked(now - _start);
            float rise = _launch ? Ramp(elapsed, LaunchMs) : 1;
            float launch = _launch && elapsed < LaunchMs ? elapsed * KeysPerMs : -1;
            float glide = AirTime(now) % 3000 * KeysPerMs;
            float beat = Phase(now), power = Power(now), flare, frame, weight = 1;
            if (_fold)
            {
                float touch = Smooth(Ramp(contact, TouchdownMs));
                float from = Smooth(_flare);
                flare = from + (1 - from) * touch;
                frame = contact < TouchdownMs ? _contactFrame + (ContactKey - _contactFrame) * touch
                    : Math.Min(StandKey, ContactKey + (contact - TouchdownMs) * KeysPerMs);
                if (!Perched && contact > SettleStartMs)
                    weight = 1 - Smooth(Ramp(contact - SettleStartMs, SettledMs - SettleStartMs));
                if (_exiting) weight *= 1 - Smooth(Ramp(unchecked(now - _exit), ExitMs));
                if (weight <= 0) return default;
            }
            else
            {
                flare = Smooth(Flare(now));
                frame = Approach(now);
            }
            float level = (1 - flare) * rise * weight;
            float roll = Angle(_roll, _target.Roll, now) * level;
            float pitch = Angle(_pitch, _target.Pitch, now) * level;
            float tuck = Smooth(Tuck(now));
            if (_fold || _braking || flare > 0)
                return new(FlightPose.Land, frame, glide, beat, power, flare, roll, pitch, launch, weight, tuck);
            if (launch >= 0) return new(FlightPose.Launch, launch, 0, 0, 0, 0, roll, pitch, launch);
            return power > .5f
                ? new(FlightPose.Beat, beat, glide, beat, power, 0, roll, pitch, Tuck: tuck)
                : new(FlightPose.Glide, glide, glide, beat, power, 0, roll, pitch, Tuck: tuck);
        }
    }
}
