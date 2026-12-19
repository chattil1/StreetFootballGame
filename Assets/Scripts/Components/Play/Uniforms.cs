using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Team uniforms, jersey numbers and a look of his own for every player.
///
/// Every player wears the UMA NA football uniform, baked by UMA into one texture atlas per body. This takes that
/// atlas and makes each player his own copy of it:
///  - team colors: the uniform's navy (jersey, helmet, socks, belt) is repainted in the team color, keeping its
///    shading (Blue: navy with white numbers trimmed in gold; Red: a Texas crimson with white numbers);
///  - his number, front and back, painted onto the jersey (block digits, found on the jersey from the body's own
///    mesh - which texels are on the front / back of the chest - so they sit right and aren't mirrored);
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
        public readonly List<NumberTexel> front = new List<NumberTexel>();
        public readonly List<NumberTexel> back = new List<NumberTexel>();
        public readonly Dictionary<int, Color32[]> teamBase = new Dictionary<int, Color32[]>();
    }

    struct NumberTexel
    {
        public int index;
        public float x, y;   // across the chest (his right = +) and height, fractions of his height
    }

    static readonly Dictionary<(Texture, Mesh), Source> sources = new Dictionary<(Texture, Mesh), Source>();
    static Texture2D digits;

    const float FrontNumberHeight = 0.115f, FrontNumberCenter = 0.635f;
    const float BackNumberHeight = 0.15f, BackNumberCenter = 0.655f;

    /// <summary>Dress a player: team colors, his number, skin tone (0 = darkest .. 1 = lightest).</summary>
    public static void Dress(GameObject player, Team team, int number, float skinTone)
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

        PaintNumber(colors, source.front, number, FrontNumberHeight, FrontNumberCenter, true, team);
        PaintNumber(colors, source.back, number, BackNumberHeight, BackNumberCenter, false, team);

        Texture2D texture = new Texture2D(source.width, source.height, TextureFormat.RGBA32, true);
        texture.name = $"{player.name} #{number}";
        texture.SetPixels32(colors);
        texture.Apply(true, true);
        Material material = new Material(body.sharedMaterial) { name = texture.name };
        material.mainTexture = texture;
        Material[] materials = body.sharedMaterials;
        materials[0] = material;
        body.sharedMaterials = materials;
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

        // The jersey number areas, from the body's mesh in its current pose.
        Mesh baked = new Mesh();
        body.BakeMesh(baked);
        Vector3[] vertices = baked.vertices;
        Vector3[] normals = baked.normals;
        Vector2[] uvs = body.sharedMesh.uv;
        int[] triangles = body.sharedMesh.GetTriangles(0);
        Object.Destroy(baked);
        if (uvs == null || uvs.Length != vertices.Length)
        {
            Debug.LogWarning("Uniforms: body mesh has no matching UVs; no numbers.");
            return source;
        }
        Animator animator = root.GetComponent<Animator>();
        Vector3 forward = Vector3.ProjectOnPlane(TackledPose.ToesForward(animator, root), Vector3.up).normalized;
        if (forward.sqrMagnitude < 1e-4f) forward = Vector3.ProjectOnPlane(root.forward, Vector3.up).normalized;
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        float height = global::QB.MeasurePlayerHeight(root.gameObject);
        Transform t = body.transform;
        int count = vertices.Length;
        // The baked vertices may or may not include the transform's scale: scale them to his measured height.
        float minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < count; i++)
        {
            float vy = (t.rotation * vertices[i]).y;
            minY = Mathf.Min(minY, vy);
            maxY = Mathf.Max(maxY, vy);
        }
        float scaleFix = maxY - minY > 1e-5f ? height / (maxY - minY) : 1f;
        var x = new float[count];
        var y = new float[count];
        var facing = new float[count];
        Vector3 center = root.position;
        for (int i = 0; i < count; i++)
        {
            Vector3 world = t.position + t.rotation * (vertices[i] * scaleFix);
            Vector3 n = t.rotation * normals[i];
            x[i] = Vector3.Dot(world - center, right) / height;
            y[i] = ((t.rotation * vertices[i]).y - minY) * scaleFix / height;
            facing[i] = Vector3.Dot(n, forward);
        }
        // Chest centre line (the jersey may not be centred on his root exactly): middle of the torso vertices.
        float sumX = 0f;
        int torso = 0;
        for (int i = 0; i < count; i++)
        {
            if (y[i] > 0.55f && y[i] < 0.75f && Mathf.Abs(x[i]) < 0.2f)
            {
                sumX += x[i];
                torso++;
            }
        }
        float midX = torso > 0 ? sumX / torso : 0f;
        var seen = new HashSet<int>();
        for (int k = 0; k + 2 < triangles.Length; k += 3)
        {
            int a = triangles[k], b = triangles[k + 1], c = triangles[k + 2];
            float f = (facing[a] + facing[b] + facing[c]) / 3f;
            bool front = f > 0.35f, back = f < -0.35f;
            if (!front && !back) continue;
            float numberCenter = front ? FrontNumberCenter : BackNumberCenter;
            float numberHeight = front ? FrontNumberHeight : BackNumberHeight;
            float maxX = 0.6f * numberHeight * 1.3f + 0.02f;
            bool near = true;
            foreach (int v in new[] { a, b, c })
            {
                if (Mathf.Abs(x[v] - midX) > maxX + 0.03f || Mathf.Abs(y[v] - numberCenter) > 0.5f * numberHeight + 0.03f) near = false;
            }
            if (!near) continue;
            Rasterize(source, uvs[a], uvs[b], uvs[c], x[a] - midX, x[b] - midX, x[c] - midX, y[a], y[b], y[c], front ? source.front : source.back, seen);
        }
        Debug.Log($"Uniforms: atlas {atlas.width}x{atlas.height} for {root.name}: {source.navy.Length} navy, {source.skin.Length} skin texels; number area {source.front.Count} front / {source.back.Count} back texels.");
        return source;
    }

    static void Rasterize(Source s, Vector2 ua, Vector2 ub, Vector2 uc, float xa, float xb, float xc, float ya, float yb, float yc, List<NumberTexel> into, HashSet<int> seen)
    {
        Vector2 pa = new Vector2(ua.x * s.width - 0.5f, ua.y * s.height - 0.5f);
        Vector2 pb = new Vector2(ub.x * s.width - 0.5f, ub.y * s.height - 0.5f);
        Vector2 pc = new Vector2(uc.x * s.width - 0.5f, uc.y * s.height - 0.5f);
        int minX = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(pa.x, Mathf.Min(pb.x, pc.x))));
        int maxX = Mathf.Min(s.width - 1, Mathf.CeilToInt(Mathf.Max(pa.x, Mathf.Max(pb.x, pc.x))));
        int minY = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(pa.y, Mathf.Min(pb.y, pc.y))));
        int maxY = Mathf.Min(s.height - 1, Mathf.CeilToInt(Mathf.Max(pa.y, Mathf.Max(pb.y, pc.y))));
        float area = (pb.x - pa.x) * (pc.y - pa.y) - (pc.x - pa.x) * (pb.y - pa.y);
        if (Mathf.Abs(area) < 1e-6f || (maxX - minX) * (maxY - minY) > 200000) return;
        for (int py = minY; py <= maxY; py++)
        {
            for (int px = minX; px <= maxX; px++)
            {
                float w0 = ((pb.x - px) * (pc.y - py) - (pc.x - px) * (pb.y - py)) / area;
                float w1 = ((pc.x - px) * (pa.y - py) - (pa.x - px) * (pc.y - py)) / area;
                float w2 = 1f - w0 - w1;
                if (w0 < -0.01f || w1 < -0.01f || w2 < -0.01f) continue;
                int index = py * s.width + px;
                if (!seen.Add(index)) continue;
                into.Add(new NumberTexel { index = index, x = w0 * xa + w1 * xb + w2 * xc, y = w0 * ya + w1 * yb + w2 * yc });
            }
        }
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

    /// <summary>Paints the number (1 or 2 block digits) over the number texels, with a thin trim.</summary>
    static void PaintNumber(Color32[] colors, List<NumberTexel> texels, int number, float numberHeight, float center, bool front, Team team)
    {
        Texture2D font = Digits();
        if (font == null || texels.Count == 0)
        {
            return;
        }
        string text = Mathf.Clamp(number, 0, 99).ToString();
        float digitWidth = numberHeight * 0.58f;        // one digit (the glyph cells are 128 x 200)
        float gap = numberHeight * 0.06f;
        float totalWidth = text.Length * digitWidth + (text.Length - 1) * gap;
        float trim = numberHeight * 0.05f;
        int cellW = font.width / 10, cellH = font.height;
        foreach (NumberTexel n in texels)
        {
            // Across the number as seen by someone looking at it: from the front his right side is on their left.
            float across = (front ? -n.x : n.x) + 0.5f * totalWidth;
            float up = n.y - (center - 0.5f * numberHeight);
            float best = 0f, bestTrim = 0f;
            for (int d = 0; d < text.Length; d++)
            {
                float left = d * (digitWidth + gap);
                int digit = text[d] - '0';
                best = Mathf.Max(best, Sample(font, digit, cellW, cellH, (across - left) / digitWidth, up / numberHeight));
                // Trim: the glyph grown a little (sampled around the texel).
                for (int k = 0; k < 8 && bestTrim < 0.99f; k++)
                {
                    float ang = k * Mathf.PI / 4f;
                    float ox = Mathf.Cos(ang) * trim, oy = Mathf.Sin(ang) * trim;
                    bestTrim = Mathf.Max(bestTrim, Sample(font, digit, cellW, cellH, (across + ox - left) / digitWidth, (up + oy) / numberHeight));
                }
            }
            if (best <= 0.01f && bestTrim <= 0.01f) continue;
            Color32 c = colors[n.index];
            Color32 withTrim = Color32.Lerp(c, team.numberTrim, bestTrim);
            colors[n.index] = Color32.Lerp(withTrim, team.numbers, best);
        }
    }

    static float Sample(Texture2D font, int digit, int cellW, int cellH, float u, float v)
    {
        if (u < 0f || u > 1f || v < 0f || v > 1f) return 0f;
        return font.GetPixelBilinear((digit + u) * cellW / (float)font.width, v).a;
    }
}
