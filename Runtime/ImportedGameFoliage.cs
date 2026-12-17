using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DgmCustomCourses;

// Imported maps used to carry Studio's own baked trees and bushes, whose solid capsule and sphere
// colliders make discs bounce off foliage like it were rock. The game's own courses place forest
// objects without solid leaf colliders, so discs pass through branches and leaves instead of
// stopping dead. The bundle now ships only a tree manifest (mirrored positions, heights, species);
// this swaps in clones of the base course's forest prefabs at those spots: the game's meshes, the
// game's colliders and the game's disc behaviour, at Studio's coordinates and heights.
internal static class ImportedGameFoliage
{
    private const string ManifestAssetName = "Assets/Data/trees-manifest.json";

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

    public static void ReplaceStudioFoliage(Scene mapScene, string baseSceneName, string courseName)
    {
        var templates = CollectTemplates(baseSceneName);
        if (templates["deciduous"].Count == 0 && templates["conifer"].Count == 0 && templates["bush"].Count == 0)
        {
            Plugin.LogSource.LogWarning($"Game foliage: no forest templates found in '{baseSceneName}'; the round keeps whatever the bundle renders.");
            return;
        }

        var entries = ReadManifest();
        if (entries == null || entries.Count == 0)
        {
            Plugin.LogSource.LogWarning($"Game foliage: '{courseName}' carries no tree manifest; the round keeps whatever the bundle renders.");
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

            // The forest prefabs sit in an inactive container; the clone inherits that state.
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
        // The bundle loads as a streamed scene bundle, which forbids LoadAsset entirely, so the
        // manifest ships as a plain file beside the bundle in the plugin folder.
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

    private static Dictionary<string, List<Template>> CollectTemplates(string baseSceneName)
    {
        var result = new Dictionary<string, List<Template>>
        {
            ["deciduous"] = new List<Template>(),
            ["conifer"] = new List<Template>(),
            ["bush"] = new List<Template>(),
        };

        if (string.IsNullOrWhiteSpace(baseSceneName))
            return result;

        var scene = SceneManager.GetSceneByName(baseSceneName);
        if (!scene.IsValid())
            return result;

        var forest = FindForestTransform(scene);
        if (forest == null)
            return result;

        for (var c = 0; c < forest.childCount; c++)
        {
            var child = forest.GetChild(c);
            var height = RendererHeight(child);
            if (height < 0.5f)
                continue;

            result[TypeOf(child.name)].Add(new Template { Go = child.gameObject, Height = height });
        }

        return result;
    }

    private static Transform FindForestTransform(Scene scene)
    {
        foreach (var root in scene.GetRootGameObjects())
        {
            var lower = root.name.ToLowerInvariant();
            if (!lower.Contains("forest"))
                continue;

            for (var c = 0; c < root.transform.childCount; c++)
            {
                var child = root.transform.GetChild(c);
                if (child.name.ToLowerInvariant().Contains("forest"))
                    return child;
            }

            return root.transform;
        }

        foreach (var root in scene.GetRootGameObjects())
        {
            if (!root.name.ToLowerInvariant().Contains("environment"))
                continue;

            for (var c = 0; c < root.transform.childCount; c++)
            {
                var child = root.transform.GetChild(c);
                if (child.name.ToLowerInvariant().Contains("forest"))
                    return child;
            }
        }

        return null;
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