using Dgm;
using HarmonyLib;

namespace DgmCustomCourses;

[HarmonyPatch(typeof(SurfaceMapper), nameof(SurfaceMapper.OnEnable))]
internal static class ImportedHiddenTerrainReactivationPatch
{
    private static void Postfix(SurfaceMapper __instance)
    {
        if (CourseScenePatcher.IsImportedMapActive)
            ImportedTerrainIsolation.SuspendMapper(__instance);
    }
}
[HarmonyPatch(typeof(DiscGroundContact), nameof(DiscGroundContact.FixedUpdate))]
internal static class ImportedGroundModelSourcePatch
{
    private static void Prefix(DiscGroundContact __instance) => ImportedTerrainIsolation.RemoveHiddenGroundModel(__instance);
}
