using UnityEngine;

/// <summary>
/// Poses the tackled runner's body in code, over his (slowing, then frozen) animation; ChaseDownTackle calls
/// ApplyPose each frame:
///  - waist bend (where he's being held),
///  - legs: from his own stride, buckling (knees bent, shins folding back), to straight back behind him on the turf,
///  - both arms curled up protecting the ball: ball tucked into the middle of his chest, other hand over it.
/// </summary>
public class TackledPose : MonoBehaviour
{
    Animator animator;
    Transform[] spine;
    Transform leftUpperLeg, leftLowerLeg, leftFoot, rightUpperLeg, rightLowerLeg, rightFoot;
    Transform leftUpperArm, leftLowerArm, leftHand, rightUpperArm, rightLowerArm, rightHand;
    float nextBoneSearch;

    [Tooltip("Seconds for his arms to curl up round the ball from wherever they were at the hit.")]
    public float curlSeconds = 0.18f;
    // His arms as they were at the moment of the hit (posed by his own catch / run code, which stops at the
    // tackle): the curl starts from here, not from the bare animation pose (that one-frame jump was the arm
    // snapping out to the side).
    Transform[] heldBones;
    Quaternion[] heldRotations;
    float captureTime = -1f;

    /// <summary>Call at the moment of the hit, before anything re-poses him.</summary>
    public void CaptureArms()
    {
        nextBoneSearch = 0f;
        if (!FindBones() || leftUpperArm == null || rightUpperArm == null)
        {
            return;
        }
        heldBones = new[] { leftUpperArm.parent, leftUpperArm, leftLowerArm, leftHand, rightUpperArm.parent, rightUpperArm, rightLowerArm, rightHand };
        heldRotations = new Quaternion[heldBones.Length];
        for (int i = 0; i < heldBones.Length; i++)
        {
            if (heldBones[i] != null)
            {
                heldRotations[i] = heldBones[i].localRotation;
            }
        }
        captureTime = Time.time;
    }

    /// <param name="legWeight">How much the legs follow the pose rather than his own stride (0..1).</param>
    /// <param name="legBend">0 = legs straight along his body, 1 = knees fully buckled (shins folded back).</param>
    /// <param name="tuck">Left arm tucking the ball in (0..1).</param>
    /// <param name="brace">Right arm reaching out ahead to break the fall (0..1).</param>
    /// <param name="fallDirection">Horizontal: the way he's going down (kept for callers; the arms now stay curled round the ball).</param>
    public void ApplyPose(float weight, float waistBendDegrees, float legWeight, float legBend, float tuck, float brace, float height, Vector3 fallDirection)
    {
        if (!FindBones())
        {
            return;
        }
        Vector3 right = transform.right, up = transform.up, forward = transform.forward;

        float perBone = waistBendDegrees * weight / Mathf.Max(1, spine.Length);
        foreach (Transform bone in spine)
        {
            Turn(bone, Quaternion.AngleAxis(perBone, right));
        }

        PoseLeg(leftUpperLeg, leftLowerLeg, leftFoot, -1f, legBend, weight * legWeight, height, right, up, forward);
        PoseLeg(rightUpperLeg, rightLowerLeg, rightFoot, 1f, legBend * 0.8f, weight * legWeight, height, right, up, forward);

        if (rightUpperArm != null && leftUpperArm != null && rightLowerArm != null && leftLowerArm != null && rightHand != null && leftHand != null)
        {
            // Start from his arms as they were at the hit and curl them in from there, smoothly.
            float armWeight = weight;
            if (captureTime >= 0f && heldBones != null)
            {
                float curl = Mathf.SmoothStep(0f, 1f, (Time.time - captureTime) / Mathf.Max(0.02f, curlSeconds));
                for (int i = 0; i < heldBones.Length; i++)
                {
                    if (heldBones[i] == null)
                    {
                        continue;
                    }
                    bool shoulder = i == 0 || i == 4;
                    heldBones[i].localRotation = shoulder
                        ? Quaternion.Slerp(heldRotations[i], heldBones[i].localRotation, curl) // shoulders settle back
                        : heldRotations[i];
                }
                armWeight = curl;
            }
            float armLength = Vector3.Distance(rightUpperArm.position, rightLowerArm.position) + Vector3.Distance(rightLowerArm.position, rightHand.position);
            // Both arms curled up to protect the ball (as in the reference): the ball (in his left hand) pulled in
            // tight to the middle of his chest, his right hand clamped over it, elbows tucked in to his sides.
            Vector3 shoulders = 0.5f * (leftUpperArm.position + rightUpperArm.position);
            Vector3 chest = shoulders - up * (0.35f * armLength) + forward * (0.3f * armLength);
            Vector3 ballHand = chest - right * (0.05f * armLength);
            Vector3 coverHand = chest + forward * (0.12f * armLength) + right * (0.05f * armLength) + up * (0.05f * armLength);
            ManCoverageCB.SolveArm(leftUpperArm, leftLowerArm, leftHand, ballHand,
                leftUpperArm.position + (-right * 0.35f - up * 0.9f - forward * 0.2f) * armLength, armWeight * tuck);
            ManCoverageCB.SolveArm(rightUpperArm, rightLowerArm, rightHand, coverHand,
                rightUpperArm.position + (right * 0.35f - up * 0.9f - forward * 0.2f) * armLength, armWeight * Mathf.Max(tuck, brace));
        }
    }

    void PoseLeg(Transform upper, Transform lower, Transform foot, float side, float bend, float weight, float height,
        Vector3 right, Vector3 up, Vector3 forward)
    {
        if (upper == null || lower == null || foot == null || weight < 0.001f)
        {
            return;
        }
        float legLength = Vector3.Distance(upper.position, lower.position) + Vector3.Distance(lower.position, foot.position);
        Vector3 straight = upper.position - up * (0.98f * legLength) + right * (side * 0.03f * height);
        // Buckled: knees driven forward and down, shins folded back under him (about a right angle at the knee).
        Vector3 folded = upper.position - up * (0.98f * legLength - 0.25f * height) - forward * (0.32f * height)
                         + right * (side * 0.04f * height);
        Vector3 kneeHint = upper.position + (forward * 1f - up * 0.5f) * legLength;
        ManCoverageCB.SolveArm(upper, lower, foot, Vector3.Lerp(straight, folded, bend), kneeHint, weight);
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
        if (leftUpperLeg != null && rightUpperLeg != null && spine != null)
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
            Transform s1 = animator.GetBoneTransform(HumanBodyBones.Spine);
            Transform s2 = animator.GetBoneTransform(HumanBodyBones.Chest);
            spine = System.Array.FindAll(new[] { s1, s2 }, b => b != null);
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
        if (leftUpperLeg == null)
        {
            Transform lowerBack = Find("LowerBack"), s = Find("Spine");
            spine = System.Array.FindAll(new[] { lowerBack, s }, b => b != null);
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
        return leftUpperLeg != null && rightUpperLeg != null && spine != null;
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
