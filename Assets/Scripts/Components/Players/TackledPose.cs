using UnityEngine;

/// <summary>
/// The receiver's body as he's dragged down (added by the CB when he wraps him up), posed in code over his frozen
/// animation:
///  - His knees buckle: the shins fold back under / behind him as he goes down, so he crumples rather than
///    falling like a plank, and he ends up on the turf with his knees bent and feet behind him.
///  - He bends a little at the waist (where he's being held).
///  - His free (right) arm comes down from the catch and reaches out ahead to break his fall; the left arm (the
///    ball is in his left hand) tucks the ball in to his chest.
/// Everything blends in over a fraction of a second and is relative to his own body and height.
/// </summary>
public class TackledPose : MonoBehaviour
{
    [Tooltip("Seconds for the pose to blend in from the moment he's wrapped up.")]
    public float blendInSeconds = 0.25f;
    [Tooltip("Seconds for his knees to fully buckle.")]
    public float kneeBuckleSeconds = 0.4f;
    [Tooltip("How far his feet fold back behind his hips (fraction of his height): more = knees bent further.")]
    public float feetBehind = 0.3f;
    [Tooltip("How far his feet come up towards his hips (fraction of his height).")]
    public float feetUp = 0.18f;
    [Tooltip("How far (degrees) he bends at the waist.")]
    public float waistBendDegrees = 20f;

    float height;
    float startTime = -1f;
    Animator animator;
    Transform[] spine;
    Transform leftUpperLeg, leftLowerLeg, leftFoot, rightUpperLeg, rightLowerLeg, rightFoot;
    Transform leftUpperArm, leftLowerArm, leftHand, rightUpperArm, rightLowerArm, rightHand;
    float nextBoneSearch;

    public void Begin(float playerHeight, Vector3 fallDirection)
    {
        height = playerHeight;
        startTime = Time.time;
    }

    void LateUpdate()
    {
        if (startTime < 0f || !FindBones())
        {
            return;
        }
        float t = Time.time - startTime;
        float weight = Mathf.SmoothStep(0f, 1f, t / Mathf.Max(0.01f, blendInSeconds));
        float buckle = Mathf.SmoothStep(0f, 1f, t / Mathf.Max(0.01f, kneeBuckleSeconds));
        Vector3 right = transform.right, up = transform.up, forward = transform.forward;

        // Waist bend.
        float perBone = waistBendDegrees * weight / Mathf.Max(1, spine.Length);
        foreach (Transform bone in spine)
        {
            bone.rotation = Quaternion.AngleAxis(perBone, right) * bone.rotation;
        }

        // Knees buckle: feet fold back and up behind the hips, knees pointing forward / down.
        PoseLeg(leftUpperLeg, leftLowerLeg, leftFoot, -1f, buckle, weight, right, up, forward);
        PoseLeg(rightUpperLeg, rightLowerLeg, rightFoot, 1f, buckle * 0.85f, weight, right, up, forward);

        // Arms: right reaches out ahead to break the fall, left tucks the ball in.
        if (rightUpperArm != null && leftUpperArm != null)
        {
            float armLength = Vector3.Distance(rightUpperArm.position, rightLowerArm.position) + Vector3.Distance(rightLowerArm.position, rightHand.position);
            Vector3 reach = rightUpperArm.position + (forward * 0.85f - up * 0.35f + right * 0.15f) * armLength;
            ManCoverageCB.SolveArm(rightUpperArm, rightLowerArm, rightHand, reach,
                rightUpperArm.position + (right * 0.6f - up * 0.6f - forward * 0.2f) * armLength, weight);
            Vector3 tuck = leftUpperArm.position + (forward * 0.35f - up * 0.5f + right * 0.3f) * armLength;
            ManCoverageCB.SolveArm(leftUpperArm, leftLowerArm, leftHand, tuck,
                leftUpperArm.position + (-right * 0.5f - up * 0.8f - forward * 0.3f) * armLength, weight);
        }
    }

    void PoseLeg(Transform upper, Transform lower, Transform foot, float side, float buckle, float weight, Vector3 right, Vector3 up, Vector3 forward)
    {
        if (upper == null || lower == null || foot == null)
        {
            return;
        }
        float legLength = Vector3.Distance(upper.position, lower.position) + Vector3.Distance(lower.position, foot.position);
        // Straight down under the hip, folding to behind and above the floor of the stance as the knees go.
        Vector3 straight = upper.position - up * (0.98f * legLength) + right * (side * 0.03f * height);
        Vector3 folded = upper.position - up * (0.98f * legLength - feetUp * height) - forward * (feetBehind * height)
                         + right * (side * 0.04f * height);
        Vector3 target = Vector3.Lerp(straight, folded, buckle);
        Vector3 kneeHint = upper.position + (forward * 1f - up * 0.5f) * legLength;
        ManCoverageCB.SolveArm(upper, lower, foot, target, kneeHint, weight);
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
