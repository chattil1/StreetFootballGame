using System.Collections.Generic;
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
    [Tooltip("When in the arm's swing the ball leaves his hand (fraction of Run Throw Release Seconds; 1 = at full extension).")]
    public float runThrowReleaseFraction = 0.96f;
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
        runThrowReleaseFrame = -1;
        loggedPhases = 0;
        runThrowStart = Time.time;
        runThrowStartForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        runThrowTargetPoint = receiver.transform.position;
        runThrowTarget = receiver.transform;
        runThrowRelease = release;
        return true;
    }

    public bool ThrowingOnRun => runThrow;

    [Header("Throwing form")]
    [Tooltip("Moves the release spot (arm-lengths): x = out to his throwing side (negative = in toward his head), y = up, z = toward the target. The whole throw reshapes to it. Can be changed while playing.")]
    public Vector3 runThrowReleaseOffset = Vector3.zero;
    [Tooltip("Seconds the green release marker stays up after a test throw.")]
    public float testReleaseMarkerSeconds = 1.5f;

    Transform testBall;
    Vector3 testTarget;
    ProceduralBody.SavedPose testStartPose;
    Transform[] throwBaseBones;
    int loggedPhases;

    /// <summary>
    /// Test throw: one Console line at each key moment of the throw, measured from his bones, next to what the
    /// reference throw does at that moment (angles in degrees from the target, + = turned toward his throwing
    /// side; positions from his throwing shoulder in arm-lengths along the target: fwd = toward it, out = to his
    /// throwing side, up).
    /// </summary>
    void LogThrowPhases(ThrowPhases p, Vector3 aim, Vector3 lateral, Vector3 hipsForward, int arm)
    {
        string[] names = { "start", "coil", "cock (ball behind head)", "over the top", "release", "follow-through" };
        string[] reference =
        {
            "ball at the chest in both hands, square to where he was facing",
            "hips ~70-90, chest ~90 (glove side at the target), face 0; ball by the back shoulder at chest height (fwd -0.1..0.1, out +0.2..0.4, up -0.3..0); elbow down and BEHIND him (fwd < 0)",
            "hips ~45, chest ~60-80, face 0; ball behind the head at ear height (fwd -0.4..-0.2, out +0.2..0.4, up +0.4..0.6); elbow out to the side at shoulder height and back (fwd < 0, out ~+0.6, up ~0); elbow angle ~90",
            "hips ~20, chest ~20, face 0; ball above the shoulder (up ~+0.7); elbow at or above shoulder height, out to the side",
            "hips ~0, chest ~0, face 0; ball beside the head, a little forward (fwd +0.4..0.6, out +0.3..0.5, up +0.4..0.6); arm nearly straight (elbow angle > 155)",
            "hips ~-15, chest ~-40; arm across and down to the glove-side hip",
        };
        bool[] at =
        {
            Time.time - runThrowStart < 0.02f || loggedPhases == 0,
            p.coil > 0.98f,
            p.k[3] > 0.98f,
            p.k[4] > 0.98f,
            runThrowReleaseFrame == Time.frameCount,
            p.follow > 0.95f,
        };
        for (int i = 0; i < names.Length; i++)
        {
            if (!at[i] || (loggedPhases & (1 << i)) != 0)
            {
                continue;
            }
            loggedPhases |= 1 << i;
            Vector3 up = Vector3.up;
            Vector3 shoulder = body.upperArm[arm].position;
            float L = Mathf.Max(1e-4f, body.armLength);
            string Spot(Vector3 world)
            {
                Vector3 d = (world - shoulder) / L;
                return $"(fwd {Vector3.Dot(d, aim):+0.00;-0.00}, out {Vector3.Dot(d, lateral):+0.00;-0.00}, up {Vector3.Dot(d, up):+0.00;-0.00})";
            }
            float Yaw(Vector3 v) => Vector3.SignedAngle(aim, Vector3.ProjectOnPlane(v, Vector3.up), Vector3.up) * (lateral == Vector3.zero ? 1f : Mathf.Sign(Vector3.Dot(Vector3.Cross(Vector3.up, aim), lateral)));
            Vector3 chestNow = Vector3.Cross(body.upperArm[1].position - body.upperArm[0].position, Vector3.up);
            Vector3 face = body.FaceForward();
            float bend = Vector3.Angle(body.upperArm[arm].position - body.foreArm[arm].position, body.hand[arm].position - body.foreArm[arm].position);
            Debug.Log($"Test throw [{names[i]}] t {Time.time - runThrowStart:F2}s: hips {Yaw(hipsForward):F0}, chest {Yaw(chestNow):F0}, face {(face == Vector3.zero ? "unknown" : Yaw(face).ToString("F0"))}; "
                      + $"ball {Spot(HeldBall != null ? HeldBall.position : body.hand[arm].position)}, elbow {Spot(body.foreArm[arm].position)}, elbow angle {bend:F0} deg (180 = straight).\n   Reference: {reference[i]}.");
        }
    }
    Quaternion[] throwBaseRotations;
    int postTestChecks;

    /// <summary>The ball in his hand for the throw: the test ball during a test throw, else the game ball.</summary>
    Transform HeldBall => testBall != null ? testBall : (qb != null && qb.football != null ? qb.football.transform : null);

    /// <summary>
    /// Test throw (before the snap): he goes through the throw-on-the-run motion with a stand-in ball in his
    /// throwing hand (a copy of the game ball, held where the snap puts it), and a green dot flashes where the
    /// ball is at the moment of release. Nothing is thrown; the stand-in disappears at the end.
    /// </summary>
    public bool BeginTestThrow(GameObject receiver, Transform holdParent, Vector3 holdLocalPosition, Quaternion holdLocalRotation, Vector3 holdLocalScale)
    {
        if (runThrow && testBall != null && Time.time - runThrowStart > runThrowReleaseSeconds + runThrowFollowSeconds + 0.5f)
        {
            EndRunThrow(); // (a test throw that didn't finish for any reason doesn't block the next one)
        }
        if (runThrow || holdParent == null || qb == null || qb.football == null || !body.Ready)
        {
            Debug.Log($"Test throw not started: {(runThrow ? "a throw is still running" : holdParent == null ? "no ball hold spot" : !body.Ready ? "his bones aren't ready" : "no game ball to copy")}.");
            return false;
        }
        // The stand-in is copied while inactive and stripped of all its scripts and physics before it ever wakes
        // up, so none of the game ball's own scripts run on it (they could take it for the real ball).
        GameObject holder = new GameObject("Test Football Holder");
        holder.SetActive(false);
        GameObject copy = Instantiate(qb.football, holder.transform);
        copy.name = "Test Football";
        foreach (MonoBehaviour m in copy.GetComponentsInChildren<MonoBehaviour>(true)) DestroyImmediate(m);
        foreach (Joint j in copy.GetComponentsInChildren<Joint>(true)) DestroyImmediate(j);
        foreach (Rigidbody r in copy.GetComponentsInChildren<Rigidbody>(true)) DestroyImmediate(r);
        foreach (Collider c in copy.GetComponentsInChildren<Collider>(true)) DestroyImmediate(c);
        copy.SetActive(true);
        // He throws right-handed: the stand-in goes in his RIGHT hand. The snap's hold spot can be on his left
        // hand (then the whole test throw came out mirrored - body turned the wrong way, glove side away from the
        // target, his hand on the wrong side of the ball): use the matching bone on the right side instead, with
        // the same local grip (left and right bones are mirror images, so the grip mirrors with it).
        Transform grip = holdParent;
        int holdArm = body.ArmOf(holdParent);
        if (holdArm == 0)
        {
            string mirrored = holdParent.name.Contains("Left") ? holdParent.name.Replace("Left", "Right")
                            : holdParent.name.Contains("left") ? holdParent.name.Replace("left", "right") : null;
            Transform match = null;
            if (mirrored != null)
            {
                foreach (Transform t in body.hand[1].GetComponentsInChildren<Transform>(true))
                {
                    if (t.name == mirrored) { match = t; break; }
                }
                if (match == null && body.hand[1].parent != null)
                {
                    foreach (Transform t in body.upperArm[1].GetComponentsInChildren<Transform>(true))
                    {
                        if (t.name == mirrored) { match = t; break; }
                    }
                }
            }
            grip = match != null ? match : body.hand[1];
        }
        else if (holdArm < 0)
        {
            grip = body.hand[1];
        }
        Debug.Log($"Test throw: snap hold spot '{holdParent.name}' is on his {(holdArm == 1 ? "right" : holdArm == 0 ? "left" : "body (no arm)")}; stand-in ball in '{grip.name}' (right arm).");
        copy.transform.SetParent(grip, false);
        Destroy(holder);
        copy.transform.localPosition = holdLocalPosition;
        copy.transform.localRotation = holdLocalRotation;
        copy.transform.localScale = holdLocalScale;
        testBall = copy.transform;
        ballArm = 1; // (his right arm throws)
        runThrowArm = 1;
        // Test target: straight downfield at the goal posts, at his head height.
        testTarget = transform.position + (PlayController.Instance != null ? PlayController.Instance.Downfield : Vector3.forward) * (60f * 0.9144f * UnitsPerMeter)
                     + Vector3.up * (0.9f * body.height);
        runThrowStartForward = Vector3.zero;
        // Same body setup as a live throw on the run: his running animator (standing still), not the pre-snap one
        // with root motion, so his hips turn side-on and back and his upper body twists through the throw just as
        // in a play. (He goes back to the pre-snap animator when the test ends.)
        // His stance pose is saved and put back exactly when the test ends, so his arms (twisted round for the
        // throw, wrist rolled) don't stay twisted in the stance afterwards.
        testStartPose = body.SavePose();
        UseRunController(true);
        if (animator != null) animator.SetBool("runningForward", false);
        if (!BeginRunningThrow(receiver != null ? receiver : gameObject, MarkTestRelease))
        {
            Destroy(copy);
            testBall = null;
            ballArm = -2;
            runThrowArm = -1;
            UseRunController(false);
            return false;
        }
        Debug.Log($"Test throw: release offset {runThrowReleaseOffset} (arm-lengths: x out to his throwing side, y up, z toward the target).");
        return true;
    }

    void EndRunThrow()
    {
        runThrow = false;
        runThrowArm = -1;
        runThrowStartForward = Vector3.zero;
        throwBaseBones = null;
        throwBaseRotations = null;
        if (testBall != null)
        {
            Destroy(testBall.gameObject);
            testBall = null;
            ballArm = -2; // (find the real ball's hand again after the snap)
            PlayController play = PlayController.Instance;
            if (play == null || !play.Snapped)
            {
                // Pose first, THEN swap back: swapping the controller rebinds the Animator, and a rebind takes the
                // bones' pose at that moment as the default for anything its animation doesn't drive. Swapped back
                // at the end of the follow-through, his right arm (not driven by the QB idle) was stuck in the
                // follow-through pose - arm out to the side, palm open - while the left arm (driven) came back.
                transform.rotation = Quaternion.LookRotation(play != null ? play.Downfield : Vector3.forward, Vector3.up);
                body.RestorePose(testStartPose);
                UseRunController(false);
                body.RestorePose(testStartPose);
                postTestChecks = 3;
            }
            testStartPose = null;
        }
    }

    /// <summary>The test throw's "release": a green dot where the ball is, and the stand-in ball hidden.</summary>
    void MarkTestRelease()
    {
        if (testBall == null)
        {
            return;
        }
        GameObject dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        dot.name = "Test Throw Release";
        Destroy(dot.GetComponent<Collider>());
        dot.transform.position = testBall.position;
        dot.transform.localScale = Vector3.one * (0.12f * UnitsPerMeter);
        Renderer renderer = dot.GetComponent<Renderer>();
        Shader unlit = Shader.Find("Unlit/Color");
        renderer.material = unlit != null ? new Material(unlit) : renderer.material;
        renderer.material.color = Color.green;
        Destroy(dot, Mathf.Max(0.1f, testReleaseMarkerSeconds));
        foreach (Renderer r in testBall.GetComponentsInChildren<Renderer>()) r.enabled = false;
        Debug.Log($"Test throw: released at {testBall.position} ({Vector3.Distance(testBall.position, body.upperArm[runThrowArm >= 0 ? runThrowArm : 1].position) / Mathf.Max(1e-3f, body.armLength):F2} arm-lengths from the shoulder).");
    }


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
            if (usingRunController && velocity.magnitude < 0.08f * topSpeed && !runThrow)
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
        // Swapping the controller rebinds the Animator: it restarts at the controller's DEFAULT state with every
        // parameter back at its default, which for his QB controller isn't the pocket idle he was in (after a test
        // throw he came back in a throw pose, arm up by his head and the other out to the side). So the QB
        // controller's state, playback time and parameters are saved when leaving it and put back on return.
        if (run)
        {
            SaveQBAnimatorState();
        }
        usingRunController = run;
        animator.runtimeAnimatorController = run ? runController : qbController;
        animator.applyRootMotion = run ? false : qbRootMotion;
        if (!run)
        {
            RestoreQBAnimatorState();
        }
    }

    int[] qbLayerStates;
    float[] qbLayerTimes;
    readonly Dictionary<string, (AnimatorControllerParameterType type, float f, int i, bool b)> qbParameters =
        new Dictionary<string, (AnimatorControllerParameterType, float, int, bool)>();
    bool qbAnimatorSaved;

    void SaveQBAnimatorState()
    {
        if (animator == null || animator.runtimeAnimatorController != qbController)
        {
            return;
        }
        int layers = animator.layerCount;
        qbLayerStates = new int[layers];
        qbLayerTimes = new float[layers];
        for (int l = 0; l < layers; l++)
        {
            // (Mid-transition: the state it's going to is the one to come back to.)
            AnimatorStateInfo info = animator.IsInTransition(l) ? animator.GetNextAnimatorStateInfo(l) : animator.GetCurrentAnimatorStateInfo(l);
            qbLayerStates[l] = info.fullPathHash;
            // (A looping state comes back at the same point in its loop; a one-shot one held at its end stays there.)
            qbLayerTimes[l] = info.loop ? info.normalizedTime % 1f : Mathf.Min(info.normalizedTime, 1f);
        }
        qbParameters.Clear();
        foreach (AnimatorControllerParameter parameter in animator.parameters)
        {
            switch (parameter.type)
            {
                case AnimatorControllerParameterType.Float:
                    qbParameters[parameter.name] = (parameter.type, animator.GetFloat(parameter.nameHash), 0, false);
                    break;
                case AnimatorControllerParameterType.Int:
                    qbParameters[parameter.name] = (parameter.type, 0f, animator.GetInteger(parameter.nameHash), false);
                    break;
                case AnimatorControllerParameterType.Bool:
                    qbParameters[parameter.name] = (parameter.type, 0f, 0, animator.GetBool(parameter.nameHash));
                    break;
            }
        }
        qbAnimatorSaved = true;
    }

    void RestoreQBAnimatorState()
    {
        if (!qbAnimatorSaved || animator == null)
        {
            return;
        }
        qbAnimatorSaved = false;
        foreach (AnimatorControllerParameter parameter in animator.parameters)
        {
            if (!qbParameters.TryGetValue(parameter.name, out var saved) || saved.type != parameter.type)
            {
                continue;
            }
            switch (parameter.type)
            {
                case AnimatorControllerParameterType.Float: animator.SetFloat(parameter.nameHash, saved.f); break;
                case AnimatorControllerParameterType.Int: animator.SetInteger(parameter.nameHash, saved.i); break;
                case AnimatorControllerParameterType.Bool: animator.SetBool(parameter.nameHash, saved.b); break;
            }
        }
        for (int l = 0; l < qbLayerStates.Length && l < animator.layerCount; l++)
        {
            if (animator.HasState(l, qbLayerStates[l]))
            {
                animator.Play(qbLayerStates[l], l, qbLayerTimes[l]);
            }
        }
        animator.Update(0f); // (pose him in it this frame, not one frame late)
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
        if (underCenter > 0.001f && !Throwing && !runThrow)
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
        if (postTestChecks > 0 && !runThrow)
        {
            // (Diagnostic for the first frames after a test throw: is the stance pose being applied to both arms?)
            postTestChecks--;
            Vector3 stanceHands = transform.position + body.Forward * (0.28f * body.height) + Vector3.up * (0.6f * body.height);
            AnimatorStateInfo state = animator != null ? animator.GetCurrentAnimatorStateInfo(0) : default;
            Debug.Log($"After test throw: stance {(underCenter > 0.001f && !Throwing ? "on" : "OFF")} (thrown {qb.thrown}, animator throwing {Throwing}, runController {usingRunController}); "
                      + $"hands from stance spot L {Vector3.Distance(body.hand[0].position, stanceHands) / body.height:F2} R {Vector3.Distance(body.hand[1].position, stanceHands) / body.height:F2} heights; "
                      + $"facing off downfield {Vector3.Angle(body.Forward, play.Downfield):F0} deg; state QBIdle {(animator != null && state.IsName("QBIdle"))}");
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
                Vector3 ready = shoulders + forward * (0.55f * body.armLength) - Vector3.up * (0.32f * body.armLength) + right * (side * 0.08f * body.armLength);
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
        // k[1..6]: 0 -> 1 blend into key pose 1..6 of the throwing arm (each over its own window, eased).
        public float[] k;
        public float coil, uncoil, follow, offBall, blendOut, weight, t, release, end;
    }

    /// <summary>
    /// The throw's timing, after the reference key frames (times as fractions of the time to the release R):
    ///  KF1 -> KF2-3 (0 - 0.2R): ball moves to the front of the throwing shoulder in both hands; the body starts
    ///    to coil side-on;
    ///  KF4-5 (0.2 - 0.45R): the ball arm reaches back, ball behind the shoulder at shoulder height; glove hand comes
    ///    off to the middle of the chest; fully coiled;
    ///  KF6-7 (0.45 - 0.65R): the elbow bends and the ball comes up behind his head;
    ///  KF8-9 (0.65 - 0.85R): trunk rotation - the body comes round, the ball goes up over his head;
    ///  KF10 (0.85R - R): elbow extension, the ball leaves his hand at R with the arm up high and forward;
    ///  KF11: follow-through, the arm comes down across the front of him; blendOut returns to the running arms.
    /// </summary>
    ThrowPhases Phases()
    {
        ThrowPhases p = new ThrowPhases();
        p.t = Time.time - runThrowStart;
        p.release = Mathf.Max(0.1f, runThrowReleaseSeconds);
        p.end = p.release + Mathf.Max(0.1f, runThrowFollowSeconds);
        // The release frame is posed at exactly the release moment, whatever the frame rate. Otherwise at a low
        // frame rate (several hundredths of a second a frame) the frame that lets go of the ball lands anywhere
        // from right on the release to well into the follow-through, so the release spot (and the test throw's
        // green dot) jumped around from throw to throw. The frames after it carry on at the real time.
        float releaseAt = Mathf.Clamp01(runThrowReleaseFraction) * p.release;
        if (p.t >= releaseAt)
        {
            if (runThrowReleaseFrame < 0)
            {
                runThrowReleaseFrame = Time.frameCount;
            }
            if (Time.frameCount == runThrowReleaseFrame)
            {
                p.t = releaseAt;
            }
        }
        float r = p.release;
        p.k = new float[7];
        p.k[1] = Smooth(0f, 0.2f * r, p.t);
        p.k[2] = Smooth(0.2f * r, 0.45f * r, p.t);
        p.k[3] = Smooth(0.45f * r, 0.65f * r, p.t);
        p.k[4] = Smooth(0.65f * r, 0.85f * r, p.t);
        // (The arm reaches its release spot AT the release, not after it: it used to get there at the end of the
        // release phase, after the ball had gone, so the ball left with the elbow still well bent.)
        p.k[5] = Smooth(0.85f * r, Mathf.Max(0.9f * r, Mathf.Clamp01(runThrowReleaseFraction) * r), p.t);
        p.k[6] = Smooth(r, r + 0.6f * (p.end - r), p.t);
        p.coil = Smooth(0f, 0.45f * r, p.t);
        p.uncoil = Smooth(0.6f * r, r, p.t);
        p.follow = p.k[6];
        p.offBall = Smooth(0.15f * r, 0.4f * r, p.t);
        p.blendOut = Smooth(r + 0.7f * (p.end - r), p.end, p.t);
        p.weight = 1f - p.blendOut;
        return p;
    }

    Vector3 runThrowStartForward;
    Vector3 runThrowTargetPoint;
    int runThrowReleaseFrame = -1;

    /// <summary>Where the throw is going: the receiver's led catch point (estimated before the release, the real
    /// aim point after it).</summary>
    Vector3 ThrowTargetPoint(ThrowPhases p)
    {
        if (testBall != null)
        {
            return runThrowTargetPoint = testTarget;
        }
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
        float yaw = Mathf.Lerp(Mathf.Lerp(Mathf.Lerp(startYaw, 70f * side, p.coil), 0f, p.uncoil), -15f * side, p.follow);
        Quaternion facing = Quaternion.LookRotation(Quaternion.AngleAxis(yaw, Vector3.up) * aim, Vector3.up);
        if (p.blendOut > 0f)
        {
            Vector2 stick = ReadStick();
            // (A test throw before the snap turns him back to how he lined up, whatever the stick says.)
            bool live = PlayController.Instance != null && PlayController.Instance.Live;
            Vector3 run = live && stick.sqrMagnitude > 0f ? new Vector3(stick.x, 0f, stick.y).normalized : runThrowStartForward;
            facing = Quaternion.Slerp(facing, Quaternion.LookRotation(run, Vector3.up), p.blendOut);
        }
        return facing;
    }

    /// <summary>The upper body of the throw on the run (his legs keep running under it).</summary>
    void RunningThrowPose(PlayController play)
    {
        if (ballArm == -2)
        {
            Transform held = HeldBall;
            ballArm = held != null && held.parent != null ? body.ArmOf(held.parent) : -1;
        }
        if (runThrowArm < 0)
        {
            runThrowArm = ballArm >= 0 ? ballArm : 1; // (kept for the whole throw: ballArm is cleared at the release)
        }
        // Test throw: every frame his upper body starts from the same pose (the one it had on the throw's first
        // frame) before the throw is laid on it. Bones his animation doesn't drive keep whatever they were left
        // with, and the arm solver keeps a bone's existing twist, so without this the twist from frame to frame
        // (and from the last throw or stance) carried into the throw - the hand coming out on the wrong side of
        // the ball and the glove arm turned the wrong way, differently depending on what came before.
        if (testBall != null)
        {
            if (throwBaseBones == null)
            {
                List<Transform> bones = new List<Transform>(body.spine);
                if (body.neck != null) bones.Add(body.neck);
                if (body.head != null) bones.Add(body.head);
                for (int i = 0; i < 2; i++)
                {
                    Transform shoulderBone = body.upperArm[i].parent != null ? body.upperArm[i].parent : body.upperArm[i];
                    bones.AddRange(shoulderBone.GetComponentsInChildren<Transform>(true));
                }
                bones.RemoveAll(b => b == null || (testBall != null && b.IsChildOf(testBall)));
                throwBaseBones = bones.ToArray();
                throwBaseRotations = new Quaternion[throwBaseBones.Length];
                for (int i = 0; i < throwBaseBones.Length; i++) throwBaseRotations[i] = throwBaseBones[i].localRotation;
            }
            else
            {
                for (int i = 0; i < throwBaseBones.Length; i++)
                {
                    if (throwBaseBones[i] != null) throwBaseBones[i].localRotation = throwBaseRotations[i];
                }
            }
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
        // (The shoulders start where they were - square to the way he was running - and turn from there. They
        // used to start square to the TARGET, so on the first frames of a throw while running across the field
        // his upper body snapped round up to 90 degrees and the arm, placed from his hips' facing, hung down at
        // his side.)
        if (runThrowStartForward.sqrMagnitude < 1e-4f)
        {
            runThrowStartForward = forward;
        }
        float startYaw = Vector3.SignedAngle(aim, runThrowStartForward, Vector3.up);
        float chestYaw = Mathf.Lerp(Mathf.Lerp(Mathf.Lerp(startYaw, 90f * side, p.coil), -5f * side, p.uncoil), -40f * side, p.follow);
        Vector3 chest = Quaternion.AngleAxis(chestYaw, Vector3.up) * aim;
        float twist = Mathf.Clamp(Vector3.SignedAngle(forward, chest, Vector3.up), -100f, 100f);
        // Head on the target point (where the ball is going), turned and tipped from wherever the shoulders are.
        float headTurn = Mathf.Clamp(Vector3.SignedAngle(forward, aim, Vector3.up) - twist, -100f, 100f);
        // (One spine turn per frame: ProceduralBody.Turn undoes a bone's earlier turn in the same frame.)
        Quaternion spineTurn = Quaternion.AngleAxis(12f * p.follow * weight, aimRight) * Quaternion.AngleAxis(twist * weight, Vector3.up);
        // The chest is turned to the wanted facing from where it ACTUALLY faces now (measured from his shoulders
        // and spine), not from his hips' facing. The turn above assumed the upper body starts square and upright
        // over the hips; it doesn't when it starts from the shotgun stance (spine bent over, and whatever turn the
        // pre-snap animation has in it), so the coil came out short of side-on, leaning, and the hand spots - laid
        // out from the wanted chest - landed in the wrong place on his body (elbow bent wrong, ball low by the hip).
        Vector3 shoulderLine = body.upperArm[1].position - body.upperArm[0].position;
        Vector3 chestUpNow = ((body.neck != null ? body.neck.position : body.upperArm[0].position + 0.5f * shoulderLine) - body.spine[0].position).normalized;
        Vector3 chestNow = Vector3.Cross(shoulderLine, chestUpNow);
        if (testBall != null && chestNow.sqrMagnitude > 1e-8f) // (test throw from the stance; a live throw starts from his run, upright)
        {
            Vector3 wantUp = Quaternion.AngleAxis(12f * p.follow, aimRight) * Vector3.up;
            Vector3 wantFront = Vector3.ProjectOnPlane(chest, wantUp);
            Quaternion fullTurn = Quaternion.LookRotation(wantFront, wantUp) * Quaternion.Inverse(Quaternion.LookRotation(chestNow.normalized, chestUpNow));
            spineTurn = Quaternion.Slerp(Quaternion.identity, fullTurn, weight);
        }
        float perBone = 1f / Mathf.Max(1, body.spine.Count);
        foreach (Transform bone in body.spine)
        {
            body.Turn(bone, Quaternion.Slerp(Quaternion.identity, spineTurn, perBone));
        }
        Vector3 face = body.FaceForward();
        if (body.neck != null && body.head != null && face != Vector3.zero)
        {
            // Head on the target point, measured from where his face actually points now (after the spine has
            // turned), not assumed to start square to his chest: a head left turned by the stance or animation
            // used to stay that much off the target.
            Vector3 toTarget = targetPoint - body.head.position;
            Vector3 flat = Vector3.ProjectOnPlane(toTarget, Vector3.up);
            if (flat.sqrMagnitude > 1e-6f)
            {
                float elevation = Mathf.Clamp(Mathf.Atan2(toTarget.y, flat.magnitude) * Mathf.Rad2Deg, -25f, 25f);
                Vector3 want = Quaternion.AngleAxis(-elevation, Vector3.Cross(Vector3.up, flat.normalized)) * flat.normalized;
                body.Turn(body.neck, Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(face, want), weight));
            }
        }
        else if (body.neck != null)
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
        float upperLen = Vector3.Distance(body.upperArm[arm].position, body.foreArm[arm].position);
        float foreLen = Vector3.Distance(body.foreArm[arm].position, body.hand[arm].position);

        // Poses laid out against the target: toward = at it, lateral = out to the throwing-arm side (facing it), up.
        Vector3 toward = aim;
        Vector3 lateral = aimRight * side;
        Vector3 up = Vector3.up;

        // The throwing arm's key poses: a hand spot and an elbow direction each, laid out against the target
        // (toward / lateral = out to the throwing side / up). The hand moves from spot to spot (eased), and the arm
        // is solved to each in-between spot with the elbow direction blended the same way. The spots go round the
        // OUTSIDE of his body - in front of the throwing shoulder, out to the side and back, up behind the head -
        // so the hand never passes through his chest or drops to his hip on the way.
        float reach = 0.995f * (upperLen + foreLen);
        Vector3[] hands = new Vector3[7];
        Vector3[] hints = new Vector3[7];
        // 0 - KF1: the scramble carry, ball at his chest in both hands (no jump at the start).
        // (Placed from his shoulders' facing - the chest - not his hips'.)
        Vector3 chestFront = chest;
        Vector3 chestRight = Vector3.Cross(Vector3.up, chest);
        hands[0] = shoulders + chestFront * (0.55f * L) - Vector3.up * (0.32f * L) + chestRight * (side * 0.08f * L);
        // elbow down by his side and a little out, as he carries it (KF1) - not back
        hints[0] = -Vector3.up * 0.85f + chestRight * (side * 0.35f) - chestFront * 0.1f;
        // 1 - KF2-3: ball up at the front of his throwing shoulder, a little below it, both hands; elbow out to the
        // side and only a little down.
        // (Laid out from his chest's facing, like KF1: at this point he's still turning, so "out to the side"
        // against the target could point back into his chest.)
        // (Far enough out in front and to the side that the ball clears his shoulder pad.)
        hands[1] = shoulder + chestFront * (0.55f * L) - up * (0.18f * L) + chestRight * (side * 0.22f * L);
        hints[1] = chestRight * (side * 0.85f) - up * 0.45f;
        // 2 - KF4-5: the ball arm out to the side and back - ball behind and outside the shoulder at shoulder
        // height; elbow out to the side.
        hands[2] = shoulder - toward * (0.4f * L) + lateral * (0.6f * L) + up * (0.1f * L);
        hints[2] = lateral * 0.85f + up * 0.05f + toward * 0.05f;
        // 3 - KF6-7: elbow at shoulder height out to the side, forearm up, ball up behind his head.
        hands[3] = shoulder - toward * (0.3f * L) + up * (0.6f * L) + lateral * (0.12f * L);
        hints[3] = lateral * 0.8f + up * 0.4f - toward * 0.2f;
        // 4 - KF8-9: the ball over his head on its way forward, elbow still out to the side.
        hands[4] = shoulder + up * (0.8f * L) + toward * (0.12f * L) + lateral * (0.05f * L);
        hints[4] = lateral * 0.7f + up * 0.5f + toward * 0.15f;
        // 5 - KF10 (release): the arm fully extended, up high and forward beside his head.
        // (On the throwing side of his head, about head height and a little forward of it - not out in front
        // where the follow-through starts.)
        // (Almost straight - 0.995 of the reach - and a bit further forward than before, so the elbow is near
        // straight as the ball leaves.)
        hands[5] = shoulder + (up * 0.55f + lateral * 0.42f + toward * 0.62f).normalized * (0.995f * reach);
        hints[5] = lateral * 0.55f + up * 0.45f + toward * 0.2f;
        // 6 - KF11 (follow-through): forward and down across the front of his body.
        hands[6] = shoulder + (toward * 0.7f - up * 0.55f - lateral * 0.45f).normalized * (0.97f * reach);
        hints[6] = lateral * 0.5f - up * 0.5f + toward * 0.3f;
        // Throwing form: the release spot moved by runThrowReleaseOffset (arm-lengths: x = out to his throwing
        // side, y = up, z = toward the target), and the motion leading into it and out of it moved along with it
        // (more the closer to the release), so the whole throw reshapes smoothly. The arm can't reach past its
        // length: spots pushed further are pulled back in along the same line.
        Vector3 offset = (lateral * runThrowReleaseOffset.x + up * runThrowReleaseOffset.y + toward * runThrowReleaseOffset.z) * L;
        float[] offsetShare = { 0f, 0f, 0.2f, 0.5f, 0.8f, 1f, 0.5f };
        for (int k = 2; k < 7; k++)
        {
            Vector3 moved = hands[k] + offset * offsetShare[k] - shoulder;
            hands[k] = shoulder + Vector3.ClampMagnitude(moved, reach);
        }
        Vector3 hand = hands[0];
        Vector3 hint = hints[0];
        for (int k = 1; k < 7; k++)
        {
            if (p.k[k] <= 0f) break;
            // Round the shoulder (direction swung, distance blended), not in a straight line: so the arm stays
            // long as it comes over into the release and down through the follow-through instead of folding up
            // as the hand cuts the corner past his shoulder.
            Vector3 from = hand - shoulder, to = hands[k] - shoulder;
            float length = Mathf.Lerp(from.magnitude, to.magnitude, p.k[k]);
            hand = shoulder + Vector3.Slerp(from.normalized, to.normalized, p.k[k]) * length;
            hint = Vector3.Slerp(hint.normalized, hints[k].normalized, p.k[k]);
        }
        body.ReachArm(arm, hand, hint, weight);
        body.KeepElbowHinge(arm, weight);

        // Wrist: from the cocked arm through the release his hand turns so it's behind and on the outside of the
        // ball (the ball on the glove side of his palm, facing the target) - turning the hand about the forearm.
        // (Through the whole throw, not just the release: from the start the ball sits in front of his palm on
        // the glove side - inside his hand, as he carries it - turning to in front of the palm toward the target
        // by the release. Before, the hand was left as the animation and arm solver had it until the arm came
        // over the top, so for the first part of the throw the hand could be on the wrong side of the ball.)
        float turnIn = (1f - p.follow) * weight;
        Transform heldBall = HeldBall;
        if (turnIn > 0f && body.hand[arm] != null && heldBall != null && heldBall.parent != null)
        {
            Vector3 axis = (body.hand[arm].position - body.foreArm[arm].position).normalized;
            Vector3 ballSide = Vector3.ProjectOnPlane(heldBall.position - body.hand[arm].position, axis);
            Vector3 early = -chestRight * (side * 0.8f) + chestFront * 0.6f;
            Vector3 atRelease = -lateral * 0.8f + toward * 0.6f;
            Vector3 wantSide = Vector3.ProjectOnPlane(Vector3.Slerp(early, atRelease, Mathf.Max(p.k[2], p.k[3])), axis);
            if (ballSide.sqrMagnitude > 1e-8f && wantSide.sqrMagnitude > 1e-8f)
            {
                float roll = Vector3.SignedAngle(ballSide, wantSide, axis);
                // (Set straight on the hand - after the arm is solved - not through Turn, which can undo a turn
                // made earlier in the same frame by the run arms.)
                body.hand[arm].rotation = Quaternion.AngleAxis(roll * turnIn, axis) * body.hand[arm].rotation;
                if (!runThrowReleased && t >= runThrowReleaseFraction * release)
                {
                    Vector3 now = heldBall.position - body.hand[arm].position;
                    Debug.Log($"Throw on the run, release: wrist rolled {roll:F0} deg; ball now {Vector3.Dot(now, -lateral) / L:F2} arm-lengths to the glove side of his hand (want > 0), {Vector3.Dot(now, toward) / L:F2} toward the target.");
                }
            }
        }

        // Glove arm: on the ball (KF1-3), then off to the middle of his chest (KF4-5) and bent out in front at
        // chest height as he cocks (KF6-9), then pulled down to his glove-side hip through the release (KF10-11).
        Vector3 ballAt = body.hand[arm].position;
        Vector3 onBall = ballAt - lateral * (0.12f * L) + toward * (0.03f * L);
        Vector3 across = shoulders + toward * (0.35f * L) - lateral * (0.1f * L) - up * (0.15f * L);
        Vector3 tucked = otherShoulder - up * (0.6f * L) + toward * (0.15f * L) - lateral * (0.1f * L);
        float pullIn = Mathf.Max(p.k[5], p.follow);
        Vector3 offHand = Vector3.Lerp(Vector3.Lerp(onBall, across, p.offBall), tucked, pullIn);
        Vector3 offElbow = Vector3.Lerp(toward * 0.7f - lateral * 0.5f - up * 0.2f, -lateral * 0.7f - up * 0.6f, pullIn);
        body.ReachArm(other, offHand, offElbow, weight);
        body.KeepElbowHinge(other, weight);

        if (testBall != null)
        {
            LogThrowPhases(p, aim, lateral, forward, arm);
        }
        // The ball leaves as the arm comes up over the top and starts forward (KF9-10), a little before the arm
        // reaches its full forward extension.
        if (!runThrowReleased && t >= runThrowReleaseFraction * release)
        {
            runThrowReleased = true;
            ballArm = -1; // (the ball's gone: both arms run from now on)
            runThrowRelease?.Invoke();
        }
        if (t >= p.end)
        {
            EndRunThrow();
        }
    }
}
