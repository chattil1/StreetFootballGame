using UnityEngine;

/// <summary>
/// "Test Camera": a close-up camera on the QB for recording his animations (e.g. the throw on the run).
///
/// It's a child of the QB placed 2 of his local units behind him and 2 up (in his scale: at scale 35 that's about
/// 2 m), but it never turns with him: it always looks straight downfield (world +Z) and stays behind him in the
/// world, so it doesn't swing round when he turns.
///
/// It renders to Display 2: in the Editor, open a second Game view (Window > General > Game) and set its Display
/// dropdown to "Display 2". Or tick "Show In Main View" (or press T in Play mode) to see it in the main Game view
/// instead.
/// </summary>
[DefaultExecutionOrder(1000)] // after the QB moves and the main camera follows
public class QBTestCamera : MonoBehaviour
{
    [Tooltip("Offset from the QB in his local units (x right, y up, z forward), applied along the world axes.")]
    public Vector3 localOffset = new Vector3(0f, 2f, -2f);
    [Tooltip("Show the test camera in the main Game view (Display 1) instead of Display 2. T toggles it in Play mode.")]
    public bool showInMainView = false;
    public float fieldOfView = 50f;

    Camera cam;
    Transform qb;

    public static QBTestCamera Attach(Transform qb)
    {
        Transform existing = qb.Find("Test Camera");
        GameObject go = existing != null ? existing.gameObject : new GameObject("Test Camera");
        go.transform.SetParent(qb, false);
        QBTestCamera test = go.GetComponent<QBTestCamera>();
        if (test == null)
        {
            test = go.AddComponent<QBTestCamera>();
        }
        return test;
    }

    void Awake()
    {
        qb = transform.parent;
        cam = GetComponent<Camera>();
        if (cam == null)
        {
            cam = gameObject.AddComponent<Camera>();
        }
        cam.fieldOfView = fieldOfView;
        cam.depth = 10f;
        float scale = qb != null ? Mathf.Abs(qb.lossyScale.y) : 1f;
        cam.nearClipPlane = Mathf.Max(0.01f, 0.05f * scale);
        cam.farClipPlane = Mathf.Max(1000f, 3000f * scale);
        Apply();
    }

    void Apply()
    {
        cam.targetDisplay = showInMainView ? 0 : 1;
        cam.enabled = true;
    }

    void LateUpdate()
    {
        if (qb == null)
        {
            return;
        }
        UnityEngine.InputSystem.Keyboard keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard != null && keyboard.tKey.wasPressedThisFrame)
        {
            showInMainView = !showInMainView;
        }
        Apply();
        cam.fieldOfView = fieldOfView;
        // Follow his position (his scale, the world's axes), never his rotation.
        Vector3 scale = qb.lossyScale;
        transform.position = qb.position + new Vector3(localOffset.x * scale.x, localOffset.y * scale.y, localOffset.z * scale.z);
        transform.rotation = Quaternion.LookRotation(Vector3.forward, Vector3.up);
    }
}
