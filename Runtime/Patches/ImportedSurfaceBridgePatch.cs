using Dgm;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace DgmCustomCourses;

// The seams through which an imported map tells the game what its ground is, so the game's own
// surface pipeline runs on it instead of standing down:
//
// 1. Under: the game asks SurfaceMapper.Under for the mapper at a point before its disc ground
//    contact, ground effects and surface audio do anything. On an imported map the answer is
//    null (every base mapper is suspended), so the flight sim ends in mid-air with no friction
//    and no landing effects. This patch answers the bridge mapper to those callers - and null to
//    the chase camera's ground probe, which must not follow the hidden base terrain.
//
// 2. get_GroundShape: the disc ground solver contacts the world through the mapper's
//    IGroundShape. Left alone it is the hidden base terrain's heightfield - wrong heights for the
//    imported map. The patch hands the solver the map's own ground grid instead, so the game's
//    own contact physics, bounce and rest run on the ground the player sees.
//
// 3. Sample: the solver reads friction, softness and rolling resistance through
//    ISurfaceSource.Sample. The patch answers with the game's own Surface asset for the surface
//    type classified at that point (the course's Studio surface plan), so the game's own
//    friction model applies the game's own numbers per surface.
//
// 4. GetTextureMix: SpawnGroundEffect turns the point's texture mix into a surface index and
//    looks up that index's effect prefab in the mapper's own tables. Favouring the mix toward a
//    texture index the mapper's mapping table resolves to the classified surface type is how the
//    map "tells the game what type of surface this is": the game then selects and plays its own
//    GrassHitEffect / GroundHitEffect / StoneHitEffect prefabs with its own data.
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
                // The disc's ground contact is the solver's door. Handing it the bridge mapper
                // makes the game simulate the disc against the mapper's IGroundShape, so this is
                // only ever done when that shape is the imported map's own ground grid. Answering
                // null (or the mapper) while the shape is still the hidden base terrain's
                // heightfield put the disc - and with it the player - tens of metres in the air
                // over the base course's hillside; keep that door shut unless the shape is ours.
                __result = ImportedSurfaceSupport.GroundShape != null ? ImportedSurfaceSupport.BridgeMapperForPatch : null;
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

[HarmonyPatch(typeof(SurfaceMapper), "get_GroundShape")]
internal static class ImportedSurfaceGroundShapePatch
{
    private static void Postfix(SurfaceMapper __instance, ref IGroundShape __result)
    {
        try
        {
            if (ImportedSurfaceSupport.Ready && ImportedSurfaceSupport.IsBridgeMapper(__instance) &&
                ImportedSurfaceSupport.GroundShape != null)
                __result = ImportedSurfaceSupport.GroundShape;
        }
        catch
        {
            // The base shape stands.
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
