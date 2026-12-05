using UnityEngine;

/// <summary>
/// Poses the tackler's body in code, over whatever his Animator plays: ChaseDownTackle works out where his feet and
/// hands go each frame and calls ApplyPose. Legs and arms are two-bone IK (hip-knee-ankle, shoulder-elbow-wrist,
/// knees bending forward, elbows out and down); the spine bends and the head turns on top of the animated pose.
/// </summary>
public class TackleAnimation : MonoBehaviour
{
    Animator animator;
    Transform hips, head, neck;
    Transform[] spine;
    Transform leftUpperLeg, leftLowerLeg, leftFoot, rightUpperLeg, rightLowerLeg, rightFoot;
    Transform leftUpperArm, leftLowerArm, leftHand, rightUpperArm, rightLowerArm, rightHand;
    Transform chest;
    float nextBoneSearch;

    /// <summary>Where his chest (sternum) is relative to his pivot, as posed last frame (world vector).</summary>
    public Vector3 ChestOffset { get; private set; }
    public bool HasChestOffset { get; private set; }

    /// <summary>
    /// Poses him for this frame (call from LateUpdate). Feet and hands are world positions; spine bend and head
    /// angles are degrees (head across: + turns to his right); elbow squeeze 0 = out wide, 1 = tight to his sides.
    /// </summary>
    public void ApplyPose(float weight, float spineBendDegrees, float headUpDegrees, float headAcrossDegrees,
        Vector3 leftFootTarget, Vector3 rightFootTarget, Vector3 leftHandTarget, Vector3 rightHandTarget, float elbowSqueeze,
        Vector3 bendToward = default(Vector3), float bendTowardWeight = 0f)
    {
        // (bendToward: a world direction - the way the tackle is driving - that his knees and elbows point along,
        // blended in by bendTowardWeight; otherwise knees bend forward/down and elbows out and down.)
        if (!FindBones())
        {
            return;
        }
        Vector3 right = transform.right, up = transform.up, forward = transform.forward;

        float perBone = spineBendDegrees * weight / Mathf.Max(1, spine.Length);
        foreach (Transform bone in spine)
        {
            Turn(bone, Quaternion.AngleAxis(perBone, right));
        }
        Transform headBone = neck != null ? neck : head;
        if (headBone != null)
        {
            Turn(headBone, Quaternion.AngleAxis(headAcrossDegrees * weight, up) * Quaternion.AngleAxis(-headUpDegrees * weight, right));
        }

        PoseLeg(leftUpperLeg, leftLowerLeg, leftFoot, leftFootTarget, weight, up, forward, bendToward, bendTowardWeight);
        PoseLeg(rightUpperLeg, rightLowerLeg, rightFoot, rightFootTarget, weight, up, forward, bendToward, bendTowardWeight);

        if (leftUpperArm != null && rightUpperArm != null && leftLowerArm != null && rightLowerArm != null && leftHand != null && rightHand != null)
        {
            float armLength = Vector3.Distance(leftUpperArm.position, leftLowerArm.position) + Vector3.Distance(leftLowerArm.position, leftHand.position);
            float outward = 1f - 0.6f * elbowSqueeze;
            Vector3 elbowsDown = -up * (0.6f + 0.6f * elbowSqueeze);
            Vector3 leftElbow = (-right * outward + elbowsDown - forward * 0.3f).normalized;
            Vector3 rightElbow = (right * outward + elbowsDown - forward * 0.3f).normalized;
            if (bendTowardWeight > 0f && bendToward.sqrMagnitude > 1e-6f)
            {
                Vector3 drive = bendToward.normalized;
                leftElbow = Vector3.Slerp(leftElbow, (drive - right * 0.35f).normalized, bendTowardWeight);
                rightElbow = Vector3.Slerp(rightElbow, (drive + right * 0.35f).normalized, bendTowardWeight);
            }
            ManCoverageCB.SolveArm(leftUpperArm, leftLowerArm, leftHand, leftHandTarget, leftUpperArm.position + leftElbow * armLength, weight);
            ManCoverageCB.SolveArm(rightUpperArm, rightLowerArm, rightHand, rightHandTarget, rightUpperArm.position + rightElbow * armLength, weight);
        }

        if (chest != null)
        {
            ChestOffset = chest.position - transform.position;
            HasChestOffset = true;
        }
    }

    void PoseLeg(Transform upper, Transform lower, Transform foot, Vector3 target, float weight, Vector3 up, Vector3 forward,
        Vector3 bendToward, float bendTowardWeight)
    {
        if (upper == null || lower == null || foot == null)
        {
            return;
        }
        float legLength = Vector3.Distance(upper.position, lower.position) + Vector3.Distance(lower.position, foot.position);
        Vector3 knee = (forward * 1f - up * 0.3f).normalized;
        if (bendTowardWeight > 0f && bendToward.sqrMagnitude > 1e-6f)
        {
            knee = Vector3.Slerp(knee, bendToward.normalized, bendTowardWeight);
        }
        Vector3 kneeHint = upper.position + knee * legLength;
        ManCoverageCB.SolveArm(upper, lower, foot, target, kneeHint, weight);
    }

    // Additive turns on top of the animation (spine bend, head). With his Animator stopped (speed 0) the bones
    // may not be re-posed each frame, so a turn re-applied every frame would pile up and keep spinning him (the
    // "owl neck"). Each turn is therefore undone before it's re-applied, when the animation didn't reset it.
    readonly System.Collections.Generic.Dictionary<Transform, (Quaternion before, Quaternion after)> turned =
        new System.Collections.Generic.Dictionary<Transform, (Quaternion before, Quaternion after)>();

    void Turn(Transform bone, Quaternion worldTurn)
    {
        if (turned.TryGetValue(bone, out var last) && Quaternion.Angle(bone.localRotation, last.after) < 0.01f)
        {
            bone.localRotation = last.before;
        }
        Quaternion before = bone.localRotation;
        bone.rotation = worldTurn * bone.rotation;
        turned[bone] = (before, bone.localRotation);
    }

    bool FindBones()
    {
        if (hips != null && leftUpperLeg != null && rightUpperLeg != null && spine != null && spine.Length > 0)
        {
            return true;
        }
        if (Time.time < nextBoneSearch)
        {
            return false;
        }
        nextBoneSearch = Time.time + 0.5f;
        if (animator == null)
        {
            animator = GetComponent<Animator>();
        }
        if (animator != null && animator.isHuman && animator.avatar != null)
        {
            hips = animator.GetBoneTransform(HumanBodyBones.Hips);
            Transform s1 = animator.GetBoneTransform(HumanBodyBones.Spine);
            Transform s2 = animator.GetBoneTransform(HumanBodyBones.Chest);
            Transform s3 = animator.GetBoneTransform(HumanBodyBones.UpperChest);
            spine = System.Array.FindAll(new[] { s1, s2, s3 }, b => b != null);
            chest = s3 != null ? s3 : (s2 != null ? s2 : s1);
            neck = animator.GetBoneTransform(HumanBodyBones.Neck);
            head = animator.GetBoneTransform(HumanBodyBones.Head);
            leftUpperLeg = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            leftLowerLeg = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            rightUpperLeg = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            rightLowerLeg = animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            leftUpperArm = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            leftLowerArm = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            leftHand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            rightUpperArm = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            rightLowerArm = animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
            rightHand = animator.GetBoneTransform(HumanBodyBones.RightHand);
        }
        if (hips == null || leftUpperLeg == null)
        {
            // UMA's standard skeleton names
            hips = Find("Hips");
            Transform lowerBack = Find("LowerBack"), s = Find("Spine"), s1 = Find("Spine1");
            spine = System.Array.FindAll(new[] { lowerBack, s, s1 }, b => b != null);
            chest = s1 != null ? s1 : s;
            neck = Find("Neck");
            head = Find("Head");
            leftUpperLeg = Find("LeftUpLeg");
            leftLowerLeg = Find("LeftLeg");
            leftFoot = Find("LeftFoot");
            rightUpperLeg = Find("RightUpLeg");
            rightLowerLeg = Find("RightLeg");
            rightFoot = Find("RightFoot");
            leftLowerArm = Find("LeftForeArm");
            leftUpperArm = leftLowerArm != null ? leftLowerArm.parent : null;
            leftHand = Find("LeftHand");
            rightLowerArm = Find("RightForeArm");
            rightUpperArm = rightLowerArm != null ? rightLowerArm.parent : null;
            rightHand = Find("RightHand");
        }
        return hips != null && leftUpperLeg != null && rightUpperLeg != null && spine != null && spine.Length > 0;
    }

    Transform Find(string boneName)
    {
        foreach (Transform child in GetComponentsInChildren<Transform>(true))
        {
            if (child.name == boneName)
            {
                return child;
            }
        }
        return null;
    }
}
