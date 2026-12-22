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
/// no dust, no grass kick, and the disc's native ground friction never applies at all.
///
/// This class adopts one suspended mapper as a bridge, answers GetTextureMix from the course's
/// Studio surface plan (surfaces-manifest.json beside the map bundle) so the game picks its own
/// surface type and effect prefab, and exposes the game's own Surface assets (friction, softness,
/// effect prefabs) to the seams in ImportedSurfaceBridgePatch and ImportedSurfaceFriction.
/// Nothing here authors an effect or a physics constant: the values are the game's Surface assets
/// and the map's designed areas.
///
/// The disc's ground friction is applied per physics step from these values
/// (ImportedSurfaceFriction) rather than through the game's DiscGroundSolver: that solver only
/// contacts the world through the mapper's native IGroundShape, and on this game's interop a mod
/// cannot supply one - generated interop types wrap native objects (Il2CppObjectBase.CreateGCHandle
/// throws on a null pointer, so a managed IGroundShape subclass is never callable from native
/// code), and this build's generated TerrainData carries no constructor or size/resolution setters
/// to stand a replacement Terrain up for the game's native TerrainGroundShape. The solver door
/// stays shut; the effects and audio seams, which need no shape, run through the bridge.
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

    /// <summary>The map's ground colliders, for the friction raycasts that decide "on the ground".</summary>
    internal static bool IsImportedGround(Collider collider) =>
        collider != null && GroundColliders.ContainsKey(collider.GetInstanceID());

    /// <summary>
    /// Adopts a suspended base-terrain mapper as the surface bridge and loads the course's
    /// surface plan. Safe to call when the course ships no manifest: the map then classifies as
    /// grass everywhere inside its bounds, which still restores the game's effects, audio and
    /// friction values.
    /// </summary>
    internal static void Prepare(Scene mapScene, CourseDefinition definition, string courseName)
    {
        Reset();
        _courseName = courseName ?? "";
        var bounds = definition?.MapWorldBounds;
        if (bounds == null)
            return;

        // The bridge must be a mapper the isolation pass suspended for hidden base terrain: its
        // surface tables and audio banks are the base course's, which is the data the game's
        // effect and audio paths already know how to read.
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
        LoadManifest(definition);
        CollectGroundColliders(mapScene);

        _bridgeMapper = bridge;
        _surfaceManager = bridge.SurfaceManager;
        // The bridge stays suspended: its terrain is the hidden base terrain, and an enabled
        // mapper registers that heightfield with the game's solver world again - the tree-top
        // regression. Isolation owns the enabled flag; every game query the bridge serves
        // (effects, audio, trails) arrives through the Under patch, which answers with the
        // mapper regardless of its registration, and the game-verified runs confirm the seams
        // run with the mapper suspended.
        _ready = true;

        var summary = $"Bridged the game's surface pipeline for '{_courseName}': mapper='{bridge.name}', surfaceManager={( _surfaceManager == null ? "<none>" : "ok")}, ground colliders={GroundColliders.Count}, areas={AreaRegions.Count}, path lines={LineRegions.Count}.";
        Plugin.LogSource.LogInfo(summary);

        // The course JSON's hole positions are document-direct; CourseScenePatch mirrors x about
        // the map's centre when it places them, so classify in that same mirrored world frame.
        var mirrorCentreX = (bounds.MinX + bounds.MaxX) * 0.5f;
        foreach (var hole in definition.Holes.Take(2))
        {
            if (hole.MapTeePosition != null)
            {
                var x = 2f * mirrorCentreX - hole.MapTeePosition.X;
                LogSample($"tee ({x:F1},{hole.MapTeePosition.Z:F1})", Classify(new Vector3(x, 0, hole.MapTeePosition.Z)));
            }
            if (hole.MapBasketPosition != null)
            {
                var x = 2f * mirrorCentreX - hole.MapBasketPosition.X;
                LogSample($"basket ({x:F1},{hole.MapBasketPosition.Z:F1})", Classify(new Vector3(x, 0, hole.MapBasketPosition.Z)));
            }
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
        GroundColliderList.Clear();
        SurfaceCache.Clear();
        TextureIndexCache.Clear();
        ImportedSurfaceFriction.Reset();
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

    private static int _sampleLogs;

    /// <summary>
    /// Answers the game's ISurfaceSource.Sample for a point on the imported map with the game's
    /// own Surface asset values for the classified surface type, so anything the game reads
    /// through the mapper's surface source gets the game's own numbers for this map's ground.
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
            Plugin.LogSource.LogInfo($"Told the game the surface at ({world.x:F1},{world.y:F1},{world.z:F1}) is {type}: friction={friction:F2}, softness={softness:F2}, rolling={rolling:F2}.");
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

    private static void LoadManifest(CourseDefinition definition)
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

        // schemaVersion 2 carries world metres everywhere (ExportSurfacesManifest.cjs converts the
        // scene-side canvas feet once, at export). A version-1 manifest carries canvas feet and a
        // runtime mesh read; refusing it keeps one unambiguous coordinate story in the loader.
        var schemaVersion = root.TryGetProperty("schemaVersion", out var versionElement) && versionElement.ValueKind == JsonValueKind.Number
            ? versionElement.GetInt32()
            : 0;
        if (schemaVersion != 2)
        {
            Plugin.LogSource.LogInfo($"'{path}' is surfaces-manifest schemaVersion {schemaVersion}, not 2; regenerate it with Tools\\ExportSurfacesManifest.cjs. '{_courseName}' classifies as grass inside its bounds.");
            return;
        }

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
                var widthMeters = ReadFloat(line, "widthMeters", 0f);
                region.HalfWidth = Math.Max(widthMeters * 0.5f, 0.5f);
                ExtendBounds(region);
                LineRegions.Add(region);
            }

        Plugin.LogSource.LogInfo($"Loaded '{System.IO.Path.GetFileName(path)}' for '{_courseName}': {AreaRegions.Count} painted areas, {LineRegions.Count} path/road lines.");
    }

    private static Region ReadRegion(JsonElement element)
    {
        if (!element.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Array)
            return null;
        var xs = new System.Collections.Generic.List<float>();
        foreach (var point in points.EnumerateArray())
        {
            if (!point.TryGetProperty("x", out var xe) || !point.TryGetProperty("z", out var ze))
                continue;
            xs.Add(xe.GetSingle());
            xs.Add(ze.GetSingle());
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