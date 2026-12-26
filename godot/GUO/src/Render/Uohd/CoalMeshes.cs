// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using GUO.Game.WorldModels;
using GUO.Compat;

namespace GUO.Renderer.Uohd
{
    using Vector3 = System.Numerics.Vector3;
    using Vector2 = System.Numerics.Vector2;

    // Lumps of coal: flat-faceted, jagged black rocks with a dull sheen. A stack is a clump of
    // them, which the server breaks into single rocks when it hits the ground.
    internal static class CoalMeshes
    {
        // The pile of ore, in the black that no ore has.
        internal const ushort Graphic = 0x19B9, Hue = 0x965;
        // Single rocks differ, so that a broken clump doesn't leave copies of one.
        internal const int Shapes = 4, MostInClump = 9;

        private const float Up = 70f / 9f; // Z units per tile
        private const float RockRadius = .23f;
        private static readonly WorldModel[] Rocks = new WorldModel[Shapes];
        private static readonly WorldModel[] Clumps = new WorldModel[MostInClump + 1];

        internal static bool Is(ushort graphic, ushort hue) => graphic == Graphic && hue == Hue;

        internal static WorldModel Get(uint serial, int amount)
        {
            if (amount <= 1)
            {
                int shape = (int)(serial % Shapes);
                return Rocks[shape] ??= Build(1, shape * 17 + 3);
            }
            int count = Math.Min(amount, MostInClump);
            return Clumps[count] ??= Build(count, count * 31);
        }

        // Rocks as directions from the clump's middle, each packed against the ones before it.
        private static WorldModel Build(int count, int seed)
        {
            var random = new Random(seed);
            float Between(float a, float b) => a + (b - a) * (float)random.NextDouble();
            var rocks = new List<(Vector3 At, float Radius)>();
            for (int i = 0; i < count; i++)
            {
                float radius = RockRadius * (count == 1 ? Between(.95f, 1.1f) : Between(.78f, 1.05f));
                if (i == 0) { rocks.Add((Vector3.Zero, radius)); continue; }
                // The nearest place to the middle, of some tried, that only just bites into the others.
                Vector3 best = default; float nearest = float.MaxValue;
                for (int tries = 0; tries < 40; tries++)
                {
                    var way = Vector3.Normalize(new Vector3(Between(-1, 1), Between(-1, 1), Between(-.8f, .8f)) + new Vector3(1e-3f));
                    float out1 = 0;
                    foreach (var (at, r) in rocks)
                    {
                        float apart = (r + radius) * .68f, along = Vector3.Dot(at, way);
                        float past = apart * apart - (at.LengthSquared() - along * along);
                        if (past > 0) out1 = Math.Max(out1, along + MathF.Sqrt(past));
                    }
                    if (out1 < nearest) (best, nearest) = (way * out1, out1);
                }
                rocks.Add((best, radius));
            }

            var triangles = new List<(Vector3 A, Vector3 B, Vector3 C, byte Rock, int Tone)>();
            for (int i = 0; i < rocks.Count; i++) Rock(triangles, random, rocks[i].At, rocks[i].Radius, (byte)i);
            float low = float.MaxValue;
            foreach (var t in triangles) low = Math.Min(low, Math.Min(t.A.Z, Math.Min(t.B.Z, t.C.Z)));

            var vertices = new List<WorldModel.Vertex>();
            var indices = new List<ushort>();
            foreach (var (a, b, c, rock, tone) in triangles)
            {
                var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
                Add(a, 0, 0); Add(b, 1, 0); Add(c, .5f, 1);
                void Add(Vector3 p, float u, float v)
                {
                    indices.Add((ushort)vertices.Count);
                    vertices.Add(new(new Vector3(11 + p.X * 22, 11 + p.Y * 22, (p.Z - low) * Up), normal, Color.White, Uv(tone, u, v), rock, 0));
                }
            }
            return new WorldModel(vertices.ToArray(), indices.ToArray());
        }

        // A ball of 80 triangles whose corners are cut back to a few random planes: broad broken
        // faces with sharp edges between them, roughened a little.
        private static void Rock(List<(Vector3, Vector3, Vector3, byte, int)> triangles, Random random, Vector3 middle, float radius, byte rock)
        {
            float Between(float a, float b) => a + (b - a) * (float)random.NextDouble();
            Vector3 Way() => Vector3.Normalize(new Vector3(Between(-1, 1), Between(-1, 1), Between(-1, 1)) + new Vector3(1e-3f));
            var cuts = new (Vector3 Way, float Depth)[9];
            for (int i = 0; i < cuts.Length; i++) cuts[i] = (Way(), Between(.62f, .88f));
            var stretch = new Vector3(Between(.88f, 1.15f), Between(.88f, 1.15f), Between(.78f, 1f));
            var moved = new Dictionary<Vector3, Vector3>();
            Vector3 Corner(Vector3 way)
            {
                if (moved.TryGetValue(way, out var p)) return p;
                float reach = 1;
                foreach (var (cut, depth) in cuts)
                    if (Vector3.Dot(way, cut) is var along && along * reach > depth) reach = depth / along;
                return moved[way] = middle + way * (reach * Between(.93f, 1.05f) * radius) * stretch;
            }
            foreach (var (a, b, c) in Ball())
                triangles.Add((Corner(a), Corner(b), Corner(c), rock, random.Next(Tones)));
        }

        // An icosahedron, each side split in four, counter-clockwise from outside.
        private static IEnumerable<(Vector3, Vector3, Vector3)> Ball()
        {
            const float g = 1.618034f;
            Vector3[] v =
            {
                new(-1, g, 0), new(1, g, 0), new(-1, -g, 0), new(1, -g, 0), new(0, -1, g), new(0, 1, g),
                new(0, -1, -g), new(0, 1, -g), new(g, 0, -1), new(g, 0, 1), new(-g, 0, -1), new(-g, 0, 1)
            };
            int[] sides =
            {
                0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8,
                3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1
            };
            for (int i = 0; i < sides.Length; i += 3)
            {
                Vector3 a = Vector3.Normalize(v[sides[i]]), b = Vector3.Normalize(v[sides[i + 1]]), c = Vector3.Normalize(v[sides[i + 2]]);
                // Added in either order, a shared edge has the same middle.
                Vector3 ab = Vector3.Normalize(a + b), bc = Vector3.Normalize(b + c), ca = Vector3.Normalize(c + a);
                yield return (a, ab, ca); yield return (ab, b, bc); yield return (ca, bc, c); yield return (ab, bc, ca);
            }
        }

        // ---- The texture: a few tones of broken face, darker and darker down the page as the
        // gifts' is, for GiftMeshes.Shaded.
        private const int Tones = 6, Cell = 12;

        private static Vector2 Uv(int tone, float u, float v) =>
            new((tone * Cell + 1 + u * (Cell - 2)) / (Tones * Cell), (1 + v * (Cell - 2)) / (Cell * GiftMeshes.ShadeLevels));

        internal static Godot.ImageTexture Texture()
        {
            var page = new Color[Tones * Cell * Cell];
            var random = new Random(1);
            for (int tone = 0; tone < Tones; tone++)
            for (int y = 0; y < Cell; y++)
            for (int x = 0; x < Cell; x++)
            {
                // Mostly near black; the last tone is a face that catches the light.
                float grey = (tone == Tones - 1 ? 128 : 22 + tone * 8) * (.88f + .24f * (float)random.NextDouble());
                if (random.Next(30) == 0) grey += 60; // a glint
                page[y * Tones * Cell + tone * Cell + x] = new Color((byte)(grey * .97f), (byte)(grey * .98f), (byte)(grey * 1.04f));
            }
            return GiftMeshes.Upload(page, Tones * Cell, Cell);
        }
    }
}
