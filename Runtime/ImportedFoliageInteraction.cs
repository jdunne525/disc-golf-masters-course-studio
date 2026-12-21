using Dgm;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.SceneManagement;
using NumericsVector = System.Numerics.Vector3;

namespace DgmCustomCourses;

// Foliage interaction for imported maps, on by default for every imported round.
//
// The game's own trees react to a disc through FoliageCollider.HitLeaf, driven by the game's
// foliage sweep raycasting real tree colliders; imported maps ship baked foliage renderers with
// no native colliders, so the game's sweep never sees them. This class gives the game's reaction
// something to react to, in two layers:
//
//  1. Detection (precise): the drawn trees' own leaf-card meshes - the geometry the player sees -
//     are indexed once per prototype into a CanopyBvh, and every disc physics step tests the
//     disc's travel segment against the actual triangles. A hit means the disc's centre crossed a
//     real leaf card; canopy gaps let the disc through at full speed. Underbrush and ground tufts
//     are excluded by the builder contract: only renderers named "leaves"/"mass" whose parent tree
//     node carries the trunk capsule are indexed.
//  2. Reaction (the game's own): a leaf hit is handed to the game's FoliageCollider.HitLeaf on a
//     real game instance, so an imported hit costs the disc what a real-tree hit costs and plays
//     the game's own effect. If this build's HitLeaf turns out not to change the disc's velocity,
//     the game's own leaf retention (FoliageCollider.k_LeafVelocityKept, read at runtime) is
//     applied on top, and if no game instance can be found the retention is applied directly.
//
// The older manifest-ellipsoid volumes remain as the fallback for maps whose foliage does not
// follow the builder contract; they are replaced by the precise scan when it finds geometry.
// Nothing here creates native foliage colliders or calls FoliageSweep.Classify.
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
    // Per prototype leaf mesh the builder shares across a map's trees. Thunder Hollow's installed
    // bundle carries 125 distinct leaf meshes over 1.5M leaf-card triangles, so the budgets allow
    // for that and a little beyond; a scene past either budget is not this builder's foliage and
    // the manifest fallback stays in charge.
    private const int MaxCanopyMeshes = 256;
    private const int MaxCanopyTrianglesPerMesh = 200000;
    private const int MaxCanopyTrianglesTotal = 4000000;
    private const int MaxHitLogs = 8;
    private const int MaxReactionLogs = 6;
    private readonly record struct Volume(NumericsVector Center, NumericsVector Radii);

    // One drawn tree: the shared prototype hierarchy plus the transforms that place it in world.
    private readonly record struct CanopyTree(
        CanopyBvh Bvh,
        Matrix4x4 ToWorld,
        Matrix4x4 ToLocal,
        Bounds WorldBounds);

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

    // The precise canopy scan.
    private sealed class CanopyMeshData
    {
        public CanopyBvh Bvh = null!;
        public Bounds LocalBounds;
        public int Triangles;
    }
    private static readonly Dictionary<int, CanopyMeshData> CanopyMeshes = new();
    private static readonly List<CanopyTree> CanopyTrees = new();
    private static readonly Dictionary<(int, int), List<int>> CanopyCells = new();
    private static readonly HashSet<int> CanopyVisited = new();

    // The game's own reaction executor: a FoliageCollider instance from the loaded scenes (the
    // base course's trees carry them). Reused for every imported hit; its own cooldown fields
    // belong to the game and are left alone.
    private static FoliageCollider _reactionExecutor;
    private static bool _reactionExecutorSearched;
    private static int _reactionLogs;

    private static bool _reportedHit;
    private static bool _reportedAudioFailure;
    private static bool _reportedMeshFailure;
    private static bool _warnedMaxVolumes;
    private static int _episodeLogs;
    private static int _slowdownLogs;
    private static int _gameSweepLogs;
    private static bool _loggedTreeMask;
    private static bool _loggedFlightState;
    private static float _lastProfileTime;
    private static int _profileLogs;
    private static bool _flightProfileDiagnosticsChecked;
    private static bool _flightProfileDiagnostics;

    // The per-second flight trace is opt-in: a debug-flight-profile.txt marker beside the loader
    // (same pattern as autostart.txt). It is the tool that caught the hole-6 phantom-grass drag,
    // but 24 lines a round is too much for ordinary play.
    private static bool FlightProfileDiagnosticsOn()
    {
        if (_flightProfileDiagnosticsChecked) return _flightProfileDiagnostics;
        _flightProfileDiagnosticsChecked = true;
        try
        {
            var marker = System.IO.Path.Combine(BepInEx.Paths.PluginPath, "CustomCourseLoader", "debug-flight-profile.txt");
            _flightProfileDiagnostics = System.IO.File.Exists(marker);
        }
        catch { _flightProfileDiagnostics = false; }
        return _flightProfileDiagnostics;
    }
    private static float _previousSpeed = float.NaN;
    private static bool _hadPreviousSpeed;
    private static bool _loggedWatched;
    private static bool _warnedMissingDisc;
    private static bool _loggedFixedUpdateSeam;
    private static bool _loggedSweepSeam;
    private static double _lastStepTime = double.NegativeInfinity;
    private static float _speedFactor = float.NaN;

    internal static void Reset()
    {
        Volumes.Clear(); Cells.Clear(); Discs.Clear(); Visited.Clear();
        CanopyMeshes.Clear(); CanopyTrees.Clear(); CanopyCells.Clear(); CanopyVisited.Clear();
        _reactionExecutor = null; _reactionExecutorSearched = false;
        _reactionLogs = 0;
        _reportedHit = false; _reportedAudioFailure = false; _reportedMeshFailure = false; _warnedMaxVolumes = false;
        _episodeLogs = 0; _slowdownLogs = 0; _previousSpeed = float.NaN; _hadPreviousSpeed = false;
        _gameSweepLogs = 0; _loggedTreeMask = false;
        _loggedFlightState = false; _lastProfileTime = 0f; _profileLogs = 0;
        _flightProfileDiagnosticsChecked = false; _flightProfileDiagnostics = false;
        _loggedWatched = false; _warnedMissingDisc = false;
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
    // Bounded diagnostic for the hole-6 tee report: the game's own foliage sweep raycasts
    // treeLayerMask, and on an imported map the drawn trees' trunk capsules sit on the Default
    // layer. When the sweep registers hits the game applies its own retention on top of ours, so
    // every game hit is logged with what it touched while an imported map is active.
    internal static void OnGameFoliageSweep(DiscCollision collision)
    {
        if (collision == null || _gameSweepLogs >= 10) return;
        if (!CourseScenePatcher.IsImportedMapActive && CanopyTrees.Count == 0 && Volumes.Count == 0) return;
        try
        {
            if (!_loggedTreeMask)
            {
                _loggedTreeMask = true;
                var mask = collision.treeLayerMask;
                var names = new List<string>();
                for (var bit = 0; bit <= 31 && bit < 32; bit++)
                    if ((mask & (1 << bit)) != 0)
                        names.Add($"{bit}={UnityEngine.LayerMask.LayerToName(bit)}");
                Plugin.LogSource.LogInfo($"Imported foliage diagnostic: the disc's treeLayerMask is {mask} ({string.Join(", ", names)}), collisionMask={collision.collisionMask}.");
            }

            var hits = collision.foliageHits;
            if (hits == null || hits.Length == 0) return;
            _gameSweepLogs++;
            var first = hits[0];
            var hitName = first.collider != null && first.collider.gameObject != null ? first.collider.gameObject.name : "<null>";
            var point = first.point;
            Plugin.LogSource.LogInfo(
                $"Imported foliage diagnostic: the game's own foliage sweep registered {hits.Length} hit(s); nearest on '{hitName}' " +
                $"isSolid={first.isSolid} at ({point.x:0.0},{point.y:0.0},{point.z:0.0}), distance={first.distance:0.0}m.");
        }
        catch (Exception ex)
        {
            if (_gameSweepLogs < 12) { _gameSweepLogs = 12; Plugin.LogSource.LogWarning($"Imported foliage sweep diagnostic failed: {ex.Message}"); }
        }
    }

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
        if ((!CourseScenePatcher.IsImportedMapActive || Volumes.Count == 0) && CanopyTrees.Count == 0) return;
        if (collision == null) return;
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
                var triangles = 0;
                foreach (var mesh in CanopyMeshes.Values) triangles += mesh.Triangles;
                var mode = CanopyTrees.Count > 0
                    ? $"{CanopyTrees.Count} drawn-tree canopies over {CanopyMeshes.Count} leaf mesh(es) and {triangles:N0} leaf-card triangle(s); a hit is the disc's centre crossing a real leaf triangle"
                    : $"{Volumes.Count} canopy volume(s)";
                Plugin.LogSource.LogInfo(
                    $"Imported foliage interaction is watching the thrown disc at ({current.x:0.0},{current.y:0.0},{current.z:0.0}) over {mode}. " +
                    $"The game's own leaf retention {SpeedFactor:0.###} is applied per physics step on a leaf hit " +
                    $"(the game's own sweep uses {foliageRayCount} ray(s) and up to {maxFoliageHits} foliage hit(s) per sweep).");
            }
            var previous = state.Previous;
            var hadPrevious = state.Valid;
            state.Previous = current;
            state.Valid = true;

            if (!hadPrevious) return;
            var velocity = body.linearVelocity;
            var speed = velocity.magnitude;

            // Bounded diagnostic for the hole-6 tee report: the game's own grass flag and the
            // foliage layer mask, sampled once per flight, plus a 1 Hz speed profile so a flight
            // that dies without a contact shows where its speed went.
            if (!_loggedFlightState)
            {
                _loggedFlightState = true;
                Plugin.LogSource.LogInfo(
                    $"Imported foliage diagnostic: first flight step - wasInGrass={collision.wasInGrass}, treeLayerMask={collision.treeLayerMask}, speed={speed:0.0} m/s.");
            }
            if (speed >= MinDragSpeed && Time.time - _lastProfileTime >= 1f && _profileLogs < 24 && FlightProfileDiagnosticsOn())
            {
                _lastProfileTime = Time.time;
                _profileLogs++;
                Plugin.LogSource.LogInfo(
                    $"Imported foliage diagnostic: flight profile - {speed:0.0} m/s at ({current.x:0.0},{current.y:0.0},{current.z:0.0}), wasInGrass={collision.wasInGrass}.");
            }

            // Bounded flight diagnostic: a disc that loses more than 2 m/s in one physics step
            // without a leaf hit and without a logged contact is being stopped by something the
            // loader cannot see, and the hole-6 tee report needed that step caught in the act.
            if (_hadPreviousSpeed && float.IsFinite(_previousSpeed) && float.IsFinite(speed)
                && _previousSpeed - speed > 2f && _slowdownLogs < 12)
            {
                _slowdownLogs++;
                Plugin.LogSource.LogInfo(
                    $"Imported foliage diagnostic: disc speed dropped {_previousSpeed - speed:0.0} m/s in one physics step " +
                    $"({speed:0.0} m/s now) at ({current.x:0.0},{current.y:0.0},{current.z:0.0}) with no leaf hit on this step.");
            }
            _previousSpeed = speed;
            _hadPreviousSpeed = true;

            if (!float.IsFinite(speed) || speed < MinDragSpeed || (current - previous).sqrMagnitude > 10000f)
            {
                if (state.Inside) EndEpisode(state, speed);
                return;
            }

            // The precise scan runs first: when it finds geometry it replaces the ellipsoid
            // volumes for this map (AddCanopyRenderers clears them), and a hit means the disc's
            // centre crossed an actual leaf card this step.
            if (CanopyTrees.Count > 0 && TryFindCanopyHit(previous, current, out var canopyPoint))
            {
                ApplyLeafReaction(collision, state, canopyPoint, velocity, speed);
                return;
            }

            // Fallback volumes: a crossing counts when the step's segment enters a volume or the
            // disc already sits inside one; the game's sweep applies its retention again every
            // step while the disc is still in the leaves, and that repeated application is the
            // drag a player feels.
            if (Volumes.Count > 0)
            {
                var inside = TryFindEntry(previous, current, out var point) || TryFindInside(current, out point);
                if (inside)
                {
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
                            Plugin.LogSource.LogInfo($"Imported foliage interaction is dragging the disc through a canopy volume at ({point.x:0.0},{point.y:0.0},{point.z:0.0}) with the game's own leaf retention {factor:0.###} per physics step.");
                        }
                    }
                    state.EpisodeSteps += 1f;
                    PlayFoliageAudio(collision, state, speed, point);
                    return;
                }
            }

            if (state.Inside) EndEpisode(state, speed);
        }
        catch (Exception ex)
        {
            if (!_reportedHit) { _reportedHit = true; Plugin.LogSource.LogWarning($"Imported foliage interaction failed: {ex.Message}"); }
        }
    }

    // Hand one leaf hit to the game's own reaction. The first reactions are logged in detail so a
    // game run shows whether HitLeaf itself slowed the disc or the retention was applied on top.
    private static void ApplyLeafReaction(DiscCollision collision, DiscState state, Vector3 point, Vector3 velocity, float speed)
    {
        var body = collision.rb;
        var factor = SpeedFactor;
        var executor = GetReactionExecutor();
        var mode = "retention";
        if (executor != null)
        {
            try
            {
                executor.HitLeaf(body, point);
                var after = body.linearVelocity;
                if (float.IsFinite(after.x) && float.IsFinite(after.y) && float.IsFinite(after.z))
                {
                    var changed = (after - velocity).sqrMagnitude > 1e-6f;
                    if (changed)
                    {
                        mode = "game HitLeaf";
                    }
                    else
                    {
                        // This build's HitLeaf only plays effects; add the game's own leaf
                        // retention so the drag an imported hit costs stays real.
                        body.linearVelocity = after * factor;
                        mode = "game HitLeaf + retention";
                    }
                }
                else
                {
                    body.linearVelocity = velocity * factor;
                    mode = "retention (HitLeaf returned a non-finite velocity)";
                }
            }
            catch (Exception ex)
            {
                if (!_reportedHit) { _reportedHit = true; Plugin.LogSource.LogWarning($"The game's FoliageCollider.HitLeaf was unavailable ({ex.Message}); imported leaf hits use the game's leaf retention directly."); }
                body.linearVelocity = velocity * factor;
                mode = "retention (HitLeaf threw)";
            }
        }
        else
        {
            body.linearVelocity = velocity * factor;
        }

        if (!state.Inside)
        {
            state.Inside = true;
            state.EpisodeStartSpeed = speed;
            state.EpisodeSteps = 0f;
            state.EpisodePoint = point;
        }
        state.EpisodeSteps += 1f;
        if (!_reportedHit)
        {
            _reportedHit = true;
            Plugin.LogSource.LogInfo(
                $"Imported foliage interaction caught a leaf hit at ({point.x:0.0},{point.y:0.0},{point.z:0.0}) via the precise canopy scan; " +
                $"the reaction is '{mode}' with the game's own leaf retention {factor:0.###}.");
        }
        if (_reactionLogs < MaxReactionLogs)
        {
            _reactionLogs++;
            var afterSpeed = body.linearVelocity.magnitude;
            Plugin.LogSource.LogInfo(
                $"Imported leaf hit #{_reactionLogs}: {speed:0.0} m/s to {afterSpeed:0.0} m/s at ({point.x:0.0},{point.y:0.0},{point.z:0.0}) [{mode}].");
        }
        PlayFoliageAudio(collision, state, speed, point);
    }

    // The game's own leaf audio, throttled like every other effect so a long crossing stays a
    // rustle instead of a rattle.
    private static void PlayFoliageAudio(DiscCollision collision, DiscState state, float speed, Vector3 point)
    {
        if (Time.time < state.AudioNext) return;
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

    // A real FoliageCollider from the loaded scenes - the base course's trees carry them, and the
    // game's own sweep resolves hits through the same components. Reusing one instance keeps the
    // effect fields (particle prefab, cooldown) the game itself set. Searched once per round.
    private static FoliageCollider GetReactionExecutor()
    {
        if (_reactionExecutorSearched) return _reactionExecutor;
        _reactionExecutorSearched = true;
        try
        {
            _reactionExecutor = UnityEngine.Object.FindObjectOfType<FoliageCollider>();
            if (_reactionExecutor == null) _reactionExecutor = UnityEngine.Object.FindObjectOfType<FoliageCollider>(true);
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"Could not search for a game FoliageCollider to run the leaf reaction: {ex.Message}");
        }
        if (_reactionExecutor == null)
            Plugin.LogSource.LogWarning("No game FoliageCollider instance is loaded; imported leaf hits apply the game's leaf retention directly instead of calling HitLeaf.");
        else
            Plugin.LogSource.LogInfo($"Imported leaf hits will run through the game's own FoliageCollider '{_reactionExecutor.gameObject.name}'.");
        return _reactionExecutor;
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

    // The precise scan: index the drawn trees' leaf-card meshes once, in the renderer's own local
    // space, so every disc step can test its travel segment against the actual leaf triangles.
    //
    // Builder contract this relies on: each drawn tree is a "tree_*" node carrying a trunk
    // CapsuleCollider with "leaves" (and, on classic builds, "mass") renderer children; Studio's
    // walk-through underbrush lives under "<course>Underbrush" as "brush_leaves" renderers with no
    // colliders, so neither the name nor the parent test picks it up. Returns false when the
    // scene carries no builder-contract foliage, so the caller can fall back to manifest volumes.
    internal static bool AddCanopyRenderers(Scene scene, string courseName)
    {
        // Scene.isLoaded reads false on this build's interop; validity is what matters here.
        if (!scene.IsValid()) return false;
        if (CanopyTrees.Count > 0) return true;
        try
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var roots = scene.GetRootGameObjects();
            var examined = 0;
            var skipped = 0;
            var totalTriangles = 0;
            for (var rootIndex = 0; roots != null && rootIndex < roots.Length; rootIndex++)
            {
                var root = roots[rootIndex];
                if (root == null) continue;
                var renderers = root.GetComponentsInChildren<Renderer>(true);
                for (var i = 0; renderers != null && i < renderers.Length; i++)
                {
                    var renderer = renderers[i];
                    if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                    if (!IsCanopyRendererName(renderer.gameObject.name)) continue;
                    examined++;
                    // Drawn trees only: the parent tree node carries the trunk capsule; the
                    // underbrush renderers have no collider parent and are never indexed.
                    var parent = renderer.transform.parent;
                    if (parent == null || parent.GetComponent<CapsuleCollider>() == null) { skipped++; continue; }

                    var filter = renderer.GetComponent<MeshFilter>();
                    var mesh = filter?.sharedMesh;
                    if (mesh == null) { skipped++; continue; }
                    if (!CanopyMeshes.TryGetValue(mesh.GetInstanceID(), out var data))
                    {
                        if (CanopyMeshes.Count >= MaxCanopyMeshes)
                        {
                            Plugin.LogSource.LogWarning($"Imported canopy scan skipped: more than {MaxCanopyMeshes} distinct leaf meshes on '{courseName}'; the manifest fallback stays in charge.");
                            CanopyTrees.Clear(); CanopyCells.Clear();
                            return false;
                        }
                        data = TryBuildCanopyMesh(mesh);
                        if (data == null) { skipped++; continue; }
                        if (totalTriangles + data.Triangles > MaxCanopyTrianglesTotal)
                        {
                            Plugin.LogSource.LogWarning($"Imported canopy scan skipped: '{courseName}' carries more than {MaxCanopyTrianglesTotal:N0} leaf-card triangles; the manifest fallback stays in charge.");
                            CanopyMeshes.Clear(); CanopyTrees.Clear(); CanopyCells.Clear();
                            return false;
                        }
                        totalTriangles += data.Triangles;
                        CanopyMeshes[mesh.GetInstanceID()] = data;
                    }

                    var toWorld = renderer.transform.localToWorldMatrix;
                    var toLocal = Matrix4x4.Inverse(toWorld);
                    if (!float.IsFinite(toLocal.determinant) || toLocal.determinant == 0f) { skipped++; continue; }
                    var worldBounds = TransformBounds(data.LocalBounds, toWorld);
                    if (!IsFinite(worldBounds.center) || !IsFinite(worldBounds.size) || worldBounds.size.sqrMagnitude <= 0f) { skipped++; continue; }
                    AddCanopyTree(new CanopyTree(data.Bvh, toWorld, toLocal, worldBounds));
                }
            }

            if (CanopyTrees.Count == 0)
            {
                Plugin.LogSource.LogInfo(
                    $"Imported canopy scan found no builder-contract leaf geometry on '{courseName}' ({examined} candidate renderer(s), {skipped} skipped); " +
                    "the map keeps whatever foliage volumes its manifest or renderer scan provided.");
                return false;
            }

            var triangles = 0;
            foreach (var mesh in CanopyMeshes.Values) triangles += mesh.Triangles;
            Plugin.LogSource.LogInfo(
                $"Prepared {CanopyTrees.Count} precise imported canopy scan tree(s) on '{courseName}' from {CanopyMeshes.Count} leaf mesh(es), " +
                $"{triangles:N0} leaf-card triangles, in {started.ElapsedMilliseconds} ms; underbrush renderers were excluded by the builder contract.");
            // The precise scan replaces the coarse ellipsoid volumes: keeping both would drag a
            // disc once for a real leaf hit and again for the surrounding volume.
            if (Volumes.Count > 0)
            {
                Plugin.LogSource.LogInfo($"The precise canopy scan replaces {Volumes.Count} coarse foliage volume(s) for this round.");
                Volumes.Clear();
                Cells.Clear();
            }
            return true;
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"Could not prepare the precise imported canopy scan for '{courseName}': {ex.Message}");
            CanopyTrees.Clear(); CanopyCells.Clear();
            return false;
        }
    }

    // Debug-only experiment hook for the hole-6 tee report: with a debug-no-tree-colliders.txt
    // marker beside the loader (same pattern as autostart.txt) the drawn trees' trunk capsules
    // and canopy triggers are disabled after the map loads, so a re-thrown disc shows whether
    // those colliders - or the game's sweep interacting with them - are what kills flights near
    // the trees.
    internal static void ApplyDebugTreeColliderOverride(Scene scene)
    {
        string marker;
        try { marker = System.IO.Path.Combine(BepInEx.Paths.PluginPath, "CustomCourseLoader", "debug-no-tree-colliders.txt"); }
        catch { return; }
        if (!System.IO.File.Exists(marker)) return;
        try
        {
            var roots = scene.GetRootGameObjects();
            var disabled = 0;
            for (var rootIndex = 0; roots != null && rootIndex < roots.Length; rootIndex++)
            {
                var root = roots[rootIndex];
                if (root == null) continue;
                var transforms = root.GetComponentsInChildren<Transform>(true);
                for (var i = 0; transforms != null && i < transforms.Length; i++)
                {
                    var t = transforms[i];
                    if (t == null || !t.name.StartsWith("tree_", StringComparison.Ordinal)) continue;
                    var capsules = t.GetComponents<CapsuleCollider>();
                    for (var c = 0; capsules != null && c < capsules.Length; c++)
                        if (capsules[c] != null && capsules[c].enabled) { capsules[c].enabled = false; disabled++; }
                    var spheres = t.GetComponents<SphereCollider>();
                    for (var s = 0; spheres != null && s < spheres.Length; s++)
                        if (spheres[s] != null && spheres[s].enabled) { spheres[s].enabled = false; disabled++; }
                }
            }
            Plugin.LogSource.LogInfo($"debug-no-tree-colliders.txt: disabled {disabled} tree collider(s) on '{scene.name}'.");
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"debug-no-tree-colliders.txt override failed: {ex.Message}");
        }
    }

    private static bool IsCanopyRendererName(string name) =>
        name.Equals("leaves", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("mass", StringComparison.OrdinalIgnoreCase);

    private static CanopyMeshData TryBuildCanopyMesh(Mesh mesh)
    {
        try
        {
            var vertices = mesh.vertices;
            var triangles = mesh.triangles;
            if (vertices == null || triangles == null || vertices.Length < 3 || triangles.Length < 3) return null;
            if (triangles.Length / 3 > MaxCanopyTrianglesPerMesh) return null;
            var verts = new float[vertices.Length * 3];
            for (var i = 0; i < vertices.Length; i++)
            {
                verts[i * 3] = vertices[i].x;
                verts[i * 3 + 1] = vertices[i].y;
                verts[i * 3 + 2] = vertices[i].z;
            }
            var tris = new int[triangles.Length];
            Array.Copy(triangles, tris, triangles.Length);
            var bvh = new CanopyBvh(verts, tris);
            if (!bvh.HasGeometry) return null;
            return new CanopyMeshData { Bvh = bvh, LocalBounds = mesh.bounds, Triangles = triangles.Length / 3 };
        }
        catch (Exception ex)
        {
            if (!_reportedMeshFailure) { _reportedMeshFailure = true; Plugin.LogSource.LogWarning($"Could not read a leaf mesh for the canopy scan: {ex.Message}"); }
            return null;
        }
    }

    private static void AddCanopyTree(CanopyTree tree)
    {
        var index = CanopyTrees.Count;
        CanopyTrees.Add(tree);
        var b = tree.WorldBounds;
        for (var x = Cell(b.min.x); x <= Cell(b.max.x); x++)
        for (var z = Cell(b.min.z); z <= Cell(b.max.z); z++)
        {
            if (!CanopyCells.TryGetValue((x, z), out var entries)) CanopyCells[(x, z)] = entries = new List<int>();
            entries.Add(index);
        }
    }

    // The disc's travel segment against the drawn trees' actual leaf triangles: broadphase over
    // the canopy grid, a world-space segment/AABB reject, then the shared prototype hierarchy in
    // the renderer's local space. The nearest crossing wins; its segment parameter is valid in
    // both spaces because the transform is affine.
    private static bool TryFindCanopyHit(Vector3 from, Vector3 to, out Vector3 point)
    {
        point = default;
        if (CanopyTrees.Count == 0) return false;
        var minX = Cell(Mathf.Min(from.x, to.x)); var maxX = Cell(Mathf.Max(from.x, to.x));
        var minZ = Cell(Mathf.Min(from.z, to.z)); var maxZ = Cell(Mathf.Max(from.z, to.z));
        if ((long)(maxX - minX + 1) * (maxZ - minZ + 1) > 256) return false;
        var best = float.MaxValue;
        CanopyVisited.Clear();
        for (var x = minX; x <= maxX; x++)
        for (var z = minZ; z <= maxZ; z++)
        {
            if (!CanopyCells.TryGetValue((x, z), out var entries)) continue;
            foreach (var index in entries)
            {
                if (!CanopyVisited.Add(index)) continue;
                var tree = CanopyTrees[index];
                if (!SegmentIntersectsBounds(from, to, tree.WorldBounds)) continue;
                var localFrom = tree.ToLocal.MultiplyPoint(from);
                var localTo = tree.ToLocal.MultiplyPoint(to);
                if (tree.Bvh.TryNearestHit(ToNumerics(localFrom), ToNumerics(localTo), out var t, out var localPoint) && t < best)
                {
                    best = t;
                    point = tree.ToWorld.MultiplyPoint(ToUnity(localPoint));
                }
            }
        }
        return best < float.MaxValue;
    }

    private static bool SegmentIntersectsBounds(Vector3 from, Vector3 to, Bounds bounds)
    {
        for (var axis = 0; axis < 3; axis++)
        {
            var f = axis == 0 ? from.x : (axis == 1 ? from.y : from.z);
            var d = axis == 0 ? to.x - from.x : (axis == 1 ? to.y - from.y : to.z - from.z);
            var min = axis == 0 ? bounds.min.x : (axis == 1 ? bounds.min.y : bounds.min.z);
            var max = axis == 0 ? bounds.max.x : (axis == 1 ? bounds.max.y : bounds.max.z);
            if (MathF.Abs(d) < 1e-12f)
            {
                if (f < min || f > max) return false;
                continue;
            }
            var inv = 1f / d;
            var t0 = (min - f) * inv;
            var t1 = (max - f) * inv;
            if (t0 > t1) (t0, t1) = (t1, t0);
            if (t1 < 0f || t0 > 1f) return false;
        }
        return true;
    }

    private static Bounds TransformBounds(Bounds local, Matrix4x4 toWorld)
    {
        var result = new Bounds(local.center, Vector3.zero);
        for (var x = -1; x <= 1; x += 2)
        for (var y = -1; y <= 1; y += 2)
        for (var z = -1; z <= 1; z += 2)
            result.Encapsulate(toWorld.MultiplyPoint(new Vector3(
                local.center.x + x * local.extents.x,
                local.center.y + y * local.extents.y,
                local.center.z + z * local.extents.z)));
        return result;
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
            Plugin.LogSource.LogInfo($"Prepared {Volumes.Count - countBefore} imported foliage interaction volumes for '{terrain.name}'.");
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
    private static Vector3 ToUnity(NumericsVector value) => new(value.X, value.Y, value.Z);
}