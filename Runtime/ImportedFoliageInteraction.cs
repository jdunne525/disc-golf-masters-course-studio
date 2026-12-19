using Dgm;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.SceneManagement;
using NumericsVector = System.Numerics.Vector3;

namespace DgmCustomCourses;

// Optional approximation for imported terrain trees and bushes. It uses only
// loader-owned data and never creates native foliage colliders or calls Classify.
internal static class ImportedFoliageInteraction
{
    private const float CellSize = 16f;
    private const int MaxTrees = 3000;
    private const int MaxSceneVolumes = 12000;
    private const float ImpactCooldown = 0.2f;
    // A disc slower than this is landing or resting; the drag would only pin it at the volume's
    // edge, so the game's own sweep - which needs real leaf surfaces along its rays - is left alone.
    private const float MinDragSpeed = 2.5f;
    // Fallback only: the slowdown factor is the game's own leaf retention when it can be read
    // from the game's FoliageCollider, so an imported hit costs the disc what a real-tree hit does.
    private const float FallbackSpeedFactor = 0.82f;
    private const int MaxHitLogs = 8;
    private readonly record struct Volume(NumericsVector Center, NumericsVector Radii);
    private sealed class DiscState
    {
        public Vector3 Previous;
        public bool Valid;
        // Foliage-drag episode bookkeeping: the game's own sweep re-tests the disc against the
        // foliage every physics step while it is inside, so the drag is applied per step and
        // logged per crossing, not once per entry.
        public bool Inside;
        public float AudioNext;
        public float EpisodeStartSpeed;
        public float EpisodeSteps;
        public Vector3 EpisodePoint;
    }
    private static readonly List<Volume> Volumes = new();
    private static readonly Dictionary<(int, int), List<int>> Cells = new();
    private static readonly Dictionary<int, DiscState> Discs = new();
    private static readonly HashSet<int> Visited = new();
    private static bool _reportedHit;
    private static bool _reportedAudioFailure;
    private static bool _warnedMaxVolumes;
    private static int _episodeLogs;
    private static bool _loggedWatched;
    private static bool _warnedMissingDisc;
    private static bool _loggedFixedUpdateSeam;
    private static bool _loggedSweepSeam;
    private static double _lastStepTime = double.NegativeInfinity;
    private static float _speedFactor = float.NaN;

    internal static void Reset()
    {
        Volumes.Clear(); Cells.Clear(); Discs.Clear(); Visited.Clear();
        _reportedHit = false; _reportedAudioFailure = false; _warnedMaxVolumes = false;
        _episodeLogs = 0; _loggedWatched = false; _warnedMissingDisc = false;
        _lastStepTime = double.NegativeInfinity;
    }

    // The game's own foliage-retention constants, read once from the game's FoliageCollider type.
    // This is a plain static-field read of values the game itself sets; no game method is called.
    // A read that fails or answers an impossible value falls back to the previous approximation.
    private static float SpeedFactor
    {
        get
        {
            if (!float.IsNaN(_speedFactor)) return _speedFactor;
            _speedFactor = FallbackSpeedFactor;
            float leaf = 0f, branch = 0f;
            bool leafRead = false, branchRead = false;
            try { leaf = FoliageCollider.k_LeafVelocityKept; leafRead = true; } catch { }
            try { branch = FoliageCollider.k_BranchVelocityKept; branchRead = true; } catch { }
            var plausible = leafRead && leaf > 0.05f && leaf < 0.999f;
            Plugin.LogSource.LogInfo(
                $"Imported foliage slowdown uses the game's own leaf retention: " +
                $"leaf={(leafRead ? leaf.ToString("0.###") : "unreadable")}, " +
                $"branch={(branchRead ? branch.ToString("0.###") : "unreadable")}; " +
                $"applying {(plausible ? leaf.ToString("0.###") : $"the fallback {FallbackSpeedFactor:0.###}")} per physics step while a disc is inside a canopy volume.");
            if (plausible) _speedFactor = leaf;
            return _speedFactor;
        }
    }

    // One line per seam so a game run says which physics hook actually fires on this build; the
    // Unity-message invoker can bypass a Harmony patch on a MonoBehaviour message, and the
    // SweepFoliage call is game code calling game code, which always runs when the disc sweeps.
    internal static void OnSeamFired(string seam)
    {
        if (seam == "DiscCollision.FixedUpdate")
        {
            if (_loggedFixedUpdateSeam) return;
            _loggedFixedUpdateSeam = true;
        }
        else
        {
            if (_loggedSweepSeam) return;
            _loggedSweepSeam = true;
        }
        Plugin.LogSource.LogInfo($"Imported foliage interaction seam fired: {seam}.");
    }

    internal static void OnDiscPhysicsStep(DiscCollision collision)
    {
        // Both seams can fire in the same physics step; process each step once.
        var stepTime = Time.fixedTime;
        if (stepTime == _lastStepTime) return;
        _lastStepTime = stepTime;
        OnDiscPhysicsStepCore(collision);
    }

    private static void OnDiscPhysicsStepCore(DiscCollision collision)
    {
        if (Volumes.Count == 0 || !CourseScenePatcher.IsImportedMapActive || collision == null) return;
        try
        {
            var disc = collision.disc;
            var body = collision.rb;
            if (disc == null || body == null)
            {
                if (!_warnedMissingDisc)
                {
                    _warnedMissingDisc = true;
                    Plugin.LogSource.LogWarning($"Imported foliage interaction saw a disc collider without its {(disc == null ? "disc" : "rigidbody")} reference; the slowdown stays off for this disc.");
                }
                return;
            }
            var id = collision.GetInstanceID();
            if (!Discs.TryGetValue(id, out var state)) Discs[id] = state = new DiscState();
            var current = body.position;
            if (!float.IsFinite(current.x) || !float.IsFinite(current.y) || !float.IsFinite(current.z))
            {
                state.Valid = false;
                return;
            }
            if (!disc.IsThrown || disc.ThrowComplete)
            {
                state.Valid = false;
                return;
            }
            if (!_loggedWatched)
            {
                _loggedWatched = true;
                int maxFoliageHits = 0, foliageRayCount = 0;
                try { maxFoliageHits = DiscCollision.k_MaxFoliageHits; foliageRayCount = DiscCollision.k_FoliageRayCount; } catch { }
                Plugin.LogSource.LogInfo(
                    $"Imported foliage interaction is watching the thrown disc at ({current.x:0.0},{current.y:0.0},{current.z:0.0}) " +
                    $"over {Volumes.Count} canopy volume(s); the game's own leaf retention {SpeedFactor:0.###} is applied per physics step inside a canopy volume " +
                    $"(the game's own sweep uses {foliageRayCount} ray(s) and up to {maxFoliageHits} foliage hit(s) per sweep).");
            }
            var previous = state.Previous;
            var hadPrevious = state.Valid;
            state.Previous = current;
            state.Valid = true;
            if (!hadPrevious) return;
            var velocity = body.linearVelocity;
            var speed = velocity.magnitude;
            if (!float.IsFinite(speed) || speed < MinDragSpeed || (current - previous).sqrMagnitude > 10000f)
            {
                if (state.Inside) EndEpisode(state, speed);
                return;
            }

            // A crossing counts when the step's segment enters a volume or the disc already sits
            // inside one: the game's sweep applies its leaf retention again every step while the
            // disc is still in the leaves, and that repeated application is the drag a player feels.
            var inside = TryFindEntry(previous, current, out var point) || TryFindInside(current, out point);
            if (!inside)
            {
                if (state.Inside) EndEpisode(state, speed);
                return;
            }

            var factor = SpeedFactor;
            body.linearVelocity = velocity * factor;
            if (!state.Inside)
            {
                state.Inside = true;
                state.EpisodeStartSpeed = speed;
                state.EpisodeSteps = 0f;
                state.EpisodePoint = point;
                if (!_reportedHit)
                {
                    _reportedHit = true;
                    Plugin.LogSource.LogInfo($"Experimental imported foliage interaction is dragging the disc through a canopy volume at ({point.x:0.0},{point.y:0.0},{point.z:0.0}) with the game's own leaf retention {factor:0.###} per physics step.");
                }
            }
            state.EpisodeSteps += 1f;
            if (Time.time >= state.AudioNext)
            {
                state.AudioNext = Time.time + ImpactCooldown;
                try
                {
                    var audio = collision.audioDiscComponent;
                    if (audio != null) audio.OnFoliageCollision(speed, point);
                }
                catch (Exception ex)
                {
                    if (!_reportedAudioFailure) { _reportedAudioFailure = true; Plugin.LogSource.LogWarning($"Imported foliage sound was unavailable: {ex.Message}"); }
                }
            }
        }
        catch (Exception ex)
        {
            if (!_reportedHit) { _reportedHit = true; Plugin.LogSource.LogWarning($"Imported foliage interaction failed: {ex.Message}"); }
        }
    }

    // One summary per crossing, so a log stays readable when a disc ploughs through several crowns.
    private static void EndEpisode(DiscState state, float exitSpeed)
    {
        state.Inside = false;
        if (state.EpisodeSteps < 1f) return;
        if (_episodeLogs >= MaxHitLogs) return;
        _episodeLogs++;
        var start = state.EpisodeStartSpeed;
        var point = state.EpisodePoint;
        Plugin.LogSource.LogInfo(
            $"Imported foliage drag crossing #{_episodeLogs}: {state.EpisodeSteps:0} physics step(s) in the canopy, " +
            $"{start:0.0} m/s to {exitSpeed:0.0} m/s, ending near ({point.x:0.0},{point.y:0.0},{point.z:0.0}).");
    }

    internal static void AddTerrain(Terrain terrain, Il2CppReferenceArray<TreePrototype> prototypes)
    {
        if (terrain == null || terrain.terrainData == null || prototypes == null) return;
        try
        {
            var data = terrain.terrainData;
            if (UnityMember.Get<int> (data, "treeInstanceCount") > MaxTrees)
            {
                Plugin.LogSource.LogWarning($"Imported foliage interaction skipped: more than {MaxTrees} terrain trees.");
                return;
            }
            var boundsByPrototype = new Dictionary<int, Bounds>();
            for (var i = 0; i < prototypes.Length; i++)
            {
                var prefab = prototypes[i] == null ? null : prototypes[i].prefab;
                if (prefab != null && ImportedTreeCollisionProxies.TryFindFoliageBounds(prefab, out var bounds) &&
                    bounds.size.x > 0.1f && bounds.size.y > 0.1f && bounds.size.z > 0.1f)
                    boundsByPrototype[i] = bounds;
            }
            var trees = data.treeInstances;
            var countBefore = Volumes.Count;
            var terrainScale = terrain.transform.lossyScale;
            for (var i = 0; trees != null && i < trees.Length; i++)
            {
                var tree = trees[i];
                if (!boundsByPrototype.TryGetValue(tree.prototypeIndex, out var bounds)) continue;
                var instanceScale = new Vector3(tree.widthScale, tree.heightScale, tree.widthScale);
                var rotation = Quaternion.Euler(0f, tree.rotation * UnityMath.Rad2Deg, 0f);
                var localCenter = Vector3.Scale(tree.position, data.size) + rotation * Vector3.Scale(bounds.center, instanceScale);
                var worldCenter = terrain.transform.TransformPoint(localCenter);
                var extents = Vector3.Scale(bounds.extents, instanceScale);
                var horizontal = Mathf.Clamp(Mathf.Max(Mathf.Abs(extents.x * terrainScale.x), Mathf.Abs(extents.z * terrainScale.z)) * 0.7f, 0.25f, 8f);
                var vertical = Mathf.Clamp(Mathf.Abs(extents.y * terrainScale.y) * 0.7f, 0.25f, 20f);
                AddVolume(worldCenter, horizontal, vertical);
            }
            Plugin.LogSource.LogInfo($"Prepared {Volumes.Count - countBefore} experimental imported foliage interaction volumes for '{terrain.name}'.");
        }
        catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not prepare imported foliage interaction: {ex.Message}"); }
    }

    // The tree manifest a map ships beside its bundle, resolved from the course's own bundle path
    // ("Maps/<folder>/scene.bundle" -> <library>/Maps/<folder>/trees-manifest.json), or null when the
    // course names no map bundle. This is the map's designed drag set: one species-tuned ellipsoid
    // per drawn tree and bush.
    internal static string ManifestPathFor(string bundleRelativePath)
    {
        if (string.IsNullOrWhiteSpace(bundleRelativePath)) return null;
        var normalized = bundleRelativePath.Replace('/', System.IO.Path.DirectorySeparatorChar)
                                           .Replace('\\', System.IO.Path.DirectorySeparatorChar);
        var folder = System.IO.Path.GetDirectoryName(normalized);
        if (string.IsNullOrEmpty(folder)) return null;
        return System.IO.Path.Combine(ContentRoots.LibraryFolder, folder, "trees-manifest.json");
    }

    internal static void AddSceneRenderers(Scene scene, string courseName, string manifestPath = null)
    {
        // Scene.isLoaded reads false on this build's interop; validity is what matters here.
        if (!scene.IsValid()) return;

        // When the map bundles its own tree manifest, that manifest is the designed drag set and the
        // renderer scan is skipped: the scan drags every foliage-named renderer it finds, and on a
        // baked map that includes the walk-through underbrush and the ground tufts Studio grows in
        // its woods - the 2026-12-19 hole-7 report was exactly this, a lie with no manifest tree
        // within 25 m whose every throw was dragged from the first physics step by underbrush
        // volumes. The builder's own contract keeps underbrush out of the drag ("runtime foliage
        // volumes stay tree-only"), and the manifest honours it.
        if (!string.IsNullOrEmpty(manifestPath) && System.IO.File.Exists(manifestPath))
        {
            Plugin.LogSource.LogInfo(
                $"Skipped the scene-foliage renderer scan for '{courseName}': the map bundles its own " +
                $"tree manifest, so only its drawn trees and bushes will drag discs; the scan would " +
                "otherwise also drag the walk-through underbrush and ground tufts.");
            return;
        }
        try
        {
            var roots = scene.GetRootGameObjects();
            var examined = 0;
            var added = 0;
            var examples = new List<string>(8);
            var maxHorizontalSize = 0f;
            for (var rootIndex = 0; roots != null && rootIndex < roots.Length; rootIndex++)
            {
                var root = roots[rootIndex];
                if (root == null) continue;
                var renderers = root.GetComponentsInChildren<Renderer>(true);
                for (var i = 0; renderers != null && i < renderers.Length; i++)
                {
                    var renderer = renderers[i];
                    if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy || !IsFoliageRenderer(renderer)) continue;
                    examined++;
                    var bounds = renderer.bounds;
                    var size = bounds.size;
                    if (!IsFinite(bounds.center) || !IsFinite(size) || size.sqrMagnitude < 0.01f || size.y > 80f || Mathf.Max(size.x, size.z) > 80f)
                        continue;

                    maxHorizontalSize = Mathf.Max(maxHorizontalSize, size.x, size.z);
                    var horizontal = Mathf.Clamp(Mathf.Max(size.x, size.z) * 0.35f, 0.35f, 5f);
                    var vertical = Mathf.Clamp(size.y * 0.35f, 0.65f, 12f);
                    if (!AddVolume(bounds.center, horizontal, vertical)) continue;
                    added++;
                    if (examples.Count < 8) examples.Add($"{renderer.name} [{string.Join(",", renderer.sharedMaterials.Where(material => material != null).Select(material => material.name).Distinct().Take(2))}]");
                }
            }

            var sample = examples.Count == 0 ? "none" : string.Join("; ", examples);
            Plugin.LogSource.LogInfo($"Prepared {added}/{examined} experimental scene-foliage interaction volumes for '{courseName}' (largest candidate renderer {maxHorizontalSize:F1}m; examples: {sample}).");
        }
        catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not prepare scene-foliage interaction volumes for '{courseName}': {ex.Message}"); }
    }

    // The tree manifest we ship beside the bundle names every drawn tree's and bush's position,
    // height and species, so the drag volumes come from that data: the map's own list, species-tuned
    // and free of the walk-through underbrush the renderer scan cannot tell apart from a canopy.
    internal static void AddFromManifest(string manifestPath)
    {
        try
        {
            var path = manifestPath;
            if (string.IsNullOrEmpty(path))
            {
                Plugin.LogSource.LogWarning("Imported foliage interaction: the course names no map bundle, so there is no tree manifest to build volumes from.");
                return;
            }
            if (!System.IO.File.Exists(path))
            {
                Plugin.LogSource.LogWarning($"Imported foliage interaction: no tree manifest at '{path}'.");
                return;
            }

            var text = System.IO.File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text))
                return;

            using var document = System.Text.Json.JsonDocument.Parse(text);
            var countBefore = Volumes.Count;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (Volumes.Count >= MaxSceneVolumes)
                    break;

                var x = element.TryGetProperty("x", out var xe) ? xe.GetSingle() : 0f;
                var z = element.TryGetProperty("z", out var ze) ? ze.GetSingle() : 0f;
                var y = element.TryGetProperty("y", out var ye) ? ye.GetSingle() : 0f;
                var h = element.TryGetProperty("h", out var he) ? he.GetSingle() : 0f;
                var type = element.TryGetProperty("t", out var te) ? te.GetString() ?? "deciduous" : "deciduous";
                if (h <= 0.1f)
                    continue;

                // A bush is short and wide; a conifer is tall and narrow; a broadleaf is in between.
                // The ellipsoid is inset from the visible crown so the disc slows inside the leaves
                // rather than at their outer edge, and stays clear of the trunk column.
                float horizontal, vertical, centerY;
                if (type == "bush")
                {
                    horizontal = Mathf.Clamp(h * 0.45f, 0.3f, 4f);
                    vertical = Mathf.Clamp(h * 0.4f, 0.3f, 2.5f);
                    centerY = y + h * 0.4f;
                }
                else if (type == "conifer")
                {
                    horizontal = Mathf.Clamp(h * 0.22f, 0.3f, 3f);
                    vertical = Mathf.Clamp(h * 0.45f, 0.65f, 10f);
                    centerY = y + h * 0.55f;
                }
                else
                {
                    horizontal = Mathf.Clamp(h * 0.32f, 0.35f, 5f);
                    vertical = Mathf.Clamp(h * 0.4f, 0.65f, 8f);
                    centerY = y + h * 0.5f;
                }

                AddVolume(new Vector3(x, centerY, z), horizontal, vertical);
            }

            var added = Volumes.Count - countBefore;
            Plugin.LogSource.LogInfo($"Prepared {added} imported foliage interaction volumes from the tree manifest for foliage slowdown.");
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"Could not prepare manifest foliage interaction volumes: {ex.Message}");
        }
    }

    private static bool IsFoliageRenderer(Renderer renderer)
    {
        if (HasFoliageWord(renderer.name) || HasFoliageWord(renderer.gameObject.name)) return true;
        var materials = renderer.sharedMaterials;
        for (var i = 0; materials != null && i < materials.Length; i++)
            if (materials[i] != null && HasFoliageWord(materials[i].name))
                return true;
        return false;
    }

    private static bool HasFoliageWord(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        return value.IndexOf("leaf", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("foliage", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("plant", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("bush", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("shrub", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("grass", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("branch", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("spruce", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("cvet", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("flower", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("conifer", StringComparison.OrdinalIgnoreCase) >= 0 ||
               value.IndexOf("vegetation", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool AddVolume(Vector3 center, float horizontal, float vertical)
    {
        if (Volumes.Count >= MaxSceneVolumes)
        {
            if (!_warnedMaxVolumes)
            {
                _warnedMaxVolumes = true;
                Plugin.LogSource.LogWarning($"Imported foliage interaction volume limit ({MaxSceneVolumes}) reached; remaining foliage was skipped.");
            }
            return false;
        }

        var volume = new Volume(ToNumerics(center), new NumericsVector(horizontal, vertical, horizontal));
        var index = Volumes.Count;
        Volumes.Add(volume);
        for (var x = Cell(center.x - horizontal); x <= Cell(center.x + horizontal); x++)
        for (var z = Cell(center.z - horizontal); z <= Cell(center.z + horizontal); z++)
        {
            if (!Cells.TryGetValue((x, z), out var entries)) Cells[(x, z)] = entries = new List<int>();
            entries.Add(index);
        }
        return true;
    }

    private static bool IsFinite(Vector3 value) => float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);

    private static bool TryFindEntry(Vector3 from, Vector3 to, out Vector3 point)
    {
        point = default;
        var minX = Cell(Mathf.Min(from.x, to.x)); var maxX = Cell(Mathf.Max(from.x, to.x));
        var minZ = Cell(Mathf.Min(from.z, to.z)); var maxZ = Cell(Mathf.Max(from.z, to.z));
        if ((long)(maxX - minX + 1) * (maxZ - minZ + 1) > 256) return false;
        var first = float.PositiveInfinity;
        Visited.Clear();
        for (var x = minX; x <= maxX; x++)
        for (var z = minZ; z <= maxZ; z++)
        {
            if (!Cells.TryGetValue((x, z), out var entries)) continue;
            foreach (var index in entries)
            {
                if (!Visited.Add(index)) continue;
                var volume = Volumes[index];
                if (ImportedFoliageGeometry.TryEnterEllipsoid(ToNumerics(from), ToNumerics(to), volume.Center, volume.Radii, out var t) && t < first)
                    first = t;
            }
        }
        if (float.IsPositiveInfinity(first)) return false;
        point = Vector3.Lerp(from, to, first);
        return true;
    }

    private static bool TryFindInside(Vector3 point, out Vector3 nearest)
    {
        nearest = default;
        var x = Cell(point.x);
        var z = Cell(point.z);
        if (!Cells.TryGetValue((x, z), out var entries)) return false;
        foreach (var index in entries)
        {
            var volume = Volumes[index];
            if (ImportedFoliageGeometry.ContainsEllipsoid(ToNumerics(point), volume.Center, volume.Radii))
            {
                nearest = point;
                return true;
            }
        }
        return false;
    }

    private static int Cell(float coordinate) => Mathf.FloorToInt(coordinate / CellSize);
    private static NumericsVector ToNumerics(Vector3 value) => new(value.x, value.y, value.z);
}
