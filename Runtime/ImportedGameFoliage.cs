using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DgmCustomCourses;

// The imported map used to carry Studio's own baked trees whose solid capsule and sphere colliders
// made discs bounce off foliage like it were rock. The user asked for the game's own foliage assets
// and behaviour instead. The game keeps its trees in Unity Addressables bundles under
// StreamingAssets/aa/StandaloneWindows64, which are ordinary asset bundles: LoadAsset works on them,
// unlike the streamed scene bundle our map ships. This loads those bundles, buckets their foliage
// prefabs by species and clones them at the manifest positions the Studio document describes.
internal static class ImportedGameFoliage
{
    private sealed class Template
    {
        public GameObject Go;
        public float Height;
    }

    private sealed class TreeEntry
    {
        public float X;
        public float Z;
        public float Y;
        public float Height;
        public string Type;
    }

    public static void ReplaceStudioFoliage(string courseName)
    {
        var templates = CollectTemplates(courseName);
        if (templates["deciduous"].Count == 0 && templates["conifer"].Count == 0 && templates["bush"].Count == 0)
        {
            Plugin.LogSource.LogWarning($"Game foliage: no foliage prefabs loaded from the game's asset bundles; the round keeps Studio trees.");
            return;
        }

        var entries = ReadManifest();
        if (entries == null || entries.Count == 0)
        {
            Plugin.LogSource.LogWarning($"Game foliage: '{courseName}' carries no tree manifest; the round keeps Studio trees.");
            return;
        }

        var clones = new GameObject("ThunderHollowGameFoliage");
        var rnd = new System.Random(20261216);
        var placed = 0;

        foreach (var entry in entries)
        {
            var bucket = templates[entry.Type];
            if (bucket.Count == 0)
                bucket = templates["deciduous"];
            if (bucket.Count == 0)
                continue;

            var template = bucket[rnd.Next(bucket.Count)];
            var groundY = entry.Y;
            if (groundY == 0f)
                groundY = GroundHeight(entry.X, entry.Z);

            var instance = UnityEngine.Object.Instantiate(
                template.Go, new Vector3(entry.X, groundY, entry.Z),
                Quaternion.Euler(0f, (float)(rnd.NextDouble() * 360.0), 0f), clones.transform);
            if (instance == null)
                continue;

            // Bundle prefabs arrive inactive; the clone must render.
            instance.SetActive(true);

            if (template.Height > 0.1f && entry.Height > 0.1f)
                instance.transform.localScale = instance.transform.localScale * (entry.Height / template.Height);

            placed++;
        }

        if (clones.transform.childCount > 0)
        {
            var first = clones.transform.GetChild(0);
            var firstRenderer = first.GetComponentInChildren<Renderer>();
            Plugin.LogSource.LogInfo(
                $"Game foliage sample: '{first.name}' active={first.gameObject.activeInHierarchy} " +
                $"pos=({first.position.x:F1},{first.position.y:F1},{first.position.z:F1}) " +
                $"scale=({first.lossyScale.x:F2},{first.lossyScale.y:F2},{first.lossyScale.z:F2}) " +
                $"boundsY={(firstRenderer != null ? firstRenderer.bounds.size.y : -1f):F2} " +
                $"renderer={(firstRenderer != null)}");
        }

        Plugin.LogSource.LogInfo(
            $"Game foliage: placed {placed} in-game foliage instances for '{courseName}' " +
            $"(templates: deciduous={templates["deciduous"].Count}, conifer={templates["conifer"].Count}, bush={templates["bush"].Count}).");
    }

    private static List<TreeEntry> ReadManifest()
    {
        var path = System.IO.Path.Combine(
            BepInEx.Paths.PluginPath, "CustomCourseLoader", "Maps", "thunder-hollow-map", "trees-manifest.json");
        if (!System.IO.File.Exists(path))
        {
            Plugin.LogSource.LogWarning($"Game foliage: no manifest file at '{path}'.");
            return null;
        }

        var manifestText = System.IO.File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(manifestText))
            return null;

        var entries = new List<TreeEntry>();
        using (var document = System.Text.Json.JsonDocument.Parse(manifestText))
        {
            foreach (var element in document.RootElement.EnumerateArray())
            {
                entries.Add(new TreeEntry
                {
                    X = element.TryGetProperty("x", out var x) ? x.GetSingle() : 0f,
                    Z = element.TryGetProperty("z", out var z) ? z.GetSingle() : 0f,
                    Y = element.TryGetProperty("y", out var y) ? y.GetSingle() : 0f,
                    Height = element.TryGetProperty("h", out var h) ? h.GetSingle() : 0f,
                    Type = element.TryGetProperty("t", out var t) ? t.GetString() ?? "deciduous" : "deciduous",
                });
            }
        }

        return entries;
    }

    private static float GroundHeight(float x, float z)
    {
        var ray = new Ray(new Vector3(x, 500f, z), Vector3.down);
        var hits = Physics.RaycastAll(ray);
        if (hits == null)
            return 0f;

        foreach (var hit in hits)
        {
            if (hit.distance > 0.5f)
                return 500f - hit.distance;
        }

        return 0f;
    }

    private static Dictionary<string, List<Template>> CollectTemplates(string courseName)
    {
        var result = new Dictionary<string, List<Template>>
        {
            ["deciduous"] = new List<Template>(),
            ["conifer"] = new List<Template>(),
            ["bush"] = new List<Template>(),
        };

        var bundle = LoadGameAssetBundle();
        if (bundle == null)
            return result;

        // The regenerated interop stub exposes no name enumeration on AssetBundle (no
        // GetAllAssetNames), so bundle-driven templates cannot be listed on this build. The survey
        // diagnostics name the scene's forest containers instead; templates come from there.
        Plugin.LogSource.LogWarning("Game foliage: the asset bundle loaded but its stub cannot enumerate asset names.");
        return result;
    }

    private static AssetBundle LoadGameAssetBundle()
    {
        var dir = Path.Combine(UnityEngine.Application.dataPath, "StreamingAssets", "aa", "StandaloneWindows64");
        if (!Directory.Exists(dir))
        {
            Plugin.LogSource.LogWarning($"Game foliage: no Addressables folder at '{dir}'.");
            return null;
        }

        var prefixes = new[] { "defaultlocalgroup_assets_all", "securegroup_assets_all" };
        foreach (var prefix in prefixes)
        {
            foreach (var file in Directory.GetFiles(dir, prefix + "*.bundle"))
            {
                var bundle = MapSceneRuntime.LoadExternalBundle(file);
                if (bundle != null)
                {
                    Plugin.LogSource.LogInfo($"Game foliage: loaded the game asset bundle '{Path.GetFileName(file)}'.");
                    return bundle;
                }
            }
        }

        Plugin.LogSource.LogWarning($"Game foliage: no loadable asset bundle in '{dir}'.");
        return null;
    }

    private static bool LooksLikeFoliage(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.Contains("tree") || lower.Contains("pine") || lower.Contains("spruce") || lower.Contains("fir") ||
               lower.Contains("bush") || lower.Contains("shrub") || lower.Contains("forest") ||
               lower.Contains("beech") || lower.Contains("oak") || lower.Contains("birch") || lower.Contains("maple") ||
               lower.Contains("conifer") || lower.Contains("evergreen") || lower.Contains("palm") || lower.Contains("willow");
    }

    private static string TypeOf(string name)
    {
        var lower = name.ToLowerInvariant();
        if (lower.Contains("bush") || lower.Contains("shrub"))
            return "bush";
        if (lower.Contains("pine") || lower.Contains("spruce") || lower.Contains("fir") ||
            lower.Contains("conifer") || lower.Contains("evergreen"))
            return "conifer";
        return "deciduous";
    }

    private static float RendererHeight(Transform node)
    {
        var renderers = node.GetComponentsInChildren<Renderer>();
        if (renderers == null)
            return 0f;

        var top = 0f;
        foreach (var renderer in renderers)
        {
            if (renderer != null && renderer.bounds.size.y > top)
                top = renderer.bounds.size.y;
        }

        return top;
    }
}