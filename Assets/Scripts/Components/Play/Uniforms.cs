using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Team uniforms, jersey numbers and a look of his own for every player.
///
/// Every player wears the UMA NA football uniform, baked by UMA into one texture atlas per body. This takes that
/// atlas and makes each player his own copy of it:
///  - team colors: the uniform's navy (jersey, helmet, socks, belt) is repainted in the team color, keeping its
///    shading (Blue: navy with white numbers trimmed in gold; Red: a Texas crimson with white numbers);
///  - his number, front and back: a thin skinned decal mesh made from the jersey's own chest / back triangles and
///    following the same bones, carrying a texture of his number. (Painting the number into the atlas can't work:
///    the jersey's left and right halves share mirrored UVs, so the second digit came out reversed.)
///  - his skin tone (from a range, so the players don't all look alike).
/// Each player then gets his own material with that texture. (The UMA recipes are left alone.)
/// </summary>
public static class Uniforms
{
    public struct Team
    {
        public Color32 primary;   // replaces the navy
        public Color32 numbers;
        public Color32 numberTrim;
    }

    public static readonly Team Blue = new Team
    {
        primary = new Color32(22, 36, 72, 255),       // navy (the uniform's own navy, kept)
        numbers = new Color32(255, 255, 255, 255),    // white
        numberTrim = new Color32(255, 199, 44, 255),  // gold trim
    };

    public static readonly Team Red = new Team
    {
        primary = new Color32(170, 24, 40, 255),      // Texas crimson
        numbers = new Color32(255, 255, 255, 255),
        numberTrim = new Color32(30, 30, 30, 255),
    };

    // Per source atlas (texture + mesh): its pixels, which texels are navy / skin, and the jersey texels with their
    // spot on the chest.
    class Source
    {
        public int width, height;
        public Color32[] pixels;
        public int[] navy;
        public int[] skin;
        public readonly Dictionary<int, Color32[]> teamBase = new Dictionary<int, Color32[]>();
    }

    static readonly Dictionary<(Texture, Mesh), Source> sources = new Dictionary<(Texture, Mesh), Source>();
    static Texture2D digits;

    // Number sizes and where they sit, as fractions of his height; "below" is how far the number's centre is below
    // his shoulders, measured down his torso (so it stays on the chest when he crouches or leans).
    const float FrontNumberHeight = 0.095f, FrontNumberBelow = 0.105f;
    const float BackNumberHeight = 0.125f, BackNumberBelow = 0.095f;
    const float DigitWidth = 0.5f, DigitGap = 0.06f, NumberTrim = 0.05f;   // fractions of the number's height

    /// <summary>Dress a player: team colors, his number, skin tone (0 = darkest .. 1 = lightest). backNumberLower
    /// moves his back number further down his back (a fraction of his height) - for a player bent far over (the
    /// center over the ball), whose upper back folds away from view so the number would look too high.</summary>
    public static void Dress(GameObject player, Team team, int number, float skinTone, float backNumberLower = 0f)
    {
        SkinnedMeshRenderer body = null;
        foreach (SkinnedMeshRenderer smr in player.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr.sharedMesh != null && smr.sharedMaterial != null && smr.sharedMaterial.mainTexture != null)
            {
                body = smr;
                break;
            }
        }
        if (body == null)
        {
            Debug.LogWarning($"Uniforms: no body to dress on {player.name}.");
            return;
        }
        Texture atlas = body.sharedMaterial.mainTexture;
        Mesh mesh = body.sharedMesh;
        if (!sources.TryGetValue((atlas, mesh), out Source source) || source == null)
        {
            source = Build(player.transform, body, atlas);
            sources[(atlas, mesh)] = source;
        }
        if (source == null)
        {
            return;
        }

        int teamKey = team.primary.r << 16 | team.primary.g << 8 | team.primary.b;
        if (!source.teamBase.TryGetValue(teamKey, out Color32[] baseColors))
        {
            baseColors = (Color32[])source.pixels.Clone();
            foreach (int i in source.navy)
            {
                baseColors[i] = Recolor(source.pixels[i], team.primary);
            }
            source.teamBase[teamKey] = baseColors;
        }
        Color32[] colors = (Color32[])baseColors.Clone();

        // Skin tone: scale the skin texels' brightness (and warm the darker tones a little).
        float tone = Mathf.Lerp(0.42f, 1.05f, Mathf.Clamp01(skinTone));
        foreach (int i in source.skin)
        {
            Color32 c = colors[i];
            colors[i] = new Color32(
                (byte)Mathf.Clamp(c.r * tone * Mathf.Lerp(1.05f, 1f, skinTone), 0, 255),
                (byte)Mathf.Clamp(c.g * tone * Mathf.Lerp(0.92f, 1f, skinTone), 0, 255),
                (byte)Mathf.Clamp(c.b * tone * Mathf.Lerp(0.85f, 1f, skinTone), 0, 255), c.a);
        }


        Texture2D texture = new Texture2D(source.width, source.height, TextureFormat.RGBA32, true);
        texture.name = $"{player.name} #{number}";
        texture.SetPixels32(colors);
        texture.Apply(true, true);
        Material material = new Material(body.sharedMaterial) { name = texture.name };
        material.mainTexture = texture;
        Material[] materials = body.sharedMaterials;
        materials[0] = material;
        body.sharedMaterials = materials;

        AddNumbers(player.transform, body, number, team, backNumberLower);
    }

    /// <summary>Navy -> team color, keeping the shading (and the fabric detail).</summary>
    static Color32 Recolor(Color32 c, Color32 team)
    {
        // The uniform's navy is about (64, 68, 112); scale the team color by how light this texel is.
        float lum = (0.3f * c.r + 0.59f * c.g + 0.11f * c.b) / 72f;
        lum = Mathf.Clamp(lum, 0.2f, 2.2f);
        return new Color32((byte)Mathf.Clamp(team.r * lum, 0, 255), (byte)Mathf.Clamp(team.g * lum, 0, 255), (byte)Mathf.Clamp(team.b * lum, 0, 255), c.a);
    }

    static bool IsNavy(Color32 c)
    {
        Color.RGBToHSV(c, out float h, out float s, out float v);
        return h > 0.58f && h < 0.75f && s > 0.18f && v > 0.08f && v < 0.75f;
    }

    static bool IsSkin(Color32 c)
    {
        Color.RGBToHSV(c, out float h, out float s, out float v);
        return (h < 0.11f || h > 0.97f) && s > 0.18f && s < 0.75f && v > 0.25f && c.r > c.g && c.g >= c.b;
    }

    /// <summary>Reads the atlas, finds the navy / skin texels and the jersey's front and back number areas.</summary>
    static Source Build(Transform root, SkinnedMeshRenderer body, Texture atlas)
    {
        Source source = new Source { width = atlas.width, height = atlas.height };
        // Read the atlas (it may not be readable, or a render texture): through a temporary render texture.
        RenderTexture rt = RenderTexture.GetTemporary(atlas.width, atlas.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        RenderTexture previous = RenderTexture.active;
        Graphics.Blit(atlas, rt);
        RenderTexture.active = rt;
        Texture2D readable = new Texture2D(atlas.width, atlas.height, TextureFormat.RGBA32, false);
        readable.ReadPixels(new Rect(0, 0, atlas.width, atlas.height), 0, 0);
        readable.Apply();
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(rt);
        source.pixels = readable.GetPixels32();
        Object.Destroy(readable);

        var navy = new List<int>();
        var skin = new List<int>();
        for (int i = 0; i < source.pixels.Length; i++)
        {
            Color32 c = source.pixels[i];
            if (IsNavy(c)) navy.Add(i);
            else if (IsSkin(c)) skin.Add(i);
        }
        source.navy = navy.ToArray();
        source.skin = skin.ToArray();

        Debug.Log($"Uniforms: atlas {atlas.width}x{atlas.height} for {root.name}: {source.navy.Length} navy, {source.skin.Length} skin texels.");
        return source;
    }

    /// <summary>
    /// His number on the front and back of the jersey: the jersey triangles under each number, copied into a
    /// skinned mesh that follows his bones, pushed out a hair along their normals, with UVs laid out over the
    /// number (centred between his shoulders, read the right way round from in front / behind).
    /// </summary>
    static void AddNumbers(Transform root, SkinnedMeshRenderer body, int number, Team team, float backNumberLower)
    {
        Transform old = body.transform.Find("Jersey Numbers");
        if (old != null)
        {
            Object.Destroy(old.gameObject);
        }
        Mesh shared = body.sharedMesh;
        Vector3[] meshVertices = shared.vertices;
        Vector3[] meshNormals = shared.normals;
        BoneWeight[] weights = shared.boneWeights;
        int[] triangles = shared.GetTriangles(0);
        Mesh baked = new Mesh();
        body.BakeMesh(baked);
        Vector3[] vertices = baked.vertices;
        Vector3[] normals = baked.normals;
        Object.Destroy(baked);
        int count = meshVertices.Length;
        if (vertices.Length != count || normals.Length != count || meshNormals.Length != count || weights.Length != count)
        {
            Debug.LogWarning($"Uniforms: {root.name}'s body mesh doesn't match its baked pose; no numbers.");
            return;
        }

        float height = global::QB.MeasurePlayerHeight(root.gameObject);
        Animator animator = root.GetComponent<Animator>();
        if (animator == null) animator = root.GetComponentInChildren<Animator>();
        var x = new float[count];
        var along = new float[count];
        var facing = new float[count];
        if (!BindPoseFrame(root, body, animator, meshVertices, meshNormals, x, along, facing))
        {
            Debug.LogWarning($"Uniforms: couldn't find {root.name}'s bind pose; placing his numbers from his current pose.");
            PoseFrame(root, body, animator, height, vertices, normals, x, along, facing);
        }

        // The number texture (both sides use it, sized differently).
        string text = Mathf.Clamp(number, 0, 99).ToString();
        float numberWidth = text.Length * DigitWidth + (text.Length - 1) * DigitGap;   // in number heights
        float pad = NumberTrim + 0.04f;
        float boxW = numberWidth + 2f * pad, boxH = 1f + 2f * pad;
        Texture2D texture = NumberTexture(text, numberWidth, pad, boxW, boxH, team);
        if (texture == null)
        {
            return;
        }

        var newVertices = new List<Vector3>();
        var newNormals = new List<Vector3>();
        var newWeights = new List<BoneWeight>();
        var newUVs = new List<Vector2>();
        var newTriangles = new List<int>();
        float push = 0.004f * shared.bounds.size.magnitude;
        for (int side = 0; side < 2; side++)
        {
            bool front = side == 0;
            float h = front ? FrontNumberHeight : BackNumberHeight;
            float centreAlong = -(front ? FrontNumberBelow : BackNumberBelow + backNumberLower);
            float halfW = 0.5f * boxW * h, halfH = 0.5f * boxH * h;
            for (int k = 0; k + 2 < triangles.Length; k += 3)
            {
                int a = triangles[k], b = triangles[k + 1], c = triangles[k + 2];
                float f = (facing[a] + facing[b] + facing[c]) / 3f;
                if (front ? f < 0.3f : f > -0.3f) continue;
                float cx = (x[a] + x[b] + x[c]) / 3f, ca = (along[a] + along[b] + along[c]) / 3f - centreAlong;
                if (Mathf.Abs(cx) > halfW + 0.015f || Mathf.Abs(ca) > halfH + 0.015f) continue;
                foreach (int v in new[] { a, b, c })
                {
                    // Seen from in front his right is on the viewer's left; from behind his right is on their right.
                    float acrossView = front ? -x[v] : x[v];
                    newTriangles.Add(newVertices.Count);
                    newVertices.Add(meshVertices[v] + meshNormals[v] * push);
                    newNormals.Add(meshNormals[v]);
                    newWeights.Add(weights[v]);
                    newUVs.Add(new Vector2(acrossView / (boxW * h) + 0.5f, (along[v] - centreAlong) / (boxH * h) + 0.5f));
                }
            }
        }
        if (newTriangles.Count == 0)
        {
            Debug.LogWarning($"Uniforms: found no jersey under {root.name}'s numbers.");
            return;
        }

        Mesh mesh = new Mesh { name = $"{root.name} #{number} numbers" };
        if (newVertices.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        mesh.SetVertices(newVertices);
        mesh.SetNormals(newNormals);
        mesh.SetUVs(0, newUVs);
        mesh.boneWeights = newWeights.ToArray();
        mesh.bindposes = shared.bindposes;
        mesh.SetTriangles(newTriangles, 0);
        mesh.RecalculateBounds();

        GameObject decal = new GameObject("Jersey Numbers");
        decal.layer = body.gameObject.layer;
        decal.transform.SetParent(body.transform, false);
        SkinnedMeshRenderer renderer = decal.AddComponent<SkinnedMeshRenderer>();
        renderer.bones = body.bones;
        renderer.rootBone = body.rootBone;
        renderer.sharedMesh = mesh;
        renderer.updateWhenOffscreen = true;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.sharedMaterial = NumberMaterial(texture, body.sharedMaterial);
    }

    /// <summary>Fallback: the number frame from his current pose (only used if his bones can't be found in the
    /// mesh's bind pose).</summary>
    static void PoseFrame(Transform root, SkinnedMeshRenderer body, Animator animator, float height, Vector3[] vertices, Vector3[] normals,
        float[] x, float[] along, float[] facing)
    {
        int count = vertices.Length;

        // His torso frame: across (his right), up (hips -> shoulders) and out of his chest, centred between his
        // shoulders. (UMA's "Left" / "Right" bones can be on the other side, so the side comes from his toes.)
        Vector3 toes = Vector3.ProjectOnPlane(TackledPose.ToesForward(animator, root), Vector3.up).normalized;
        if (toes.sqrMagnitude < 1e-4f) toes = Vector3.ProjectOnPlane(root.forward, Vector3.up).normalized;
        Vector3 right = Vector3.Cross(Vector3.up, toes);
        Vector3 up = Vector3.up;
        Vector3 center = root.position + Vector3.up * 0.81f * height;
        Transform armA = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.LeftUpperArm) : null;
        Transform armB = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.RightUpperArm) : null;
        Transform hips = animator != null && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Hips) : null;
        if (armA != null && armB != null)
        {
            center = 0.5f * (armA.position + armB.position);
            Vector3 across = armB.position - armA.position;
            if (Vector3.Dot(across, right) < 0f) across = -across;
            if (hips != null && (center - hips.position).sqrMagnitude > 1e-6f)
            {
                up = (center - hips.position).normalized;
            }
            across = Vector3.ProjectOnPlane(across, up);
            if (across.sqrMagnitude > 1e-6f) right = across.normalized;
        }
        Vector3 outward = Vector3.Cross(right, up).normalized;   // out of his chest
        right = Vector3.Cross(up, outward).normalized;

        // Baked vertices to world (the bake may or may not include the transform's scale: fit them to his height).
        Transform t = body.transform;
        float minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < count; i++)
        {
            float vy = (t.rotation * vertices[i]).y;
            minY = Mathf.Min(minY, vy);
            maxY = Mathf.Max(maxY, vy);
        }
        float bakedHeight = maxY - minY;
        // (BakeMesh may leave out the transform's scale: then scale by it - whichever is nearer his height.)
        float scaleFix = 1f;
        float lossy = Mathf.Abs(t.lossyScale.y);
        if (bakedHeight > 1e-5f && lossy > 1e-5f
            && Mathf.Abs(Mathf.Log(bakedHeight * lossy / height)) < Mathf.Abs(Mathf.Log(bakedHeight / height)))
        {
            scaleFix = lossy;
        }
        for (int i = 0; i < count; i++)
        {
            Vector3 d = t.position + t.rotation * (vertices[i] * scaleFix) - center;
            x[i] = Vector3.Dot(d, right) / height;
            along[i] = Vector3.Dot(d, up) / height;
            facing[i] = Vector3.Dot(t.rotation * normals[i], outward);
        }

    }

    /// <summary>
    /// The number frame in the body mesh's own bind pose (the standing T-pose it was built in), so the numbers land
    /// in the same place on every body however he's standing - crouched, bent over or upright. Across = his right,
    /// along = up his torso from between his shoulders, both as fractions of his standing height; facing = how
    /// much each vertex faces out of his chest.
    /// </summary>
    static int BoneIndex(Transform[] bones, Transform bone)
    {
        int index = System.Array.IndexOf(bones, bone);
        if (index >= 0) return index;
        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i] != null && bones[i].name == bone.name) return i;
        }
        return -1;
    }

    static bool BindPoseFrame(Transform root, SkinnedMeshRenderer body, Animator animator, Vector3[] vertices, Vector3[] normals,
        float[] x, float[] along, float[] facing)
    {
        if (animator == null || !animator.isHuman) return false;
        Transform armA = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        Transform armB = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
        Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        if (armA == null || armB == null || hips == null) return false;
        Transform[] bones = body.bones;
        Matrix4x4[] bindposes = body.sharedMesh.bindposes;
        int ia = BoneIndex(bones, armA), ib = BoneIndex(bones, armB), ih = BoneIndex(bones, hips);
        if (ia < 0 || ib < 0 || ih < 0 || ia >= bindposes.Length || ib >= bindposes.Length || ih >= bindposes.Length) return false;

        // Which arm is his right: from where they are now against his toes (UMA's names can be swapped).
        Vector3 toes = Vector3.ProjectOnPlane(TackledPose.ToesForward(animator, root), Vector3.up).normalized;
        if (toes.sqrMagnitude < 1e-4f) toes = Vector3.ProjectOnPlane(root.forward, Vector3.up).normalized;
        bool bIsRight = Vector3.Dot(armB.position - armA.position, Vector3.Cross(Vector3.up, toes)) > 0f;

        Vector3 a = bindposes[ia].inverse.MultiplyPoint3x4(Vector3.zero);
        Vector3 b = bindposes[ib].inverse.MultiplyPoint3x4(Vector3.zero);
        Vector3 h = bindposes[ih].inverse.MultiplyPoint3x4(Vector3.zero);
        Vector3 center = 0.5f * (a + b);
        Vector3 up = center - h;
        Vector3 right = bIsRight ? b - a : a - b;
        if (up.sqrMagnitude < 1e-10f || right.sqrMagnitude < 1e-10f) return false;
        up.Normalize();
        right = Vector3.ProjectOnPlane(right, up).normalized;
        Vector3 outward = Vector3.Cross(right, up).normalized;

        // His standing height in mesh units: the mesh's extent along his torso's up.
        float lo = float.MaxValue, hi = float.MinValue;
        for (int i = 0; i < vertices.Length; i++)
        {
            float u = Vector3.Dot(vertices[i], up);
            lo = Mathf.Min(lo, u);
            hi = Mathf.Max(hi, u);
        }
        float height = hi - lo;
        if (height < 1e-6f) return false;
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 d = vertices[i] - center;
            x[i] = Vector3.Dot(d, right) / height;
            along[i] = Vector3.Dot(d, up) / height;
            facing[i] = Vector3.Dot(normals[i], outward);
        }
        return true;
    }

    /// <summary>The number's digits (with their trim) on a transparent background. Box is boxW x boxH number
    /// heights; the digits start pad in from the left and bottom.</summary>
    static Texture2D NumberTexture(string text, float numberWidth, float pad, float boxW, float boxH, Team team)
    {
        Texture2D font = Digits();
        if (font == null)
        {
            Debug.LogWarning("Uniforms: Resources/JerseyDigits is missing; no numbers.");
            return null;
        }
        int texH = 160;
        int texW = Mathf.Max(8, Mathf.RoundToInt(texH * boxW / boxH));
        int cellW = font.width / 10, cellH = font.height;
        var pixels = new Color32[texW * texH];
        Color32 clear = new Color32(team.numberTrim.r, team.numberTrim.g, team.numberTrim.b, 0);
        for (int py = 0; py < texH; py++)
        {
            for (int px = 0; px < texW; px++)
            {
                float a = (px + 0.5f) / texW * boxW - pad;   // across the number, in number heights
                float b = (py + 0.5f) / texH * boxH - pad;   // up the number
                float best = 0f, bestTrim = 0f;
                for (int d = 0; d < text.Length; d++)
                {
                    float left = d * (DigitWidth + DigitGap);
                    int digit = text[d] - '0';
                    best = Mathf.Max(best, Sample(font, digit, cellW, cellH, (a - left) / DigitWidth, b));
                    for (int k = 0; k < 12 && bestTrim < 0.99f; k++)
                    {
                        float ang = k * Mathf.PI / 6f;
                        bestTrim = Mathf.Max(bestTrim, Sample(font, digit, cellW, cellH,
                            (a + Mathf.Cos(ang) * NumberTrim - left) / DigitWidth, b + Mathf.Sin(ang) * NumberTrim));
                    }
                }
                float alpha = Mathf.Max(best, bestTrim);
                if (alpha <= 0.01f)
                {
                    pixels[py * texW + px] = clear;
                    continue;
                }
                Color32 c = Color32.Lerp(team.numberTrim, team.numbers, best);
                c.a = (byte)Mathf.RoundToInt(alpha * 255f);
                pixels[py * texW + px] = c;
            }
        }
        Texture2D texture = new Texture2D(texW, texH, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = "Number " + text };
        texture.SetPixels32(pixels);
        texture.Apply(true, true);
        return texture;
    }

    static Material NumberMaterial(Texture2D texture, Material bodyMaterial)
    {
        Shader shader = Shader.Find("Standard");
        Material material;
        if (shader != null)
        {
            material = new Material(shader);
            material.SetFloat("_Mode", 1f);   // Cutout
            material.SetFloat("_Cutoff", 0.5f);
            material.SetFloat("_Glossiness", 0.2f);
            material.SetFloat("_Metallic", 0f);
            material.SetOverrideTag("RenderType", "TransparentCutout");
            material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
            material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.Zero);
            material.SetInt("_ZWrite", 1);
            material.EnableKeyword("_ALPHATEST_ON");
            material.DisableKeyword("_ALPHABLEND_ON");
            material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
        }
        else
        {
            material = new Material(bodyMaterial);
            Debug.LogWarning("Uniforms: the Standard shader isn't available; the numbers may show a box around them.");
        }
        material.mainTexture = texture;
        material.name = texture.name;
        return material;
    }

    static Texture2D Digits()
    {
        if (digits == null)
        {
            TextAsset png = Resources.Load<TextAsset>("JerseyDigits");
            if (png != null)
            {
                digits = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                digits.LoadImage(png.bytes);
            }
        }
        return digits;
    }

    static float Sample(Texture2D font, int digit, int cellW, int cellH, float u, float v)
    {
        if (u < 0f || u > 1f || v < 0f || v > 1f) return 0f;
        return font.GetPixelBilinear((digit + u) * cellW / (float)font.width, v).a;
    }
}
