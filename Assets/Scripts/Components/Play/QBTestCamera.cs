using UnityEngine;

/// <summary>
/// "Test Camera": a close-up camera on a player for recording his animations (the QB's throw on the run on Display 2,
/// WRX's catch on Display 3).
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
    [Tooltip("Display it renders to (1-based, as in the Game view's Display dropdown).")]
    public int display = 2;
    [Tooltip("Key that toggles this camera into the main Game view (T for the QB's, U for WRX's).")]
    public UnityEngine.InputSystem.Key toggleKey = UnityEngine.InputSystem.Key.T;

    Camera cam;
    Transform qb;

    public static QBTestCamera Attach(Transform qb, int display = 2, UnityEngine.InputSystem.Key toggleKey = UnityEngine.InputSystem.Key.T)
    {
        Transform existing = qb.Find("Test Camera");
        GameObject go = existing != null ? existing.gameObject : new GameObject("Test Camera");
        bool wasActive = go.activeSelf;
        go.SetActive(false); // (so Awake sees the display set below)
        go.transform.SetParent(qb, false);
        QBTestCamera test = go.GetComponent<QBTestCamera>();
        if (test == null)
        {
            test = go.AddComponent<QBTestCamera>();
        }
        test.display = display;
        test.toggleKey = toggleKey;
        go.SetActive(true);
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
        cam.targetDisplay = showInMainView ? 0 : Mathf.Clamp(display - 1, 0, 7);
        cam.enabled = true;
    }

    void LateUpdate()
    {
        if (qb == null)
        {
            return;
        }
        UnityEngine.InputSystem.Keyboard keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard != null && toggleKey != UnityEngine.InputSystem.Key.None && keyboard[toggleKey].wasPressedThisFrame)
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
