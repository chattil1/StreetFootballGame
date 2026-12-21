using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Full-team play: the left stick (or WASD / arrow keys) now runs the QB, the way it used to run WRX.
///
/// Like the WR he turns towards the stick and runs forward at his top speed, speeding up at a real NFL rate, with the
/// WR's run animation (the QB's Animator switches to the WR's controller while he runs and back to his own when he
/// stops or throws) and run arm swing, his other arm carrying the ball at his chest.
///
/// Scrambling: behind the line he runs with the ball up in both hands, ready to throw on the run; once he crosses
/// the line of scrimmage he can't throw any more - he tucks it high and tight and runs, and defenders tackle him.
///
/// Before the snap he's in the shotgun stance (knees bent, hands out in front for the snap). Pressing a throw button stops him and
/// turns him to face the receiver for the throw. The camera follows him (same offset) until the ball is thrown.
/// </summary>
[DefaultExecutionOrder(50)]
public class QBRunner : MonoBehaviour
{
    [Tooltip("QB top speed in mph (NFL QBs: ~17 for a pocket passer, ~21 for the fastest).")]
    public float topSpeedMph = 18f;
    [Tooltip("How fast he gains speed, mph per second (same as the WR's).")]
    public float accelerationMphPerSecond = 10f;
    [Tooltip("Degrees per second he turns towards the stick.")]
    public float turnSpeed = 720f;
    [Tooltip("Stick dead zone.")]
    public float deadZone = 0.2f;
    [Tooltip("The camera keeps its offset from him while he moves, until the throw.")]
    public bool cameraFollows = true;

    QB qb;
    Animator animator;
    RuntimeAnimatorController qbController;
    RuntimeAnimatorController runController;
    bool qbRootMotion;
    bool usingRunController;
    ProceduralBody body;
    Vector3 velocity;
    Vector3 position;
    Transform cameraTransform;
    Vector3 lastPosition;
    int ballArm = -2;
    float tuck;

    [Header("Throw on the run (hold RT + a throw button)")]
    [Tooltip("Seconds from the button to the ball leaving his hand (wind-up and arm coming through).")]
    public float runThrowReleaseSeconds = 0.5f;
    [Tooltip("Seconds of follow-through after the release before his arms go back to running.")]
    public float runThrowFollowSeconds = 0.3f;
    [Tooltip("His running speed while he throws (fraction of the stick's speed).")]
    public float runThrowSpeedFactor = 0.8f;
    bool runThrow;
    bool runThrowReleased;
    float runThrowStart = -1f;
    Transform runThrowTarget;
    System.Action runThrowRelease;
    float underCenter = 1f;
    float groundY;
    Rigidbody rb;

    public Vector3 Velocity => velocity;

    public void Init(QB qb, RuntimeAnimatorController runController)
    {
        this.qb = qb;
        this.runController = runController;
        animator = GetComponent<Animator>();
        qbController = animator != null ? animator.runtimeAnimatorController : null;
        qbRootMotion = animator != null && animator.applyRootMotion;
        body = new ProceduralBody(transform, animator);
        position = transform.position;
        groundY = position.y;
        // A body for the sack to move him with (kinematic: moved by this script, then by the sack).
        rb = GetComponent<Rigidbody>();
        if (rb == null)
        {
            rb = gameObject.AddComponent<Rigidbody>();
        }
        rb.isKinematic = true;
        rb.useGravity = false;
        rb.detectCollisions = false;
        rb.interpolation = RigidbodyInterpolation.None;
        lastPosition = position;
        QBTestCamera.Attach(transform); // close-up camera for recording him (Display 2; T shows it in the main view)
        GameObject cam = GameObject.Find("Camera");
        cameraTransform = cam != null ? cam.transform : (Camera.main != null ? Camera.main.transform : null);
    }

    float UnitsPerMeter => PlayController.Instance != null ? PlayController.Instance.UnitsPerMeter : 33.5f;

    Vector2 ReadStick()
    {
        Vector2 stick = Vector2.zero;
        foreach (Gamepad pad in Gamepad.all)
        {
            Vector2 s = pad.leftStick.ReadValue();
            if (s.sqrMagnitude > stick.sqrMagnitude)
            {
                stick = s;
            }
        }
        Keyboard keyboard = Keyboard.current;
        if (keyboard != null)
        {
            Vector2 k = new Vector2(
                (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed ? 1f : 0f),
                (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed ? 1f : 0f));
            if (k.sqrMagnitude > stick.sqrMagnitude)
            {
                stick = Vector2.ClampMagnitude(k, 1f);
            }
        }
        return stick.magnitude > deadZone ? stick : Vector2.zero;
    }

    public bool Throwing => qb != null && (qb.thrown || (!usingRunController && animator != null && animator.GetBool("isThrowing")));

    /// <summary>The throw-on-the-run modifier is held: right trigger on a pad, or Left Shift on the keyboard.</summary>
    public static bool ThrowOnRunHeld()
    {
        foreach (Gamepad pad in Gamepad.all)
        {
            if (pad.rightTrigger.ReadValue() > 0.4f)
            {
                return true;
            }
        }
        return Keyboard.current != null && Keyboard.current.leftShiftKey.isPressed;
    }

    /// <summary>
    /// Throw on the run: he keeps running where the stick says while his upper body throws (code animation:
    /// shoulders turn side-on with the ball back by his ear and the other arm pointing at the receiver, then the
    /// shoulders whip round, the arm comes over the top and the ball leaves his hand, then the follow-through
    /// across his body). release is called at the moment the ball leaves his hand.
    /// </summary>
    public bool BeginRunningThrow(GameObject receiver, System.Action release)
    {
        if (runThrow || receiver == null || !body.Ready)
        {
            return false;
        }
        runThrow = true;
        runThrowReleased = false;
        runThrowStart = Time.time;
        runThrowStartForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        runThrowTargetPoint = receiver.transform.position;
        runThrowTarget = receiver.transform;
        runThrowRelease = release;
        return true;
    }

    public bool ThrowingOnRun => runThrow;


    void Update()
    {
        long perfStart = PlayPerf.Now;
        TimedUpdate();
        PlayPerf.Add("QBRunner", perfStart);
    }

    void TimedUpdate()
    {
        PlayController play = PlayController.Instance;
        if (qb == null || play == null)
        {
            return;
        }
        float dt = Time.deltaTime;
        float mphToUnits = 0.44704f * UnitsPerMeter;
        float topSpeed = topSpeedMph * mphToUnits;
        float acceleration = accelerationMphPerSecond * mphToUnits;
        bool canRun = play.Live && (!Throwing || runThrow) && !play.PlayOver;
        Vector2 stick = canRun ? ReadStick() : Vector2.zero;
        position = transform.position;

        if (runThrow)
        {
            // Throwing on the run: his body turns side-on (glove side to the target) for the stride and cocking, then
            // round to the target through the release, while he keeps moving the way the stick says.
            transform.rotation = RunThrowFacing(dt);
        }
        if (stick.sqrMagnitude > 0f)
        {
            // Same controls as the WR: stick up = downfield (world +Z), right = world +X.
            Vector3 wantDirection = new Vector3(stick.x, 0f, stick.y).normalized;
            Quaternion want = Quaternion.LookRotation(wantDirection, Vector3.up);
            if (!runThrow)
            {
                transform.rotation = Quaternion.RotateTowards(transform.rotation, want, turnSpeed * dt);
            }
            Vector3 forward = runThrow ? wantDirection : Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            Vector3 wantVelocity = forward * topSpeed * Mathf.Clamp01(stick.magnitude * 1.25f) * (runThrow ? runThrowSpeedFactor : 1f);
            float turning = velocity.sqrMagnitude > 1e-4f ? Mathf.Clamp01(Vector3.Angle(velocity, wantVelocity) / 45f) : 0f;
            velocity = Vector3.MoveTowards(velocity, wantVelocity, acceleration * Mathf.Lerp(1f, 3f, turning) * dt);
            UseRunController(true);
        }
        else
        {
            velocity = Vector3.MoveTowards(velocity, Vector3.zero, 3f * acceleration * dt);
            if (usingRunController && velocity.magnitude < 0.08f * topSpeed)
            {
                UseRunController(false);
            }
        }
        if (usingRunController)
        {
            animator.SetBool("runningForward", velocity.magnitude > 0.08f * topSpeed);
        }
        position += velocity * dt;
        position.y = groundY;
        transform.position = position;
        if (rb != null)
        {
            rb.position = position;
            rb.rotation = transform.rotation;
        }
    }

    void UseRunController(bool run)
    {
        if (animator == null || runController == null || qbController == null || run == usingRunController)
        {
            return;
        }
        usingRunController = run;
        animator.runtimeAnimatorController = run ? runController : qbController;
        animator.applyRootMotion = run ? false : qbRootMotion;
    }

    /// <summary>He's sacked: the tackle moves and poses him from here.</summary>
    public void Sacked()
    {
        velocity = Vector3.zero;
        enabled = false;
    }

    /// <summary>Called as a throw button is pressed: stop, back to the QB's own animation, face the receiver.</summary>
    public void PrepareForThrow(GameObject receiver)
    {
        velocity = Vector3.zero;
        UseRunController(false);
        if (receiver != null)
        {
            Vector3 to = Vector3.ProjectOnPlane(receiver.transform.position - transform.position, Vector3.up);
            if (to.sqrMagnitude > 1e-4f)
            {
                transform.rotation = Quaternion.LookRotation(to.normalized, Vector3.up);
            }
        }
    }

    void LateUpdate()
    {
        long perfStart = PlayPerf.Now;
        TimedLateUpdate();
        PlayPerf.Add("QBRunner", perfStart);
    }

    void TimedLateUpdate()
    {
        PlayController play = PlayController.Instance;
        if (qb == null || play == null)
        {
            return;
        }
        // Camera follows him until the throw (the in-air camera takes over from wherever it is then).
        Vector3 moved = transform.position - lastPosition;
        lastPosition = transform.position;
        if (cameraFollows && cameraTransform != null && !qb.thrown && moved.sqrMagnitude > 0f)
        {
            cameraTransform.position += moved;
        }

        if (!body.Ready)
        {
            return;
        }
        // Shotgun stance before the snap (knees bent, hands out in front ready for the ball).
        // Out of the stance and back into his idle animation while the snap is in the air, so the ball arrives at
        // his idle hold.
        underCenter = play.Snapped ? Mathf.MoveTowards(underCenter, 0f, Time.deltaTime / Mathf.Max(0.05f, 0.8f * play.snapSeconds)) : 1f;
        if (underCenter > 0.001f && !Throwing)
        {
            body.Crouch(0.06f, underCenter);
            body.BendSpine(12f, 6f, underCenter);
            Vector3 forward = body.Forward, right = body.Right;
            Vector3 hands = transform.position + forward * (0.28f * body.height) + Vector3.up * (0.6f * body.height);
            for (int i = 0; i < 2; i++)
            {
                float side = ProceduralBody.Side(i);
                body.ReachArm(i, hands + right * (side * 0.06f * body.height), -forward * 0.3f + right * (side * 0.8f) - Vector3.up * 0.5f, underCenter);
            }
        }
        if (runThrow)
        {
            RunningThrowPose(play);
            return;
        }
        if (usingRunController)
        {
            if (ballArm == -2)
            {
                ballArm = qb.football != null && qb.football.transform.parent != null ? body.ArmOf(qb.football.transform.parent) : -1;
            }
            float running = Mathf.Clamp01(velocity.magnitude / Mathf.Max(1e-3f, 0.3f * topSpeedMph * 0.44704f * UnitsPerMeter));
            body.RunArms(running, 1f, qb.thrown ? -1 : ballArm);
            // Scrambling: behind the line he keeps the ball up in front of his chest in both hands, ready to throw
            // on the run; once he crosses the line he's a runner - ball tucked high and tight under his arm, the
            // other arm pumping.
            bool pastLine = Vector3.Dot(transform.position - play.Los, play.Downfield) > 0f;
            tuck = Mathf.MoveTowards(tuck, pastLine ? 1f : 0f, Time.deltaTime / 0.2f);
            if (ballArm >= 0 && !qb.thrown)
            {
                float side = ProceduralBody.Side(ballArm);
                int other = 1 - ballArm;
                Vector3 forward = body.Forward, right = body.Right;
                Vector3 shoulders = 0.5f * (body.upperArm[0].position + body.upperArm[1].position);
                // Ready: ball in front of the middle of his chest, a touch to the ball side.
                Vector3 ready = shoulders + forward * (0.4f * body.armLength) - Vector3.up * (0.38f * body.armLength) + right * (side * 0.06f * body.armLength);
                // Tucked: ball hand at the front of his own side of the chest, forearm along the ball, elbow in tight.
                Vector3 tucked = body.upperArm[ballArm].position + forward * (0.22f * body.armLength) - Vector3.up * (0.55f * body.armLength) - right * (side * 0.04f * body.armLength);
                Vector3 carry = Vector3.Lerp(ready, tucked, tuck);
                Vector3 elbow = Vector3.Lerp(-forward * 0.5f + right * (side * 0.5f) - Vector3.up * 0.7f,
                                             -forward * 0.7f + right * (side * 0.25f) - Vector3.up * 0.6f, tuck);
                body.ReachArm(ballArm, carry, elbow, 1f);
                if (tuck < 0.999f && body.hand[ballArm] != null)
                {
                    // Off hand on the ball (the other side of it).
                    Vector3 ballAt = qb.football != null ? qb.football.transform.position : body.hand[ballArm].position;
                    Vector3 offHand = ballAt - right * (side * 0.12f * body.armLength) + forward * (0.03f * body.armLength);
                    body.ReachArm(other, offHand, -forward * 0.4f - right * (side * 0.6f) - Vector3.up * 0.7f, 1f - tuck);
                }
            }
        }
    }

    static float Smooth(float a, float b, float t) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(a, b, t));

    int runThrowArm = -1;

    /// <summary>Two-bone arm: the directions of the upper arm and forearm that put the hand at hand, the elbow
    /// bending toward hint. (The throw blends these directions between key frames, not hand positions, so the arm
    /// swings round and the elbow bends smoothly.)</summary>
    static void ArmDirections(Vector3 shoulder, Vector3 hand, Vector3 hint, float a, float b, out Vector3 upper, out Vector3 fore)
    {
        Vector3 d = hand - shoulder;
        float dist = Mathf.Clamp(d.magnitude, Mathf.Abs(a - b) + 1e-3f, (a + b) * 0.999f);
        Vector3 dn = d.sqrMagnitude > 1e-8f ? d.normalized : Vector3.down;
        Vector3 bend = Vector3.ProjectOnPlane(hint, dn);
        if (bend.sqrMagnitude < 1e-8f) bend = Vector3.ProjectOnPlane(Vector3.down, dn);
        bend.Normalize();
        float cosA = Mathf.Clamp((a * a + dist * dist - b * b) / (2f * a * dist), -1f, 1f);
        float angle = Mathf.Acos(cosA);
        upper = (dn * Mathf.Cos(angle) + bend * Mathf.Sin(angle)).normalized;
        Vector3 elbow = shoulder + upper * a;
        fore = (shoulder + dn * dist - elbow).normalized;
    }

    struct ThrowPhases
    {
        public float pull, back, cock, through, follow, blendOut, weight, t, release, end;
    }

    /// <summary>
    /// The throw's phases, after the reference throw's key frames (each 0 -> 1 over its window, eased):
    ///  pull    (0 - 25% of the time to the release): both hands bring the ball up to the throwing shoulder;
    ///  back    (25 - 50%): the glove hand comes off, the ball arm reaches back - ball behind the shoulder;
    ///  cock    (50 - 78%): the ball goes up behind his head, forearm standing up, elbow at shoulder height;
    ///  through (78 - 100%): the body and shoulders whip round to the target and the arm extends up and forward,
    ///           the ball leaving high beside his head;
    ///  follow  : the arm comes down across the front of him; blendOut returns to the running arms at the end.
    /// </summary>
    ThrowPhases Phases()
    {
        ThrowPhases p = new ThrowPhases();
        p.t = Time.time - runThrowStart;
        p.release = Mathf.Max(0.1f, runThrowReleaseSeconds);
        p.end = p.release + Mathf.Max(0.1f, runThrowFollowSeconds);
        float r = p.release;
        p.pull = Smooth(0f, 0.25f * r, p.t);
        p.back = Smooth(0.25f * r, 0.5f * r, p.t);
        p.cock = Smooth(0.5f * r, 0.78f * r, p.t);
        p.through = Smooth(0.78f * r, r, p.t);
        p.follow = Smooth(r, r + 0.6f * (p.end - r), p.t);
        p.blendOut = Smooth(r + 0.7f * (p.end - r), p.end, p.t);
        p.weight = 1f - p.blendOut;
        return p;
    }

    Vector3 runThrowStartForward;
    Vector3 runThrowTargetPoint;

    /// <summary>Where the throw is going: the receiver's led catch point (estimated before the release, the real
    /// aim point after it).</summary>
    Vector3 ThrowTargetPoint(ThrowPhases p)
    {
        if (runThrowReleased)
        {
            Vector3 aimed = qb.GetThrowTarget();
            if (aimed.sqrMagnitude > 0f) runThrowTargetPoint = aimed;
        }
        else if (runThrowTarget != null)
        {
            runThrowTargetPoint = qb.EstimateThrowTarget(runThrowTarget.gameObject, p.release - p.t);
        }
        return runThrowTargetPoint;
    }

    Vector3 FlatAimAt(Vector3 point)
    {
        Vector3 aim = Vector3.ProjectOnPlane(point - transform.position, Vector3.up);
        return aim.sqrMagnitude > 1e-4f ? aim.normalized : Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
    }

    /// <summary>
    /// His body's facing during the throw: from the way he was running, round to side-on to the target (his glove
    /// side toward it, 70 degrees off) as he strides and cocks, then whipping round to face it at the release and a
    /// touch past in the follow-through, then back to running where the stick points.
    /// </summary>
    Quaternion RunThrowFacing(float dt)
    {
        ThrowPhases p = Phases();
        if (runThrowStartForward.sqrMagnitude < 1e-4f)
        {
            runThrowStartForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        }
        float side = ProceduralBody.Side(runThrowArm >= 0 ? runThrowArm : (ballArm >= 0 ? ballArm : 1));
        Vector3 aim = FlatAimAt(ThrowTargetPoint(p));
        float startYaw = Vector3.SignedAngle(aim, runThrowStartForward, Vector3.up);
        float coil = Mathf.Max(p.pull, Mathf.Max(p.back, p.cock));
        float yaw = Mathf.Lerp(Mathf.Lerp(Mathf.Lerp(startYaw, 70f * side, coil), 0f, p.through), -15f * side, p.follow);
        Quaternion facing = Quaternion.LookRotation(Quaternion.AngleAxis(yaw, Vector3.up) * aim, Vector3.up);
        if (p.blendOut > 0f)
        {
            Vector2 stick = ReadStick();
            Vector3 run = stick.sqrMagnitude > 0f ? new Vector3(stick.x, 0f, stick.y).normalized : runThrowStartForward;
            facing = Quaternion.Slerp(facing, Quaternion.LookRotation(run, Vector3.up), p.blendOut);
        }
        return facing;
    }

    /// <summary>The upper body of the throw on the run (his legs keep running under it).</summary>
    void RunningThrowPose(PlayController play)
    {
        if (ballArm == -2)
        {
            ballArm = qb.football != null && qb.football.transform.parent != null ? body.ArmOf(qb.football.transform.parent) : -1;
        }
        if (runThrowArm < 0)
        {
            runThrowArm = ballArm >= 0 ? ballArm : 1; // (kept for the whole throw: ballArm is cleared at the release)
        }
        int arm = runThrowArm;
        int other = 1 - arm;
        float side = ProceduralBody.Side(arm);
        ThrowPhases p = Phases();
        float t = p.t, release = p.release;
        float weight = p.weight;

        Vector3 targetPoint = ThrowTargetPoint(p);
        Vector3 aim = FlatAimAt(targetPoint);
        Vector3 aimRight = Vector3.Cross(Vector3.up, aim);
        Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;

        // Torso: the body is already turned (RunThrowFacing); the shoulders turn a little further back while he
        // cocks (shoulders 90 degrees off the target, his body 70), lead the body round through the release and
        // carry past in the follow-through.
        float coil = Mathf.Max(p.pull, Mathf.Max(p.back, p.cock));
        float chestYaw = Mathf.Lerp(Mathf.Lerp(Mathf.Lerp(0f, 90f * side, coil), -5f * side, p.through), -40f * side, p.follow);
        Vector3 chest = Quaternion.AngleAxis(chestYaw, Vector3.up) * aim;
        float twist = Mathf.Clamp(Vector3.SignedAngle(forward, chest, Vector3.up), -100f, 100f);
        // Head on the target point (where the ball is going), turned and tipped from wherever the shoulders are.
        float headTurn = Mathf.Clamp(Vector3.SignedAngle(forward, aim, Vector3.up) - twist, -100f, 100f);
        // (One spine turn per frame: ProceduralBody.Turn undoes a bone's earlier turn in the same frame.)
        Quaternion spineTurn = Quaternion.AngleAxis(12f * p.follow * weight, aimRight) * Quaternion.AngleAxis(twist * weight, Vector3.up);
        float perBone = 1f / Mathf.Max(1, body.spine.Count);
        foreach (Transform bone in body.spine)
        {
            body.Turn(bone, Quaternion.Slerp(Quaternion.identity, spineTurn, perBone));
        }
        if (body.neck != null)
        {
            Quaternion look = Quaternion.AngleAxis(headTurn * weight, Vector3.up);
            if (body.head != null)
            {
                Vector3 toTarget = targetPoint - body.head.position;
                float pitch = Mathf.Clamp(-Mathf.Atan2(toTarget.y, Vector3.ProjectOnPlane(toTarget, Vector3.up).magnitude) * Mathf.Rad2Deg, -25f, 25f);
                look = Quaternion.AngleAxis(pitch * weight, Vector3.Cross(Vector3.up, Quaternion.AngleAxis(headTurn, Vector3.up) * chest)) * look;
            }
            body.Turn(body.neck, look);
        }
        // His arms' run swing underneath (it shows again as the follow-through ends).
        float running = Mathf.Clamp01(velocity.magnitude / Mathf.Max(1e-3f, 0.3f * topSpeedMph * 0.44704f * UnitsPerMeter));
        body.RunArms(running, 1f);

        float L = body.armLength;
        Vector3 shoulder = body.upperArm[arm].position, otherShoulder = body.upperArm[other].position;
        Vector3 shoulders = 0.5f * (shoulder + otherShoulder);
        Vector3 forwardNow = body.Forward, rightNow = body.Right;
        float upperLen = Vector3.Distance(body.upperArm[arm].position, body.foreArm[arm].position);
        float foreLen = Vector3.Distance(body.foreArm[arm].position, body.hand[arm].position);

        // Poses laid out against the target: toward = at it, lateral = out to the throwing-arm side (facing it), up.
        Vector3 toward = aim;
        Vector3 lateral = aimRight * side;
        Vector3 up = Vector3.up;

        // The throwing arm's key frames, as directions of the upper arm (u) and forearm (f):
        Vector3 readyHand = shoulders + forwardNow * (0.4f * L) - Vector3.up * (0.38f * L) + rightNow * (side * 0.06f * L);
        Vector3 readyHint = -forwardNow * 0.5f + rightNow * (side * 0.5f) - Vector3.up * 0.7f;
        ArmDirections(shoulder, readyHand, readyHint, upperLen, foreLen, out Vector3 u0, out Vector3 f0);
        // pull (key frames 3-4): ball up at the front of the throwing shoulder in both hands, elbow down and out
        Vector3 uP = (lateral * 0.45f - up * 0.75f - toward * 0.45f).normalized;
        Vector3 fP = (up * 0.8f + toward * 0.45f - lateral * 0.35f).normalized;
        // back (5-6): the ball arm reaches back - upper arm out and back near level, elbow bent ~90, ball behind
        // the shoulder at head height
        Vector3 uB = (lateral * 0.55f - toward * 0.8f - up * 0.1f).normalized;
        Vector3 fB = (up * 0.7f - toward * 0.55f + lateral * 0.35f).normalized;
        // cock (7-8): elbow out at shoulder height, forearm standing up, ball high behind his head
        Vector3 uC = (lateral * 0.9f + up * 0.12f - toward * 0.35f).normalized;
        Vector3 fC = (up * 0.95f - toward * 0.3f).normalized;
        // release (9-13): the arm up high beside his head, extending up and forward toward the target
        Vector3 uR = (lateral * 0.35f + up * 0.85f + toward * 0.35f).normalized;
        Vector3 fR = (up * 0.7f + toward * 0.7f).normalized;
        // follow-through: forward and down across the front of his body to the far hip
        Vector3 uF = (toward * 0.85f - up * 0.35f - lateral * 0.35f).normalized;
        Vector3 fF = (-lateral * 0.7f - up * 0.5f + toward * 0.4f).normalized;
        Vector3 upper = Vector3.Slerp(Vector3.Slerp(Vector3.Slerp(Vector3.Slerp(Vector3.Slerp(u0, uP, p.pull), uB, p.back), uC, p.cock), uR, p.through), uF, p.follow);
        Vector3 fore = Vector3.Slerp(Vector3.Slerp(Vector3.Slerp(Vector3.Slerp(Vector3.Slerp(f0, fP, p.pull), fB, p.back), fC, p.cock), fR, p.through), fF, p.follow);
        Vector3 elbowAt = shoulder + upper * upperLen;
        Vector3 hand = elbowAt + fore * foreLen;
        body.ReachArm(arm, hand, upper, weight);

        // Glove arm (key frames 5-8): stays on the ball through the pull, then comes off and stays bent across the
        // front of his chest with the elbow up toward the target; as he comes round it pulls down to his glove-side
        // hip and stays tucked through the follow-through.
        Vector3 ballAt = body.hand[arm].position;
        Vector3 onBall = ballAt - lateral * (0.12f * L) + toward * (0.03f * L);
        Vector3 across = shoulders + toward * (0.35f * L) - lateral * (0.1f * L) - up * (0.12f * L);
        Vector3 tucked = otherShoulder - up * (0.6f * L) + toward * (0.15f * L) - lateral * (0.1f * L);
        Vector3 offHand = Vector3.Lerp(Vector3.Lerp(onBall, across, p.back), tucked, Mathf.Max(p.through, p.follow));
        Vector3 offElbow = Vector3.Lerp(toward * 0.7f - lateral * 0.5f + up * 0.2f, -lateral * 0.7f - up * 0.6f, Mathf.Max(p.through, p.follow));
        body.ReachArm(other, offHand, offElbow, weight);

        if (!runThrowReleased && t >= release)
        {
            runThrowReleased = true;
            ballArm = -1; // (the ball's gone: both arms run from now on)
            runThrowRelease?.Invoke();
        }
        if (t >= p.end)
        {
            runThrow = false;
            runThrowArm = -1;
            runThrowStartForward = Vector3.zero;
        }
    }
}
