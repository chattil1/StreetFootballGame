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
    [Tooltip("Within this many yards of a waypoint he already heads for the next one (rounds the cut a little).")]
    public float cutLeadYards = 0.35f;
    [Tooltip("How far ahead along the route (yards) he aims, so he holds the route's line.")]
    public float lookAheadYards = 1.5f;
    [Tooltip("Seconds before the ball arrives that he reaches for it (holds Y).")]
    public float catchReachSeconds = 0.9f;

    WR wr;
    QB qb;
    List<Vector3> path;
    int segment;
    bool stopped;
    bool thrownToMe;
    Vector2 frozenStick;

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
        if (wr == null)
        {
            return;
        }
        wr.aiControlled = true;
        PlayController play = PlayController.Instance;
        if (play == null || !play.Snapped)
        {
            Set(Vector2.zero, false, false);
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
        }
        if (Mathf.Abs(Vector3.Dot(transform.position - play.Los, play.Right)) > 25f * yard)
        {
            stopped = true; // (out of bounds)
            return Vector2.zero;
        }
        return Vector3ToStick(RouteFollower.Steer(path, ref segment, here, cutLeadYards * yard, lookAheadYards * yard, out bool finished));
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
/// Follows a route made of straight segments: aims a short way ahead along the current segment (so he stays on
/// the line instead of drifting wide), and moves to the next segment as soon as he has run (almost) the length of
/// this one - measured along the segment, so overshooting the corner never leaves the point behind him (which is
/// what made receivers circle back around it).
/// </summary>
public static class RouteFollower
{
    /// <summary>Direction to run (zero once the route is finished).</summary>
    public static Vector3 Steer(List<Vector3> path, ref int segment, Vector3 here, float cutLead, float lookAhead, out bool finished)
    {
        finished = false;
        while (segment < path.Count)
        {
            Vector3 a = path[segment - 1], b = path[segment];
            Vector3 ab = b - a;
            float length = ab.magnitude;
            if (length < 1e-4f)
            {
                segment++;
                continue;
            }
            Vector3 d = ab / length;
            float along = Vector3.Dot(here - a, d);
            bool lastSegment = segment == path.Count - 1;
            if (along >= length - (lastSegment ? 0f : cutLead))
            {
                segment++;
                continue;
            }
            Vector3 aim = a + d * Mathf.Min(length, Mathf.Max(0f, along) + lookAhead);
            Vector3 to = aim - here;
            to.y = 0f;
            return to.sqrMagnitude > 1e-8f ? to.normalized : d;
        }
        finished = true;
        return Vector3.zero;
    }
}
