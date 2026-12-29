using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Dgm;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DgmCustomCourses;

// What this build answers, said once at load.
//
// BepInEx generates the interop assemblies from the game binary, so the members this game answers
// are a property of the installed build, not of the Unity version its editor used. The plugin asks
// for a handful of optional members through UnityMember, UnityRenderTexture and UnityFont; a call
// compiled against a member the generation did not produce throws System.MissingMethodException when
// the calling method is JIT'ed, which no try/catch in that method can see - and when the caller is a
// patch on one of the game's own Unity messages, the game's own body then never runs.
//
// So the members this build is asked for are probed before any patch is installed, and what it
// answers is logged. Nothing here changes game state and nothing here throws: an absent member is a
// line in the log and a feature skipped.
internal static class CompatibilityCheck
{
    // Every optional member the plugin can ask for, with what is skipped when this build answers
    // nothing. Members the plugin calls directly - and which therefore must exist in the interop it
    // was compiled against - are checked too: a name this build does not answer means the dll was
    // built against the wrong reference set, which is the bug this class exists to catch.
    private static readonly (Type Type, string Member, string Use, bool Optional)[] Asked =
    {
        (typeof(Rigidbody), "linearVelocity", "reading and setting the disc's body", false),
        (typeof(Rigidbody), "velocity", "the obsolete name for the disc's body speed", true),
        (typeof(Physics), "SyncTransforms", "moving imported colliders before the next physics step", true),
        (typeof(LODGroup), "SetLODs", "restoring a tree's level of detail after an imported map", true),
        (typeof(LODGroup), "lastLODBillboard", "snapshotting a tree's level of detail", true),
        (typeof(LODGroup), "fadeMode", "snapshotting a tree's level of detail", true),
        (typeof(LODGroup), "animateCrossFading", "snapshotting a tree's level of detail", true),
        (typeof(Font), "CreateDynamicFontFromOSFont", "the loading overlay's own font", true),
        (typeof(RenderTexture), "GetTemporary", "a preview texture drawn during a course load", true),
        (typeof(Renderer), "lightmapIndex", "keeping an imported renderer's baked lightmap", true),
        (typeof(Renderer), "realtimeLightmapIndex", "keeping an imported renderer's realtime lightmap", true),
        (typeof(Renderer), "localBounds", "describing an imported renderer's bounds", true),
        (typeof(Renderer), "shadowCastingMode", "restoring an imported renderer's shadows", true),
        (typeof(Renderer), "receiveShadows", "restoring an imported renderer's shadows", true),
        (typeof(Renderer), "isPartOfStaticBatch", "saying why a static-batch bound is not per-renderer", true),
        (typeof(Terrain), "lightmapIndex", "keeping an imported terrain's baked lightmap", true),
        (typeof(Terrain), "shadowCastingMode", "restoring an imported terrain's shadows", true),
        (typeof(Terrain), "treeBillboardDistance", "restoring a terrain's tree settings", true),
        (typeof(Terrain), "Flush", "letting an imported terrain finish a change", true),
        (typeof(TerrainData), "detailPrototypes", "restoring a terrain's ground detail", true),
        (typeof(TerrainData), "RefreshPrototypes", "restoring a terrain's ground detail", true),
        // The terrain-detail grass rebuild flips DetailPrototype's backing fields in place
        // instead of assigning detailPrototypes, so these set_m_* accessors are what it asks for.
        (typeof(DetailPrototype), "m_Prototype", "rebuilding a texture terrain detail as a mesh prototype", true),
        (typeof(DetailPrototype), "m_UsePrototypeMesh", "rebuilding a texture terrain detail as a mesh prototype", true),
        (typeof(DetailPrototype), "m_RenderMode", "rebuilding a texture terrain detail as a mesh prototype", true),
        (typeof(DetailPrototype), "m_UseInstancing", "rebuilding a texture terrain detail as a mesh prototype", true),
        (typeof(DetailPrototype), "m_HealthyColor", "rebuilding a texture terrain detail as a mesh prototype", true),
        (typeof(DetailPrototype), "m_DryColor", "rebuilding a texture terrain detail as a mesh prototype", true),
        (typeof(Camera), "useOcclusionCulling", "bypassing an imported map's occlusion data", true),
        (typeof(Light), "shadows", "restoring an imported light's shadows", true),
        (typeof(Light), "bakingOutput", "restoring an imported light's bake mode", true),
        (typeof(RenderSettings), "ambientLight", "restoring the scene's ambient colour", true),
        (typeof(RenderSettings), "ambientMode", "restoring the scene's ambient colour", false),
        // The debug player tools. TeleportPlayer and the aim-holder door are asked for by name at
        // runtime, so a build that answers nothing keeps the debug feature off rather than throwing.
        (typeof(PlayerBehaviour), "TeleportPlayer", "the debug teleport's move through the game's own door; a plain transform write is used when it is absent", true),
        (typeof(PlayerBehaviour), "IsPerformingMovingToLie", "the debug teleport's wait for the game's walk to a lie", true),
        (typeof(PlayerBehaviour), "GetTeepad", "the debug teleport's tee-pad target", true),
        (typeof(PlayerBehaviour), "SetAimHolderRotation", "the debug teleport's facing through the game's aim authority", true),
        // Called straight out of ImportedSpawnAim, so this build must answer it.
        (typeof(PlayerBehaviour), "GetAimHolder", "the imported spawn aim's facing holder, and the debug overlay's aim readout", false),
        (typeof(Material), "shader", "rebinding an imported material to the game's shader", false),
        (typeof(Material), "EnableKeyword", "carrying an imported material's keywords", false),
        (typeof(GameObject), "SetActive", "hiding and showing imported content", false),
        (typeof(Object), "Destroy", "removing content this mod created", false)
    };

    // The game's own disc and throw lifecycle. Course Studio registers courses, loads imported
    // scenes and places tees and baskets; it does not intercept a disc step, a lie or a throw,
    // because a prefix that throws there stops the game's own bookkeeping and a thrown disc never
    // lands. A patch on any of these is reported as a coexistence failure rather than installed.
    private static readonly (Type Type, string Method)[] GameDiscLifecycle =
    {
        (typeof(DiscBehaviour), "FixedUpdate"),
        (typeof(DiscBehaviour), "Throw"),
        (typeof(DiscBehaviour), "GroundAction"),
        (typeof(DiscBehaviour), "Update"),
        (typeof(DiscBehaviour), "OnCollisionEnter"),
        (typeof(DiscBehaviour), "OnCollisionStay"),
        (typeof(DiscGroundContact), "FixedUpdate")
    };

    // Members the plugin still calls straight out of the game's disc lifecycle - which is allowed
    // only where this build answers them, so a name it does not answer is reported before the
    // patch that would enter it is installed.
    public static void ReportAtLoad()
    {
        var answered = new List<string>();
        var missing = new List<string>();

        foreach (var asked in Asked)
        {
            string key = asked.Type.Name + "." + asked.Member;
            bool found = Find(asked.Type, asked.Member) != null;
            if (found)
            {
                answered.Add(key);
            }
            else
            {
                missing.Add($"{key} - {asked.Use} is skipped" +
                            (asked.Optional ? "" : " (this build needs it: a direct call to it would throw)"));
            }
        }

        Plugin.LogSource?.LogInfo(
            $"Compatibility self-check against this build's interop: {answered.Count} of " +
            $"{Asked.Length} members this plugin asks are answered.");
        foreach (var line in answered)
            Plugin.LogSource?.LogDebug($"answered: {line}");
        foreach (var line in missing)
            Plugin.LogSource?.LogInfo($"not answered: {line}");

        ReportDiscLifecyclePatches();
    }

    private static MemberInfo Find(Type type, string name)
    {
        if (type == null || string.IsNullOrEmpty(name))
            return null;

        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic |
                                   BindingFlags.Instance | BindingFlags.Static |
                                   BindingFlags.FlattenHierarchy;
        try
        {
            MemberInfo found = type.GetProperty(name, flags);
            if (found == null)
                found = type.GetField(name, flags);
            if (found == null)
                found = type.GetMethod(name, flags);
            return found;
        }
        catch (Exception ex)
        {
            // A type this build did not generate answers nothing; that is a line, not a failure.
            Plugin.LogSource?.LogWarning($"Could not look up {type.Name}.{name}: {ex.Message}");
            return null;
        }
    }

    private static void ReportDiscLifecyclePatches()
    {
        var onLifecycle = new List<string>();

        try
        {
            foreach (var type in Assembly.GetExecutingAssembly().GetTypes())
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic |
                                                       BindingFlags.Static | BindingFlags.Instance |
                                                       BindingFlags.DeclaredOnly))
                {
                    // The attribute's own constructor arguments, read rather than run through the
                    // Harmony version's accessors: [HarmonyPatch(typeof(X), "M")] carries the type
                    // and the name, and that is all this needs to know.
                    foreach (var attribute in CustomAttributeData.GetCustomAttributes(method))
                    {
                        if (attribute.AttributeType != typeof(HarmonyPatch))
                            continue;

                        Type target = null;
                        string name = null;
                        foreach (var argument in attribute.ConstructorArguments)
                        {
                            if (argument.Value is Type candidate)
                                target = candidate;
                            else if (argument.Value is string text && string.IsNullOrEmpty(name))
                                name = text;
                        }
                        if (target == null || string.IsNullOrEmpty(name))
                            continue;

                        foreach (var lifecycle in GameDiscLifecycle)
                        {
                            if (target == lifecycle.Type && name == lifecycle.Method)
                                onLifecycle.Add($"{type.FullName}::{method.Name} -> {lifecycle.Type.Name}.{lifecycle.Method}");
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"The disc-lifecycle self-check could not read this assembly: {ex.Message}");
            return;
        }

        if (onLifecycle.Count == 0)
        {
            Plugin.LogSource?.LogInfo(
                "Coexistence check: no patch of this plugin sits on the game's disc or throw lifecycle " +
                "(DiscBehaviour.FixedUpdate, Throw, GroundAction, OnCollisionEnter/Stay), so the game's own " +
                "throw bookkeeping runs untouched while Course Studio is loaded.");
            return;
        }

        foreach (var line in onLifecycle)
            Plugin.LogSource?.LogError($"Coexistence check: a patch sits on the game's disc lifecycle: {line}. " +
                "A prefix there that throws stops the game's own body, so a thrown disc never lands and " +
                "the hole never takes the next lie. Take this patch out or prove it safe against the " +
                "game's own throw completion.");
    }
}
