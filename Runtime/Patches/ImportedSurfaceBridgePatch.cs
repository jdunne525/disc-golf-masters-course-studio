using Dgm;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace DgmCustomCourses;

// The seams through which an imported map tells the game what its ground is, so the game's own
// surface pipeline runs on it instead of standing down:
//
// 1. Under: the game asks SurfaceMapper.Under for the mapper at a point before its ground
//    effects, surface audio and disc ground contact do anything. On an imported map the answer
//    is null (every base mapper is suspended), so nothing runs: the disc lands with no dust and
//    no grass kick. This patch answers the bridge mapper to the effects, audio and trail
//    callers, and keeps the two dangerous callers shut: the chase camera's ground probe and the
//    disc's ground contact - the solver's door - must never reach the hidden base terrain's
//    heightfield through the bridge (that put discs and players on treetops in an earlier
//    build). The game's friction model runs through that same solver door, which a mod cannot
//    feed a ground shape on this interop (see ImportedSurfaceSupport), so the game's own
//    Surface friction values are applied per physics step instead (ImportedSurfaceFriction).
//
// 2. Sample: the game reads friction, softness and rolling resistance through
//    ISurfaceSource.Sample. The patch answers with the game's own Surface asset for the surface
//    type classified at that point (the course's Studio surface plan), so the game's own
//    friction model applies the game's own numbers per surface.
//
// 3. GetTextureMix: SpawnGroundEffect turns the point's texture mix into a surface index and
//    looks up that index's effect prefab in the mapper's own tables. Favouring the mix toward a
//    texture index the mapper's mapping table resolves to the classified surface type is how the
//    map "tells the game what type of surface this is": the game then selects and plays its own
//    GrassHitEffect / GroundHitEffect / StoneHitEffect prefabs with its own data.
//
// 4. DiscCollision.FixedUpdate: the game's own friction runs through its ground solver, which a
//    mod cannot feed a ground shape on this interop (see ImportedSurfaceSupport), so the game's
//    Surface friction value for the classified surface is applied per physics step here instead
//    (ImportedSurfaceFriction) - the same seam the foliage interaction proved fires every step.
//
// Every patch body is guarded: the bridge must never take a game path down with it.

[HarmonyPatch(typeof(SurfaceMapper), nameof(SurfaceMapper.Under))]
internal static class ImportedSurfaceUnderPatch
{
    private static void Postfix(Vector3 __0, ref SurfaceMapper __result)
    {
        if (!ImportedSurfaceSupport.Ready)
            return;
        try
        {
            var caller = ImmediateCaller();
            if (caller == null)
                return;

            // The chase camera's ground probe must never follow the hidden base terrain.
            if (caller.Contains("PhysicsChaseWorld"))
            {
                __result = null;
                return;
            }

            if (caller.Contains("DiscGroundContact"))
            {
                // The disc's ground contact is the solver's door. The bridge mapper still carries
                // the hidden base terrain, so handing it to the solver would contact the base
                // course's hillside under the imported map - an earlier build that did put the
                // disc, and with it the player, tens of metres in the air over that hillside.
                // There is no ground shape to give this solver on the imported map (see the file
                // header), so the door stays shut and ImportedSurfaceFriction covers the friction.
                __result = null;
                return;
            }

            if (__result == null &&
                (caller.Contains("DiscEffectComponent") || caller.Contains("DiscCollision") ||
                 caller.Contains("AudioDiscComponent") || caller.Contains("DiscDirtTrails")))
            {
                __result = ImportedSurfaceSupport.BridgeMapperForPatch;
            }
        }
        catch
        {
            // A silent pass-through beats a dead surface pipeline.
        }
    }

    // The nearest game frame above this patch. IL2CPP callers surface as synthesized frames whose
    // names carry the declaring type and method (".DMD<Dgm.DiscGroundContact::FixedUpdate>"),
    // which is all the discrimination these seams need.
    private static string ImmediateCaller()
    {
        var trace = new System.Diagnostics.StackTrace(1, false);
        for (var i = 0; i < trace.FrameCount && i < 10; i++)
        {
            var method = trace.GetFrame(i)?.GetMethod();
            if (method == null)
                continue;
            var declaring = method.DeclaringType?.Name ?? "";
            var name = method.Name ?? "";
            if (declaring.StartsWith("DgmCustomCourses") || name.StartsWith("Postfix") || name.Contains("ImportedSurface"))
                continue;
            return declaring + "." + name;
        }
        return null;
    }
}

[HarmonyPatch(typeof(DiscCollision), nameof(DiscCollision.FixedUpdate))]
internal static class ImportedSurfaceFrictionPatch
{
    private static void Postfix(DiscCollision __instance)
    {
        try
        {
            ImportedSurfaceFriction.OnDiscPhysicsStep(__instance);
        }
        catch
        {
            // The disc keeps the game's own physics for this step.
        }
    }
}

[HarmonyPatch(typeof(SurfaceMapper), "Sample")]
internal static class ImportedSurfaceSamplePatch
{
    private static void Postfix(SurfaceMapper __instance, Vector3 __0, ref float __1, ref float __2, ref float __3)
    {
        if (!ImportedSurfaceSupport.Ready || !ImportedSurfaceSupport.IsBridgeMapper(__instance))
            return;
        try
        {
            ImportedSurfaceSupport.SupplySurfaceValues(__0, ref __1, ref __2, ref __3);
        }
        catch
        {
            // The base values stand.
        }
    }
}

[HarmonyPatch(typeof(SurfaceMapper), nameof(SurfaceMapper.GetTextureMix))]
internal static class ImportedSurfaceMixPatch
{
    private static int _logged;

    private static void Postfix(SurfaceMapper __instance, Vector3 __0, ref Il2CppStructArray<float> __result)
    {
        if (!ImportedSurfaceSupport.Ready || !ImportedSurfaceSupport.IsBridgeMapper(__instance))
            return;
        try
        {
            // Only answers points inside the map that carry a designed region; everything else
            // keeps the base course's own mix (the audio fallback patch owns those contacts).
            var type = ImportedSurfaceSupport.Classify(__0);
            if (type == null)
                return;
            var index = ImportedSurfaceSupport.TextureIndexFor(type.Value);
            if (index < 0 || __result == null || index >= __result.Length)
                return;

            for (var i = 0; i < __result.Length; i++)
                __result[i] = 0f;
            __result[index] = 1f;

            if (_logged++ < 4)
                Plugin.LogSource.LogInfo($"Told the game the ground at ({__0.x:F1},{__0.y:F1},{__0.z:F1}) is {type}: texture mix index {index} of {__result.Length}.");
        }
        catch
        {
            // Leave the base mix in place.
        }
    }
}
