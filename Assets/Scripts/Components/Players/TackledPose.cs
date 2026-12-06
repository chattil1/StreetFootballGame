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
    [Tooltip("How far to his left side the ball sits while he's still upright (0 = centred, both hands on its sides).")]
    public float ballInward = 0f;
    [Tooltip("Once he's down: how far ahead of his shoulders the ball sits on the turf (0.2 = a little past his head).")]
    public float ballAheadWhenDown = 0.2f;
    [Tooltip("Once he's down: how far to his left the ball sits on the turf (0 = straight ahead of his head, so both hands reach its sides).")]
    public float ballSideWhenDown = 0f;
    [Header("Hands on the ball")]
    [Tooltip("Turn on if his left thumb ends up under the ball instead of on top (palm facing away).")]
    public bool flipLeftPalm;
    [Tooltip("Turn on if his right thumb ends up under the ball instead of on top (palm facing away).")]
    public bool flipRightPalm;

    [Tooltip("Seconds for his arms to curl up round the ball from wherever they were at the hit.")]
    public float curlSeconds = 0.18f;
    // His arms as they were at the moment of the hit (posed by his own catch / run code, which stops at the
    // tackle): the curl starts from here, not from the bare animation pose (that one-frame jump was the arm
    // snapping out to the side).
    Transform[] heldBones;
    Quaternion[] heldRotations;
    float captureTime = -1f;
    Vector3 leftHingeLocal, rightHingeLocal;   // which way each elbow bends, in its upper arm's own frame (zero = unknown)
    Vector3 captureForward;
    Vector3 chestForwardLocal;  // which way his chest/toes face, in his root's frame (measured at the hit)
    bool loggedTuck;
    [Tooltip("Log one line describing the arms' tuck once he's down (for diagnosing).")]
    public bool logTuck = true;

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
        leftHingeLocal = HingeLocal(leftUpperArm, leftLowerArm, leftHand);
        rightHingeLocal = HingeLocal(rightUpperArm, rightLowerArm, rightHand);
        captureForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
        chestForwardLocal = transform.InverseTransformDirection(ToesForward(animator, transform));
        loggedTuck = false;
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
        // His own body directions: forward = the way his chest and toes face, measured from his feet at the moment
        // of the hit (in his root's frame, so it turns and tips with him). His bone names can't be trusted for this -
        // on this character the "Right" bones sit on the root's left - and using them bent his waist and folded his
        // knees the wrong way (the torso twist).
        Vector3 up = transform.up;
        Vector3 forward = chestForwardLocal.sqrMagnitude > 0.5f ? transform.TransformDirection(chestForwardLocal) : transform.forward;
        forward = Vector3.ProjectOnPlane(forward, up).normalized;
        Vector3 right = Vector3.Cross(up, forward);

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
            Vector3 bF = Vector3.Cross(bR, bU); // out of his chest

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
            // The ball's own right side (his right, square to the ball).
            Vector3 sideR = ProjectOff(bR, ballAxis);
            float palmGap = ballRadius + 0.02f * height;                      // wrist joint a little off the palm surface

            // Left arm: elbow out to his left, forearm wrapping round the front to the ball's left side, palm flat on
            // the middle of it. Right arm: the same on his right. Fingers point at the front nose.
            Vector3 leftWrist = ballCenter - sideR * palmGap - ballAxis * (0.03f * height);
            Vector3 rightWrist = ballCenter + sideR * palmGap - ballAxis * (0.03f * height);
            if (GroundBelow(ballCenter, height, out float turfY))
            {
                leftWrist.y = Mathf.Max(leftWrist.y, turfY + 0.03f * height);
                rightWrist.y = Mathf.Max(rightWrist.y, turfY + 0.03f * height);
            }
            float gripWeight = armWeight * tuck;
            float coverWeight = armWeight * Mathf.Max(tuck, brace);
            // Elbows out to the side (never in towards his body), back towards his hips, lifted off the turf once down.
            Vector3 lift = Vector3.up * (0.5f * lying);
            // Upper arms rolled to face the way their shoulders do BEFORE the arm is solved: rolling an upper arm
            // about its length swings the forearm and hand round with it, so doing it afterwards (as before) threw the
            // hands off the ball - that's what bent the forearms away from it.
            // (No longer rolling the upper arms to their shoulder bones' forward: on this rig the right side's bone
            // axes are mirrored, so that roll could turn an arm half way round. The arm solver below keeps each
            // elbow bending the way it bent at the hit.)
            Vector3 leftHint = leftUpperArm.position + (-bR * 1.0f - bU * 0.3f + lift) * armLength;
            Vector3 rightHint = rightUpperArm.position + (bR * 1.0f - bU * 0.3f + lift) * armLength;
            ManCoverageCB.SolveArm(leftUpperArm, leftLowerArm, leftHand, leftWrist, leftHint, gripWeight);
            ManCoverageCB.SolveArm(rightUpperArm, rightLowerArm, rightHand, rightWrist, rightHint, coverWeight);
            // Elbow hinge: roll each upper arm about its length so the elbow opens towards the forearm the same way
            // (in the arm's own frame) as it did at the hit - an elbow only bends one way. Without this the solver
            // leaves the arm's roll to chance, and the forearm can bend "backwards", wrapping it round to the other side.
            KeepHinge(leftUpperArm, leftLowerArm, leftHand, leftHingeLocal, gripWeight);
            KeepHinge(rightUpperArm, rightLowerArm, rightHand, rightHingeLocal, coverWeight);

            // Forearms follow their upper arms (rolling a forearm about its own length leaves the hand where it is).
            MatchRoll(leftLowerArm, leftHand, leftUpperArm, gripWeight);
            MatchRoll(rightLowerArm, rightHand, rightUpperArm, coverWeight);

            // Hands: fingers converging on the front nose (the arms make a diamond round the ball), palms on its sides.
            Vector3 nose = ballCenter + ballAxis * (0.075f * height);
            // Each hand: fingers pointed at the nose, then rolled about that line so the thumb is on top of the ball
            // (ball's up). With fingers forward and thumbs up, each palm ends up facing in onto the ball by itself,
            // whatever this rig's bone axes are.
            AimHand(leftLowerArm, leftHand, leftFinger, leftThumb, nose, flipLeftPalm ? -ballUp : ballUp, gripWeight);
            AimHand(rightLowerArm, rightHand, rightFinger, rightThumb, nose, flipRightPalm ? -ballUp : ballUp, coverWeight);
            LogTuck(bR, bU, bF, shouldersMid, ballCenter, leftWrist, rightWrist, lying, height);
            // Where his palms actually are now (most of the way from the wrist to the knuckles).
            Vector3 leftPalm = leftFinger != null ? Vector3.Lerp(leftHand.position, leftFinger.position, 0.6f) : leftHand.position;
            Vector3 rightPalm = rightFinger != null ? Vector3.Lerp(rightHand.position, rightFinger.position, 0.6f) : rightHand.position;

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
                // Held between his palms, wherever the arms actually got to (so it never floats free of his hands
                // during the fall): centred between the two palms, nudged back along the ball so the palms sit on
                // the middle of its sides.
                Vector3 gripCenter = 0.5f * (leftPalm + rightPalm);
                ball.position += Vector3.Lerp(Vector3.zero, gripCenter - meshCenter, tuckWeight);
            }
        }
    }

    /// <summary>
    /// Thumbs up, fingers at the nose. First the forearm is twisted about its own length until the thumb is on top
    /// (the twist happens in the forearm, where it belongs, so hand and forearm stay lined up); then the wrist aims
    /// the fingers at the point; then a last small roll about the fingers puts the thumb exactly on top.
    /// </summary>
    static void AimHand(Transform lower, Transform hand, Transform finger, Transform thumb, Vector3 aimAt, Vector3 thumbUp, float weight)
    {
        if (hand == null || finger == null || weight < 0.001f)
        {
            return;
        }
        Quaternion lowerStart = lower != null ? lower.rotation : Quaternion.identity;
        Quaternion handStart = hand.rotation;
        if (lower != null && thumb != null)
        {
            Vector3 forearmAxis = (hand.position - lower.position).normalized;
            Vector3 thumbNow = Vector3.ProjectOnPlane(thumb.position - hand.position, forearmAxis);
            Vector3 thumbWant = Vector3.ProjectOnPlane(thumbUp, forearmAxis);
            if (thumbNow.sqrMagnitude > 1e-10f && thumbWant.sqrMagnitude > 1e-10f)
            {
                lower.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(thumbNow, thumbWant, forearmAxis), forearmAxis) * lower.rotation;
            }
        }
        Vector3 fingers = finger.position - hand.position;
        Vector3 want = aimAt - hand.position;
        if (fingers.sqrMagnitude > 1e-10f && want.sqrMagnitude > 1e-10f)
        {
            hand.rotation = Quaternion.FromToRotation(fingers, want) * hand.rotation;
        }
        if (thumb != null)
        {
            Vector3 axis = (finger.position - hand.position).normalized;
            Vector3 thumbNow = Vector3.ProjectOnPlane(thumb.position - hand.position, axis);
            Vector3 thumbWant = Vector3.ProjectOnPlane(thumbUp, axis);
            if (thumbNow.sqrMagnitude > 1e-10f && thumbWant.sqrMagnitude > 1e-10f)
            {
                hand.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(thumbNow, thumbWant, axis), axis) * hand.rotation;
            }
        }
        if (lower != null)
        {
            Quaternion lowerDone = lower.rotation, handDone = hand.rotation;
            lower.rotation = Quaternion.Slerp(lowerStart, lowerDone, weight);
            hand.rotation = Quaternion.Slerp(handStart, handDone, weight);
        }
        else
        {
            hand.rotation = Quaternion.Slerp(handStart, hand.rotation, weight);
        }
    }

    /// <summary>The way his toes point (from each foot to its toes, averaged, flat on his root's up) - his facing.</summary>
    public static Vector3 ToesForward(Animator anim, Transform root)
    {
        Vector3 sum = Vector3.zero;
        if (anim != null && anim.isHuman && anim.avatar != null)
        {
            foreach (var pair in new[] { (HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes), (HumanBodyBones.RightFoot, HumanBodyBones.RightToes) })
            {
                Transform foot = anim.GetBoneTransform(pair.Item1), toes = anim.GetBoneTransform(pair.Item2);
                if (foot != null && toes != null)
                {
                    sum += toes.position - foot.position;
                }
            }
        }
        if (sum.sqrMagnitude < 1e-10f)
        {
            foreach (string side in new[] { "Left", "Right" })
            {
                Transform foot = null, toes = null;
                foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (t.name == side + "Foot") foot = t;
                    else if (t.name == side + "ToeBase") toes = t;
                }
                if (foot != null && toes != null)
                {
                    sum += toes.position - foot.position;
                }
            }
        }
        Vector3 flat = Vector3.ProjectOnPlane(sum, root.up);
        return flat.sqrMagnitude > 1e-10f ? flat.normalized : root.forward;
    }

    /// <summary>The direction the forearm bends away from the upper arm's line, in the upper arm's local frame (zero if the arm is nearly straight).</summary>
    static Vector3 HingeLocal(Transform upper, Transform lower, Transform hand)
    {
        if (upper == null || lower == null || hand == null)
        {
            return Vector3.zero;
        }
        Vector3 axis = (lower.position - upper.position).normalized;
        Vector3 bend = Vector3.ProjectOnPlane(hand.position - lower.position, axis);
        if (bend.magnitude < 0.25f * Vector3.Distance(lower.position, hand.position))
        {
            return Vector3.zero; // straighter than ~15 degrees: no reliable hinge
        }
        return upper.InverseTransformDirection(bend.normalized);
    }

    /// <summary>
    /// Rolls the upper arm about its length so the elbow bends the way it did at the hit, then re-aims the forearm
    /// at the same wrist spot (so the hand stays where the solver put it).
    /// </summary>
    static void KeepHinge(Transform upper, Transform lower, Transform hand, Vector3 hingeLocal, float weight)
    {
        if (upper == null || lower == null || hand == null || hingeLocal == Vector3.zero || weight < 0.001f)
        {
            return;
        }
        Vector3 wrist = hand.position;
        Vector3 axis = (lower.position - upper.position).normalized;
        Vector3 wantBend = Vector3.ProjectOnPlane(wrist - lower.position, axis);
        Vector3 hasBend = Vector3.ProjectOnPlane(upper.TransformDirection(hingeLocal), axis);
        if (wantBend.sqrMagnitude < 1e-8f || hasBend.sqrMagnitude < 1e-8f)
        {
            return;
        }
        // Turn the arm's own "elbow opens this way" direction onto the way this pose needs it to open.
        float angle = Vector3.SignedAngle(hasBend, wantBend, axis) * weight;
        upper.rotation = Quaternion.AngleAxis(angle, axis) * upper.rotation;
        // Re-aim the forearm at the wrist (rolling the upper arm swung it).
        lower.rotation = Quaternion.FromToRotation(hand.position - lower.position, wrist - lower.position) * lower.rotation;
    }

    void LogTuck(Vector3 bR, Vector3 bU, Vector3 bF, Vector3 origin, Vector3 ballCenter, Vector3 leftTarget, Vector3 rightTarget, float lying, float height)
    {
        if (!logTuck || loggedTuck || captureTime < 0f || Time.time - captureTime < 1.2f)
        {
            return;
        }
        loggedTuck = true;
        string P(Vector3 world)
        {
            Vector3 d = (world - origin) / Mathf.Max(1e-4f, height);
            return $"(R {Vector3.Dot(d, bR):+0.00;-0.00}, U {Vector3.Dot(d, bU):+0.00;-0.00}, F {Vector3.Dot(d, bF):+0.00;-0.00})";
        }
        float Bend(Transform u, Transform l, Transform h) => Vector3.Angle(l.position - u.position, h.position - l.position);
        Vector3 nowForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
        string twist = captureForward.sqrMagnitude > 1e-6f && nowForward.sqrMagnitude > 1e-6f
            ? $"{Vector3.SignedAngle(captureForward, nowForward, Vector3.up):F0}" : "?";
        Debug.Log("Tackle tuck (positions from mid-shoulders in fractions of height, along his own Right / Up (to the head) / Forward (chest)): " +
                  $"lying {lying:F2}, chest-forward vs root-forward {Vector3.Dot(transform.TransformDirection(chestForwardLocal), transform.forward):+0.00;-0.00}, body turned {twist} deg since the hit, bone-right vs root-right {Vector3.Dot(bR, transform.right):+0.00;-0.00} (negative = the root faces backwards, handled), ball in front of chest {Vector3.Dot(ballCenter - origin, bF) > 0f}. " +
                  $"Ball {P(ballCenter)}. " +
                  $"LEFT shoulder {P(leftUpperArm.position)} elbow {P(leftLowerArm.position)} wrist {P(leftHand.position)} (target {P(leftTarget)}, off by {Vector3.Distance(leftHand.position, leftTarget) / height:F3}), bend {Bend(leftUpperArm, leftLowerArm, leftHand):F0} deg, hinge known {leftHingeLocal != Vector3.zero}. " +
                  $"RIGHT shoulder {P(rightUpperArm.position)} elbow {P(rightLowerArm.position)} wrist {P(rightHand.position)} (target {P(rightTarget)}, off by {Vector3.Distance(rightHand.position, rightTarget) / height:F3}), bend {Bend(rightUpperArm, rightLowerArm, rightHand):F0} deg, hinge known {rightHingeLocal != Vector3.zero}. Finger bones found: left {leftFinger != null && leftThumb != null}, right {rightFinger != null && rightThumb != null}; fingers point at the nose: left {Vector3.Angle(leftFinger != null ? leftFinger.position - leftHand.position : Vector3.zero, ballCenter - leftHand.position):F0} deg off, right {Vector3.Angle(rightFinger != null ? rightFinger.position - rightHand.position : Vector3.zero, ballCenter - rightHand.position):F0} deg off (from the ball centre).");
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
        // UMA finger bones (Finger01 = thumb, Finger03 = middle), if the avatar didn't map them.
        if (leftFinger == null) leftFinger = Find("LeftHandFinger03_01");
        if (leftThumb == null) leftThumb = Find("LeftHandFinger01_01");
        if (rightFinger == null) rightFinger = Find("RightHandFinger03_01");
        if (rightThumb == null) rightThumb = Find("RightHandFinger01_01");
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
