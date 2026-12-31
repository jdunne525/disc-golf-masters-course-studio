using System.Collections.Generic;
using Dgm;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.UI;

namespace DgmCustomCourses;

internal sealed partial class CourseRegistry
{
    public void SetActiveCourseSelectionView(CourseSelectionViewController view)
    {
        if (view != null)
            _activeCourseSelectionView = view;
    }

    // The updated game no longer gives us CourseSelectionViewController.Awake to hook, so the solo
    // controller's own Start/BindView postfixes call this and the view is found by reflection.
    public void TrySetUpSelectionFromSoloController()
    {
        try
        {
            var view = FindCourseSelectionView();
            if (view == null)
            {
                _log.LogWarning("Selector injection: no CourseSelectionViewController instance is loaded yet.");
                return;
            }

            SetUpCourseSelection(view);
            _log.LogInfo($"Selector injection: SetUpCourseSelection handed the live view ({view.Pointer}).");
        }
        catch (Exception ex)
        {
            _log.LogWarning($"Could not inject custom courses from the solo controller: {ex.Message}");
        }
    }

    private static CourseSelectionViewController FindCourseSelectionView()
    {
        // The interop API takes an Il2CppSystem.Type, so ask the loaded interop for it directly.
        var viewType = Il2CppSystem.Type.GetType("Dgm.CourseSelectionViewController");
        if (viewType == null)
            return null;

        foreach (var found in UnityEngine.Object.FindObjectsOfTypeAll(viewType))
            if (found is CourseSelectionViewController controller)
                return controller;

        return null;
    }

    public void SetUpCourseSelection(CourseSelectionViewController view)
    {
        if (view == null)
            return;

        // SetupCourseEntry is a silent no-op until the course grid is bound, and BindView binds it
        // after OnEnable. Injecting before that would mark the entries as added without drawing them.
        if (view.coursesGrid == null)
        {
            _log.LogInfo("Selector injection deferred: the course grid is not bound yet.");
            return;
        }

        _activeCourseSelectionView = view;
        if (_selectorBuilding || _pendingCourseSelectionView == view || !NeedsCourseEntries(view))
            return;

        _pendingCourseSelectionView = view;
        _scrollResetView = view;
        _selectionLoadGate.Begin(Time.frameCount, Time.unscaledTime);
        CourseLoadingOverlay.BeginSelector();
        if (!CourseLoadingDriver.Available)
            PreparePendingCourseSelection();
    }

    // The cards this plugin pushed into the selector grid, tagged by name so a rebind can tell
    // them apart from the game's own cards and purge its stale copies before adding fresh ones.
    internal const string CustomEntryTag = "dgm-custom:";

    // The key added entries are tracked under. It only stops a double add within one pass: the
    // game rebinds the selector view on every re-entry and can keep the same grid element alive,
    // so what actually keeps a re-entry from stacking a second copy of every course is the purge
    // of the tagged stale cards that runs before every add pass.
    private static string GridEntryKey(CourseSelectionViewController view)
    {
        return view == null ? "" : view.Pointer.ToString();
    }

    private bool NeedsCourseEntries(CourseSelectionViewController view)
    {
        var entryKey = GridEntryKey(view);
        return _records.Any(record =>
            (record.Layout == null && !record.BaseCourseWarningLogged) ||
            (record.Layout != null && !_addedCourseEntries.Contains($"{entryKey}:custom_{record.Definition.Id.ToLowerInvariant()}")));
    }

    public void TickCourseSelectionLoading()
    {
        if (_pendingCourseSelectionView != null && _selectionLoadGate.ReadyToPrepare(Time.frameCount))
            PreparePendingCourseSelection();

        if (CourseLoadingOverlay.SelectorLoading && _selectionLoadGate.TimedOut(Time.unscaledTime))
        {
            // Releasing the selector means letting the player use it, not dropping the courses: the
            // entries this run has layouts for are added on the way out, so a list whose layout never
            // settles to a stable height still ends up showing the imported courses.
            _log.LogWarning("Course list loading timed out while waiting for its layout; adding what is registered and releasing the selector.");
            PreparePendingCourseSelection();
            FinishCourseSelectionLoading();
        }
    }

    private void PreparePendingCourseSelection()
    {
        var view = _pendingCourseSelectionView;
        _pendingCourseSelectionView = null;
        if (view == null)
        {
            FinishCourseSelectionLoading();
            return;
        }

        _selectorBuilding = true;
        try
        {
            EnsureLayoutsRegistered();
            AppendRegisteredCourseEntries(view);
            if (_layoutRefreshFrames <= 0 || !CourseLoadingDriver.Available)
                FinishCourseSelectionLoading();
        }
        catch (Exception ex)
        {
            _log.LogWarning($"Could not prepare custom course entries: {ex}");
            FinishCourseSelectionLoading();
        }
        finally { _selectorBuilding = false; }
    }

    private void FinishCourseSelectionLoading()
    {
        _pendingCourseSelectionView = null;
        _layoutRefreshFrames = 0;
        _selectionLoadGate.End();
        CourseLoadingOverlay.EndSelector();
    }

    public void CancelCourseSelectionLoading() => FinishCourseSelectionLoading();

    public void AppendCourseEntries(CourseSelectionViewController view)
    {
        if (view == null)
            return;

        SetUpCourseSelection(view);
    }

    private readonly System.Collections.Generic.Dictionary<System.IntPtr, int> _lastGoodChildCount = new();

    // The grid's built-in child count, recorded on the first add pass for a view, before any
    // custom card has landed. Custom cards (ours pushed, or the game's own copies drawn from
    // SoloConfiguration.courses) are appended after the built-in block, so on a re-entry every
    // child beyond this count is a stale copy of a custom course, whatever name or tag the
    // async SetupCourseEntry left on it. Purging by position catches the cards the tag/name
    // purge misses when SetupCourseEntry lands a frame later.
    private readonly System.Collections.Generic.Dictionary<System.IntPtr, int> _builtInChildCountByView = new();



    private SoloModeViewController _soloController;
    private bool _autoStarted;

    public void NoteSoloController(SoloModeViewController controller)
    {
        if (controller != null)
            _soloController = controller;
    }

    // Counting Tab presses proved unreliable (dropped presses land on the wrong card), so the gate
    // file puts focus on the Thunder Hollow card directly: the vanilla cards fill slots 0-3 and our
    // courses follow, Thunder first. One Enter then opens the course page and the solo controller
    // binding starts the round.
    public void FocusThunderCard(CourseSelectionViewController view)
    {
        if (!AutoStartGatePresent())
            return;

        var grid = view.coursesGrid;
        if (grid == null || grid.childCount <= 4)
            return;

        // Find our card by name rather than by index: the vanilla block can carry a daily card or
        // reorder, and an index guess opened Maple Hill instead of the course under verification.
        UnityEngine.UIElements.VisualElement card = null;
        for (var i = 0; i < grid.childCount; i++)
        {
            var child = grid.children[i];
            if (child == null || child.name == null)
                continue;

            if (child.name.IndexOf("thunder", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                card = child;
                _log.LogInfo($"Autostart gate: focus placed on the Thunder Hollow card at grid index {i}.");
                break;
            }
        }

        if (card == null)
        {
            // Our courses are appended after the vanilla block, Thunder first among them.
            var fallbackIndex = grid.childCount - 8;
            if (fallbackIndex < 0)
                return;

            card = grid.children[fallbackIndex];
            _log.LogInfo($"Autostart gate: no Thunder-named card; focusing grid index {fallbackIndex}.");
        }

        if (card == null)
            return;

        card.Focus();
    }

    private static bool AutoStartGatePresent() =>
        System.IO.File.Exists(System.IO.Path.Combine(BepInEx.Paths.PluginPath, "CustomCourseLoader", "autostart-thunder.txt"));

    // Whatever the selector asks to play, the gate makes it Thunder Hollow: the swap sits on the
    // game's own start call, so a wrong card, a wrong layout or the daily challenge all resolve to
    // the course under verification without any focus or Tab counting involved.
    public void SwapLayoutToThunderIfGated(ref CourseLayout layout)
    {
        if (!AutoStartGatePresent())
            return;

        foreach (var record in _records)
        {
            if (!string.Equals(record.Definition.Id, "thunder-hollow", StringComparison.OrdinalIgnoreCase) || record.Layout == null)
                continue;

            if (!ReferenceEquals(layout, record.Layout))
            {
                layout = record.Layout;
                _log.LogInfo("Autostart gate: swapped the requested layout to Thunder Hollow.");
            }

            return;
        }
    }

    // Keyboard driving of the course grid proved flaky (dropped Tab presses land on the wrong
    // card), so a gate file lets the loader start the round itself once the selector is live.
    public void TryAutoStartThunder()
    {
        if (_autoStarted)
            return;

        if (_soloController == null)
        {
            _log.LogWarning("Autostart gate: no solo mode controller has bound yet.");
            return;
        }

        if (!AutoStartGatePresent())
        {
            _log.LogWarning("Autostart gate file is missing.");
            return;
        }

        foreach (var record in _records)
        {
            if (!string.Equals(record.Definition.Id, "thunder-hollow", StringComparison.OrdinalIgnoreCase) || record.Layout == null)
                continue;

            _autoStarted = true;
            _soloController.StartPlayingNewRound(record.Layout);
            _log.LogInfo("Autostart gate: starting a Thunder Hollow round from the selector.");
            return;
        }
    }

    // The Thunder gate is for one course under verification; this gate names any registered course
    // in a file the loader reads once, so an acceptance pass can play the course it is checking
    // without a hand on the keyboard: whatever card, layout or daily challenge the game starts,
    // the swap on its own start call resolves to the gated course, and once the selector binds the
    // loader starts the round itself. First line of autostart.txt: a course id or course name.
    private CustomCourseRecord _autostartRecord;
    private CourseLayoutVariant _autostartVariant;
    private bool _autostartResolved;
    private bool _autostartStarted;

    private CustomCourseRecord ResolveAutostartRecord()
    {
        if (_autostartResolved)
            return _autostartRecord;

        _autostartResolved = true;
        var gate = System.IO.Path.Combine(BepInEx.Paths.PluginPath, "CustomCourseLoader", "autostart.txt");
        if (!System.IO.File.Exists(gate))
            return null;

        string needle;
        try
        {
            needle = (System.IO.File.ReadAllText(gate) ?? "").Split('\n')[0].Trim();
        }
        catch (Exception ex)
        {
            _log.LogWarning($"Autostart gate '{gate}' could not be read ({ex.Message}); no course will be autostarted.");
            return null;
        }

        if (needle.Length == 0)
        {
            _log.LogWarning($"Autostart gate '{gate}' is empty; no course will be autostarted.");
            return null;
        }

        // A round can start before the game has handed over its layout list: an auto-run goes
        // straight to a round without building the course selector, and registration only happens
        // when that list arrives. Read the list here so a consult that lands a frame early does not
        // cache a negative for the whole session and leave the swap silently unused.
        EnsureLayoutsRegistered();

        // The needle may name one layout of a multi-layout course: 'course-id#layout-id' or
        // 'course-id:layout-id', with the layout given by its id or display name. Without a
        // separator the course's default layout plays, as before.
        var separator = needle.IndexOfAny(new[] { '#', ':' });
        var courseNeedle = separator < 0 ? needle : needle.Substring(0, separator);
        var layoutNeedle = separator < 0 ? "" : needle.Substring(separator + 1).Trim();

        foreach (var record in _records)
        {
            if (record.Layout == null)
                continue;

            if (string.Equals(record.Definition.Id, courseNeedle, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(record.Definition.Name, courseNeedle, StringComparison.OrdinalIgnoreCase))
            {
                _autostartRecord = record;
                if (layoutNeedle.Length > 0)
                {
                    var variant = record.Variants.FirstOrDefault(v =>
                        v.Layout != null && (string.Equals(v.SourceLayoutId, layoutNeedle, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(v.Name, layoutNeedle, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(v.Layout.layoutID, $"custom_{record.Definition.Id.ToLowerInvariant()}__{layoutNeedle.ToLowerInvariant()}", StringComparison.OrdinalIgnoreCase)));
                    if (variant != null)
                    {
                        _autostartVariant = variant;
                        _log.LogInfo($"Autostart gate: '{gate}' names '{record.Definition.Name}' layout '{variant.Name}' ({variant.LayoutId}).");
                    }
                    else
                    {
                        _log.LogWarning($"Autostart gate '{gate}' names layout '{layoutNeedle}', which '{record.Definition.Name}' does not have; using its default layout.");
                    }
                }
                else
                    _log.LogInfo($"Autostart gate: '{gate}' names '{record.Definition.Name}' ({record.Definition.Id}).");
                return record;
            }
        }

        _log.LogWarning($"Autostart gate '{gate}' names '{needle}', which no registered course matches.");
        return null;
    }

    public void SwapLayoutToGatedCourseIfAny(ref CourseLayout layout)
    {
        var record = ResolveAutostartRecord();
        if (record == null)
            return;

        var gated = _autostartVariant?.Layout ?? record.Layout;
        if (ReferenceEquals(layout, gated))
            return;

        layout = gated;
        _log.LogInfo($"Autostart gate: swapped the requested layout to '{record.Definition.Name}' ({_autostartVariant?.Name ?? "default"}).");
    }

    public void TryAutoStartGatedCourse()
    {
        if (_autostartStarted)
            return;

        var record = ResolveAutostartRecord();
        if (record == null)
            return;

        if (_soloController == null)
        {
            _log.LogWarning("Autostart gate: no solo mode controller has bound yet.");
            return;
        }

        _autostartStarted = true;
        var gated = _autostartVariant?.Layout ?? record.Layout;
        _soloController.StartPlayingNewRound(gated);
        _log.LogInfo($"Autostart gate: starting a '{record.Definition.Name}' ({_autostartVariant?.Name ?? "default"}) round from the selector.");
    }

    // The game binds the selector twice: our cards land in the grid on the first pass, and the
    // second pass rebuilds the grid from the game's own data, wiping them. Re-add only when the
    // child count shows that wipe, so a grid we already filled is left alone.
    public void RefreshCourseEntries(CourseSelectionViewController view)
    {
        if (view == null || view.coursesGrid == null)
            return;

        var key = view.Pointer;
        var children = view.coursesGrid.childCount;
        if (!_lastGoodChildCount.TryGetValue(key, out var last))
        {
            // First observation: the grid already holds whatever this pass added.
            _lastGoodChildCount[key] = children;
            return;
        }

        if (children == last)
            return;

        foreach (var entry in _addedCourseEntries.Where(e => e.StartsWith(GridEntryKey(view) + ":")).ToList())
            _addedCourseEntries.Remove(entry);

        SetUpCourseSelection(view);
        _lastGoodChildCount[key] = view.coursesGrid.childCount;
    }

    // The selector builds its cards from the game's own course list at bind time, so our courses
    // have to be in SoloConfiguration.courses before the page opens, not pushed into the grid
    // afterwards. Registering into the list up front makes the game draw them itself.
    public void RegisterCoursesIntoSoloConfiguration()
    {
        try
        {
            var cfgType = Il2CppSystem.Type.GetType("Dgm.SoloConfiguration");
            if (cfgType == null)
            {
                _log.LogWarning("SoloConfiguration registration: the interop type is missing.");
                return;
            }

            int instances = 0;
            foreach (var found in UnityEngine.Object.FindObjectsOfTypeAll(cfgType))
            {
                instances++;
                if (!(found is SoloConfiguration cfg) || cfg.courses == null)
                {
                    _log.LogWarning($"SoloConfiguration registration: instance {instances} has no course list.");
                    continue;
                }

                _log.LogInfo($"SoloConfiguration registration: instance {instances} holds {cfg.courses.Count} course(s).");

                foreach (var record in _records)
                {
                    if (record.Layout == null) continue;

                    var courseId = $"custom_{record.Definition.Id.ToLowerInvariant()}";
                    var present = false;
                    foreach (var course in cfg.courses)
                        if (course != null && string.Equals(course.courseId, courseId, StringComparison.OrdinalIgnoreCase))
                        {
                            present = true;
                            break;
                        }

                    if (present) continue;
                    cfg.courses.Add(CreateSoloCourse(record, courseId));
                    _log.LogInfo($"Added '{record.Definition.Name}' to SoloConfiguration.courses.");
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning($"Could not add custom courses to SoloConfiguration.courses: {ex.Message}");
        }
    }

    private void AppendRegisteredCourseEntries(CourseSelectionViewController view)
    {
        if (view == null)
            return;

        var grid = view.coursesGrid;
        var entryKeyPrefix = GridEntryKey(view);
        // Record the built-in block before any custom card lands, once per view. A grid whose
        // count has shrunk below the recorded count was rebuilt fresh, so re-record it.
        if (grid != null && (!_builtInChildCountByView.TryGetValue(view.Pointer, out var builtInCount) || grid.childCount < builtInCount))
            _builtInChildCountByView[view.Pointer] = grid.childCount;
        PurgeStaleCustomEntries(view, grid);
        PurgeTrailingCustomEntries(view, grid);
        if (grid != null)
        {
            // Names of what the grid holds when we add, so a duplicate report can be told apart
            // from a missing one without guessing.
            var held = new System.Text.StringBuilder();
            int heldCount = grid.childCount;
            for (int i = 0; i < heldCount; i++)
            {
                held.Append(grid[i].name ?? "?");
                held.Append('|');
            }
            _log.LogInfo($"Selector grid before adding custom cards ({heldCount}): {held}");
        }

        var addedAny = false;
        foreach (var record in OrderedRecords())
        {
            if (record.Layout == null)
                continue;

            var courseId = $"custom_{record.Definition.Id.ToLowerInvariant()}";
            var entryKey = $"{entryKeyPrefix}:{courseId}";
            if (!_addedCourseEntries.Add(entryKey))
                continue;

            try
            {
                var childCountBefore = grid == null ? -1 : grid.childCount;
                view.SetupCourseEntry(CreateSoloCourse(record, courseId));
                if (grid != null && grid.childCount > childCountBefore && childCountBefore >= 0)
                {
                    // Tag the card this pass pushed, so the next rebind purges it instead of
                    // stacking a second copy of the same course on top of it.
                    if (grid.childCount > 0)
                        grid[grid.childCount - 1].name = CustomEntryTag + courseId;
                }
                addedAny = true;
                _log.LogInfo($"Added '{record.Definition.Name}' to the offline course selector.");
            }
            catch (Exception ex)
            {
                _addedCourseEntries.Remove(entryKey);
                _log.LogError($"Could not add '{record.Definition.Name}' to the offline course selector: {ex}");
            }
        }
        if (addedAny)
            RequestCourseSelectionScrollToTop(view);
    }

    // Removes the cards a previous injection pushed into this grid. The game rebinds the selector
    // view on every re-entry and can keep the grid element alive, so without this a re-entry adds
    // a second copy of every course next to the first one - and the stale copies, drawn from a
    // config the game no longer holds, come back without their layout choices.
    private void PurgeStaleCustomEntries(CourseSelectionViewController view, UnityEngine.UIElements.VisualElement grid)
    {
        if (grid == null)
            return;

        // Purge by tag and by course name: the card the game builds for a pushed entry can be
        // named after the course it carries, and a tag missed at push time (the entry can land a
        // frame later) must still be recognisable on the next pass, or a re-entry stacks a second
        // card beside the first.
        var names = new List<string>();
        foreach (var record in _records)
            if (record.Definition != null && !string.IsNullOrEmpty(record.Definition.Name))
                names.Add(record.Definition.Name);
        var stale = new List<UnityEngine.UIElements.VisualElement>();
        int childCount = grid.childCount;
        for (int i = childCount - 1; i >= 0; i--)
        {
            var child = grid[i];
            if (child.name == null) continue;
            if (child.name.StartsWith(CustomEntryTag))
            {
                stale.Add(child);
                continue;
            }
            foreach (var name in names)
                if (string.Equals(child.name.Trim(), name, StringComparison.OrdinalIgnoreCase))
                {
                    stale.Add(child);
                    break;
                }
        }
        if (stale.Count == 0)
            return;

        foreach (var child in stale)
        {
            try { child.RemoveFromHierarchy(); }
            catch (Exception ex) { _log.LogWarning($"Could not remove a stale custom course card from the selector grid: {ex.Message}"); }
        }

        var prefix = GridEntryKey(view) + ":";
        foreach (var entry in _addedCourseEntries.Where(e => e.StartsWith(prefix)).ToList())
            _addedCourseEntries.Remove(entry);

        _log.LogInfo($"Purged {stale.Count} stale custom course card(s) from the selector grid before re-adding.");
    }

    // Removes every grid child past the built-in block recorded on the first add pass. The
    // tag/name purge above misses cards whose SetupCourseEntry landed after the tag attempt
    // (child names stay empty), and RefreshCourseEntries clears the added-entry guard when the
    // count changes, so a re-entry after exiting a course would otherwise push a second copy
    // of every custom course next to the first. Trailing children are custom copies in either
    // source: our pushed cards append at the end, and the game's own copies from
    // SoloConfiguration.courses append after the built-in block too. Removing them and
    // re-adding leaves exactly one copy per course.
    private void PurgeTrailingCustomEntries(CourseSelectionViewController view, UnityEngine.UIElements.VisualElement grid)
    {
        if (grid == null || view == null)
            return;
        if (!_builtInChildCountByView.TryGetValue(view.Pointer, out var builtInCount))
            return;
        if (grid.childCount <= builtInCount)
            return;

        // At most one card per registered course can be a stale copy, and our cards land last,
        // so remove at most that many trailing children: a card another mod appended earlier
        // in the trailing block (the Driving Range card) is left alone.
        int customCount = _records.Count(record => record.Layout != null);
        if (customCount == 0)
            return;

        int removed = 0;
        for (int i = grid.childCount - 1; i >= builtInCount && removed < customCount; i--)
        {
            try { grid[i].RemoveFromHierarchy(); removed++; }
            catch (Exception ex) { _log.LogWarning($"Could not remove a trailing custom course card from the selector grid: {ex.Message}"); }
        }
        if (removed == 0)
            return;

        var prefix = GridEntryKey(view) + ":";
        foreach (var entry in _addedCourseEntries.Where(e => e.StartsWith(prefix)).ToList())
            _addedCourseEntries.Remove(entry);
        _log.LogInfo($"Purged {removed} trailing custom course card(s) past the {builtInCount} built-in card(s) before re-adding.");
    }

    public void RequestCourseSelectionScrollToTop(CourseSelectionViewController view)
    {
        if (view == null)
            return;

        _scrollResetView = view;
        _layoutRefreshFrames = 24;
        _nextLayoutRefresh = 0f;
        _scrollUserInteracted = false;
        _selectionLoadGate.ResetLayout();
    }

    public void ResetCourseEntryScrollImmediately(CourseSelectionViewController view)
    {
        // courseEntryRoot no longer exists in the updated game's interop; the ScrollRect content
        // stands in for the entry root throughout this file.
        if (view == null)
            return;

        RequestCourseSelectionScrollToTop(view);
    }

    public void ResetCourseSelectionScrollIfPending(ScrollRect scroll)
    {
        if (scroll == null || _scrollResetView == null || _layoutRefreshFrames <= 0 ||
            !scroll.vertical || scroll.content == null)
            return;

        if (!IsCourseEntryScroll(scroll, out var scrollContent))
            return;

        if (Time.unscaledTime < _nextLayoutRefresh)
            return;
        _nextLayoutRefresh = Time.unscaledTime + 0.25f;
        _layoutRefreshFrames--;
        var operation = "get course-root RectTransform";
        try
        {
            var root = scroll.content;
            if (root == null)
                return;
            operation = "force canvas update";
            Canvas.ForceUpdateCanvases();
            operation = "rebuild course-root layout";
            LayoutRebuilder.ForceRebuildLayoutImmediate(root);
            if (root != scroll.content)
            {
                operation = "rebuild ScrollRect content layout";
                LayoutRebuilder.ForceRebuildLayoutImmediate(scroll.content);
            }
            operation = "read preferred layout height";
            var preferred = LayoutUtility.GetPreferredHeight(root);
            var viewportHeight = scroll.viewport == null ? 0f : scroll.viewport.rect.height;
            // CalculateRelativeRectTransformBounds is not supported by the
            // installed IL2CPP unstripping layer. The rebuilt layout's
            // preferred height and root rect cover the selector content.
            var rootHeight = root.rect.height;
            operation = "calculate required content height";
            var required = Mathf.Max(viewportHeight, Mathf.Max(preferred, rootHeight));
            var previousHeight = scroll.content.rect.height;
            if (float.IsFinite(required) && required > previousHeight + 1f && required < 30000f)
            {
                operation = "resize ScrollRect content";
                scroll.content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, required);
            }
            if (!_scrollUserInteracted)
            {
                operation = "stop ScrollRect movement";
                scroll.StopMovement();
                operation = "reset ScrollRect position";
                scroll.verticalNormalizedPosition = 1f;
            }
            var layoutStable = _selectionLoadGate.ObserveLayout(required, previousHeight);
            if (!_loggedScrollReset)
            {
                _loggedScrollReset = true;
                _log.LogInfo($"Course list layout: viewport={viewportHeight:F1}, content={previousHeight:F1}, preferred={preferred:F1}, root={rootHeight:F1}, required={required:F1}.");
            }
            if (layoutStable || _layoutRefreshFrames <= 0)
                FinishCourseSelectionLoading();
        }
        catch (Exception ex)
        {
            _layoutRefreshFrames = 0;
            _log.LogWarning($"Could not refresh course list layout during '{operation}': {ex}");
            FinishCourseSelectionLoading();
        }
    }

    public void ReleaseCourseSelectionScrollPin(ScrollRect scroll)
    {
        if (scroll == null || !IsCourseEntryScroll(scroll, out _))
            return;

        _scrollUserInteracted = true;
        _layoutRefreshFrames = 0;
    }

    public bool IsCourseSelectionScrollBlocked(ScrollRect scroll) =>
        CourseLoadingOverlay.SelectorInteractionBlocked && IsCourseEntryScroll(scroll, out _);

    private bool IsCourseEntryScroll(ScrollRect scroll, out Transform content)
    {
        content = null;
        if (scroll == null || scroll.content == null)
            return false;

        content = scroll.content;
        var courseContent = scroll.content;
        return content == courseContent || content.IsChildOf(courseContent) || courseContent.IsChildOf(content);
    }

    // Thunder Hollow leads the custom list: it is the course under active verification, and a
    // stable first position keeps keyboard-driven checks deterministic.
    private IEnumerable<CustomCourseRecord> OrderedRecords() =>
        _records
            .OrderBy(r => string.Equals(r.Definition.Id, "thunder-hollow", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(r => r.Definition.Id);

    private static SoloConfiguration.SoloCourse CreateSoloCourse(CustomCourseRecord record, string courseId)
    {
        var soloCourse = new SoloConfiguration.SoloCourse
        {
            courseId = courseId,
            name = record.Definition.Name,
            description = record.Definition.Description,
            previewImage = record.CourseCardSprite ?? CoursePreviewImages.GetCoursePreview(record.Layout),
            courseLogoImage = record.Layout.GetCourseLogo()
        };

        // One SoloLayout per course layout: the game's own course card offers the list, so a
        // multi-layout course reads as one course with Red/White/Blue choices instead of three
        // separate cards. The default layout leads, matching CreateLayoutList.
        var variants = new List<CourseLayoutVariant>();
        if (record.DefaultVariant != null)
            variants.Add(record.DefaultVariant);
        variants.AddRange(record.Variants.Where(v => !ReferenceEquals(v, record.DefaultVariant)));
        var soloLayouts = new Il2CppReferenceArray<SoloConfiguration.SoloLayout>(variants.Count);
        for (var i = 0; i < variants.Count; i++)
        {
            soloLayouts[i] = new SoloConfiguration.SoloLayout
            {
                layout = variants[i].Layout,
                challengeScore = 0,
                reward = 0
            };
        }
        soloCourse.layouts = soloLayouts;
        return soloCourse;
    }

}
