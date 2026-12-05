using UnityEngine;

/// <summary>
/// Added to a tackled player (the receiver, and the CB who's wrapped him up):
///  - Real-size gravity on his body (the players are ~35x scale, so normal gravity would let him float down in
///    slow motion).
///  - The fall ends on the turf: once he's tipped over to lying (Lying Angle) or hits the ground, his spin is
///    stopped and his rotation locked, so he can't keep rolling / flip over. The tackler and the receiver are
///    landed together (Partner), since they're joined.
///  - He can't sink into the ground: his body is kept at least its own thickness above the turf below him.
///  - Then he slides to a stop.
/// </summary>
public class TackledBody : MonoBehaviour
{
    public float gravityMultiplier = 33f;
    [Tooltip("How far over (degrees from upright) he tips before he's lying on the turf and stops rotating.")]
    public float lyingAngle = 82f;
    [Tooltip("Drag while sliding along the turf after landing (higher = stops sooner).")]
    public float slideDrag = 2.5f;
    [Tooltip("The other player in the tackle (joined to this one): they land together.")]
    public TackledBody partner;
    [Tooltip("Lands only when the partner does (the tackler, laid out on the receiver, follows the receiver's fall).")]
    public bool followsPartner;

    public bool Landed { get; private set; }

    Rigidbody body;
    CapsuleCollider capsule;
    float startTime;
    bool touchedGround;
    float stalledFor;

    void Awake()
    {
        body = GetComponent<Rigidbody>();
        capsule = GetComponent<CapsuleCollider>();
        startTime = Time.time;
        if (body != null)
        {
            // Falling fast under real-size gravity: sweep for the ground so he can't pass through it.
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        }
    }

    void FixedUpdate()
    {
        if (body == null || body.isKinematic)
        {
            return;
        }
        body.AddForce(Physics.gravity * (gravityMultiplier - 1f), ForceMode.Acceleration);

        float tilt = Vector3.Angle(transform.up, Vector3.up);
        // Down = tipped over to lying, or stopped tipping while well over (resting on the tackler / the turf).
        // (His feet touching the turf doesn't count: he's standing on it when he's hit - that used to lock him
        // in place half-way over.)
        if (tilt > 60f && body.angularVelocity.magnitude < 0.5f)
        {
            stalledFor += Time.fixedDeltaTime;
        }
        else
        {
            stalledFor = 0f;
        }
        bool down = followsPartner && partner != null ? false : tilt >= lyingAngle || stalledFor > 0.25f;
        if (!Landed && (down || Time.time - startTime > 3f))
        {
            Land();
            if (partner != null)
            {
                partner.Land();
            }
        }
        if (Landed || tilt > 45f)
        {
            KeepAboveGround();
        }
    }

    /// <summary>Down on the turf: no more spin, rotation locked, and no bouncing back up; he slides to a stop.</summary>
    public void Land()
    {
        if (Landed || body == null)
        {
            return;
        }
        Landed = true;
        body.angularVelocity = Vector3.zero;
        body.constraints = RigidbodyConstraints.FreezeRotation;
        Vector3 velocity = body.velocity;
        body.velocity = new Vector3(velocity.x, Mathf.Min(0f, velocity.y), velocity.z);
        body.drag = Mathf.Max(body.drag, slideDrag);
        body.angularDrag = Mathf.Max(body.angularDrag, 10f);
    }

    void OnCollisionEnter(Collision collision)
    {
        NoteGround(collision);
    }

    void OnCollisionStay(Collision collision)
    {
        NoteGround(collision);
    }

    void NoteGround(Collision collision)
    {
        // The turf (or anything else static), not another player.
        if (collision.rigidbody == null)
        {
            touchedGround = true;
        }
    }

    /// <summary>
    /// If his body has dipped below the turf (a fast fall, or the joint with the other player pulling him in),
    /// lift him back so his capsule rests on it, and stop him moving further down.
    /// </summary>
    void KeepAboveGround()
    {
        if (capsule == null)
        {
            return;
        }
        Vector3 scale = transform.lossyScale;
        float radius = capsule.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        float halfLength = Mathf.Max(radius, 0.5f * capsule.height * Mathf.Abs(scale.y));
        Vector3 axis = transform.up; // capsule along the body
        Vector3 center = transform.TransformPoint(capsule.center);
        Vector3 endA = center + axis * (halfLength - radius);
        Vector3 endB = center - axis * (halfLength - radius);
        float lowestSphere = Mathf.Min(endA.y, endB.y);
        Vector3 lowestEnd = endA.y < endB.y ? endA : endB;

        float groundY;
        if (!GroundBelow(lowestEnd, halfLength * 2f, out groundY))
        {
            return;
        }
        float bottom = lowestSphere - radius;
        if (bottom < groundY - 0.1f * radius)
        {
            body.position += Vector3.up * (groundY - bottom);
            if (body.velocity.y < 0f)
            {
                body.velocity = new Vector3(body.velocity.x, 0f, body.velocity.z);
            }
            touchedGround = true;
        }
    }

    /// <summary>The height of the turf (any static collider) under this point.</summary>
    static bool GroundBelow(Vector3 point, float reach, out float groundY)
    {
        groundY = 0f;
        RaycastHit[] hits = Physics.RaycastAll(point + Vector3.up * reach, Vector3.down, reach * 3f, ~0, QueryTriggerInteraction.Ignore);
        float best = float.MaxValue;
        bool found = false;
        foreach (RaycastHit hit in hits)
        {
            if (hit.rigidbody != null)
            {
                continue; // a player / the ball, not the ground
            }
            float below = (point.y + reach) - hit.point.y;
            if (below < best)
            {
                best = below;
                groundY = hit.point.y;
                found = true;
            }
        }
        return found;
    }
}
