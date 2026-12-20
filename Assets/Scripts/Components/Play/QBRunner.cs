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
        bool canRun = play.Live && !Throwing && !play.PlayOver;
        Vector2 stick = canRun ? ReadStick() : Vector2.zero;
        position = transform.position;

        if (stick.sqrMagnitude > 0f)
        {
            // Same controls as the WR: stick up = downfield (world +Z), right = world +X.
            Vector3 wantDirection = new Vector3(stick.x, 0f, stick.y).normalized;
            Quaternion want = Quaternion.LookRotation(wantDirection, Vector3.up);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, want, turnSpeed * dt);
            Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            Vector3 wantVelocity = forward * topSpeed * Mathf.Clamp01(stick.magnitude * 1.25f);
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
        if (usingRunController)
        {
            if (ballArm == -2)
            {
                ballArm = qb.football != null && qb.football.transform.parent != null ? body.ArmOf(qb.football.transform.parent) : -1;
            }
            float running = Mathf.Clamp01(velocity.magnitude / Mathf.Max(1e-3f, 0.3f * topSpeedMph * 0.44704f * UnitsPerMeter));
            body.RunArms(running, 1f, ballArm);
            // Scrambling: behind the line he keeps the ball up in front of his chest in both hands, ready to throw
            // on the run; once he crosses the line he's a runner - ball tucked high and tight under his arm, the
            // other arm pumping.
            bool pastLine = Vector3.Dot(transform.position - play.Los, play.Downfield) > 0f;
            tuck = Mathf.MoveTowards(tuck, pastLine ? 1f : 0f, Time.deltaTime / 0.2f);
            if (ballArm >= 0)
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
}
