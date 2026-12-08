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
    public float cutLeadYards = 1.2f;
    [Tooltip("Seconds before the ball arrives that he reaches for it (holds Y).")]
    public float catchReachSeconds = 0.9f;

    WR wr;
    QB qb;
    int routeIndex;
    bool hasRouteEnd;
    Vector3 routeEnd;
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
        while (routeIndex < route.Count)
        {
            Vector3 target = Vector3.ProjectOnPlane(route[routeIndex], Vector3.up);
            if ((target - here).magnitude < cutLeadYards * yard)
            {
                routeIndex++;
                continue;
            }
            return Stick(target - here);
        }
        if (!hasRouteEnd)
        {
            hasRouteEnd = true;
            Vector3 lastDir = route.Count >= 2 ? Vector3.ProjectOnPlane(route[route.Count - 1] - route[route.Count - 2], Vector3.up).normalized : play.Downfield;
            Vector3 last = route.Count > 0 ? route[route.Count - 1] : transform.position;
            routeEnd = Vector3.ProjectOnPlane(last + lastDir * (runOnYards * yard), Vector3.up);
        }
        Vector3 toEnd = routeEnd - here;
        bool outOfBounds = Mathf.Abs(Vector3.Dot(transform.position - play.Los, play.Right)) > 25f * yard;
        if (toEnd.magnitude < cutLeadYards * yard || outOfBounds)
        {
            stopped = true;
            return Vector2.zero;
        }
        return Stick(toEnd);
    }
}
