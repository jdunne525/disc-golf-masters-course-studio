using Dgm;
using HarmonyLib;
using UnityEngine.EventSystems;
using UnityEngine;
using UnityEngine.UI;

namespace DgmCustomCourses;

// Discover the selector through its Unity lifecycle, avoiding SoloConfiguration.GetCourses,
// whose IL2CPP wrapper crashes even when its postfix only queues work.
[HarmonyPatch(typeof(CourseSelectionViewController), "Awake")]
internal static class CourseSelectionViewAwakePatch
{
    private static bool _loggedAwakeHook;

    private static void Postfix(CourseSelectionViewController __instance)
    {
        if (__instance == null)
            return;

        if (!_loggedAwakeHook)
        {
            _loggedAwakeHook = true;
            Plugin.LogSource.LogInfo("Offline course selector Awake hook ran; preparing custom course entries.");
        }
        Plugin.Registry.SetUpCourseSelection(__instance);
    }
}

[HarmonyPatch(typeof(CourseSelectionViewController), "SetupCourseEntry")]
internal static class CourseEntryViewPatch
{
    private static bool _loggedEntryHook;

    private static void Postfix(CourseSelectionViewController __instance, SoloConfiguration.SoloCourse course)
    {
        if (course == null)
            return;

        var courseId = course.courseId;
        if (!string.IsNullOrEmpty(courseId) && courseId.StartsWith("custom_", StringComparison.OrdinalIgnoreCase))
            return;

        if (!_loggedEntryHook)
        {
            _loggedEntryHook = true;
            Plugin.LogSource.LogInfo("Offline course card hook ran; appending custom courses after a built-in card.");
        }

        Plugin.Registry.SetActiveCourseSelectionView(__instance);
        Plugin.Registry.AppendCourseEntries(__instance);
    }
}

// The 2026-12-16 update left CourseSelectionViewController.Awake undefined in the regenerated
// interop, so the selector can no longer be discovered through its own lifecycle. The solo mode
// controller does start on this page, so inject the custom courses when it does and find the
// selection view by reflection at that point.
[HarmonyPatch(typeof(SoloModeViewController), "Start")]
internal static class SoloControllerStartPatch
{
    private static void Postfix(SoloModeViewController __instance)
    {
        Plugin.LogSource.LogInfo("Selector injection hook: SoloModeViewController.Start fired.");
        Plugin.Registry.TrySetUpSelectionFromSoloController();
    }
}

[HarmonyPatch(typeof(SoloModeViewController), "Awake")]
internal static class SoloControllerAwakePatch
{
    private static void Postfix(SoloModeViewController __instance)
    {
        Plugin.LogSource.LogInfo("Selector injection hook: SoloModeViewController.Awake fired.");
        Plugin.Registry.TrySetUpSelectionFromSoloController();
    }
}

[HarmonyPatch(typeof(CourseSelectionViewController), "BindView")]
internal static class CourseSelectionBindViewPatch
{
    private static void Postfix(CourseSelectionViewController __instance, UnityEngine.UIElements.VisualElement __0)
    {
        Plugin.Registry.SetUpCourseSelection(__instance);
        Plugin.Registry.RefreshCourseEntries(__instance);
        Plugin.Registry.FocusThunderCard(__instance);
        Plugin.LogSource.LogInfo($"Selector grid children after injection: {(__instance.coursesGrid == null ? -1 : __instance.coursesGrid.childCount)}.");
    }
}

[HarmonyPatch(typeof(CourseSelectionViewController), "Start")]
internal static class CourseSelectionStartPatch
{
    private static void Postfix(CourseSelectionViewController __instance)
    {
        Plugin.LogSource.LogInfo("Selector injection hook: CourseSelectionViewController.Start fired.");
        Plugin.Registry.SetUpCourseSelection(__instance);
    }
}

[HarmonyPatch(typeof(CourseSelectionViewController), "OnEnable")]
internal static class CourseSelectionEnablePatch
{
    private static readonly System.Collections.Generic.HashSet<System.IntPtr> _rebuilt = new();

    // Inject before the game's own body builds the course list, so the first build already
    // contains the custom courses; the postfix covers later re-enables.
    private static void Prefix(CourseSelectionViewController __instance)
    {
        Plugin.Registry.RegisterCoursesIntoSoloConfiguration();
        Plugin.Registry.SetUpCourseSelection(__instance);
    }

    private static void Postfix(CourseSelectionViewController __instance)
    {
        Plugin.Registry.SetUpCourseSelection(__instance);
        Plugin.Registry.FocusThunderCard(__instance);

        if (__instance != null && _rebuilt.Add(__instance.Pointer))
        {
            __instance.gameObject.SetActive(false);
            __instance.gameObject.SetActive(true);
        }
    }
}

[HarmonyPatch(typeof(SoloModeViewController), "BindView")]
internal static class SoloControllerBindViewPatch
{
    private static void Postfix(SoloModeViewController __instance, UnityEngine.UIElements.VisualElement __0)
    {
        Plugin.LogSource.LogInfo("Selector injection hook: SoloModeViewController.BindView fired.");
        Plugin.Registry.TrySetUpSelectionFromSoloController();
        Plugin.Registry.NoteSoloController(__instance);
        Plugin.Registry.TryAutoStartThunder();
        Plugin.Registry.TryAutoStartGatedCourse();
    }
}

// The gate swaps the layout on the game's own start call: any card, layout or the daily
// challenge resolves to the course under verification, so no focus order is trusted.
[HarmonyPatch(typeof(SoloModeViewController), "StartPlayingNewRound")]
internal static class StartPlayingNewRoundSwapPatch
{
    private static void Prefix(ref CourseLayout __0)
    {
        Plugin.Registry.SwapLayoutToThunderIfGated(ref __0);
        Plugin.Registry.SwapLayoutToGatedCourseIfAny(ref __0);
    }
}

[HarmonyPatch(typeof(CourseSelectionViewController), "SetupCourseSelection")]
internal static class CourseSelectionViewPatch
{
    private static void Postfix(CourseSelectionViewController __instance)
    {
        if (__instance == null)
            return;

        Plugin.Registry.SetUpCourseSelection(__instance);
    }
}

[HarmonyPatch(typeof(ScrollRect), "LateUpdate")]
internal static class CourseSelectionScrollRectPatch
{
    private static void Postfix(ScrollRect __instance)
    {
        Plugin.Registry.ResetCourseSelectionScrollIfPending(__instance);
    }
}

[HarmonyPatch(typeof(ScrollRect), "OnScroll")]
internal static class CourseSelectionScrollWheelPatch
{
    private static bool Prefix(ScrollRect __instance, PointerEventData __0)
    {
        if (Plugin.Registry.IsCourseSelectionScrollBlocked(__instance)) return false;
        Plugin.Registry.ReleaseCourseSelectionScrollPin(__instance);
        return true;
    }
}

[HarmonyPatch(typeof(ScrollRect), "OnBeginDrag")]
internal static class CourseSelectionScrollDragPatch
{
    private static bool Prefix(ScrollRect __instance, PointerEventData __0)
    {
        if (Plugin.Registry.IsCourseSelectionScrollBlocked(__instance)) return false;
        Plugin.Registry.ReleaseCourseSelectionScrollPin(__instance);
        return true;
    }
}

[HarmonyPatch(typeof(ScrollRect), "OnDrag")]
internal static class CourseSelectionScrollWhileLoadingPatch
{
    private static bool Prefix(ScrollRect __instance) => !Plugin.Registry.IsCourseSelectionScrollBlocked(__instance);
}
