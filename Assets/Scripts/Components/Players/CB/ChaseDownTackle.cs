using UnityEngine;

/// <summary>
/// A chase-down tackle, played as a timed sequence (modelled on an NFL chase-down from behind):
///
///  1. Dive   - the CB leaves his feet and lays out at the runner from behind / the side, arms reaching for his
///              shoulders, and lands on his upper back with his arms around his chest.
///  2. Hang   - the runner carries him a step or two: the CB slides down to the waist with his arms locked around
///              it, his body swinging down and his knees dragging on the turf; the runner stumbles, bending at the
///              waist, still running but slowing.
///  3. Fall   - the runner's legs are gone: he pitches forward to the turf (face down), right arm out to break the
///              fall, ball tucked in his left; the CB rides him down and ends up lying across his back, arms still
///              around his waist, knees bent with his feet up in the air.
///  4. Slide  - they slide to a stop together.
///
/// Both bodies are moved directly (kinematic) for the whole sequence, so nothing can bounce, spin away or sink
/// into the ground; the limbs are posed in code over the animation (TackleAnimation for the CB, TackledPose for
/// the runner). Distances are fractions of the players' height; times are seconds.
/// </summary>
public class ChaseDownTackle : MonoBehaviour
{
    /// <summary>How many tackles are in progress (cheap to check every frame, unlike FindObjectOfType).</summary>
    public static int Active;
    bool counted;

    [Header("Timing (seconds)")]
    [Tooltip("Longest the dive takes (from leaving his feet to his chest hitting the runner). It's usually shorter: just the time to cover the gap at Dive Speed, so he never hangs on the runner's back before the hit lands.")]
    public float diveSeconds = 0.22f;
    [Tooltip("Shortest the dive takes (time to lay out).")]
    public float minDiveSeconds = 0.08f;
    [Tooltip("How fast he flies in the dive (meters per second, real size), closing on the runner.")]
    public float diveSpeedMetersPerSecond = 7f;
    [Tooltip("How far through the dive the hit lands on the runner (his arms and shoulder reach him before his chest does): from here the runner is going down while the tackler finishes the dive onto him.")]
    [Range(0.2f, 1f)] public float impactAtDiveFraction = 0.5f;
    public float hangSeconds = 0.1f;
    public float fallSeconds = 0.45f;
    public float slideSeconds = 0.45f;

    [Header("Tackler")]
    [Tooltip("How flat he lays out in the dive (degrees from upright).")]
    public float diveLayoutDegrees = 70f;
    [Tooltip("Least he lays out when he dives from close range (degrees from upright).")]
    public float minLayoutDegrees = 45f;
    [Tooltip("How far he's laid over while hanging on the runner's waist, low behind him with his knees dragging on the turf (degrees from upright).")]
    public float hangLeanDegrees = 55f;
    [Tooltip("How flat he ends up lying across the runner's back (degrees from upright).")]
    public float onTopLeanDegrees = 82f;
    [Tooltip("Where his chest first hits the runner (fraction of the runner's height: 0.6 = lower chest / ribs - up on him, an assertive hit, with his own waist still about level with the runner's in the dive; 0.72 = shoulders).")]
    public float firstGrabHeight = 0.6f;
    [Tooltip("Where he slides down to and locks his arms (fraction of the runner's height: 0.5 = waist).")]
    public float waistHeight = 0.5f;
    [Tooltip("How high the dive arcs (fraction of his height).")]
    public float diveHop = 0f;

    [Tooltip("Share of the hang it takes him to slide from the upper back down to the waist and get low (the rest he's dragged along there).")]
    [Range(0.1f, 1f)] public float slideDownShare = 0.45f;

    [Header("Runner")]
    [Tooltip("Most he's turned round (degrees), over the fall, towards the way he's driven. Kept small so he goes down the way he was facing (sideways or backwards if he was hit from the front) instead of spinning round - a big turn is what made his shoulders look swapped.")]
    public float maxTwistDegrees = 30f;
    [Tooltip("How fast the runner's legs keep going while he carries the tackler (share of his run animation speed at the end of the hang).")]
    [Range(0f, 1f)] public float runnerLegsKeepGoing = 0.7f;
    [Tooltip("How quickly the runner goes over at the hit (1 = steady fall, 3 = most of the way over while the tackler is still in the air, then easing onto the turf).")]
    [Range(1f, 6f)] public float fallSharpness = 3.5f;
    [Tooltip("The timings above (Hang Seconds, Fall Seconds, Fall Sharpness) are for a receiver at full speed going the way he's hit: his momentum carries him a step before he goes down. The slower he's going that way, the sooner and faster he drops; standing still he goes down at once:")]
    public float standingHangSeconds = 0f;
    [Range(1f, 8f)] public float standingFallSharpness = 4.5f;
    public float standingFallSeconds = 0.38f;

    // Set by Begin
    Rigidbody cbBody, runnerBody;
    // The runner: a WR (after a catch) or the QB (a sack).
    Transform runner;
    System.Func<Vector3> runnerVelocityOf;
    float runnerTopSpeed = 1f;
    System.Action runnerGoesDown;
    System.Func<Transform> runnerBall;
    TackleAnimation cbPose;
    TackledPose runnerPose;
    Animator cbAnimator, runnerAnimator;
    float height, groundY;
    float startTime, contactTime = -1f;
    bool contact;
    int side;                       // which side of the runner's back he comes in from (+1 = runner's right)
    Vector3 diveStartPivot;
    float diveDuration = 0.22f;     // this dive's length: the time to actually reach him
    float diveGapMeters;
    float layout = 70f;             // this dive's layout
    Quaternion diveStartYaw = Quaternion.identity;
    float diveEndTime;
    Quaternion diveStartRotation;
    Quaternion contactYaw;          // CB yaw at contact
    Vector3 runDirection = Vector3.forward;
    float runSpeed;
    Vector3 runnerStartPivot;
    Quaternion runnerYaw;             // the frame he falls in: facing the way he falls (away from the tackler)
    Quaternion runnerStartRotation;   // his own facing at the contact (kept: he may fall forward, sideways or back)
    Quaternion runnerChestTurn = Quaternion.identity; // 180 about up if his root faces opposite his chest
    Vector3 fallDirection = Vector3.forward;
    Quaternion currentFallFrame = Quaternion.identity;
    // The timings for this tackle (between the standing and full-speed values, by how fast he was going the way he's hit)
    float activeHang = 0.1f, activeFall = 0.4f, activeSharpness = 4f;
    Vector3 cbChestLocal;           // CB sternum relative to his pivot, in his own frame (from the posed skeleton)
    float runnerAnimatorSpeed = 1f, cbAnimatorSpeed = 1f;

    public bool Finished => contact && Time.time - contactTime > activeHang + activeFall + slideSeconds;

    public void Begin(Rigidbody tacklerBody, WR receiver, float playerHeight, float ground)
    {
        Rigidbody receiverBody = receiver.GetComponent<Rigidbody>();
        BeginOn(tacklerBody, receiver.transform, receiverBody,
            () => receiverBody != null ? receiverBody.velocity : Vector3.zero,
            receiver.GetTargetSpeed(), receiver.BeginScriptedTackle,
            () => receiver.caughtFootball != null ? receiver.caughtFootball.transform : null,
            playerHeight, ground);
    }

    /// <summary>
    /// Tackle any runner (the QB for a sack): his body (placed by the tackle from the hit on, so it must not be
    /// moved by anything else after goesDown), how fast he's going, his top speed (units/s), what to call at the
    /// hit (stop his own movement) and the ball he holds (tucked as he goes down).
    /// </summary>
    public void BeginOn(Rigidbody tacklerBody, Transform runnerTransform, Rigidbody runnerRigidbody, System.Func<Vector3> velocityOf,
        float topSpeed, System.Action goesDown, System.Func<Transform> ballOf, float playerHeight, float ground)
    {
        cbBody = tacklerBody;
        runner = runnerTransform;
        runnerBody = runnerRigidbody;
        runnerVelocityOf = velocityOf;
        runnerTopSpeed = Mathf.Max(1e-3f, topSpeed);
        runnerGoesDown = goesDown;
        runnerBall = ballOf;
        Transform receiver = runnerTransform;
        height = playerHeight;
        groundY = ground;
        startTime = Time.time;
        cbAnimator = GetComponent<Animator>();
        runnerAnimator = runnerTransform.GetComponent<Animator>();
        cbAnimatorSpeed = cbAnimator != null ? cbAnimator.speed : 1f;

        cbPose = GetComponent<TackleAnimation>();
        if (cbPose == null)
        {
            cbPose = gameObject.AddComponent<TackleAnimation>();
        }
        cbChestLocal = Vector3.up * (0.7f * height);

        Vector3 fromRunner = Vector3.ProjectOnPlane(transform.position - receiver.transform.position, Vector3.up);
        side = Vector3.Dot(fromRunner, receiver.transform.right) >= 0f ? 1 : -1;

        diveStartPivot = cbBody.position;
        diveStartRotation = cbBody.rotation;

        // The dive lasts only as long as it takes his chest to actually reach the runner's back. (It used to be a
        // fixed 0.22 s: from close range he was on the runner's back with his arms round him well before the hit
        // "landed", so the runner stood there untouched for most of the dive.) Laid out, his chest is already
        // ~2/3 of his height in front of his feet, so only the rest of the gap has to be flown.
        float unitsPerMeter = height / 1.88f;
        Vector3 gapVector = Vector3.ProjectOnPlane(receiver.transform.position - transform.position, Vector3.up);
        // From close range he doesn't lay out as flat (a lunge more than a dive): just enough that his chest reaches
        // the runner's back, never flatter than Dive Layout Degrees.
        float gapToBack = gapVector.magnitude - 0.155f * height;
        layout = Mathf.Clamp(Mathf.Asin(Mathf.Clamp01(gapToBack / (0.7f * height))) * Mathf.Rad2Deg, Mathf.Min(minLayoutDegrees, diveLayoutDegrees), diveLayoutDegrees);
        float chestReach = Mathf.Sin(layout * Mathf.Deg2Rad) * 0.7f * height;
        float flyDistance = Mathf.Max(0f, gapVector.magnitude - 0.155f * height - chestReach);
        Vector3 runnerVelocityNow = Vector3.ProjectOnPlane(RunnerVelocity(), Vector3.up);
        float runningAway = gapVector.sqrMagnitude > 1e-4f ? Mathf.Max(0f, Vector3.Dot(runnerVelocityNow, gapVector.normalized)) : 0f;
        float closing = Mathf.Max(0.3f * diveSpeedMetersPerSecond * unitsPerMeter, diveSpeedMetersPerSecond * unitsPerMeter - runningAway);
        diveDuration = Mathf.Clamp(flyDistance / closing, minDiveSeconds, diveSeconds);
        diveGapMeters = gapVector.magnitude / unitsPerMeter;
        cbBody.isKinematic = true;
        cbBody.interpolation = RigidbodyInterpolation.None; // placed exactly every frame (see Update)
        foreach (Collider mine in GetComponentsInChildren<Collider>())
        {
            foreach (Collider his in receiver.GetComponentsInChildren<Collider>())
            {
                Physics.IgnoreCollision(mine, his, true);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // Bodies (FixedUpdate)
    // ---------------------------------------------------------------------------------------------------------

    static float Ease(float u) => Mathf.SmoothStep(0f, 1f, u);

    Vector3 RunnerVelocity() => runnerVelocityOf != null ? runnerVelocityOf() : (runnerBody != null ? runnerBody.velocity : Vector3.zero);

    /// <summary>A point on the runner's back: height h up his body, on the side the CB came from, at his chest's depth.</summary>
    Vector3 ContactPoint(Vector3 runnerPivot, Quaternion runnerRotation, float h)
    {
        Vector3 back = new Vector3(side * 0.45f, 0f, -1f).normalized;
        float depth = 0.09f * height + 0.065f * height; // half his body + the CB's chest
        return runnerPivot + runnerRotation * (Vector3.up * h + back * depth);
    }

    Quaternion CbRotation(Quaternion yaw, float leanDegrees)
    {
        return yaw * Quaternion.AngleAxis(leanDegrees, Vector3.right);
    }

    /// <summary>
    /// The sequence runs every rendered frame (not on the physics steps), and the bodies are placed exactly where
    /// they belong this frame: no waiting for the next physics step and no interpolation lag behind it, so the
    /// runner reacts on the very frame the tackler reaches him.
    /// </summary>
    void Update()
    {
        Step();
    }

    static void Place(Rigidbody body, Vector3 position, Quaternion rotation)
    {
        body.transform.SetPositionAndRotation(position, rotation);
        body.position = position;
        body.rotation = rotation;
    }

    public void Step()
    {
        if (runnerBody == null)
        {
            return;
        }
        if (!contact)
        {
            DiveStep();
        }
        else
        {
            AfterContactStep();
        }
    }

    void DiveStep()
    {
        float elapsed = Time.time - startTime;
        float remaining = Mathf.Max(0f, diveDuration - elapsed);
        float u = Mathf.Clamp01(elapsed / Mathf.Max(0.02f, diveDuration));
        float ease = 1f - (1f - u) * (1f - u); // fast off his feet, then reaching

        // The runner is still running (under the player's control): aim at where he'll be at the contact.
        Vector3 runnerVelocity = Vector3.ProjectOnPlane(RunnerVelocity(), Vector3.up);
        Vector3 runnerThen = runnerBody.position + runnerVelocity * remaining;
        // The side of him facing the tackler (his back on a chase-down; his front if he's turned to face him).
        Vector3 across = Vector3.ProjectOnPlane(runnerThen - diveStartPivot, Vector3.up);
        Quaternion runnerYawNow = across.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(across.normalized, Vector3.up)
            : Quaternion.LookRotation(Vector3.ProjectOnPlane(runner.forward, Vector3.up).normalized, Vector3.up);
        Vector3 contactThen = ContactPoint(runnerThen, runnerYawNow, firstGrabHeight * height);

        Vector3 toContact = Vector3.ProjectOnPlane(contactThen - diveStartPivot, Vector3.up);
        Quaternion yaw = toContact.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(toContact.normalized, Vector3.up) : diveStartRotation;
        Quaternion startYaw = Quaternion.LookRotation(Vector3.ProjectOnPlane(diveStartRotation * Vector3.forward, Vector3.up).normalized, Vector3.up);
        Quaternion rotation = CbRotation(Quaternion.Slerp(startYaw, yaw, ease), layout * ease);
        Vector3 pivotThen = contactThen - CbRotation(yaw, layout) * cbChestLocal;
        Vector3 pivot = Vector3.Lerp(diveStartPivot, pivotThen, ease) + Vector3.up * (Mathf.Sin(Mathf.PI * u) * diveHop * height);
        Place(cbBody, pivot, rotation);

        if (u >= impactAtDiveFraction || remaining <= 0f)
        {
            // Impact: his reaching arms and shoulder land while he's still flying the last bit of the dive, so the
            // runner is hit (and starts going down) from here; the tackler finishes his dive onto him.
            diveStartYaw = startYaw;
            diveEndTime = startTime + diveDuration;
            contact = true;
            contactTime = Time.time;
            contactYaw = yaw;
            runSpeed = runnerVelocity.magnitude;
            runDirection = runSpeed > 0.2f * height ? runnerVelocity / runSpeed : Vector3.ProjectOnPlane(runner.forward, Vector3.up).normalized;
            // He goes down away from the tackler (driven the way the tackler was flying), not necessarily the way
            // he's facing: a receiver who's stopped to catch facing the QB falls backwards / to the side.
            Vector3 drive = Vector3.ProjectOnPlane(runnerBody.position - cbBody.position, Vector3.up);
            drive = drive.sqrMagnitude > 1e-4f ? drive.normalized : runDirection;
            float running = Mathf.Clamp01(runSpeed / (2f * height));
            // Mostly the way the tackler's force drives him; a fast runner's own momentum pulls it a little his way.
            fallDirection = Vector3.Slerp(drive, runDirection, 0.25f * running).normalized;
            if (Vector3.Dot(runDirection, fallDirection) < 0f || runSpeed < 0.2f * height)
            {
                runDirection = fallDirection; // whatever speed he has left carries him the way he falls
            }
            runnerYaw = Quaternion.LookRotation(fallDirection, Vector3.up);
            // How much momentum he has going the way he's hit (0 = standing / going the other way, 1 = full speed):
            // that's what carries him on before he goes down.
            float carry = Mathf.Clamp01(Vector3.Dot(runnerVelocity, fallDirection) / Mathf.Max(1e-3f, runnerTopSpeed));
            activeHang = Mathf.Lerp(standingHangSeconds, hangSeconds, carry);
            activeFall = Mathf.Lerp(standingFallSeconds, fallSeconds, carry);
            activeSharpness = Mathf.Lerp(standingFallSharpness, fallSharpness, carry);
            float unitsPerMeterLog = height / 1.88f;
            Debug.Log($"Tackle: dive {diveDuration:F2} s from {diveGapMeters:F2} m away, laid out {layout:F0} deg. Receiver speed {runSpeed / unitsPerMeterLog * 2.237f:F1} mph, " +
                      $"{Vector3.Dot(runnerVelocity, fallDirection) / unitsPerMeterLog * 2.237f:F1} mph of it the way he's hit (carry {carry:F2}) -> " +
                      $"carried on {activeHang:F3} s (max {hangSeconds:F2}), down in {activeHang + activeFall:F2} s, fall sharpness {activeSharpness:F1}.");
            runnerStartRotation = runnerBody.rotation;
            // Which way his chest faces relative to his root object (on this character the root faces backwards).
            runnerChestTurn = Quaternion.identity;
            // (his facing from his feet - his toes point the way his chest does)
            if (Vector3.Dot(TackledPose.ToesForward(runnerAnimator, runner), runner.forward) < 0f)
            {
                runnerChestTurn = Quaternion.AngleAxis(180f, Vector3.up);
            }
            runnerStartPivot = runnerBody.position; // where he is at the hit: the fall starts from here
            runnerGoesDown?.Invoke();
            runnerBody.interpolation = RigidbodyInterpolation.None;
            runnerAnimatorSpeed = runnerAnimator != null ? runnerAnimator.speed : 1f;
            runnerPose = runner.GetComponent<TackledPose>();
            if (runnerPose == null)
            {
                runnerPose = runner.gameObject.AddComponent<TackledPose>();
            }
            runnerPose.CaptureArms(runnerBall != null ? runnerBall() : null); // arms curl in from where they are now (no snap), ball tucked
            AfterContactStep(); // the runner starts going down on this same frame
        }
    }

    // Where everyone is during the tackle (diagnosing anyone sliding across the field)
    int trackStage = -1;
    Vector3 trackRunnerStart, trackHipsStart, trackCbStart;

    void TrackPositions(float t)
    {
        int stage = t < activeHang ? 0 : (t < activeHang + activeFall ? 1 : (t < activeHang + activeFall + slideSeconds ? 2 : 3));
        if (stage == trackStage)
        {
            return;
        }
        Animator anim = runnerAnimator;
        Transform hipsBone = anim != null && anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.Hips) : null;
        Vector3 hips = hipsBone != null ? hipsBone.position : runner.position;
        float m = height / 1.88f;
        if (trackStage < 0)
        {
            trackRunnerStart = runner.position;
            trackHipsStart = hips;
            trackCbStart = transform.position;
        }
        QB qbNow = FindObjectOfType<QB>();
        string toQb(Vector3 p) => qbNow != null ? $"{Vector3.Distance(Vector3.ProjectOnPlane(p, Vector3.up), Vector3.ProjectOnPlane(qbNow.transform.position, Vector3.up)) / m:F1} m from the QB" : "";
        string[] names = { "hit", "landed on him", "down", "stopped" };
        Debug.Log($"Tackle positions at '{names[stage]}' ({t:F2} s): receiver root moved {Vector3.Distance(runner.position, trackRunnerStart) / m:F2} m ({toQb(runner.position)}), " +
                  $"his hips moved {Vector3.Distance(hips, trackHipsStart) / m:F2} m, CB moved {Vector3.Distance(transform.position, trackCbStart) / m:F2} m ({toQb(transform.position)}). " +
                  $"Fall direction {fallDirection}, carry direction {runDirection}, run speed {runSpeed / m:F2} m/s, root motion {(anim != null && anim.applyRootMotion)}.");
        trackStage = stage;
    }

    void AfterContactStep()
    {
        float t = Time.time - contactTime;
        float total = activeHang + activeFall + slideSeconds;
        TrackPositions(t);

        // Runner: slowing to a stop along his line, stumbling, then pitching forward onto the turf.
        float tc = Mathf.Min(t, total);
        float distance = runSpeed * (tc - tc * tc / (2f * total));
        // One continuous fall from the moment of the hit to the turf: he starts going over at once (fastest right
        // at the hit, his legs taken out) and eases onto the ground as the hang and fall end; while he falls he's
        // turned round to face the way the tackler drives him, finishing as he lands.
        float down = Mathf.Clamp01(t / Mathf.Max(0.05f, activeHang + activeFall));
        float pitch = 90f * (1f - Mathf.Pow(1f - down, activeSharpness));
        // Tipped over towards the fall direction (about the horizontal axis across it), from his own facing.
        Quaternion tip = Quaternion.AngleAxis(pitch, Vector3.Cross(Vector3.up, fallDirection));
        // While he falls he turns to face the way he is being driven (up to Max Twist Degrees), finishing as he lands,
        // down chest-first along the tackler's force, as in the reference.
        // (turning his chest - not his root, which faces the other way on this character - towards the fall)
        Quaternion faceFall = Quaternion.RotateTowards(runnerStartRotation, runnerYaw * runnerChestTurn, maxTwistDegrees);
        float twist = Ease(down);
        Quaternion runnerRotation = tip * Quaternion.Slerp(runnerStartRotation, faceFall, twist);
        Quaternion fallFrame = tip * runnerYaw;   // same tip, in the frame facing the fall: where the CB holds on
        currentFallFrame = fallFrame;
        // Lying, his body's centre line sits his half-thickness above the turf (not through it).
        Vector3 runnerPivot = runnerStartPivot + runDirection * distance + Vector3.up * (Mathf.Sin(pitch * Mathf.Deg2Rad) * 0.1f * height);
        Place(runnerBody, runnerPivot, runnerRotation);

        // CB, still finishing his dive: flying on to the spot on the runner's back (which is now moving with the
        // runner as he goes down).
        if (Time.time < diveEndTime)
        {
            float du = Mathf.Clamp01((Time.time - startTime) / Mathf.Max(0.02f, diveDuration));
            float de = 1f - (1f - du) * (1f - du);
            Vector3 target = ContactPoint(runnerPivot, fallFrame, firstGrabHeight * height) - CbRotation(contactYaw, layout) * cbChestLocal;
            Place(cbBody, Vector3.Lerp(diveStartPivot, target, de), CbRotation(Quaternion.Slerp(diveStartYaw, contactYaw, de), layout * de));
            return;
        }
        t = Time.time - diveEndTime; // the tackler's own hang / ride-down timing starts once he's landed on him

        // CB: chest slides from the upper back to the waist, body swinging down (knees dragging), then riding him
        // down to lie across his back.
        // Slides down to the waist and gets low quickly (as in the reference), then is dragged along there.
        float slide = Ease(t / Mathf.Max(0.02f, activeHang * slideDownShare));
        float grab = Mathf.Lerp(firstGrabHeight, waistHeight, slide) * height;
        Vector3 contactPoint = ContactPoint(runnerPivot, fallFrame, grab);
        float lean;
        if (t < activeHang)
        {
            lean = Mathf.Lerp(layout, hangLeanDegrees, slide);
        }
        else
        {
            lean = Mathf.Lerp(hangLeanDegrees, onTopLeanDegrees, Ease((t - activeHang) / Mathf.Max(0.02f, activeFall)));
        }
        // He comes round behind the runner, a little to the side he came from.
        Vector3 behind = Quaternion.AngleAxis(-side * 25f, Vector3.up) * fallDirection;
        Quaternion yaw = Quaternion.Slerp(contactYaw, Quaternion.LookRotation(behind, Vector3.up), slide);
        Quaternion rotation = CbRotation(yaw, lean);
        Vector3 pivot = contactPoint - rotation * cbChestLocal;
        Place(cbBody, pivot, rotation);
    }

    // ---------------------------------------------------------------------------------------------------------
    // Limbs (LateUpdate, after the animators)
    // ---------------------------------------------------------------------------------------------------------

    public void LatePose()
    {
        if (runner == null || cbPose == null)
        {
            return;
        }
        float sinceStart = Time.time - startTime;
        float weight = Ease(sinceStart / 0.08f);
        Transform runnerTransform = runner;
        Vector3 right = transform.right, up = transform.up, forward = transform.forward;

        float t = contact ? Time.time - contactTime : -1f;
        float hang = contact ? Ease(t / Mathf.Max(0.02f, activeHang * slideDownShare)) : 0f;
        float hangAll = contact ? Ease(t / Mathf.Max(0.02f, activeHang)) : 0f;
        float fall = contact ? Ease((t - activeHang) / Mathf.Max(0.02f, activeFall)) : 0f;

        // --- CB arms: reaching for the shoulders in the dive, then locked around him, sliding to the waist.
        float diveU = Mathf.Clamp01(sinceStart / Mathf.Max(0.02f, diveDuration));
        float grabFraction = contact ? Mathf.Lerp(firstGrabHeight, waistHeight, hang) : firstGrabHeight;
        float h = grabFraction * height;
        // In the runner's own frame: reaching = at the sides of his back; locked = hands meeting at the front of him.
        // (reaching in, hands about hip-width apart - not spread wide like a skydiver)
        Vector3 reachLeft = new Vector3(-0.11f * height, h + 0.03f * height, -0.04f * height);
        Vector3 reachRight = new Vector3(0.11f * height, h + 0.03f * height, -0.04f * height);
        // Locked round his waist: hands clasped round the front of his hips, wide enough to be outside his body;
        // as he goes down onto his front they work round to his flanks (not through him into the turf), so the
        // arms stay wrapped round the outside of his waist to the end.
        float onFront = contact ? Ease((t - activeHang) / Mathf.Max(0.05f, activeFall)) : 0f;
        Vector3 lockedLeft = Vector3.Lerp(new Vector3(-0.09f * height, h, 0.08f * height), new Vector3(-0.13f * height, h, 0.01f * height), onFront);
        Vector3 lockedRight = Vector3.Lerp(new Vector3(0.09f * height, h, 0.08f * height), new Vector3(0.13f * height, h, 0.01f * height), onFront);
        // His arms are already closing round him as he arrives, and fully locked within a few hundredths of a
        // second of the hit.
        float closeFrom = 0.6f * impactAtDiveFraction;
        float wrapped = contact ? Mathf.Max(0.6f, Ease(t / 0.06f))
                                : 0.6f * Ease((diveU - closeFrom) / Mathf.Max(0.01f, impactAtDiveFraction - closeFrom));
        // (In the frame facing the way he'll fall - i.e. from the tackler's side - tipped over with him.)
        Quaternion holdFrame = runnerTransform.rotation;
        if (contact)
        {
            holdFrame = currentFallFrame;
        }
        else
        {
            Vector3 toRunner = Vector3.ProjectOnPlane(runnerTransform.position - transform.position, Vector3.up);
            if (toRunner.sqrMagnitude > 1e-4f)
            {
                holdFrame = Quaternion.LookRotation(toRunner.normalized, Vector3.up);
            }
        }
        Vector3 leftHand = runnerTransform.position + holdFrame * Vector3.Lerp(reachLeft, lockedLeft, wrapped);
        Vector3 rightHand = runnerTransform.position + holdFrame * Vector3.Lerp(reachRight, lockedRight, wrapped);

        // --- CB legs: trailing in the dive; knees dragging on the turf while hanging on; on top, knees bent with
        // the feet up in the air.
        Vector3 hips = transform.position + up * (0.53f * height);
        Vector3 Local(float x, float y, float z) => transform.position + right * (x * height) + up * (y * height) + forward * (z * height);
        float nearSign = -side; // the leg away from the runner trails straight
        // Dive legs: the push-off leg trailing straight, the other only half bent (it was bent ~90 degrees with the
        // foot up behind him - the "skydiver" look).
        Vector3 diveLeft = Local(-0.1f, nearSign < 0 ? 0.2f : 0.23f, nearSign < 0 ? -0.42f : -0.32f);
        Vector3 diveRight = Local(0.1f, nearSign > 0 ? 0.2f : 0.23f, nearSign > 0 ? -0.42f : -0.32f);
        Vector3 groundBehind = Vector3.ProjectOnPlane(-forward, Vector3.up).normalized;
        Vector3 hipsOnGround = new Vector3(hips.x, groundY + 0.04f * height, hips.z);
        Vector3 dragLeft = hipsOnGround + groundBehind * (0.32f * height) - right * (0.1f * height);
        Vector3 dragRight = hipsOnGround + groundBehind * (0.36f * height) + right * (0.1f * height);
        // At rest (once they've slid to a stop): legs nearly straight, running back from his hips down to the turf.
        Vector3 bodyBack = Vector3.ProjectOnPlane(-up, Vector3.up);
        bodyBack = bodyBack.sqrMagnitude > 1e-4f ? bodyBack.normalized : groundBehind;
        Vector3 restLeft = new Vector3(hips.x, groundY + 0.04f * height, hips.z) + bodyBack * (0.44f * height) - right * (0.1f * height);
        Vector3 restRight = new Vector3(hips.x, groundY + 0.04f * height, hips.z) + bodyBack * (0.46f * height) + right * (0.1f * height);
        Vector3 leftFoot, rightFoot;
        if (!contact)
        {
            leftFoot = diveLeft;
            rightFoot = diveRight;
        }
        else if (t < activeHang)
        {
            leftFoot = Vector3.Lerp(diveLeft, dragLeft, hang);
            rightFoot = Vector3.Lerp(diveRight, dragRight, hang);
        }
        else
        {
            // On the way down his legs straighten out smoothly from the drag, so they're straight (just a soft
            // knee) by the time he hits the turf, and stay that way through the slide.
            float straighten = Ease((t - activeHang) / Mathf.Max(0.05f, 0.85f * activeFall));
            leftFoot = Vector3.Lerp(dragLeft, restLeft, straighten);
            rightFoot = Vector3.Lerp(dragRight, restRight, straighten);
        }

        float spineBend = contact ? Mathf.Lerp(10f, 20f, hang) : 10f;
        float headUp = contact ? Mathf.Lerp(45f, 15f, fall) : 45f;
        // Knees and elbows point the way he's driving the runner (not down at the turf) while he's flying, easing
        // back to their own bend once he's landed on him.
        Vector3 driveDirection = Vector3.ProjectOnPlane(runnerTransform.position - transform.position, Vector3.up);
        if (contact)
        {
            driveDirection = fallDirection;
        }
        float flying = !contact || Time.time < diveEndTime ? 1f : 1f - Ease((Time.time - diveEndTime) / 0.12f);
        cbPose.ApplyPose(weight, spineBend, headUp, 30f * -side, leftFoot, rightFoot, leftHand, rightHand, 0.7f,
            driveDirection, 0.8f * flying);
        if (cbPose.HasChestOffset)
        {
            cbChestLocal = Quaternion.Inverse(transform.rotation) * cbPose.ChestOffset;
        }
        if (cbAnimator != null && contact)
        {
            cbAnimator.speed = Mathf.MoveTowards(cbAnimator.speed, 0f, 4f * Time.deltaTime);
        }

        // --- Runner: stumbling while he still runs (his run keeps going, slowing), then frozen as he falls;
        // waist bent, ball tucked, right arm out to break the fall; legs buckled in the stumble, straight back
        // behind him once he's down.
        if (contact && runnerPose != null)
        {
            if (runnerAnimator != null)
            {
                // His legs keep driving (a stumbling run) while he carries him, then stop as he goes down.
                float wantSpeed = t < activeHang ? Mathf.Lerp(runnerAnimatorSpeed, runnerLegsKeepGoing * runnerAnimatorSpeed, hangAll) : 0f;
                runnerAnimator.speed = Mathf.MoveTowards(runnerAnimator.speed, wantSpeed, 3f * Time.deltaTime);
            }
            float runnerWeight = Ease(t / 0.06f);
            // Knees buckle right away at the hit, then the legs trail out straight behind him on the turf.
            float buckle = Ease(t / 0.05f);
            float legWeight = buckle;
            float legBend = t < activeHang ? 0.95f * buckle : Mathf.Lerp(0.95f, 0.15f, fall);
            float brace = 0f; // (arms stay curled round the ball, no reaching out to break the fall)
            runnerPose.ApplyPose(runnerWeight, Mathf.Lerp(0f, 15f, hangAll) * (1f - fall), legWeight, legBend, 1f, brace, height, fallDirection);
        }
    }

    void OnEnable()
    {
        if (!counted)
        {
            counted = true;
            Active++;
        }
    }

    void OnDestroy()
    {
        if (counted)
        {
            counted = false;
            Active = Mathf.Max(0, Active - 1);
        }
    }
}

