using System.Text.Json;
using System.Text.Json.Serialization;

namespace DgmCustomCourses;

internal sealed class CourseDefinition
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; }

    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    [JsonPropertyName("baseCourse")]
    public string BaseCourse { get; init; } = "CanonPark";

    [JsonPropertyName("baseLayout")]
    public string BaseLayout { get; init; } = "";

    [JsonPropertyName("description")]
    public string Description { get; init; } = "";

    [JsonPropertyName("courseCardImage")]
    public string CourseCardImage { get; init; } = "";

    [JsonPropertyName("autoLayout")]
    public string AutoLayout { get; init; } = "";

    [JsonPropertyName("waterLandingClearanceMeters")]
    public float WaterLandingClearanceMeters { get; init; } = 4f;

    [JsonPropertyName("holes")]
    public List<HoleDefinition> Holes { get; set; } = new();

    /// Extra tee/basket variants of this course. Each entry replaces per-hole fields of the base
    /// `holes` list for one selectable layout; holes a layout does not override play the base hole,
    /// which is how a red-tee layout fills its remaining holes with the white tees. An absent or
    /// empty list keeps the single-layout behaviour every course had before.
    [JsonPropertyName("layouts")]
    public List<CourseLayoutDefinition> Layouts { get; init; } = new();

    [JsonPropertyName("mapScene")]
    public MapSceneDefinition MapScene { get; init; }

    [JsonPropertyName("mapWorldBounds")]
    public MapWorldBoundsDefinition MapWorldBounds { get; init; }

    [JsonPropertyName("layoutGroundColliderExclusions")]
    public List<string> LayoutGroundColliderExclusions { get; init; } = new();

    [JsonPropertyName("mapLighting")]
    public MapLightingDefinition MapLighting { get; init; } = new();

    [JsonIgnore]
    public string SourceDirectory { get; private set; } = "";

    [JsonIgnore]
    public string PreviewFingerprint { get; private set; } = "";

    private Dictionary<string, IReadOnlyList<HoleDefinition>> _effectiveHoles;

    [JsonIgnore]
    public IReadOnlyList<CourseLayoutDefinition> DefinedLayouts => Layouts ?? (IReadOnlyList<CourseLayoutDefinition>)Array.Empty<CourseLayoutDefinition>();

    /// True when the course JSON declares layout variants; without them the course keeps the
    /// single-layout behaviour every course had before.
    [JsonIgnore]
    public bool HasMultipleLayouts => DefinedLayouts.Count > 0;

    /// The layout the course opens on: the entry marked `default`, otherwise the first entry.
    [JsonIgnore]
    public CourseLayoutDefinition DefaultLayout
    {
        get
        {
            var list = DefinedLayouts;
            if (list.Count == 0)
                return null;
            return list.FirstOrDefault(layout => layout != null && layout.IsDefault) ?? list[0];
        }
    }

    /// The game-facing layout id for one variant: the default keeps the plain `custom_<course>` id
    /// existing courses and personal bests already use, other variants get `custom_<course>__<layout>`.
    public string RuntimeLayoutId(string layoutId) =>
        string.IsNullOrEmpty(layoutId) ? $"custom_{Id.ToLowerInvariant()}" : $"custom_{Id.ToLowerInvariant()}__{layoutId.ToLowerInvariant()}";

    /// The holes one layout plays: the base holes with that layout's per-hole overrides merged in.
    /// The default layout with no overrides returns the base list itself.
    public IReadOnlyList<HoleDefinition> GetEffectiveHoles(string layoutId)
    {
        _effectiveHoles ??= new Dictionary<string, IReadOnlyList<HoleDefinition>>(StringComparer.OrdinalIgnoreCase);
        if (_effectiveHoles.TryGetValue(layoutId ?? "", out var cached))
            return cached;

        var layout = FindLayout(layoutId);
        IReadOnlyList<HoleDefinition> holes;
        if (layout == null || layout.Holes == null || layout.Holes.Count == 0)
            holes = Holes;
        else
        {
            // Only overridden holes are copied; ApplyOverride never mutates its source, so the
            // fallback holes stay the base instances every other variant and read shares.
            var merged = new List<HoleDefinition>(Holes);
            foreach (var overrideHole in layout.Holes ?? (IReadOnlyList<HoleOverrideDefinition>)Array.Empty<HoleOverrideDefinition>())
                merged[overrideHole.Hole - 1] = merged[overrideHole.Hole - 1].ApplyOverride(overrideHole);
            holes = merged;
        }

        _effectiveHoles[layoutId ?? ""] = holes;
        return holes;
    }

    /// A copy of this definition whose holes are one layout's effective holes; everything else -
    /// id, name, map scene, bounds, lighting - is shared with the base definition.
    internal CourseDefinition CloneWithHoles(IReadOnlyList<HoleDefinition> holes)
    {
        var clone = (CourseDefinition)MemberwiseClone();
        clone.Holes = holes.ToList();
        clone._effectiveHoles = null;
        return clone;
    }

    internal CourseLayoutDefinition FindLayout(string layoutId)
    {
        if (string.IsNullOrEmpty(layoutId))
            return DefaultLayout;
        return DefinedLayouts.FirstOrDefault(layout => string.Equals(layout.Id, layoutId, StringComparison.OrdinalIgnoreCase));
    }

    public static CourseDefinition Read(string path)
    {
        var source = File.ReadAllText(path);
        var definition = JsonSerializer.Deserialize<CourseDefinition>(source, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? throw new InvalidDataException("The course file was empty.");

        definition.SourceDirectory = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        definition.Validate(path);
        definition.PreviewFingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source))).Substring(0, 16).ToLowerInvariant();
        return definition;
    }

    private void Validate(string path)
    {
        if (SchemaVersion is not (1 or 2))
            throw new InvalidDataException($"Unsupported schemaVersion {SchemaVersion}; this loader supports 1 and 2.");
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 48 || Id.Any(c => !((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '-' or '_')))
            throw new InvalidDataException("id must contain 1-48 ASCII letters, digits, hyphens, or underscores.");
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 64)
            throw new InvalidDataException("name must contain 1-64 characters.");
        if (Holes.Count is < 1 or > 18)
            throw new InvalidDataException("holes must contain between 1 and 18 entries.");
        if (string.IsNullOrWhiteSpace(BaseCourse))
            throw new InvalidDataException("baseCourse is required.");
        if (!string.IsNullOrWhiteSpace(AutoLayout) && !string.Equals(AutoLayout, "long", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("autoLayout must be empty or 'long'.");
        if (!string.IsNullOrWhiteSpace(AutoLayout) && (MapScene == null || Holes.Any(hole => hole.MapTeePosition != null || hole.MapBasketPosition != null)))
            throw new InvalidDataException("autoLayout requires an imported map with no explicit tee or basket positions.");
        if (!float.IsFinite(WaterLandingClearanceMeters) || WaterLandingClearanceMeters is < 0f or > 25f)
            throw new InvalidDataException("waterLandingClearanceMeters must be between 0 and 25 meters.");
        ValidateLayouts();
        if (LayoutGroundColliderExclusions == null || LayoutGroundColliderExclusions.Count > 8 || LayoutGroundColliderExclusions.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 64))
            throw new InvalidDataException("layoutGroundColliderExclusions must contain at most eight non-empty names of 64 characters or fewer.");

        ValidateImageName(CourseCardImage, "courseCardImage");
        for (var i = 0; i < Holes.Count; i++)
        {
            var hole = Holes[i];
            if (hole.Par is < 1 or > 8)
                throw new InvalidDataException($"holes[{i}].par must be between 1 and 8.");
            if (hole.LengthMeters is < 1 or > 2000)
                throw new InvalidDataException($"holes[{i}].lengthMeters must be between 1 and 2000.");
            if (hole.ShotLimit is < 0 or > 20)
                throw new InvalidDataException($"holes[{i}].shotLimit must be 0 (no limit) or between 1 and 20.");

            hole.TeeOffset.Validate($"holes[{i}].teeOffset");
            hole.BasketOffset.Validate($"holes[{i}].basketOffset");
            if (!string.Equals(hole.BasketAnchor, "basket", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(hole.BasketAnchor, "tee", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"holes[{i}].basketAnchor must be \"basket\" or \"tee\".");
            if (!float.IsFinite(hole.TeeYawDegrees))
                throw new InvalidDataException($"holes[{i}].teeYawDegrees must be finite.");
            if (!float.IsFinite(hole.BasketYawDegrees))
                throw new InvalidDataException($"holes[{i}].basketYawDegrees must be finite.");
            ValidateImageName(hole.CardImage, $"holes[{i}].cardImage");
            if (hole.ObZones.Count > 12)
                throw new InvalidDataException($"holes[{i}].obZones may contain no more than 12 zones.");

            for (var zoneIndex = 0; zoneIndex < hole.ObZones.Count; zoneIndex++)
            {
                var zone = hole.ObZones[zoneIndex];
                if (zone.Points.Count is < 3 or > 64)
                    throw new InvalidDataException($"holes[{i}].obZones[{zoneIndex}].points must contain between 3 and 64 points.");
                foreach (var point in zone.Points)
                    point.Validate($"holes[{i}].obZones[{zoneIndex}].points");
            }

            hole.MapTeePosition?.Validate($"holes[{i}].mapTeePosition");
            hole.MapBasketPosition?.Validate($"holes[{i}].mapBasketPosition");
            if ((hole.MapTeePosition == null) != (hole.MapBasketPosition == null))
                throw new InvalidDataException($"holes[{i}] must provide both mapTeePosition and mapBasketPosition.");
        }

        if (MapScene != null)
        {
            MapScene.Validate();
            MapWorldBounds?.Validate();
            (MapLighting ?? new MapLightingDefinition()).Validate();
            var anyMapPositions = Holes.Any(hole => hole.MapTeePosition != null);
            if (anyMapPositions && Holes.Any(hole => hole.MapTeePosition == null))
                throw new InvalidDataException("Map hole positions must be supplied for every hole or omitted for every hole.");
        }
        else if (Holes.Any(hole => hole.MapTeePosition != null))
        {
            throw new InvalidDataException("mapTeePosition and mapBasketPosition require mapScene.");
        }
    }

    private void ValidateLayouts()
    {
        if (Layouts == null || Layouts.Count == 0)
            return;
        if (Layouts.Count > 12)
            throw new InvalidDataException("layouts may contain at most 12 entries.");
        if (!string.IsNullOrWhiteSpace(AutoLayout))
            throw new InvalidDataException("autoLayout cannot be combined with layouts; automatic placement produces one layout.");

        var declaredDefault = 0;
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Layouts.Count; i++)
        {
            var layout = Layouts[i];
            if (layout == null || string.IsNullOrWhiteSpace(layout.Id) || layout.Id.Length > 32 ||
                layout.Id[0] is not (>= 'a' and <= 'z' or >= '0' and <= '9') ||
                layout.Id.Any(c => !((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c is '-' or '_')))
                throw new InvalidDataException($"layouts[{i}].id must be a 1-32 character lowercase slug of ASCII letters, digits, hyphens, or underscores.");
            if (!ids.Add(layout.Id))
                throw new InvalidDataException($"Duplicate course layout id '{layout.Id}'.");
            if (string.IsNullOrWhiteSpace(layout.Name) || layout.Name.Length > 64)
                throw new InvalidDataException($"layouts[{i}].name must contain 1-64 characters.");
            if (layout.IsDefault)
                declaredDefault++;
            if (declaredDefault > 1)
                throw new InvalidDataException("At most one layout may be marked default.");
            if (layout.Holes == null)
                layout.Holes = new List<HoleOverrideDefinition>();
            var isDefault = ReferenceEquals(layout, DefaultLayout);
            if (!isDefault && layout.Holes.Count == 0)
                throw new InvalidDataException($"Layout '{layout.Id}' overrides no holes; a non-default layout must override at least one hole.");

            var seen = new HashSet<int>();
            for (var j = 0; j < layout.Holes.Count; j++)
            {
                var overrideHole = layout.Holes[j];
                if (overrideHole == null)
                    throw new InvalidDataException($"layouts[{i}].holes[{j}] is null.");
                if (overrideHole.Hole < 1 || overrideHole.Hole > Holes.Count)
                    throw new InvalidDataException($"layouts[{i}].holes[{j}].hole must be a hole number between 1 and {Holes.Count}.");
                if (!seen.Add(overrideHole.Hole))
                    throw new InvalidDataException($"Layout '{layout.Id}' overrides hole {overrideHole.Hole} more than once.");
                overrideHole.Validate($"layouts[{i}].holes[{j}]");
            }
        }

        // Every effective hole must stay a valid hole: the merged positions keep the both-or-neither
        // rule and the merged numbers stay inside their ranges.
        foreach (var layout in DefinedLayouts)
        {
            var holes = GetEffectiveHoles(string.IsNullOrEmpty(layout.Id) ? "" : layout.Id);
            for (var i = 0; i < holes.Count; i++)
            {
                var hole = holes[i];
                if ((hole.MapTeePosition == null) != (hole.MapBasketPosition == null))
                    throw new InvalidDataException($"Layout '{layout.Id}' hole {i + 1}: mapTeePosition and mapBasketPosition must be supplied together.");
                if (hole.Par is < 1 or > 8 || hole.LengthMeters is < 1 or > 2000)
                    throw new InvalidDataException($"Layout '{layout.Id}' hole {i + 1}: par or lengthMeters is outside its range after the override.");
            }
        }
    }

    private static void ValidateImageName(string name, string field)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;
        if (!string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal) ||
            !name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{field} must be a PNG filename in the course folder.");
    }
}

internal sealed class HoleDefinition
{
    public HoleDefinition()
    {
    }

    [JsonPropertyName("par")]
    public int Par { get; set; } = 3;

    [JsonPropertyName("lengthMeters")]
    public int LengthMeters { get; set; } = 60;

    [JsonPropertyName("pinVariant")]
    public string PinVariant { get; init; } = "Default";

    [JsonPropertyName("teeVariant")]
    public string TeeVariant { get; init; } = "Default";

    [JsonPropertyName("teeOffset")]
    public LocalOffset TeeOffset { get; init; } = new();

    [JsonPropertyName("basketOffset")]
    public LocalOffset BasketOffset { get; init; } = new();

    /// Which object basketOffset is read from: the base hole's basket ("basket", the default, and
    /// what the editor's basket drag writes) or the base hole's tee ("tee"). A converter that lays
    /// a foreign hole onto the base course needs the tee anchor, because a built-in hole's nominal
    /// distance is not the straight line from its tee to its basket, so a basket offset measured
    /// from the base basket against that nominal distance lands the basket somewhere else.
    [JsonPropertyName("basketAnchor")]
    public string BasketAnchor { get; init; } = "basket";

    [JsonPropertyName("teeYawDegrees")]
    public float TeeYawDegrees { get; init; }

    [JsonPropertyName("basketYawDegrees")]
    public float BasketYawDegrees { get; init; }

    [JsonPropertyName("teeEnabled")]
    public bool TeeEnabled { get; init; }

    [JsonPropertyName("cardEnabled")]
    public bool CardEnabled { get; init; }

    [JsonPropertyName("basketEnabled")]
    public bool BasketEnabled { get; init; } = true;

    [JsonPropertyName("shotLimit")]
    public int ShotLimit { get; init; }

    [JsonPropertyName("cardImage")]
    public string CardImage { get; init; } = "";

    [JsonPropertyName("obZones")]
    public List<ObZoneDefinition> ObZones { get; init; } = new();

    [JsonPropertyName("mapTeePosition")]
    public MapWorldPosition MapTeePosition { get; init; }

    [JsonPropertyName("mapBasketPosition")]
    public MapWorldPosition MapBasketPosition { get; init; }

    /// A field-for-field copy; the layout merge clones base holes before applying overrides so a
    /// variant never mutates the definition other variants share.
    internal HoleDefinition Clone() => new HoleDefinition(this, null);

    /// A copy of this hole with one layout override's present fields replacing the base values.
    internal HoleDefinition ApplyOverride(HoleOverrideDefinition overrideHole) => new HoleDefinition(this, overrideHole);

    private HoleDefinition(HoleDefinition source, HoleOverrideDefinition o)
    {
        Par = o?.Par ?? source.Par;
        LengthMeters = o?.LengthMeters ?? source.LengthMeters;
        // A layout can name the pad and basket this hole plays, so a red layout fills every hole
        // with the course's red tees and its alternate pins without restating any positions.
        PinVariant = string.IsNullOrWhiteSpace(o?.PinVariant) ? source.PinVariant : o.PinVariant;
        TeeVariant = string.IsNullOrWhiteSpace(o?.TeeVariant) ? source.TeeVariant : o.TeeVariant;
        TeeOffset = o?.TeeOffset != null
            ? new LocalOffset { Right = o.TeeOffset.Right ?? source.TeeOffset.Right, Up = o.TeeOffset.Up ?? source.TeeOffset.Up, Forward = o.TeeOffset.Forward ?? source.TeeOffset.Forward }
            : source.TeeOffset;
        BasketOffset = o?.BasketOffset != null
            ? new LocalOffset { Right = o.BasketOffset.Right ?? source.BasketOffset.Right, Up = o.BasketOffset.Up ?? source.BasketOffset.Up, Forward = o.BasketOffset.Forward ?? source.BasketOffset.Forward }
            : source.BasketOffset;
        BasketAnchor = source.BasketAnchor;
        TeeYawDegrees = o?.TeeYawDegrees ?? source.TeeYawDegrees;
        BasketYawDegrees = o?.BasketYawDegrees ?? source.BasketYawDegrees;
        TeeEnabled = source.TeeEnabled;
        CardEnabled = source.CardEnabled;
        BasketEnabled = source.BasketEnabled;
        ShotLimit = source.ShotLimit;
        CardImage = source.CardImage;
        ObZones = source.ObZones;
        MapTeePosition = o?.MapTeePosition ?? source.MapTeePosition;
        MapBasketPosition = o?.MapBasketPosition ?? source.MapBasketPosition;
    }
}

/// One selectable variant of a course: per-hole overrides on top of the course's base `holes`.
/// Holes the layout does not override play the base hole, so a tee-colour layout only lists the
/// holes whose tee it moves and the rest keep the default (white) tees.
internal sealed class CourseLayoutDefinition
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    /// Marks the layout the course opens on and the one personal bests and autostart resolve to
    /// when no layout is named. At most one entry may set it; without any, the first entry is the
    /// default. The default layout's holes are the course's base `holes` unless it overrides some.
    [JsonPropertyName("default")]
    public bool IsDefault { get; init; }

    [JsonPropertyName("holes")]
    public List<HoleOverrideDefinition> Holes { get; set; } = new();
}

/// One hole's replacement fields inside a layout variant. Only the fields present override the
/// base hole; `hole` is the 1-based hole number.
internal sealed class HoleOverrideDefinition
{
    [JsonPropertyName("hole")]
    public int Hole { get; init; }

    [JsonPropertyName("par")]
    public int? Par { get; init; }

    [JsonPropertyName("lengthMeters")]
    public int? LengthMeters { get; init; }

    /// The DGM tee pad this layout plays on the hole, named by variant. Absent keeps the base hole's
    /// tee variant; a variant the base scene does not carry falls back to the hole's active pad.
    [JsonPropertyName("teeVariant")]
    public string TeeVariant { get; init; }

    /// The DGM basket pin this layout plays on the hole, named by variant. Absent keeps the base.
    [JsonPropertyName("pinVariant")]
    public string PinVariant { get; init; }

    [JsonPropertyName("teeYawDegrees")]
    public float? TeeYawDegrees { get; init; }

    [JsonPropertyName("basketYawDegrees")]
    public float? BasketYawDegrees { get; init; }

    [JsonPropertyName("teeOffset")]
    public LocalOffsetOverride TeeOffset { get; init; }

    [JsonPropertyName("basketOffset")]
    public LocalOffsetOverride BasketOffset { get; init; }

    [JsonPropertyName("mapTeePosition")]
    public MapWorldPosition MapTeePosition { get; init; }

    [JsonPropertyName("mapBasketPosition")]
    public MapWorldPosition MapBasketPosition { get; init; }

    internal void Validate(string prefix)
    {
        if (Par is < 1 or > 8)
            throw new InvalidDataException($"{prefix}.par must be between 1 and 8.");
        if (LengthMeters is < 1 or > 2000)
            throw new InvalidDataException($"{prefix}.lengthMeters must be between 1 and 2000.");
        if (TeeVariant is not null && !IsVariantName(TeeVariant))
            throw new InvalidDataException($"{prefix}.teeVariant must name a DGM tee variant: {string.Join(", ", VariantNames)}.");
        if (PinVariant is not null && !IsVariantName(PinVariant))
            throw new InvalidDataException($"{prefix}.pinVariant must name a DGM basket pin variant: {string.Join(", ", VariantNames)}.");
        if (TeeYawDegrees is not null && !float.IsFinite(TeeYawDegrees.Value))
            throw new InvalidDataException($"{prefix}.teeYawDegrees must be finite.");
        if (BasketYawDegrees is not null && !float.IsFinite(BasketYawDegrees.Value))
            throw new InvalidDataException($"{prefix}.basketYawDegrees must be finite.");
        TeeOffset?.Validate($"{prefix}.teeOffset");
        BasketOffset?.Validate($"{prefix}.basketOffset");
        MapTeePosition?.Validate($"{prefix}.mapTeePosition");
        MapBasketPosition?.Validate($"{prefix}.mapBasketPosition");
    }

    /// The variant names DGM's tee pads and basket pins answer to (BasketBehaviour.PinVariant).
    internal static readonly string[] VariantNames = { "Default", "Blue", "Red", "Yellow", "Black" };

    internal static bool IsVariantName(string name) =>
        !string.IsNullOrWhiteSpace(name) &&
        VariantNames.Any(variant => string.Equals(variant, name, StringComparison.OrdinalIgnoreCase));
}

/// A layout override's local offset: each axis is optional, so an override can move a tee
/// sideways without restating its height.
internal sealed class LocalOffsetOverride
{
    [JsonPropertyName("right")]
    public float? Right { get; init; }

    [JsonPropertyName("up")]
    public float? Up { get; init; }

    [JsonPropertyName("forward")]
    public float? Forward { get; init; }

    internal void Validate(string name)
    {
        if (Right is not null && (!float.IsFinite(Right.Value) || Math.Abs(Right.Value) > 2000))
            throw new InvalidDataException($"{name}.right must be finite and within 2000 meters.");
        if (Up is not null && (!float.IsFinite(Up.Value) || Math.Abs(Up.Value) > 200))
            throw new InvalidDataException($"{name}.up must be finite and within 200 meters.");
        if (Forward is not null && (!float.IsFinite(Forward.Value) || Math.Abs(Forward.Value) > 2000))
            throw new InvalidDataException($"{name}.forward must be finite and within 2000 meters.");
    }
}

internal sealed class MapSceneDefinition
{
    [JsonPropertyName("scenePath")]
    public string ScenePath { get; init; } = "";

    [JsonPropertyName("bundlePath")]
    public string BundlePath { get; init; } = "";

    [JsonPropertyName("dependencyBundlePaths")]
    public List<string> DependencyBundlePaths { get; init; } = new();

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ScenePath) || !ScenePath.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("mapScene.scenePath must be the .unity path inside the AssetBundle.");
        ValidateRelativePath(ScenePath, "mapScene.scenePath");
        ValidateRelativePath(BundlePath, "mapScene.bundlePath");
        foreach (var dependency in DependencyBundlePaths)
            ValidateRelativePath(dependency, "mapScene.dependencyBundlePaths");
    }

    private static void ValidateRelativePath(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || Path.IsPathRooted(value))
            throw new InvalidDataException($"{name} must be a relative path.");

        var segments = value.Replace('\\', '/').Split('/');
        if (segments.Any(segment => segment is "" or "." or ".."))
            throw new InvalidDataException($"{name} cannot contain empty, '.' or '..' path segments.");
    }
}

internal sealed class MapWorldBoundsDefinition
{
    [JsonPropertyName("minX")]
    public float MinX { get; init; } = -100;

    [JsonPropertyName("maxX")]
    public float MaxX { get; init; } = 100;

    [JsonPropertyName("minZ")]
    public float MinZ { get; init; } = -100;

    [JsonPropertyName("maxZ")]
    public float MaxZ { get; init; } = 100;

    [JsonPropertyName("groundY")]
    public float GroundY { get; init; }

    public void Validate()
    {
        if (!float.IsFinite(MinX) || !float.IsFinite(MaxX) || !float.IsFinite(MinZ) || !float.IsFinite(MaxZ) || !float.IsFinite(GroundY) ||
            MaxX <= MinX || MaxZ <= MinZ || Math.Max(Math.Max(Math.Abs(MinX), Math.Abs(MaxX)), Math.Max(Math.Max(Math.Abs(MinZ), Math.Abs(MaxZ)), Math.Abs(GroundY))) > 10000)
            throw new InvalidDataException("mapWorldBounds must contain finite coordinates with maxX/maxZ greater than minX/minZ.");
    }
}

internal sealed class MapLightingDefinition
{
    [JsonPropertyName("preserveLightmaps")]
    public bool PreserveLightmaps { get; init; }

    [JsonPropertyName("supplementLighting")]
    public bool SupplementLighting { get; init; }

    [JsonPropertyName("forceFallbackMaterials")]
    public bool ForceFallbackMaterials { get; init; }

    [JsonPropertyName("forceUnlitMaterials")]
    public bool ForceUnlitMaterials { get; init; } = true;

    [JsonPropertyName("ignoreSourceTint")]
    public bool IgnoreSourceTint { get; init; }

    [JsonPropertyName("repairTerrainMaterials")]
    public bool RepairTerrainMaterials { get; init; }

    [JsonPropertyName("repairTerrainTextureDetails")]
    public bool RepairTerrainTextureDetails { get; init; }

    [JsonPropertyName("useBaseSkybox")]
    public bool UseBaseSkybox { get; init; }

    [JsonPropertyName("disableCameraOcclusionCulling")]
    public bool DisableCameraOcclusionCulling { get; init; }

    [JsonPropertyName("hideHoloWalls")]
    public bool HideHoloWalls { get; init; }

    [JsonPropertyName("forceTreeMeshLods")]
    public bool ForceTreeMeshLods { get; init; }

    [JsonPropertyName("exportFoliageDiagnostics")]
    public bool ExportFoliageDiagnostics { get; init; }

    [JsonPropertyName("useLitFoliageMaterials")]
    public bool UseLitFoliageMaterials { get; init; }

    [JsonPropertyName("realtimeMapShadows")]
    public bool RealtimeMapShadows { get; init; }

    [JsonPropertyName("hideImportedParticles")]
    public bool HideImportedParticles { get; init; }

    [JsonPropertyName("generateTreeCanopyColliders")]
    public bool GenerateTreeCanopyColliders { get; init; }

    // On by default: imported-map foliage drags the disc through the game's own leaf reaction.
    // A course that explicitly sets false opts out.
    [JsonPropertyName("experimentalFoliageInteractions")]
    public bool ExperimentalFoliageInteractions { get; init; } = true;

    [JsonPropertyName("useGameFoliageShader")]
    public bool UseGameFoliageShader { get; init; }

    [JsonPropertyName("preferBaseCourseSun")]
    public bool PreferBaseCourseSun { get; init; }

    [JsonPropertyName("localLightIntensityMultiplier")]
    public float LocalLightIntensityMultiplier { get; init; } = 1f;

    [JsonPropertyName("suppressedEmissionTextures")]
    public List<string> SuppressedEmissionTextures { get; init; } = new();

    [JsonPropertyName("hiddenLightFixtureTextures")]
    public List<string> HiddenLightFixtureTextures { get; init; } = new();

    [JsonPropertyName("suppressedLightRoots")]
    public List<string> SuppressedLightRoots { get; init; } = new();

    [JsonPropertyName("albedoBrightness")]
    public float AlbedoBrightness { get; init; } = 1.5f;

    [JsonPropertyName("ambientColor")]
    public MapColorDefinition AmbientColor { get; init; } = new() { R = 0.75f, G = 0.75f, B = 0.78f };

    [JsonPropertyName("ambientIntensity")]
    public float AmbientIntensity { get; init; } = 1f;

    [JsonPropertyName("keyLightColor")]
    public MapColorDefinition KeyLightColor { get; init; } = new();

    [JsonPropertyName("keyLightIntensity")]
    public float KeyLightIntensity { get; init; } = 2.5f;

    [JsonPropertyName("keyLightYawDegrees")]
    public float KeyLightYawDegrees { get; init; } = -30f;

    [JsonPropertyName("keyLightPitchDegrees")]
    public float KeyLightPitchDegrees { get; init; } = 50f;

    public void Validate()
    {
        (AmbientColor ?? new MapColorDefinition()).Validate("mapLighting.ambientColor");
        (KeyLightColor ?? new MapColorDefinition()).Validate("mapLighting.keyLightColor");
        if (!float.IsFinite(AmbientIntensity) || AmbientIntensity is < 0 or > 2.5f)
            throw new InvalidDataException("mapLighting.ambientIntensity must be between 0 and 2.5.");
        if (!float.IsFinite(KeyLightIntensity) || KeyLightIntensity is < 0 or > 5)
            throw new InvalidDataException("mapLighting.keyLightIntensity must be between 0 and 5.");
        if (!float.IsFinite(LocalLightIntensityMultiplier) || LocalLightIntensityMultiplier is < 0 or > 5)
            throw new InvalidDataException("mapLighting.localLightIntensityMultiplier must be between 0 and 5.");
        if (SuppressedEmissionTextures != null && (SuppressedEmissionTextures.Count > 32 || SuppressedEmissionTextures.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 128)))
            throw new InvalidDataException("mapLighting.suppressedEmissionTextures must contain at most 32 non-empty texture names of at most 128 characters.");
        if (HiddenLightFixtureTextures != null && (HiddenLightFixtureTextures.Count > 32 || HiddenLightFixtureTextures.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 128)))
            throw new InvalidDataException("mapLighting.hiddenLightFixtureTextures must contain at most 32 non-empty texture names of at most 128 characters.");
        if (SuppressedLightRoots != null && (SuppressedLightRoots.Count > 32 || SuppressedLightRoots.Any(path => string.IsNullOrWhiteSpace(path) || path.Length > 256)))
            throw new InvalidDataException("mapLighting.suppressedLightRoots must contain at most 32 non-empty hierarchy paths of at most 256 characters.");
        if (!float.IsFinite(AlbedoBrightness) || AlbedoBrightness is < 0.5f or > 3f)
            throw new InvalidDataException("mapLighting.albedoBrightness must be between 0.5 and 3.");
        if (!float.IsFinite(KeyLightYawDegrees) || !float.IsFinite(KeyLightPitchDegrees) || KeyLightPitchDegrees is < -89 or > 89)
            throw new InvalidDataException("mapLighting light angles must be finite, with pitch between -89 and 89 degrees.");
    }
}

internal sealed class MapColorDefinition
{
    [JsonPropertyName("r")]
    public float R { get; init; } = 1f;

    [JsonPropertyName("g")]
    public float G { get; init; } = 1f;

    [JsonPropertyName("b")]
    public float B { get; init; } = 1f;

    public void Validate(string name)
    {
        if (!float.IsFinite(R) || !float.IsFinite(G) || !float.IsFinite(B) || R is < 0 or > 1 || G is < 0 or > 1 || B is < 0 or > 1)
            throw new InvalidDataException($"{name} color channels must be between 0 and 1.");
    }
}

internal sealed class MapWorldPosition
{
    [JsonPropertyName("x")]
    public float X { get; init; }

    [JsonPropertyName("y")]
    public float Y { get; init; }

    [JsonPropertyName("z")]
    public float Z { get; init; }

    public void Validate(string name)
    {
        if (!float.IsFinite(X) || !float.IsFinite(Y) || !float.IsFinite(Z))
            throw new InvalidDataException($"{name} values must be finite.");
        if (Math.Abs(X) > 10000 || Math.Abs(Y) > 10000 || Math.Abs(Z) > 10000)
            throw new InvalidDataException($"{name} values are outside the supported range.");
    }
}

internal sealed class ObZoneDefinition
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = "OB";

    [JsonPropertyName("points")]
    public List<PlanPoint> Points { get; init; } = new();
}

internal sealed class PlanPoint
{
    [JsonPropertyName("right")]
    public float Right { get; init; }

    [JsonPropertyName("forward")]
    public float Forward { get; init; }

    public void Validate(string name)
    {
        if (!float.IsFinite(Right) || !float.IsFinite(Forward) || Math.Abs(Right) > 1000 || Math.Abs(Forward) > 1000)
            throw new InvalidDataException($"{name} coordinates must be finite and between -1000 and 1000 meters.");
    }
}

internal sealed class LocalOffset
{
    [JsonPropertyName("right")]
    public float Right { get; init; }

    [JsonPropertyName("up")]
    public float Up { get; init; }

    [JsonPropertyName("forward")]
    public float Forward { get; init; }

    public void Validate(string name)
    {
        if (!float.IsFinite(Right) || !float.IsFinite(Up) || !float.IsFinite(Forward))
            throw new InvalidDataException($"{name} values must be finite.");
        if (Math.Abs(Right) > 2000 || Math.Abs(Up) > 200 || Math.Abs(Forward) > 2000)
            throw new InvalidDataException($"{name} values are outside the supported range.");
    }
}
