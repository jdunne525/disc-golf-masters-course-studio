// Batchmode probe: the course bundle is a streamed scene bundle, so LoadAllAssets is refused;
// every non-scene asset (materials included) still loads by name. The magenta-quads hunt needs
// exactly that: a bundle's shaders come from inside the bundle, so a shader the builder never
// packed shows up here as a null or error shader on its material - the same failure the game
// renders as magenta. The project scene is then opened to name the objects and positions that
// carry each broken material.
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class BundleProbe
{
    public static void Run()
    {
        var bundlePath = System.Environment.GetEnvironmentVariable("BUNDLE_PROBE_PATH");
        if (string.IsNullOrEmpty(bundlePath)) bundlePath = "Assets/../build/scene";
        if (!File.Exists(bundlePath))
        {
            Debug.LogError("BUNDLE_PROBE: no bundle at " + bundlePath);
            return;
        }
        var loaded = AssetBundle.LoadFromFile(bundlePath);
        if (loaded == null)
        {
            Debug.LogError("BUNDLE_PROBE: LoadFromFile failed: " + bundlePath);
            return;
        }
        var brokenNames = new HashSet<string>();
        var names = loaded.GetAllAssetNames();
        int materials = 0;
        foreach (var name in names)
        {
            if (!name.EndsWith(".mat")) continue;
            var mat = loaded.LoadAsset<Material>(name);
            if (mat == null) continue;
            materials++;
            if (mat.shader == null || mat.shader.name == "Hidden/InternalErrorShader")
                brokenNames.Add(mat.name);
        }
        Debug.Log("BUNDLE_PROBE: " + names.Length + " assets, " + materials + " materials, " + brokenNames.Count + " with a missing shader");
        foreach (var n in brokenNames) Debug.Log("BUNDLE_PROBE broken material: " + n);

        // Name the objects: the builder's scene lives beside the bundle in the project.
        var sceneId = System.Environment.GetEnvironmentVariable("BUNDLE_PROBE_SCENE");
        if (string.IsNullOrEmpty(sceneId)) { loaded.Unload(false); return; }
        var scenePath = "Assets/Scenes/" + sceneId + ".unity";
        if (!File.Exists(scenePath)) { loaded.Unload(false); return; }
        var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
        var report = new StringBuilder();
        int hits = 0;
        foreach (var root in scene.GetRootGameObjects())
        {
            foreach (var rend in root.GetComponentsInChildren<Renderer>(true))
            {
                var mat = rend.sharedMaterial;
                if (mat == null) continue;
                if (brokenNames.Contains(mat.name) || brokenByShaderName.Contains(mat.shader == null ? "" : mat.shader.name))
                {
                    hits++;
                    if (hits <= 40) report.AppendLine(rend.name + " @ " + PathOf(rend.transform) + " pos=" + rend.transform.position + " mat=" + mat.name + " shader=" + (mat.shader == null ? "-" : mat.shader.name));
                }
            }
        }
        Debug.Log("BUNDLE_PROBE: " + hits + " scene renderers carry a broken material");
        Debug.Log(report.ToString());
        EditorSceneManager.CloseScene(scene, true);
        loaded.Unload(false);
    }

    // Shader names that mean "the bundle did not carry this shader"; the project scene always
    // resolves shaders, so the match there is by material name against the bundle's broken ones.
    static readonly HashSet<string> brokenByShaderName = new HashSet<string>
    {
        "Hidden/InternalErrorShader",
        "Hidden/InternalShaderLoading",
    };

    static string PathOf(Transform t)
    {
        var sb = new StringBuilder(t.name);
        while (t.parent != null) { t = t.parent; sb.Insert(0, t.name + "/"); }
        return sb.ToString();
    }
}