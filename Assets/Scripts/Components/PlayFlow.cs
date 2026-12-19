using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

/// <summary>
/// Play flow UI (adds itself; works in the Editor and in builds):
///
///  - A "Restart Play" button (top right) on screen at all times. It, the R key, or a controller's Select / Back
///    button reloads the scene, so every player, the ball and the camera go back to where they start.
///  - Interception: the screen flashes with "INTERCEPTION!", every player's controls switch off, and a big Restart
///    Play button (or R / Select / Start / A on any controller) starts the play again.
///  - Short banners (e.g. "TACKLED", "PASS BROKEN UP") for other play results.
/// </summary>
public class PlayFlow : MonoBehaviour
{
    static PlayFlow instance;

    bool interception;
    float interceptionTime;
    string banner;
    float bannerTime;
    GUIStyle bigStyle;
    GUIStyle bannerStyle;
    GUIStyle buttonStyle;
    GUIStyle bigButtonStyle;
    Texture2D white;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Create()
    {
        if (instance != null)
        {
            return;
        }
        GameObject flow = new GameObject("PlayFlow");
        DontDestroyOnLoad(flow);
        instance = flow.AddComponent<PlayFlow>();
        SceneManager.sceneLoaded += (scene, mode) => instance.ResetPlay();
        PrepareUMA();
        instance.StartCoroutine(instance.CheckPlayersVisible(0));
    }

    /// <summary>Show a short result banner for a few seconds.</summary>
    public static void ShowBanner(string text)
    {
        if (instance != null)
        {
            instance.banner = text;
            instance.bannerTime = Time.unscaledTime;
        }
    }

    /// <summary>Interception: flash the screen and end everyone's controls until the play is restarted.</summary>
    public static void Interception()
    {
        if (instance == null || instance.interception)
        {
            return;
        }
        instance.interception = true;
        instance.interceptionTime = Time.unscaledTime;
        foreach (PlayerInput input in FindObjectsOfType<PlayerInput>())
        {
            input.DeactivateInput();
        }
    }

    /// <summary>Reload the scene: everything goes back to its starting place.</summary>
    public static void RestartPlay()
    {
        Time.timeScale = 1f;
        Scene scene = SceneManager.GetActiveScene();
        if (scene.buildIndex >= 0)
        {
            SceneManager.LoadScene(scene.buildIndex);
        }
        else
        {
            SceneManager.LoadScene(scene.name); // (the scene needs to be in File > Build Settings to be reloaded)
        }
    }

    int loads;

    /// <summary>T toggles slow motion for tackles (to study them); the speed is Tackle Slow Motion Scale.</summary>
    public static bool SlowMotionTackles;
    public static float TackleSlowMotionScale = 0.25f;

    /// <summary>Called by the tackler when he leaves his feet: slows time if T slow motion is on.</summary>
    public static void TackleStarted()
    {
        if (SlowMotionTackles)
        {
            Time.timeScale = TackleSlowMotionScale;
        }
    }

    void ResetPlay()
    {
        Time.timeScale = 1f; // (a slow-motion tackle mustn't carry into the next play)
        interception = false;
        banner = null;
        loads++;
        PrepareUMA();
        StartCoroutine(CheckPlayersVisible(loads));
    }

    /// <summary>
    /// Runs as each scene loads, before the UMA players build:
    ///  - Makes sure UMA has a real context + generator (UMA_GLIB). The scene doesn't have one saved in it: on the
    ///    first Play in the Editor the players build with UMA's hidden editor-time context, which is "don't save"
    ///    and so is gone after a scene reload, leaving the reloaded players nothing to build with. So if the scene
    ///    has no UMA_GLIB of its own, one is made from Resources/Prefabs/UMA_GLIB_Runtime and kept across reloads
    ///    (DontDestroyOnLoad). This also covers builds, where the editor context never exists.
    ///  - Makes every UMA generator turn its texture atlases into normal textures (Convert Render Texture). As
    ///    render textures they're GPU-only and can come back empty after a scene reload or a window / resolution
    ///    change (Metal), which leaves the players' bodies invisible.
    /// </summary>
    static UMA.UMAContextBase runtimeContext;

    static bool IsEditorOnlyContext(UMA.UMAContextBase context)
    {
        Transform root = context.transform.root;
        return root.name == "UMAEditorContext" || (root.gameObject.hideFlags & HideFlags.DontSave) != 0;
    }

    /// <summary>The generators that were missing their MeshCombiner / TextureMerge when Play started (UMA's
    /// Recipe Editor context makes one like that, with a tiny 256 atlas and editor settings). Players never build
    /// with these: they're moved to the proper generator.</summary>
    static readonly System.Collections.Generic.HashSet<UMA.UMAGeneratorBase> brokenGenerators = new System.Collections.Generic.HashSet<UMA.UMAGeneratorBase>();

    static UMA.UMAGeneratorBase GeneratorOf(UMA.UMAContextBase context)
    {
        UMA.UMAGeneratorBase generator = context.GetComponentInChildren<UMA.UMAGeneratorBase>();
        if (generator == null && context.transform.root != null)
        {
            generator = context.transform.root.GetComponentInChildren<UMA.UMAGeneratorBase>();
        }
        return generator;
    }

    static bool IsComplete(UMA.UMAGeneratorBase generator)
    {
        UMA.UMAGeneratorBuiltin builtin = generator as UMA.UMAGeneratorBuiltin;
        return generator != null && generator.textureMerge != null && (builtin == null || builtin.meshCombiner != null)
               && !brokenGenerators.Contains(generator);
    }

    static bool IsCompleteContext(UMA.UMAContextBase context)
    {
        bool complete = IsComplete(GeneratorOf(context));
        if (!complete)
        {
            Debug.LogWarning("PlayFlow: the scene's UMA context '" + context.transform.root.name + "/" + context.name +
                             "' has a generator without a MeshCombiner or TextureMerge (UMA's Recipe Editor makes one like that). " +
                             "Using the full UMA_GLIB instead. You can delete that object from the scene.");
        }
        return complete;
    }

    static void PrepareUMA()
    {
        foreach (UMA.UMAGeneratorBase generator in Resources.FindObjectsOfTypeAll<UMA.UMAGeneratorBase>())
        {
            UMA.UMAGeneratorBuiltin builtin = generator as UMA.UMAGeneratorBuiltin;
            if (generator != null && generator.gameObject.scene.IsValid()
                && (generator.textureMerge == null || builtin != null && builtin.meshCombiner == null))
            {
                brokenGenerators.Add(generator);
            }
        }

        UMA.UMAContextBase sceneContext = null;
        foreach (UMA.UMAContextBase context in Resources.FindObjectsOfTypeAll<UMA.UMAContextBase>())
        {
            if (context != null && context != runtimeContext && context.gameObject.scene == SceneManager.GetActiveScene()
                && context.isActiveAndEnabled && !IsEditorOnlyContext(context) && IsCompleteContext(context))
            {
                sceneContext = context;
                break;
            }
        }

        if (sceneContext != null)
        {
            UMA.UMAContextBase.Instance = sceneContext;
        }
        else
        {
            if (runtimeContext == null)
            {
                GameObject prefab = Resources.Load<GameObject>("Prefabs/UMA_GLIB_Runtime");
                if (prefab == null)
                {
                    Debug.LogError("PlayFlow: Resources/Prefabs/UMA_GLIB_Runtime is missing, so the players can't build their bodies. " +
                                   "Add the UMA_GLIB prefab to the scene and save the scene.");
                }
                else
                {
                    GameObject glib = Instantiate(prefab);
                    glib.name = "UMA_GLIB (kept across restarts)";
                    DontDestroyOnLoad(glib);
                    runtimeContext = glib.GetComponentInChildren<UMA.UMAContextBase>();
                }
            }
            if (runtimeContext != null)
            {
                UMA.UMAContextBase.Instance = runtimeContext;
            }
        }

        // The generator the players must build with: the one on the active (scene or runtime) context.
        UMA.UMAGeneratorBase activeGenerator = null;
        if (UMA.UMAContextBase.Instance != null)
        {
            activeGenerator = UMA.UMAContextBase.Instance.GetComponentInChildren<UMA.UMAGeneratorBase>();
            if (activeGenerator == null && UMA.UMAContextBase.Instance.transform.root != null)
            {
                activeGenerator = UMA.UMAContextBase.Instance.transform.root.GetComponentInChildren<UMA.UMAGeneratorBase>();
            }
        }

        foreach (UMA.UMAGeneratorBase generator in Resources.FindObjectsOfTypeAll<UMA.UMAGeneratorBase>())
        {
            if (generator != null && generator.gameObject.scene.IsValid())
            {
                generator.convertRenderTexture = true;
                RepairGenerator(generator, activeGenerator);
            }
        }

        // UMA's Recipe Editor leaves a hidden "UMAEditorContext" (its generator has no MeshCombiner / TextureMerge)
        // that survives into Play mode. A player that picked that generator built no mesh (invisible, and
        // "no MeshCombiner specified" / NullReferenceException in UMAGeneratorBuiltin). Point every player at the
        // active generator instead.
        if (activeGenerator != null)
        {
            foreach (UMA.CharacterSystem.DynamicCharacterAvatar avatar in Resources.FindObjectsOfTypeAll<UMA.CharacterSystem.DynamicCharacterAvatar>())
            {
                if (avatar == null || !avatar.gameObject.scene.IsValid())
                {
                    continue;
                }
                if (avatar.umaGenerator == null || avatar.umaGenerator != activeGenerator && IsBadGenerator(avatar.umaGenerator))
                {
                    avatar.umaGenerator = activeGenerator;
                }
                if (avatar.umaData != null && avatar.umaData.umaGenerator != null && avatar.umaData.umaGenerator != activeGenerator
                    && IsBadGenerator(avatar.umaData.umaGenerator))
                {
                    avatar.umaData.umaGenerator = activeGenerator;
                }
            }
        }
    }

    static bool IsBadGenerator(UMA.UMAGeneratorBase generator)
    {
        return brokenGenerators.Contains(generator) || IsEditorOnlyGenerator(generator);
    }

    static bool IsEditorOnlyGenerator(UMA.UMAGeneratorBase generator)
    {
        Transform root = generator.transform.root;
        return root.name == "UMAEditorContext" || (root.gameObject.hideFlags & HideFlags.DontSave) != 0;
    }

    /// <summary>Gives a generator that is missing its MeshCombiner or TextureMerge the ones it needs (so it can't
    /// build invisible bodies or throw), taking the TextureMerge from the active generator.</summary>
    static void RepairGenerator(UMA.UMAGeneratorBase generator, UMA.UMAGeneratorBase activeGenerator)
    {
        if (generator.textureMerge == null && activeGenerator != null && activeGenerator.textureMerge != null)
        {
            generator.textureMerge = activeGenerator.textureMerge;
        }
        if (generator.textureMerge == null)
        {
            GameObject prefab = Resources.Load<GameObject>("Prefabs/UMA_GLIB_Runtime");
            UMA.UMAGeneratorBase prefabGenerator = prefab != null ? prefab.GetComponentInChildren<UMA.UMAGeneratorBase>(true) : null;
            if (prefabGenerator != null)
            {
                generator.textureMerge = prefabGenerator.textureMerge;
            }
        }
        UMA.UMAGeneratorBuiltin builtin = generator as UMA.UMAGeneratorBuiltin;
        if (builtin != null && builtin.meshCombiner == null)
        {
            builtin.meshCombiner = builtin.GetComponent<UMA.UMAMeshCombiner>();
            if (builtin.meshCombiner == null)
            {
                builtin.meshCombiner = builtin.gameObject.AddComponent<UMA.UMADefaultMeshCombiner>();
            }
        }
    }

    /// <summary>
    /// A few seconds after the scene (re)loads, reports every UMA player's drawn mesh to the Console: whether the
    /// renderer is on, its mesh, its materials / shaders / main textures, where it is and whether the camera can see
    /// it. Used to find out why the players are invisible after Restart Play. Switches a renderer back on if it was
    /// left off.
    /// </summary>
    System.Collections.IEnumerator CheckPlayersVisible(int restartNumber)
    {
        yield return new WaitForSeconds(4f);
        Camera cam = Camera.main != null ? Camera.main : FindObjectOfType<Camera>();
        var report = new System.Text.StringBuilder();
        report.AppendLine("Player visibility check " + (restartNumber == 0 ? "(first load)" : "(after load " + restartNumber + ")") + ":");
        UMA.UMAContextBase activeContext = UMA.UMAContextBase.Instance;
        report.AppendLine("  UMA context: " + (activeContext == null ? "NONE" : activeContext.name + " (scene: " + activeContext.gameObject.scene.name + ")"));
        foreach (UMA.UMAContextBase context in Resources.FindObjectsOfTypeAll<UMA.UMAContextBase>())
        {
            report.AppendLine("    context found: " + context.name + ", scene=" + context.gameObject.scene.name + ", active=" + context.isActiveAndEnabled + ", hideFlags=" + context.hideFlags);
        }
        foreach (UMA.UMAGeneratorBase generator in Resources.FindObjectsOfTypeAll<UMA.UMAGeneratorBase>())
        {
            report.AppendLine("    generator found: " + generator.name + ", scene=" + generator.gameObject.scene.name + ", active=" + generator.isActiveAndEnabled + ", convertRenderTexture=" + generator.convertRenderTexture);
        }
        foreach (UMA.CharacterSystem.DynamicCharacterAvatar avatar in FindObjectsOfType<UMA.CharacterSystem.DynamicCharacterAvatar>())
        {
            SkinnedMeshRenderer[] renderers = avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            report.AppendLine("  " + avatar.name + " at " + avatar.transform.position + ", " + renderers.Length + " skinned renderer(s)");
            foreach (SkinnedMeshRenderer smr in renderers)
            {
                Mesh mesh = smr.sharedMesh;
                report.Append("    " + smr.name + ": enabled=" + smr.enabled + ", activeInHierarchy=" + smr.gameObject.activeInHierarchy
                    + ", layer=" + LayerMask.LayerToName(smr.gameObject.layer)
                    + ", cameraSeesLayer=" + (cam != null && (cam.cullingMask & (1 << smr.gameObject.layer)) != 0)
                    + ", mesh=" + (mesh == null ? "NONE" : mesh.name + " (" + mesh.vertexCount + " verts)")
                    + ", bounds center=" + smr.bounds.center + " size=" + smr.bounds.size
                    + ", isVisible=" + smr.isVisible + ", rootBone=" + (smr.rootBone == null ? "NONE" : smr.rootBone.name)
                    + ", bones=" + smr.bones.Length + ", materials:");
                foreach (Material material in smr.sharedMaterials)
                {
                    if (material == null)
                    {
                        report.Append(" [NULL]");
                        continue;
                    }
                    Texture main = material.HasProperty("_MainTex") ? material.GetTexture("_MainTex") : null;
                    string textureState = main is RenderTexture ? (((RenderTexture)main).IsCreated() ? " (render texture, created)" : " (render texture, NOT CREATED / lost)") : (main != null ? " (texture)" : "");
                    report.Append(" [" + material.name + textureState + ", queue=" + material.renderQueue
                        + (material.HasProperty("_Mode") ? ", mode=" + material.GetFloat("_Mode") : "")
                        + ", shader=" + (material.shader == null ? "NONE" : material.shader.name)
                        + ", supported=" + (material.shader != null && material.shader.isSupported)
                        + ", mainTex=" + (main == null ? "NONE" : main.name + " " + main.width + "x" + main.height)
                        + (material.HasProperty("_Color") ? ", color=" + material.GetColor("_Color") : "") + "]");
                }
                report.AppendLine();
                if (!smr.enabled && !avatar.hide)
                {
                    smr.enabled = true;
                    report.AppendLine("    -> renderer was off; switched it back on");
                }
            }
        }
        Debug.Log(report.ToString());
    }

    void Update()
    {
        Keyboard keyboard = Keyboard.current;
        bool restart = keyboard != null && keyboard.rKey.wasPressedThisFrame;
        foreach (Gamepad pad in Gamepad.all)
        {
            restart |= pad.selectButton.wasPressedThisFrame;
            if (interception && Time.unscaledTime - interceptionTime > 1f)
            {
                restart |= pad.startButton.wasPressedThisFrame || pad.buttonSouth.wasPressedThisFrame;
            }
        }
        if (restart)
        {
            RestartPlay();
        }
        if (keyboard != null && keyboard.tKey.wasPressedThisFrame)
        {
            SlowMotionTackles = !SlowMotionTackles;
            ShowBanner(SlowMotionTackles ? "SLOW-MO TACKLES ON (T)" : "SLOW-MO TACKLES OFF (T)");
            if (!SlowMotionTackles)
            {
                Time.timeScale = 1f;
            }
        }
    }

    void OnGUI()
    {
        MakeStyles();
        float w = Screen.width;
        float h = Screen.height;

        if (interception)
        {
            // Flash: red / gold, about three times a second.
            float flash = Mathf.PingPong((Time.unscaledTime - interceptionTime) * 3f, 1f);
            GUI.color = Color.Lerp(new Color(0.85f, 0.05f, 0.05f, 0.55f), new Color(1f, 0.8f, 0.1f, 0.55f), flash);
            GUI.DrawTexture(new Rect(0, 0, w, h), white);
            GUI.color = Color.white;
            GUI.Label(new Rect(0, h * 0.25f, w, h * 0.2f), "INTERCEPTION!", bigStyle);
            GUI.Label(new Rect(0, h * 0.42f, w, h * 0.08f), "The CB picked it off. Controls are off for this play.", bannerStyle);
            if (GUI.Button(new Rect(w * 0.5f - 180, h * 0.58f, 360, 80), "Restart Play", bigButtonStyle))
            {
                RestartPlay();
            }
            GUI.Label(new Rect(0, h * 0.58f + 90, w, 40), "or press R / Select / Start / A", bannerStyle);
            return;
        }

        if (banner != null && Time.unscaledTime - bannerTime < 3f)
        {
            GUI.Label(new Rect(0, h * 0.12f, w, h * 0.12f), banner, bigStyle);
        }
        if (GUI.Button(new Rect(w - 230, 12, 218, 44), "Restart Play (R)", buttonStyle))
        {
            RestartPlay();
        }
    }

    void MakeStyles()
    {
        if (bigStyle != null)
        {
            return;
        }
        white = Texture2D.whiteTexture;
        bigStyle = new GUIStyle(GUI.skin.label) { fontSize = 72, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        bigStyle.normal.textColor = Color.white;
        bannerStyle = new GUIStyle(GUI.skin.label) { fontSize = 26, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        bannerStyle.normal.textColor = Color.white;
        buttonStyle = new GUIStyle(GUI.skin.button) { fontSize = 20, fontStyle = FontStyle.Bold };
        bigButtonStyle = new GUIStyle(GUI.skin.button) { fontSize = 34, fontStyle = FontStyle.Bold };
    }
}
