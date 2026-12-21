using Dgm;
using HarmonyLib;
using UnityEngine;

namespace DgmCustomCourses;

// TEMP probe (2026-12-21): traces the game's surface/friction/effect pipeline so the imported-map
// friction fix can be built on the paths the game actually runs. Active only while a
// `surface-probe.txt` file exists beside the plugin. Delete before the friction fix ships.
//
// Each patch is a nested class carrying its target on the class, the shape Plugin.cs applies:
// it enumerates types with a class-level [HarmonyPatch] and PatchAll()es them.
internal static class ImportedSurfaceProbe
{
    private static bool? _enabled;
    private static int _logs;
    private static readonly HashSet<string> Seen = new();

    internal static bool Enabled
    {
        get
        {
            if (!_enabled.HasValue)
            {
                try
                {
                    _enabled = File.Exists(Path.Combine(ContentRoots.PluginFolder, "surface-probe.txt"));
                }
                catch
                {
                    _enabled = false;
                }
                if (_enabled.Value)
                    Plugin.LogSource.LogInfo("DIAG surface probe: active (surface-probe.txt present).");
            }
            return _enabled.Value;
        }
    }

    internal static void Log(string message, bool stack = false)
    {
        if (!Enabled || _logs >= 400)
            return;
        _logs++;
        Plugin.LogSource.LogInfo(stack ? message + "\n" + SafeStack() : message);
    }

    private static string SafeStack()
    {
        try
        {
            var trace = new System.Diagnostics.StackTrace(1, false);
            var lines = new List<string>();
            for (var i = 0; i < trace.FrameCount && lines.Count < 8; i++)
            {
                var frame = trace.GetFrame(i);
                var method = frame?.GetMethod();
                if (method == null)
                    continue;
                var name = method.DeclaringType?.Name + "." + method.Name;
                if (name.StartsWith("DgmCustomCourses"))
                    continue;
                lines.Add(name);
            }
            return "    at " + string.Join("\n    at ", lines);
        }
        catch (Exception ex)
        {
            return $"<stack unavailable: {ex.Message}>";
        }
    }

    private static void Once(string key, string message)
    {
        if (Seen.Add(key))
            Log(message, true);
    }

    // ---- helpers shared by the nested patch classes ----

    internal static void DumpSurfaceAssets(string context)
    {
        try
        {
            var active = SurfaceMapper.Active;
            var activeList = AsList<SurfaceMapper>(active);
            Log($"DIAG surfaces ({context}): SurfaceMapper.Active count={activeList?.Count ?? -1}.");
            SurfaceMapper mapper = activeList != null && activeList.Count > 0 ? activeList[0] : null;
            var manager = mapper?.surfaceManager;
            var surfaces = AsList<Surface>(manager?.Surfaces);
            if (surfaces == null)
            {
                Log($"DIAG surfaces ({context}): no surfaceManager.Surfaces on '{mapper?.name}'.");
                return;
            }
            for (var i = 0; i < surfaces.Count; i++)
            {
                var s = surfaces[i];
                Log($"DIAG surfaces ({context}): [{i}] {DescribeSurface(s)} effect={(s != null && s.effectPrefab != null ? s.effectPrefab.name : "<none>")}");
            }
            var mappingList = mapper?.surfaceMappingList;
            if (mappingList != null)
                for (var i = 0; i < mappingList.Length; i++)
                {
                    var map = mappingList[i];
                    Log($"DIAG surfaces ({context}): mapping texIndex={map.terrainTextureIndex} -> {map.surface}");
                }
        }
        catch (Exception ex)
        {
            Log($"DIAG surfaces ({context}) failed: {ex.Message}");
        }
    }

    private static System.Collections.Generic.List<T> AsList<T>(object source)
    {
        var result = new System.Collections.Generic.List<T>();
        if (source == null)
            return null;
        var countProperty = source.GetType().GetProperty("Count");
        var count = countProperty != null ? (int)countProperty.GetValue(source) : -1;
        var indexer = source.GetType().GetProperty("Item");
        for (var i = 0; i < count; i++)
        {
            try
            {
                var item = indexer != null ? indexer.GetValue(source, new object[] { i }) : null;
                result.Add(item is T typed ? typed : default);
            }
            catch
            {
                result.Add(default);
            }
        }
        return result;
    }

    private static float SafeFloat(Func<float> read)
    {
        try
        {
            return read();
        }
        catch
        {
            return float.NaN;
        }
    }

    internal static string RawName(object target, string member)
    {
        try
        {
            if (target == null)
                return "<null>";
            var property = target.GetType().GetProperty(member);
            var value = property?.GetValue(target);
            if (value == null)
                return "<none>";
            var nameProperty = value.GetType().GetProperty("name");
            return nameProperty?.GetValue(value) as string ?? "<unnamed>";
        }
        catch
        {
            return "<unreadable>";
        }
    }

    internal static string DescribeSurface(Surface surface)
    {
        if (surface == null)
            return "<null>";
        try
        {
            return $"'{surface.name}' type={surface.surfaceType} friction={surface.friction:F3} softness={surface.softness:F3} rolling={surface.rollingResistance:F3} effect={(surface.effectPrefab == null ? "<none>" : surface.effectPrefab.name)}";
        }
        catch (Exception ex)
        {
            return $"'{surface.name}' <unreadable: {ex.Message}>";
        }
    }

    // ---- SurfaceMapper ----

    [HarmonyPatch(typeof(SurfaceMapper), "Under")]
    internal static class UnderPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Vector3 __0, SurfaceMapper __result)
        {
            if (!Enabled)
                return;
            Once("under", $"DIAG SurfaceMapper.Under({__0}) -> {(__result == null ? "<null>" : __result.gameObject.name + "/terrain=" + (__result.terrain == null ? "<none>" : __result.terrain.name))}");
            DumpSurfaceAssets("under-first");
        }
    }

    [HarmonyPatch(typeof(SurfaceMapper), "Sample")]
    internal static class SamplePatch
    {
        private static int _sampleLogs;

        [HarmonyPostfix]
        private static void Postfix(SurfaceMapper __instance, Vector3 __0, ref float __1, ref float __2, ref float __3)
        {
            if (_sampleLogs++ % 200 == 0)
                Log($"DIAG SurfaceMapper.Sample on '{__instance?.name}' at ({__0.x:F1},{__0.y:F1},{__0.z:F1}) -> friction={__1:F3}, softness={__2:F3}, rolling={__3:F3} (call {_sampleLogs}).");
        }
    }

    [HarmonyPatch(typeof(SurfaceMapper), "GetTextureMix")]
    internal static class GetTextureMixPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            Once("gettexturemix", "DIAG SurfaceMapper.GetTextureMix called (first).");
        }
    }

    [HarmonyPatch(typeof(SurfaceMapper), "GetMainTexture")]
    internal static class GetMainTexturePatch
    {
        private static int _mainTextureLogs;

        [HarmonyPostfix]
        private static void Postfix(SurfaceMapper __instance, int __result)
        {
            if (_mainTextureLogs++ < 6)
                Log($"DIAG SurfaceMapper.GetMainTexture on '{__instance?.name}' -> index {__result} (call {_mainTextureLogs}).");
        }
    }

    [HarmonyPatch(typeof(SurfaceMapper), "IsOnIce")]
    internal static class IsOnIcePatch
    {
        private static int _iceLogs;

        [HarmonyPostfix]
        private static void Postfix(bool __result)
        {
            if (_iceLogs++ < 4)
                Log($"DIAG SurfaceMapper.IsOnIce -> {__result} (call {_iceLogs}).");
        }
    }

    [HarmonyPatch(typeof(SurfaceMapper), "TryGetSurfaceEffect")]
    internal static class TryGetSurfaceEffectPatch
    {
        [HarmonyPostfix]
        private static void Postfix(int __0, bool __result, ref GameObject __1)
        {
            Once("trygetsurfaceeffect" + __0 + __result, $"DIAG SurfaceMapper.TryGetSurfaceEffect(index={__0}) -> {__result}, prefab={(__result && __1 != null ? __1.name : "<none>")}.");
        }
    }

    [HarmonyPatch(typeof(SurfaceMapper), "GetSurfaceAsset")]
    internal static class GetSurfaceAssetPatch
    {
        [HarmonyPostfix]
        private static void Postfix(int __0, Surface __result)
        {
            Once("getsurfaceasset" + __0, $"DIAG SurfaceMapper.GetSurfaceAsset({__0}) -> {DescribeSurface(__result)}.");
        }
    }

    [HarmonyPatch(typeof(SurfaceMapper), "SetForcedSurface")]
    internal static class SetForcedSurfacePatch
    {
        [HarmonyPrefix]
        private static void Prefix(Surface __0)
        {
            Log("DIAG SurfaceMapper.SetForcedSurface(" + DescribeSurface(__0) + ").", true);
        }
    }

    // ---- SurfaceTypeManager ----

    [HarmonyPatch(typeof(SurfaceTypeManager), "TryGetSurfaceFromTag")]
    internal static class TryGetSurfaceFromTagPatch
    {
        [HarmonyPostfix]
        private static void Postfix(string __0, bool __result, ref Dgm.Surface.SurfaceType __1)
        {
            Once("tag:" + __0, $"DIAG SurfaceTypeManager.TryGetSurfaceFromTag('{__0}') -> {__result}, type={__1}.");
        }
    }

    [HarmonyPatch(typeof(SurfaceTypeManager), "GetSurfaceAsset")]
    internal static class ManagerGetSurfaceAssetPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Dgm.Surface.SurfaceType __0, Surface __result)
        {
            Once("managerasset" + __0, $"DIAG SurfaceTypeManager.GetSurfaceAsset({__0}) -> {DescribeSurface(__result)}.");
        }
    }

    // ---- Effects ----

    [HarmonyPatch(typeof(DiscEffectComponent), "OnDiscCollision")]
    internal static class OnDiscCollisionPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            Once("ondisccollision", "DIAG DiscEffectComponent.OnDiscCollision called (first).");
        }
    }

    [HarmonyPatch(typeof(DiscEffectComponent), "OnGroundHit")]
    internal static class OnGroundHitPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Vector3 __0, float __1, Vector3 __2)
        {
            Log($"DIAG DiscEffectComponent.OnGroundHit at ({__0.x:F1},{__0.y:F1},{__0.z:F1}), speed={__1:F2}.", true);
        }
    }

    [HarmonyPatch(typeof(DiscEffectComponent), "SpawnGroundEffect")]
    internal static class SpawnGroundEffectPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            Log("DIAG DiscEffectComponent.SpawnGroundEffect called.", true);
        }
    }

    // ---- DiscCollision ----

    [HarmonyPatch(typeof(DiscCollision), "OnGroundLanded")]
    internal static class OnGroundLandedPatch
    {
        [HarmonyPostfix]
        private static void Postfix(DiscCollision __instance, GroundTouch __0)
        {
            Log($"DIAG DiscCollision.OnGroundLanded at ({__0.point.x:F1},{__0.point.y:F1},{__0.point.z:F1}), impact={__0.impactSpeed:F2}; collision.surfaceIndex={__instance?.surfaceIndex}, surfaceName='{__instance?.surfaceName}'.", true);
        }
    }

    [HarmonyPatch(typeof(DiscCollision), "OnGroundTouching")]
    internal static class OnGroundTouchingPatch
    {
        private static int _touchLogs;

        [HarmonyPostfix]
        private static void Postfix(Vector3 __0)
        {
            if (_touchLogs++ % 100 == 0)
                Log($"DIAG DiscCollision.OnGroundTouching at ({__0.x:F1},{__0.y:F1},{__0.z:F1}) (call {_touchLogs}).");
        }
    }

    [HarmonyPatch(typeof(DiscCollision), "OnGroundLeft")]
    internal static class OnGroundLeftPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            Once("groundleft", "DIAG DiscCollision.OnGroundLeft called.");
        }
    }

    [HarmonyPatch(typeof(DiscCollision), "OnCollisionEnter")]
    internal static class OnCollisionEnterPatch
    {
        [HarmonyPostfix]
        private static void Postfix(DiscCollision __instance, Collision __0)
        {
            if (!Enabled)
                return;
            var other = __0 == null ? null : __0.collider;
            if (other == null)
                return;
            var rb = __instance != null ? __instance.rb : null;
            Log($"DIAG DiscCollision.OnCollisionEnter with '{other.name}' layer='{LayerMask.LayerToName(other.gameObject.layer)}' tag='{other.tag}' mat='{RawName(other, "material")}'; collision.surfaceIndex={__instance?.surfaceIndex}, surfaceName='{__instance?.surfaceName}'; disc rb kin={rb?.isKinematic}, linDrag={rb?.linearDamping}, angDrag={rb?.angularDamping}, rbMat='{RawName(rb, "material")}'.", true);
        }
    }

    [HarmonyPatch(typeof(DiscCollision), "SweepGrass")]
    internal static class SweepGrassPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            Once("sweepgrass", "DIAG DiscCollision.SweepGrass called.");
        }
    }

    // ---- Ground solver path ----

    [HarmonyPatch(typeof(DiscGroundContact), "BeginThrow")]
    internal static class BeginThrowPatch
    {
        [HarmonyPostfix]
        private static void Postfix(DiscGroundContact __instance)
        {
            Log($"DIAG DiscGroundContact.BeginThrow on '{__instance?.name}': mapper={(__instance?.mapper == null ? "<none>" : __instance.mapper.gameObject.name)}, solver={(__instance?.solver == null ? "<none>" : "<set>")}, onGround={__instance?.onGround}.", true);
        }
    }

    [HarmonyPatch(typeof(DiscGroundContact), "FixedUpdate")]
    internal static class GroundContactFixedUpdatePatch
    {
        private static int _fixedLogs;

        [HarmonyPostfix]
        private static void Postfix(DiscGroundContact __instance)
        {
            if (_fixedLogs++ % 120 == 0 && Enabled)
                Log($"DIAG DiscGroundContact.FixedUpdate: mapper={(__instance?.mapper == null ? "<none>" : __instance.mapper.gameObject.name)}, solver={(__instance?.solver == null ? "<none>" : "<set>")}, onGround={__instance?.onGround}, slip={SafeFloat(() => __instance?.SlipSpeed ?? 0f)}.");
        }
    }

    [HarmonyPatch(typeof(DiscGroundSolver), "Step")]
    internal static class SolverStepPatch
    {
        private static int _solverLogs;

        [HarmonyPostfix]
        private static void Postfix()
        {
            if (_solverLogs++ == 0)
                Log("DIAG DiscGroundSolver.Step called (first) - the game's ground solver runs.", true);
        }
    }

    [HarmonyPatch(typeof(DiscGroundSolver), "PushOut")]
    internal static class SolverPushOutPatch
    {
        [HarmonyPostfix]
        private static void Postfix()
        {
            Once("pushout", "DIAG DiscGroundSolver.PushOut called (first).");
        }
    }

    [HarmonyPatch(typeof(GroundContact), "Friction")]
    internal static class GroundFrictionPatch
    {
        private static int _frictionLogs;

        [HarmonyPostfix]
        private static void Postfix(float __0, float __1, float __2, float __result)
        {
            if (_frictionLogs++ < 10)
                Log($"DIAG GroundContact.Friction({__0:F3},{__1:F3},{__2:F3}) -> {__result:F3}.", true);
        }
    }

    [HarmonyPatch(typeof(SurfaceTerrainEffects), "TryGetEffect")]
    internal static class SurfaceTerrainEffectsPatch
    {
        [HarmonyPostfix]
        private static void Postfix(bool __result, ref GameObject __1)
        {
            Once("terraineffect" + __result, $"DIAG SurfaceTerrainEffects.TryGetEffect -> {__result}, effect={(__result && __1 != null ? __1.name : "<none>")}.");
        }
    }
}
