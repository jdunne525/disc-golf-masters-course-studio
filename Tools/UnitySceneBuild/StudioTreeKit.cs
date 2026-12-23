using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

// A C# port of GlideLine Studio's tree kit (src/three/treeKit.ts): the hand-built shapes Studio
// grows when ez-tree is absent - a branching skeleton of tapered bark tubes, leaf-cluster cards
// gathered at the branch tips and over the crown's shell, the drawn leaf/needle/bark atlases, the
// crown shading (each card lit from where it sits) and the per-tree foliage tint. Same code, same
// numbers, so the trees are Studio's models rather than a lookalike.
public static class StudioTreeKit
{
    public sealed class Buf
    {
        public List<Vector3> Pos = new List<Vector3>();
        public List<Vector3> Nor = new List<Vector3>();
        public List<Vector2> Uv = new List<Vector2>();
        public List<Color> Col = new List<Color>();
        public List<int> Idx = new List<int>();

        public int Vert(Vector3 p, Vector3 n, float u, float v, float c)
        {
            Pos.Add(p);
            Nor.Add(n);
            Uv.Add(new Vector2(u, v));
            Col.Add(new Color(c, c, c, 1f));
            return Pos.Count - 1;
        }

        public Mesh ToMesh(string name)
        {
            var m = new Mesh { name = name };
            m.vertices = Pos.ToArray();
            m.normals = Nor.ToArray();
            m.uv = Uv.ToArray();
            m.colors = Col.ToArray();
            m.triangles = Idx.ToArray();
            m.RecalculateBounds();
            return m;
        }
    }

    public static Func<float> Seeded(int seed)
    {
        long s = seed == 0 ? 1 : seed;
        return () =>
        {
            s = (s * 16807) % 2147483647;
            return (float)s / 2147483647f;
        };
    }

    public static float Smooth(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    // ---- geometry builders (treeKit.ts) ----

    public static void Tube(Buf b, Vector3 a, Vector3 e, float ra, float rb, int sides, float shadeA, float shadeB)
    {
        Vector3 dir = e - a;
        float len = dir.magnitude;
        if (len < 1e-5f) return;
        dir.Normalize();
        Vector3 side = Mathf.Abs(dir.y) < 0.95f
            ? Vector3.Cross(Vector3.up, dir).normalized
            : Vector3.Cross(Vector3.right, dir).normalized;
        Vector3 up = Vector3.Cross(dir, side).normalized;
        int base0 = b.Pos.Count;
        for (int ring = 0; ring < 2; ring++)
        {
            Vector3 c = ring == 1 ? e : a;
            float rr = ring == 1 ? rb : ra;
            for (int i = 0; i <= sides; i++)
            {
                float t = (float)i / sides * Mathf.PI * 2f;
                Vector3 n = side * Mathf.Cos(t) + up * Mathf.Sin(t);
                b.Vert(c + n * rr, n, (float)i / sides, ring == 1 ? len * 6f : 0f, ring == 1 ? shadeB : shadeA);
            }
        }
        for (int i = 0; i < sides; i++)
        {
            int p = base0 + i, q = base0 + sides + 1 + i;
            b.Idx.Add(p); b.Idx.Add(q); b.Idx.Add(p + 1);
            b.Idx.Add(p + 1); b.Idx.Add(q); b.Idx.Add(q + 1);
        }
    }

    public static void Card(Buf b, Vector3 p, Vector3 facing, float size, float spin, Vector3 normal, float shade, int cell)
    {
        Vector3 n = facing.normalized;
        Vector3 t1 = (Mathf.Abs(n.y) < 0.95f
            ? Vector3.Cross(Vector3.up, n)
            : Vector3.Cross(Vector3.right, n)).normalized;
        Vector3 t2 = Vector3.Cross(n, t1).normalized;
        float c = Mathf.Cos(spin), s = Mathf.Sin(spin);
        Vector3 ax = (t1 * c + t2 * s) * (size / 2f);
        Vector3 ay = (t2 * c - t1 * s) * (size / 2f);
        // the species-sprite atlas is a 4x4 grid: a card spans exactly one cell so no quad ever
        // straddles two sprites and picks up their flat fill margins
        float u0 = (cell % 4) * 0.25f, v0 = (cell / 4) * 0.25f;
        int base0 = b.Pos.Count;
        b.Vert(p - ax - ay, normal, u0, v0, shade * 0.9f);
        b.Vert(p + ax - ay, normal, u0 + 0.25f, v0, shade * 0.9f);
        b.Vert(p + ax + ay, normal, u0 + 0.25f, v0 + 0.25f, shade);
        b.Vert(p - ax + ay, normal, u0, v0 + 0.25f, shade);
        b.Idx.Add(base0); b.Idx.Add(base0 + 1); b.Idx.Add(base0 + 2);
        b.Idx.Add(base0); b.Idx.Add(base0 + 2); b.Idx.Add(base0 + 3);
    }

    // ---- drawn atlases (treeKit.ts getLeafAtlas / getNeedleAtlas / getBark) ----

    static void StampDisc(Color[] px, int w, int h, float cx, float cy, float rad, Color col)
    {
        int r = (int)Mathf.Ceil(rad);
        for (int y = (int)cy - r; y <= (int)cy + r; y++)
        {
            for (int x = (int)cx - r; x <= (int)cx + r; x++)
            {
                if (x < 0 || y < 0 || x >= w || y >= h) continue;
                float dx = x - cx, dy = y - cy;
                if (dx * dx + dy * dy <= rad * rad) px[y * w + x] = col;
            }
        }
    }

    static void StampLine(Color[] px, int w, int h, float x0, float y0, float x1, float y1, float rad, Color col)
    {
        float span = Mathf.Max(Mathf.Abs(x1 - x0), Mathf.Abs(y1 - y0));
        int steps = Mathf.Max(1, (int)(span * 2f));
        for (int i = 0; i <= steps; i++)
        {
            float t = (float)i / steps;
            StampDisc(px, w, h, x0 + (x1 - x0) * t, y0 + (y1 - y0) * t, rad, col);
        }
    }

    static void AddCubic(List<Vector2> poly, Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3)
    {
        for (int i = 0; i <= 10; i++)
        {
            float t = i / 10f, u = 1f - t;
            poly.Add(u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3);
        }
    }

    static bool PointInPoly(float x, float y, List<Vector2> poly)
    {
        bool inside = false;
        int n = poly.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            if ((poly[i].y > y) != (poly[j].y > y) &&
                x < (poly[j].x - poly[i].x) * (y - poly[i].y) / (poly[j].y - poly[i].y) + poly[i].x)
            {
                inside = !inside;
            }
        }
        return inside;
    }

    // One leaf: Studio's two cubic curves, rasterised with its three-stop gradient across the blade.
    static void FillLeaf(Color[] px, int W, float lx, float ly, float rot, float len, float w,
        Color c0, Color c1, Color c2)
    {
        var poly = new List<Vector2>();
        AddCubic(poly, new Vector2(0f, 0f), new Vector2(w, -len * 0.22f), new Vector2(w * 0.75f, -len * 0.78f), new Vector2(0f, -len));
        AddCubic(poly, new Vector2(0f, -len), new Vector2(-w * 0.75f, -len * 0.78f), new Vector2(-w, -len * 0.22f), new Vector2(0f, 0f));
        float cr = Mathf.Cos(rot), sr = Mathf.Sin(rot);
        float minx = 1e9f, maxx = -1e9f, miny = 1e9f, maxy = -1e9f;
        foreach (var p in poly)
        {
            float rx = p.x * cr - p.y * sr, ry = p.x * sr + p.y * cr;
            minx = Mathf.Min(minx, rx); maxx = Mathf.Max(maxx, rx);
            miny = Mathf.Min(miny, ry); maxy = Mathf.Max(maxy, ry);
        }
        int x0 = Mathf.Max(0, (int)Mathf.Floor(lx + minx)), x1 = Mathf.Min(W - 1, (int)Mathf.Ceil(lx + maxx));
        int y0 = Mathf.Max(0, (int)Mathf.Floor(ly + miny)), y1 = Mathf.Min(W - 1, (int)Mathf.Ceil(ly + maxy));
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                float dx = x - lx, dy = y - ly;
                float ux = dx * cr + dy * sr;
                float uy = -dx * sr + dy * cr;
                if (!PointInPoly(ux, uy, poly)) continue;
                float t = Mathf.Clamp01((ux + w) / (2f * w));
                Color col = t < 0.5f
                    ? Color.Lerp(c0, c1, t * 2f)
                    : Color.Lerp(c1, c2, (t - 0.5f) * 2f);
                px[y * W + x] = col;
            }
        }
    }

    public static Texture2D LeafAtlas()
    {
        const int S = 512;
        int W = S * 2;
        var px = new Color[W * W];
        for (int i = 0; i < px.Length; i++) px[i] = new Color(0f, 0f, 0f, 0f);
        var twigCol = new Color(84f / 255f, 72f / 255f, 56f / 255f, 1f);
        for (int cell = 0; cell < 4; cell++)
        {
            int ox = (cell % 2) * S, oy = (cell / 2) * S;
            var rnd = Seeded(101 + cell * 977);
            float cx = ox + S * 0.5f;
            var tx = new List<float>(); var ty = new List<float>();
            var ex = new List<float>(); var ey = new List<float>();
            int n = 7 + (int)(rnd() * 3);
            for (int i = 0; i < n; i++)
            {
                float a = -Mathf.PI / 2f + ((float)i / (n - 1) - 0.5f) * 2.6f + (rnd() - 0.5f) * 0.3f;
                float len = S * (0.36f + rnd() * 0.12f);
                float x = cx + (rnd() - 0.5f) * 30f, y = oy + S * 0.95f;
                tx.Add(x); ty.Add(y);
                ex.Add(x + Mathf.Cos(a) * len); ey.Add(y + Mathf.Sin(a) * len);
                for (float k = 0.3f; k < 0.95f; k += 0.2f + rnd() * 0.1f)
                {
                    float bx = x + Mathf.Cos(a) * len * k, by = y + Mathf.Sin(a) * len * k;
                    float side = rnd() < 0.5f ? -1f : 1f;
                    float b = a + side * (0.5f + rnd() * 0.4f);
                    float bl = len * (0.22f + rnd() * 0.15f);
                    tx.Add(bx); ty.Add(by);
                    ex.Add(bx + Mathf.Cos(b) * bl); ey.Add(by + Mathf.Sin(b) * bl);
                }
            }
            for (int i = 0; i < tx.Count; i++)
            {
                StampLine(px, W, W, tx[i], ty[i], ex[i], ey[i], 1.25f, twigCol);
            }
            var leaves = new List<float[]>(); // x, y, angle, scale
            for (int i = 0; i < tx.Count; i++)
            {
                float a = Mathf.Atan2(ey[i] - ty[i], ex[i] - tx[i]);
                float len = Mathf.Sqrt((ex[i] - tx[i]) * (ex[i] - tx[i]) + (ey[i] - ty[i]) * (ey[i] - ty[i]));
                for (float k = 0.15f; k <= 1.0001f; k += 18f / len)
                {
                    for (int s = -1; s <= 1; s += 2)
                    {
                        leaves.Add(new float[]
                        {
                            tx[i] + (ex[i] - tx[i]) * k, ty[i] + (ey[i] - ty[i]) * k,
                            a + s * (0.5f + rnd() * 0.7f), 0.8f + rnd() * 0.45f
                        });
                    }
                }
                for (int k = 0; k < 5; k++)
                {
                    leaves.Add(new float[]
                    {
                        ex[i] + (rnd() - 0.5f) * 14f, ey[i] + (rnd() - 0.5f) * 14f,
                        a + (rnd() - 0.5f) * 2.2f, 0.85f + rnd() * 0.35f
                    });
                }
            }
            // back to front: leaves lower in the spray drawn first
            leaves.Sort((p, q) => (int)(q[1] - p[1]));
            foreach (var l in leaves)
            {
                float len = 30f * l[3], w = 12f * l[3];
                float inner = Mathf.Min(1f, Mathf.Sqrt(
                    (l[0] - cx) * (l[0] - cx) + (l[1] - (oy + S * 0.55f)) * (l[1] - (oy + S * 0.55f))) / (S * 0.45f));
                float lum = (0.62f + rnd() * 0.34f) * (0.8f + 0.2f * inner) + (rnd() < 0.12f ? 0.08f : 0f);
                float warm = (rnd() - 0.5f) * 0.16f;
                float r = Mathf.Min(255f, 132f * lum * (1f + warm));
                float g = Mathf.Min(255f, 168f * lum);
                float b = Mathf.Min(255f, 104f * lum * (1f - warm));
                Color c1 = new Color(r / 255f, g / 255f, b / 255f, 1f);
                Color c0 = new Color(c1.r * 0.74f, c1.g * 0.74f, c1.b * 0.74f, 1f);
                Color c2 = new Color(c1.r * 0.88f, c1.g * 0.88f, c1.b * 0.88f, 1f);
                FillLeaf(px, W, l[0], l[1], l[2] + Mathf.PI / 2f, len, w, c0, c1, c2);
            }
        }
        var tex = new Texture2D(W, W, TextureFormat.RGBA32, false) { name = "leaf-atlas-studio" };
        tex.SetPixels(px);
        tex.Apply(false);
        return tex;
    }

    public static Texture2D NeedleAtlas()
    {
        const int S = 512;
        int W = S * 2;
        var px = new Color[W * W];
        for (int i = 0; i < px.Length; i++) px[i] = new Color(0f, 0f, 0f, 0f);
        for (int cell = 0; cell < 4; cell++)
        {
            int ox = (cell % 2) * S, oy = (cell / 2) * S;
            var rnd = Seeded(331 + cell * 613);
            var sx = new List<float>(); var sy = new List<float>();
            var sa = new List<float>(); var sl = new List<float>();
            sx.Add(ox + 20); sy.Add(oy + S * 0.5f);
            sa.Add((rnd() - 0.5f) * 0.2f); sl.Add(S * 0.9f);
            for (int i = 0; i < 10; i++)
            {
                float k = 0.1f + i * 0.085f;
                sx.Add(ox + 20 + S * 0.9f * k); sy.Add(oy + S * 0.5f);
                sa.Add((i % 2 == 1 ? 1f : -1f) * (0.5f + rnd() * 0.35f));
                sl.Add(S * (0.3f - k * 0.14f) * (0.85f + rnd() * 0.3f));
            }
            for (int st = 0; st < sx.Count; st++)
            {
                float ex = sx[st] + Mathf.Cos(sa[st]) * sl[st];
                float ey = sy[st] + Mathf.Sin(sa[st]) * sl[st];
                StampLine(px, W, W, sx[st], sy[st], ex, ey, 1.5f, new Color(78f / 255f, 64f / 255f, 48f / 255f, 1f));
                for (float k = 0.02f; k < 1f; k += 0.009f)
                {
                    float pxx = sx[st] + (ex - sx[st]) * k, pyy = sy[st] + (ey - sy[st]) * k;
                    for (int side = -1; side <= 1; side += 2)
                    {
                        float a = sa[st] + side * (0.7f + rnd() * 0.45f);
                        float len = (22f + rnd() * 14f) * (1f - k * 0.3f);
                        float lum = (0.55f + rnd() * 0.4f) * (rnd() < 0.4f ? 0.85f : 1f) + (rnd() < 0.08f ? 0.15f : 0f);
                        StampLine(px, W, W, pxx, pyy,
                            pxx + Mathf.Cos(a) * len, pyy + Mathf.Sin(a) * len + len * 0.12f,
                            1f, new Color(160f * lum / 255f, 206f * lum / 255f, 176f * lum / 255f, 1f));
                    }
                }
            }
        }
        var tex = new Texture2D(W, W, TextureFormat.RGBA32, false) { name = "needle-atlas-studio" };
        tex.SetPixels(px);
        tex.Apply(false);
        return tex;
    }

    public static Texture2D BarkTex()
    {
        int W = 256, H = 512;
        var px = new Color[W * H];
        var baseCol = new Color(104f / 255f, 92f / 255f, 80f / 255f, 1f);
        for (int i = 0; i < px.Length; i++) px[i] = baseCol;
        var rnd = Seeded(77);
        for (int i = 0; i < 70; i++)
        {
            float x = rnd() * 256f;
            bool dark = rnd() < 0.6f;
            float alpha = dark ? 0.35f + rnd() * 0.4f : 0.2f + rnd() * 0.3f;
            Color col = dark ? new Color(40f / 255f, 32f / 255f, 26f / 255f, alpha)
                             : new Color(170f / 255f, 158f / 255f, 140f / 255f, alpha);
            float width = dark ? 2f + rnd() * 4f : 1f + rnd() * 2f;
            float y = rnd() * 512f;
            float len = 80f + rnd() * 300f;
            float cx = x, cy = y;
            for (float k = 0; k < len; k += 12f)
            {
                float nx = cx + (rnd() - 0.5f) * 6f, ny = cy + 12f;
                StampLine(px, W, H, cx, cy, nx, ny, width * 0.5f, col);
                cx = nx; cy = ny;
            }
        }
        var tex = new Texture2D(W, H, TextureFormat.RGBA32, false) { name = "bark-studio" };
        tex.SetPixels(px);
        tex.Apply(false);
        return tex;
    }

    // ---- asset persistence (the bundle only carries real assets) ----

    static Texture2D SaveTextureAsset(Texture2D tex, string path)
    {
        Directory.CreateDirectory("Assets/ThunderHollow/Textures");
        File.WriteAllBytes(path, tex.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(tex);
        // The cutout atlases must keep their alpha all the way into the bundle: an importer that
        // drops the alpha channel turns every leaf card into an opaque quad with a black
        // background. Uncompressed for the atlases, alpha-aware compression for the rest.
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti != null)
        {
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = true;
            ti.textureCompression = path.Contains("atlas")
                ? TextureImporterCompression.Uncompressed
                : TextureImporterCompression.Compressed;
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }
        else
        {
            AssetDatabase.ImportAsset(path);
        }
        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    public static Texture2D LeafAtlasAsset(string species)
    {
        // ez-tree species leaf sprites composited onto a 4x4 card grid; the grid matches the card
        // UVs exactly, so quads sample one sprite each and never the flat fill margins.
        var t = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Data/leaf-atlas-" + species + ".png");
        if (t == null) return NeedleAtlasAsset();
        ForceCutoutImport("Assets/Data/leaf-atlas-" + species + ".png");
        return t;
    }

    // Mipmaps average a cutout atlas's leaf alpha with the transparent gaps between leaves, so at
    // distance whole leaves fall under the clip threshold and holes open in them. Cutout textures
    // never mip; alpha stays binary at every level the shader samples.
    public static void ForceCutoutImport(string path)
    {
        var ti = AssetImporter.GetAtPath(path) as TextureImporter;
        if (ti == null) return;
        if (ti.mipmapEnabled || ti.alphaSource != TextureImporterAlphaSource.FromInput ||
            ti.alphaIsTransparency != true)
        {
            ti.mipmapEnabled = false;
            ti.alphaSource = TextureImporterAlphaSource.FromInput;
            ti.alphaIsTransparency = true;
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
        }
    }

    public static Texture2D NeedleAtlasAsset()
    {
        string path = "Assets/ThunderHollow/Textures/needle-atlas-studio.png";
        var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (existing != null)
        {
            ForceCutoutImport(path);
            return existing;
        }
        return SaveTextureAsset(NeedleAtlas(), path);
    }

    public static Texture2D BarkAsset()
    {
        string path = "Assets/ThunderHollow/Textures/bark-studio.png";
        var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        return existing != null ? existing : SaveTextureAsset(BarkTex(), path);
    }

    const string ShaderSource =
"// Thunder Hollow leaf crowns: alpha-cutout cards lit flat by the document's sun direction.\n"        + "// Written against the universal render pipeline's own includes because the 2026-12-16 game\n"        + "// build refuses legacy UnityCG.cginc passes (\"none of subshaders/fallbacks are suitable\").\n"        + "Shader \"ThunderHollow/LeafCutout\"\n"        + "{\n"        + "    Properties\n"        + "    {\n"        + "        _BaseMap(\"Atlas\", 2D) = \"white\" {}\n"        + "        _Tint(\"Tint\", Color) = (1,1,1,1)\n"        + "        _SunDir(\"SunDir\", Vector) = (0,1,0,0)\n"        + "        _FlatLight(\"FlatLight\", Float) = 1\n"        + "        _ClipOn(\"ClipOn\", Float) = 1\n"        + "    }\n"        + "\n"        + "    SubShader\n"        + "    {\n"        + "        Tags { \"Queue\"=\"AlphaTest\" \"RenderType\"=\"TransparentCutout\" \"IgnoreProjection\"=\"True\" }\n"        + "        Cull Off\n"        + "\n"        + "        Pass\n"        + "        {\n"        + "            Tags { \"LightMode\" = \"UniversalForward\" }\n"        + "            HLSLPROGRAM\n"        + "            #pragma vertex vert\n"        + "            #pragma fragment frag\n"        + "            #pragma multi_compile_instancing\n"        + "            #include \"Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl\"\n"        + "\n"        + "            TEXTURE2D(_BaseMap);\n"        + "            SAMPLER(sampler_BaseMap);\n"        + "\n"        + "            UNITY_INSTANCING_BUFFER_START(UnityPerMaterial)\n"        + "                float4 _BaseMap_ST;\n"        + "                float4 _Tint;\n"        + "                float3 _SunDir;\n"        + "                float _ClipOn;\n"        + "                float _FlatLight;\n"        + "            UNITY_INSTANCING_BUFFER_END(UnityPerMaterial)\n"        + "\n"        + "            struct Attributes\n"        + "            {\n"        + "                float4 positionOS : POSITION;\n"        + "                float3 normalOS   : NORMAL;\n"        + "                float4 color      : COLOR;\n"        + "                float2 uv         : TEXCOORD0;\n"        + "            };\n"        + "\n"        + "            struct Varyings\n"        + "            {\n"        + "                float4 positionCS : SV_POSITION;\n"        + "                float3 nrm        : TEXCOORD0;\n"        + "                float4 col        : TEXCOORD1;\n"        + "                float2 uv         : TEXCOORD2;\n"        + "            };\n"        + "\n"        + "            Varyings vert(Attributes v)\n"        + "            {\n"        + "                Varyings o;\n"        + "                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);\n"        + "                o.nrm = TransformObjectToWorldNormal(v.normalOS);\n"        + "                o.col = v.color;\n"        + "                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);\n"        + "                return o;\n"        + "            }\n"        + "\n"        + "            half4 frag(Varyings i) : SV_Target\n"        + "            {\n"        + "                half4 t = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv);\n"        + "                clip(lerp(1.0, t.a - 0.42, _ClipOn));\n"        + "                half ndl = max(dot(normalize(i.nrm), normalize(_SunDir)), 0.0);\n"        + "                half light = lerp(0.9, 0.5 + 0.6 * ndl, _FlatLight);\n"        + "                half3 base = t.rgb * i.col.rgb * _Tint.rgb * 0.9;\n"        + "                half3 rgb = base * light + base * 0.06;\n"        + "                return half4(rgb, 1.0);\n"        + "            }\n"        + "            ENDHLSL\n"        + "        }\n"        + "\n"        + "        Pass\n"        + "        {\n"        + "            // Tree shadows land on the baked ground only when the crowns cast them.\n"        + "            Tags { \"LightMode\" = \"ShadowCaster\" }\n"        + "            HLSLPROGRAM\n"        + "            #pragma vertex ShadowVert\n"        + "            #pragma fragment ShadowFrag\n"        + "            #pragma multi_compile_instancing\n"        + "            #include \"Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl\"\n"        + "\n"        + "            TEXTURE2D(_BaseMap);\n"        + "            SAMPLER(sampler_BaseMap);\n"        + "\n"        + "            UNITY_INSTANCING_BUFFER_START(UnityPerMaterial)\n"        + "                float4 _BaseMap_ST;\n"        + "                float _ClipOn;\n"        + "            UNITY_INSTANCING_BUFFER_END(UnityPerMaterial)\n"        + "\n"        + "            struct ShadowAttributes\n"        + "            {\n"        + "                float4 positionOS : POSITION;\n"        + "                float2 uv         : TEXCOORD0;\n"        + "            };\n"        + "\n"        + "            struct ShadowVaryings\n"        + "            {\n"        + "                float4 positionCS : SV_POSITION;\n"        + "                float2 uv         : TEXCOORD0;\n"        + "            };\n"        + "\n"        + "            ShadowVaryings ShadowVert(ShadowAttributes v)\n"        + "            {\n"        + "                ShadowVaryings o;\n"        + "                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);\n"        + "                o.uv = TRANSFORM_TEX(v.uv, _BaseMap);\n"        + "                return o;\n"        + "            }\n"        + "\n"        + "            half4 ShadowFrag(ShadowVaryings i) : SV_Target\n"        + "            {\n"        + "                clip(lerp(1.0, SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, i.uv).a - 0.42, _ClipOn));\n"        + "                return half4(0, 0, 0, 0);\n"        + "            }\n"        + "            ENDHLSL\n"        + "        }\n"        + "    }\n"        + "}\n";

    public static Shader LeafShader()
    {
        Directory.CreateDirectory("Assets/ThunderHollow/Shaders");
        string path = "Assets/ThunderHollow/Shaders/LeafCutout.shader";
        if (!File.Exists(path) || File.ReadAllText(path) != ShaderSource)
        {
            File.WriteAllText(path, ShaderSource);
            AssetDatabase.ImportAsset(path);
        }
        return AssetDatabase.LoadAssetAtPath<Shader>(path);
    }

    static readonly Dictionary<string, Material> LeafMats = new Dictionary<string, Material>();

    public static Material LeafMaterial(Color tint, string species, bool needles, Vector3 sunDir)
    {
        string key = tint.r.ToString("F3") + "_" + tint.g.ToString("F3") + "_" + tint.b.ToString("F3") + "_" + species + (needles ? "_n" : "");
        if (LeafMats.TryGetValue(key, out var mat)) return mat;
        // URP Lit with alpha clipping: the kit's custom cutout shader rendered as flat magenta
        // quads in the shipped game, and URP Lit cutout is the pipeline the game renders with.
        mat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "ThunderHollowLeaf_" + key };
        mat.SetColor("_BaseColor", tint);
        mat.SetFloat("_Smoothness", 0f);
        mat.SetFloat("_Metallic", 0f);
        mat.SetTexture("_BaseMap", needles ? NeedleAtlasAsset() : LeafAtlasAsset(species));
        SetAlphaCutout(mat, CutoutThreshold);
        mat.SetFloat("_Cull", 0f);
        LeafMats[key] = mat;
        return mat;
    }

    // The clip threshold the kit's cutout cards use, the same 0.42 Studio's alphaTest lands on.
    public const float CutoutThreshold = 0.42f;

    // Turn a URP Lit material into an alpha cutout the way the shipped shader actually reads it.
    // The switch is the _AlphaClip toggle and the threshold is _Cutoff; _AlphaCutoff is HDRP's
    // name, so setting it left URP Lit clipping off, and a keyword written on a material the
    // scene carries does not survive the bundle - the card drew its transparent background as a
    // solid tinted quad (the green polygons around the fairway tufts). Both the toggle floats and
    // the keyword are written: the floats serialize into the scene and the bundle, the keyword is
    // what the editor preview and the build's variant collection use.
    public static void SetAlphaCutout(Material mat, float cutoff)
    {
        if (mat == null) return;
        mat.SetFloat(Shader.PropertyToID("_Surface"), 0f);            // opaque surface, clipped, not blended
        mat.SetFloat(Shader.PropertyToID("_AlphaClip"), 1f);
        mat.SetFloat(Shader.PropertyToID("_Cutoff"), cutoff);
        mat.SetFloat(Shader.PropertyToID("_ZWrite"), 1f);
        mat.SetOverrideTag("RenderType", "TransparentCutout");
        mat.EnableKeyword("_ALPHATEST_ON");
    }

    // Says what the clip state on a material is, for the build log's material inventory.
    public static string AlphaCutoutState(Material mat)
    {
        if (mat == null) return "<no material>";
        var clip = mat.HasProperty("_AlphaClip") ? mat.GetFloat("_AlphaClip") : -1f;
        var cutoff = mat.HasProperty("_Cutoff") ? mat.GetFloat("_Cutoff") : -1f;
        var keywords = mat.shaderKeywords;
        return "alphaClip=" + (clip < 0f ? "absent" : clip.ToString("F2"))
            + " cutoff=" + (cutoff < 0f ? "absent" : cutoff.ToString("F2"))
            + " keywords=[" + string.Join(",", keywords ?? new string[0]) + "]";
    }

    // The game's foliage reads as vivid summer green with slight scatter; the Studio document's
    // autumn rusts belong to its handpainted look, not to the game's maps. Conifers sit darker.
    public static Color GameFoliageTint(bool needles, float rnd)
    {
        if (needles)
            return new Color(0.18f + rnd * 0.08f, 0.38f + rnd * 0.10f, 0.16f + rnd * 0.06f);

        var greens = new[]
        {
            new Color(0.36f, 0.55f, 0.22f),
            new Color(0.44f, 0.62f, 0.26f),
            new Color(0.30f, 0.50f, 0.20f),
            new Color(0.50f, 0.66f, 0.30f),
            new Color(0.40f, 0.58f, 0.24f),
            new Color(0.34f, 0.52f, 0.26f),
        };
        var pick = (int)(rnd * greens.Length) % greens.Length;
        return greens[pick];
    }

    private static Texture2D _flatGrain;

    static Texture2D FlatGrain()
    {
        if (_flatGrain != null)
            return _flatGrain;

        _flatGrain = new Texture2D(8, 8, TextureFormat.RGBA32, false);
        var rnd = Seeded(4242);
        for (var i = 0; i < 64; i++)
        {
            var v = 0.82f + rnd() * 0.18f;
            _flatGrain.SetPixel(i % 8, i / 8, new Color(v, v, v, 1f));
        }

        _flatGrain.Apply();
        return _flatGrain;
    }

    public static Material LeafSolidMaterial(Color tint, string species, bool needles, Vector3 sunDir)
    {
        // Opaque crown core: same shader with clipping off, so the mass behind the cards shows
        // leaf texture instead of the branches and sky through every gap between cards.
        string key = "solid_" + tint.r.ToString("F3") + "_" + tint.g.ToString("F3") + "_" + tint.b.ToString("F3") + "_" + species + (needles ? "_n" : "");
        if (LeafMats.TryGetValue(key, out var mat)) return mat;
        // Opaque URP Lit, no clipping: the mass behind the cards shows leaf texture instead of
        // the branches and sky through every gap between cards. URP Lit because the kit's custom
        // cutout shader rendered as flat magenta quads in the shipped game.
        mat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "ThunderHollowLeafSolid_" + key };
        mat.SetColor("_BaseColor", tint);
        mat.SetFloat("_Smoothness", 0f);
        mat.SetFloat("_Metallic", 0f);
        mat.SetFloat("_Cull", 2f);
        // No photo atlas: the autumn photos are what made the crowns read as rust. A near-white
        // grain lets the game's green tint dominate while keeping the crowns from reading flat.
        mat.SetTexture("_BaseMap", FlatGrain());
        LeafMats[key] = mat;
        return mat;
    }

    public static Material CanopyMaterial(Color tint)
    {
        // Flat matte crown core: URP Lit with zero specular and a constant tint, so no facet can
        // catch light or sample a bright texel and read as shine.
        string key = "canopy_" + tint.r.ToString("F3") + "_" + tint.g.ToString("F3") + "_" + tint.b.ToString("F3");
        if (LeafMats.TryGetValue(key, out var mat)) return mat;
        mat = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { name = "ThunderHollowCanopy_" + key };
        // darkened tint: the core reads as shadowed interior depth, not a bright flat panel
        mat.SetColor("_BaseColor", new Color(tint.r * 0.45f, tint.g * 0.45f, tint.b * 0.45f, 1f));
        LeafMats[key] = mat;
        return mat;
    }

    static readonly Dictionary<string, Material> BarkMats = new Dictionary<string, Material>();

    public static Material BarkMaterial(string barkFile)
    {
        if (BarkMats.TryGetValue(barkFile, out var mat)) return mat;
        mat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "ThunderHollowBark_" + barkFile };
        mat.SetColor("_BaseColor", new Color(0.72f, 0.70f, 0.66f));
        mat.SetFloat("_Smoothness", 0.05f);
        var tex = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Data/bark-" + barkFile);
        mat.SetTexture("_BaseMap", tex != null ? tex : BarkAsset());
        BarkMats[barkFile] = mat;
        return mat;
    }

    // ---- materials for the exported Studio meshes (Tools/ExportStudioTrees) ----

    // Leaf crowns on the exported geometry: the same ThunderHollow/LeafCutout shader as the classic
    // cards, but sampling the export's own leaf atlas with the tree's own Studio tint (the exported
    // material colour). The clip threshold stays the shader's 0.42; Studio's alphaTest is 0.5.
    public static Material StudioLeafMaterial(Color tint, Texture2D atlas, Vector3 sunDir)
    {
        string key = "studioleaf_" + atlas.name + "_" + tint.r.ToString("F3") + "_" + tint.g.ToString("F3") + "_" + tint.b.ToString("F3");
        if (LeafMats.TryGetValue(key, out var mat)) return mat;
        // URP Lit with alpha clipping, not the kit's custom LeafCutout shader: the custom shader
        // arrives in the game bundle but its cards rendered as flat magenta quads in the shipped
        // game (the pink quads over Knoch's fairways), while URP Lit cutout is the pipeline the
        // game itself renders with. The atlas keeps its alpha; the clip threshold matches the
        // cutout shader's 0.42 against Studio's alphaTest 0.5.
        mat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "ThunderHollowStudioLeaf_" + key };
        // GPU instancing: the underbrush grows thousands of these on the same proto + tint bucket.
        mat.enableInstancing = true;
        mat.SetColor("_BaseColor", tint);
        mat.SetFloat("_Smoothness", 0f);
        mat.SetFloat("_Metallic", 0f);
        mat.SetTexture("_BaseMap", atlas);
        SetAlphaCutout(mat, CutoutThreshold);
        mat.SetFloat("_Cull", 0f);
        LeafMats[key] = mat;
        return mat;
    }

    // Bark on the exported geometry: URP Lit over the export's own bark photo, carrying the proto's
    // Studio tint and the material's UV repeat/offset (three writes _BaseMap_ST as tiling+offset);
    // the normal map tiles identically when the proto has one.
    public static Material StudioBarkMaterial(string key, Color tint, Texture2D map, Vector4 mapST, Texture2D normal, Vector4 normalST)
    {
        if (BarkMats.TryGetValue(key, out var mat)) return mat;
        mat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "ThunderHollowStudioBark_" + key };
        mat.enableInstancing = true;
        mat.SetColor("_BaseColor", tint);
        mat.SetFloat("_Smoothness", 0.05f);
        mat.SetTexture("_BaseMap", map);
        mat.SetVector("_BaseMap_ST", mapST);
        if (normal != null)
        {
            mat.EnableKeyword("_NORMALMAP");
            mat.SetTexture("_BumpMap", normal);
            mat.SetVector("_BumpMap_ST", normalST);
            mat.SetFloat("_BumpScale", 1f);
        }
        BarkMats[key] = mat;
        return mat;
    }

    // ---- the shapes (treeKit.ts broadleaf / conifer, near detail) ----

    static readonly Dictionary<string, Proto> Protos = new Dictionary<string, Proto>();

    public sealed class Proto
    {
        public Mesh Bark;
        public Mesh Leaves;
        public Mesh Mass;
        public bool Needles;
        public string Species;
        public string BarkFile;
    }

    public static Proto GetProto(string shape, int variant)
    {
        string key = shape + "|" + variant;
        if (Protos.TryGetValue(key, out var proto)) return proto;
        Buf bark, leaves, mass;
        bool needles;
        if (shape == "conifer")
        {
            needles = true;
            var pair = Conifer(variant);
            bark = pair[0]; leaves = pair[1]; mass = pair[2];
        }
        else
        {
            needles = false;
            var pair = Broadleaf(variant, shape == "bush");
            bark = pair[0]; leaves = pair[1]; mass = pair[2];
        }
        Directory.CreateDirectory("Assets/ThunderHollow/Meshes/protos");
        string barkPath = "Assets/ThunderHollow/Meshes/protos/" + key.Replace("|", "-") + "-bark.mesh";
        string leafPath = "Assets/ThunderHollow/Meshes/protos/" + key.Replace("|", "-") + "-leaves.mesh";
        string massPath = "Assets/ThunderHollow/Meshes/protos/" + key.Replace("|", "-") + "-mass.mesh";
        proto = new Proto
        {
            Bark = MeshAsset(bark, barkPath),
            Leaves = MeshAsset(leaves, leafPath),
            Mass = MeshAsset(mass, massPath),
            Needles = needles,
            Species = needles ? "pine" : new[] { "oak", "ash", "aspen" }[variant % 3],
            BarkFile = needles ? "pine_color_1k.jpg" : (variant % 2 == 0 ? "oak_color_1k.jpg" : "birch_color_1k.jpg"),
        };
        Protos[key] = proto;
        return proto;
    }

    static Mesh MeshAsset(Buf buf, string path)
    {
        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        var mesh = buf.ToMesh(Path.GetFileNameWithoutExtension(path));
        if (existing != null) UnityEngine.Object.DestroyImmediate(existing);
        AssetDatabase.CreateAsset(mesh, path);
        return mesh;
    }

    // Opaque leaf-textured mass inside the crown volume: the cards alone leave see-through
    // gaps between clusters at close range, so every proto also carries a solid core that the
    // leaf material samples, keeping canopies solid from every angle.
    static void MassEllipsoid(Buf b, Vector3 center, Vector3 radii, Func<float> rnd)
    {
        // Per-face vertices so every facet samples its own atlas cell: the core reads as leaf
        // texture rather than a smooth gradient balloon.
        const int lat = 10, lon = 14;
        for (int i = 0; i < lat; i++)
        {
            float phi0 = Mathf.PI * i / lat;
            float phi1 = Mathf.PI * (i + 1) / lat;
            for (int j = 0; j < lon; j++)
            {
                float th0 = 2 * Mathf.PI * j / lon;
                float th1 = 2 * Mathf.PI * (j + 1) / lon;
                Vector3 d00 = Dir(phi0, th0), d01 = Dir(phi0, th1);
                Vector3 d11 = Dir(phi1, th1), d10 = Dir(phi1, th0);
                AddFace(b, center, radii, d00, d01, d11, rnd);
                AddFace(b, center, radii, d00, d11, d10, rnd);
            }
        }
    }

    static Vector3 Dir(float phi, float theta)
    {
        return new Vector3(Mathf.Sin(phi) * Mathf.Cos(theta), Mathf.Cos(phi), Mathf.Sin(phi) * Mathf.Sin(theta));
    }

    static void AddFace(Buf b, Vector3 center, Vector3 radii, Vector3 d0, Vector3 d1, Vector3 d2, Func<float> rnd)
    {
        // one fixed leaf cluster per crown core: flat matte colour keeps the core from reading
        // as a bright panel; the cluster region gives it leaf texture
        int cell = 1;
        float u0 = (cell % 2) * 0.5f, v0 = (cell / 2) * 0.5f;
        Vector3[] ds = { d0, d1, d2 };
        // sample around each cell centre: the sprite's leaf mass sits there, so every facet passes
        // the cutout instead of landing in a clipped gap or transparent margin
        Vector2[] us =
        {
            new Vector2(u0 + 0.12f + 0.01f * rnd(), v0 + 0.12f + 0.01f * rnd()),
            new Vector2(u0 + 0.13f + 0.01f * rnd(), v0 + 0.12f + 0.01f * rnd()),
            new Vector2(u0 + 0.12f + 0.01f * rnd(), v0 + 0.13f + 0.01f * rnd()),
        };
        for (int k = 0; k < 3; k++)
        {
            float wob = 0.72f + 0.4f * rnd();
            b.Pos.Add(center + new Vector3(ds[k].x * radii.x * wob, ds[k].y * radii.y * wob, ds[k].z * radii.z * wob));
            b.Nor.Add(ds[k]);
            b.Uv.Add(us[k]);
            b.Col.Add(new Color(1f, 1f, 1f, 1f));
        }
        int start = b.Pos.Count - 3;
        b.Idx.Add(start); b.Idx.Add(start + 1); b.Idx.Add(start + 2);
    }

    public static Buf[] Broadleaf(int variant, bool bush)
    {
        var rnd = Seeded(1000 + variant * 7919 + (bush ? 31 : 0));
        bool near = true;
        var bark = new Buf();
        var leaves = new Buf();
        Vector3 crownC;
        float rx, ry;
        if (bush)
        {
            crownC = new Vector3(0f, 0.5f, 0f);
            rx = 0.62f + rnd() * 0.1f;
            ry = 0.48f;
        }
        else
        {
            crownC = new Vector3((rnd() - 0.5f) * 0.04f, 0.62f + rnd() * 0.06f, (rnd() - 0.5f) * 0.04f);
            rx = 0.3f + rnd() * 0.1f;
            ry = 0.3f + rnd() * 0.05f;
        }
        Vector3 center = crownC;
        int sides = near ? 6 : 4;
        float r0 = bush ? 0.02f : 0.02f + rnd() * 0.006f;
        float forkY = bush ? 0.12f : crownC.y - ry * (0.55f + rnd() * 0.25f);
        Vector3 fork = new Vector3((rnd() - 0.5f) * 0.03f, forkY, (rnd() - 0.5f) * 0.03f);
        Tube(bark, new Vector3(0f, -0.02f, 0f), fork, r0 * 1.25f, r0 * 0.85f, sides, 0.6f, 0.85f);
        var tips = new List<Vector3>();
        int limbs = (bush ? 6 : 4) + (int)(rnd() * 3);
        Action<Vector3, Vector3, float, int> grow = null;
        grow = (from, to, r, depth) =>
        {
            Vector3 mid = Vector3.Lerp(from, to, 0.5f) + new Vector3((rnd() - 0.5f) * 0.04f, 0.03f + rnd() * 0.03f, (rnd() - 0.5f) * 0.04f);
            Tube(bark, from, mid, r, r * 0.8f, sides, 0.8f, 0.9f);
            Tube(bark, mid, to, r * 0.8f, r * 0.55f, depth > 1 ? Mathf.Max(3, sides - 2) : sides, 0.9f, 1f);
            if (depth >= (near ? 3 : 2))
            {
                tips.Add(to);
                return;
            }
            int kids = 2 + (rnd() < 0.4f ? 1 : 0);
            for (int k = 0; k < kids; k++)
            {
                Vector3 outv = to - center;
                outv.y *= 0.6f;
                outv.Normalize();
                Vector3 jitter = new Vector3(rnd() - 0.5f, rnd() * 0.8f - 0.2f, rnd() - 0.5f) * 0.9f;
                Vector3 dir = (outv + jitter).normalized;
                float len = (rx * 0.42f) / (depth * 0.8f + 0.6f) * (0.75f + rnd() * 0.5f);
                Vector3 end = to + dir * len;
                Vector3 q = new Vector3((end.x - crownC.x) / rx, (end.y - crownC.y) / ry, (end.z - crownC.z) / rx);
                if (q.magnitude > 0.95f)
                {
                    end = center + new Vector3(q.x * rx, q.y * ry, q.z * rx) * (0.95f / q.magnitude);
                }
                grow(to, end, r * 0.55f, depth + 1);
            }
        };
        for (int i = 0; i < limbs; i++)
        {
            float a = (float)i / limbs * Mathf.PI * 2f + rnd() * 0.8f;
            float reach = rx * (0.45f + rnd() * 0.3f);
            Vector3 to = new Vector3(crownC.x + Mathf.Cos(a) * reach,
                crownC.y + ry * (rnd() * 0.5f - 0.15f),
                crownC.z + Mathf.Sin(a) * reach);
            grow(fork, to, r0 * 0.62f, 1);
        }
        grow(fork, new Vector3(crownC.x, crownC.y + ry * 0.55f, crownC.z), r0 * 0.6f, near ? 2 : 1);

        Func<Vector3, float> shadeAt = p =>
        {
            float q = Mathf.Sqrt(((p.x - crownC.x) / rx) * ((p.x - crownC.x) / rx)
                + ((p.y - crownC.y) / ry) * ((p.y - crownC.y) / ry)
                + ((p.z - crownC.z) / rx) * ((p.z - crownC.z) / rx));
            float under = Smooth(-0.9f, 0.4f, (p.y - crownC.y) / ry);
            return Mathf.Max(0.18f, (0.32f + 0.68f * Smooth(0.25f, 1f, q)) * (0.62f + 0.38f * under));
        };
        Func<Vector3, Vector3, Vector3> normalAt = (p, facing) =>
        {
            Vector3 radial = new Vector3((p.x - crownC.x) / rx, (p.y - crownC.y) / ry, (p.z - crownC.z) / rx).normalized;
            return (radial * 0.8f + facing * 0.2f).normalized;
        };
        float size = (near ? 0.13f : 0.27f) * (bush ? 1.3f : 1f) * (rx / 0.36f);
        Action<Vector3, float> place = (p, s) =>
        {
            Vector3 outv = (p - center).normalized;
            Vector3 facing = (outv + new Vector3(rnd() - 0.5f, rnd() - 0.3f, rnd() - 0.5f) * 1.1f).normalized;
            Card(leaves, p, facing, s * (0.75f + rnd() * 0.5f), rnd() * Mathf.PI * 2f, normalAt(p, facing), shadeAt(p), (int)(rnd() * 16));
        };
        int perTip = near ? 10 : 2;
        foreach (var t in tips)
        {
            for (int k = 0; k < perTip; k++)
            {
                place(t + new Vector3(rnd() - 0.5f, rnd() - 0.4f, rnd() - 0.5f) * (rx * 0.4f), size);
            }
        }
        int shell = near ? 160 : 34;
        for (int k = 0; k < shell; k++)
        {
            float u = rnd() * 2f - 1f, th = rnd() * Mathf.PI * 2f, rr = Mathf.Sqrt(1f - u * u);
            float lobe = 0.72f + 0.28f * Mathf.Pow(Mathf.Abs(Mathf.Sin(th * 2.5f + variant) * Mathf.Cos(u * 3f + variant)), 0.5f) + rnd() * 0.1f;
            Vector3 p = new Vector3(
                crownC.x + Mathf.Cos(th) * rr * rx * lobe,
                crownC.y + Mathf.Max(-0.75f, u) * ry * lobe,
                crownC.z + Mathf.Sin(th) * rr * rx * lobe);
            place(p, size * 1.1f);
        }
        var mass = new Buf();
        MassEllipsoid(mass, bush ? new Vector3(0f, 0.3f, 0f) : new Vector3(0f, 0.68f, 0f),
            bush ? new Vector3(0.27f, 0.2f, 0.27f) : new Vector3(0.36f, 0.3f, 0.36f), rnd);
        return new[] { bark, leaves, mass };
    }

    public static Buf[] Conifer(int variant)
    {
        var rnd = Seeded(5000 + variant * 6151);
        bool near = true;
        var bark = new Buf();
        var leaves = new Buf();
        float r0 = 0.018f;
        Tube(bark, new Vector3(0f, -0.02f, 0f), new Vector3(0f, 0.55f, 0f), r0, r0 * 0.6f, near ? 6 : 4, 0.6f, 0.85f);
        Tube(bark, new Vector3(0f, 0.55f, 0f), new Vector3(0f, 1f, 0f), r0 * 0.6f, r0 * 0.08f, near ? 5 : 3, 0.85f, 1f);
        float bare = 0.1f + rnd() * 0.08f;
        float step = near ? 0.034f : 0.07f;
        float width = 0.27f + rnd() * 0.07f;
        for (float y = bare, w = 0f; y < 0.97f; y += step * (0.85f + rnd() * 0.3f), w++)
        {
            float t = (y - bare) / (1f - bare);
            float L = width * Mathf.Pow(1f - t, 0.85f) + 0.025f;
            int count = (near ? 6 : 5) + (int)(rnd() * 3);
            for (int i = 0; i < count; i++)
            {
                float a = (float)i / count * Mathf.PI * 2f + w * 2.4f + rnd() * 0.5f;
                Vector3 dir = new Vector3(Mathf.Cos(a), -0.18f - rnd() * 0.15f + t * 0.3f, Mathf.Sin(a)).normalized;
                Vector3 from = new Vector3(0f, y, 0f);
                Vector3 to = from + dir * L;
                to.y -= L * 0.12f;
                if (near) Tube(bark, from, to, 0.005f, 0.0015f, 3, 0.7f, 0.9f);
                int sprays = near ? 4 : 2;
                for (int k = 0; k < sprays; k++)
                {
                    float f = 0.25f + (float)k / (sprays - 1) * 0.75f;
                    Vector3 p = Vector3.Lerp(from, to, f);
                    Vector3 outv = new Vector3(p.x, 0f, p.z).normalized;
                    Vector3 facing = (Vector3.up + outv * (0.35f + rnd() * 0.3f) + new Vector3(rnd() - 0.5f, 0f, rnd() - 0.5f) * 0.5f).normalized;
                    float s = near
                        ? Mathf.Max(0.18f, Mathf.Min(0.45f, L * 0.78f))
                        : Mathf.Max(0.1f, Mathf.Min(0.3f, L * 1.5f));
                    Vector3 radial = new Vector3(p.x / width, (p.y - 0.5f) * 0.6f, p.z / width);
                    Vector3 normal = radial.sqrMagnitude > 1e-6f
                        ? (radial.normalized * 0.6f + Vector3.up * 0.55f).normalized
                        : Vector3.up;
                    float inner = Smooth(0f, 1f, Mathf.Sqrt(p.x * p.x + p.z * p.z) / Mathf.Max(0.03f, L));
                    float shade = Mathf.Max(0.2f, (0.35f + 0.65f * inner) * (0.7f + 0.3f * t));
                    float spin = Mathf.Atan2(to.z - from.z, to.x - from.x) + (rnd() - 0.5f) * 0.4f;
                    Card(leaves, p, facing, s * (0.85f + rnd() * 0.3f), spin, normal, shade, (int)(rnd() * 16));
                    if (near && k % 2 == 0)
                    {
                        Vector3 across = Vector3.Cross(facing, new Vector3(Mathf.Cos(spin), 0f, Mathf.Sin(spin))).normalized;
                        across = Vector3.Lerp(across, outv, 0.4f).normalized;
                        Card(leaves, p, across, s * (0.7f + rnd() * 0.25f), spin + Mathf.PI / 2f * (rnd() < 0.5f ? 1f : -1f), normal, shade * 0.92f, (int)(rnd() * 16));
                    }
                }
            }
        }
        var mass = new Buf();
        MassEllipsoid(mass, new Vector3(0f, 0.6f, 0f), new Vector3(0.25f, 0.42f, 0.25f), rnd);
        return new[] { bark, leaves, mass };
    }

    // ---- tint and variant selection (trees.ts / treeKit.ts) ----

    public static int VariantOf(string id, string shape)
    {
        uint h = 7;
        foreach (char ch in id) h = (uint)(h * 31 + ch);
        int variants = shape == "broadleaf" ? 6 : shape == "conifer" ? 4 : 6;
        return (int)(h % (uint)variants);
    }

    public static int ClassicVariant(int variant, string shape)
    {
        int classic = shape == "broadleaf" ? 4 : shape == "conifer" ? 3 : 2;
        return variant % classic;
    }

    public static Color FoliageTint(Color c, Func<float> rnd)
    {
        RgbToHsl(c, out float h, out float s, out float l);
        h += (rnd() - 0.5f) * 0.04f;
        s = Mathf.Clamp(s * (0.9f + rnd() * 0.25f), 0.22f, 0.62f);
        l = Mathf.Clamp(l * 1.3f + 0.07f + (rnd() - 0.5f) * 0.08f, 0.2f, 0.5f);
        float r, g, b;
        HslToRgb(h, s, l, out r, out g, out b);
        return new Color(r, g, b, 1f);
    }

    static void RgbToHsl(Color c, out float h, out float s, out float l)
    {
        float max = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
        float min = Mathf.Min(c.r, Mathf.Min(c.g, c.b));
        l = (max + min) / 2f;
        if (max - min < 1e-6f)
        {
            h = 0f;
            s = 0f;
            return;
        }
        s = l < 0.5f ? (max - min) / (max + min) : (max - min) / (2f - max - min);
        if (max == c.r) h = (c.g - c.b) / (max - min) + (c.g < c.b ? 6f : 0f);
        else if (max == c.g) h = (c.b - c.r) / (max - min) + 2f;
        else h = (c.r - c.g) / (max - min) + 4f;
        h /= 6f;
    }

    static void HslToRgb(float h, float s, float l, out float r, out float g, out float b)
    {
        h = Mathf.Repeat(h, 1f);
        if (s < 1e-6f) { r = g = b = l; return; }
        float q = l < 0.5f ? l * (1f + s) : l + s - l * s;
        float p = 2f * l - q;
        r = HueToRgb(p, q, h + 1f / 3f);
        g = HueToRgb(p, q, h);
        b = HueToRgb(p, q, h - 1f / 3f);
    }

    static float HueToRgb(float p, float q, float t)
    {
        if (t < 0f) t += 1f;
        if (t > 1f) t -= 1f;
        if (t < 1f / 6f) return p + (q - p) * 6f * t;
        if (t < 1f / 2f) return q;
        if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
        return p;
    }
}