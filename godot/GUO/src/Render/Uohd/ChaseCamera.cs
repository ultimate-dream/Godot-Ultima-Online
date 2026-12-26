// SPDX-License-Identifier: BSD-2-Clause
using System;
using Godot;

namespace GUO.Renderer.Uohd
{
    internal enum ChaseMode { None, Helm, Flight }

    // A temporary view. The saved lens and orbit survive interrupted returns and
    // direct transfers between activities. The profile never holds the temporary mode.
    internal sealed class ChaseCamera
    {
        internal readonly record struct View(float Yaw, float Pitch, float Zoom, float Fov, bool Perspective, bool Free, Vector3? Target);
        internal readonly record struct Subject(ChaseMode Mode, float Heading, Vector3 Centre,
            float Speed = 0, float Pitch = 0, float Bank = 0, bool Large = false);

        internal View Saved { get; private set; }
        internal View Current { get; private set; }
        internal Vector3 Focus { get; private set; }
        internal float Roll { get; private set; }
        internal float PerspectiveWeight => Saved.Perspective ? 1 : Blend;
        internal bool Active => _mode != ChaseMode.None || _progress > 0;
        internal float Blend => _progress * _progress * (3 - 2 * _progress);
        internal bool FlightView { get; private set; }
        private ChaseMode _mode;
        private float _progress, _yaw, _pitch, _yawRate, _pitchRate, _fov, _roll, _zoom, _zoomFactor, _orbit;
        private float _arc, _blendRate;
        private Vector3 _focus;

        // Exact critically damped step. Keep angular velocity across north and
        // when a player reverses the rudder before the previous turn has settled.
        private static float Spring(float value, float target, ref float velocity, float dt, float rate)
        {
            float error = value - target;
            float decay = MathF.Exp(-rate * dt);
            float change = (velocity + rate * error) * dt;
            velocity = (velocity - rate * change) * decay;
            return target + (error + change) * decay;
        }

        private static float Arc(float from, float to) => MathF.IEEERemainder(to - from, 360);
        private static float Wrap(float yaw) => (yaw % 360 + 360) % 360;
        // Heading is clockwise from north. A northbound subject needs a southern eye.
        private static float ChaseYaw(Subject subject) => subject.Heading + 90;

        private float BlendRate(float yaw, Subject subject)
        {
            bool returning = subject.Mode == ChaseMode.None;
            float rate = returning ? -2.2f : 2.6f;
            if ((returning ? _mode : subject.Mode) != ChaseMode.Flight) return rate;

            // Keep the original lens transition and allow another half second
            // for a half turn. An interrupted blend only owes the remaining
            // fraction of the lens transition, plus the actual pan from here.
            float remaining = returning ? _progress : 1 - _progress;
            if (remaining <= 0) return rate;
            float target = returning ? Saved.Yaw : ChaseYaw(subject);
            float lensSeconds = remaining / MathF.Abs(rate);
            float panSeconds = MathF.Abs(Arc(yaw, target)) / 360f;
            return MathF.CopySign(remaining / (lensSeconds + panSeconds), rate);
        }

        internal View Step(View view, Subject subject, Vector3 home, float homePitch, float homeZoom,
            float seconds, bool orbiting = false)
        {
            if (!Active)
            {
                if (subject.Mode == ChaseMode.None) return view;
                Saved = Current = view;
                _yaw = view.Yaw;
                _pitch = homePitch;
                _focus = home;
                _fov = view.Fov;
                _zoom = homeZoom;
                _zoomFactor = 1;
                _arc = _roll = _yawRate = _pitchRate = _orbit = 0;
            }

            float dt = Math.Clamp(seconds, 0, .1f);
            if (subject.Mode != _mode)
            {
                // Measure once so steering during a transition cannot retime it.
                _blendRate = BlendRate(view.Yaw, subject);
                if (subject.Mode != ChaseMode.None)
                {
                    FlightView = subject.Mode == ChaseMode.Flight;
                    _orbit = 0;
                    _zoomFactor = 1;
                }
            }
            _mode = subject.Mode;
            _progress = Math.Clamp(_progress + dt * _blendRate, 0, 1);
            if (!Active) return Current = Saved;

            if (_mode != ChaseMode.None)
            {
                bool flight = _mode == ChaseMode.Flight;
                float rush = flight ? Math.Clamp((subject.Speed - 40) / 58, 0, 1) : 0;
                float previousYaw = _yaw;
                float yawDelta = Arc(Current.Yaw, view.Yaw), pitchDelta = view.Pitch - Current.Pitch;
                if (orbiting || yawDelta != 0 || pitchDelta != 0)
                {
                    _yaw = Wrap(_yaw + yawDelta);
                    _pitch = Math.Clamp(_pitch + pitchDelta, -65, 85);
                    _yawRate = _pitchRate = 0;
                    _orbit = 1.5f;
                }
                else if (subject.Speed > 0) _orbit = Math.Max(0, _orbit - dt);
                if (view.Zoom != Current.Zoom)
                    _zoomFactor = Math.Clamp(_zoomFactor * view.Zoom / Current.Zoom, .4f, 2.5f);

                if (_orbit <= 0)
                {
                    float yaw = _yaw + Arc(_yaw, ChaseYaw(subject));
                    _yaw = Wrap(Spring(_yaw, yaw, ref _yawRate, dt, flight ? 19 : 16));
                    float pitch = flight ? Math.Clamp(17 - subject.Pitch * .38f, 5, 45) : 19;
                    _pitch = Spring(_pitch, pitch, ref _pitchRate, dt, 13);
                }
                // Unwrap during entry. Crossing the direction opposite the
                // original view mid-blend must not switch the path by 360°.
                _arc += Arc(previousYaw, _yaw);
                if (_progress >= 1) _arc = Arc(Saved.Yaw, _yaw);
                float ease = 1 - MathF.Exp(-10 * dt);
                _roll += ((flight ? subject.Bank * .12f : 0) - _roll) * ease;
                _fov += (48 + 7 * rush - _fov) * ease;
                // At fixed zoom a wider FOV would pull the eye closer, exactly
                // cancelling the effect of speed at the subject's depth.
                float zoom = flight ? (subject.Large ? 1.7f : 2.05f) / (1 + .14f * rush) : 1.34f;
                _zoom += (zoom * _zoomFactor - _zoom) * ease;
                _focus = _focus.DistanceSquaredTo(subject.Centre) > 24 * 24
                    ? subject.Centre : _focus.Lerp(subject.Centre, 1 - MathF.Exp(-15 * dt));
            }

            float t = Blend;
            Focus = home.Lerp(_focus, t);
            Roll = _roll * t;
            return Current = new View(Wrap(Saved.Yaw + _arc * t),
                Mathf.Lerp(homePitch, _pitch, t), Mathf.Lerp(homeZoom, _zoom, t),
                Mathf.Lerp(Saved.Fov, _fov, t), true, false, null);
        }
    }
}
