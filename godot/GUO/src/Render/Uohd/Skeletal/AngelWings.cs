// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace GUO.Renderer.Uohd.Skeletal;

// Folded on the angel and on a grounded player. The flight controller supplies
// the phase, so a held glide does not keep beating the wings.
internal static class AngelWings
{
    private static readonly ConditionalWeakTable<GltfModel, GltfModel[]> Models = new();
    internal static int Frame(GUO.Game.GameObjects.Mobile wearer)
    {
        if (!wearer.Flight.Active) return 0;
        var motion = wearer.FlightMotion.Sample(Time.Ticks);
        float beat = MathF.Sin(motion.BeatFrame * MathF.Tau / 10) * motion.Power;
        return 6 + (int)MathF.Round(5 * Math.Clamp(beat + motion.Flare, -1, 1));
    }

    internal static GltfModel Model(GltfModel body, int frame)
    {
        var versions = Models.GetValue(body, static _ => new GltfModel[12]);
        return versions[frame] ??= Build(body.Skeleton, frame);
    }

    internal static void Bank(Skeleton rig, Matrix4x4[] globals, FlightPose flight, bool mirrored)
    {
        var lean = flight with { Pitch = Math.Clamp(flight.Pitch - 23, -70, 50) };
        var attitude = lean.Attitude(1.13f, mirrored);
        for (int i = 0; i < rig.Names.Length; i++) globals[i] *= attitude;
    }

    private static GltfModel Build(Skeleton rig, int frame)
    {
        int spine = rig.Index["spine_03"];
        Matrix4x4.Invert(rig.RestGlobal[spine], out var inverse);
        var points = new List<System.Numerics.Vector3>();
        var colors = new List<System.Numerics.Vector3>();
        var faces = new List<int>();
        bool folded = frame == 0;
        float lift = (frame - 6) * .095f;
        foreach (int side in new[] { -1, 1 })
        {
            if (folded)
            {
                FoldedWing(side, points, colors, faces);
                continue;
            }
            System.Numerics.Vector3 At(float reach, float drop, float depth)
            {
                float rise = .50f * MathF.Sin(2.42f * reach);
                return new(side * (.085f + 1.07f * reach), 1.42f + rise * .5f + lift * reach - .40f * drop,
                    -.085f - .10f * reach - .51f * drop - depth);
            }

            // Two overlapping fans. Each feather has a curved keel, rounded
            // shoulders, tapered tip and a closed reverse side.
            for (int row = 0; row < 2; row++)
            for (int j = 0; j < 12; j++)
            {
                float t = j / 11f, length = (.54f + .61f * t + .07f * MathF.Sin(4 * t)) * (row == 0 ? 1 : .57f);
                float span = .82f * t + (row == 0 ? 0 : .018f);
                int start = points.Count;
                void Add(float u, float delta, float offset)
                {
                    float x = span + u * (.25f * t + .05f) + .10f * MathF.Sin(3.14f * u) + delta;
                    points.Add(At(x, u * length, offset + row * .045f + .04f * MathF.Sin(MathF.PI * u)));
                    colors.Add(new System.Numerics.Vector3(1, .934f, .78f) * (.63f + .29f * u + .07f * row));
                }
                void Triangle(int a, int b, int c)
                {
                    faces.Add(start + a);
                    faces.Add(start + (side > 0 ? b : c));
                    faces.Add(start + (side > 0 ? c : b));
                }
                Add(-.01f, 0, 0);
                foreach (float u in new[] { .10f, .51f, .81f })
                {
                    float w = u > .8f ? .065f : .096f;
                    Add(u, -w, 0); Add(u, 0, .035f); Add(u, w, 0); Add(u, 0, -.033f);
                }
                Add(1, 0, 0);
                for (int k = 0; k < 4; k++)
                {
                    int a = 1 + k, b = 1 + (k + 1) % 4;
                    Triangle(0, b, a);
                    for (int r = 0; r <= 4; r += 4)
                    {
                        Triangle(a+r,b+r,b+r+4);
                        Triangle(a+r,b+r+4,a+r+4);
                    }
                    Triangle(a+8,b+8,13);
                }
            }
        }
        int n = points.Count;
        var mesh = new CpuSkinnedMesh {
            Name = "Angel wings", Positions = points.ToArray(), Indices = faces.ToArray(),
            BaseColor = colors.ToArray(), Ao = new float[n], Region = new byte[n],
            JointNames = ["spine_03"], JointNodes = [spine], InverseBind = [inverse],
            Influences = 1, Joints = new ushort[n], Weights = new float[n], Node = spine
        };
        Array.Fill(mesh.Ao, 1f);
        Array.Fill(mesh.Weights, 1f);
        mesh.Normals = CpuSkinnedMesh.ComputeNormals(mesh.Positions, mesh.Indices);
        return new GltfModel { IsAngelWings = true, Skeleton = rig, Meshes = { mesh } };
    }

    // One continuous mantle per side. The short scallops along the trailing
    // edge suggest the folded primaries without dozens of intersecting quills.
    private static void FoldedWing(int side, List<System.Numerics.Vector3> points, List<System.Numerics.Vector3> colors, List<int> faces)
    {
        const int sections = 14;
        int start = points.Count;
        void Triangle(int a, int b, int c)
        {
            faces.Add(start + a);
            faces.Add(start + (side > 0 ? b : c));
            faces.Add(start + (side > 0 ? c : b));
        }
        for (int i = 0; i <= sections; i++)
        {
            float t = i / (float)sections;
            float arch = MathF.Sin(t * MathF.PI);
            float crest = 1.48f + .44f * arch - .16f * t;
            float tip = 1.28f - .47f * t - (i % 2 == 1 ? .072f : 0);
            float width = .024f + .067f * arch;
            void Add(float h, float offset, float tone)
            {
                float sweep = (crest - h) * .24f;
                points.Add(new(side * (.064f + .315f*t + .06f*sweep), h, -.105f - .33f*t - sweep + offset));
                colors.Add(new System.Numerics.Vector3(1, .934f, .78f) * tone);
            }
            Add(crest, 0, .93f);
            Add(crest*.62f + tip*.38f, width, .78f);
            Add(tip, 0, .89f);
            Add(crest*.58f + tip*.42f, -width, .74f);
            if (i == 0) continue;
            for (int j = 0; j < 4; j++)
            {
                int a = (i-1)*4 + j, b = (i-1)*4 + (j+1)%4;
                Triangle(a, b, b+4);
                Triangle(a, b+4, a+4);
            }
        }
        int end = sections * 4;
        Triangle(0, 2, 1);
        Triangle(0, 3, 2);
        Triangle(end, end+1, end+2);
        Triangle(end, end+2, end+3);
    }
}
