// SPDX-License-Identifier: BSD-2-Clause
using System;
using Uohd.Physics;

namespace GUO.Game.GameObjects
{
    internal partial class Mobile
    {
        internal FlightFrame Flight { get; private set; }
        internal Renderer.Uohd.Skeletal.CreatureFlightMotion FlightMotion;
        internal float FlightHeading => FlightMotion.Heading(Time.Ticks);
        internal bool FlightStrike => Flight.Active && AnimationFromServer && _animationGroup == 21 && !IsGargoyle;
        private uint _flightReceived;
        private float _flightX, _flightY, _flightZ;
        private bool _touchingDown;

        internal void ReceiveFlight(FlightFrame frame)
        {
            var previous = Flight.Point;
            if (_touchingDown && !frame.Active && SameJumpPoint(previous, frame.Point)) return;
            // Interpolate ordinary foot contact, never a recovery warp or map change.
            _touchingDown = Flight.Active && !frame.Active &&
                previous.Z - frame.Point.Z is >= 0 and <= 3 &&
                Math.Abs(previous.X - frame.Point.X) <= CharacterJump.TileDistance * 1.5f &&
                Math.Abs(previous.Y - frame.Point.Y) <= CharacterJump.TileDistance * 1.5f;
            bool continuing = Flight.Active && (frame.Active || _touchingDown);
            float remaining = continuing ? FlightRemaining(Time.Ticks) : 0;
            if (!Flight.Active)
            {
                StopDance();
                ClearJump();
                ClearSteps();
                AnimationFromServer = false;
                if (this is PlayerMobile pilot)
                {
                    pilot.Pathfinder.StopAutoWalk();
                    pilot.CloseBank();
                }
            }

            if (frame.Active && !FlightStrike && (!Flight.Active || frame.Flapping != Flight.Flapping))
            {
                AnimIndex = 0;
                LastAnimationChangeTime = Time.Ticks;
            }
            // A stationary brake in midair is not a perch. Match the server's
            // support query before planting feet, even for a late observer.
            bool perched = false;
            if (frame.Active && !frame.Flapping && frame.Speed == 0 && frame.Roll == 0 &&
                frame.Pitch == 0 && World?.Map != null)
            {
                var p = frame.Point;
                perched = FlightMotion.Perched && SameJumpPoint(previous, p) ||
                    SpherePhysics.TryRoofSupport(new Physics.ClientSphereTerrain(World), p, p.Z - 4, p.Z,
                        out int roof) && roof == p.Z;
            }
            FlightMotion.Receive(frame, Time.Ticks, perched);
            Flight = frame;
            _flightReceived = Time.Ticks;
            ApplyJumpPosition(frame.WorldPoint, frame.Facing);
            if (this is PlayerMobile player)
            {
                World.RangeSize.X = X;
                World.RangeSize.Y = Y;
                player.SyncServerDirection();
                player.CloseRangedGumps();
            }
            if (frame.Active || _touchingDown)
            {
                // Carry unconsumed motion when two steering updates arrive
                // less than one beat apart. Otherwise the body jumps ahead.
                _flightX = continuing ? previous.X - frame.Point.X + _flightX * remaining : 0;
                _flightY = continuing ? previous.Y - frame.Point.Y + _flightY * remaining : 0;
                _flightZ = continuing ? previous.Z - frame.Point.Z + _flightZ * remaining : 0;
                UpdateFlight(true);
            }
            if (!frame.Active)
            {
                AnimIndex = 0;
            }
        }

        private float FlightRemaining(uint now) =>
            1f - Math.Min(1f, unchecked(now - _flightReceived) / (float)FlightWire.TickMs);

        internal void UpdateFlight(bool evaluate)
        {
            if (!evaluate || !Flight.Active && !_touchingDown) return;
            uint elapsed = Time.Ticks - _flightReceived;
            if (_touchingDown)
            {
                if (Steps.Count != 0 || IsJumping || !SameJumpPoint(JumpPosition, Flight.Point))
                {
                    _touchingDown = false;
                    return;
                }
                if (elapsed >= FlightWire.TickMs)
                {
                    _touchingDown = false;
                    ResetJumpOffset();
                    return;
                }
            }
            if (elapsed > 2000)
            {
                Flight = default;
                FlightMotion = default;
                ResetJumpOffset();
                return;
            }
            float remaining = FlightRemaining(Time.Ticks);
            // Match the incoming velocity and ease to rest as the feet plant.
            if (_touchingDown) remaining *= remaining * (2f - remaining);
            float x = SubTileX + _flightX * remaining, y = SubTileY + _flightY * remaining;
            Offset.X = x - y;
            Offset.Y = x + y;
            Offset.Z = (Flight.Point.Z - Z + _flightZ * remaining) * 4f;
        }
    }
}
