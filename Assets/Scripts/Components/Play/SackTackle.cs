using UnityEngine;

/// <summary>
/// A sack: a free rusher takes the QB down (added to the rusher by FieldPlayer).
///
///  1. Lunge  - from a step or so away he drops his pads and launches at the QB, arms reaching for his waist.
///  2. Drive  - the hit: arms wrapped round the QB's waist, he drives through him. The QB's knees buckle at once
///              (his hips drop - his center of gravity goes down) and he folds over the tackler a little, ball
///              tucked to his chest, pushed back a step.
///  3. Fall   - his legs gone, the QB goes over the way he's driven (backwards if hit from the front, sideways if
///              from the side - he isn't twisted round), turning about his hips, not his feet: hips down to the
///              turf first, then his back. His free arm reaches back to break the fall, his knees come up. The
///              tackler rides him down and ends lying on top of his midsection, arms still wrapped round him.
///
/// Bodies are placed every frame (Update), limbs posed over frozen animation (LatePose, called by the rusher's
/// LateUpdate). Distances are fractions of the players' height; times are seconds.
/// </summary>
public class SackTackle : MonoBehaviour
{
    /// <summary>Sacks in progress (the play is over while one runs).</summary>
    public static int Active;

    [Tooltip("How fast he launches at the QB in the lunge (meters per second, real size).")]
    public float lungeSpeedMetersPerSecond = 4.5f;
    [Tooltip("Longest / shortest the lunge takes.")]
    public float maxLungeSeconds = 0.28f;
    public float minLungeSeconds = 0.1f;
    [Tooltip("Hit to the QB's legs giving way (knees buckling, pushed back a step).")]
    public float driveSeconds = 0.28f;
    [Tooltip("Legs gone to lying on the turf.")]
    public float fallSeconds = 0.5f;
    [Tooltip("How far (fraction of height) the QB is driven back in all.")]
    public float driveDistance = 0.55f;
    [Tooltip("How far over the QB ends (degrees from upright).")]
    public float qbEndTiltDegrees = 78f;
    [Tooltip("QB hips height (fraction of height) when his knees have buckled, and lying on the turf.")]
    public float buckledHipsHeight = 0.36f;
    public float lyingHipsHeight = 0.12f;

    Transform qb;
    Rigidbody qbBody, myBody;
    ProceduralBody qbPose, myPose;
    Animator qbAnimator, myAnimator;
    System.Action qbGoesDown;
    Transform ball;
    float height, qbGround, myGround;
    float startTime, lunge;
    bool contact, counted;
    float contactTime;
    Vector3 drive, axis;               // the way the QB is driven (flat), and the axis he tips over about
    Quaternion qbRot0, myRot0, myYaw;
    Vector3 qbHips0, qbHipsOffset0;    // QB hips at the hit, and hips relative to his root (world, at the hit)
    Vector3 myHips0, myHipsOffset0;
    float qbHipsHeight0;
    Vector3 contactHips;               // where the rusher's hips are at the hit
    readonly Vector3[] qbFeet0 = new Vector3[2];
    int ballArm = -1;
    float qbAnimatorSpeed = 1f, myAnimatorSpeed = 1f;

    // Where Update put the QB this frame: re-applied after the animators (LatePose), in case anything else
    // (root motion, another script) moved or turned him in between - he has to stay on his way down.
    Vector3 qbPlacedPosition;
    Quaternion qbPlacedRotation;
    bool qbPlaced, reportedOverride, reportedRest;

    // Current frame (from Update, used by LatePose)
    Vector3 qbHipsNow;
    float driveU, fallU;

    public void Begin(Rigidbody tacklerBody, ProceduralBody tacklerPose, Transform qbTransform, Rigidbody qbRigidbody,
        System.Action onQbStops, Transform heldBall, float playerHeight, float tacklerGround)
    {
        myBody = tacklerBody;
        myPose = tacklerPose;
        qb = qbTransform;
        qbBody = qbRigidbody;
        qbGoesDown = onQbStops;
        ball = heldBall;
        height = playerHeight;
        myGround = tacklerGround;
        qbGround = qb.position.y;
        myAnimator = GetComponent<Animator>();
        qbAnimator = qb.GetComponent<Animator>();
        qbPose = new ProceduralBody(qb, qbAnimator);
        if (qbAnimator != null)
        {
            qbAnimator.applyRootMotion = false; // (the sack places him; his animation mustn't move or turn him)
        }
        startTime = Time.time;
        if (!counted)
        {
            counted = true;
            Active++;
        }

        drive = Vector3.ProjectOnPlane(qb.position - transform.position, Vector3.up);
        drive = drive.sqrMagnitude > 1e-4f ? drive.normalized : Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        axis = Vector3.Cross(Vector3.up, drive);
        myYaw = Quaternion.LookRotation(drive, Vector3.up);
        myRot0 = transform.rotation;
        myHips0 = myPose.Ready ? myPose.hips.position : transform.position + Vector3.up * (0.53f * height);
        myHipsOffset0 = myHips0 - transform.position;

        float unitsPerMeter = height / 1.88f;
        float gap = Vector3.ProjectOnPlane(qb.position - transform.position, Vector3.up).magnitude;
        float toFly = Mathf.Max(0f, gap - 0.33f * height);
        lunge = Mathf.Clamp(toFly / (lungeSpeedMetersPerSecond * unitsPerMeter), minLungeSeconds, maxLungeSeconds);

        if (myBody != null)
        {
            myBody.isKinematic = true;
            myBody.interpolation = RigidbodyInterpolation.None;
        }
        // The QB stops where he is (he's about to be hit).
        qbGoesDown?.Invoke();
        Debug.Log($"Sack: lunge {lunge:F2} s from {gap / unitsPerMeter:F2} m.");
    }

    void OnDestroy()
    {
        if (counted)
        {
            counted = false;
            Active = Mathf.Max(0, Active - 1);
        }
    }

    static float Ease(float u) => Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(u));
    static float EaseOut(float u) { u = Mathf.Clamp01(u); return 1f - (1f - u) * (1f - u); }

    static void Place(Transform t, Rigidbody body, Vector3 position, Quaternion rotation)
    {
        t.SetPositionAndRotation(position, rotation);
        if (body != null)
        {
            body.position = position;
            body.rotation = rotation;
        }
    }

    void Update()
    {
        if (qb == null)
        {
            return;
        }
        float t = Time.time - startTime;
        if (!contact && t >= lunge)
        {
            Contact();
        }
        if (!contact)
        {
            // Lunge: launching at the QB's waist, pads dropping.
            float u = EaseOut(t / lunge);
            Vector3 qbHipsLive = qbPose.Ready ? qbPose.hips.position : qb.position + Vector3.up * (0.53f * height);
            Vector3 target = qbHipsLive - drive * (0.33f * height) - Vector3.up * (0.06f * height);
            Vector3 hips = Vector3.Lerp(myHips0, target, u);
            Quaternion rotation = Quaternion.AngleAxis(35f * u, axis) * Quaternion.Slerp(myRot0, myYaw, Ease(t / (0.6f * lunge)));
            PlaceTackler(hips, rotation);
            return;
        }

        float tc = Time.time - contactTime;
        driveU = Mathf.Clamp01(tc / driveSeconds);
        fallU = Mathf.Clamp01((tc - driveSeconds) / fallSeconds);

        // QB: knees buckle (hips drop) and he's pushed back; then he goes over about his hips, accelerating like a
        // real fall, and comes to rest on the turf.
        float fallCurve = fallU * fallU;                            // gravity: slow to start, fastest at the end
        float hipsHeight = fallU <= 0f
            ? Mathf.Lerp(qbHipsHeight0, buckledHipsHeight * height, Ease(driveU))
            : Mathf.Lerp(buckledHipsHeight * height, lyingHipsHeight * height, Mathf.Pow(fallU, 1.5f));
        float pushed = driveDistance * height * (0.55f * EaseOut(driveU) + 0.45f * EaseOut(fallU));
        float tilt = 14f * Ease(driveU) + (qbEndTiltDegrees - 14f) * fallCurve;
        Quaternion qbRotation = Quaternion.AngleAxis(tilt, axis) * qbRot0;
        qbHipsNow = new Vector3(qbHips0.x, qbGround + hipsHeight, qbHips0.z) + drive * pushed;
        Vector3 qbRoot = qbHipsNow - (qbRotation * Quaternion.Inverse(qbRot0)) * qbHipsOffset0;
        Place(qb, qbBody, qbRoot, qbRotation);
        qbPlacedPosition = qbRoot;
        qbPlacedRotation = qbRotation;
        qbPlaced = true;

        // Tackler: drives through him, then rides him down, ending on top of his midsection.
        Vector3 onTop = qbHipsNow - drive * (0.3f * height) + Vector3.up * (0.13f * height);
        Vector3 driving = qbHipsNow - drive * (0.33f * height) - Vector3.up * (0.04f * height);
        Vector3 myHips = Vector3.Lerp(driving, onTop, fallCurve);
        myHips.y = Mathf.Max(myHips.y, myGround + 0.12f * height);
        float myTilt = Mathf.Lerp(35f, 80f, Mathf.Max(Ease(driveU) * 0.3f, fallCurve));
        PlaceTackler(myHips, Quaternion.AngleAxis(myTilt, axis) * myYaw);

        // Both freeze in their pose as they go down.
        if (qbAnimator != null)
        {
            qbAnimator.speed = Mathf.MoveTowards(qbAnimator.speed, 0f, qbAnimatorSpeed * Time.deltaTime / 0.12f);
        }
        if (myAnimator != null)
        {
            myAnimator.speed = Mathf.MoveTowards(myAnimator.speed, 0f, myAnimatorSpeed * Time.deltaTime / 0.12f);
        }
    }

    void PlaceTackler(Vector3 hips, Quaternion rotation)
    {
        Vector3 root = hips - (rotation * Quaternion.Inverse(myRot0)) * myHipsOffset0;
        Place(transform, myBody, root, rotation);
    }

    void Contact()
    {
        contact = true;
        contactTime = Time.time;
        qbRot0 = qb.rotation;
        qbHips0 = qbPose.Ready ? qbPose.hips.position : qb.position + Vector3.up * (0.53f * height);
        qbHipsOffset0 = qbHips0 - qb.position;
        qbHipsHeight0 = qbHips0.y - qbGround;
        qbHipsNow = qbHips0;
        if (qbPose.Ready)
        {
            qbFeet0[0] = qbPose.foot[0].position;
            qbFeet0[1] = qbPose.foot[1].position;
            ballArm = ball != null ? qbPose.ArmOf(ball) : -1;
        }
        // (From here the tackler's hips are placed relative to his frame at the hit.)
        Vector3 hipsNow = myPose.Ready ? myPose.hips.position : transform.position + Vector3.up * (0.53f * height);
        myRot0 = transform.rotation;
        myHipsOffset0 = hipsNow - transform.position;
        qbAnimatorSpeed = qbAnimator != null ? Mathf.Max(0.01f, qbAnimator.speed) : 1f;
        myAnimatorSpeed = myAnimator != null ? Mathf.Max(0.01f, myAnimator.speed) : 1f;
        Debug.Log("Sack: hit.");
    }

    /// <summary>Limbs, after the animators (called from the rusher's LateUpdate).</summary>
    public void LatePose()
    {
        if (qb == null)
        {
            return;
        }
        float t = Time.time - startTime;
        float reach = Ease(t / Mathf.Max(0.05f, lunge));
        Vector3 up = Vector3.up;

        // --- QB hips (for the tackler's hands)
        Vector3 qbHips = contact ? qbHipsNow : (qbPose.Ready ? qbPose.hips.position : qb.position + up * (0.53f * height));

        // --- Tackler: arms reaching for, then wrapped round, the QB's waist; head up; legs driving / trailing.
        if (myPose.Ready)
        {
            Vector3 myRight = Vector3.Cross(up, drive);
            myPose.BendSpineAbout(myRight, 12f * reach, -30f * reach);
            for (int i = 0; i < 2; i++)
            {
                float side = ProceduralBody.Side(i);
                // Round the back of his waist (beyond him, along the drive), hands nearly meeting.
                Vector3 wrap = qbHips + myRight * (side * 0.1f * height) + drive * (0.07f * height) + up * (0.02f * height);
                Vector3 reachOut = qbHips + myRight * (side * 0.13f * height) - drive * (0.08f * height);
                Vector3 hand = Vector3.Lerp(reachOut, wrap, contact ? Ease((Time.time - contactTime) / 0.06f) : 0f);
                myPose.ReachArm(i, hand, myRight * (side * 0.9f) - drive * 0.3f, reach);
            }
            if (contact)
            {
                // Legs trail behind him on the turf, knees down.
                float trail = Ease((Time.time - contactTime) / (driveSeconds + 0.5f * fallSeconds));
                Vector3 myHipsGround = new Vector3(myPose.hips.position.x, myGround + 0.04f * height, myPose.hips.position.z);
                for (int i = 0; i < 2; i++)
                {
                    float side = ProceduralBody.Side(i);
                    Vector3 myFoot = myHipsGround - drive * ((i == 0 ? 0.42f : 0.36f) * height) + myRight * (side * 0.1f * height);
                    myPose.PlaceFoot(i, myFoot, -up + drive * 0.3f, trail);
                }
            }
        }

        if (!contact || !qbPose.Ready)
        {
            return;
        }
        float tc = Time.time - contactTime;
        if (qbPlaced)
        {
            float moved = Vector3.Distance(qb.position, qbPlacedPosition);
            float turned = Quaternion.Angle(qb.rotation, qbPlacedRotation);
            if ((moved > 0.01f * height || turned > 1f) && !reportedOverride)
            {
                reportedOverride = true;
                Debug.Log($"Sack: something moved the QB after the sack placed him ({moved / (height / 1.88f):F2} m, {turned:F0} deg) - put back.");
            }
            Place(qb, qbBody, qbPlacedPosition, qbPlacedRotation);
        }
        if (!reportedRest && tc > driveSeconds + fallSeconds + 0.5f)
        {
            reportedRest = true;
            Debug.Log($"Sack: QB at rest {Vector3.Angle(qb.up, Vector3.up):F0} deg over, hips {(qbPose.hips.position.y - qbGround) / height:F2} of his height off the turf.");
        }
        float w = Ease(tc / 0.06f);
        Vector3 qbFwd = qbPose.ForwardRaw;
        Vector3 qbUp = qb.up;
        Vector3 qbSide = Vector3.Cross(qbUp, qbFwd).normalized;

        // --- QB spine: folds over the tackler at the hit, chin tucked; straightens out as he lands on his back.
        float fold = 22f * Ease(driveU) * (1f - Ease(fallU));
        qbPose.BendSpineAbout(qbSide, fold * w, 15f * w);

        // --- QB legs: feet planted (dragged with the push) while his knees buckle; then knees up, feet on the turf
        // ahead of his hips as he lies back.
        Vector3 pushedSoFar = Vector3.ProjectOnPlane(qbHipsNow - qbHips0, Vector3.up);
        Vector3 hipsGround = new Vector3(qbHipsNow.x, qbGround + 0.03f * height, qbHipsNow.z);
        for (int i = 0; i < 2; i++)
        {
            float side = ProceduralBody.Side(i);
            Vector3 planted = qbFeet0[i] + pushedSoFar * 0.6f;
            planted.y = qbGround + 0.03f * height;
            Vector3 lying = hipsGround - drive * ((i == 0 ? 0.36f : 0.3f) * height) + qbSide * (side * 0.12f * height);
            Vector3 foot = Vector3.Lerp(planted, lying, Ease(fallU));
            Vector3 knee = Vector3.Lerp(qbFwd, up - drive * 0.4f, Ease(fallU));
            qbPose.PlaceFoot(i, foot, knee, w);
        }

        // --- QB arms: ball tucked to his chest; the free arm reaches back for the turf as he goes over.
        Vector3 shoulders = 0.5f * (qbPose.upperArm[0].position + qbPose.upperArm[1].position);
        Vector3 chest = shoulders - qbUp * (0.13f * height) + qbFwd * (0.12f * height);
        for (int i = 0; i < 2; i++)
        {
            float side = ProceduralBody.Side(i);
            if (i == ballArm || ballArm < 0 && i == 1)
            {
                qbPose.ReachArm(i, chest + qbSide * (side * 0.03f * height), -qbFwd * 0.2f + qbSide * (side * 0.6f) - qbUp * 0.6f, w);
            }
            else
            {
                Vector3 brace = qbPose.upperArm[i].position + (drive * 0.55f - up * 0.55f + qbSide * (side * 0.45f)) * qbPose.armLength;
                Vector3 flung = qbPose.upperArm[i].position + (qbSide * (side * 0.6f) + up * 0.2f + drive * 0.2f) * qbPose.armLength;
                qbPose.ReachArm(i, Vector3.Lerp(flung, brace, Ease(fallU)), qbSide * side + up * 0.3f, w);
            }
        }
    }
}
