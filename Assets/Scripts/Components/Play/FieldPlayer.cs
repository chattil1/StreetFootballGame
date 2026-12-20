using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// One of the computer-controlled players the full-team play adds (PlayController): offensive linemen, the center,
/// the TE, the slot WR, the RB and the whole defense except the two CBs (those are ManCoverageCB).
///
/// He's a copy of WRX's body (same UMA character and run animation) moved by this script (kinematic, no collisions),
/// with his stance, run arm swing and blocking hands posed on top of the animation (ProceduralBody).
///
/// Jobs:
///  - Snapper / PassBlock: set up in pass protection, get between his man (from the protection call, counted
///    from the ID'd Mike) and the QB; if his man drops, help a teammate.
///  - Route: run the route's waypoints, then keep going a little and pull up.
///  - PassRush: rush the QB; lock up with his blocker if he has one (driving him back), and if he's free, sack
///    the QB (SackTackle) once he's within dive range with the ball still in the QB's hands.
///  - ManCover: stay with his man (a reaction-time behind, a cushion deeper and inside).
///  - DeepZone: free safety, deep middle, deeper than the deepest receiver.
///  - Spy: mirror the QB 5 yards off the line; chase him if he crosses it.
/// Every defender breaks on the ball when it's thrown and chases the ball carrier after a catch.
/// </summary>
public class FieldPlayer : MonoBehaviour
{
    public enum Job { Snapper, PassBlock, Route, PassRush, ManCover, DeepZone, Spy }
    public enum StanceHands { Hang, ThreePoint, OnKnees, OnBall, Ready }

    [Header("Assignment")]
    public string positionName = "";
    public bool offense = true;
    public Job job = Job.Route;
    [Tooltip("Route waypoints (world positions), run in order.")]
    public List<Vector3> route = new List<Vector3>();
    [Tooltip("Yards he keeps going past the last waypoint before pulling up.")]
    public float runOnYards = 12f;
    [Tooltip("The player he covers (ManCover).")]
    public Transform manTarget;
    [Tooltip("Linemen: the rusher his protection call gives him. Rushers: the blocker assigned to him (none = he's free).")]
    public FieldPlayer opponent;
    [Tooltip("Rushers: seconds after the snap before he goes (a blitzing linebacker times it).")]
    public float rushDelay = 0.05f;
    [Tooltip("Rushers: how hard he drives his blocker back towards the QB once they're locked up (yards per second, reached over 3 s).")]
    public float rushPushYardsPerSecond = 0.35f;

    [Header("Speed")]
    public float topSpeedMph = 18f;
    public float accelerationMphPerSecond = 10f;
    [Tooltip("Seconds behind his man (ManCover) / the throw his reactions are.")]
    public float reactionTime = 0.15f;

    [Header("Stance (before the snap)")]
    [Tooltip("How far his hips drop, as a fraction of his height.")]
    public float stanceCrouch = 0.1f;
    [Tooltip("Degrees he bends forward at the waist.")]
    public float stanceBend = 20f;
    public float stanceHeadUp = 10f;
    public StanceHands stanceHands = StanceHands.OnKnees;
    [Tooltip("Pass set: yards he steps back at the snap (and out, for tackles).")]
    public float passSetDepthYards = 0.4f;
    public float passSetOutYards = 0f;
    [Tooltip("Pass set posture after the snap (offensive linemen): hips drop (fraction of height) and forward bend (degrees).")]
    public float passSetCrouch = 0.15f;
    public float passSetBend = 24f;

    public Vector3 Velocity { get; private set; }
    public ProceduralBody Body { get; private set; }

    Animator animator;
    Rigidbody body;
    Vector3 position;
    Vector3 startSpot;
    Quaternion stanceFacing;
    List<Vector3> path;
    int pathSegment;
    Vector3 legStart;
    bool routeDone;
    bool coverStarted;
    float baseAnimatorSpeed = 1f;
    float stanceWeight = 1f;
    float setWeight;
    FieldPlayer lastFighting;
    float blockWeight;
    FieldPlayer blockTarget;      // linemen: who he's blocking right now (his man, or helping when his man drops)
    bool lockedUp;                // rushers: engaged with his blocker
    float lockedSince;
    SackTackle sack;              // rushers: the sack in progress
    readonly List<(float time, Vector3 position, Vector3 velocity)> history = new List<(float, Vector3, Vector3)>();
    Vector3 lastManPosition;
    bool hasLastManPosition;

    PlayController Play => PlayController.Instance;

    public void Place(Vector3 spot, Vector3 facing)
    {
        position = spot;
        startSpot = spot;
        stanceFacing = Quaternion.LookRotation(Vector3.ProjectOnPlane(facing, Vector3.up).normalized, Vector3.up);
        transform.SetPositionAndRotation(position, stanceFacing);
        if (body != null)
        {
            body.position = position;
            body.rotation = stanceFacing;
        }
    }

    void Awake()
    {
        animator = GetComponent<Animator>();
        body = GetComponent<Rigidbody>();
        if (body != null)
        {
            body.isKinematic = true;
            body.detectCollisions = false;
            body.interpolation = RigidbodyInterpolation.None;
        }
        foreach (Rigidbody part in GetComponentsInChildren<Rigidbody>(true))
        {
            part.isKinematic = true;
            part.detectCollisions = false;
        }
        foreach (Collider c in GetComponentsInChildren<Collider>(true))
        {
            c.enabled = false; // (moved by script; no shoving the physics players around)
        }
        if (animator != null)
        {
            animator.applyRootMotion = false;
            baseAnimatorSpeed = animator.speed;
        }
        Body = new ProceduralBody(transform, animator);
        position = transform.position;
        startSpot = position;
        stanceFacing = transform.rotation;
    }

    float UnitsPerMeter => Play != null ? Play.UnitsPerMeter : 33.5f;
    float Yard => UnitsPerMeter * 0.9144f;
    float TopSpeed => topSpeedMph * 0.44704f * UnitsPerMeter;
    float Acceleration => accelerationMphPerSecond * 0.44704f * UnitsPerMeter;

    void Update()
    {
        long perfStart = PlayPerf.Now;
        TimedUpdate();
        PlayPerf.Add("FieldPlayers", perfStart);
    }

    void TimedUpdate()
    {
        PlayController play = Play;
        if (play == null)
        {
            return;
        }
        if (sack != null)
        {
            return; // (the sack moves him and the QB)
        }
        float dt = Time.deltaTime;
        RecordMan();
        Vector3 want = play.Snapped ? WantedVelocity(play) : Vector3.zero;
        want = Vector3.ProjectOnPlane(want, Vector3.up);
        Vector3 v = Velocity;
        // Faster to change direction / slow down than to speed up from a standstill.
        float accel = Acceleration;
        float turn = v.sqrMagnitude > 1e-4f && want.sqrMagnitude > 1e-4f ? Vector3.Angle(v, want) : 0f;
        if (want.magnitude < v.magnitude || turn > 20f)
        {
            accel *= 2.5f;
        }
        if (job == Job.PassRush && !lockedUp && rushPastLine && turn > 15f)
        {
            // A rusher bends his path hard at the QB (no wide loop).
            accel = Acceleration * 5f;
        }
        if (job == Job.Route && turn > 30f)
        {
            // A route's cut: plant and go - a sharp change of direction, giving up some speed through it.
            accel = Acceleration * 8f;
            want *= Mathf.Lerp(1f, 0.6f, Mathf.Clamp01((turn - 30f) / 60f));
        }
        v = Vector3.MoveTowards(v, want, accel * dt);
        Velocity = v;
        position += v * dt;
        position.y = play.GroundY;

        Quaternion rotation = transform.rotation;
        Vector3 look = FacingDirection(play, v);
        if (look.sqrMagnitude > 1e-6f)
        {
            rotation = Quaternion.RotateTowards(rotation, Quaternion.LookRotation(look.normalized, Vector3.up), 540f * dt);
        }
        transform.SetPositionAndRotation(position, rotation);
        if (body != null)
        {
            body.position = position;
            body.rotation = rotation;
        }

        if (animator != null)
        {
            float speed = v.magnitude;
            bool running = speed > 0.08f * TopSpeed;
            animator.SetBool("runningForward", running);
            // Run animation cadence with his speed (a lineman shuffling doesn't sprint in place).
            float reference = 0.85f * 19f * 0.44704f * UnitsPerMeter;
            animator.speed = running ? baseAnimatorSpeed * Mathf.Clamp(speed / reference, 0.55f, 1.15f) : baseAnimatorSpeed;
        }
    }

    Vector3 FacingDirection(PlayController play, Vector3 v)
    {
        if (!play.Snapped)
        {
            return stanceFacing * Vector3.forward;
        }
        FieldPlayer fighting = Fighting(play);
        if (fighting != null)
        {
            return fighting.transform.position - transform.position; // square up to the man he's fighting
        }
        if (job == Job.ManCover && v.magnitude < 0.3f * TopSpeed && manTarget != null && play.BallCarrier == null)
        {
            return manTarget.position - transform.position;
        }
        if (v.magnitude > 0.05f * TopSpeed)
        {
            return v;
        }
        return Vector3.zero;
    }

    bool IsLineman => job == Job.Snapper || job == Job.PassBlock || job == Job.PassRush;

    /// <summary>Who he's locked up with right now (blocker or rusher), or null.</summary>
    FieldPlayer Fighting(PlayController play)
    {
        if (!IsLineman || !play.Snapped || play.BallCarrier != null || play.PlayOver)
        {
            return null;
        }
        FieldPlayer other = job == Job.PassRush ? (lockedUp ? opponent : null) : blockTarget;
        if (other == null || other.sack != null)
        {
            return null;
        }
        return Vector3.Distance(Flat(transform.position), Flat(other.transform.position)) < 1.7f * Yard ? other : null;
    }

    bool Engaged(PlayController play) => Fighting(play) != null;

    /// <summary>A rusher who's free (nobody assigned to block him) - he can get to the QB.</summary>
    public bool IsRusher => job == Job.PassRush;

    static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    // -----------------------------------------------------------------------------------------------------------
    // What he wants to do
    // -----------------------------------------------------------------------------------------------------------

    Vector3 WantedVelocity(PlayController play)
    {
        if (play.PlayOver)
        {
            return Vector3.zero;
        }
        Transform carrier = play.BallCarrier;
        float sinceSnap = Time.time - play.SnapTime;
        if (carrier != null)
        {
            if (!offense && carrier != transform)
            {
                // The QB scrambling past the line: whoever gets to him first takes him down.
                if (carrier == play.qb.transform && play.QBHasBall && !lockedUp
                    && Flat(carrier.position - transform.position).magnitude <= play.DiveRangeMeters * UnitsPerMeter)
                {
                    StartSack(play);
                    return Vector3.zero;
                }
                return Pursue(carrier, play.CarrierVelocity, carrier == play.qb.transform ? 0f : 1.3f * Yard, TopSpeed);
            }
            if (offense && job == Job.Route)
            {
                return Vector3.zero; // (no downfield blocking yet: pull up)
            }
        }
        if (!offense && play.BallInFlight && Time.time - play.ThrowTime > (IsLineman ? 0.6f : reactionTime + 0.2f))
        {
            // Break on the ball: to where it's going.
            return Arrive(play.ThrowTarget, Vector3.zero, TopSpeed * 1.02f, 1f * Yard);
        }
        switch (job)
        {
            case Job.Snapper:
            case Job.PassBlock:
                return PassBlock(play, sinceSnap);
            case Job.PassRush:
                return PassRush(play, sinceSnap);
            case Job.Route:
                return RunRoute(play);
            case Job.ManCover:
                return ManCover(play);
            case Job.DeepZone:
                return DeepZone(play);
            case Job.Spy:
                return Spy(play);
        }
        return Vector3.zero;
    }

    /// <summary>
    /// Pass protection: kick back into his pass set; then get between his man and the QB and stay there (giving
    /// a little ground). If his man doesn't rush (drops into coverage), he looks for work: he helps the nearest
    /// teammate with a rusher (a double team). He never leaves his spot to chase a rusher wide of him - that's how
    /// an unaccounted-for blitzer comes free.
    /// </summary>
    Vector3 PassBlock(PlayController play, float sinceSnap)
    {
        Vector3 back = -play.Downfield;
        Vector3 outward = Vector3.Dot(startSpot - play.Los, play.Right) >= 0f ? play.Right : -play.Right;
        Vector3 spot = startSpot + back * (passSetDepthYards * Yard) + outward * (passSetOutYards * Yard);
        float cap = Mathf.Min(TopSpeed, 6f * 0.44704f * UnitsPerMeter);

        blockTarget = opponent != null && opponent.IsRusher ? opponent : null;
        bool helping = false;
        if (blockTarget == null && sinceSnap > 0.4f)
        {
            blockTarget = HelpTarget(play);
            helping = blockTarget != null;
        }
        if (blockTarget != null)
        {
            Vector3 qb = Flat(play.qb.transform.position);
            Vector3 rusher = Flat(blockTarget.transform.position);
            Vector3 toQb = qb - rusher;
            Vector3 dir = toQb.sqrMagnitude > 1e-4f ? toQb.normalized : -play.Downfield;
            // In his face, between him and the QB (a helper stands beside the first blocker, on his own side).
            Vector3 meet = rusher + dir * (0.85f * Yard);
            if (helping)
            {
                float side = Vector3.Dot(startSpot - blockTarget.transform.position, play.Right) >= 0f ? 1f : -1f;
                meet += play.Right * (side * 0.55f * Yard) + dir * (0.15f * Yard);
            }
            meet.y = spot.y;
            float distance = Vector3.Distance(Flat(transform.position), rusher);
            float take = Mathf.Clamp01((5f * Yard - distance) / (3f * Yard));
            spot = Vector3.Lerp(spot, meet, take);
            cap = Mathf.Lerp(cap, TopSpeed, take);
        }
        return Arrive(spot, Vector3.zero, cap, 0.05f * Yard);
    }

    /// <summary>His man dropped: the nearest rusher a teammate is already blocking (within 3 yards of him).</summary>
    FieldPlayer HelpTarget(PlayController play)
    {
        FieldPlayer best = null;
        float bestDistance = 3f * Yard;
        foreach (FieldPlayer p in play.Players)
        {
            if (p == null || p.offense || !p.IsRusher || p.opponent == null || p.sack != null)
            {
                continue;
            }
            float d = Vector3.Distance(Flat(p.transform.position), Flat(transform.position));
            if (d < bestDistance)
            {
                bestDistance = d;
                best = p;
            }
        }
        return best;
    }

    /// <summary>
    /// Rushing the QB: straight at him (leading his movement). With a blocker assigned he runs into him and they
    /// lock up - he keeps driving him back towards the QB (a collapsing pocket). A free rusher goes all the way and,
    /// within Dive Range of the QB while the QB still has the ball, takes him down (a sack, SackTackle).
    /// </summary>
    [Tooltip("Pass rush: yards past the line of scrimmage (into the backfield) where an unblocked rusher stops his outside angle and bends at the QB.")]
    public float rushBendPastLineYards = 0.5f;
    bool rushPastLine;
    [Tooltip("Pass rush: yards outside where he lines up that his rush lane runs (a blitzing backer's outside angle).")]
    public float rushLaneOffsetYards = 0f;
    bool rushLaneSet;
    float rushLaneX;

    Vector3 PassRush(PlayController play, float sinceSnap)
    {
        if (sinceSnap < rushDelay)
        {
            return Vector3.zero;
        }
        Transform qbT = play.qb.transform;
        Vector3 toQb = Flat(qbT.position - transform.position);
        if (play.QBHasBall && toQb.magnitude <= play.DiveRangeMeters * UnitsPerMeter && !lockedUp)
        {
            StartSack(play);
            return Vector3.zero;
        }
        if (!play.QBHasBall)
        {
            // Ball's gone: pull up.
            return Vector3.zero;
        }
        if (opponent != null && opponent.sack == null)
        {
            float gap = Vector3.Distance(Flat(transform.position), Flat(opponent.transform.position));
            if (!lockedUp && gap < 1.15f * Yard)
            {
                lockedUp = true;
                lockedSince = Time.time;
            }
            if (lockedUp)
            {
                // Hold the blocker's chest at arm's length and keep driving towards the QB.
                Vector3 fromBlocker = Flat(transform.position - opponent.transform.position);
                Vector3 dir = fromBlocker.sqrMagnitude > 1e-4f ? fromBlocker.normalized : play.Downfield;
                Vector3 hold = opponent.transform.position + dir * (0.85f * Yard);
                float push = Mathf.Clamp01((Time.time - lockedSince) / 3f) * rushPushYardsPerSecond * Yard;
                Vector3 want = Flat(hold - transform.position) * 4f + (toQb.sqrMagnitude > 1e-4f ? toQb.normalized : Vector3.zero) * push;
                return Vector3.ClampMagnitude(want, TopSpeed * 0.6f);
            }
        }
        // Off the snap: his outside rush angle (pursuing where the QB is headed, turning at his normal rate).
        // Once he's through the line of scrimmage with nobody on him, he bends straight at the QB.
        if (!rushPastLine && Vector3.Dot(transform.position - play.Los, play.Downfield) < -rushBendPastLineYards * Yard)
        {
            rushPastLine = true;
        }
        if (!rushPastLine)
        {
            // Up his own rush lane (his gap, the edge for an end / outside backer) to the line, not across the
            // line's face at the QB: an end takes on the tackle in front of him instead of slanting into the
            // guard / nose's blocker. A blitzing backer's lane is set a little outside where he lines up, giving
            // the outside angle (Sam Mike 1's Mike loops out through the B gap).
            if (!rushLaneSet)
            {
                float startX = Vector3.Dot(startSpot - play.Los, play.Right) / Yard;
                float side = Mathf.Abs(startX) > 0.3f ? Mathf.Sign(startX) : 0f;
                rushLaneX = startX + side * rushLaneOffsetYards;
                rushLaneSet = true;
            }
            // (Aim through his lane at the line itself - a yard past where he'll break for the QB - so a blitzer
            // coming from depth crosses the line out in his lane, not on the way there.)
            float laneDepth = -(rushBendPastLineYards + 1f) * Yard;
            Vector3 lane = play.Los + play.Right * (rushLaneX * Yard) + play.Downfield * laneDepth;
            Vector3 toLane = Flat(lane - transform.position);
            return toLane.sqrMagnitude > 1e-4f ? toLane.normalized * TopSpeed : Vector3.zero;
        }
        // Straight at the QB, leading him only a little (a long lead sent him wide, running past the QB's drop).
        float lead = Mathf.Min(0.3f, toQb.magnitude / Mathf.Max(1e-3f, TopSpeed));
        Vector3 aim = Flat(qbT.position + play.QBVelocity * lead - transform.position);
        return aim.sqrMagnitude > 1e-4f ? aim.normalized * TopSpeed : Vector3.zero;
    }

    void StartSack(PlayController play)
    {
        Rigidbody qbBody = play.qb.GetComponent<Rigidbody>();
        if (body == null || qbBody == null || !play.BeginSack(this))
        {
            return;
        }
        sack = gameObject.AddComponent<SackTackle>();
        Transform ball = play.qb.football != null ? play.qb.football.transform : null;
        sack.Begin(body, Body, play.qb.transform, qbBody, play.QBGoesDown, ball, Body.height, play.GroundY);
        Velocity = Vector3.zero;
    }

    Vector3 RunRoute(PlayController play)
    {
        if (routeDone || route.Count == 0)
        {
            return Vector3.zero;
        }
        Vector3 here = Flat(transform.position);
        if (path == null)
        {
            path = new List<Vector3> { here };
            foreach (Vector3 p in route)
            {
                path.Add(Flat(p));
            }
            Vector3 lastDir = (path[path.Count - 1] - path[path.Count - 2]).normalized;
            path.Add(path[path.Count - 1] + lastDir * (runOnYards * Yard));
            pathSegment = 1;
            legStart = here;
        }
        Vector3 direction = RouteFollower.Steer(path, ref pathSegment, ref legStart, here, 0f, out bool finished);
        if (finished || OutOfBounds(play, transform.position))
        {
            routeDone = true;
            return Vector3.zero;
        }
        return direction * TopSpeed;
    }

    bool OutOfBounds(PlayController play, Vector3 p)
    {
        return Mathf.Abs(Vector3.Dot(p - play.Los, play.Right)) > 25f * Yard;
    }

    void RecordMan()
    {
        if (manTarget == null)
        {
            return;
        }
        Vector3 p = manTarget.position;
        Vector3 v = Vector3.zero;
        FieldPlayer fp = manTarget.GetComponent<FieldPlayer>();
        if (fp != null)
        {
            v = fp.Velocity;
        }
        else if (hasLastManPosition && Time.deltaTime > 1e-5f)
        {
            v = Flat(p - lastManPosition) / Time.deltaTime;
        }
        lastManPosition = p;
        hasLastManPosition = true;
        history.Add((Time.time, p, v));
        float keep = Time.time - reactionTime - 0.5f;
        while (history.Count > 2 && history[1].time < keep)
        {
            history.RemoveAt(0);
        }
    }

    Vector3 ManCover(PlayController play)
    {
        if (manTarget == null || history.Count == 0)
        {
            return Vector3.zero;
        }
        float when = Time.time - reactionTime;
        var seen = history[0];
        for (int i = history.Count - 1; i >= 0; i--)
        {
            if (history[i].time <= when)
            {
                seen = history[i];
                break;
            }
        }
        if (!coverStarted)
        {
            if (seen.velocity.magnitude < 0.05f * TopSpeed)
            {
                return Vector3.zero; // hold until his man moves
            }
            coverStarted = true;
        }
        float ballX = Vector3.Dot(play.qb.transform.position - play.Los, play.Right);
        float manX = Vector3.Dot(seen.position - play.Los, play.Right);
        Vector3 inside = ballX >= manX ? play.Right : -play.Right;
        Vector3 spot = seen.position + play.Downfield * (0.8f * Yard) + inside * (0.6f * Yard);
        return Steer(spot, seen.velocity, TopSpeed);
    }

    Vector3 DeepZone(PlayController play)
    {
        float deepest = 0f;
        float deepestX = 0f;
        foreach (Transform r in play.Receivers)
        {
            if (r == null)
            {
                continue;
            }
            float depth = Vector3.Dot(r.position - play.Los, play.Downfield) / Yard;
            if (depth > deepest)
            {
                deepest = depth;
                deepestX = Vector3.Dot(r.position - play.Los, play.Right) / Yard;
            }
        }
        float wantDepth = Mathf.Max(14f, deepest + 6f);
        float x = Mathf.Lerp(0f, deepestX, 0.35f);
        Vector3 spot = play.Los + play.Downfield * (wantDepth * Yard) + play.Right * (x * Yard);
        return Arrive(spot, Vector3.zero, TopSpeed, 0.3f * Yard);
    }

    Vector3 Spy(PlayController play)
    {
        Transform qbT = play.qb.transform;
        float qbDepth = Vector3.Dot(qbT.position - play.Los, play.Downfield) / Yard;
        if (qbDepth > -0.5f)
        {
            return Pursue(qbT, play.QBVelocity, 1.2f * Yard, TopSpeed);
        }
        float qbX = Vector3.Dot(qbT.position - play.Los, play.Right);
        Vector3 spot = play.Los + play.Downfield * (5f * Yard) + play.Right * qbX;
        return Arrive(spot, Vector3.zero, TopSpeed * 0.8f, 0.3f * Yard);
    }

    // -----------------------------------------------------------------------------------------------------------
    // Steering
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>Match the given velocity and close the gap to the spot (strongly), capped at top speed.</summary>
    Vector3 Steer(Vector3 spot, Vector3 matchVelocity, float topSpeed)
    {
        Vector3 toSpot = Flat(spot - transform.position);
        Vector3 want = Flat(matchVelocity) + toSpot * 3f;
        return Vector3.ClampMagnitude(want, topSpeed);
    }

    /// <summary>Go to the spot at up to topSpeed, easing in to a stop (within stopRadius it just matches matchVelocity).</summary>
    Vector3 Arrive(Vector3 spot, Vector3 matchVelocity, float topSpeed, float stopRadius)
    {
        Vector3 toSpot = Flat(spot - transform.position);
        float distance = toSpot.magnitude;
        if (distance <= stopRadius)
        {
            return Vector3.ClampMagnitude(Flat(matchVelocity), topSpeed);
        }
        // Speed he can still stop from in the remaining distance.
        float brake = Mathf.Sqrt(2f * 2.5f * Acceleration * Mathf.Max(0f, distance - stopRadius));
        return toSpot / distance * Mathf.Min(topSpeed, brake) + Flat(matchVelocity) * 0.5f;
    }

    /// <summary>Run at where the target will be; within stopDistance, stay with him.</summary>
    Vector3 Pursue(Transform target, Vector3 targetVelocity, float stopDistance, float topSpeed)
    {
        Vector3 to = Flat(target.position - transform.position);
        float distance = to.magnitude;
        if (distance <= stopDistance)
        {
            return Vector3.ClampMagnitude(Flat(targetVelocity), topSpeed);
        }
        float lead = Mathf.Clamp(distance / Mathf.Max(1e-3f, topSpeed), 0f, 1.2f);
        Vector3 aim = Flat(target.position + targetVelocity * lead - transform.position);
        return aim.normalized * topSpeed;
    }

    // -----------------------------------------------------------------------------------------------------------
    // Pose
    // -----------------------------------------------------------------------------------------------------------

    void LateUpdate()
    {
        long perfStart = PlayPerf.Now;
        TimedLateUpdate();
        PlayPerf.Add("FieldPlayers", perfStart);
    }

    void TimedLateUpdate()
    {
        PlayController play = Play;
        if (sack != null)
        {
            sack.LatePose();
            return;
        }
        if (play == null || !Body.Ready)
        {
            return;
        }
        float dt = Time.deltaTime;
        stanceWeight = play.Snapped ? Mathf.MoveTowards(stanceWeight, 0f, dt / 0.25f) : 1f;
        bool engaged = Engaged(play);
        blockWeight = Mathf.MoveTowards(blockWeight, engaged ? 1f : 0f, dt / 0.2f);
        // Offensive linemen stay in their pass set after the snap (knees bent, butt down, chest over their knees,
        // hands up ready to punch) instead of standing up.
        bool passPro = offense && (job == Job.PassBlock || job == Job.Snapper);
        setWeight = Mathf.MoveTowards(setWeight, passPro && play.Snapped ? 1f : 0f, dt / 0.2f);

        float crouch = Mathf.Max(stanceCrouch * stanceWeight, Mathf.Max(0.09f * blockWeight, passSetCrouch * setWeight));
        float bend = Mathf.Max(stanceBend * stanceWeight, Mathf.Max(20f * blockWeight, passSetBend * setWeight));
        float headUp = Mathf.Max(stanceHeadUp * stanceWeight, Mathf.Max(12f * blockWeight, 20f * setWeight));
        Body.Crouch(crouch, 1f);
        Body.BendSpine(bend, headUp, 1f);

        float speed = Velocity.magnitude;
        float running = Mathf.Clamp01(speed / Mathf.Max(1e-3f, 0.3f * TopSpeed));
        float free = (1f - stanceWeight) * (1f - blockWeight);
        Body.RunArms(running, free * (1f - setWeight));
        Body.HandsPassSet(free * setWeight);
        FieldPlayer fighting = Fighting(play);
        if (fighting != null)
        {
            lastFighting = fighting;
        }
        if (blockWeight > 0.001f && lastFighting != null && lastFighting.Body != null)
        {
            Body.HandsOn(lastFighting.Body.Chest(), blockWeight);
        }
        if (stanceWeight > 0.001f)
        {
            switch (stanceHands)
            {
                case StanceHands.ThreePoint:
                    Body.HandOnGround(1, play.GroundY, stanceWeight);
                    Body.HandOnKnee(0, stanceWeight);
                    break;
                case StanceHands.OnKnees:
                    Body.HandOnKnee(0, stanceWeight);
                    Body.HandOnKnee(1, stanceWeight);
                    break;
                case StanceHands.Ready:
                    Body.HandsReady(stanceWeight);
                    break;
                case StanceHands.OnBall:
                    // His right hand on the ball (on the ground in front of him), the left on his knee.
                    Body.ReachArm(1, play.BallRestSpot + Vector3.up * (0.03f * Body.height),
                        -Body.Forward * 0.4f + Body.Right * 0.6f - Vector3.up * 0.2f, stanceWeight);
                    Body.HandOnKnee(0, stanceWeight);
                    break;
            }
        }
    }
}
