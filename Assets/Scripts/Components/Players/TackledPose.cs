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
    Transform leftFinger, leftThumb, rightFinger, rightThumb;

    [Header("Ball tuck (fractions of his height, from the middle of his shoulders)")]
    [Tooltip("How far in front of the shoulder the ball's centre sits (more = further out from his chest).")]
    public float ballForward = 0.22f;
    [Tooltip("How far below his shoulders (towards his waist) the ball's centre sits: small = up by his chest and neck.")]
    public float ballDrop = 0.06f;
    [Tooltip("How far to his left side the ball sits (room for it on the turf beside his chest when he's face down).")]
    public float ballInward = 0.12f;
    [Tooltip("Once he's down: how far ahead of his shoulders (towards his head) the ball sits on the turf.")]
    public float ballAheadWhenDown = 0.1f;
    [Tooltip("Once he's down: how far to his left (beside his neck) the ball sits on the turf.")]
    public float ballSideWhenDown = 0.13f;
    [Header("Hands on the ball")]
    [Tooltip("Turn on if his left palm ends up facing away from the ball.")]
    public bool flipLeftPalm;
    [Tooltip("Turn on if his right palm ends up facing away from the ball.")]
    public bool flipRightPalm;

    [Tooltip("Seconds for his arms to curl up round the ball from wherever they were at the hit.")]
    public float curlSeconds = 0.18f;
    // His arms as they were at the moment of the hit (posed by his own catch / run code, which stops at the
    // tackle): the curl starts from here, not from the bare animation pose (that one-frame jump was the arm
    // snapping out to the side).
    Transform[] heldBones;
    Quaternion[] heldRotations;
    float captureTime = -1f;

    Transform ball;
    MeshFilter ballMesh;
    Vector3 ballLongAxisLocal = Vector3.forward;
    Vector3 ballHeldLocalPosition;
    Quaternion ballHeldLocalRotation;

    /// <summary>Call at the moment of the hit, before anything re-poses him. The ball (if he has it) is tucked away.</summary>
    public void CaptureArms(Transform heldBall = null)
    {
        ball = heldBall;
        if (ball != null)
        {
            ballMesh = ball.GetComponentInChildren<MeshFilter>();
            if (ballMesh != null && ballMesh.sharedMesh != null)
            {
                Vector3 size = ballMesh.sharedMesh.bounds.size;
                ballLongAxisLocal = size.x >= size.y && size.x >= size.z ? Vector3.right : (size.y >= size.z ? Vector3.up : Vector3.forward);
            }
            else
            {
                ballMesh = null;
            }
            ballHeldLocalPosition = ball.localPosition;
            ballHeldLocalRotation = ball.localRotation;
        }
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
            // His chest's own axes, from his bones (shoulder to shoulder, hips to shoulders), not the root object's:
            // with the root's axes the elbows could end up pointing in through his chest.
            Vector3 shouldersMid = 0.5f * (leftUpperArm.position + rightUpperArm.position);
            Vector3 hipsMid = leftUpperLeg != null && rightUpperLeg != null
                ? 0.5f * (leftUpperLeg.position + rightUpperLeg.position) : transform.position + up * (0.5f * height);
            Vector3 bR = (rightUpperArm.position - leftUpperArm.position).normalized;
            Vector3 bU = Vector3.ProjectOnPlane(shouldersMid - hipsMid, bR).normalized;
            Vector3 bF = Vector3.Cross(bR, bU);
            if (Vector3.Dot(bF, forward) < 0f)
            {
                bF = -bF;
            }

            // How far he's gone over (0 = upright, 1 = lying on the turf).
            float lying = Mathf.Clamp01((Vector3.Angle(bU, Vector3.up) - 30f) / 50f);

            // Ball security.
            //  Upright: ball out in front of his chest on the left, nose forward.
            //  Lying: ball on the turf beside his neck on the left, a little ahead of his shoulders, nose pointing
            //  the way he's going down (towards his head).
            Vector3 uprightBall = shouldersMid - bU * (ballDrop * height) + bF * (ballForward * height) - bR * (ballInward * height);
            Vector3 lyingBall = shouldersMid + bU * (ballAheadWhenDown * height) - bR * (ballSideWhenDown * height);
            Vector3 ballCenter = Vector3.Lerp(uprightBall, lyingBall, lying);
            Vector3 ballAxis = Vector3.Slerp((bF * 0.95f + bU * 0.2f).normalized, (bU * 0.9f - bR * 0.2f).normalized, lying).normalized;
            float ballRadius = 0.045f * height; // ~0.085 m
            float ballHalf = 0.075f * height;   // ~0.14 m
            // On the turf, not in it: once he's down the ball rests on the field.
            float groundY = float.MinValue;
            if (GroundBelow(ballCenter, height, out float foundGround))
            {
                groundY = foundGround;
                float onTurf = groundY + ballRadius + 0.005f * height;
                ballCenter.y = Mathf.Lerp(Mathf.Max(ballCenter.y, onTurf), onTurf, lying);
            }
            Vector3 worldTop = Vector3.Slerp(bF, Vector3.up, lying).normalized; // the ball's top: away from the turf once down
            Vector3 ballUp = ProjectOff(worldTop, ballAxis);
            Vector3 inside = ProjectOff(bR, ballAxis);                         // the ball's side facing his body
            Vector3 nose = ballCenter + ballAxis * ballHalf;
            float palmGap = ballRadius + 0.02f * height;                      // wrist joint a little off the palm surface

            // Left (ball) arm: palm on the outside middle of the ball, forearm along it towards the nose, elbow back
            // and out at his side.
            Vector3 leftWrist = ballCenter - inside * palmGap - ballAxis * (0.03f * height);
            // Right arm: wraps round the front, the forearm pointing at the tip of the nose and the hand covering the
            // inside top of the ball. The elbow is put back along the line from the nose through the hand, so the
            // forearm lines up with the nose.
            Vector3 rightWrist = ballCenter + ballUp * (ballRadius * 0.7f + 0.02f * height) + inside * (ballRadius * 0.6f) - ballAxis * (0.035f * height);
            float forearm = Vector3.Distance(rightLowerArm.position, rightHand.position);
            Vector3 towardNose = (nose - rightWrist).sqrMagnitude > 1e-8f ? (nose - rightWrist).normalized : ballAxis;
            Vector3 rightElbowWant = rightWrist - towardNose * forearm + ballUp * (0.03f * height);
            if (groundY > float.MinValue)
            {
                float wristLowest = groundY + 0.03f * height;
                leftWrist.y = Mathf.Max(leftWrist.y, wristLowest);
                rightWrist.y = Mathf.Max(rightWrist.y, wristLowest);
                rightElbowWant.y = Mathf.Max(rightElbowWant.y, groundY + 0.05f * height);
            }
            float gripWeight = armWeight * tuck;
            float coverWeight = armWeight * Mathf.Max(tuck, brace);
            Vector3 leftElbowHint = leftUpperArm.position + (-bR * 0.7f - bU * 0.5f + Vector3.up * (0.5f * lying)) * armLength;
            ManCoverageCB.SolveArm(leftUpperArm, leftLowerArm, leftHand, leftWrist, leftElbowHint, gripWeight);
            ManCoverageCB.SolveArm(rightUpperArm, rightLowerArm, rightHand, rightWrist, rightElbowWant, coverWeight);

            // Bone roll: left upper arm and forearm face the way his shoulder does; right upper arm (once he's down)
            // turned so its -right points along his body's up - the way the tackle drives him - and the forearm
            // follows the upper arm.
            Transform leftShoulder = leftUpperArm.parent, rightShoulder = rightUpperArm.parent;
            MatchRoll(leftUpperArm, leftLowerArm, leftShoulder, gripWeight);
            MatchRoll(leftLowerArm, leftHand, leftShoulder, gripWeight);
            MatchRoll(rightUpperArm, rightLowerArm, rightShoulder, coverWeight * (1f - lying));
            RollAxisToward(rightUpperArm, rightLowerArm, -rightUpperArm.right, transform.up, coverWeight * lying);
            MatchRoll(rightLowerArm, rightHand, rightUpperArm, coverWeight);

            // Hands: left palm on the ball's outer side; right hand over the inside top, fingers towards the nose.
            HandOnBall(leftHand, leftFinger, leftThumb, false ^ flipLeftPalm, ballUp, ballCenter, gripWeight);
            OrientHand(rightHand, rightFinger, rightThumb, true ^ flipRightPalm, ballAxis, -ballUp, coverWeight);

            // The ball itself goes into the tuck (moving with his body from here on), from wherever it was in his hand.
            if (ball != null && ballMesh != null)
            {
                // (from the grip it had in his hand at the hit each frame, so the move doesn't pile up)
                ball.localPosition = ballHeldLocalPosition;
                ball.localRotation = ballHeldLocalRotation;
                Vector3 meshCenter = ballMesh.transform.TransformPoint(ballMesh.sharedMesh.bounds.center);
                Vector3 meshAxis = ballMesh.transform.TransformDirection(ballLongAxisLocal).normalized;
                if (Vector3.Dot(meshAxis, ballAxis) < 0f)
                {
                    meshAxis = -meshAxis; // either end can be the nose
                }
                float tuckWeight = armWeight * tuck;
                Quaternion turn = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(meshAxis, ballAxis), tuckWeight);
                ball.rotation = turn * ball.rotation;
                meshCenter = ballMesh.transform.TransformPoint(ballMesh.sharedMesh.bounds.center);
                ball.position += Vector3.Lerp(Vector3.zero, ballCenter - meshCenter, tuckWeight);
            }
        }
    }

    /// <summary>Rolls a bone about its own length so the given axis of it (a world vector from the bone) points as near to target as it can.</summary>
    static void RollAxisToward(Transform bone, Transform child, Vector3 boneAxis, Vector3 target, float weight)
    {
        if (bone == null || child == null || weight < 0.001f)
        {
            return;
        }
        Vector3 length = child.position - bone.position;
        if (length.sqrMagnitude < 1e-10f)
        {
            return;
        }
        length.Normalize();
        Vector3 current = Vector3.ProjectOnPlane(boneAxis, length);
        Vector3 wanted = Vector3.ProjectOnPlane(target, length);
        if (current.sqrMagnitude < 1e-8f || wanted.sqrMagnitude < 1e-8f)
        {
            return;
        }
        bone.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(current, wanted, length) * weight, length) * bone.rotation;
    }

    /// <summary>Rolls a bone about its own length (to its child) so its forward faces the way the reference bone's forward does.</summary>
    static void MatchRoll(Transform bone, Transform child, Transform reference, float weight)
    {
        if (bone == null || child == null || reference == null || weight < 0.001f)
        {
            return;
        }
        Vector3 axis = child.position - bone.position;
        if (axis.sqrMagnitude < 1e-10f)
        {
            return;
        }
        axis.Normalize();
        Vector3 current = Vector3.ProjectOnPlane(bone.forward, axis);
        Vector3 wanted = Vector3.ProjectOnPlane(reference.forward, axis);
        if (current.sqrMagnitude < 1e-8f || wanted.sqrMagnitude < 1e-8f)
        {
            return;
        }
        float angle = Vector3.SignedAngle(current, wanted, axis) * weight;
        bone.rotation = Quaternion.AngleAxis(angle, axis) * bone.rotation; // about its own length: the child stays put
    }

    /// <summary>Height of the field (any static collider) under this point.</summary>
    static bool GroundBelow(Vector3 point, float reach, out float groundY)
    {
        groundY = 0f;
        bool found = false;
        float best = float.MaxValue;
        foreach (RaycastHit hit in Physics.RaycastAll(point + Vector3.up * reach, Vector3.down, reach * 3f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.rigidbody != null)
            {
                continue; // a player or the ball, not the field
            }
            if (hit.distance < best)
            {
                best = hit.distance;
                groundY = hit.point.y;
                found = true;
            }
        }
        return found;
    }

    static void HandOnBall(Transform hand, Transform finger, Transform thumb, bool isRight, Vector3 ballUp, Vector3 ballCenter, float weight)
    {
        if (hand == null || weight < 0.001f)
        {
            return;
        }
        Quaternion start = hand.rotation;
        // -up along the ball's up
        hand.rotation = Quaternion.FromToRotation(-hand.up, ballUp) * hand.rotation;
        // palm (from the finger and thumb bones) turned about that axis to face the ball's centre
        if (finger != null && thumb != null)
        {
            Vector3 fingers = finger.position - hand.position;
            Vector3 thumbSide = thumb.position - hand.position;
            Vector3 palm = Vector3.Cross(fingers, thumbSide) * (isRight ? 1f : -1f);
            Vector3 palmFlat = Vector3.ProjectOnPlane(palm, ballUp);
            Vector3 toBall = Vector3.ProjectOnPlane(ballCenter - hand.position, ballUp);
            if (palmFlat.sqrMagnitude > 1e-10f && toBall.sqrMagnitude > 1e-10f)
            {
                hand.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(palmFlat, toBall, ballUp), ballUp) * hand.rotation;
            }
        }
        hand.rotation = Quaternion.Slerp(start, hand.rotation, weight);
    }

    static Vector3 ProjectOff(Vector3 v, Vector3 axis)
    {
        Vector3 p = Vector3.ProjectOnPlane(v, axis);
        return p.sqrMagnitude > 1e-8f ? p.normalized : Vector3.Cross(axis, Vector3.up).normalized;
    }

    /// <summary>
    /// Turns the hand so its fingers point along wantFingers and its palm faces wantPalm (blended by weight). The
    /// hand's own finger and palm directions are read from its bones (middle finger and thumb), so it works on any rig.
    /// </summary>
    static void OrientHand(Transform hand, Transform finger, Transform thumb, bool isRight, Vector3 wantFingers, Vector3 wantPalm, float weight)
    {
        if (hand == null || finger == null || thumb == null || weight < 0.001f)
        {
            return;
        }
        Vector3 fingers = finger.position - hand.position;
        if (fingers.sqrMagnitude < 1e-10f)
        {
            return;
        }
        fingers.Normalize();
        Vector3 thumbSide = Vector3.ProjectOnPlane(thumb.position - hand.position, fingers);
        if (thumbSide.sqrMagnitude < 1e-10f)
        {
            return;
        }
        Vector3 palm = Vector3.Cross(fingers, thumbSide.normalized) * (isRight ? 1f : -1f);
        Quaternion current = Quaternion.LookRotation(fingers, palm);
        Vector3 wantPalmOff = Vector3.ProjectOnPlane(wantPalm, wantFingers);
        if (wantPalmOff.sqrMagnitude < 1e-10f)
        {
            return;
        }
        Quaternion wanted = Quaternion.LookRotation(wantFingers, wantPalmOff);
        hand.rotation = Quaternion.Slerp(Quaternion.identity, wanted * Quaternion.Inverse(current), weight) * hand.rotation;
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
            leftFinger = animator.GetBoneTransform(HumanBodyBones.LeftMiddleProximal);
            leftThumb = animator.GetBoneTransform(HumanBodyBones.LeftThumbProximal);
            rightFinger = animator.GetBoneTransform(HumanBodyBones.RightMiddleProximal);
            rightThumb = animator.GetBoneTransform(HumanBodyBones.RightThumbProximal);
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
