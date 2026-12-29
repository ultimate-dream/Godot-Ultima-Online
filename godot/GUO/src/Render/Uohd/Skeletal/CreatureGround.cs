// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Numerics;
using GUO.Game.GameObjects;
using Uohd.Physics;
using Uohd.Enclosures;

namespace GUO.Renderer.Uohd.Skeletal;

// One snapshot per visible large mobile. Filled on the game thread before
// queuing the pose, read only until the live pool finishes its workers.
internal sealed class CreatureGround
{
    private const int Radius = 6, Size = Radius * 2 + 1;
    private const float Tile = WorldView.Pixels;
    private readonly float[] _land = new float[(Size + 1) * (Size + 1)];
    private readonly System.Numerics.Vector4[] _tops = new System.Numerics.Vector4[Size * Size];
    private readonly SphereStatic[] _pieces = new SphereStatic[64];
    private readonly List<System.Numerics.Vector4> _vertical = new(), _horizontal = new();
    private float _x, _y, _sin, _cos, _ppm, _mirror;

    internal static (bool East, bool South) Edges(StructuralShape shape)
    {
        // Windows stop a limb, but an arch must allow passage under its lintel.
        foreach (var opening in shape.Apertures)
            if (opening.Passable) return default;
        var rows = shape.Footprint;
        if (rows == null || rows.Length != 22) return default;
        // Straight runs occupy the last rows or columns. L pieces have both
        // long edges even though the metadata lists only one facing.
        uint columns = 0x3fffff;
        foreach (var row in rows) columns &= row;
        bool east = shape.Facing == Facing.East || (columns & 0x300000) != 0;
        bool south = shape.Facing == Facing.South || (rows[21] & 0x3fffff) == 0x3fffff;
        return (east, south);
    }

    internal void Capture(Mobile mobile, GltfModel model, bool mirrored)
    {
        int x = mobile.X, y = mobile.Y;
        int sx = (int)MathF.Round((mobile.Offset.X + mobile.Offset.Y) / 2);
        int sy = (int)MathF.Round((mobile.Offset.Y - mobile.Offset.X) / 2);
        float z = mobile.Z + mobile.Offset.Z / 4f;
        Capture(new GUO.Game.Physics.ClientSphereTerrain(mobile.World), x, y, sx, sy, z,
            mobile.Flight.Active ? mobile.FlightHeading * MathF.PI / 180 : mobile.FineFacing * MathF.PI / 8,
            model.Camera.PixelsPerMeter, mirrored, mobile.FlightMotion.Perched);
    }

    internal void Capture(IJumpTerrain terrain, int x, int y, int sx, int sy, float z, float yaw, float ppm, bool mirrored,
        bool perched = false)
    {
        _ppm = ppm;
        _vertical.Clear();
        _horizontal.Clear();
        _mirror = mirrored ? -1 : 1;
        (_sin, _cos) = MathF.SinCos(yaw);
        _x = Radius + .5f + sx / 22f;
        _y = Radius + .5f + sy / 22f;
        float unit = 4 / ppm;
        int roofLimit = (int)z + (perched ? 30 : 8);
        for (int j = 0; j <= Size; j++)
        for (int i = 0; i <= Size; i++)
        {
            int tx = x + i - Radius, ty = y + j - Radius;
            _land[j * (Size + 1) + i] = terrain.GetLand(tx, ty, out int land, out _) ? (land - z) * unit : -100;
            if (i == Size || j == Size) continue;
            int count = terrain.GetProjectileStatics(tx, ty, _pieces);
            float floor = -100;
            bool roof = false;
            for (int k = 0; k < count; k++)
            {
                ref var tile = ref _pieces[k];
                if (tile.Z <= z + 1 && ShapeAdapter.Get(tile.Graphic) is
                    { Class: PieceClass.Wall or PieceClass.LowWall or PieceClass.Opening or PieceClass.SeeThrough } shape && tile.Z + shape.Top > z)
                {
                    var (east, south) = Edges(shape);
                    float wallTop = (tile.Z + shape.Top - z) * 4 / Tile;
                    // Contact is with the inside face, not the far side of
                    // the wall. Measure the solid strip away from corners.
                    if (east)
                    {
                        int width = 0;
                        while (width < 11 && (shape.Footprint[11] & (1u << (21 - width))) != 0) width++;
                        AddWall(_vertical, i + 1 - _x, j - _y, wallTop, width);
                    }
                    if (south)
                    {
                        int width = 0;
                        while (width < 11 && (shape.Footprint[21 - width] & (1u << 11)) != 0) width++;
                        AddWall(_horizontal, j + 1 - _y, i - _x, wallTop, width);
                    }
                }
                if (tile.Wall || tile.Wet || tile.Z > roofLimit) continue;
                if (tile.Roof) { roof = true; continue; }
                if (!tile.Surface && !tile.Bridge) continue;
                int top = tile.Z + (tile.Bridge ? tile.Height / 2 : tile.Height);
                if (top <= z + 5) floor = Math.Max(floor, (top - z) * unit);
            }
            var corners = new System.Numerics.Vector4(floor);
            if (roof)
            {
                // Stay within the same tile, including along open eaves.
                for (int k = 0; k < 4; k++)
                    if (SpherePhysics.TryRoofZ64(terrain, tx * 22 + ((k & 1) == 0 ? -11 : 10),
                            ty * 22 + (k < 2 ? -11 : 10), (int)z - 14, roofLimit, out int roofZ))
                        corners[k] = Math.Max(floor, (roofZ / 64f - z) * unit);
                // Partial triangles have no support at some corners.
                if (corners.X == -100 || corners.Y == -100 || corners.Z == -100 || corners.W == -100)
                    corners = new System.Numerics.Vector4(floor);
            }
            _tops[j * Size + i] = corners;
        }
    }

    private System.Numerics.Vector2 Offset(System.Numerics.Vector3 p) => new System.Numerics.Vector2(p.Z * _sin - _mirror * p.X * _cos,
        -p.Z * _cos - _mirror * p.X * _sin) * (_ppm / Tile);

    internal float Height(System.Numerics.Vector3 p) => Height(Offset(p));

    // A continuous footprint, unlike separate feet, needs a distributed
    // correction. Reject shelves and gaps before deforming a pool or roots.
    internal float BaseLift(System.Numerics.Vector3 p)
    {
        if (p.Y >= .82f || p.Y < -.04f) return 0;
        var delta = Offset(p);
        float floor = Height(delta);
        if (MathF.Abs(floor) > .40f || floor == 0) return 0;
        float centre = Height(System.Numerics.Vector2.Zero);
        if (MathF.Abs(centre) > .16f) return 0;
        float mid = Height(delta * .5f);
        float kink = MathF.Abs(mid - (centre + floor) * .5f);
        float slope = MathF.Abs(floor - centre) / MathF.Max(.12f, MathF.Sqrt(p.X * p.X + p.Z * p.Z));
        float support = 1 - Smooth(.05f, .11f, kink);
        support *= (1 - Smooth(.25f, .40f, MathF.Abs(floor))) * (1 - Smooth(.26f, .42f, slope));
        return floor * support * (1 - Smooth(.09f, .82f, p.Y));

        static float Smooth(float a, float b, float x)
        {
            float t = Math.Clamp((x - a) / (b - a), 0f, 1f);
            return t * t * (3 - 2 * t);
        }
    }

    // Start the bend before a tail segment reaches a parapet. Leave full
    // walls to the clip plane and keep the foot targets on the floor.
    internal float TailHeight(System.Numerics.Vector3 p)
    {
        var d = Offset(p);
        float top = float.NegativeInfinity;
        foreach (var wall in _vertical) top = Math.Max(top, LedgeHeight(wall, d.X, d.Y));
        foreach (var wall in _horizontal) top = Math.Max(top, LedgeHeight(wall, d.Y, d.X));
        return Math.Max(Height(d), top * Tile / _ppm);
    }

    // The same tile units as Wall(), measured from the mobile's origin.
    internal static float LedgeHeight(System.Numerics.Vector4 wall, float across, float along)
    {
        if (wall.W > 12 * 4 / Tile) return float.NegativeInfinity;
        float gap = Math.Max(wall.Y - along, along - wall.Z);
        float distance = MathF.CopySign(1, wall.X) * (wall.X - across);
        // The wall span records the inside face. Allow half a tile for masonry.
        gap = Math.Max(gap, Math.Max(distance, -distance - .5f));
        return wall.W + .08f - Math.Max(0, gap) * 1.25f;
    }

    private float Height(System.Numerics.Vector2 delta)
    {
        float x = _x + delta.X, y = _y + delta.Y;
        int i = (int)MathF.Floor(x), j = (int)MathF.Floor(y);
        if ((uint)i >= Size || (uint)j >= Size) return -100;
        int n = j * (Size + 1) + i;
        var top = _tops[j * Size + i];
        float u = x - i, v = y - j;
        float ground = float.Lerp(float.Lerp(_land[n], _land[n + 1], u),
            float.Lerp(_land[n + Size + 1], _land[n + Size + 2], u), v);
        return Math.Max(ground, float.Lerp(float.Lerp(top.X, top.Y, u), float.Lerp(top.Z, top.W, u), v));
    }

    // Signed distances go through the same interpolated GPU clip as the waterline.
    internal float Clearance(System.Numerics.Vector3 p)
    {
        var d = Offset(p);
        float h = p.Y * _ppm / Tile;
        float result = (p.Y - Height(d)) * _ppm / Tile;
        foreach (var wall in _vertical) result = Math.Min(result, Wall(wall, d.X, d.Y, h));
        foreach (var wall in _horizontal) result = Math.Min(result, Wall(wall, d.Y, d.X, h));
        return result;
    }

    // A tail reaches several tiles beyond the adjacent wall spans used by
    // ordinary billboards. Merge continuous courses but leave doorways open.
    private static void AddWall(List<System.Numerics.Vector4> spans, float edge, float start, float top, int width)
    {
        // Leave one fine unit for the reconstruction filter at the cut.
        edge = edge > 0 ? Math.Max(0, edge - (width + 1) / 22f) : Math.Min(0, edge + 1 / 22f);
        for (int i = 0; i < spans.Count; i++)
        {
            var span = spans[i];
            if (span.X != edge || span.W != top || MathF.Abs(span.Z - start) > .001f) continue;
            span.Z = start + 1;
            spans[i] = span;
            return;
        }
        spans.Add(new System.Numerics.Vector4(edge, start, start + 1, top));
    }

    internal static float Wall(System.Numerics.Vector4 span, float distance, float along, float height)
    {
        if (span.X < 0) distance = -distance;
        if (distance <= 0) return 100;
        float edge = Math.Abs(span.X);
        float cross = along * edge;
        float outside = Math.Max(span.Y * distance - cross, cross - span.Z * distance);
        return Math.Max(outside, Math.Max(edge - distance, height - span.W));
    }
}
