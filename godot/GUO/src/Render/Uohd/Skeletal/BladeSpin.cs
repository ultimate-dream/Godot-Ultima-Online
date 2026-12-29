// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Numerics;

namespace GUO.Renderer.Uohd.Skeletal
{
    internal struct BladeClock
    {
        private uint _started;
        private int? _phase;

        internal int Step(uint now, int facing, AnimationClip clip, AnimationClip cycle, int low)
        {
            const int samples = BladeSpin.Samples;
            if (!_phase.HasValue)
            {
                // The five stored facings are consecutive blocks of the
                // same spin, starting either at zero or half a turn later.
                int direction = (facing & 15) / 2;
                int block = Math.Min(direction, 8 - direction);
                int first = MathF.Abs(Quaternion.Dot(Start(clip), Start(cycle))) < .7071f ? 5 : 0;
                _phase = (first + block * clip.FrameCount) % cycle.FrameCount;
                _started = now;
            }
            // Keep this offset through turns and action changes.
            ulong elapsed = unchecked(now - _started);
            ulong steps = elapsed * (int)AnimationClip.FPS * samples / 1000;
            return (int)((steps + (ulong)(_phase.Value * samples)) % (ulong)(cycle.FrameCount * samples));

            Quaternion Start(AnimationClip source)
            {
                foreach (var channel in source.Channels)
                    if (channel.Node == low && channel.Rotations is { Length: > 0 })
                        return channel.Rotations[0];
                return Quaternion.Identity;
            }
        }
    }

    // 574's walk contains one complete revolution. Other groups cut that
    // motion short, down to a single frame for the stand. The two rotor
    // joints use their own loop, leaving the root on the action clock.
    internal readonly record struct BladeSpin(AnimationClip Cycle, int Low, int High, int Subframe)
    {
        internal const int Samples = 8;

        internal static BladeSpin For(GltfModel body, ref BladeClock clock, uint ticks, int facing, AnimationClip clip)
        {
            if (!body.Clips.TryGetValue(0, out var cycle) || cycle.FrameCount != 10 ||
                !body.Skeleton.Index.TryGetValue("spin_low", out int low) ||
                !body.Skeleton.Index.TryGetValue("spin_high", out int high))
                return default;

            int step = clock.Step(ticks, facing, clip, cycle, low);
            return new(cycle, low, high, step);
        }

        internal void Apply(Skeleton skeleton, Matrix4x4[] locals, Matrix4x4[] scratch)
        {
            float frame = Subframe / (float)Samples;
            Cycle.Sample(skeleton, frame, scratch, loop: true);
            locals[Low] = scratch[Low];
            locals[High] = scratch[High];
        }
    }
}
