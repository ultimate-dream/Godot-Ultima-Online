// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Numerics;
using GUO.Game.Scenes;
using GUO.Game.UI.Controls;
using GUO.Renderer;
using GUO.Renderer.Uohd;
using Color = GUO.Compat.Color;
using Art = GUO.Game.UI.Gumps.FlightGumpArt;

namespace GUO.Game.UI.Gumps
{
    // The horizon as the rider sees it. The gold wings stay fixed. Pitching up lowers the horizon,
    // and banking right tips it the other way, so the ground rises on the right.
    internal sealed class FlightAttitudeIndicator : Control
    {
        internal const int Radius = Art.BallRadius, Size = Radius * 2 + 2;
        internal const float PixelsPerDegree = 1.25f;
        private const float Settle = 70; // ms; the shard reports ten times a second

        private static System.Numerics.Vector4[] _glass;
        private readonly Color[] _pixels = new Color[Size * Size];
        private Godot.ImageTexture _texture;
        private float _roll, _pitch;
        private (int Roll, int Pitch)? _painted;
        private bool _started;

        internal FlightAttitudeIndicator()
        {
            Width = Height = PilotGump.Px(Size);
            // The panel under it takes the mouse, so a drag also works from here.
            AcceptMouseInput = false;
        }

        internal void Show(float roll, float pitch, float elapsed)
        {
            _roll = _started ? Ease(_roll, roll, elapsed) : roll;
            _pitch = _started ? Ease(_pitch, pitch, elapsed) : pitch;
            _started = true;
        }

        internal static float Ease(float from, float to, float elapsed) =>
            Math.Abs(to - from) < .1f ? to : to + (from - to) * MathF.Exp(-Math.Max(0, elapsed) / Settle);

        internal static void Paint(Color[] pixels, float roll, float pitch)
        {
            var glass = _glass ??= Glass();
            var (sin, cos) = MathF.SinCos(roll * (MathF.PI / 180));
            System.Numerics.Vector3 zenith = Art.Rgb(0x123F86), haze = Art.Rgb(0x8CCBEE), meadow = Art.Rgb(0x6FA544), wood = Art.Rgb(0x17351B);
            System.Numerics.Vector3 cream = Art.Rgb(0xFFF4CF), gold = Art.Rgb(0xFFD56A), ink = Art.Rgb(0x0A0F12);
            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                int i = y * Size + x;
                float dx = x + .5f - Size / 2f, dy = y + .5f - Size / 2f;
                float r = MathF.Sqrt(dx * dx + dy * dy), cover = Art.Edge(r - Radius);
                if (cover <= 0) { pixels[i] = default; continue; }

                // World axes: `along` the horizon and `below` it.
                float along = dx * cos - dy * sin, tilt = dx * sin + dy * cos;
                float below = tilt - pitch * PixelsPerDegree;
                var sky = System.Numerics.Vector3.Lerp(haze, zenith, MathF.Sqrt(Art.Clamp(-below / 72)));
                var land = System.Numerics.Vector3.Lerp(meadow, wood, MathF.Sqrt(Art.Clamp(below / 74)));
                if (below > 1)
                {
                    // Fields converge on the horizon.
                    float field = along / (below + 9) * 2.1f, near = MathF.Abs(field - MathF.Round(field));
                    float line = Art.Clamp(1.1f - near * (below + 9) / 2.1f) * Art.Clamp((below - 3) / 10);
                    land = System.Numerics.Vector3.Lerp(land, wood * .7f, line * .5f);
                }
                var colour = System.Numerics.Vector3.Lerp(sky, land, Art.Edge(-below));

                // Leave room for the bank pointer.
                float room = Art.Clamp((tilt + Radius - 14) / 3);
                for (int mark = 10; mark <= 30; mark += 10)
                {
                    float off = MathF.Abs(MathF.Abs(below) - mark * PixelsPerDegree), end = MathF.Abs(along) - (mark == 20 ? 15 : 9);
                    colour = System.Numerics.Vector3.Lerp(colour, ink, .55f * room * Art.Edge(off - 1.5f) * Art.Edge(end - 1));
                    colour = System.Numerics.Vector3.Lerp(colour, cream, .95f * room * Art.Edge(off - .55f) * Art.Edge(end));
                }
                colour = System.Numerics.Vector3.Lerp(colour, ink, .5f * Art.Edge(MathF.Abs(below) - 2));
                colour = System.Numerics.Vector3.Lerp(colour, cream, Art.Edge(MathF.Abs(below) - 1));

                // The bank pointer hangs from the sky side of the rim and ignores pitch.
                float depth = tilt + Radius - 1.5f, wide = MathF.Abs(along) - depth * .62f;
                float pointer = Math.Max(wide * .85f, depth - 9);
                colour = System.Numerics.Vector3.Lerp(colour, ink, Art.Edge(pointer - 1.3f));
                colour = System.Numerics.Vector3.Lerp(colour, gold, Art.Edge(pointer));

                var pixel = new System.Numerics.Vector4(colour, 1);
                var over = glass[i];
                pixel = over + pixel * (1 - over.W);
                pixels[i] = Art.Pack(pixel * cover);
            }
        }

        // Everything that stays still: the shaded rim, the reflection and the rider's gold wings.
        private static System.Numerics.Vector4[] Glass()
        {
            var glass = new System.Numerics.Vector4[Size * Size];
            Span<System.Numerics.Vector2> wing = [new(33, -3), new(25, 0), new(12, 0), new(6, 6), new(0, 1.5f)];
            for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                ref var pixel = ref glass[y * Size + x];
                var p = new System.Numerics.Vector2(x + .5f - Size / 2f, y + .5f - Size / 2f);
                float r = p.Length() / Radius;
                float shade = Art.Clamp((r - .72f) / .28f);
                Art.Over(ref pixel, Art.Rgb(0x04080C), .62f * shade * shade);
                float gloss = Art.Clamp(1 - System.Numerics.Vector2.Distance(p, new System.Numerics.Vector2(-19, -27)) / 34);
                Art.Over(ref pixel, System.Numerics.Vector3.One, .2f * gloss * gloss);

                var mirrored = new System.Numerics.Vector2(MathF.Abs(p.X), p.Y);
                float d = float.MaxValue;
                for (int i = 0; i + 1 < wing.Length; i++) d = Math.Min(d, Art.Segment(mirrored, wing[i], wing[i + 1]));
                Art.Over(ref pixel, Art.Rgb(0x1B0F06), .95f * Art.Edge(d - 2.9f));
                Art.Over(ref pixel, System.Numerics.Vector3.Lerp(Art.Rgb(0xFFF3B4), Art.Rgb(0xE59C2C), Art.Clamp((p.Y + 4) / 10)), Art.Edge(d - 1.5f));
            }
            return glass;
        }

        public override bool AddToRenderLists(RenderLists lists, int x, int y, ref float depth)
        {
            float layer = depth;
            lists.AddGumpNoAtlas(batcher =>
            {
                if (IsDisposed) return false;
                // Quarter-degree steps are finer than a pixel at the rim. A level glide costs nothing.
                var angles = ((int)MathF.Round(_roll * 4), (int)MathF.Round(_pitch * 4));
                if (_painted != angles)
                {
                    Paint(_pixels, angles.Item1 / 4f, angles.Item2 / 4f);
                    _texture = FlightGump.Upload(_texture, _pixels, Size, Size);
                    _painted = angles;
                }
                batcher.Draw(_texture, new GUO.Compat.Rectangle(x, y, Width, Height), ShaderHueTranslator.GetHueVector(0), layer);
                return true;
            });
            return base.AddToRenderLists(lists, x, y, ref depth);
        }

        public override void Dispose()
        {
            _texture?.Dispose();
            _texture = null;
            base.Dispose();
        }
    }
}
