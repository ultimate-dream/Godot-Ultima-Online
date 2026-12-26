// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using GUO.Game.WorldModels;
using GUO.Compat;
using Uohd.Physics;

namespace GUO.Renderer.Uohd
{
    using Vector3 = System.Numerics.Vector3;
    using Vector2 = System.Numerics.Vector2;

    // The wrapped gifts: a box of the size the physics gives it, in patterned paper, tied with a
    // raised ribbon each way round and a looped bow. Built in code, coloured like the sprites the
    // same items show in a pack.
    internal static class GiftMeshes
    {
        // Vertex roles, in the order a parallel view paints them.
        internal const byte Paper = 0, Ribbon = 1, Bow = 2;

        // The ribbon's edges, seen only where the ribbon face built just before them is.
        internal const byte Edge = 4;

        private const float Up = 70f / 9f; // Z units per tile
        private static readonly WorldModel[] Models = new WorldModel[3];

        internal static WorldModel Get(BodyShape shape) => Models[Index(shape)] ??= Build(shape);
        private static int Index(BodyShape shape) => shape - BodyShape.GiftCube;

        private sealed class Builder
        {
            private readonly List<WorldModel.Vertex> _vertices = new();
            private readonly List<ushort> _indices = new();
            internal Vector3 Size;

            private void Add(Vector3 p, Vector3 normal, Vector2 uv, byte role, byte flags)
            {
                _indices.Add((ushort)_vertices.Count);
                _vertices.Add(new(new Vector3(11 + p.X * 22, 11 + p.Y * 22, p.Z * Up), normal, Color.White, uv, role, flags));
            }

            // Counter-clockwise from the visible side.
            internal void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud,
                byte role, bool twoSided = false, bool edge = false)
            {
                var normal = Vector3.Normalize(Vector3.Cross(c - a, d - b));
                byte flags = (byte)((twoSided ? 1 : 0) | (edge ? Edge : 0));
                Add(a, normal, ua, role, flags); Add(b, normal, ub, role, flags); Add(c, normal, uc, role, flags);
                Add(a, normal, ua, role, flags); Add(c, normal, uc, role, flags); Add(d, normal, ud, role, flags);
            }

            // The six faces of a box, each as origin, u axis, v axis and outward.
            internal static IEnumerable<(Vector3 Center, Vector3 U, Vector3 V)> Faces(Vector3 half, Vector3 center)
            {
                yield return (center + new Vector3(0, 0, half.Z), new(half.X, 0, 0), new(0, half.Y, 0));
                yield return (center - new Vector3(0, 0, half.Z), new(0, half.Y, 0), new(half.X, 0, 0));
                yield return (center + new Vector3(half.X, 0, 0), new(0, half.Y, 0), new(0, 0, half.Z));
                yield return (center - new Vector3(half.X, 0, 0), new(0, 0, half.Z), new(0, half.Y, 0));
                yield return (center + new Vector3(0, half.Y, 0), new(0, 0, half.Z), new(half.X, 0, 0));
                yield return (center - new Vector3(0, half.Y, 0), new(half.X, 0, 0), new(0, 0, half.Z));
            }

            internal void Box(Vector3 half, Vector3 center, byte role, Func<Vector3, Vector3, float, float, Vector2> uv)
            {
                foreach (var (at, u, v) in Faces(half, center))
                    Quad(at - u - v, at + u - v, at + u + v, at - u + v, uv(u, v, -1, -1), uv(u, v, 1, -1), uv(u, v, 1, 1), uv(u, v, -1, 1), role);
            }

            internal WorldModel Finish() => new(_vertices.ToArray(), _indices.ToArray());
        }

        private static WorldModel Build(BodyShape shape)
        {
            SpherePhysics.GiftDimensions(shape, out long length, out long width, out long height);
            var size = new Vector3(length, width, height) / SpherePhysics.One;
            var half = size / 2;
            var middle = new Vector3(0, 0, half.Z);
            int gift = Index(shape);
            var mesh = new Builder { Size = size };

            // The pattern keeps its scale on every face, and stripes run up the sides.
            mesh.Box(half, middle, Paper, (u, v, s, t) =>
            {
                if (u.Z != 0) (u, v, s, t) = (v, u, t, s);
                return PaperUv(gift, .5f + s * u.Length() / PaperTiles, .5f - t * v.Length() / PaperTiles);
            });

            float wide = Math.Min(size.X, size.Y) * .2f;
            Band(mesh, gift, half, middle, new(1, 0, 0), new(0, 1, 0), wide, .026f);
            Band(mesh, gift, half, middle, new(0, 1, 0), new(1, 0, 0), wide, .032f);

            float reach = Math.Min(size.X, size.Y) * .5f;
            var knot = new Vector3(0, 0, size.Z + .03f);
            for (int i = 0; i < 4; i++) Loop(mesh, gift, knot, MathF.PI * (.25f + i * .5f), .30f, reach, reach * .42f, reach * .5f);
            for (int i = 0; i < 3; i++) Loop(mesh, gift, knot + new Vector3(0, 0, reach * .1f), MathF.PI * (.1f + i * 2f / 3), .85f, reach * .68f, reach * .34f, reach * .42f);
            for (int i = 0; i < 2; i++) Tail(mesh, gift, knot, MathF.PI * (.06f + i * .94f), reach * 1.05f, reach * .3f);
            mesh.Box(new Vector3(reach * .17f, reach * .17f, reach * .15f), knot + new Vector3(0, 0, reach * .2f), Bow,
                (_, _, s, t) => RibbonUv(gift, s, t * .6f));
            return mesh.Finish();
        }

        // A ribbon round the box in the plane of `along` and up, standing off its faces by `rise`.
        private static void Band(Builder mesh, int gift, Vector3 half, Vector3 middle, Vector3 along, Vector3 across, float wide, float rise)
        {
            var outer = half + new Vector3(rise);
            float w = wide / 2;
            foreach (var (at, u, v) in Builder.Faces(half, middle))
            {
                var normal = Vector3.Normalize(Vector3.Cross(u, v));
                if (MathF.Abs(Vector3.Dot(normal, across)) > .5f) continue;
                bool uAcross = MathF.Abs(Vector3.Dot(u, across)) > 1e-4f;
                var long1 = Vector3.Normalize(uAcross ? v : u);
                float reach = Vector3.Dot(outer, new Vector3(MathF.Abs(long1.X), MathF.Abs(long1.Y), MathF.Abs(long1.Z)));
                // side x long = normal.
                var side = Vector3.Cross(long1, normal) * w;
                var end = long1 * reach;
                var top = at + normal * rise;
                mesh.Quad(top - side - end, top + side - end, top + side + end, top - side + end,
                    RibbonUv(gift, -1, -1), RibbonUv(gift, -1, 1), RibbonUv(gift, 1, 1), RibbonUv(gift, 1, -1), Ribbon);
                var drop = normal * rise;
                mesh.Quad(top + side - end, top + side - end - drop, top + side + end - drop, top + side + end,
                    RibbonUv(gift, -1, 1), RibbonUv(gift, -1, 1), RibbonUv(gift, 1, 1), RibbonUv(gift, 1, 1), Ribbon, true, true);
                mesh.Quad(top - side + end, top - side + end - drop, top - side - end - drop, top - side - end,
                    RibbonUv(gift, 1, -1), RibbonUv(gift, 1, -1), RibbonUv(gift, -1, -1), RibbonUv(gift, -1, -1), Ribbon, true, true);
            }
        }

        // One loop of the bow: a strip out from the knot and back over itself, wider at the far end.
        private static void Loop(Builder mesh, int gift, Vector3 knot, float heading, float tilt, float length, float tall, float wide)
        {
            var flat = new Vector3(MathF.Cos(heading), MathF.Sin(heading), 0);
            var outward = flat * MathF.Cos(tilt) + Vector3.UnitZ * MathF.Sin(tilt);
            var up = Vector3.UnitZ * MathF.Cos(tilt) - flat * MathF.Sin(tilt);
            var side = new Vector3(-flat.Y, flat.X, 0);
            const int Steps = 9;
            (Vector3 Left, Vector3 Right, float V) At(int i)
            {
                float a = MathF.PI * 2 * i / Steps, out1 = (1 - MathF.Cos(a)) / 2;
                var p = knot + outward * (length * out1) + up * (tall * .5f * (out1 - MathF.Sin(a) * MathF.Sqrt(out1)));
                var w = side * (wide * .5f * (.4f + .6f * out1));
                return (p - w, p + w, 2f * i / Steps - 1);
            }
            for (int i = 0; i < Steps; i++)
            {
                var a = At(i); var b = At(i + 1);
                mesh.Quad(a.Left, b.Left, b.Right, a.Right, RibbonUv(gift, a.V, -1), RibbonUv(gift, b.V, -1), RibbonUv(gift, b.V, 1),
                    RibbonUv(gift, a.V, 1), Bow, true);
            }
        }

        // A cut end of the ribbon lying over the top, notched like a swallow's tail.
        private static void Tail(Builder mesh, int gift, Vector3 knot, float heading, float length, float wide)
        {
            var along = new Vector3(MathF.Cos(heading), MathF.Sin(heading), 0);
            var side = new Vector3(-along.Y, along.X, 0) * (wide / 2);
            var from = knot + Vector3.UnitZ * .05f;
            var bend = knot + along * (length * .55f) + Vector3.UnitZ * .07f;
            var end = knot + along * length + Vector3.UnitZ * .02f;
            var notch = Vector3.Lerp(bend, end, .55f);
            mesh.Quad(from - side * .5f, bend - side, bend + side, from + side * .5f,
                RibbonUv(gift, -1, -1), RibbonUv(gift, 0, -1), RibbonUv(gift, 0, 1), RibbonUv(gift, -1, 1), Bow, true);
            mesh.Quad(bend - side, end - side * 1.2f, notch, bend,
                RibbonUv(gift, 0, -1), RibbonUv(gift, 1, -1), RibbonUv(gift, .5f, 0), RibbonUv(gift, 0, 0), Bow, true);
            mesh.Quad(bend, notch, end + side * 1.2f, bend + side,
                RibbonUv(gift, 0, 0), RibbonUv(gift, .5f, 0), RibbonUv(gift, 1, 1), RibbonUv(gift, 0, 1), Bow, true);
        }

        // ---- The shared texture: per gift a square of paper over a strip of ribbon, and the whole
        // set repeated darker and darker down the page (2D sprites carry no vertex colour).
        internal const int ShadeLevels = 1;
        private const int Cell = 96, Satin = 16, PageWidth = Cell * 3, PageHeight = Cell + Satin;
        private const float PaperTiles = 2.4f; // that a square of paper spans

        private static Vector2 PaperUv(int gift, float u, float v) =>
            new((gift * Cell + 1 + u * (Cell - 2)) / PageWidth, (1 + v * (Cell - 2)) / (PageHeight * ShadeLevels));
        private static Vector2 RibbonUv(int gift, float u, float v) =>
            new((gift * Cell + Cell * (.5f + u * .48f)) / PageWidth, (Cell + Satin * (.5f + v * .44f)) / (PageHeight * ShadeLevels));

        internal static Godot.ImageTexture Texture()
        {
            return Upload(Paint(), PageWidth, PageHeight);
        }

        // Godot lights these meshes in the world shader using their normals.
        internal static Godot.ImageTexture Upload(Color[] page, int width, int height)
        {
            var rgba = new byte[page.Length * 4];
            for (int i = 0; i < page.Length; i++)
            {
                rgba[i * 4] = page[i].R;
                rgba[i * 4 + 1] = page[i].G;
                rgba[i * 4 + 2] = page[i].B;
                rgba[i * 4 + 3] = 255;
            }
            using var image = Godot.Image.CreateFromData(width, height, false, Godot.Image.Format.Rgba8, rgba);
            return Godot.ImageTexture.CreateFromImage(image);
        }

        private static Color[] Paint()
        {
            // As hued in a pack: crimson with a blue ribbon, sage and jade with red ones.
            (Color Paper, Color Print, Color Ribbon)[] gifts =
            {
                (new(206, 14, 40), new(250, 226, 214), new(28, 108, 196)),
                (new(150, 200, 140), new(236, 248, 226), new(206, 22, 30)),
                (new(0, 160, 122), new(248, 214, 110), new(206, 22, 30))
            };
            var page = new Color[PageWidth * PageHeight];
            for (int g = 0; g < 3; g++)
            {
                var (paper, print, ribbon) = gifts[g];
                for (int y = 0; y < Cell; y++)
                for (int x = 0; x < Cell; x++)
                    page[y * PageWidth + g * Cell + x] = Printed(g, x, y) ? print : paper;
                for (int y = 0; y < Satin; y++)
                {
                    // Satin: a sheen down the middle, and a dark hem.
                    float v = MathF.Abs((y + .5f) / Satin * 2 - 1);
                    var c = v > .8f ? Color.Lerp(ribbon, Color.Black, .3f) : Color.Lerp(ribbon, Color.White, .42f * (1 - v) * (1 - v));
                    c.A = 255;
                    for (int x = 0; x < Cell; x++) page[(Cell + y) * PageWidth + g * Cell + x] = c;
                }
            }
            return page;
        }

        private static bool Printed(int gift, int x, int y)
        {
            const int Repeat = 16;
            if (gift == 1) return x % 8 < 2; // pinstripes, as on its sprite
            // Rows of snowflakes or stars, every other one offset.
            int row = y / Repeat;
            int px = (x + (row % 2) * Repeat / 2) % Repeat - 7, py = y % Repeat - 7;
            int ax = Math.Abs(px), ay = Math.Abs(py);
            return gift == 0
                ? ax + ay <= 1 || (ax == ay && ax <= 3) || (Math.Min(ax, ay) == 0 && Math.Max(ax, ay) <= 4)
                : ax + ay <= 2 || (Math.Min(ax, ay) == 0 && Math.Max(ax, ay) <= 5);
        }
    }
}
