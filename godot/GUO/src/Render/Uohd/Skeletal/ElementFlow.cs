// SPDX-License-Identifier: BSD-2-Clause
using System;
using Point3 = System.Numerics.Vector3;

namespace GUO.Renderer.Uohd.Skeletal;

// Matches the bind-space fields of ClassicUO's ElementFlow.fxh. Match the
// chart revision as well as the body so replacement meshes keep their paint.
internal readonly record struct ElementFlow(ElementFlow.Kind Technique, int Tick = 0)
{
    internal enum Kind { None, Vapour, Flame, Current, Corona, Vortex }

    internal static ElementFlow FromChart(int body, string revision) => (revision, body) switch
    {
        ("elementals_stage1", 13) => new(Kind.Vapour),
        ("elementals_stage1", 15) => new(Kind.Flame),
        ("elementals_stage1", 16) => new(Kind.Current),
        ("spirits_1", 58) => new(Kind.Corona),
        _ => default
    };

    internal ElementFlow ForAlias(int body) => Technique == Kind.Vapour && body == 164 ? new(Kind.Vortex) : this;
    internal bool Vortex => Technique == Kind.Vortex;
    internal bool Translucent => Technique is Kind.Vapour or Kind.Vortex or Kind.Flame or Kind.Current;
    internal bool Active => Technique != Kind.None;
    internal bool CutsFlames => Technique == Kind.Flame;
    internal ElementFlow ForSurface(bool textured, uint milliseconds) =>
        !Active || textured == (Technique == Kind.Corona) ? default :
            new(Technique, (int)(milliseconds % 2000 * 24 / 1000));

    // CUSTOM0.w packs the technique and the exact integer tick for world.gdshader.
    internal float Code => (int)Technique * 64 + Tick;

    // The CPU owns coverage, picking and depth. Discard before writing depth
    // so a cool gap reveals any other plume behind this one.
    internal bool Discard(Point3 p)
    {
        float h = p.Y;
        if (h <= .35f || h >= 1.4f && h <= 2.94f) return false;
        float edge = h < 1.4f ? Smooth(.35f, 1.08f, h) : Smooth(2.94f, 3.23f, h);
        float t = Tick * (MathF.Tau / 48);
        float column = 14 * p.X + 9 * p.Z + 1.5f * MathF.Sin(6*h - 4*t + p.Z*5);
        float heat = .46f * MathF.Sin(column - 2*t + 3*h)
                   + .34f * MathF.Sin(13*h - 7*t - 1.3f*column + p.X*7)
                   + .20f * MathF.Sin(23*h - 11*t + p.Z*18 + p.X*13);
        return edge * (.69f - .52f * heat) > .84f;

        static float Smooth(float a, float b, float x)
        {
            float s = Math.Clamp((x - a) / (b - a), 0, 1);
            return s * s * (3 - 2 * s);
        }
    }

    // Displace only the named envelope joints. Applying drift to the
    // collapsed summon/attack particles would revive them during idle.
    // Deform the envelope in model metres after skinning. No vertical
    // displacement at ground level and no translation of the torso or hands.
    internal Point3 Drift(Point3 p, string joint, float t)
    {
        static float Ramp(float a, float b, float x)
        {
            float k = Math.Clamp((x - a) / (b - a), 0f, 1f);
            return k * k * (3 - 2 * k);
        }

        float h = p.Y;
        if (CutsFlames)
        {
            if (!joint.StartsWith("lick_", StringComparison.Ordinal) &&
                !joint.StartsWith("crown_", StringComparison.Ordinal)) return default;
            float tip = Ramp(2.42f, 3.25f, h) + Ramp(.13f, 1.05f, h) * (1 - Ramp(1.05f, 1.45f, h));
            float roll = 5 * p.X + 3 * p.Z + 4 * h - 3 * t;
            // Roll free flame tips around the slower lift at the base.
            float curl = MathF.Sin(7 * h + 6 * p.Z - 5 * t);
            return tip * new Point3(.109f * MathF.Sin(roll) + .033f * curl,
                .095f * MathF.Sin(roll + t) + .026f * curl,
                .078f * MathF.Cos(roll + 2 * p.Z));
        }
        if (h >= 1.41f) return default;
        if (Technique == Kind.Current)
        {
            if (joint != "mound" && !joint.StartsWith("crest_", StringComparison.Ordinal) &&
                !joint.StartsWith("drop_", StringComparison.Ordinal)) return default;
            float r = MathF.Sqrt(p.X * p.X + p.Z * p.Z);
            float wave = MathF.Sin(7 * r - 3 * t + 2 * p.X) + .55f * MathF.Sin(6 * p.Z + 2 * t);
            float rim = Ramp(.22f, 1.25f, r) * (1 - Ramp(.22f, .85f, h));
            return rim * new Point3(.067f * p.X * wave, .036f * Ramp(.02f, .26f, h) * wave,
                .063f * p.Z * wave + .04f * MathF.Cos(t + 4 * p.X));
        }
        // The funnel bows between its contact point and the rib cage. Pin
        // the end of the funnel so the vortex rolls around a stable root.
        if (!joint.StartsWith("spin_", StringComparison.Ordinal) &&
            !joint.StartsWith("wisp_", StringComparison.Ordinal)) return default;
        float bend = Ramp(0, .42f, h) * (1 - Ramp(.54f, 1.41f, h));
        float angle = 4.7f * h + (Vortex ? 3 : 2) * t;
        float swell = .079f * MathF.Sin(8 * h - 3 * t + 2 * p.X);
        return bend * new Point3(.142f * MathF.Sin(angle) + p.X * swell, 0,
            .121f * MathF.Cos(angle) + p.Z * swell);
    }
}
