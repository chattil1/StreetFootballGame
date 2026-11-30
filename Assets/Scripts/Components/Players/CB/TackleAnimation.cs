using UnityEngine;

/// <summary>
/// A tackle, animated in code over whatever the Animator is playing (like the WR's procedural run arm swing).
/// ManCoverageCB adds it to the CB and calls Pose() from its LateUpdate once he makes the hit.
///
/// The tackle runs through three poses, blended smoothly into one another:
///  1. Strike (the hit, while he closes the last gap): hips sink, knees bend, chest bends forward to meet the
///     receiver, head up and across (to the side the runner is heading), hands shoot under the receiver's arms
///     with the elbows tight.
///  2. Drive (once he's wrapped him up and they start to go down): near leg (same side as his head) stepped
///     up under him, far leg driving out behind, chest still bent into the receiver, arms locked around his back
///     with the elbows squeezed in.
///  3. On the ground (once they've settled): chest relaxes onto him, both knees bent with the feet behind, arms
///     still wrapped.
///
/// Legs and arms are two-bone IK (hip-knee-ankle, shoulder-elbow-wrist) aimed at targets in the CB's own frame
/// (so they go down with him); the spine, neck and head are turned on top of the animated pose. Everything is
/// relative to the player's height, so it fits any size.
/// </summary>
public class TackleAnimation : MonoBehaviour
{
    [Header("Timing")]
    [Tooltip("Seconds to blend from his run into the tackle.")]
    public float blendInSeconds = 0.08f;
    [Tooltip("Seconds to blend from the drive into the on-the-ground pose once they've settled.")]
    public float groundBlendSeconds = 0.35f;

    [Header("Chest and head")]
    [Tooltip("How far (degrees) he bends forward at the waist and chest at the hit.")]
    public float strikeBendDegrees = 40f;
    [Tooltip("Forward bend (degrees) while driving the receiver to the ground.")]
    public float driveBendDegrees = 30f;
    [Tooltip("Forward bend (degrees) once they're on the ground.")]
    public float groundBendDegrees = 15f;
    [Tooltip("How far (degrees) his head turns across the receiver's body (to the side he's running towards).")]
    public float headAcrossDegrees = 30f;
    [Tooltip("How far (degrees) he keeps his head up against the forward bend (eyes up, not down).")]
    public float headUpDegrees = 25f;

    [Header("Legs (fractions of his height)")]
    [Tooltip("How far his hips sink at the hit (knees bend to match).")]
    public float strikeHipDrop = 0.12f;
    [Tooltip("How far his hips stay sunk while he drives.")]
    public float driveHipDrop = 0.06f;
    [Tooltip("How far back the far (driving) foot pushes out behind him.")]
    public float driveBackFoot = 0.5f;
    [Tooltip("How far forward the near foot steps up under the receiver.")]
    public float driveFrontFoot = 0.2f;
    [Tooltip("Half the width between his feet.")]
    public float stanceHalfWidth = 0.11f;

    [Header("Arms")]
    [Tooltip("How tightly the elbows squeeze in to his sides as he wraps (0 = out wide, 1 = tight).")]
    [Range(0f, 1f)] public float elbowSqueeze = 0.6f;

    // Set by Begin
    Transform receiver;
    Vector3 strikeLeftLocal, strikeRightLocal, wrapLeftLocal, wrapRightLocal; // hand targets in the receiver's space
    float wrapSeconds;
    int headSide;       // +1 = his right, -1 = his left
    float height;       // player height (world units)
    float startTime = -1f;
    bool grounded;
    float groundTime;
    Rigidbody body;

    // Bones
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

    /// <summary>Starts the tackle. Hand targets are in the receiver's local space so they move (and fall) with him.</summary>
    public void Begin(Transform receiverTransform, Vector3 strikeLeft, Vector3 strikeRight, Vector3 wrapLeft, Vector3 wrapRight,
        float wrapTime, int headSideSign, float playerHeight)
    {
        receiver = receiverTransform;
        strikeLeftLocal = strikeLeft;
        strikeRightLocal = strikeRight;
        wrapLeftLocal = wrapLeft;
        wrapRightLocal = wrapRight;
        wrapSeconds = Mathf.Max(0.02f, wrapTime);
        headSide = headSideSign >= 0 ? 1 : -1;
        height = playerHeight;
        startTime = Time.time;
        grounded = false;
        body = GetComponent<Rigidbody>();
        FindBones();
        if (chest != null)
        {
            ChestOffset = chest.position - transform.position;
            HasChestOffset = true;
        }
    }

    public bool Active => startTime >= 0f;

    /// <summary>Poses him for this frame. Call from LateUpdate (after the Animator).</summary>
    public void Pose()
    {
        if (!Active || !FindBones())
        {
            return;
        }
        float t = Time.time - startTime;
        float weight = Mathf.SmoothStep(0f, 1f, t / Mathf.Max(0.01f, blendInSeconds));

        // Settled on the ground: hardly moving, a little after the wrap.
        if (!grounded && t > wrapSeconds + 0.3f && (body == null || body.velocity.magnitude < 0.6f * height || t > wrapSeconds + 2f))
        {
            grounded = true;
            groundTime = Time.time;
        }
        float toDrive = Mathf.SmoothStep(0f, 1f, (t - 0.6f * wrapSeconds) / Mathf.Max(0.05f, 0.8f * wrapSeconds));
        float toGround = grounded ? Mathf.SmoothStep(0f, 1f, (Time.time - groundTime) / Mathf.Max(0.05f, groundBlendSeconds)) : 0f;

        Vector3 right = transform.right, up = transform.up, forward = transform.forward;

        // 1. Hips sink (the legs bend to keep the feet where they're put below).
        float hipDrop = Mathf.Lerp(Mathf.Lerp(strikeHipDrop, driveHipDrop, toDrive), 0f, toGround) * height;
        hips.position -= up * (hipDrop * weight);

        // 2. Chest bends forward into him, spread over the spine bones.
        float bend = Mathf.Lerp(Mathf.Lerp(strikeBendDegrees, driveBendDegrees, toDrive), groundBendDegrees, toGround) * weight;
        float perBone = bend / Mathf.Max(1, spine.Length);
        foreach (Transform bone in spine)
        {
            bone.rotation = Quaternion.AngleAxis(perBone, right) * bone.rotation;
        }

        // 3. Head up and across his body.
        Transform headBone = neck != null ? neck : head;
        if (headBone != null)
        {
            headBone.rotation = Quaternion.AngleAxis(headAcrossDegrees * headSide * weight, up)
                                * Quaternion.AngleAxis(-headUpDegrees * weight, right) * headBone.rotation;
        }

        // 4. Legs: near leg (head side) forward, far leg driving back; on the ground both knees bent, feet behind.
        bool rightIsNear = headSide > 0;
        Vector3 nearStrike = new Vector3(stanceHalfWidth, 0f, 0.12f);
        Vector3 farStrike = new Vector3(stanceHalfWidth, 0f, -0.18f);
        Vector3 nearDrive = new Vector3(stanceHalfWidth, 0.06f, driveFrontFoot);
        Vector3 farDrive = new Vector3(stanceHalfWidth, 0.04f, -driveBackFoot);
        Vector3 ground = new Vector3(stanceHalfWidth, 0.14f, -0.38f);
        Vector3 near = Vector3.Lerp(Vector3.Lerp(nearStrike, nearDrive, toDrive), ground, toGround);
        Vector3 far = Vector3.Lerp(Vector3.Lerp(farStrike, farDrive, toDrive), ground, toGround);
        Vector3 rightFootLocal = rightIsNear ? near : far;
        Vector3 leftFootLocal = rightIsNear ? far : near;
        leftFootLocal.x = -leftFootLocal.x;
        PoseLeg(leftUpperLeg, leftLowerLeg, leftFoot, leftFootLocal, weight, right, up, forward);
        PoseLeg(rightUpperLeg, rightLowerLeg, rightFoot, rightFootLocal, weight, right, up, forward);

        // 5. Arms: hands shoot under his arms, then lock around his back; elbows tight to the sides.
        if (receiver != null && leftUpperArm != null && rightUpperArm != null)
        {
            float wrap = Mathf.SmoothStep(0f, 1f, (t - 0.3f * wrapSeconds) / Mathf.Max(0.02f, 0.7f * wrapSeconds));
            Vector3 leftTarget = Vector3.Lerp(receiver.TransformPoint(strikeLeftLocal), receiver.TransformPoint(wrapLeftLocal), wrap);
            Vector3 rightTarget = Vector3.Lerp(receiver.TransformPoint(strikeRightLocal), receiver.TransformPoint(wrapRightLocal), wrap);
            float armLength = Vector3.Distance(leftUpperArm.position, leftLowerArm.position) + Vector3.Distance(leftLowerArm.position, leftHand.position);
            float outward = Mathf.Lerp(1f, 1f - 0.6f * elbowSqueeze, wrap);
            Vector3 elbowsDown = -up * (0.6f + 0.6f * elbowSqueeze * wrap);
            ManCoverageCB.SolveArm(leftUpperArm, leftLowerArm, leftHand, leftTarget,
                leftUpperArm.position + (-right * outward + elbowsDown - forward * 0.3f) * armLength, weight);
            ManCoverageCB.SolveArm(rightUpperArm, rightLowerArm, rightHand, rightTarget,
                rightUpperArm.position + (right * outward + elbowsDown - forward * 0.3f) * armLength, weight);
        }

        if (chest != null)
        {
            ChestOffset = chest.position - transform.position;
            HasChestOffset = true;
        }
    }

    /// <summary>Foot to a spot in his own frame (fractions of his height from his pivot), knee bending forward.</summary>
    void PoseLeg(Transform upper, Transform lower, Transform foot, Vector3 footLocal, float weight, Vector3 right, Vector3 up, Vector3 forward)
    {
        if (upper == null || lower == null || foot == null)
        {
            return;
        }
        Vector3 target = transform.position + (right * footLocal.x + up * footLocal.y + forward * footLocal.z) * height;
        float legLength = Vector3.Distance(upper.position, lower.position) + Vector3.Distance(lower.position, foot.position);
        Vector3 kneeHint = upper.position + (forward * 1f - up * 0.3f) * legLength;
        ManCoverageCB.SolveArm(upper, lower, foot, target, kneeHint, weight);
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
