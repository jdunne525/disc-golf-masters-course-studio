using Dgm;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.UI;

namespace DgmCustomCourses;

internal sealed partial class CourseRegistry
{
    private readonly string _folder;
    private readonly BepInEx.Logging.ManualLogSource _log;
    private readonly CourseCardFactory _courseCardFactory;
    private readonly List<CustomCourseRecord> _records = new();
    private readonly HashSet<string> _addedCourseEntries = new(StringComparer.OrdinalIgnoreCase);
    private CourseSelectionViewController _activeCourseSelectionView;
    private CourseSelectionViewController _scrollResetView;
    private int _layoutRefreshFrames;
    private float _nextLayoutRefresh;
    private bool _scrollUserInteracted;
    private bool _loggedScrollReset;
    private CourseSelectionViewController _pendingCourseSelectionView;
    private readonly CourseSelectionLoadGate _selectionLoadGate = new();
    private bool _selectorBuilding;

    public IReadOnlyList<CourseDefinition> Definitions => _records.Select(record => record.Definition).ToArray();

    public CourseRegistry(string folder, BepInEx.Logging.ManualLogSource log)
    {
        _folder = folder;
        _log = log;
        _courseCardFactory = new CourseCardFactory(log);
    }

    public void LoadDefinitions()
    {
        Directory.CreateDirectory(_folder);
        foreach (var path in Directory.GetFiles(_folder, "*.json").OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var definition = CourseDefinition.Read(path);
                if (_records.Any(record => string.Equals(record.Definition.Id, definition.Id, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException($"Duplicate course id '{definition.Id}'.");

                var numericId = MakeRuntimeId(definition.Id);
                while (_records.Any(record => record.RuntimeId == numericId))
                    numericId++;
                _records.Add(new CustomCourseRecord(definition, numericId));
            }
            catch (Exception ex)
            {
                _log.LogError($"Could not load course file '{Path.GetFileName(path)}': {ex.Message}");
            }
        }
    }

    public void RegisterLayouts(Il2CppSystem.Collections.Generic.List<CourseLayout> loadedLayouts)
    {
        if (loadedLayouts == null)
            return;

        foreach (var record in _records)
        {
            if (record.Layout != null)
                continue;

            if (!Enum.TryParse<CourseLayout.CourseID>(record.Definition.BaseCourse, true, out var baseCourseId))
            {
                if (!record.BaseCourseWarningLogged)
                {
                    _log.LogWarning($"Course '{record.Definition.Id}' names unknown baseCourse '{record.Definition.BaseCourse}'.");
                    record.BaseCourseWarningLogged = true;
                }
                continue;
            }

            CourseLayout source = null;
            for (var i = 0; i < loadedLayouts.Count; i++)
            {
                var candidate = loadedLayouts[i];
                if (candidate != null && candidate.courseID == baseCourseId &&
                    (string.IsNullOrWhiteSpace(record.Definition.BaseLayout) ||
                     string.Equals(candidate.layoutID, record.Definition.BaseLayout, StringComparison.OrdinalIgnoreCase)))
                {
                    source = candidate;
                    break;
                }
            }

            if (source == null)
            {
                if (!record.BaseCourseWarningLogged)
                {
                    _log.LogWarning($"Course '{record.Definition.Id}' is waiting for base course '{record.Definition.BaseCourse}'.");
                    record.BaseCourseWarningLogged = true;
                }
                continue;
            }

            try
            {
                RegisterVariants(record, source);
            }
            catch (Exception ex)
            {
                record.Variants.Clear();
                record.DefaultVariant = null;
                _log.LogError($"Could not create course '{record.Definition.Id}': {ex}");
            }
        }
    }

    private void RegisterVariants(CustomCourseRecord record, CourseLayout source)
    {
        var definition = record.Definition;
        if (!definition.HasMultipleLayouts)
        {
            var single = new CourseLayoutVariant { LayoutId = definition.RuntimeLayoutId(null), Name = definition.Name, Definition = definition };
            single.Layout = CreateVariantLayout(record, source, single);
            record.Variants.Add(single);
            record.DefaultVariant = single;
            ApplyCourseCard(record, single);
            _log.LogInfo($"Registered custom course '{definition.Name}' on scene '{single.Layout.sceneName}'.");
        }
        else
        {
            foreach (var layout in definition.DefinedLayouts)
            {
                var effective = definition.CloneWithHoles(definition.GetEffectiveHoles(layout.Id));
                var variant = new CourseLayoutVariant
                {
                    // The default variant keeps the plain custom_<course> id so personal bests,
                    // autostart and existing course references keep resolving; only the other
                    // variants get the __<layout> suffix.
                    LayoutId = definition.RuntimeLayoutId(ReferenceEquals(layout, definition.DefaultLayout) ? null : layout.Id),
                    // Like the built-in courses, every tier of a multi-layout course shows its
                    // own layout name; the course card still shows the course name.
                    Name = string.IsNullOrWhiteSpace(layout.Name) ? layout.Id : layout.Name,
                    SourceLayoutId = layout.Id,
                    Definition = effective
                };
                variant.Layout = CreateVariantLayout(record, source, variant);
                record.Variants.Add(variant);
                if (ReferenceEquals(layout, definition.DefaultLayout))
                    record.DefaultVariant = variant;
            }
            record.DefaultVariant ??= record.Variants[0];
            ApplyCourseCard(record, record.DefaultVariant);
            _log.LogInfo($"Registered custom course '{definition.Name}' with {record.Variants.Count} layouts ({string.Join(", ", record.Variants.Select(v => v.Name))}).");
        }
    }

    private CourseLayout CreateVariantLayout(CustomCourseRecord record, CourseLayout source, CourseLayoutVariant variant)
    {
        variant.Layout = UnityEngine.Object.Instantiate(source);
        var prefix = $"custom_{record.Definition.Id.ToLowerInvariant()}";
        variant.Layout.name = $"DGM_Custom_{record.Definition.Id}" + (variant.LayoutId.Length > prefix.Length ? variant.LayoutId.Substring(prefix.Length) : "");
        variant.Layout.courseID = (CourseLayout.CourseID)record.RuntimeId;
        variant.Layout.displayName = variant.Name;
        variant.Layout.layoutID = variant.LayoutId;
        variant.Layout.sceneName = source.sceneName;
        var holes = variant.Definition.Holes;
        variant.Layout.coursePar = holes.Sum(hole => hole.Par);
        variant.Layout.courseLength = holes.Sum(hole => hole.LengthMeters);
        variant.Layout.holePinVariants = BuildHoleVariants(holes);
        try { variant.Layout.courseLogo = CustomCourseBadge.GetSprite(); }
        catch (Exception ex) { _log.LogWarning($"Could not create the custom course badge: {ex.Message}"); }
        return variant.Layout;
    }

    private void ApplyCourseCard(CustomCourseRecord record, CourseLayoutVariant variant)
    {
        if (variant?.Layout == null) return;
        var definition = record.Definition;
        var courseCardName = definition.CourseCardImage;
        if (string.IsNullOrWhiteSpace(courseCardName))
            courseCardName = definition.Holes.FirstOrDefault(hole => !string.IsNullOrWhiteSpace(hole.CardImage))?.CardImage ?? "";
        var card = _courseCardFactory.LoadCourseCard(definition, courseCardName);
        if (card == null) return;
        variant.Layout.coursePreviewImageTexture = card;
        variant.Layout.layoutPreviewImageTexture = card;
        record.CourseCardTexture = card;
        record.CourseCardSprite = Sprite.Create(card, new Rect(0, 0, card.width, card.height), new Vector2(0.5f, 0.5f));
        // The card's name is how a run inside the game recognises this card: the course
        // list's own labels carry no readable text in this build, so the preview sprite
        // carries the course id and the auto-run matches the needle against it.
        record.CourseCardSprite.name = definition.Id;
    }

    public void SetRenderedCourseCard(CustomCourseRecord record, string path)
    {
        if (record?.DefaultVariant?.Layout == null) return;
        try
        {
            var texture = CourseCardFactory.LoadPngCourseCard(path, record.Definition.Id);
            var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
            _courseCardFactory.RememberRenderedCard(record.Definition, texture);
            record.CourseCardTexture = texture;
            record.CourseCardSprite = sprite;
            foreach (var variant in record.Variants)
            {
                if (variant.Layout == null) continue;
                variant.Layout.coursePreviewImageTexture = texture;
                variant.Layout.layoutPreviewImageTexture = texture;
            }
        }
        catch (Exception ex) { _log.LogWarning($"Could not load the new rendered card for '{record.Definition.Name}': {ex.Message}"); }
    }

    internal void RefreshAutoLayoutMetadata(CustomCourseRecord record)
    {
        if (record?.Layout == null) return;
        record.Layout.holePinVariants = BuildHoleVariants(record.Definition.Holes);
        record.Layout.coursePar = record.Definition.Holes.Sum(hole => hole.Par);
        record.Layout.courseLength = record.Definition.Holes.Sum(hole => hole.LengthMeters);
    }

    public void AppendLayouts(Il2CppSystem.Collections.Generic.List<CourseLayout> loadedLayouts)
    {
        // Reading the game's layout list is not the risky half - adding to a game-owned list while
        // the selector is building one is. The read happens even while a selector setup is pending,
        // because the game hands its layout list over once: a run whose list arrived during that
        // window registered nothing, and the selector's own fallback read does not always answer.
        // Catalog/previews are optional editor output. A game API change here
        // must not prevent playable custom layouts from being registered.
        try { CourseCatalogExporter.ExportBuiltInCourses(loadedLayouts); }
        catch (Exception ex) { _log.LogWarning($"Could not export the built-in catalog; continuing custom course registration: {ex.Message}"); }
        RegisterLayouts(loadedLayouts);
        if (_pendingCourseSelectionView != null && !_selectorBuilding)
            return;
        foreach (var record in _records)
        {
            foreach (var variant in record.Variants)
                if (variant.Layout != null && !ContainsReference(loadedLayouts, variant.Layout))
                    loadedLayouts.Add(variant.Layout);
        }

        if (_activeCourseSelectionView != null)
        {
            if (_selectorBuilding)
                AppendRegisteredCourseEntries(_activeCourseSelectionView);
            else
                SetUpCourseSelection(_activeCourseSelectionView);
        }

    }

    public void AppendCourseIds(Il2CppSystem.Collections.Generic.List<CourseLayout.CourseID> courseIds)
    {
        if (_pendingCourseSelectionView != null && !_selectorBuilding)
            return;
        foreach (var record in _records)
        {
            if (record.Layout == null)
                _ = CourseLayout.GetAllLayouts();
            if (record.Layout == null)
                continue;

            var id = (CourseLayout.CourseID)record.RuntimeId;
            var present = false;
            for (var i = 0; i < courseIds.Count; i++)
            {
                if (courseIds[i] == id)
                {
                    present = true;
                    break;
                }
            }
            if (!present)
                courseIds.Add(id);
        }
    }

    public void EnsureLayoutsRegistered()
    {
        if (!_records.Any(record => record.Layout == null))
            return;

        var layouts = CourseLayout.GetAllLayouts();
        if (layouts != null)
            RegisterLayouts(layouts);
    }

    public CustomCourseRecord FindByRuntimeId(int runtimeId) => _records.FirstOrDefault(record => record.RuntimeId == runtimeId && record.DefaultVariant?.Layout != null);

    public CustomCourseRecord FindByLayoutId(string layoutId) => _records.FirstOrDefault(record =>
        record.Variants.Any(variant => variant.Layout != null && string.Equals(variant.Layout.layoutID, layoutId, StringComparison.OrdinalIgnoreCase)));

    public CustomCourseRecord FindByCourseId(CourseLayout.CourseID courseId) => FindByRuntimeId((int)courseId);

    /// A round on a vanilla course means no custom variant is in play; drop the previous round's
    /// selection so metadata reads fall back to the base definitions.
    public void ClearActiveVariants()
    {
        foreach (var record in _records)
            record.ClearActiveVariant();
    }

    public Il2CppSystem.Collections.Generic.List<CourseLayout> CreateLayoutList(CustomCourseRecord record)
    {
        var result = new Il2CppSystem.Collections.Generic.List<CourseLayout>();
        // The default layout leads so the game opens the course on the layout its personal bests,
        // autostart and cards already name; the other variants follow in course-file order.
        if (record.DefaultVariant?.Layout != null)
            result.Add(record.DefaultVariant.Layout);
        foreach (var variant in record.Variants)
            if (!ReferenceEquals(variant, record.DefaultVariant) && variant.Layout != null)
                result.Add(variant.Layout);
        return result;
    }

    private static Il2CppReferenceArray<CourseManager.PinVariantListEntry> BuildHoleVariants(IReadOnlyList<HoleDefinition> holes)
    {
        var entries = new Il2CppReferenceArray<CourseManager.PinVariantListEntry>(holes.Count);
        for (var i = 0; i < holes.Count; i++)
        {
            var hole = holes[i];
            var entry = new CourseManager.PinVariantListEntry
            {
                name = $"Hole {i + 1}",
                par = hole.Par,
                holeLength = hole.LengthMeters,
                pinVariant = ParseVariant(hole.PinVariant),
                teeVariant = ParseVariant(hole.TeeVariant)
            };
            entries[i] = entry;
        }
        return entries;
    }

    internal static BasketBehaviour.PinVariant ParseVariant(string name) =>
        Enum.TryParse(name, true, out BasketBehaviour.PinVariant variant) ? variant : BasketBehaviour.PinVariant.Default;

    private static bool ContainsReference(Il2CppSystem.Collections.Generic.List<CourseLayout> list, CourseLayout value)
    {
        for (var i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], value))
                return true;
        return false;
    }

    private static int MakeRuntimeId(string id)
    {
        uint hash = 2166136261;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(id.ToLowerInvariant()))
        {
            hash ^= b;
            hash *= 16777619;
        }
        return 10000 + (int)(hash % 1000000);
    }
}

internal sealed class CustomCourseRecord
{
    /// The definition as written in the course JSON: base holes and course-level settings.
    public CourseDefinition BaseDefinition { get; }

    /// The definition of the layout the current round plays, or the base definition between rounds.
    /// Every placement, card and personal-best read goes through this, so a round on the Red layout
    /// reads the Red tees without any call site knowing about layouts.
    public CourseDefinition Definition => ActiveVariant?.Definition ?? BaseDefinition;

    public IReadOnlyList<int> LayoutTargetLengths { get; }
    public int RuntimeId { get; }
    public List<CourseLayoutVariant> Variants { get; } = new();
    public CourseLayoutVariant DefaultVariant { get; internal set; }

    /// The layout of the default variant: what registration, cards, autostart and the game's own
    /// layout lookups resolve to when no specific variant is in play.
    public CourseLayout Layout => DefaultVariant?.Layout;

    public CourseLayoutVariant ActiveVariant { get; private set; }
    public Texture2D CourseCardTexture { get; set; }
    public Sprite CourseCardSprite { get; set; }
    public bool BaseCourseWarningLogged { get; set; }

    public CustomCourseRecord(CourseDefinition definition, int runtimeId)
    {
        BaseDefinition = definition;
        LayoutTargetLengths = Array.AsReadOnly(definition.Holes.Select(hole => hole.LengthMeters).ToArray());
        RuntimeId = runtimeId;
    }

    /// Points the round's definition reads at the variant whose CourseLayout the round is playing.
    public void SetActiveVariant(CourseLayout layout)
    {
        var variant = FindVariant(layout);
        if (variant != null)
            ActiveVariant = variant;
    }

    public void ClearActiveVariant() => ActiveVariant = null;

    public CourseLayoutVariant FindVariant(CourseLayout layout)
    {
        if (layout == null)
            return null;
        return Variants.FirstOrDefault(variant => ReferenceEquals(variant.Layout, layout))
            ?? Variants.FirstOrDefault(variant => variant.Layout != null &&
                string.Equals(variant.Layout.layoutID, layout.layoutID, StringComparison.OrdinalIgnoreCase));
    }

    public CourseLayoutVariant FindVariantByLayoutId(string layoutId) => Variants.FirstOrDefault(variant =>
        variant.Layout != null && string.Equals(variant.Layout.layoutID, layoutId, StringComparison.OrdinalIgnoreCase));
}

/// One selectable layout of a custom course: its own runtime CourseLayout, its effective holes,
/// and the game-facing layout id it is registered under.
internal sealed class CourseLayoutVariant
{
    public string LayoutId { get; init; }
    public string Name { get; init; }
    // The id the course JSON gave this layout (null for single-layout courses); autostart
    // needles may name it even when the default variant's display name is not the layout name.
    public string SourceLayoutId { get; init; }
    public CourseDefinition Definition { get; init; }
    public CourseLayout Layout { get; set; }
}
