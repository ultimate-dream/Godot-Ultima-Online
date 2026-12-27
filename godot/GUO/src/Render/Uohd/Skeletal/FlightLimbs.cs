// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Numerics;

namespace GUO.Renderer.Uohd.Skeletal;

// Actions 230 and 233 already carry the original flying run's body and wing motion.
// Change the limb carriage in that body frame, before banking and pitching the rig.
internal static class FlightLimbs
{
    internal static float Weight(in FlightPose pose)
    {
        // Takeoff leaves the ground on key 3. Blend the same correction through
        // the airborne endpoints of both clips, including an interrupted flare.
        float launch = pose.LaunchFrame < 0 ? 1 : Ease((pose.LaunchFrame - 3) / 3);
        float landing = pose.Action == FlightPose.Land ? pose.Flare * Ease(pose.Frame / 4) : 0;
        return launch * (1 - landing) * pose.Weight * pose.Tuck;
    }

    private static float Ease(float t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    internal static void Apply(Skeleton rig, Matrix4x4[] local, Matrix4x4[] world, in FlightPose pose)
    {
        float weight = Weight(pose);
        if (weight <= 0) return;
        float climb = Ease(pose.Pitch / 70);
        float dive = Ease(-pose.Pitch / 70);
        bool trailing = rig.TrailingFlightLegs;
        if (rig.Index.ContainsKey("Fore_Foot_L"))
        {
            // Fold the wrists under the breast. On a pull-up the hind legs
            // open to catch the weight; in a dive the toes trail the hocks.
            float hip = 5 + 5 * dive - 18 * climb;
            float narrow = 4 + 2 * dive - 4 * climb;
            float wrist = -6 - 5 * dive + 13 * climb;
            float curl = 48 + 22 * dive - 38 * climb;
            // Older clips point the hind toes forward. On the new clips the
            // artist has already extended them, so counter the hip pitch and
            // preserve the gap between the inside claw and the moving tail.
            float foreCurl = curl;
            if (trailing)
            {
                hip = 4 * dive - 9 * climb;
                narrow = -1 + dive - 3 * climb;
                curl = -hip + 3 * dive - 7 * climb;
                wrist = -3 * dive + 7 * climb;
                foreCurl = 5 * dive - 9 * climb;
            }
            Bend("Fore_Foot_L", foreCurl);
            Bend("Fore_Foot_R", foreCurl);
            Bend("Fore_Shin_L", wrist);
            Bend("Fore_Shin_R", wrist);
            Bend("Hind_Foot_L", curl);
            Bend("Hind_Foot_R", curl);
            Bend("Hind_Thigh_L", hip, narrow);
            Bend("Hind_Thigh_R", hip, -narrow);
        }
        else if (rig.Index.ContainsKey("Bone_029"))
        {
            // Keep some of the stagger in the original hand tracks. Let the
            // arms open on climbs and sweep close on a dive.
            float sweep = weight * (trailing ? .32f + .32f * dive - .18f * climb : .82f + .14f * dive - .22f * climb);
            Arm("Bone_022", "Bone_021", "Bone_020", 1);
            Arm("Bone_026", "Bone_025", "Bone_024", -1);
            // Unfold the daemon's zigzag knee without lowering its trailing foot.
            float bend = trailing ? 5 * dive - 6 * climb : 18 + 8 * dive - 14 * climb;
            // Work from the toe back so every additive bend uses the original parent.
            Bend("Bone_013", bend * 1.2f);
            Bend("Bone_017", bend * 1.2f);
            Bend("Bone_014", -bend * 1.5f);
            Bend("Bone_018", -bend * 1.5f);
            Bend("Bone_015", bend * .48f);
            Bend("Bone_019", bend * .48f);

            void Arm(string shoulder, string elbow, string hand, float side)
            {
                if (!rig.Index.TryGetValue(shoulder, out int root) ||
                    !rig.Index.TryGetValue(elbow, out int mid) ||
                    !rig.Index.TryGetValue(hand, out int end)) return;
                System.Numerics.Vector3 target = world[root].Translation + new System.Numerics.Vector3(side * .17f, -.54f + .23f * dive, -1.20f - .36f * dive);
                System.Numerics.Vector3 pole = new(side * .7f, .3f, -.7f);
                LimbPose.Reach(rig, local, world, root, mid, end, -1, target, pole, default, sweep);
            }
        }
        else return;

        rig.Globals(local, world);

        void Bend(string joint, float degrees, float yaw = 0)
        {
            float radians = weight * MathF.PI / 180;
            if (rig.Index.TryGetValue(joint, out int i))
                LimbPose.Rotate(rig, local, world, i, Quaternion.CreateFromYawPitchRoll(
                    yaw * radians, degrees * radians, 0));
        }
    }
}
