using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Names the pink thing an imported map draws, without the game.
///
/// A magenta shape on screen has three possible causes, and none of them are obvious from a
/// screenshot: a material whose shader variant was stripped out of the bundle, a texture slot that
/// arrived empty (Unity samples its magenta missing-texture fill), or geometry that genuinely carries
/// a magenta colour. This probe renders the built scene from each hole's tee the way a player sees it,
/// finds the magenta pixels, and prints the renderers standing behind each cluster - object path,
/// material, shader, keywords, texture and world position - so the build log says which object it is
/// instead of a person searching screenshots for it.
/// </summary>
public static class MagentaObjectProbe
{
    const int RenderWidth = 1280;
    const int RenderHeight = 720;
    const int MaxViewpoints = 6;
    const int MaxSuspectsPerCluster = 6;

    [Serializable]
    class BuildConfig
    {
        public string courseId = "ThunderHollow";
        public string sceneId = "";
    }

    [Serializable]
    class BasketPoint
    {
        public float x;
        public float z;
    }

    [Serializable]
    class HoleView
    {
        public int holeNumber;
        public float x;
        public float z;
        public BasketPoint basket;
    }

    [Serializable]
    class HoleViews
    {
        public List<HoleView> holes = new List<HoleView>();
    }

    public static void Run()
    {
        var cfg = JsonUtility.FromJson<BuildConfig>(File.ReadAllText("Assets/Data/course-build.json"));
        if (string.IsNullOrWhiteSpace(cfg.sceneId)) cfg.sceneId = cfg.courseId;
        var scenePath = "Assets/Scenes/" + cfg.sceneId + ".unity";
        var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        if (scene == null)
        {
            Debug.LogError($"magenta probe: could not open {scenePath}");
            return;
        }

        // The census reads the scene, so it runs after the scene is open.
        CensusSceneMaterials();
        var views = LoadOptionalJson<HoleViews>("Assets/Data/holes.json");
        var viewpoints = BuildViewpoints(views);
        if (viewpoints.Count == 0)
        {
            Debug.LogWarning($"magenta probe: no tee/basket viewpoints found for '{cfg.courseId}'");
            return;
        }

        var camera = new GameObject("MagentaProbeCamera");
        camera.layer = 0;
        var cam = camera.AddComponent<Camera>();
        cam.allowHDR = false;
        cam.allowMSAA = false;
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = Color.black;
        cam.farClipPlane = 400f;

        var renderTexture = new RenderTexture(RenderWidth, RenderHeight, 24);
        var readback = new Texture2D(RenderWidth, RenderHeight, TextureFormat.RGB24, false);
        int totalMagenta = 0;
        foreach (var (eye, target, holeNumber) in viewpoints)
        {
            camera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(target - eye, Vector3.up));
            cam.targetTexture = renderTexture;
            cam.Render();
            RenderTexture.active = renderTexture;
            readback.ReadPixels(new Rect(0, 0, RenderWidth, RenderHeight), 0, 0);
            readback.Apply();
            RenderTexture.active = null;

            var pixels = readback.GetPixels32();
            var magenta = new List<int>();
            int errorFill = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                if (!IsMagenta(pixels[i]))
                    continue;
                magenta.Add(i);
                if (IsErrorFill(pixels[i]))
                    errorFill++;
            }

            totalMagenta += magenta.Count;
            Debug.Log($"magenta probe hole {holeNumber}: {magenta.Count} magenta pixels of {pixels.Length} ({errorFill} of them are Unity's error fill)");
            if (magenta.Count == 0)
                continue;

            foreach (var cluster in ClusterPixels(magenta, RenderWidth, RenderHeight))
            {
                var cx = cluster.MinX + (cluster.MaxX - cluster.MinX) * 0.5f;
                var cy = cluster.MinY + (cluster.MaxY - cluster.MinY) * 0.5f;
                var suspects = FindSuspects(cam, cluster);
                Debug.Log($"magenta probe hole {holeNumber}: cluster x {cluster.MinX}..{cluster.MaxX}, y {cluster.MinY}..{cluster.MaxY} ({cluster.Count} px) - " +
                    $"{suspects.Count} renderer(s) behind it: {string.Join(" || ", suspects.Take(MaxSuspectsPerCluster))}");
            }
        }

        Debug.Log($"magenta probe '{cfg.courseId}': {totalMagenta} magenta pixels across {viewpoints.Count} viewpoint(s)" +
            (totalMagenta == 0 ? " - the map draws nothing pink" : ""));

        RenderTexture.active = null;
        UnityEngine.Object.DestroyImmediate(renderTexture);
        UnityEngine.Object.DestroyImmediate(readback);
        UnityEngine.Object.DestroyImmediate(camera);
    }

    // The build-time side of the same identification: every material the scene carries, checked for
    // the two conditions that come out magenta - no material at all, an error shader, or a texture
    // slot that arrived empty. Named here so a pink object is in the build log before anyone plays it.
    static void CensusSceneMaterials()
    {
        var offenders = new List<string>();
        int checkedCount = 0;
        foreach (var renderer in UnityEngine.Object.FindObjectsOfType<Renderer>())
        {
            if (renderer == null) continue;
            var materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                var material = materials[i];
                checkedCount++;
                if (material == null)
                {
                    offenders.Add($"{DescribePath(renderer.transform)} [{i}] has no material at all");
                    continue;
                }
                var shader = material.shader;
                if (shader == null || shader.name == "Hidden/InternalErrorShader")
                {
                    offenders.Add($"{DescribePath(renderer.transform)} [{i}] material '{material.name}' has shader '{shader?.name ?? "<none>"}' (error shader - Unity draws magenta)");
                    continue;
                }
                var emptySlots = new List<string>();
                foreach (var slot in new[] { "_MainTex", "_BaseMap", "_Albedo", "_DiffuseMap" })
                {
                    var id = Shader.PropertyToID(slot);
                    if (material.HasProperty(id) && material.GetTexture(id) == null)
                        emptySlots.Add(slot);
                }
                if (emptySlots.Count > 0)
                    offenders.Add($"{DescribePath(renderer.transform)} [{i}] material '{material.name}' on '{shader.name}' has empty slot(s) {string.Join(",", emptySlots)} (Unity samples its magenta fill)");
            }
        }

        Debug.Log($"magenta probe material census: {checkedCount} material slot(s) checked, {offenders.Count} would draw magenta");
        foreach (var offender in offenders.Take(40))
            Debug.LogWarning($"magenta probe census: {offender}");
        if (offenders.Count > 40)
            Debug.LogWarning($"magenta probe census: {offenders.Count - 40} more offender(s) not listed");
    }

    static List<(Vector3 eye, Vector3 target, int holeNumber)> BuildViewpoints(HoleViews views)
    {
        var result = new List<(Vector3, Vector3, int)>();
        if (views == null || views.holes == null)
            return result;
        foreach (var hole in views.holes.Take(MaxViewpoints))
        {
            var basket = hole.basket ?? new BasketPoint { x = hole.x + 40f, z = hole.z };
            // A player's eye a couple of metres above the tee, looking down the fairway at the basket.
            var eye = new Vector3(hole.x, 2.2f, hole.z);
            var target = new Vector3(basket.x, 2.0f, basket.z);
            result.Add((eye, target, hole.holeNumber));
        }
        return result;
    }

    static bool IsMagenta(Color32 pixel) =>
        pixel.r > 150 && pixel.g < 100 && pixel.b > 110;

    // Unity's own missing-texture/missing-variant fill, rather than a pink shade of a real colour.
    static bool IsErrorFill(Color32 pixel) =>
        pixel.r > 200 && pixel.g < 60 && pixel.b > 200;

    class Cluster
    {
        public int Count;
        public int MinX, MaxX, MinY, MaxY;
    }

    static List<Cluster> ClusterPixels(List<int> pixelIndexes, int width, int height)
    {
        // Coarse grid clustering: magenta pixels that share a cell belong to one shape on screen.
        var cells = new Dictionary<(int, int), List<(int, int)>>();
        foreach (var index in pixelIndexes)
        {
            var x = index % width;
            var y = index / width;
            var cell = (x / 32, y / 32);
            if (!cells.TryGetValue(cell, out var list))
                cells[cell] = list = new List<(int, int)>();
            list.Add((x, y));
        }

        var clusters = cells.Values
            .Select(points => new Cluster
            {
                Count = points.Count,
                MinX = points.Min(p => p.Item1),
                MaxX = points.Max(p => p.Item1),
                MinY = points.Min(p => p.Item2),
                MaxY = points.Max(p => p.Item2),
            })
            .OrderByDescending(cluster => cluster.Count)
            .Take(24)
            .ToList();
        return clusters;
    }

    static List<string> FindSuspects(Camera camera, Cluster cluster)
    {
        var suspects = new List<(float Area, string Text)>();
        foreach (var renderer in UnityEngine.Object.FindObjectsOfType<Renderer>())
        {
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                continue;
            var bounds = renderer.bounds;
            var min = bounds.min;
            var max = bounds.max;
            float screenMinX = float.MaxValue, screenMaxX = float.MinValue;
            float screenMinY = float.MaxValue, screenMaxY = float.MinValue;
            bool inFront = false;
            for (int corner = 0; corner < 8; corner++)
            {
                var point = new Vector3(
                    (corner & 1) == 0 ? min.x : max.x,
                    (corner & 2) == 0 ? min.y : max.y,
                    (corner & 4) == 0 ? min.z : max.z);
                var screen = camera.WorldToScreenPoint(point);
                if (screen.z < 0f || screen.z > camera.farClipPlane)
                    continue;
                inFront = true;
                // RenderTexture rows run from the top, Unity's screen rows from the bottom.
                var screenY = RenderHeight - screen.y;
                screenMinX = Math.Min(screenMinX, screen.x);
                screenMaxX = Math.Max(screenMaxX, screen.x);
                screenMinY = Math.Min(screenMinY, screenY);
                screenMaxY = Math.Max(screenMaxY, screenY);
            }
            if (!inFront)
                continue;
            // The shape covers the cluster where its screen rectangle overlaps it, not where a corner
            // happens to land - a ground quad spanning the frame has no corner inside a small cluster.
            if (screenMaxX < cluster.MinX - 2 || screenMinX > cluster.MaxX + 2 ||
                screenMaxY < cluster.MinY - 2 || screenMinY > cluster.MaxY + 2)
                continue;

            var material = renderer.sharedMaterial;
            var shader = material?.shader;
            var screenArea = (screenMaxX - screenMinX) * (screenMaxY - screenMinY);
            suspects.Add((screenArea,
                $"area={screenArea:F0}px2 {DescribePath(renderer.transform)} [{material?.name}; shader={shader?.name}; "
                + $"textures=[{string.Join(",", System.Linq.Enumerable.Select(renderer.sharedMaterials, m => m?.mainTexture?.name ?? "<none>"))}]; "
                + $"keywords=[{string.Join(",", material?.shaderKeywords ?? System.Array.Empty<string>())}]; "
                + $"baseColor={(material != null && material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor").ToString("F2") : "<none>")}; "
                + $"pos={bounds.center:F1}]"));
        }
        // Terrain draws through its own renderer, which FindObjectsOfType<Renderer> does not return.
        foreach (var terrain in UnityEngine.Object.FindObjectsOfType<Terrain>())
        {
            if (terrain == null || !terrain.enabled || !terrain.gameObject.activeInHierarchy)
                continue;
            var data = terrain.terrainData;
            if (data == null) continue;
            // Unity 6's Terrain carries no bounds member; its shape is position plus terrainData size.
            var terrainBounds = new Bounds(terrain.transform.position + data.size * 0.5f, data.size);
            float tMinX = float.MaxValue, tMaxX = float.MinValue, tMinY = float.MaxValue, tMaxY = float.MinValue;
            bool tFront = false;
            for (int corner = 0; corner < 8; corner++)
            {
                var point = new Vector3(
                    (corner & 1) == 0 ? terrainBounds.min.x : terrainBounds.max.x,
                    (corner & 2) == 0 ? terrainBounds.min.y : terrainBounds.max.y,
                    (corner & 4) == 0 ? terrainBounds.min.z : terrainBounds.max.z);
                var screen = camera.WorldToScreenPoint(point);
                if (screen.z < 0f || screen.z > camera.farClipPlane)
                    continue;
                tFront = true;
                var screenY = RenderHeight - screen.y;
                tMinX = Math.Min(tMinX, screen.x);
                tMaxX = Math.Max(tMaxX, screen.x);
                tMinY = Math.Min(tMinY, screenY);
                tMaxY = Math.Max(tMaxY, screenY);
            }
            if (!tFront || tMaxX < cluster.MinX - 2 || tMinX > cluster.MaxX + 2 ||
                tMaxY < cluster.MinY - 2 || tMinY > cluster.MaxY + 2)
                continue;
            var area = (tMaxX - tMinX) * (tMaxY - tMinY);
            suspects.Add((area, $"area={area:F0}px2 terrain {DescribePath(terrain.transform)} [pos={terrainBounds.center:F1}]"));
        }
        // The smallest shapes first: the ground and sky overlap every cluster and say nothing useful.
        return suspects.OrderBy(s => s.Area).Select(s => s.Text).ToList();
    }

    static string DescribePath(Transform transform)
    {
        var parts = new List<string>();
        var current = transform;
        while (current != null)
        {
            parts.Insert(0, current.name);
            current = current.parent;
        }
        return string.Join("/", parts);
    }

    static T LoadOptionalJson<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            return JsonUtility.FromJson<T>(File.ReadAllText(path));
        }
        catch (Exception e)
        {
            Debug.LogWarning($"magenta probe: could not read {path}: {e.Message}");
            return null;
        }
    }
}
