// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace GUO.Renderer.Uohd.Skeletal;

// Use the pads and underside of the tail as contact probes. Joint origins
// alone are above the scales, particularly on the thick end of the tail.
internal sealed class CreaturePlant
{
    private static readonly ConditionalWeakTable<GltfModel, CreaturePlant> Models = new();
    private static readonly string[] Dragon = ["Fore_Foot_L", "Fore_Foot_R", "Hind_Foot_L", "Hind_Foot_R"];
    private static readonly string[] Daemon = ["Bone_012", "Bone_016"];
    private static readonly string[] Gargoyle = ["footl", "footr"];

    private static string[] Feet(Skeleton rig) => rig.Index.ContainsKey(Dragon[0]) ? Dragon :
        rig.Index.ContainsKey(Gargoyle[0]) ? Gargoyle : Daemon;
    private readonly record struct Contact(int Joint, System.Numerics.Vector3[] Points);
    private readonly Contact[] _feet, _tail;

    private CreaturePlant(GltfModel model)
    {
        var rig = model.Skeleton;
        var probes = new Dictionary<int, List<System.Numerics.Vector3>>();
        var feet = Feet(rig);
        string[] tail = ["Tail1", "Tail2", "Tail3", "Tail4", "Tail5", "Tail6", "Tail7"];
        foreach (string name in feet) Register(name);
        foreach (string name in tail) Register(name);
        foreach (var mesh in model.Meshes)
        {
            if (mesh.Influences == 0) continue;
            for (int i = 0; i < mesh.Positions.Length; i++)
            {
                int start = i * mesh.Influences, best = start;
                for (int j = start + 1; j < start + mesh.Influences; j++)
                    if (mesh.Weights[j] > mesh.Weights[best]) best = j;
                int joint = mesh.Joints[best];
                if (probes.TryGetValue(mesh.JointNodes[joint], out var points))
                    points.Add(System.Numerics.Vector3.Transform(mesh.Positions[i], mesh.InverseBind[joint]));
            }
        }
        _feet = Contacts(feet);
        _tail = Contacts(tail);

        void Register(string name)
        {
            if (rig.Index.TryGetValue(name, out int index)) probes[index] = new();
        }

        Contact[] Contacts(string[] names)
        {
            var result = new List<Contact>();
            foreach (string name in names)
                if (rig.Index.TryGetValue(name, out int index) && probes[index].Count > 0)
                    result.Add(new Contact(index, probes[index].ToArray()));
            return result.ToArray();
        }
    }

    private static float Lift(CreatureGround ground, Contact contact, Matrix4x4 pose, out System.Numerics.Vector3 lowest, bool tail = false)
    {
        float lift = -100;
        lowest = default;
        foreach (var point in contact.Points)
        {
            var p = System.Numerics.Vector3.Transform(point, pose);
            float delta = (tail ? ground.TailHeight(p) : ground.Height(p)) - p.Y;
            if (delta > lift) { lift = delta; lowest = p; }
        }
        return lift;
    }

    internal static float Weight(FlightPose pose, bool flying, bool perched)
    {
        if (pose.Action == 0) return flying ? 0 : 1;
        float t = pose.Action switch
        {
            FlightPose.Launch => 4 - pose.Frame,
            FlightPose.Land when !flying || perched => (pose.Frame - 2) / 2,
            _ => 0
        };
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    internal static void Apply(GltfModel model, CreatureGround ground, Matrix4x4[] local, Matrix4x4[] world, bool moving, float weight)
    {
        var plant = Models.GetValue(model, static m => new CreaturePlant(m));
        var rig = model.Skeleton;
        Span<float> lifts = stackalloc float[plant._feet.Length];
        float low = 0, high = 0;
        for (int i = 0; i < plant._feet.Length; i++)
        {
            var pad = plant._feet[i];
            float lift = Lift(ground, pad, world[pad.Joint], out _) + .012f;
            // Let swing feet clear the ground and unsupported feet hang over an edge.
            if (lift < -.6f || moving && lift < 0) lift = 0;
            lifts[i] = Math.Clamp(lift, -.5f, .65f) * weight;
            low = Math.Min(low, lifts[i]);
            high = Math.Max(high, lifts[i]);
        }
        float shift = Math.Clamp(low * .65f + high * .35f, -.28f, .23f);
        for (int i = 0; i < plant._feet.Length; i++)
        {
            int foot = plant._feet[i].Joint;
            int end = rig.Index.ContainsKey("footl") ? foot : rig.Parent[foot];
            if (end < 0 || rig.Parent[end] < 0) continue;
            int knee = rig.Parent[end], hip = rig.Parent[knee];
            if (hip < 0 || Math.Abs(lifts[i] - shift) < .001f) continue;
            Plant(rig, local, world, hip, knee, end, lifts[i] - shift);
        }
        // Work from root to tip so each bend carries all later links. Rotate
        // around the horizontal tangent's perpendicular, preserving lengths.
        foreach (var segment in plant._tail)
        {
            int joint = segment.Joint, parent = rig.Parent[joint];
            if (parent < 0) continue;
            world[joint] = local[joint] * world[parent];
            float lift = Lift(ground, segment, world[joint], out var p, tail: true) - shift + .015f;
            if (lift <= 0) continue;
            int pivot = rig.Names[parent].StartsWith("Tail", StringComparison.Ordinal) ? parent : joint;
            var turn = Raise(p - world[pivot].Translation, lift * weight);
            LimbPose.Rotate(rig, local, world, pivot, turn);
            if (pivot == parent) world[joint] = local[joint] * world[parent];
        }
        rig.Globals(local, world);
        foreach (int i in rig.Order) world[i].M42 += shift;
    }

    internal static System.Numerics.Quaternion Raise(System.Numerics.Vector3 lever, float lift)
    {
        var axis = System.Numerics.Vector3.Cross(lever, System.Numerics.Vector3.UnitY);
        if (axis.LengthSquared() < 1e-6f || lift <= 0) return System.Numerics.Quaternion.Identity;
        float length = lever.Length();
        float angle = MathF.Asin(Math.Clamp((lever.Y + lift) / length, -1, 1))
            - MathF.Asin(Math.Clamp(lever.Y / length, -1, 1));
        return System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.Normalize(axis), Math.Min(.45f, angle));
    }

    internal static void Plant(Skeleton rig, Matrix4x4[] local, Matrix4x4[] world, int hip, int knee, int end, float dy)
    {
        var original = world[end];
        var goal = original.Translation + System.Numerics.Vector3.UnitY * dy;
        var pole = world[knee].Translation - world[hip].Translation;
        LimbPose.Reach(rig, local, world, hip, knee, end, -1, goal, pole, default, 1);
        // Restore the pad's orientation without stretching an unreachable leg.
        original.Translation = world[end].Translation;
        if (Matrix4x4.Invert(world[knee], out var inverse)) local[end] = original * inverse;
    }
}
