// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Numerics;
using Color = GUO.Compat.Color;

namespace GUO.Game.UI.Gumps
{
    // Paints the flight panel: a brass-framed iron plate for the keys, the bezel around the attitude
    // ball, and two feathered wings. Two broad feathers in each wing are inlaid with dark enamel, and
    // the readings are lettered on them. It uses the camera pad's metals and light, from the upper left. Pixels are
    // premultiplied. Coordinates put u = 0 on the centre line, so both wings share one description.
    internal static class FlightGumpArt
    {
        internal const int Width = 436, Height = 366;
        internal const int CentreX = Width / 2, CentreY = 98;
        internal const int BallRadius = 56, BezelRadius = 72;
        internal const int PlateWidth = 348, PlateTop = 150, PlateLeft = (Width - PlateWidth) / 2;
        internal const int HintTop = 205, HintHeight = 151, HintInset = 20;
        // Lettering room on the inlaid feathers: distances from the centre line, and each one's middle.
        internal const int InlayInner = 84;
        internal static readonly int[] InlayOuter = [194, 185], InlayY = [80, 107];

        private static readonly System.Numerics.Vector2 Light = System.Numerics.Vector2.Normalize(new System.Numerics.Vector2(-.55f, -.83f));
        private static readonly System.Numerics.Vector3 Ink = Rgb(0x120A05);
        private static readonly System.Numerics.Vector3[] BrassRamp =
            [Rgb(0x26140A), Rgb(0x643C1B), Rgb(0xB07434), Rgb(0xE2B460), Rgb(0xFFF0AC)];
        private static readonly System.Numerics.Vector3[] IronRamp = [Rgb(0x101112), Rgb(0x26282A), Rgb(0x474D4F), Rgb(0x7F8A91)];

        internal static System.Numerics.Vector3 Rgb(int hex) => new((hex >> 16 & 255) / 255f, (hex >> 8 & 255) / 255f, (hex & 255) / 255f);
        internal static float Clamp(float v) => Math.Clamp(v, 0f, 1f);
        // Coverage of a pixel whose centre is `distance` outside an edge.
        internal static float Edge(float distance) => Clamp(.5f - distance);
        private static float Smooth(float v) { v = Clamp(v); return v * v * (3 - 2 * v); }

        private static System.Numerics.Vector3 Ramp(System.Numerics.Vector3[] stops, float v)
        {
            v = Clamp(v) * (stops.Length - 1);
            int i = Math.Min((int)v, stops.Length - 2);
            return System.Numerics.Vector3.Lerp(stops[i], stops[i + 1], v - i);
        }

        private static System.Numerics.Vector3 Brass(float v) => Ramp(BrassRamp, v);

        internal static float Segment(System.Numerics.Vector2 p, System.Numerics.Vector2 a, System.Numerics.Vector2 b)
        {
            var line = b - a;
            return System.Numerics.Vector2.Distance(p, a + line * Clamp(System.Numerics.Vector2.Dot(p - a, line) / line.LengthSquared()));
        }

        internal static void Over(ref System.Numerics.Vector4 under, System.Numerics.Vector3 colour, float alpha) =>
            under = new System.Numerics.Vector4(colour * alpha, alpha) + under * (1 - alpha);

        internal static Color Pack(System.Numerics.Vector4 c) => new((byte)(Clamp(c.X) * 255 + .5f), (byte)(Clamp(c.Y) * 255 + .5f),
            (byte)(Clamp(c.Z) * 255 + .5f), (byte)(Clamp(c.W) * 255 + .5f));

        internal static Color[] Paint()
        {
            var canvas = new System.Numerics.Vector4[Width * Height];
            Plate(canvas);
            for (int side = -1; side <= 1; side += 2) Wing(canvas, side);
            Bezel(canvas);
            var pixels = new Color[canvas.Length];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = Pack(canvas[i]);
            return pixels;
        }

        private delegate void Shader(ref System.Numerics.Vector4 under, System.Numerics.Vector2 p);

        private static void Fill(System.Numerics.Vector4[] canvas, float left, float top, float right, float bottom, Shader shade)
        {
            int x0 = Math.Max(0, (int)left), x1 = Math.Min(Width - 1, (int)right + 1);
            int y0 = Math.Max(0, (int)top), y1 = Math.Min(Height - 1, (int)bottom + 1);
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                shade(ref canvas[y * Width + x], new System.Numerics.Vector2(x + .5f, y + .5f));
        }

        // ---- The plate

        private static float Chamfered(System.Numerics.Vector2 p, System.Numerics.Vector2 centre, System.Numerics.Vector2 half, float cut)
        {
            float x = MathF.Abs(p.X - centre.X) - half.X, y = MathF.Abs(p.Y - centre.Y) - half.Y;
            return Math.Max(Math.Max(x, y), (x + y + cut) * .70710678f);
        }

        private static void Plate(System.Numerics.Vector4[] canvas)
        {
            var centre = new System.Numerics.Vector2(CentreX, (PlateTop + Height) / 2f);
            var half = new System.Numerics.Vector2(PlateWidth / 2f - 1, (Height - PlateTop) / 2f - 1);
            const float cut = 11;
            float Field(System.Numerics.Vector2 p) => Chamfered(p, centre, half, cut);
            Fill(canvas, 0, PlateTop, Width, Height, (ref System.Numerics.Vector4 under, System.Numerics.Vector2 p) =>
            {
                float d = Field(p);
                if (d > 1) return;
                float across = (p.X + p.Y * 1.6f) / 760;
                var iron = Ramp(IronRamp, .34f + .22f * MathF.Sin(across * 9 + 1.1f) - .16f * (p.Y - PlateTop) / (Height - PlateTop));
                var normal = new System.Numerics.Vector2(Field(p + System.Numerics.Vector2.UnitX) - Field(p - System.Numerics.Vector2.UnitX),
                    Field(p + System.Numerics.Vector2.UnitY) - Field(p - System.Numerics.Vector2.UnitY));
                float facing = System.Numerics.Vector2.Dot(System.Numerics.Vector2.Normalize(normal + new System.Numerics.Vector2(1e-5f)), Light);
                // Two brass beads with a dark groove between them.
                float bead = d > -4.2f ? (d + 2.9f) / 1.5f : (d + 6.1f) / 1.3f;
                float sheen = .1f * MathF.Sin((p.X - p.Y) * .035f);
                var brass = Brass(.5f + .22f * facing + .34f * facing * bead + .16f * (1 - bead * bead) + sheen);
                var colour = System.Numerics.Vector3.Lerp(iron, Ink, .7f * Smooth((d + 11.5f) / 4));
                colour = System.Numerics.Vector3.Lerp(colour, brass, Edge(-7.6f - d) * Edge(d + 1.2f));
                colour = System.Numerics.Vector3.Lerp(colour, Ink, .8f * Clamp(1 - MathF.Abs(d + 4.5f)));
                if (d > -1.4f) colour = System.Numerics.Vector3.Lerp(colour, Ink, Edge(-1.2f - d));
                Over(ref under, colour, Edge(d));
            });

            Seat(canvas, PlateLeft + HintInset, HintTop - 2, PlateWidth - HintInset * 2, HintHeight);
        }

        // The recessed backing behind the enamel keys.
        private static void Seat(System.Numerics.Vector4[] canvas, int x, int y, int width, int height)
        {
            var half = new System.Numerics.Vector2(width / 2f, height / 2f);
            var centre = new System.Numerics.Vector2(x, y) + half;
            Fill(canvas, x - 1, y - 1, x + width, y + height, (ref System.Numerics.Vector4 under, System.Numerics.Vector2 p) =>
            {
                float d = Chamfered(p, centre, half, 3);
                if (d > 1) return;
                float down = (p.Y - y) / height;
                // A cut edge catches the light on its far side.
                var rim = Brass(.36f + .42f * down + .12f * MathF.Sin(p.X * .05f));
                Over(ref under, System.Numerics.Vector3.Lerp(Rgb(0x211911), rim, Edge(-1.6f - d)), Edge(d));
            });
        }

        // ---- The wings

        // A feather follows a quadratic curve from its quill to its tip. Overlapping vanes cast a
        // soft shadow on the ones beneath, so each layer reads as separate metal.
        private static void Feather(System.Numerics.Vector4[] canvas, int side, System.Numerics.Vector2 root, System.Numerics.Vector2 tip, float bend, float width, float tone,
            float curl = 0, bool inlay = false)
        {
            root = new System.Numerics.Vector2(CentreX + root.X * side, root.Y);
            tip = new System.Numerics.Vector2(CentreX + tip.X * side, tip.Y);
            var along = tip - root;
            float length = along.Length();
            var middle = (root + tip) / 2 + new System.Numerics.Vector2(-along.Y, along.X) / length * (bend * side);
            const int steps = 12;
            var spine = new System.Numerics.Vector2[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                spine[i] = System.Numerics.Vector2.Lerp(System.Numerics.Vector2.Lerp(root, middle, t), System.Numerics.Vector2.Lerp(middle, tip, t), t);
                float end = Math.Max(0, t - .7f) / .3f;
                spine[i].Y -= curl * end * end;
            }

            (float T, float Across, System.Numerics.Vector2 Normal) Find(System.Numerics.Vector2 p)
            {
                float best = float.MaxValue, at = 0, across = 0;
                var normal = System.Numerics.Vector2.UnitY;
                for (int i = 0; i < steps; i++)
                {
                    var line = spine[i + 1] - spine[i];
                    float t = Clamp(System.Numerics.Vector2.Dot(p - spine[i], line) / line.LengthSquared());
                    var off = p - (spine[i] + line * t);
                    float distance = off.LengthSquared();
                    if (distance >= best) continue;
                    best = distance;
                    at = (i + t) / steps;
                    normal = System.Numerics.Vector2.Normalize(new System.Numerics.Vector2(-line.Y, line.X));
                    across = MathF.Sqrt(distance) * MathF.Sign(System.Numerics.Vector2.Dot(off, normal));
                }
                return (at, across, normal);
            }

            float Half(float t) => width * MathF.Min(1, (inlay ? .82f : .5f) + t * 1.1f) * MathF.Pow(MathF.Max(0, 1 - MathF.Pow(t, inlay ? 8 : 5)), inlay ? .7f : .5f);

            var min = System.Numerics.Vector2.Min(root, tip) - new System.Numerics.Vector2(width + 5 + curl);
            var max = System.Numerics.Vector2.Max(root, tip) + new System.Numerics.Vector2(width + 5);
            var cast = new System.Numerics.Vector2(1.2f, 2.4f);
            // The upper vane of every feather is the bright one, on either wing.
            var vane = new System.Numerics.Vector2(-Light.X * side, Light.Y);
            Fill(canvas, min.X, min.Y, max.X, max.Y, (ref System.Numerics.Vector4 under, System.Numerics.Vector2 p) =>
            {
                if (under.W <= 0) return;
                var shade = Find(p - cast);
                Over(ref under, Ink, .55f * Smooth((Half(shade.T) - MathF.Abs(shade.Across) + 1.8f) / 3.6f) * under.W);
            });
            Fill(canvas, min.X, min.Y, max.X, max.Y, (ref System.Numerics.Vector4 under, System.Numerics.Vector2 p) =>
            {
                var (t, across, normal) = Find(p);
                float half = Half(t), d = MathF.Abs(across) - half;
                // The lower vane of an inlaid feather has parted in places.
                if (inlay && across * normal.Y > 0)
                    foreach (float split in (ReadOnlySpan<float>)[.42f, .63f, .79f])
                        d += Math.Max(0, 3.6f - MathF.Abs((t - split) * length + (d + 4) * 1.1f) * 1.7f);
                if (d > 1) return;
                float round = half > .1f ? across / half : 0;
                float light = System.Numerics.Vector2.Dot(normal, vane) * round;
                // Fine barbs slant away from the shaft towards the tip.
                float barb = MathF.Sin((t * length - MathF.Abs(across) * 1.15f) * 2.1f);
                float v = .45f + tone + .17f * light + .15f * MathF.Sign(light) * Clamp(MathF.Abs(across)) + .22f * (t - .45f);
                v += (inlay ? .08f : .045f) * barb * Clamp(half - MathF.Abs(across));
                v += .30f * Clamp(1.1f - MathF.Abs(across)) * (1 - t * .6f);            // shaft
                v += .28f * Clamp(1 - MathF.Abs(d + 1.7f)) * Math.Max(0, light + .15f); // lit rim
                var colour = System.Numerics.Vector3.Lerp(Brass(v), Ink, .92f * Edge(-1.05f - d));
                if (inlay)
                {
                    // Enamel in a raised brass rim. Faint barbs keep it a feather behind the lettering.
                    float inside = MathF.Abs(across) - half + 4.4f;
                    var enamel = System.Numerics.Vector3.Lerp(Rgb(0x0B1D26), Rgb(0x1D4552), Clamp(.5f + across * .045f));
                    enamel *= .93f + .07f * barb;
                    enamel *= .5f + .5f * Smooth((-inside - .5f) / 4);
                    enamel = System.Numerics.Vector3.Lerp(enamel, Brass(.62f), .55f * Clamp(1 - MathF.Abs(across)) * Smooth((t - .93f) / .03f));
                    colour = System.Numerics.Vector3.Lerp(colour, Ink, .85f * Clamp(1.2f - MathF.Abs(inside)));
                    colour = System.Numerics.Vector3.Lerp(colour, enamel, Edge(inside));
                }
                Over(ref under, colour, Edge(d));
            });
        }

        private static void Wing(System.Numerics.Vector4[] canvas, int side)
        {
            static System.Numerics.Vector2 V(float u, float y) => new(u, y);
            static System.Numerics.Vector2 Turn(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));

            // Trailing feathers drape over the plate, innermost first.
            Span<(System.Numerics.Vector2 Root, System.Numerics.Vector2 Tip)> trailing =
            [
                (V(66, 112), V(76, 164)), (V(74, 110), V(94, 166)), (V(84, 108), V(113, 164)), (V(96, 107), V(132, 159)),
                (V(110, 106), V(151, 151)), (V(124, 106), V(169, 142)), (V(138, 106), V(186, 131))
            ];
            for (int i = 0; i < trailing.Length; i++)
                Feather(canvas, side, trailing[i].Root, trailing[i].Tip, -4, 9.2f, -.08f + i * .012f);

            Feather(canvas, side, V(84, 58), V(202, 70), -5, 8.6f, -.06f, 4);
            Feather(canvas, side, V(58, InlayY[1] + 1), V(208, InlayY[1]), -2, 15.4f, .03f, 7, true);
            Feather(canvas, side, V(58, InlayY[0] + 1), V(216, InlayY[0]), -2, 15.4f, .06f, 7, true);

            // The hand of the wing fans out above them.
            Span<(System.Numerics.Vector2 Root, System.Numerics.Vector2 Tip)> flight =
            [
                (V(94, 51), V(208, 59)), (V(104, 43), V(213, 47)),
                (V(112, 36), V(215, 34)), (V(120, 29), V(212, 21)), (V(128, 22), V(204, 10))
            ];
            for (int i = 0; i < flight.Length; i++)
                Feather(canvas, side, flight[i].Root, flight[i].Tip, -5, 8.6f, -.06f + i * .014f, 4);

            for (int i = 0; i < 9; i++)
            {
                float t = i / 8f;
                var root = System.Numerics.Vector2.Lerp(V(68, 53), V(134, 17), t);
                Feather(canvas, side, root, root + Turn(.5f - t * .45f) * (28 + t * 12), -2, 7, .03f);
            }
            for (int i = 0; i < 10; i++)
            {
                float t = i / 9f;
                var root = System.Numerics.Vector2.Lerp(V(62, 54), V(134, 13), t);
                Feather(canvas, side, root, root + Turn(.56f - t * .47f) * 20, -1, 5.6f, .14f);
            }

            // The bone along the leading edge, tapering out over the last feather.
            Span<System.Numerics.Vector2> bone = [V(48, 64), V(64, 56), V(84, 42), V(104, 28), V(122, 17), V(140, 10), V(156, 8)];
            var points = new System.Numerics.Vector2[bone.Length];
            for (int i = 0; i < points.Length; i++) points[i] = new System.Numerics.Vector2(CentreX + bone[i].X * side, bone[i].Y);
            Fill(canvas, Math.Min(points[0].X, points[^1].X) - 9, 0, Math.Max(points[0].X, points[^1].X) + 9, 90,
                (ref System.Numerics.Vector4 under, System.Numerics.Vector2 p) =>
            {
                float best = float.MaxValue, at = 0;
                var off = System.Numerics.Vector2.Zero;
                for (int i = 0; i + 1 < points.Length; i++)
                {
                    var line = points[i + 1] - points[i];
                    float t = Clamp(System.Numerics.Vector2.Dot(p - points[i], line) / line.LengthSquared());
                    var delta = p - (points[i] + line * t);
                    if (delta.LengthSquared() >= best) continue;
                    best = delta.LengthSquared();
                    at = (i + t) / (points.Length - 1);
                    off = delta;
                }
                float half = 5.6f - 4.5f * at, distance = MathF.Sqrt(best), d = distance - half;
                if (under.W > 0) Over(ref under, Ink, .5f * Smooth((2.5f - d) / 3) * (d > 0 ? under.W : 0));
                if (d > 1) return;
                float light = System.Numerics.Vector2.Dot(off, Light) / half;
                // Wound like the camera pad's grip near the shoulder.
                float winding = at < .42f ? .12f * MathF.Sin(at * 125) : 0;
                Over(ref under, System.Numerics.Vector3.Lerp(Brass(.56f + .42f * light + winding), Ink, Edge(-1.1f - d)), Edge(d));
            });
        }

        // ---- The bezel

        private static void Bezel(System.Numerics.Vector4[] canvas)
        {
            var centre = new System.Numerics.Vector2(CentreX, CentreY);
            Fill(canvas, CentreX - BezelRadius - 7, CentreY - BezelRadius - 5, CentreX + BezelRadius + 7, CentreY + BezelRadius + 8,
                (ref System.Numerics.Vector4 under, System.Numerics.Vector2 p) =>
            {
                float cast = System.Numerics.Vector2.Distance(p, centre + new System.Numerics.Vector2(1.5f, 3)) - BezelRadius;
                if (under.W > 0) Over(ref under, Ink, .55f * Smooth(1 - cast / 5) * under.W);
                var off = p - centre;
                float r = off.Length();
                if (r > BezelRadius + 1) return;
                float facing = System.Numerics.Vector2.Dot(off / Math.Max(r, .01f), Light);
                var colour = Rgb(0x12191C) * (.9f + .5f * Clamp(-facing));
                if (r > 65)
                {
                    float bead = (r - 68.4f) / 3.2f;
                    float glint = .1f * MathF.Cos(MathF.Atan2(off.Y, off.X) * 4 + .6f);
                    colour = Brass(.5f + .24f * facing + .34f * facing * bead + .18f * (1 - bead * bead) + glint);
                    colour = System.Numerics.Vector3.Lerp(colour, Ink, Math.Max(Edge(r - 65.6f), Edge(70.9f - r)));
                }
                else if (r < BallRadius + 2.4f)
                    colour = System.Numerics.Vector3.Lerp(colour, Brass(.45f - .4f * facing), Edge(BallRadius + .8f - r) * Edge(r - BallRadius - 2.2f));
                Over(ref under, colour, Edge(r - BezelRadius));

                // Bank marks. The pointer that rides on the ball reads against these.
                if (off.Y >= 0 || r < BallRadius + 2 || r > 65) return;
                float angle = MathF.Atan2(off.X, -off.Y) * (180 / MathF.PI);
                for (int mark = -45; mark <= 45; mark += 15)
                {
                    float side = MathF.Abs(angle - mark) * MathF.PI / 180 * r;
                    bool main = mark % 45 == 0;
                    float reach = main ? 58.8f : 60.6f;
                    Over(ref under, Rgb(0xFFDC8D), Edge(side - (main ? 1.2f : .75f)) * Edge(reach - r) * Edge(r - 64.6f));
                }
            });
            // Fixed zero-bank index, facing the moving pointer on the ball.
            var top = centre - new System.Numerics.Vector2(0, BezelRadius);
            Fill(canvas, top.X - 9, top.Y - 6, top.X + 9, top.Y + 9, (ref System.Numerics.Vector4 under, System.Numerics.Vector2 p) =>
            {
                var q = p - top;
                float d = Math.Max(-q.Y - 5, Math.Max(Math.Abs(q.X) - 7, Math.Abs(q.X) + q.Y - 8));
                var face = Brass((q.X < 0 ? .9f : .6f) - q.Y * .035f);
                Over(ref under, System.Numerics.Vector3.Lerp(Ink, face, Edge(d + 1)), Edge(d));
            });
        }
    }
}
