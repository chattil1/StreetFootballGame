using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The full-team play (11 on 11).
///
///  At the start (once the players are built): every player comes onto the field in the formation around the QB,
///     who is in the shotgun; the ball is on the ground at the line of scrimmage in the center's hand.
///  1st A closes the play screen. Before the snap, D-pad left / right (or [ / ]) moves the Mike ID along the
///     defensive front (white ring); the protection counts from him.
///  2nd A: the snap. The ball is snapped back to the QB in the shotgun, the receivers run their routes, the line
///     pass-protects against "Sam Mike 1" from Nickel 3-3 Odd (three down linemen, the LOLB and the LMLB rushing,
///     Cover 1 man behind it); an unblocked rusher can sack the QB. The left stick runs the QB; X / B throw to WRX / WRB as before.
///
/// The play (yards: x = right of the ball, z = downfield of the line of scrimmage):
///   X (WRX), left, on the line:  inside stem, up to 12, dig across the middle.
///   Slot, right:                 angle outside, then straight up the seam / fade.
///   Z (WRB), far right:          inside stem, up to 12, post towards the middle.
///   TE, right end of the line:   shallow cross to the left at about 5-6 yards.
///   RB, behind the QB:           swing out to the right.
///
/// Players are copies of WRX's body (like the CB). The two outside receivers are the real WRX / WRB (so they can be
/// thrown to and catch); the others are computer-run (FieldPlayer).
/// </summary>
[DefaultExecutionOrder(100)]
public class PlayController : MonoBehaviour
{
    /// <summary>Off = the old play (no extra players, the stick runs WRX).</summary>
    public static bool Enabled = true;
    public static PlayController Instance { get; private set; }

    enum State { PreSnap, Snapping, Live }

    [Tooltip("Seconds the snap takes to reach the QB's hands.")]
    public float snapSeconds = 0.35f;
    [Tooltip("Shotgun: yards the QB lines up behind the ball.")]
    public float shotgunDepthYards = 5f;
    [Tooltip("Snap spin, turns per second about the ball's long axis.")]
    public float snapSpinPerSecond = 2.5f;
    [Tooltip("Show a coloured ring under each player (offense blue, defense red, QB yellow).")]
    public bool showRings = true;

    public QB qb { get; private set; }
    public WR wrX { get; private set; }
    public WR wrB { get; private set; }
    public float UnitsPerMeter { get; private set; } = 33.5f;
    public float Yard => UnitsPerMeter * 0.9144f;
    public float GroundY { get; private set; }
    /// <summary>The ball's spot on the line of scrimmage (on the ground).</summary>
    public Vector3 Los { get; private set; }
    public Vector3 Downfield { get; private set; } = Vector3.forward;
    public Vector3 Right { get; private set; } = Vector3.right;
    public Vector3 BallRestSpot { get; private set; }
    public bool Snapped => state != State.PreSnap;
    public bool Live => state == State.Live;
    public float SnapTime { get; private set; }
    public readonly List<Transform> Receivers = new List<Transform>();
    public readonly List<FieldPlayer> Players = new List<FieldPlayer>();

    // Pass protection (see AssignProtection)
    public readonly List<FieldPlayer> Linemen = new List<FieldPlayer>();
    public readonly List<FieldPlayer> Front = new List<FieldPlayer>();
    /// <summary>Which of the Front the QB has ID'd as the Mike (the protection counts from him).</summary>
    public int IdMike { get; private set; }
    [Tooltip("Free rushers dive at the QB from this close (meters, real size), as the CB does after a catch.")]
    public float diveRangeMeters = 1.3f;
    public float DiveRangeMeters => diveRangeMeters;
    bool sacked;
    FieldPlayer sacker;

    // Cached each frame
    public Transform BallCarrier { get; private set; }
    public Vector3 CarrierVelocity { get; private set; }
    public Vector3 QBVelocity => qbRunner != null ? qbRunner.Velocity : Vector3.zero;
    public bool BallInFlight { get; private set; }
    public Vector3 ThrowTarget { get; private set; }
    public float ThrowTime { get; private set; }
    public bool PlayOver { get; private set; }

    State state = State.PreSnap;
    float setupTime;
    QBRunner qbRunner;
    Transform football;
    Transform ballParent;
    Vector3 ballLocalPosition;
    Quaternion ballLocalRotation;
    Vector3 ballLocalScale = Vector3.one;
    Vector3 ballWorldScale = Vector3.one;
    Vector3 snapFrom;
    Vector3 snapVelocity;
    Vector3 snapAimedAt;
    float snapGravity;
    Vector3 lastCarrierPosition;
    Transform lastCarrier;
    readonly List<(Transform player, Transform ring)> rings = new List<(Transform, Transform)>();

    // -----------------------------------------------------------------------------------------------------------
    // A button (from the QB's PressedPlay1)
    // -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Called every frame by the QB: as soon as the QB, WRX and WRB are built (and WRX has settled on the field),
    /// the whole team lines up, the ball in the center's hand, waiting for A.
    /// </summary>
    public static void EnsureSetUp(QB qb)
    {
        if (!Enabled || qb == null || Instance != null || qb.wrX == null || qb.wrB == null)
        {
            return;
        }
        if (Time.timeSinceLevelLoad < 0.75f || !ManCoverageCB.IsBuilt(qb.gameObject) || !ManCoverageCB.IsBuilt(qb.wrX) || !ManCoverageCB.IsBuilt(qb.wrB))
        {
            return;
        }
        Create(qb);
    }

    static void Create(QB qb)
    {
        GameObject go = new GameObject("PlayController");
        Instance = go.AddComponent<PlayController>();
        Instance.Setup(qb);
    }

    /// <summary>A pressed with the play screen closed: snaps the ball (the team is already lined up; if not yet, it lines up first).</summary>
    public static void HandleA(QB qb)
    {
        if (!Enabled || qb == null)
        {
            return;
        }
        if (Instance == null)
        {
            Create(qb);
        }
        if (Instance.state == State.PreSnap)
        {
            Instance.Snap();
        }
    }

    /// <summary>Whether the QB may throw now: only once the snap is in his hands (and he isn't being sacked).</summary>
    public static bool ThrowAllowed()
    {
        return !Enabled || (Instance != null && Instance.state == State.Live && !Instance.sacked && !Instance.QBPastLine);
    }

    /// <summary>The QB still has the ball in his hands (a rusher can sack him): after the snap, before the throw.</summary>
    public bool QBHasBall => state == State.Live && qb != null && !qb.thrown && !sacked && (qbRunner == null || !qbRunner.Throwing);

    /// <summary>The QB has run across the line of scrimmage with the ball: he's a runner now (no forward pass).</summary>
    public bool QBPastLine => qb != null && !qb.thrown && Vector3.Dot(qb.transform.position - Los, Downfield) > 0f;

    public float QBTopSpeed => qbRunner != null ? qbRunner.topSpeedMph * 0.44704f * UnitsPerMeter : 8f * UnitsPerMeter;

    /// <summary>A rusher is taking the QB down: only one sack per play.</summary>
    public bool BeginSack(FieldPlayer rusher)
    {
        if (sacked || !QBHasBall)
        {
            return false;
        }
        sacked = true;
        sacker = rusher;
        // Behind the line it's a sack; past it, he was tackled on a scramble.
        bool scramble = QBPastLine;
        PlayFlow.ShowBanner(scramble ? "TACKLED" : "SACKED");
        if (scramble)
        {
            Debug.Log($"QB scramble: tackled by {rusher.positionName} {Vector3.Dot(qb.transform.position - Los, Downfield) / Yard:F1} yards past the line.");
        }
        PlayFlow.TackleStarted();
        Debug.Log($"Sack: {rusher.positionName} came free ({Time.time - SnapTime:F1} s after the snap). Mike ID'd: {MikeName}.");
        return true;
    }

    /// <summary>The hit lands: the QB stops moving himself (the sack places him from here).</summary>
    public void QBGoesDown()
    {
        if (qbRunner != null)
        {
            qbRunner.Sacked();
        }
    }

    string MikeName => IdMike >= 0 && IdMike < Front.Count && Front[IdMike] != null ? Front[IdMike].positionName : "-";

    /// <summary>
    /// The protection: the tackles block the outside men on the line on their sides (the RE, and the LOLB on the
    /// edge); the rest of the line takes the nearest man on the line nobody is blocking yet (RG the LE, C the DT).
    /// Anyone left over helps a teammate (double team). Blitzers from depth aren't picked up yet.
    /// </summary>
    void AssignProtection()
    {
        foreach (FieldPlayer d in Front)
        {
            if (d != null) d.opponent = null;
        }
        foreach (FieldPlayer o in Linemen)
        {
            if (o != null) o.opponent = null;
        }
        if (Front.Count == 0 || Linemen.Count == 0)
        {
            return;
        }
        // Every down lineman gets a blocker: the tackles take the outside down linemen on their sides, then the
        // rest of the line, closest pair first, takes the nearest rusher nobody has yet (down linemen before
        // blitzers). A lineman with nobody within reach is left free to help a teammate (double team).
        float X(Transform t) => Vector3.Dot(t.position - Los, Right) / Yard;
        var rushers = new List<FieldPlayer>();
        foreach (FieldPlayer d in Front)
        {
            if (d != null && d.IsRusher) rushers.Add(d);
        }
        // The men on the line: rushers lined up within a yard and a half of the ball (the down linemen and the
        // edge rusher in his stance on the line), not the backers blitzing from depth.
        var downLinemen = rushers.FindAll(d => Vector3.Dot(d.transform.position - Los, Downfield) < 1.5f * Yard);
        var free = new List<FieldPlayer>();
        foreach (FieldPlayer o in Linemen)
        {
            if (o != null) free.Add(o);
        }
        void Pair(FieldPlayer o, FieldPlayer d)
        {
            o.opponent = d;
            d.opponent = o;
            free.Remove(o);
        }
        FieldPlayer leftTackle = free.Count > 0 ? free[0] : null, rightTackle = free.Count > 1 ? free[free.Count - 1] : null;
        FieldPlayer leftMost = null, rightMost = null;
        foreach (FieldPlayer d in downLinemen)
        {
            if (leftMost == null || X(d.transform) < X(leftMost.transform)) leftMost = d;
            if (rightMost == null || X(d.transform) > X(rightMost.transform)) rightMost = d;
        }
        if (leftTackle != null && leftMost != null) Pair(leftTackle, leftMost);
        if (rightTackle != null && rightMost != null && rightMost.opponent == null) Pair(rightTackle, rightMost);
        const float reachYards = 3f;
        foreach (List<FieldPlayer> group in new[] { downLinemen })   // (blitzers: later)
        {
            while (free.Count > 0)
            {
                FieldPlayer bestO = null, bestD = null;
                float best = reachYards;
                foreach (FieldPlayer o in free)
                {
                    foreach (FieldPlayer d in group)
                    {
                        if (d.opponent != null) continue;
                        float gap = Mathf.Abs(X(o.transform) - X(d.transform));
                        if (gap < best)
                        {
                            best = gap;
                            bestO = o;
                            bestD = d;
                        }
                    }
                }
                if (bestO == null) break;
                Pair(bestO, bestD);
            }
        }
        var report = new System.Text.StringBuilder("Protection:");
        foreach (FieldPlayer o in Linemen)
        {
            if (o != null) report.Append($" {o.positionName}->{(o.opponent != null ? o.opponent.positionName : "help")}");
        }
        foreach (FieldPlayer d in Front)
        {
            if (d != null && d.IsRusher && d.opponent == null)
            {
                report.Append($" | {d.positionName} UNBLOCKED");
            }
        }
        Debug.Log(report.ToString());
        UpdateMikeRing();
    }

    /// <summary>Before the snap: D-pad left / right (or [ and ]) moves the Mike ID along the front.</summary>
    void HandleMikeId()
    {
        if (state != State.PreSnap || Front.Count == 0 || GameObject.Find("Playbook_Canvas") != null)
        {
            return;
        }
        int step = 0;
        UnityEngine.InputSystem.Gamepad pad = UnityEngine.InputSystem.Gamepad.current;
        if (pad != null)
        {
            if (pad.dpad.left.wasPressedThisFrame) step = -1;
            if (pad.dpad.right.wasPressedThisFrame) step = 1;
        }
        UnityEngine.InputSystem.Keyboard keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard != null)
        {
            if (keyboard.leftBracketKey.wasPressedThisFrame) step = -1;
            if (keyboard.rightBracketKey.wasPressedThisFrame) step = 1;
        }
        if (step == 0)
        {
            return;
        }
        IdMike = (IdMike + step + Front.Count) % Front.Count;
        AssignProtection();
        PlayFlow.ShowBanner("MIKE: " + MikeName);
    }

    void UpdateMikeRing()
    {
        for (int i = 0; i < rings.Count; i++)
        {
            var r = rings[i];
            if (r.ring == null || r.player == null) continue;
            FieldPlayer fp = r.player.GetComponent<FieldPlayer>();
            if (fp == null || fp.offense) continue;
            Renderer renderer = r.ring.GetComponent<Renderer>();
            bool isMike = Front.Count > 0 && Front[Mathf.Clamp(IdMike, 0, Front.Count - 1)] == fp;
            renderer.sharedMaterial.color = isMike ? Color.white : new Color(0.95f, 0.15f, 0.15f);
        }
    }

    /// <summary>A throw button was pressed: stop the QB's run and turn him to the receiver.</summary>
    /// <summary>
    /// Test catch before the snap: Y held with the left stick pushed. WRX reaches with the WR catch code (the left
    /// arm aimed by the stick, within its rotation limits) just as he does for a pass - standing in his spot, not
    /// running. Returns the stick to feed him (zero when not testing).
    /// </summary>
    public static Vector2 TestCatchStick()
    {
        PlayController play = Instance;
        if (play == null || play.state != State.PreSnap || GameObject.Find("Playbook_Canvas") != null)
        {
            return Vector2.zero;
        }
        bool y = false;
        Vector2 stick = Vector2.zero;
        foreach (UnityEngine.InputSystem.Gamepad pad in UnityEngine.InputSystem.Gamepad.all)
        {
            y |= pad.buttonNorth.isPressed;
            Vector2 s = pad.leftStick.ReadValue();
            if (s.sqrMagnitude > stick.sqrMagnitude) stick = s;
        }
        UnityEngine.InputSystem.Keyboard keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard != null)
        {
            y |= keyboard.yKey.isPressed;
            Vector2 k = new Vector2((keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f),
                                    (keyboard.wKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed ? 1f : 0f));
            if (k.sqrMagnitude > stick.sqrMagnitude) stick = k;
        }
        return y && stick.sqrMagnitude > 0.04f ? stick : Vector2.zero;
    }

    /// <summary>
    /// Test throw before the snap (X or B, play chosen, ball not yet snapped): the QB goes through the throw-on-the-run motion
    /// with a stand-in ball in his throwing hand and a green dot flashes at the release. False if not a test throw.
    /// </summary>
    public static bool TryTestThrow(GameObject receiver)
    {
        PlayController play = Instance;
        if (play == null || play.state != State.PreSnap || play.qbRunner == null || GameObject.Find("Playbook_Canvas") != null)
        {
            return false;
        }
        return play.qbRunner.BeginTestThrow(receiver, play.ballParent, play.ballLocalPosition, play.ballLocalRotation, play.ballLocalScale);
    }

    /// <summary>Throw on the run (RT held): the QB throws without stopping (QBRunner's code animation); release
    /// is called as the ball leaves his hand. False if it isn't a throw on the run (the normal throw goes on).</summary>
    public static bool TryThrowOnRun(GameObject receiver, System.Action release)
    {
        return Instance != null && Instance.qbRunner != null && QBRunner.ThrowOnRunHeld()
               && Instance.qbRunner.BeginRunningThrow(receiver, release);
    }

    public static void BeforeThrow(GameObject receiver)
    {
        if (Instance != null && Instance.qbRunner != null)
        {
            Instance.qbRunner.PrepareForThrow(receiver);
        }
    }

    /// <summary>Whether WRX is computer-controlled (the full-team play has started).</summary>
    public static bool ReceiversComputerControlled => Enabled && Instance != null;

    void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }
        foreach (var r in rings)
        {
            if (r.ring != null)
            {
                Destroy(r.ring.gameObject);
            }
        }
    }

    // -----------------------------------------------------------------------------------------------------------
    // Formation
    // -----------------------------------------------------------------------------------------------------------

    Vector3 Spot(float xYards, float zYards)
    {
        return Los + Right * (xYards * Yard) + Downfield * (zYards * Yard);
    }

    List<Vector3> Path(params float[] xz)
    {
        List<Vector3> points = new List<Vector3>();
        for (int i = 0; i + 1 < xz.Length; i += 2)
        {
            points.Add(Spot(xz[i], xz[i + 1]));
        }
        return points;
    }

    void Setup(QB qb)
    {
        this.qb = qb;
        setupTime = Time.time;
        wrX = qb.wrX != null ? qb.wrX.GetComponent<WR>() : null;
        wrB = qb.wrB != null ? qb.wrB.GetComponent<WR>() : null;
        if (wrX != null)
        {
            UnitsPerMeter = Mathf.Max(1f, wrX.GetUnitsPerMeter());
        }
        Vector3 qbPosition = qb.transform.position;
        // Ground level for the players: where WRX stands (a physics body resting on the field; the QB has no body
        // and stands a little higher).
        GroundY = wrX != null ? wrX.transform.position.y : qbPosition.y;
        // The field runs along world Z: downfield is always Vector3.forward (towards the goal posts), whichever way
        // the QB happens to be turned, so the line of scrimmage is square across the field.
        Downfield = Vector3.forward;
        Right = Vector3.right;
        // Shotgun: the ball (line of scrimmage) shotgunDepthYards in front of the QB.
        Los = new Vector3(qbPosition.x, GroundY, qbPosition.z) + Downfield * (shotgunDepthYards * Yard);

        GameObject template = qb.wrX;
        Vector3 up = Downfield, back = -Downfield;

        // ---- Offense ----
        FieldPlayer center = Spawn(template, "C", true, 0f, -0.5f, up, 1.08f, 1.03f);
        FieldPlayer lg = Spawn(template, "LG", true, -1.35f, -0.6f, up, 1.1f, 1.04f);
        FieldPlayer rg = Spawn(template, "RG", true, 1.35f, -0.6f, up, 1.1f, 1.04f);
        FieldPlayer lt = Spawn(template, "LT", true, -2.7f, -0.7f, up, 1.1f, 1.05f);
        FieldPlayer rt = Spawn(template, "RT", true, 2.7f, -0.7f, up, 1.1f, 1.05f);
        FieldPlayer te = Spawn(template, "TE", true, 4.1f, -0.8f, up, 1.04f, 1.03f);
        FieldPlayer slot = Spawn(template, "Slot WR", true, 7.7f, -1.3f, up, 0.97f, 0.98f);
        // RB beside the QB on his left (shotgun), crossing just in front of him to swing out to the right.
        FieldPlayer rb = Spawn(template, "RB", true, -1.6f, -shotgunDepthYards, up, 1.02f, 0.97f);

        center.job = FieldPlayer.Job.Snapper;
        center.stanceHands = FieldPlayer.StanceHands.OnBall;
        SetStance(center, 0.2f, 65f, 40f);
        foreach (FieldPlayer ol in new[] { lg, rg, lt, rt })
        {
            ol.job = FieldPlayer.Job.PassBlock;
            // Two-point pass-pro stance (as in the reference): wide, sat down low, chest forward, hands on the knees.
            ol.stanceHands = FieldPlayer.StanceHands.OnKnees;
            SetStance(ol, 0.2f, 32f, 25f);
            ol.topSpeedMph = 11f;
        }
        center.topSpeedMph = 11f;
        lt.passSetDepthYards = rt.passSetDepthYards = 1.2f;
        lt.passSetOutYards = rt.passSetOutYards = 0.5f;
        lg.passSetDepthYards = rg.passSetDepthYards = 0.5f;
        center.passSetDepthYards = 0.4f;

        te.job = FieldPlayer.Job.Route;
        te.topSpeedMph = 16.5f;
        te.stanceHands = FieldPlayer.StanceHands.OnKnees;
        SetStance(te, 0.13f, 32f, 20f);
        te.route = Path(-0.5f, 2.1f, -8.4f, 2.1f);                  // up and in, then flat across to the left
        te.runOnYards = 6f;

        slot.job = FieldPlayer.Job.Route;
        slot.topSpeedMph = 19f;
        slot.stanceHands = FieldPlayer.StanceHands.OnKnees;
        SetStance(slot, 0.1f, 25f, 15f);
        slot.route = Path(15.1f, 4.2f, 15.1f, 22f);                 // wheel: long outside diagonal, then straight up
        slot.runOnYards = 15f;

        rb.job = FieldPlayer.Job.Route;
        rb.topSpeedMph = 18f;
        rb.stanceHands = FieldPlayer.StanceHands.OnKnees;
        SetStance(rb, 0.1f, 25f, 15f);
        rb.route = Path(-0.6f, -shotgunDepthYards + 0.8f, 1.5f, -shotgunDepthYards + 1f, 5f, -shotgunDepthYards + 1.3f,
                        9f, -2.8f, 13f, -0.5f, 16f, 2.5f, 17.5f, 7f);   // in front of the QB, then swing out to the right
        rb.runOnYards = 6f;

        // The real receivers: X left (dig), Z far right (post, WRB).
        PlaceReceiver(wrX, -11.3f, -0.8f);
        PlaceReceiver(wrB, 11.4f, -1.3f);
        // Dig and post: a long inside diagonal off the snap (4 yards in over 5 deep), straight up to 12, then the
        // break (dig flat across the middle, post at the goal posts).
        // (Spots and depths read off the play diagram: its green square is 10 yards from the center.)
        AddRouteAI(wrX, Path(-7.3f, 4.3f, -7.3f, 12f, 1f, 12f), 8f);                      // dig: inside diagonal, up to 12, sharp cut in (forward -> right)
        AddRouteAI(wrB, Path(7.3f, 4f, 7.3f, 14f, 0.9f, 25.2f), 10f);                    // post: inside diagonal, up to 14, post

        // QB in the shotgun (he stays where he is; the formation is built around him), square to the field.
        qb.transform.rotation = Quaternion.LookRotation(Downfield, Vector3.up);
        qbRunner = qb.GetComponent<QBRunner>();
        if (qbRunner == null)
        {
            qbRunner = qb.gameObject.AddComponent<QBRunner>();
        }
        Animator wrAnimator = qb.wrX.GetComponent<Animator>();
        qbRunner.Init(qb, wrAnimator != null ? wrAnimator.runtimeAnimatorController : null);

        // ---- Defense: Nickel 3-3 Odd, "Sam Mike 1" (Cover 1 man, five-man pressure) ----
        // Laid out as in the Madden reference, mirrored to our formation (their TE was on the left, ours is on the
        // right). Defensive names are from the defense's own point of view (their left = our right): the LOLB walked up outside the TE as the edge rusher; three down linemen (LE over the RT, the nose
        // over the center, RE inside the LT); the two inside linebackers at 4.5 yards. Rushers: the three linemen,
        // the LOLB (Sam) and the LMLB (Mike). Man: CBs on X / Z, the nickel on the slot, the SS on the TE, the RMLB on
        // the RB. Free safety deep middle.
        FieldPlayer lolb = Spawn(template, "LOLB", false, 5.5f, 1.1f, back, 1.06f, 1.03f);
        FieldPlayer le = Spawn(template, "LE", false, 2.9f, 0.9f, back, 1.12f, 1.05f);
        FieldPlayer dt = Spawn(template, "DT", false, 0f, 0.9f, back, 1.16f, 1.04f);
        FieldPlayer re = Spawn(template, "RE", false, -2.4f, 0.9f, back, 1.12f, 1.05f);
        FieldPlayer lmlb = Spawn(template, "LMLB", false, 1.6f, 4.5f, back, 1.04f, 1.02f);
        FieldPlayer rmlb = Spawn(template, "RMLB", false, -1.6f, 4.5f, back, 1.04f, 1.02f);
        foreach (FieldPlayer dl in new[] { le, dt, re })
        {
            dl.job = FieldPlayer.Job.PassRush;
            dl.stanceHands = FieldPlayer.StanceHands.ThreePoint;
            SetStance(dl, 0.22f, 60f, 42f);
            dl.topSpeedMph = 14f;
        }
        // The Sam: an edge rusher's two-point stance, bent well over, hands ready.
        lolb.job = FieldPlayer.Job.PassRush;
        lolb.stanceHands = FieldPlayer.StanceHands.Ready;
        SetStance(lolb, 0.17f, 42f, 30f);
        lolb.topSpeedMph = 16.5f;
        lolb.accelerationMphPerSecond = 9.5f;
        // The Mike: times his blitz through the A/B gap from depth.
        lmlb.job = FieldPlayer.Job.PassRush;
        lmlb.stanceHands = FieldPlayer.StanceHands.Ready;
        SetStance(lmlb, 0.12f, 20f, 12f);
        lmlb.topSpeedMph = 16.5f;
        lmlb.rushDelay = 0.1f;
        // His blitz loops outside the LE - Sam Mike 1's curl - then, once he's
        // into the backfield untouched, he breaks straight at the QB.
        lmlb.rushLaneOffsetYards = 2.4f;   // 1.6 + 2.4 = 4 yards out: outside the LE (2.9), inside the LOLB (5.5)

        FieldPlayer nickel = Spawn(template, "Nickel", false, 7.1f, 5f, back, 0.98f, 0.98f);
        FieldPlayer ss = Spawn(template, "SS", false, 5f, 6.5f, back, 1f, 1f);
        FieldPlayer fs = Spawn(template, "FS", false, 0f, 14f, back, 1f, 1f);
        Cover(rmlb, rb, 17f);
        Cover(nickel, slot, 18.5f);
        Cover(ss, te, 18f);
        foreach (FieldPlayer cover in new[] { rmlb, nickel, ss })
        {
            cover.stanceHands = FieldPlayer.StanceHands.Ready;
            SetStance(cover, 0.12f, 20f, 12f);
        }
        fs.job = FieldPlayer.Job.DeepZone;
        fs.topSpeedMph = 19f;
        fs.stanceHands = FieldPlayer.StanceHands.Ready;
        SetStance(fs, 0.07f, 12f, 6f);

        // Protection: the five linemen, left to right, and the front they count (left to right).
        Linemen.Clear();
        Linemen.AddRange(new[] { lt, lg, center, rg, rt });
        Front.Clear();
        Front.AddRange(new[] { re, rmlb, dt, lmlb, le, lolb });
        IdMike = Mathf.Clamp(Front.IndexOf(lmlb), 0, Front.Count - 1);
        AssignProtection();

        // CBs on the outside receivers (ManCoverageCB: they play the ball and make the tackle).
        ManCoverageCB cbX = null, cbB = null;
        foreach (ManCoverageCB cb in FindObjectsOfType<ManCoverageCB>())
        {
            if (cb.coveredReceiver == wrX && cbX == null) cbX = cb;
            else if (cb.coveredReceiver == wrB && cbB == null) cbB = cb;
        }
        if (cbX == null && wrX != null) cbX = ManCoverageCB.CreateFromReceiver(wrX.gameObject);
        if (cbB == null && wrB != null) cbB = ManCoverageCB.CreateFromReceiver(wrB.gameObject);
        if (cbX != null) { cbX.name = "CB (on X)"; cbX.LineUp(); cbX.reactionTime = Mathf.Min(cbX.reactionTime, 0.08f); } // (tight on the dig)
        if (cbB != null) { cbB.name = "CB (on Z)"; }   // (lines up off WRB in its Start)

        Receivers.Clear();
        foreach (Transform r in new[] { wrX != null ? wrX.transform : null, wrB != null ? wrB.transform : null, slot.transform, te.transform, rb.transform })
        {
            if (r != null)
            {
                Receivers.Add(r);
            }
        }

        // ---- The ball: on the ground at the line, in the center's hand ----
        football = qb.football != null ? qb.football.transform : null;
        if (football != null)
        {
            ballParent = football.parent;
            ballLocalPosition = football.localPosition;
            ballLocalRotation = football.localRotation;
            ballLocalScale = football.localScale;
            ballWorldScale = football.lossyScale;
            football.SetParent(null, true);
            football.rotation = BallRestRotation();
            float halfHeight = 0.06f * Yard;
            Renderer[] renderers = football.GetComponentsInChildren<Renderer>();
            if (renderers.Length > 0)
            {
                Bounds b = renderers[0].bounds;
                foreach (Renderer r in renderers) b.Encapsulate(r.bounds);
                halfHeight = Mathf.Clamp(b.extents.y, 0.02f * Yard, 0.2f * Yard);
            }
            BallRestSpot = Los + Vector3.up * halfHeight;
            football.position = BallRestSpot;
        }
        else
        {
            BallRestSpot = Los;
        }

        DressTeams(cbX, cbB);

        if (showRings)
        {
            foreach (FieldPlayer p in Players)
            {
                AddRing(p.transform, p.offense ? new Color(0.15f, 0.45f, 1f) : new Color(0.95f, 0.15f, 0.15f));
            }
            if (wrX != null) AddRing(wrX.transform, new Color(0.15f, 0.45f, 1f));
            if (wrB != null) AddRing(wrB.transform, new Color(0.15f, 0.45f, 1f));
            if (cbX != null) AddRing(cbX.transform, new Color(0.95f, 0.15f, 0.15f));
            if (cbB != null) AddRing(cbB.transform, new Color(0.95f, 0.15f, 0.15f));
            AddRing(qb.transform, new Color(1f, 0.85f, 0.1f));
        }
        UpdateMikeRing();
        StartCoroutine(LogReceivers());
        if (GameObject.Find("Playbook_Canvas") == null)
        {
            PlayFlow.ShowBanner("PRESS A TO SNAP");
        }
        Debug.Log("PlayController: 11 on 11 set up. Line of scrimmage at " + Los + ", " + Yard.ToString("0.0") + " units per yard. Press A to snap.");
    }

    /// <summary>Diagnostic: a second after the formation is set, where WRX / WRB (and their drawn bodies) are.</summary>
    System.Collections.IEnumerator LogReceivers()
    {
        yield return new WaitForSeconds(1f);
        System.Text.StringBuilder report = new System.Text.StringBuilder("PlayController receivers check:");
        foreach (WR wr in new[] { wrX, wrB })
        {
            if (wr == null)
            {
                continue;
            }
            Rigidbody body = wr.GetComponent<Rigidbody>();
            report.Append("\n  " + wr.name + ": transform " + wr.transform.position + ", rotation " + wr.transform.eulerAngles
                + (body != null ? ", body " + body.position + " kinematic=" + body.isKinematic + " velocity=" + body.velocity : ", no body")
                + ", yards from the ball: x " + (Vector3.Dot(wr.transform.position - Los, Right) / Yard).ToString("0.0")
                + " z " + (Vector3.Dot(wr.transform.position - Los, Downfield) / Yard).ToString("0.0"));
            foreach (SkinnedMeshRenderer smr in wr.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                report.Append("\n    " + smr.name + ": mesh=" + (smr.sharedMesh == null ? "NONE (destroyed)" : smr.sharedMesh.vertexCount + " verts")
                    + " materials=" + smr.sharedMaterials.Length + (System.Array.IndexOf(smr.sharedMaterials, null) >= 0 ? " (some missing)" : "")
                    + " enabled=" + smr.enabled + " active=" + smr.gameObject.activeInHierarchy
                    + " bounds center " + smr.bounds.center + " size " + smr.bounds.size + " visible=" + smr.isVisible);
            }
        }
        Debug.Log(report.ToString());
    }

    /// <summary>Where the ball sits in the QB's hands (where it was before the formation), right now.</summary>
    Vector3 BallHoldSpot()
    {
        return ballParent != null ? ballParent.TransformPoint(ballLocalPosition) : qb.transform.position + Vector3.up * (0.55f * Yard);
    }

    /// <summary>Keeps the ball its own size while it's off the QB (never scaled up or down).</summary>
    void SetBallWorldScale()
    {
        if (football.parent == null)
        {
            football.localScale = ballWorldScale;
        }
    }

    [Tooltip("Team uniforms, jersey numbers and skin tones (Uniforms.cs): offense Blue (West Coast), defense Red (Texas).")]
    public bool dressTeams = true;

    /// <summary>Jersey numbers by position (NFL-style).</summary>
    static readonly Dictionary<string, int> Numbers = new Dictionary<string, int>
    {
        { "QB", 7 }, { "RB", 24 }, { "WRX", 1 }, { "WRB", 11 }, { "Slot WR", 13 }, { "TE", 87 },
        { "LT", 71 }, { "LG", 65 }, { "C", 52 }, { "RG", 66 }, { "RT", 77 },
        { "RE", 91 }, { "DT", 99 }, { "LE", 94 }, { "LOLB", 55 }, { "LMLB", 54 }, { "RMLB", 45 },
        { "Nickel", 23 }, { "SS", 31 }, { "FS", 21 }, { "CB (on X)", 2 }, { "CB (on Z)", 24 },
    };

    /// <summary>Skin tones: a spread across each roster (0 = darkest .. 1 = lightest), different for every player.</summary>
    static float SkinTone(string name)
    {
        int hash = 17;
        foreach (char c in name) hash = hash * 31 + c;
        float[] tones = { 0.05f, 0.18f, 0.3f, 0.42f, 0.55f, 0.68f, 0.8f, 0.92f, 1f, 0.25f, 0.6f };
        return tones[Mathf.Abs(hash) % tones.Length];
    }

    [Tooltip("How much lower the center's back number sits (fraction of his height): he's bent far over the ball.")]
    public float centerBackNumberLower = 0.04f;

    void DressTeams(ManCoverageCB cbX, ManCoverageCB cbB)
    {
        if (!dressTeams)
        {
            return;
        }
        float started = Time.realtimeSinceStartup;
        void Dress(GameObject player, string key, bool blue)
        {
            if (player == null) return;
            int number = Numbers.TryGetValue(key, out int n) ? n : 0;
            try
            {
                // (The center is bent over the ball 65 degrees, twice the other linemen: his upper back folds away from
                // a camera behind him, so his back number goes a little lower to read like theirs.)
                float backLower = key == "C" ? centerBackNumberLower : 0f;
                Uniforms.Dress(player, blue ? Uniforms.Blue : Uniforms.Red, number, SkinTone(key + (blue ? "B" : "R")), backLower);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"Uniforms: couldn't dress {player.name}: {e.Message}");
            }
        }
        // (WRX / WRB first: their own bodies standing as the game left them give the cleanest map of where the
        // numbers go; the copies made from them share that map.)
        if (wrX != null) Dress(wrX.gameObject, "WRX", true);
        if (wrB != null) Dress(wrB.gameObject, "WRB", true);
        Dress(qb.gameObject, "QB", true);
        if (cbX != null) Dress(cbX.gameObject, "CB (on X)", false);
        if (cbB != null) Dress(cbB.gameObject, "CB (on Z)", false);
        foreach (FieldPlayer p in Players)
        {
            Dress(p.gameObject, p.positionName, p.offense);
        }
        Debug.Log($"Uniforms: dressed both teams in {(Time.realtimeSinceStartup - started) * 1000f:F0} ms.");
    }

    Quaternion BallRestRotation()
    {
        // The ball's long axis is its local X (the QB's throw lines X up with the throw): along the field.
        return Quaternion.FromToRotation(Vector3.right, Downfield);
    }

    static void SetStance(FieldPlayer p, float crouch, float bend, float headUp)
    {
        p.stanceCrouch = crouch;
        p.stanceBend = bend;
        p.stanceHeadUp = headUp;
    }

    static void Pair(FieldPlayer blocker, FieldPlayer rusher)
    {
        blocker.opponent = rusher;
        rusher.opponent = blocker;
    }

    static void Cover(FieldPlayer defender, FieldPlayer man, float topSpeedMph)
    {
        defender.job = FieldPlayer.Job.ManCover;
        defender.manTarget = man.transform;
        defender.topSpeedMph = topSpeedMph;
        defender.stanceHands = FieldPlayer.StanceHands.OnKnees;
        SetStance(defender, 0.1f, 20f, 12f);
    }

    void PlaceReceiver(WR wr, float x, float z)
    {
        if (wr == null)
        {
            return;
        }
        MatchPhysics(wr);
        Vector3 spot = Spot(x, z);
        spot.y = Mathf.Max(wr.transform.position.y, GroundY);
        Quaternion facing = Quaternion.LookRotation(Downfield, Vector3.up);
        wr.transform.SetPositionAndRotation(spot, facing);
        Rigidbody body = wr.GetComponent<Rigidbody>();
        if (body != null)
        {
            body.position = spot;
            body.rotation = facing;
            if (!body.isKinematic)
            {
                body.velocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
        }
        wr.aiControlled = true;
        wr.aiStick = Vector2.zero;
        if (wr == wrX)
        {
            QBTestCamera.Attach(wr.transform, 3, UnityEngine.InputSystem.Key.U); // close-up on WRX (Display 3; U shows it in the main view)
        }
        wr.aiCutAccelerationMultiplier = 8f; // sharp cuts (plant and go)
        wr.aiCutSpeedKeep = 0.6f;
        wr.SetRouteSegments(new List<RouteSegment>()); // (the old moving-route hack: not used here)
    }

    /// <summary>
    /// Makes a receiver a physics body like WRX: WRB had no collider, no gravity and a frozen height, so he never
    /// touched the field, never counted as on the ground, and the WR's run code (which only runs a grounded WR) never
    /// moved him. He gets a copy of WRX's capsule and WRX's Rigidbody settings.
    /// </summary>
    void MatchPhysics(WR wr)
    {
        if (wrX == null || wr == wrX)
        {
            return;
        }
        Rigidbody model = wrX.GetComponent<Rigidbody>();
        Rigidbody body = wr.GetComponent<Rigidbody>();
        if (model != null && body != null)
        {
            body.mass = model.mass;
            body.drag = model.drag;
            body.angularDrag = model.angularDrag;
            body.useGravity = model.useGravity;
            body.isKinematic = model.isKinematic;
            body.constraints = model.constraints;
            body.interpolation = model.interpolation;
            body.collisionDetectionMode = model.collisionDetectionMode;
        }
        CapsuleCollider capsule = wrX.GetComponent<CapsuleCollider>();
        if (capsule != null && wr.GetComponent<Collider>() == null)
        {
            CapsuleCollider copy = wr.gameObject.AddComponent<CapsuleCollider>();
            copy.center = capsule.center;
            copy.radius = capsule.radius;
            copy.height = capsule.height;
            copy.direction = capsule.direction;
            copy.sharedMaterial = capsule.sharedMaterial;
            // (same scale as WRX, so the same local sizes fit him)
        }
    }

    void AddRouteAI(WR wr, List<Vector3> route, float runOnYards)
    {
        if (wr == null)
        {
            return;
        }
        WRRouteAI ai = wr.GetComponent<WRRouteAI>();
        if (ai == null)
        {
            ai = wr.gameObject.AddComponent<WRRouteAI>();
        }
        ai.route = route;
        ai.runOnYards = runOnYards;
    }

    /// <summary>A player made from a copy of the template's body (like ManCoverageCB.CreateFromReceiver), placed in the formation.</summary>
    FieldPlayer Spawn(GameObject template, string positionName, bool offense, float x, float z, Vector3 facing, float widthScale, float heightScale)
    {
        GameObject holder = new GameObject("spawn holder");
        holder.SetActive(false);
        GameObject copy = Instantiate(template, holder.transform);
        copy.name = positionName;
        // (WRX is built by now: copy his body as it is, without UMA's scripts, which would rebuild the copy and in
        // doing so destroy WRX's own mesh - see ManCoverageCB.StripScripts.)
        ManCoverageCB.StripScripts(copy, !ManCoverageCB.IsBuilt(template));
        foreach (Transform part in copy.GetComponentsInChildren<Transform>(true))
        {
            if (part.CompareTag("Hand") || part.CompareTag("Cube"))
            {
                part.tag = "Untagged";
            }
        }
        foreach (MeshRenderer helper in copy.GetComponentsInChildren<MeshRenderer>(true))
        {
            helper.enabled = false; // the WR's catch-helper boxes (his body is a skinned mesh)
        }
        Vector3 scale = template.transform.localScale;
        copy.transform.localScale = new Vector3(scale.x * widthScale, scale.y * heightScale, scale.z * widthScale);
        FieldPlayer player = copy.AddComponent<FieldPlayer>();
        player.positionName = positionName;
        player.offense = offense;
        copy.transform.SetParent(null, true);
        Destroy(holder);
        Vector3 spot = Spot(x, z);
        spot.y = GroundY;
        player.Place(spot, facing);
        Players.Add(player);
        return player;
    }

    void AddRing(Transform player, Color color)
    {
        GameObject ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        ring.name = "Ring (" + player.name + ")";
        Collider c = ring.GetComponent<Collider>();
        if (c != null)
        {
            Destroy(c);
        }
        Renderer renderer = ring.GetComponent<Renderer>();
        Shader shader = Shader.Find("Unlit/Color");
        if (shader == null)
        {
            shader = Shader.Find("Standard");
        }
        Material material = new Material(shader) { color = color };
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        float diameter = 1.1f * Yard;
        ring.transform.localScale = new Vector3(diameter, 0.15f, diameter); // (a cylinder is 2 units tall)
        rings.Add((player, ring.transform));
    }

    // -----------------------------------------------------------------------------------------------------------
    // Snap and the play
    // -----------------------------------------------------------------------------------------------------------

    void Snap()
    {
        state = State.Snapping;
        SnapTime = Time.time;
        if (football != null)
        {
            snapFrom = football.position;
            // The snap: the ball leaves the center's hand with one push (an impulse = a launch velocity) and flies under
            // gravity (scaled to the players' size, like the passes), aimed so it arrives at the QB's hands - where
            // the ball sat in his hands before the formation (his idle hold, at his chest / waist) - in snapSeconds.
            snapGravity = Mathf.Abs(Physics.gravity.y) * UnitsPerMeter;
            snapAimedAt = BallHoldSpot();
            float T = Mathf.Max(0.05f, snapSeconds);
            snapVelocity = (snapAimedAt - snapFrom - 0.5f * T * T * Vector3.down * snapGravity) / T;
        }
        PlayFlow.ShowBanner("HUT!");
        preSnapReport = $"before the snap: {preSnapFrames / Mathf.Max(1e-3f, preSnapSeconds):F0} fps, " + PlayPerf.Report(preSnapFrames);
        PlayPerf.Reset();
        StartCoroutine(SnapCheck());
    }

    /// <summary>
    /// Diagnostic for the first 1.5 s after the snap: how far / how fast the receivers have gone every quarter
    /// second, and any slow frames (a frame over 80 ms), so a jump at the snap can be told apart from a hitch.
    /// </summary>
    System.Collections.IEnumerator SnapCheck()
    {
        var watch = new List<(string name, Transform t)>();
        if (wrX != null) watch.Add(("WRX", wrX.transform));
        if (wrB != null) watch.Add(("WRB", wrB.transform));
        foreach (FieldPlayer p in Players)
        {
            if (p.offense && p.job == FieldPlayer.Job.Route) watch.Add((p.positionName, p.transform));
        }
        var start = new Dictionary<Transform, Vector3>();
        var last = new Dictionary<Transform, Vector3>();
        foreach (var w in watch) { start[w.t] = w.t.position; last[w.t] = w.t.position; }
        System.Text.StringBuilder report = new System.Text.StringBuilder("Snap check (yards from where he lined up / speed over the last quarter second):");
        float next = 0.25f;
        int slowFrames = 0;
        int frames = 0;
        float worstFrame = 0f;
        while (Time.time - SnapTime < 1.55f)
        {
            yield return null;
            float dt = Time.unscaledDeltaTime;
            frames++;
            if (dt > 0.08f)
            {
                slowFrames++;
                worstFrame = Mathf.Max(worstFrame, dt);
                report.Append($"\n  slow frame at {Time.time - SnapTime:F2} s: {dt * 1000f:F0} ms");
            }
            float since = Time.time - SnapTime;
            if (since >= next)
            {
                report.Append($"\n  {since:F2} s:");
                foreach (var w in watch)
                {
                    if (w.t == null) continue;
                    float moved = Vector3.Distance(Vector3.ProjectOnPlane(w.t.position - start[w.t], Vector3.up), Vector3.zero) / Yard;
                    float mph = Vector3.ProjectOnPlane(w.t.position - last[w.t], Vector3.up).magnitude / 0.25f / UnitsPerMeter * 2.237f;
                    last[w.t] = w.t.position;
                    report.Append($" {w.name} {moved:F1} yd {mph:F0} mph;");
                }
                next += 0.25f;
            }
        }
        report.Append($"\n  slow frames: {slowFrames} (worst {worstFrame * 1000f:F0} ms). Frame rate now {1f / Mathf.Max(1e-4f, Time.smoothDeltaTime):F0} fps.");
        report.Append($"\n  {preSnapReport}");
        report.Append($"\n  after the snap: {frames / 1.55f:F0} fps, " + PlayPerf.Report(frames));
        Debug.Log(report.ToString());
    }

    void Update()
    {
        long perfStart = PlayPerf.Now;
        TimedUpdate();
        PlayPerf.Add("PlayController", perfStart);
    }

    int preSnapFrames;
    float preSnapSeconds;
    string preSnapReport = "";

    void TimedUpdate()
    {
        HandleMikeId();
        if (state == State.PreSnap)
        {
            if (preSnapFrames == 0)
            {
                PlayPerf.Reset();
            }
            preSnapFrames++;
            preSnapSeconds += Time.unscaledDeltaTime;
        }
        if (qb == null)
        {
            return;
        }
        // Ball carrier: a receiver after the catch, the interceptor, or the QB once he's past the line.
        Transform carrier = null;
        if (wrX != null && wrX.caughtFootball != null) carrier = wrX.transform;
        else if (wrB != null && wrB.caughtFootball != null) carrier = wrB.transform;
        else if (qb.interceptedBy != null) carrier = qb.interceptedBy;
        else if (Live && !qb.thrown && Vector3.Dot(qb.transform.position - Los, Downfield) > 0.5f * Yard) carrier = qb.transform;
        if (carrier != null && carrier == lastCarrier && Time.deltaTime > 1e-5f)
        {
            CarrierVelocity = Vector3.ProjectOnPlane(carrier.position - lastCarrierPosition, Vector3.up) / Time.deltaTime;
        }
        else
        {
            CarrierVelocity = Vector3.zero;
        }
        lastCarrier = carrier;
        lastCarrierPosition = carrier != null ? carrier.position : Vector3.zero;
        BallCarrier = carrier;

        BallInFlight = qb.GetBallInFlight() != null;
        if (qb.thrown)
        {
            ThrowTarget = qb.GetThrowTarget();
            ThrowTime = qb.GetTimeThrown();
        }
        bool caught = (wrX != null && wrX.caughtFootball != null) || (wrB != null && wrB.caughtFootball != null);
        bool incomplete = qb.thrown && !caught && qb.interceptedBy == null && Time.time - qb.GetTimeThrown() > qb.GetTimeToCatch() + 0.75f;
        bool tackled = (ChaseDownTackle.Active > 0 || SackTackle.Active > 0) && Time.time - SnapTime > 0.5f;
        PlayOver = qb.interceptedBy != null || incomplete || tackled;
    }

    void LateUpdate()
    {
        long perfStart = PlayPerf.Now;
        TimedLateUpdate();
        PlayPerf.Add("PlayController", perfStart);
    }

    void TimedLateUpdate()
    {
        if (football != null)
        {
            if (state == State.PreSnap)
            {
                football.SetPositionAndRotation(BallRestSpot, BallRestRotation());
                SetBallWorldScale();
            }
            else if (state == State.Snapping)
            {
                float T = Mathf.Max(0.05f, snapSeconds);
                float time = Mathf.Min(Time.time - SnapTime, T);
                float t = time / T;
                // Free flight from the launch: p = p0 + v0 t + g t^2 / 2.
                Vector3 velocity = snapVelocity + Vector3.down * (snapGravity * time);
                Vector3 flight = snapFrom + snapVelocity * time + 0.5f * time * time * Vector3.down * snapGravity;
                // His hands settle as he comes out of his stance into his idle hold: ease the small difference in
                // over the flight so the ball lands exactly in them.
                Vector3 hold = BallHoldSpot();
                flight += (hold - snapAimedAt) * Mathf.SmoothStep(0f, 1f, t);
                // Long axis (local X) along its flight, spinning about it; settling into his grip at the end.
                Vector3 along = velocity.sqrMagnitude > 1e-6f ? velocity.normalized : Downfield;
                Quaternion spinning = Quaternion.AngleAxis(360f * snapSpinPerSecond * time, along) * Quaternion.FromToRotation(Vector3.right, along);
                Quaternion held = ballParent != null ? ballParent.rotation * ballLocalRotation : spinning;
                Quaternion rotation = Quaternion.Slerp(spinning, held, Mathf.SmoothStep(0.7f, 1f, t));
                football.SetPositionAndRotation(flight, rotation);
                SetBallWorldScale();
                if (t >= 1f)
                {
                    // In his hands: back on the QB exactly as it was (position, rotation and size).
                    if (ballParent != null)
                    {
                        football.SetParent(ballParent, false);
                        football.localPosition = ballLocalPosition;
                        football.localRotation = ballLocalRotation;
                        football.localScale = ballLocalScale;
                    }
                    state = State.Live;
                }
            }
        }
        else if (state == State.Snapping && Time.time - SnapTime >= snapSeconds)
        {
            state = State.Live;
        }

        foreach (var r in rings)
        {
            if (r.player == null || r.ring == null)
            {
                continue;
            }
            Vector3 p = r.player.position;
            r.ring.position = new Vector3(p.x, GroundY + 0.2f, p.z);
            bool show = r.player.gameObject.activeInHierarchy;
            if (r.ring.gameObject.activeSelf != show)
            {
                r.ring.gameObject.SetActive(show);
            }
        }
    }
}
