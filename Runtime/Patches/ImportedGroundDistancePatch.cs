using Dgm;
using HarmonyLib;

namespace DgmCustomCourses;

[HarmonyPatch(typeof(SurfaceMapper), nameof(SurfaceMapper.OnEnable))]
internal static class ImportedHiddenTerrainReactivationPatch
{
    private static void Postfix(SurfaceMapper __instance)
    {
        // The surface bridge's mapper stays registered while an imported map is active; the
        // bridge's Under patch keeps the disc's ground solver away from it.
        if (CourseScenePatcher.IsImportedMapActive && !ImportedSurfaceSupport.IsBridgeMapper(__instance))
            ImportedTerrainIsolation.SuspendMapper(__instance);
    }
}
[HarmonyPatch(typeof(DiscGroundContact), nameof(DiscGroundContact.FixedUpdate))]
internal static class ImportedGroundModelSourcePatch
{
    private static void Prefix(DiscGroundContact __instance) => ImportedTerrainIsolation.RemoveHiddenGroundModel(__instance);
}
