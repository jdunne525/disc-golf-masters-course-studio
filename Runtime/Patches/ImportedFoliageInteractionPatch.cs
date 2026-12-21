using Dgm;
using HarmonyLib;

namespace DgmCustomCourses;

// Opt-in approximate foliage interactions for imported maps: run ImportedFoliageInteraction
// after each disc physics step so a disc slowed while crossing canopy volumes keeps the same
// foliage-retention factor the game's own FoliageCollider applies when a disc hits real trees.
//
// The game sweeps foliage from DiscCollision.FixedUpdate, but on this IL2CPP build a Harmony
// patch on a MonoBehaviour message can silently never run - Unity's invoker keeps calling the
// original method pointer (measured for other messages in this build family) - so both seams
// are hooked and each one logs its first firing. DiscCollision.SweepFoliage is game code
// calling game code, which runs whenever the disc actually sweeps; a double call inside one
// physics step is deduplicated inside ImportedFoliageInteraction.
[HarmonyPatch]
internal static class ImportedFoliageInteractionPatch
{
    [HarmonyPatch(typeof(DiscCollision), nameof(DiscCollision.FixedUpdate))]
    [HarmonyPostfix]
    private static void FixedUpdatePostfix(DiscCollision __instance)
    {
        ImportedFoliageInteraction.OnSeamFired("DiscCollision.FixedUpdate");
        ImportedFoliageInteraction.OnDiscPhysicsStep(__instance);
    }

    [HarmonyPatch(typeof(DiscCollision), "SweepFoliage")]
    [HarmonyPostfix]
    private static void SweepFoliagePostfix(DiscCollision __instance)
    {
        ImportedFoliageInteraction.OnSeamFired("DiscCollision.SweepFoliage");
        ImportedFoliageInteraction.OnGameFoliageSweep(__instance);
        ImportedFoliageInteraction.OnDiscPhysicsStep(__instance);
    }
}
