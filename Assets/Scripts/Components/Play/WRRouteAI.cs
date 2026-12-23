using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Runs WRX / WRB for the full-team play, through the WR's own run code: instead of the controller's left stick
/// (which now moves the QB), the WR is fed a "virtual stick" pointing along his route, so he turns, speeds up,
/// animates and swings his arms exactly as when you ran him yourself.
///
/// When the ball is thrown to him he keeps his stick where it was at the throw (that's the run the QB led him on),
/// and shortly before it arrives he "holds Y + R2" to reach for it with the WR's catch code (catch aim, aim and
/// movement assist, catch radius). After the catch he runs upfield.
/// </summary>
[DefaultExecutionOrder(-50)]
public class WRRouteAI : MonoBehaviour
{
    [Tooltip("Route waypoints (world positions), run in order.")]
    public List<Vector3> route = new List<Vector3>();
    [Tooltip("Yards he keeps going past the last waypoint before pulling up.")]
    public float runOnYards = 15f;
    [Tooltip("Yards short of a leg's full length that he already cuts onto the next leg (0 = at the full length).")]
    public float cutLeadYards = 0f;
    [Tooltip("Seconds before the ball arrives that he reaches for it (holds Y).")]
    public float catchReachSeconds = 0.9f;

    WR wr;
    QB qb;
    List<Vector3> path;
    int segment;
    Vector3 legStart;
    bool stopped;
    bool thrownToMe;
    Vector2 frozenStick;
    bool testingCatch;

    void Awake()
    {
        wr = GetComponent<WR>();
        qb = FindObjectOfType<QB>();
        if (wr != null)
        {
            wr.aiControlled = true;
        }
    }

    void OnDisable()
    {
        if (wr != null)
        {
            wr.aiStick = Vector2.zero;
            wr.aiRun = false;
            wr.aiCatch = false;
        }
    }

    static Vector2 Stick(Vector3 worldDirection)
    {
        Vector3 flat = Vector3.ProjectOnPlane(worldDirection, Vector3.up);
        return flat.sqrMagnitude > 1e-8f ? new Vector2(flat.x, flat.z).normalized : Vector2.zero;
    }

    void Update()
    {
        long perfStart = PlayPerf.Now;
        TimedUpdate();
        PlayPerf.Add("WRRouteAI", perfStart);
    }

    void TimedUpdate()
    {
        if (wr == null)
        {
            return;
        }
        wr.aiControlled = true;
        PlayController play = PlayController.Instance;
        if (play == null || !play.Snapped)
        {
            // Before the snap: WRX can be tested catching (Y + left stick), standing in his spot.
            Vector2 test = play != null && wr == play.wrX ? PlayController.TestCatchStick() : Vector2.zero;
            if (test != Vector2.zero && !testingCatch)
            {
                Debug.Log("Test catch: WRX reaching with the catch code (Y + left stick).");
            }
            testingCatch = test != Vector2.zero;
            Set(test, false, testingCatch);
            return;
        }
        if (wr.caughtFootball != null)
        {
            // Run after the catch: upfield.
            Set(Stick(play.Downfield), true, false);
            return;
        }
        if (play.PlayOver)
        {
            Set(Vector2.zero, false, false);
            return;
        }
        if (qb == null)
        {
            qb = FindObjectOfType<QB>();
        }
        bool ballToMe = qb != null && qb.GetIsThrown() && qb.GetTargetReceiver() == gameObject;
        if (ballToMe)
        {
            if (!thrownToMe)
            {
                thrownToMe = true;
                frozenStick = wr.aiStick.sqrMagnitude > 1e-4f ? wr.aiStick : Stick(transform.forward);
            }
            float untilArrival = qb.GetTimeThrown() + qb.GetTimeToCatch() - Time.time;
            Set(frozenStick, true, untilArrival <= catchReachSeconds);
            return;
        }
        Set(RouteStick(play), true, false);
    }

    void Set(Vector2 stick, bool run, bool catching)
    {
        wr.aiStick = stick;
        wr.aiRun = run && stick.sqrMagnitude > 1e-4f;
        wr.aiCatch = catching && stick.sqrMagnitude > 1e-4f;
    }

    Vector2 RouteStick(PlayController play)
    {
        if (stopped)
        {
            return Vector2.zero;
        }
        float yard = play.Yard;
        Vector3 here = Vector3.ProjectOnPlane(transform.position, Vector3.up);
        if (path == null)
        {
            // The route as segments, from where he is at the snap, plus the run-on past the last point.
            path = new List<Vector3> { here };
            foreach (Vector3 p in route)
            {
                path.Add(Vector3.ProjectOnPlane(p, Vector3.up));
            }
            Vector3 lastDir = path.Count >= 2 ? (path[path.Count - 1] - path[path.Count - 2]).normalized : play.Downfield;
            path.Add(path[path.Count - 1] + lastDir * (runOnYards * yard));
            segment = 1;
            legStart = here;
        }
        if (Mathf.Abs(Vector3.Dot(transform.position - play.Los, play.Right)) > 25f * yard)
        {
            stopped = true; // (out of bounds)
            return Vector2.zero;
        }
        return Vector3ToStick(RouteFollower.Steer(path, ref segment, ref legStart, here, cutLeadYards * yard, out bool finished));
    }

    Vector2 Vector3ToStick(Vector3 direction)
    {
        if (direction.sqrMagnitude < 1e-8f)
        {
            stopped = true;
            return Vector2.zero;
        }
        return Stick(direction);
    }
}

/// <summary>
/// Runs a route as a list of legs: each leg is a direction and a length, taken from the route's points. He runs
/// each leg straight in its direction (not steering back towards the drawn line), and as soon as he has run the
/// leg's length - counted from where he actually started that leg - he cuts onto the next one right there, even if
/// he's a little past the drawn corner (he never runs back to it).
/// </summary>
public static class RouteFollower
{
    /// <summary>
    /// Direction to run (zero once the route is finished). path[0] is where he started; legStart is where he
    /// started the current leg (set it to path[0] at the start).
    /// </summary>
    public static Vector3 Steer(List<Vector3> path, ref int segment, ref Vector3 legStart, Vector3 here, float cutLead, out bool finished)
    {
        finished = false;
        while (segment < path.Count)
        {
            Vector3 leg = path[segment] - path[segment - 1];
            leg.y = 0f;
            float length = leg.magnitude;
            if (length < 1e-4f)
            {
                segment++;
                continue;
            }
            Vector3 d = leg / length;
            Vector3 run = here - legStart;
            run.y = 0f;
            bool lastLeg = segment == path.Count - 1;
            if (Vector3.Dot(run, d) >= length - (lastLeg ? 0f : cutLead))
            {
                segment++;
                legStart = here; // the cut happens where he is now
                continue;
            }
            return d;
        }
        finished = true;
        return Vector3.zero;
    }
}
