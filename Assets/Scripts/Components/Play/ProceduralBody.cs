using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Procedural posing on top of a UMA player's animation, used by the full-team play (linemen in their stance, the
/// center over the ball, the QB under center, run arm swing, blockers' hands on each other). Call the pose methods
/// from LateUpdate, after the Animator has posed him, in this order: Crouch, BendSpine (+ head), arms.
///
/// Directions come from his feet (toes = forward) and sides from where his bones actually are, not from the root's
/// axes or the bones' names (on this character the "Right" bones sit on the root's left).
///
/// Every turn / shift is undone before it's applied again if the Animator didn't overwrite the bone that frame, so
/// nothing piles up frame after frame.
/// </summary>
public class ProceduralBody
{
    public readonly Transform root;
    public readonly Animator animator;

    public Transform hips, neck, head;
    public readonly List<Transform> spine = new List<Transform>();
    /// <summary>Arm chains: [0] = the one on his left (as he faces), [1] = on his right.</summary>
    public readonly Transform[] upperArm = new Transform[2], foreArm = new Transform[2], hand = new Transform[2];
    /// <summary>Leg chains: [0] = his left, [1] = his right.</summary>
    public readonly Transform[] upLeg = new Transform[2], leg = new Transform[2], foot = new Transform[2];

    public float height = 65f;
    public float armLength = 20f;
    public float legLength = 30f;
    Vector3 forwardLocal = Vector3.forward;
    bool found;
    float nextSearch;

    // Undo bookkeeping (see class summary).
    readonly Dictionary<Transform, Quaternion> setRotation = new Dictionary<Transform, Quaternion>();
    readonly Dictionary<Transform, Quaternion> beforeRotation = new Dictionary<Transform, Quaternion>();
    Vector3 hipsSet, hipsBefore;
    bool hipsTouched;

    public ProceduralBody(Transform root, Animator animator)
    {
        this.root = root;
        this.animator = animator;
    }

    /// <summary>Bones found (and still there: a UMA rebuild can replace the skeleton, then they're found again).</summary>
    public bool Ready
    {
        get
        {
            if (found && (hips == null || hand[0] == null || hand[1] == null || foot[0] == null || foot[1] == null || spine.Count == 0 || spine[0] == null))
            {
                found = false;
                setRotation.Clear();
                beforeRotation.Clear();
                hipsTouched = false;
                nextSearch = 0f;
            }
            return found || TryFind();
        }
    }

    /// <summary>His forward, from his toes (flat).</summary>
    public Vector3 Forward
    {
        get
        {
            Vector3 f = Vector3.ProjectOnPlane(root.TransformDirection(forwardLocal), Vector3.up);
            return f.sqrMagnitude > 1e-6f ? f.normalized : Vector3.ProjectOnPlane(root.forward, Vector3.up).normalized;
        }
    }

    public Vector3 Right => Vector3.Cross(Vector3.up, Forward);

    /// <summary>His chest's forward in 3D (not flattened: follows him when he's tipped over).</summary>
    public Vector3 ForwardRaw => root.TransformDirection(forwardLocal).normalized;

    /// <summary>Two-bone IK for leg i (0 = his left): ankle to target, knee towards kneeDirection, blended by weight.</summary>
    public void PlaceFoot(int i, Vector3 target, Vector3 kneeDirection, float weight)
    {
        if (!Ready || weight <= 0f)
        {
            return;
        }
        Vector3 hint = leg[i].position + kneeDirection.normalized * legLength;
        ManCoverageCB.SolveArm(upLeg[i], leg[i], foot[i], target, hint, Mathf.Clamp01(weight));
    }

    /// <summary>Bends his spine about an axis of your choice (degrees spread over the spine bones), head by headDegrees.</summary>
    public void BendSpineAbout(Vector3 axis, float degrees, float headDegrees)
    {
        if (!Ready)
        {
            return;
        }
        float perBone = degrees / spine.Count;
        foreach (Transform bone in spine)
        {
            Turn(bone, Quaternion.AngleAxis(perBone, axis));
        }
        if (neck != null && Mathf.Abs(headDegrees) > 0.01f)
        {
            Turn(neck, Quaternion.AngleAxis(headDegrees, axis));
        }
    }

    bool TryFind()
    {
        if (Time.time < nextSearch)
        {
            return false;
        }
        nextSearch = Time.time + 0.5f;
        Dictionary<string, Transform> bones = new Dictionary<string, Transform>();
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (!bones.ContainsKey(t.name))
            {
                bones[t.name] = t;
            }
        }
        Transform Get(string n) => bones.TryGetValue(n, out Transform t) ? t : null;
        hips = Get("Hips");
        neck = Get("Neck");
        head = Get("Head");
        spine.Clear();
        foreach (string n in new[] { "LowerBack", "Spine", "Spine1" })
        {
            Transform b = Get(n);
            if (b != null)
            {
                spine.Add(b);
            }
        }
        Transform[] armA = { Get("LeftArm"), Get("LeftForeArm"), Get("LeftHand") };
        Transform[] armB = { Get("RightArm"), Get("RightForeArm"), Get("RightHand") };
        Transform[] legA = { Get("LeftUpLeg"), Get("LeftLeg"), Get("LeftFoot") };
        Transform[] legB = { Get("RightUpLeg"), Get("RightLeg"), Get("RightFoot") };
        if (hips == null || spine.Count == 0 || System.Array.IndexOf(armA, null) >= 0 || System.Array.IndexOf(armB, null) >= 0
            || System.Array.IndexOf(legA, null) >= 0 || System.Array.IndexOf(legB, null) >= 0)
        {
            return false;
        }
        // Forward from the toes (falls back to the root's forward).
        forwardLocal = root.InverseTransformDirection(TackledPose.ToesForward(animator, root));
        Vector3 right = Right;
        // Which chain is on which side, from where the bones are.
        bool aIsLeft = Vector3.Dot(armA[0].position - armB[0].position, right) < 0f;
        Transform[] leftArm = aIsLeft ? armA : armB, rightArm = aIsLeft ? armB : armA;
        bool legAIsLeft = Vector3.Dot(legA[0].position - legB[0].position, right) < 0f;
        Transform[] leftLeg = legAIsLeft ? legA : legB, rightLeg = legAIsLeft ? legB : legA;
        for (int i = 0; i < 3; i++)
        {
            Transform[] arm = i == 0 ? upperArm : i == 1 ? foreArm : hand;
            arm[0] = leftArm[i];
            arm[1] = rightArm[i];
            Transform[] l = i == 0 ? upLeg : i == 1 ? leg : foot;
            l[0] = leftLeg[i];
            l[1] = rightLeg[i];
        }
        height = global::QB.MeasurePlayerHeight(root.gameObject);
        armLength = Vector3.Distance(upperArm[0].position, foreArm[0].position) + Vector3.Distance(foreArm[0].position, hand[0].position);
        legLength = Vector3.Distance(upLeg[0].position, leg[0].position) + Vector3.Distance(leg[0].position, foot[0].position);
        found = armLength > 1e-3f && legLength > 1e-3f;
        return found;
    }

    /// <summary>Which arm (0 = his left, 1 = his right) a bone (e.g. a hand holding the ball) belongs to, or -1.</summary>
    public int ArmOf(Transform bone)
    {
        for (Transform t = bone; t != null && t != root; t = t.parent)
        {
            for (int i = 0; i < 2; i++)
            {
                if (t == hand[i] || t == foreArm[i] || t == upperArm[i])
                {
                    return i;
                }
            }
        }
        return -1;
    }

    // Bone axes measured from the character's bind pose (the mesh's skinning pose): the direction his body faces
    // (chest/toes forward), in each bone's own frame. Used for anatomy that animation-independent code needs: which
    // way an elbow bends (toward the front of the body in the bind pose) and which way his face points.
    readonly Dictionary<Transform, Vector3> bindForwardLocal = new Dictionary<Transform, Vector3>();
    Transform bindFor;
    bool bindMeasured;

    /// <summary>Body-forward at the bind pose, in the bone's own frame (zero if it can't be measured).</summary>
    public Vector3 BindForwardLocal(Transform bone)
    {
        if (bone == null)
        {
            return Vector3.zero;
        }
        if (!bindMeasured || bindFor != hips)
        {
            MeasureBindPose();
        }
        return bindForwardLocal.TryGetValue(bone, out Vector3 v) ? v : Vector3.zero;
    }

    void MeasureBindPose()
    {
        bindMeasured = true;
        bindFor = hips;
        bindForwardLocal.Clear();
        if (!Ready)
        {
            bindMeasured = false;
            return;
        }
        // Bind (skinning) pose of every bone, from all his skinned meshes. A UMA mesh is skinned to the "Adjust"
        // and twist bones, so the main bones (Hips, Head, LeftArm...) are usually NOT in any mesh's bone list -
        // which is why this found nothing before ("face unknown") and the elbow and head fixes never ran. A bone
        // missing from the lists gets its bind pose from a child that has one (an Adjust bone first: those
        // never animate, so its offset from the parent now is its offset at bind).
        Dictionary<Transform, Matrix4x4> bindWorld = new Dictionary<Transform, Matrix4x4>();
        foreach (SkinnedMeshRenderer smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr.sharedMesh == null || smr.bones == null || smr.sharedMesh.bindposes.Length != smr.bones.Length)
            {
                continue;
            }
            Matrix4x4[] bindposes = smr.sharedMesh.bindposes;
            for (int b = 0; b < smr.bones.Length; b++)
            {
                if (smr.bones[b] != null && !bindWorld.ContainsKey(smr.bones[b])) bindWorld[smr.bones[b]] = bindposes[b].inverse;
            }
        }
        bool Bind(Transform bone, out Quaternion rotation, out Vector3 position)
        {
            rotation = Quaternion.identity;
            position = Vector3.zero;
            if (bone == null)
            {
                return false;
            }
            if (bindWorld.TryGetValue(bone, out Matrix4x4 m))
            {
                rotation = Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));
                position = m.MultiplyPoint3x4(Vector3.zero);
                return true;
            }
            Transform pick = null;
            foreach (Transform c in bone)
            {
                if (bindWorld.ContainsKey(c) && c.name.Contains("Adjust")) { pick = c; break; }
            }
            if (pick == null)
            {
                foreach (Transform c in bone)
                {
                    if (bindWorld.ContainsKey(c) && (c.name.Contains("Twist") || c.name.Contains("Roll"))) { pick = c; break; }
                }
            }
            if (pick == null)
            {
                return false;
            }
            Matrix4x4 cm = bindWorld[pick];
            Quaternion childRotation = Quaternion.LookRotation(cm.GetColumn(2), cm.GetColumn(1));
            rotation = childRotation * Quaternion.Inverse(pick.localRotation);
            position = cm.MultiplyPoint3x4(Vector3.zero); // (near enough: an Adjust bone sits on its parent)
            return true;
        }
        if (!Bind(hips, out _, out Vector3 hipsAt) || !Bind(head, out _, out Vector3 headAt)
            || !Bind(upperArm[0], out _, out Vector3 leftShoulder) || !Bind(upperArm[1], out _, out Vector3 rightShoulder))
        {
            Debug.Log($"{root.name}: couldn't measure the bind pose (skinned bones: {bindWorld.Count}; hips {Bind(hips, out _, out _)}, head {Bind(head, out _, out _)}, arms {Bind(upperArm[0], out _, out _)}/{Bind(upperArm[1], out _, out _)}) - elbow hinge and face direction from the bind pose are off.");
            return;
        }
        Vector3 up = (headAt - hipsAt).normalized;
        // Forward from his shoulders: across from his left shoulder to his right, crossed with up.
        Vector3 forward = Vector3.ProjectOnPlane(Vector3.Cross(rightShoulder - leftShoulder, up), up);
        if (forward.sqrMagnitude < 1e-10f)
        {
            return;
        }
        forward.Normalize();
        List<Transform> wanted = new List<Transform> { hips, head, neck };
        wanted.AddRange(spine);
        for (int i = 0; i < 2; i++) { wanted.Add(upperArm[i]); wanted.Add(foreArm[i]); wanted.Add(hand[i]); }
        foreach (Transform bone in wanted)
        {
            if (bone != null && Bind(bone, out Quaternion rotation, out _))
            {
                bindForwardLocal[bone] = (Quaternion.Inverse(rotation) * forward).normalized;
            }
        }
        // Check against how he stands now: his hips should face roughly his forward (from his toes). If they
        // face backwards the mesh space is mirrored - flip it all.
        if (bindForwardLocal.ContainsKey(hips) && Vector3.Dot(hips.rotation * bindForwardLocal[hips], Forward) < 0f)
        {
            List<Transform> keys = new List<Transform>(bindForwardLocal.Keys);
            foreach (Transform k in keys) bindForwardLocal[k] = -bindForwardLocal[k];
        }
        Vector3 hipsFace = bindForwardLocal.ContainsKey(hips) ? Vector3.ProjectOnPlane(hips.rotation * bindForwardLocal[hips], Vector3.up) : Vector3.zero;
        Debug.Log($"{root.name}: bind pose measured ({bindWorld.Count} skinned bones) - hips face {Vector3.Angle(hipsFace, Forward):F0} deg off his forward now; elbow hinges known {bindForwardLocal.ContainsKey(upperArm[0])}/{bindForwardLocal.ContainsKey(upperArm[1])}.");
    }

    /// <summary>
    /// Rolls arm i's upper arm about its length so the elbow bends the way an elbow does (the forearm folding
    /// toward the front of the arm, as in the bind pose), then re-aims the forearm so the wrist stays put. Call
    /// after ReachArm: the solver places the elbow but keeps whatever twist the arm already had, so with the
    /// wrong twist the elbow looked bent backwards or sideways.
    /// </summary>
    public void KeepElbowHinge(int i, float weight)
    {
        if (!Ready || weight < 0.001f)
        {
            return;
        }
        Transform upper = upperArm[i], lower = foreArm[i], wristBone = hand[i];
        Vector3 hingeLocal = BindForwardLocal(upper);
        if (hingeLocal == Vector3.zero)
        {
            return;
        }
        Vector3 wrist = wristBone.position;
        Vector3 axis = (lower.position - upper.position).normalized;
        Vector3 wantBend = Vector3.ProjectOnPlane(wrist - lower.position, axis);
        // (Eased out as the arm straightens - the bend direction gets unreliable - rather than switched off at a
        // threshold, which snapped the arm's twist from one frame to the next.)
        weight *= Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.03f, 0.2f, wantBend.magnitude / Mathf.Max(1e-4f, Vector3.Distance(lower.position, wrist))));
        if (weight < 0.001f)
        {
            return;
        }
        Vector3 hasBend = Vector3.ProjectOnPlane(upper.rotation * hingeLocal, axis);
        if (hasBend.sqrMagnitude < 1e-8f)
        {
            return;
        }
        Quaternion handRotation = wristBone.rotation;
        upper.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(hasBend, wantBend, axis) * weight, axis) * upper.rotation;
        lower.rotation = Quaternion.FromToRotation(wristBone.position - lower.position, wrist - lower.position) * lower.rotation;
        // The forearm takes the same roll as the upper arm (an elbow doesn't twist), the hand keeps its facing.
        // (Matched by the elbow's hinge axis - across the arm, the same for both bones in a pure bend, at any
        // bend angle.)
        Vector3 foreAxis = (wristBone.position - lower.position).normalized;
        Vector3 upperAxis = (lower.position - upper.position).normalized;
        Vector3 lowerHingeLocal = BindForwardLocal(lower);
        if (lowerHingeLocal != Vector3.zero)
        {
            Vector3 upperHinge = Vector3.Cross(upperAxis, upper.rotation * hingeLocal);
            Vector3 lowerHinge = Vector3.Cross(foreAxis, lower.rotation * lowerHingeLocal);
            upperHinge = Vector3.ProjectOnPlane(upperHinge, foreAxis);
            lowerHinge = Vector3.ProjectOnPlane(lowerHinge, foreAxis);
            if (upperHinge.sqrMagnitude > 1e-8f && lowerHinge.sqrMagnitude > 1e-8f)
            {
                lower.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(lowerHinge, upperHinge, foreAxis) * weight, foreAxis) * lower.rotation;
            }
        }
        wristBone.rotation = handRotation;
    }

    /// <summary>The way his face points now (from the bind pose's body-forward in the head's frame), or zero.</summary>
    public Vector3 FaceForward()
    {
        if (head == null)
        {
            return Vector3.zero;
        }
        // From his eyes when he has eye bones (the surest sign of where a face points): out from the middle of
        // the head through between the eyes, square to the line across them.
        if (!eyesSearched)
        {
            eyesSearched = true;
            foreach (Transform t in head.GetComponentsInChildren<Transform>(true))
            {
                string n = t.name.ToLowerInvariant();
                if (!n.Contains("eye") || n.Contains("lid") || n.Contains("brow") || n.Contains("adjust")) continue;
                if (n.Contains("left") && leftEye == null) leftEye = t;
                else if (n.Contains("right") && rightEye == null) rightEye = t;
            }
        }
        if (leftEye != null && rightEye != null)
        {
            Vector3 across = rightEye.position - leftEye.position;
            Vector3 headUp = neck != null ? (head.position - neck.position) : Vector3.up;
            Vector3 face = Vector3.ProjectOnPlane(0.5f * (leftEye.position + rightEye.position) - head.position, across);
            if (face.sqrMagnitude > 1e-10f)
            {
                // (The eyes' line crossed with the head's up gives the facing even if the eyes sit level with the
                // head bone; it's signed by which side of the head they are on.)
                Vector3 square = Vector3.Cross(across, headUp).normalized;
                return Vector3.Dot(square, face) >= 0f ? square : -square;
            }
            return Vector3.Cross(across, headUp).normalized;
        }
        Vector3 local = BindForwardLocal(head);
        return local == Vector3.zero ? Vector3.zero : (head.rotation * local).normalized;
    }

    Transform leftEye, rightEye;
    bool eyesSearched;

    /// <summary>A saved pose: every bone under the hips (and the hips' height), plus the undo bookkeeping.</summary>
    public class SavedPose
    {
        public Transform[] bones;
        public Quaternion[] rotations;
        public Vector3 hipsPosition;
        public Dictionary<Transform, Quaternion> setRotation, beforeRotation;
        public Vector3 hipsSet, hipsBefore;
        public bool hipsTouched;
    }

    /// <summary>Saves his whole pose as it is now (to put back exactly later with RestorePose).</summary>
    public SavedPose SavePose()
    {
        if (!Ready)
        {
            return null;
        }
        Transform[] bones = hips.GetComponentsInChildren<Transform>(true);
        SavedPose pose = new SavedPose
        {
            bones = bones,
            rotations = new Quaternion[bones.Length],
            hipsPosition = hips.localPosition,
            setRotation = new Dictionary<Transform, Quaternion>(setRotation),
            beforeRotation = new Dictionary<Transform, Quaternion>(beforeRotation),
            hipsSet = hipsSet,
            hipsBefore = hipsBefore,
            hipsTouched = hipsTouched,
        };
        for (int i = 0; i < bones.Length; i++)
        {
            pose.rotations[i] = bones[i].localRotation;
        }
        return pose;
    }

    /// <summary>Puts back a pose saved with SavePose, bones and bookkeeping, as if nothing happened in between.</summary>
    public void RestorePose(SavedPose pose)
    {
        if (pose == null || hips == null)
        {
            return;
        }
        for (int i = 0; i < pose.bones.Length; i++)
        {
            if (pose.bones[i] != null)
            {
                pose.bones[i].localRotation = pose.rotations[i];
            }
        }
        hips.localPosition = pose.hipsPosition;
        setRotation.Clear();
        foreach (KeyValuePair<Transform, Quaternion> pair in pose.setRotation) setRotation[pair.Key] = pair.Value;
        beforeRotation.Clear();
        foreach (KeyValuePair<Transform, Quaternion> pair in pose.beforeRotation) beforeRotation[pair.Key] = pair.Value;
        hipsSet = pose.hipsSet;
        hipsBefore = pose.hipsBefore;
        hipsTouched = pose.hipsTouched;
    }

    /// <summary>Applies a turn (world space) to a bone, once per frame per bone.</summary>
    public void Turn(Transform bone, Quaternion worldTurn)
    {
        if (setRotation.TryGetValue(bone, out Quaternion last) && Quaternion.Angle(bone.localRotation, last) < 0.01f)
        {
            bone.localRotation = beforeRotation[bone]; // the Animator left it alone: undo last frame's turn first
        }
        beforeRotation[bone] = bone.localRotation;
        bone.rotation = worldTurn * bone.rotation;
        setRotation[bone] = bone.localRotation;
    }

    /// <summary>
    /// Lowers his hips by depth (fraction of his height) x weight and bends his knees (forward) so his feet stay
    /// where the animation put them.
    /// </summary>
    public void Crouch(float depth, float weight)
    {
        if (!Ready)
        {
            return;
        }
        if (hipsTouched && (hips.localPosition - hipsSet).sqrMagnitude < 1e-10f)
        {
            hips.localPosition = hipsBefore;
        }
        hipsBefore = hips.localPosition;
        hipsTouched = true;
        float drop = depth * weight * height;
        if (drop <= 1e-4f)
        {
            hipsSet = hips.localPosition;
            return;
        }
        Vector3 footA = foot[0].position, footB = foot[1].position;
        hips.position -= Vector3.up * drop;
        hipsSet = hips.localPosition;
        Vector3 forward = Forward;
        for (int i = 0; i < 2; i++)
        {
            Vector3 target = i == 0 ? footA : footB;
            Vector3 hint = leg[i].position + forward * legLength;
            ManCoverageCB.SolveArm(upLeg[i], leg[i], foot[i], target, hint, 1f);
        }
    }

    /// <summary>Bends him forward at the waist (degrees spread over the spine) and lifts his head by headUp degrees.</summary>
    public void BendSpine(float degrees, float headUp, float weight)
    {
        if (!Ready || weight <= 0f)
        {
            return;
        }
        Vector3 right = Right;
        float perBone = degrees * weight / spine.Count;
        foreach (Transform bone in spine)
        {
            Turn(bone, Quaternion.AngleAxis(perBone, right));
        }
        if (neck != null && Mathf.Abs(headUp) > 0.01f)
        {
            Turn(neck, Quaternion.AngleAxis(-headUp * weight, right));
        }
    }

    /// <summary>Two-bone IK: arm i's wrist to target, elbow towards elbowDirection (from the shoulder), blended by weight.</summary>
    public void ReachArm(int i, Vector3 target, Vector3 elbowDirection, float weight)
    {
        if (!Ready || weight <= 0f)
        {
            return;
        }
        Vector3 hint = upperArm[i].position + elbowDirection.normalized * armLength;
        ManCoverageCB.SolveArm(upperArm[i], foreArm[i], hand[i], target, hint, Mathf.Clamp01(weight));
    }

    /// <summary>Side sign of arm i: -1 for his left, +1 for his right.</summary>
    public static float Side(int i) => i == 0 ? -1f : 1f;

    /// <summary>Hand of arm i flat on the ground ahead of his shoulder (a three-point stance).</summary>
    public void HandOnGround(int i, float groundY, float weight)
    {
        if (!Ready)
        {
            return;
        }
        Vector3 forward = Forward, right = Right;
        Vector3 shoulder = upperArm[i].position;
        Vector3 target = new Vector3(shoulder.x, groundY + 0.04f * height, shoulder.z) + forward * (0.1f * height) - right * (Side(i) * 0.02f * height);
        ReachArm(i, target, -forward * 0.4f + right * (Side(i) * 0.6f) - Vector3.up * 0.2f, weight);
    }

    /// <summary>Hand of arm i resting just above his knee (a two-point stance).</summary>
    public void HandOnKnee(int i, float weight)
    {
        if (!Ready)
        {
            return;
        }
        Vector3 forward = Forward, right = Right;
        Vector3 target = leg[i].position + forward * (0.05f * height) + Vector3.up * (0.05f * height) + right * (Side(i) * 0.01f * height);
        ReachArm(i, target, -forward * 0.3f + right * (Side(i) * 0.8f), weight);
    }

    /// <summary>Pass set: both hands up in front of his chest, elbows in, ready to punch.</summary>
    public void HandsPassSet(float weight)
    {
        if (!Ready || weight <= 0.001f)
        {
            return;
        }
        Vector3 forward = Forward, right = Right;
        for (int i = 0; i < 2; i++)
        {
            float side = Side(i);
            Vector3 target = upperArm[i].position + forward * (0.55f * armLength) - Vector3.up * (0.3f * armLength) - right * (side * 0.05f * armLength);
            ReachArm(i, target, -forward * 0.5f + right * (side * 0.5f) - Vector3.up * 0.6f, weight);
        }
    }

    /// <summary>Both hands up in front of his waist, elbows bent and out (a linebacker's / DB's ready position).</summary>
    public void HandsReady(float weight)
    {
        if (!Ready)
        {
            return;
        }
        Vector3 forward = Forward, right = Right;
        for (int i = 0; i < 2; i++)
        {
            float side = Side(i);
            Vector3 target = upperArm[i].position + forward * (0.38f * armLength) - Vector3.up * (0.55f * armLength) + right * (side * 0.05f * armLength);
            ReachArm(i, target, -forward * 0.3f + right * (side * 0.8f) - Vector3.up * 0.3f, weight);
        }
    }

    /// <summary>
    /// Run arm swing (like the WR's / CB's): elbows bent about 90 degrees, each hand swinging from the hip to chest
    /// height opposite to the same-side leg (read from where his feet are in the run animation, so it's always in
    /// step). running = 0 (standing: arms hang) .. 1 (full run). skipArm = an arm to leave alone (-1 = none).
    /// </summary>
    public void RunArms(float running, float weight, int skipArm = -1)
    {
        if (!Ready || weight <= 0.001f)
        {
            return;
        }
        Vector3 forward = Forward, right = Right, up = Vector3.up;
        float stride = Mathf.Max(1e-3f, 0.3f * height);
        float legSwing = Mathf.Clamp(Vector3.Dot(foot[1].position - foot[0].position, forward) / stride, -1f, 1f); // + = his right foot ahead
        for (int i = 0; i < 2; i++)
        {
            if (i == skipArm)
            {
                continue;
            }
            float side = Side(i);
            // Right arm forward when the left foot is ahead (and the reverse).
            float s = (i == 1 ? -legSwing : legSwing) * running;
            Vector3 shoulder = upperArm[i].position;
            Vector3 handOffset = forward * (0.2f * running + 0.45f * s)
                                 + up * (-0.75f + 0.15f * running + 0.25f * Mathf.Max(0f, s))
                                 + right * (side * 0.15f);
            Vector3 elbow = -forward * (0.3f + 0.7f * running) + right * (side * 0.35f) - up * 0.6f;
            ReachArm(i, shoulder + handOffset * armLength, elbow, weight);
        }
    }

    /// <summary>Both hands to a spot on another player (blocking: hands on his chest).</summary>
    public void HandsOn(Vector3 spot, float weight)
    {
        if (!Ready || weight <= 0.001f)
        {
            return;
        }
        Vector3 right = Right, forward = Forward;
        for (int i = 0; i < 2; i++)
        {
            float side = Side(i);
            Vector3 target = spot + right * (side * 0.09f * height);
            ReachArm(i, target, -forward * 0.2f + right * (side * 0.7f) - Vector3.up * 0.5f, weight);
        }
    }

    /// <summary>Chest spot (for someone else's hands): between the shoulders, a little down.</summary>
    public Vector3 Chest()
    {
        if (!Ready)
        {
            return root.position + Vector3.up * (0.7f * height);
        }
        return 0.5f * (upperArm[0].position + upperArm[1].position) - Vector3.up * (0.12f * height) + Forward * (0.08f * height);
    }
}
