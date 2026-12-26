// SPDX-License-Identifier: BSD-2-Clause
using System;
using NVector3 = System.Numerics.Vector3;
using NQuaternion = System.Numerics.Quaternion;
using Uohd.Physics;

namespace GUO.Game.GameObjects
{
    // An item falling or rolling under the shared physics (Physics.BodySimulation), and the
    // wrapped gifts and coal, which are 3D meshes on the ground whether they move or not.
    internal partial class Item
    {
        // Tile heights per Z unit.
        internal const float ZToTiles = 9f / 70f;

        internal bool InMotion { get; private set; }
        internal bool IsMovable => (Flags & Data.Flags.Movable) != 0;
        // The server never moves a stack of coal too big to break up.
        private const int MostCoalThatMoves = 100;
        internal bool CanBeKnocked => MeshShape != null && IsMovable && !(IsCoal && Amount > MostCoalThatMoves);
        // While moving: tiles, with whole numbers at tile centres; Z is the body's lowest point.
        private NVector3 _bodyPosition;
        private NQuaternion _tumble;
        internal float BodyAngle { get; private set; }
        // A resting snapshot supplies a finer yaw than the ordinary item facing.
        internal float? RestYaw;

        internal bool IsCoal => Renderer.Uohd.CoalMeshes.Is(Graphic, Hue);

        // Gifts and coal on the ground: kickable, always bodies to the physics, and always meshes.
        internal BodyShape? MeshShape =>
            OnGround && !IsMulti && BodyWire.ShapeFor(Graphic, Hue) is var shape && (shape != BodyShape.Sphere || IsCoal) ? shape : null;

        internal NVector3 BodyPosition => InMotion ? _bodyPosition
            : new NVector3(X + SubX / (float)Uohd.Movement.FineGrid.UnitsPerTile, Y + SubY / (float)Uohd.Movement.FineGrid.UnitsPerTile, Z * ZToTiles);

        internal NQuaternion BodyRotation
        {
            get
            {
                // A rock has no upright, so it stays as it rolled.
                if (IsCoal) return _tumble == default ? CoalPose(Serial) : _tumble;
                float yaw = RestYaw ?? 0;
                var turned = NQuaternion.CreateFromAxisAngle(NVector3.UnitZ, yaw);
                return InMotion ? _tumble * turned : turned;
            }
        }

        // How a rock lies that was never seen to move.
        internal static NQuaternion CoalPose(uint serial) => NQuaternion.CreateFromAxisAngle(NVector3.UnitZ, serial * 2.399963f % MathF.Tau);

        internal void Move(NVector3 position, float yaw, in Physics.BodyMotion motion)
        {
            if (!InMotion)
            {
                // It leaves the scenery once, and joins it again at rest; in between, its passing
                // must not invalidate every cache of the tiles it crosses.
                InMotion = true;
                AlphaHue = byte.MaxValue;
            }
            _bodyPosition = position;
            _tumble = motion.Tumble;
            BodyAngle = motion.Angle;
            RestYaw = yaw;
            float z = position.Z / ZToTiles;
            // Z 127 is the roof culling boundary. The full trajectory stays in _bodyPosition.
            PlaceBody(position, (sbyte)Math.Clamp((int)MathF.Floor(z), sbyte.MinValue, sbyte.MaxValue - 1));
            float dx = (position.X - X) * 22, dy = (position.Y - Y) * 22;
            Offset = new Godot.Vector3(dx - dy, dx + dy, (z - Z) * 4);
        }

        private void PlaceBody(NVector3 position, sbyte z)
        {
            ushort x = (ushort)Math.Clamp((int)MathF.Floor(position.X + .5f), 0, ushort.MaxValue);
            ushort y = (ushort)Math.Clamp((int)MathF.Floor(position.Y + .5f), 0, ushort.MaxValue);
            SetSubPosition(Fine(position.X - x), Fine(position.Y - y));
            if (X != x || Y != y || Z != z) SetInWorldTile(x, y, z);
        }

        private static sbyte Fine(float tiles) => (sbyte)Math.Clamp((int)MathF.Floor(tiles * Uohd.Movement.FineGrid.UnitsPerTile + 1e-3f),
            Uohd.Movement.FineGrid.MinSub, Uohd.Movement.FineGrid.MaxSub);

        internal void EndMotion(NVector3 position, float yaw)
        {
            RestYaw = yaw;
            PlaceBody(position, (sbyte)Math.Clamp((int)MathF.Round(position.Z / ZToTiles), sbyte.MinValue, sbyte.MaxValue));
            StopMotion();
        }

        internal void StopMotion()
        {
            Offset = default;
            if (!InMotion) return;
            InMotion = false;
            BodyAngle = 0;
        }
    }
}
