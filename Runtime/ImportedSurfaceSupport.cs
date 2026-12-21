using System.Linq;
using System.Text.Json;
using Dgm;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DgmCustomCourses;

/// <summary>
/// Tells the game what surface an imported map's ground is, at the points the game itself asks.
///
/// The game resolves ground effects, surface audio and ground friction through its own
/// SurfaceMapper: DiscEffectComponent.SpawnGroundEffect and the audio mapper ask
/// SurfaceMapper.Under for the mapper at a point, read the surface texture mix at that point
/// (GetTextureMix -> GetMainTexture -> TryGetSurfaceEffect), and play the effect prefab the
/// matching Dgm.Surface asset carries. On an imported map every base-terrain mapper is suspended
/// (ImportedTerrainIsolation), so Under answers null and none of that runs: the disc lands with
/// no dust, no grass kick, and - because the suspended mapper also takes the disc's native
/// heightfield ground solver with it - PhysX alone decides how far it slides.
///
/// This class adopts one suspended mapper as a bridge, answers GetTextureMix from the course's
/// own Studio surface plan (surfaces-manifest.json beside the map bundle), and exposes the
/// game's own Surface assets (friction, softness, effect prefabs) for the patches that apply
/// ground friction per physics step. Nothing here authors an effect or a physics constant: the
/// values are the game's Surface assets and the map's designed areas.
/// </summary>
internal static class ImportedSurfaceSupport
{
    private sealed class Region
    {
        internal string Kind;
        // World-space XZ polygon (areas) or polyline corridor (lines); flat [x0,z0,x1,z1,...].
        internal float[] Points = System.Array.Empty<float>();
        internal float HalfWidth;
        internal float MinX, MaxX, MinZ, MaxZ;
    }

    private static bool _ready;
    private static string _courseName = "";
    private static SurfaceMapper _bridgeMapper;
    private static SurfaceTypeManager _surfaceManager;
    private static readonly System.Collections.Generic.List<Region> LineRegions = new();
    private static readonly System.Collections.Generic.List<Region> AreaRegions = new();
    private static readonly System.Collections.Generic.Dictionary<int, bool> GroundColliders = new();
    private static readonly System.Collections.Generic.List<Collider> GroundColliderList = new();
    private static readonly System.Collections.Generic.Dictionary<Dgm.Surface.SurfaceType, Surface> SurfaceCache = new();
    private static readonly System.Collections.Generic.Dictionary<Dgm.Surface.SurfaceType, int> TextureIndexCache = new();
    private static float _minX, _maxX, _minZ, _maxZ;

    internal static bool Ready => _ready && _bridgeMapper != null;

    internal static SurfaceMapper BridgeMapperForPatch => _bridgeMapper;

    internal static bool IsBridgeMapper(SurfaceMapper mapper) =>
        mapper != null && _bridgeMapper != null && mapper.GetInstanceID() == _bridgeMapper.GetInstanceID();

    /// <summary>
    /// Adopts a suspended base-terrain mapper as the surface bridge and loads the course's
    /// surface plan. Safe to call when the course ships no manifest: the map then classifies as
    /// grass everywhere inside its bounds, which still restores the game's effects and friction.
    /// </summary>
    internal static void Prepare(Scene mapScene, CourseDefinition definition, string courseName)
    {
        Reset();
        _courseName = courseName ?? "";
        var bounds = definition?.MapWorldBounds;
        if (bounds == null)
            return;

        // The bridge must be a mapper the isolation pass suspended for hidden base terrain: its
        // terrain reference, surface tables and audio banks are the base course's, which is the
        // data the game's effect and audio paths already know how to read.
        SurfaceMapper bridge = null;
        foreach (var mapper in ImportedTerrainIsolation.SuspendedMappers)
        {
            if (mapper == null || mapper.terrain == null)
                continue;
            bridge = mapper;
            break;
        }

        if (bridge == null)
        {
            Plugin.LogSource.LogWarning($"No suspended base-terrain SurfaceMapper to bridge surfaces for '{_courseName}'; imported ground keeps PhysX-only sliding and no surface effects.");
            return;
        }

        _minX = bounds.MinX; _maxX = bounds.MaxX; _minZ = bounds.MinZ; _maxZ = bounds.MaxZ;
        _groundY = bounds.GroundY;
        LoadManifest(definition, bounds);
        CollectGroundColliders(mapScene);
        if (GroundColliderList.Count > 0)
            BuildGroundShape(GroundColliderList[0]);

        _bridgeMapper = bridge;
        _surfaceManager = bridge.SurfaceManager;
        // Re-register the bridge so the game's own Active[0] lookups (SpawnGroundEffect) find it.
        // The ground solver stays away from it through the Under patch, which answers null to the
        // solver's own calls no matter what the registry holds.
        bridge.enabled = true;
        _ready = true;

        var summary = $"Bridged the game's surface pipeline for '{_courseName}': mapper='{bridge.name}', surfaceManager={( _surfaceManager == null ? "<none>" : "ok")}, ground colliders={GroundColliders.Count}, areas={AreaRegions.Count}, path lines={LineRegions.Count}.";
        Plugin.LogSource.LogInfo(summary);

        foreach (var hole in definition.Holes.Take(2))
        {
            if (hole.MapTeePosition != null)
                LogSample($"tee ({hole.MapTeePosition.X:F1},{hole.MapTeePosition.Z:F1})", Classify(new Vector3(hole.MapTeePosition.X, 0, hole.MapTeePosition.Z)));
            if (hole.MapBasketPosition != null)
                LogSample($"basket ({hole.MapBasketPosition.X:F1},{hole.MapBasketPosition.Z:F1})", Classify(new Vector3(hole.MapBasketPosition.X, 0, hole.MapBasketPosition.Z)));
        }
    }

    internal static void Reset()
    {
        _ready = false;
        _courseName = "";
        _bridgeMapper = null;
        _surfaceManager = null;
        LineRegions.Clear();
        AreaRegions.Clear();
        GroundColliders.Clear();
        SurfaceCache.Clear();
        TextureIndexCache.Clear();
        GroundShape = null;
        GroundColliderList.Clear();
        _sampleLogs = 0;
    }

    // ---- classification ----

    /// <summary>
    /// The game surface type at a world point, or null when the point lies outside the map.
    /// Path and road corridors win over painted areas (a path crosses fairways and woods), then
    /// the topmost painted area, then the map's default of grass.
    /// </summary>
    internal static Dgm.Surface.SurfaceType? Classify(Vector3 world)
    {
        if (world.x < _minX || world.x > _maxX || world.z < _minZ || world.z > _maxZ)
            return null;

        foreach (var line in LineRegions)
        {
            if (world.x < line.MinX || world.x > line.MaxX || world.z < line.MinZ || world.z > line.MaxZ)
                continue;
            if (NearPolyline(world.x, world.z, line.Points, line.HalfWidth))
                return KindToSurface(line.Kind);
        }

        // Areas later in the document paint over earlier ones; test them topmost first.
        for (var i = AreaRegions.Count - 1; i >= 0; i--)
        {
            var area = AreaRegions[i];
            if (world.x < area.MinX || world.x > area.MaxX || world.z < area.MinZ || world.z > area.MaxZ)
                continue;
            if (InsidePolygon(world.x, world.z, area.Points))
                return KindToSurface(area.Kind);
        }

        return Dgm.Surface.SurfaceType.Grass;
    }

    private static Dgm.Surface.SurfaceType KindToSurface(string kind) => kind switch
    {
        "woods" => Dgm.Surface.SurfaceType.ThickGrass,
        "path" => Dgm.Surface.SurfaceType.Dirt,
        "hazard" => Dgm.Surface.SurfaceType.Dirt,
        "road" => Dgm.Surface.SurfaceType.Rock,
        "parking" => Dgm.Surface.SurfaceType.Rock,
        "sand" => Dgm.Surface.SurfaceType.Sand,
        "rock" => Dgm.Surface.SurfaceType.Rock,
        "water" => Dgm.Surface.SurfaceType.Water,
        "stream" => Dgm.Surface.SurfaceType.Water,
        "building" => Dgm.Surface.SurfaceType.Wood,
        // fairway, green, rough, field, casual, ob, nogo and every unknown kind are mown ground.
        _ => Dgm.Surface.SurfaceType.Grass,
    };

    private static bool InsidePolygon(float x, float z, float[] points)
    {
        // Ray casting to +x; standard even-odd crossing count over the flat [x0,z0,...] list.
        var inside = false;
        var count = points.Length / 2;
        if (count < 3)
            return false;
        var j = count - 1;
        for (var i = 0; i < count; j = i++)
        {
            var xi = points[i * 2]; var zi = points[i * 2 + 1];
            var xj = points[j * 2]; var zj = points[j * 2 + 1];
            if ((zi > z) != (zj > z) && x < (xj - xi) * (z - zi) / (zj - zi) + xi)
                inside = !inside;
        }
        return inside;
    }

    private static bool NearPolyline(float x, float z, float[] points, float halfWidth)
    {
        var squared = halfWidth * halfWidth;
        for (var i = 0; i + 3 < points.Length; i += 2)
        {
            var ax = points[i]; var az = points[i + 1];
            var bx = points[i + 2]; var bz = points[i + 3];
            var dx = bx - ax; var dz = bz - az;
            var lengthSquared = dx * dx + dz * dz;
            var t = lengthSquared <= 0f
                ? 0f
                : Mathf.Clamp01(((x - ax) * dx + (z - az) * dz) / lengthSquared);
            var cx = ax + t * dx - x;
            var cz = az + t * dz - z;
            if (cx * cx + cz * cz <= squared)
                return true;
        }
        return false;
    }

    // ---- the game's own surface data ----

    /// <summary>
    /// The game's Surface asset for a type (friction, softness, effect prefab), falling back to
    /// grass when the base course carries no asset for the type.
    /// </summary>
    internal static Surface SurfaceFor(Dgm.Surface.SurfaceType type)
    {
        if (SurfaceCache.TryGetValue(type, out var cached))
            return cached;
        Surface surface = null;
        try
        {
            var manager = _surfaceManager;
            if (manager != null)
            {
                if (type != Dgm.Surface.SurfaceType.Grass && manager.TryGetSurfaceAsset(type, out surface) && surface != null)
                {
                    SurfaceCache[type] = surface;
                    return surface;
                }
                surface = null;
                if (manager.TryGetSurfaceAsset(Dgm.Surface.SurfaceType.Grass, out surface) && surface != null)
                {
                    SurfaceCache[type] = surface;
                    return surface;
                }
            }
        }
        catch (Exception ex)
        {
            LogOnce($"surface lookup for {type} failed: {ex.Message}");
        }
        return null;
    }

    /// <summary>
    /// A terrain texture index the bridge mapper's own mapping table resolves to the given
    /// surface type - the index GetTextureMix must favour so GetMainTexture and
    /// TryGetSurfaceEffect select that type's effect prefab. -1 when the table has none.
    /// </summary>
    internal static int TextureIndexFor(Dgm.Surface.SurfaceType type)
    {
        if (TextureIndexCache.TryGetValue(type, out var cached))
            return cached;
        var found = -1;
        try
        {
            var mappingList = _bridgeMapper?.surfaceMappingList;
            if (mappingList != null)
                for (var i = 0; i < mappingList.Length; i++)
                {
                    if (mappingList[i].surface != type)
                        continue;
                    found = mappingList[i].terrainTextureIndex;
                    break;
                }
        }
        catch (Exception ex)
        {
            LogOnce($"texture index lookup for {type} failed: {ex.Message}");
        }
        TextureIndexCache[type] = found;
        return found;
    }

    // ---- the game's ground solver and surface values ----

    /// <summary>
    /// The ground shape handed to the game's disc ground solver in place of the hidden base
    /// terrain's heightfield, or null when the map's ground mesh could not be read.
    /// </summary>
    internal static ImportedGroundShape GroundShape { get; private set; }

    internal static bool IsImportedGround(Collider collider) =>
        collider != null && GroundColliders.ContainsKey(collider.GetInstanceID());

    /// <summary>
    /// Builds the solver's ground shape for the imported map: ground height in world metres over
    /// the map's bounds. First the ground mesh's own vertex grid is read (exact, cheap); when the
    /// mesh cannot be read as a regular grid, the same grid is probed from the ground collider with
    /// downward rays, so an unreadable, torn or rotated ground still yields a shape. Only a ground
    /// that answers no samples at all stays flat, at the map's base height.
    /// </summary>
    internal static void BuildGroundShape(Collider groundCollider)
    {
        GroundShape = null;
        try
        {
            var meshCollider = groundCollider as MeshCollider;
            var mesh = meshCollider != null ? meshCollider.sharedMesh : null;
            if (mesh == null)
            {
                // The mesh may ride a MeshFilter next to a non-mesh collider, or the collider may
                // be a type the cast missed.
                var filter = groundCollider.GetComponent<MeshFilter>();
                mesh = filter != null ? filter.sharedMesh : null;
            }

            LogOnce($"the ground of '{_courseName}' is '{groundCollider?.name}' ({groundCollider?.GetType().Name}), mesh={(mesh == null ? "<none>" : mesh.name + "/" + mesh.vertexCount + " verts")}.");

            var fromMesh = GridFromMesh(mesh, groundCollider);
            GroundShape = fromMesh ?? GridFromProbing(groundCollider);
            if (GroundShape == null)
            {
                LogOnce($"the ground of '{_courseName}' yielded no height grid; the solver's ground stays flat at the map's base height {_groundY:F2} m.");
                return;
            }

            Plugin.LogSource.LogInfo($"Built the imported ground shape for '{_courseName}': {_gridSpanX:F1} x {_gridSpanZ:F1} m on a {_gridNx}x{_gridNz} grid, heights {_gridMinHeight:F2}..{_gridMaxHeight:F2} m{(fromMesh != null ? " from the ground mesh" : " by probing the ground collider")}.");
        }
        catch (Exception ex)
        {
            GroundShape = null;
            var frames = (ex.StackTrace ?? string.Empty).Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);
            var where = string.Join(" | ", frames.Take(4).Select(frame => frame.Trim()));
            LogOnce($"could not build the imported ground shape: {ex.GetType().Name}: {ex.Message} at {where}");
        }
    }

    private static float _gridSpanX, _gridSpanZ, _gridMinHeight, _gridMaxHeight;
    private static int _gridNx, _gridNz;

    /// <summary>
    /// Reads the ground mesh's vertex grid in world space. The mesh is laid out axis-aligned in
    /// its object's local space, so the collider's world bounds map it without touching the
    /// transform (a TransformPoint call through interop on this object faults); bounds that
    /// disagree with the local extents mean a scaled or rotated ground, and the probe path takes
    /// over instead.
    /// </summary>
    private static ImportedGroundShape GridFromMesh(Mesh mesh, Collider groundCollider)
    {
        if (mesh == null)
            return null;
        // A mesh the bundle shipped without readable floats answers null here, and an unreadable
        // mesh is exactly the case the probe path exists for, so nothing about it is an error.
        UnityEngine.Vector3[] vertices;
        try
        {
            vertices = mesh.vertices;
        }
        catch (Exception ex)
        {
            LogOnce($"the ground mesh of '{_courseName}' has no readable vertices ({ex.GetType().Name}); the shape will be probed from its collider.");
            return null;
        }
        if (vertices == null)
        {
            LogOnce($"the ground mesh of '{_courseName}' reported no vertices; the shape will be probed from its collider.");
            return null;
        }
        var count = vertices.Length;
        if (count < 4)
            return null;

        var bounds = groundCollider.bounds;
        var localMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        var localMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        foreach (var vertex in vertices)
        {
            localMin = Vector3.Min(localMin, vertex);
            localMax = Vector3.Max(localMax, vertex);
        }
        var localSize = localMax - localMin;
        var worldSize = bounds.size;
        // Uniform, axis-aligned placement is what the scene builder produces; anything else would
        // make the linear map below a lie, so hand the job to the probe path.
        if (localSize.x < 0.001f || localSize.z < 0.001f ||
            Mathf.Abs(worldSize.x - localSize.x) > 0.05f * Mathf.Max(1f, localSize.x) ||
            Mathf.Abs(worldSize.z - localSize.z) > 0.05f * Mathf.Max(1f, localSize.z) ||
            Mathf.Abs(worldSize.y - localSize.y) > 0.05f * Mathf.Max(1f, localSize.y))
            return null;

        var offsetX = bounds.min.x - localMin.x;
        var offsetY = bounds.min.y - localMin.y;
        var offsetZ = bounds.min.z - localMin.z;

        var xs = new System.Collections.Generic.SortedDictionary<int, float>();
        var zs = new System.Collections.Generic.SortedDictionary<int, float>();
        var slots = new int[count * 2];
        var ys = new float[count];
        for (var i = 0; i < count; i++)
        {
            var worldX = vertices[i].x + offsetX;
            var worldZ = vertices[i].z + offsetZ;
            var kx = Quantize(worldX);
            var kz = Quantize(worldZ);
            xs[kx] = worldX;
            zs[kz] = worldZ;
            slots[i * 2] = kx;
            slots[i * 2 + 1] = kz;
            ys[i] = vertices[i].y + offsetY;
        }

        var nx = xs.Count;
        var nz = zs.Count;
        if (nx < 2 || nz < 2 || (long)nx * nz != count)
            return null;

        var xIndex = SlotIndexes(xs);
        var zIndex = SlotIndexes(zs);
        var heights = new float[count];
        var filled = new bool[count];
        for (var i = 0; i < count; i++)
        {
            var at = zIndex[slots[i * 2 + 1]] * nx + xIndex[slots[i * 2]];
            heights[at] = ys[i];
            filled[at] = true;
        }
        for (var i = 0; i < count; i++)
            if (!filled[i])
                return null;

        var originX = xs[xs.Keys.First()];
        var originZ = zs[zs.Keys.First()];
        var stepX = (xs[xs.Keys.Last()] - originX) / (nx - 1);
        var stepZ = (zs[zs.Keys.Last()] - originZ) / (nz - 1);
        if (stepX <= 0.001f || stepZ <= 0.001f)
            return null;

        _gridNx = nx; _gridNz = nz;
        _gridSpanX = stepX * (nx - 1);
        _gridSpanZ = stepZ * (nz - 1);
        _gridMinHeight = heights.Min();
        _gridMaxHeight = heights.Max();
        return new ImportedGroundShape(heights, nx, nz, originX, originZ, stepX, stepZ, _groundY);
    }

    // Probe spacing for a ground whose mesh cannot be read: about one sample per metre of map,
    // capped so a large map still builds quickly.
    private const int ProbeAxisLimit = 220;
    private static readonly Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit> ProbeBuffer =
        new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<RaycastHit>(8);

    private static ImportedGroundShape GridFromProbing(Collider groundCollider)
    {
        var spanX = _maxX - _minX;
        var spanZ = _maxZ - _minZ;
        if (spanX <= 1f || spanZ <= 1f)
            return null;

        var nx = Math.Min(ProbeAxisLimit, (int)Math.Ceiling(spanX) + 1);
        var nz = Math.Min(ProbeAxisLimit, (int)Math.Ceiling(spanZ) + 1);
        var stepX = spanX / (nx - 1);
        var stepZ = spanZ / (nz - 1);
        var heights = new float[nx * nz];
        for (var i = 0; i < heights.Length; i++)
            heights[i] = float.NaN;
        var samples = 0;
        var min = float.MaxValue;
        var max = float.MinValue;

        // Drop through the map from well above it and take the ground collider's own hit, ignoring
        // whatever (trees, fences, baskets) stands over it.
        var top = _groundY + 300f;
        var drop = top - (_groundY - 10f);
        for (var iz = 0; iz < nz; iz++)
        {
            var z = _minZ + iz * stepZ;
            for (var ix = 0; ix < nx; ix++)
            {
                var x = _minX + ix * stepX;
                var ray = new Ray(new Vector3(x, top, z), Vector3.down);
                var hits = Physics.RaycastNonAlloc(ray, ProbeBuffer, drop, ~0, UnityEngine.QueryTriggerInteraction.Ignore);
                var best = float.NaN;
                for (var h = 0; h < hits; h++)
                {
                    var collider = ProbeBuffer[h].collider;
                    if (collider == null || !IsImportedGround(collider))
                        continue;
                    var y = ProbeBuffer[h].point.y;
                    if (float.IsNaN(best) || y > best)
                        best = y;
                }
                if (float.IsNaN(best))
                    continue;
                heights[iz * nx + ix] = best;
                samples++;
                min = Math.Min(min, best);
                max = Math.Max(max, best);
            }
        }

        if (samples * 2 < nx * nz)
        {
            LogOnce($"probing the ground of '{_courseName}' answered only {samples} of {nx * nz} grid points; the solver's ground stays flat.");
            return null;
        }

        // Points outside the painted ground take their neighbour's height, so the shape has no
        // holes for the solver's bilinear sample to fall through.
        FillUnprobed(heights, nx, nz);
        _gridNx = nx; _gridNz = nz;
        _gridSpanX = spanX;
        _gridSpanZ = spanZ;
        _gridMinHeight = min;
        _gridMaxHeight = max;
        return new ImportedGroundShape(heights, nx, nz, _minX, _minZ, stepX, stepZ, _groundY);
    }

    private static void FillUnprobed(float[] heights, int nx, int nz)
    {
        for (var iz = 0; iz < nz; iz++)
        {
            for (var ix = 1; ix < nx; ix++)
            {
                var at = iz * nx + ix;
                if (float.IsNaN(heights[at]) && !float.IsNaN(heights[at - 1]))
                    heights[at] = heights[at - 1];
            }
            for (var ix = nx - 2; ix >= 0; ix--)
            {
                var at = iz * nx + ix;
                if (float.IsNaN(heights[at]) && !float.IsNaN(heights[at + 1]))
                    heights[at] = heights[at + 1];
            }
        }
        for (var ix = 0; ix < nx; ix++)
            for (var iz = 1; iz < nz; iz++)
            {
                var at = iz * nx + ix;
                if (float.IsNaN(heights[at]))
                    heights[at] = float.IsNaN(heights[at - nx]) ? _groundY : heights[at - nx];
            }
    }

    // Centimetre slots: a grid vertex pair lands in one slot, and distinct slots are grid lines.
    private static int Quantize(float value) => (int)Math.Round(value * 100.0);

    private static System.Collections.Generic.Dictionary<int, int> SlotIndexes(System.Collections.Generic.SortedDictionary<int, float> slots)
    {
        var indexes = new System.Collections.Generic.Dictionary<int, int>();
        var i = 0;
        foreach (var key in slots.Keys)
            indexes[key] = i++;
        return indexes;
    }

    private static float _groundY;
    private static int _sampleLogs;

    /// <summary>
    /// Answers the game's ISurfaceSource.Sample for a point on the imported map with the game's
    /// own Surface asset values for the classified surface type - the friction, softness and
    /// rolling resistance the game's ground solver then applies through its own contact model.
    /// </summary>
    internal static void SupplySurfaceValues(Vector3 world, ref float friction, ref float softness, ref float rolling)
    {
        var type = Classify(world);
        if (type == null)
            return;
        var surface = SurfaceFor(type.Value);
        if (surface == null)
            return;
        friction = surface.friction;
        softness = surface.softness;
        rolling = surface.rollingResistance;

        if (_sampleLogs++ < 4)
            Plugin.LogSource.LogInfo($"Told the game's ground solver the surface at ({world.x:F1},{world.y:F1},{world.z:F1}) is {type}: friction={friction:F2}, softness={softness:F2}, rolling={rolling:F2}.");
    }

    private static void LogSample(string where, Dgm.Surface.SurfaceType? type)
    {
        if (type == null)
            return;
        LogOnce($"classified {where} as {type}.");
    }

    private static readonly System.Collections.Generic.HashSet<string> Logged = new();

    private static void LogOnce(string message)
    {
        if (Logged.Add(message))
            Plugin.LogSource.LogInfo(message);
    }

    // ---- manifest and scene collection ----

    private static void CollectGroundColliders(Scene mapScene)
    {
        if (!mapScene.IsValid())
            return;
        // The scene builder names the ground object "<course-id>Ground" and gives it the ground
        // MeshCollider; taking every collider in the scene would drag fences, rocks and baskets
        // into the ground-friction path.
        foreach (var root in mapScene.GetRootGameObjects())
        {
            if (root == null)
                continue;
            foreach (var collider in root.GetComponentsInChildren<Collider>(true))
            {
                if (collider == null || !collider.name.EndsWith("Ground", StringComparison.OrdinalIgnoreCase))
                    continue;
                GroundColliders[collider.GetInstanceID()] = true;
                GroundColliderList.Add(collider);
            }
        }
    }

    private static void LoadManifest(CourseDefinition definition, MapWorldBoundsDefinition bounds)
    {
        var path = SurfaceManifestPathFor(definition?.MapScene?.BundlePath);
        if (path == null || !System.IO.File.Exists(path))
        {
            Plugin.LogSource.LogInfo($"No surfaces-manifest.json beside '{definition?.MapScene?.BundlePath}'; '{_courseName}' classifies as grass inside its bounds.");
            return;
        }

        var text = System.IO.File.ReadAllText(path);
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;

        var minXFt = ReadFloat(root, "minXFt", 0f);
        var minYFt = ReadFloat(root, "minYFt", 0f);
        var maxXFt = ReadFloat(root, "maxXFt", minXFt + 1f);
        var maxYFt = ReadFloat(root, "maxYFt", minYFt + 1f);
        var spanXFt = Math.Max(maxXFt - minXFt, 0.001f);
        var spanYFt = Math.Max(maxYFt - minYFt, 0.001f);
        var scaleX = (bounds.MaxX - bounds.MinX) / spanXFt;
        var scaleZ = (bounds.MaxZ - bounds.MinZ) / spanYFt;

        // The manifest carries the Studio document's own canvas feet; the builder lays that canvas
        // over the terrain linearly (canvas y grows with world z), so the same linear map applies
        // to every region read below.
        _manifestMinXFt = minXFt;
        _manifestMinYFt = minYFt;
        _scaleXFinal = scaleX;
        _scaleZFinal = scaleZ;

        if (root.TryGetProperty("areas", out var areas) && areas.ValueKind == JsonValueKind.Array)
            foreach (var area in areas.EnumerateArray())
            {
                var region = ReadRegion(area);
                if (region != null)
                    AreaRegions.Add(region);
            }

        if (root.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Array)
            foreach (var line in lines.EnumerateArray())
            {
                var region = ReadRegion(line);
                if (region == null)
                    continue;
                var widthFt = ReadFloat(line, "widthFt", 0f);
                region.HalfWidth = Math.Max(widthFt * 0.3048f * Math.Max(scaleX, scaleZ) * 0.5f, 0.5f);
                ExtendBounds(region);
                LineRegions.Add(region);
            }

        Plugin.LogSource.LogInfo($"Loaded '{System.IO.Path.GetFileName(path)}' for '{_courseName}': {AreaRegions.Count} painted areas, {LineRegions.Count} path/road lines.");
    }

    private static float _manifestMinXFt, _manifestMinYFt, _scaleXFinal, _scaleZFinal;

    private static Region ReadRegion(JsonElement element)
    {
        if (!element.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Array)
            return null;
        var xs = new System.Collections.Generic.List<float>();
        foreach (var point in points.EnumerateArray())
        {
            if (!point.TryGetProperty("x", out var xe) || !point.TryGetProperty("y", out var ye))
                continue;
            xs.Add(_minX + (xe.GetSingle() - _manifestMinXFt) * _scaleXFinal);
            xs.Add(_minZ + (ye.GetSingle() - _manifestMinYFt) * _scaleZFinal);
        }
        if (xs.Count < 4)
            return null;

        var region = new Region
        {
            Kind = element.TryGetProperty("kind", out var kind) ? kind.GetString() ?? "" : "",
            Points = xs.ToArray(),
        };
        BoundsOf(region);
        return region;
    }

    private static void BoundsOf(Region region)
    {
        region.MinX = float.MaxValue; region.MaxX = float.MinValue;
        region.MinZ = float.MaxValue; region.MaxZ = float.MinValue;
        for (var i = 0; i + 1 < region.Points.Length; i += 2)
        {
            region.MinX = Math.Min(region.MinX, region.Points[i]);
            region.MaxX = Math.Max(region.MaxX, region.Points[i]);
            region.MinZ = Math.Min(region.MinZ, region.Points[i + 1]);
            region.MaxZ = Math.Max(region.MaxZ, region.Points[i + 1]);
        }
    }

    private static void ExtendBounds(Region region)
    {
        region.MinX -= region.HalfWidth; region.MaxX += region.HalfWidth;
        region.MinZ -= region.HalfWidth; region.MaxZ += region.HalfWidth;
    }

    private static float ReadFloat(JsonElement element, string name, float fallback) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetSingle() : fallback;

    private static string SurfaceManifestPathFor(string bundleRelativePath)
    {
        if (string.IsNullOrWhiteSpace(bundleRelativePath)) return null;
        var normalized = bundleRelativePath.Replace('/', System.IO.Path.DirectorySeparatorChar)
                                           .Replace('\\', System.IO.Path.DirectorySeparatorChar);
        var folder = System.IO.Path.GetDirectoryName(normalized);
        if (string.IsNullOrEmpty(folder)) return null;
        return System.IO.Path.Combine(ContentRoots.LibraryFolder, folder, "surfaces-manifest.json");
    }
}
