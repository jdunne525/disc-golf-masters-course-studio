using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Dgm;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace DgmCustomCourses;

internal static partial class CourseScenePatcher
{
    private const float CameraOcclusionRefreshIntervalSeconds = 0.5f;
    private static float _nextCameraOcclusionRefreshAt;
    private static bool _cameraOcclusionWarningLogged;

    private static void ApplyImportedCameraOcclusionSetting(MapLightingDefinition lighting, string courseName, bool logWhenUnchanged = true)
    {
        if (lighting?.DisableCameraOcclusionCulling != true)
            return;

        try
        {
            if (logWhenUnchanged)
                _nextCameraOcclusionRefreshAt = Time.realtimeSinceStartup + CameraOcclusionRefreshIntervalSeconds;

            var cameras = UnityEngine.Object.FindObjectsOfType<Camera>(true);
            var changedCount = 0;
            var trackedCount = 0;
            const int MaxExamples = 8;
            var examples = new List<string>();
            for (var i = 0; cameras != null && i < cameras.Length; i++)
            {
                var camera = cameras[i];
                if (camera == null)
                    continue;

                var id = camera.GetInstanceID();
                if (!CameraOcclusionSnapshots.ContainsKey(id))
                    CameraOcclusionSnapshots[id] = new CameraOcclusionSnapshot(camera);
                trackedCount++;
                if (!UnityMember.Get<bool> (camera, "useOcclusionCulling"))
                    continue;

                UnityMember.Set(camera, "useOcclusionCulling", false);
                changedCount++;
                if (examples.Count < MaxExamples)
                    examples.Add($"{camera.name}@{camera.gameObject.scene.name}[active={camera.enabled && camera.gameObject.activeInHierarchy}]");
            }
            if (changedCount == 0 && !logWhenUnchanged)
            {
                _cameraOcclusionWarningLogged = false;
                return;
            }

            var action = logWhenUnchanged ? "Disabled" : "Re-disabled";
            Plugin.LogSource.LogInfo($"{action} occlusion culling for imported map '{courseName}' on {changedCount} camera(s), tracking {trackedCount}; original camera settings will be restored during course cleanup. Examples: {string.Join(" || ", examples)}.");
            _cameraOcclusionWarningLogged = false;
        }
        catch (Exception ex)
        {
            if (!_cameraOcclusionWarningLogged)
            {
                Plugin.LogSource.LogWarning($"Could not disable camera occlusion culling for imported map '{courseName}': {ex.Message}");
                _cameraOcclusionWarningLogged = true;
            }
        }
    }

    internal static void MaintainImportedCameraOcclusionSetting(MapLightingDefinition lighting, string courseName)
    {
        if (lighting?.DisableCameraOcclusionCulling != true || Time.realtimeSinceStartup < _nextCameraOcclusionRefreshAt)
            return;

        _nextCameraOcclusionRefreshAt = Time.realtimeSinceStartup + CameraOcclusionRefreshIntervalSeconds;
        ApplyImportedCameraOcclusionSetting(lighting, courseName, logWhenUnchanged: false);
    }

    private static void LogImportedCameraOcclusionContext(Scene importedScene, string courseName)
    {
        try
        {
            var activeScene = SceneManager.GetActiveScene();
            var cameras = UnityEngine.Object.FindObjectsOfType<Camera>(true);
            var activeCameraCount = 0;
            var activeOcclusionCameraCount = 0;
            const int MaxCameraExamples = 12;
            var cameraExamples = new List<string>();
            for (var i = 0; cameras != null && i < cameras.Length; i++)
            {
                var camera = cameras[i];
                if (camera == null)
                    continue;
                var isActive = camera.enabled && camera.gameObject.activeInHierarchy;
                if (isActive)
                {
                    activeCameraCount++;
                    if (UnityMember.Get<bool> (camera, "useOcclusionCulling"))
                        activeOcclusionCameraCount++;
                }
                if (cameraExamples.Count < MaxCameraExamples)
                {
                    var position = camera.transform.position;
                    cameraExamples.Add($"{camera.name}@{camera.gameObject.scene.name}[enabled={camera.enabled},active={isActive},occlusion={UnityMember.Get<bool> (camera, "useOcclusionCulling")},position=({position.x:F1},{position.y:F1},{position.z:F1})]");
                }
            }
            Plugin.LogSource.LogInfo(
                $"Imported-map occlusion context for '{courseName}': importedScene='{importedScene.name}', activeScene='{activeScene.name}', loadedScenes={SceneManager.sceneCount}, cameras={cameras?.Length ?? 0}, activeCameras={activeCameraCount}, activeCamerasWithOcclusion={activeOcclusionCameraCount}; examples={string.Join(" || ", cameraExamples)}.");
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"Could not inspect camera occlusion state for imported map '{courseName}': {ex.Message}");
        }
    }

    private static bool IsFiniteBounds(Bounds bounds)
    {
        var min = bounds.min;
        var max = bounds.max;
        return float.IsFinite(min.x) && float.IsFinite(min.y) && float.IsFinite(min.z) &&
               float.IsFinite(max.x) && float.IsFinite(max.y) && float.IsFinite(max.z);
    }

    private static bool ContainsBounds(Bounds outer, Bounds inner, float tolerance)
    {
        var outerMin = outer.min;
        var outerMax = outer.max;
        var innerMin = inner.min;
        var innerMax = inner.max;
        return outerMin.x <= innerMin.x + tolerance && outerMin.y <= innerMin.y + tolerance && outerMin.z <= innerMin.z + tolerance &&
               outerMax.x >= innerMax.x - tolerance && outerMax.y >= innerMax.y - tolerance && outerMax.z >= innerMax.z - tolerance;
    }

    private static string FormatBounds(Bounds bounds) =>
        $"center=({bounds.center.x:F1},{bounds.center.y:F1},{bounds.center.z:F1}),size=({bounds.size.x:F1},{bounds.size.y:F1},{bounds.size.z:F1})";

    private static bool RepairRendererLocalBounds(Renderer renderer, out string diagnostic, out bool skippedStaticBatch)
    {
        diagnostic = null;
        skippedStaticBatch = false;
        if (renderer == null || renderer.GetComponent<MeshRenderer>() == null)
            return false;
        if (ImportedMapPhysicsSupport.HasWaterNameToken(renderer.name))
            return false;
        var materials = renderer.sharedMaterials;
        for (var i = 0; materials != null && i < materials.Length; i++)
            if (materials[i] != null && ImportedMapPhysicsSupport.HasWaterNameToken(materials[i].name))
                return false;

        var meshFilter = renderer.GetComponent<MeshFilter>();
        var mesh = meshFilter == null ? null : meshFilter.sharedMesh;
        if (mesh == null)
            return false;

        if (UnityMember.Get<bool> (renderer, "isPartOfStaticBatch"))
        {
            skippedStaticBatch = true;
            diagnostic = $"{DescribeTransformPath(renderer.transform)} [mesh={mesh.name}; renderer={FormatBounds(UnityMember.Get<Bounds> (renderer, "localBounds"))}; skipped=shared static-batch mesh bounds are not per-renderer local bounds]";
            return false;
        }

        var meshBounds = mesh.bounds;
        var rendererBounds = UnityMember.Get<Bounds> (renderer, "localBounds");
        if (!IsFiniteBounds(meshBounds) || !IsFiniteBounds(rendererBounds) || ContainsBounds(rendererBounds, meshBounds, 0.01f))
            return false;

        var expandedBounds = rendererBounds;
        expandedBounds.Encapsulate(meshBounds);
        var rendererId = renderer.GetInstanceID();
        if (!RendererLocalBoundsSnapshots.ContainsKey(rendererId))
            RendererLocalBoundsSnapshots[rendererId] = new RendererLocalBoundsSnapshot(renderer);
        renderer.localBounds = expandedBounds;
        diagnostic = $"{DescribeTransformPath(renderer.transform)} [renderer {FormatBounds(rendererBounds)}; mesh {FormatBounds(meshBounds)}; expanded {FormatBounds(expandedBounds)}]";
        return true;
    }

    private static Light FindBaseCourseSun(Scene importedScene, string preferredSceneName)
    {
        try
        {
            var sun = RenderSettings.sun;
            if (sun != null && sun.enabled && sun.gameObject.activeInHierarchy && sun.gameObject.scene.handle != importedScene.handle)
                return sun;
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isLoaded || scene.handle == importedScene.handle ||
                    (!string.IsNullOrWhiteSpace(preferredSceneName) && !string.Equals(scene.name, preferredSceneName, StringComparison.OrdinalIgnoreCase))) continue;
                var roots = scene.GetRootGameObjects();
                for (var rootIndex = 0; roots != null && rootIndex < roots.Length; rootIndex++)
                {
                    if (roots[rootIndex] == null) continue;
                    var lights = roots[rootIndex].GetComponentsInChildren<Light>(true);
                    for (var j = 0; lights != null && j < lights.Length; j++)
                    {
                        var light = lights[j];
                        if (light != null && light.enabled && light.gameObject.activeInHierarchy && light.type == LightType.Directional) return light;
                    }
                }
            }
        }
        catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not find the base-course sun: {ex.Message}"); }
        return null;
    }

    private static void RepairImportedMapRendering(Scene scene, string courseName, MapLightingDefinition lighting, Light baseSun, string foliageManifestPath = null, string shaderVariantsManifestPath = null)
    {
        var adjustedLocalLightCount = ApplyImportedLocalLightIntensity(scene, courseName, lighting);
        LogImportedTextMeshReferences(scene, courseName);
        var fallbackShader = FindSupportedFallbackShader();
        var unlitShader = Shader.Find("Universal Render Pipeline/Unlit");
        var nativeLitShader = Shader.Find(ImportedLitMaterials.TargetShaderName);
        var nativeLitMaterialCount = 0;
        // Water: custom courses should render with the game's own water, not an
        // unmigratable source shader. forceUnlitMaterials is the schema default
        // for imported maps, so water is exempt from it; only the explicit
        // forceFallbackMaterials diagnostic keeps its all-fallback behavior.
        var useGameWater = !lighting.ForceFallbackMaterials;
        var baseCourseWater = useGameWater ? FindBaseCourseWaterMaterial(scene) : null;
        Shader gameWaterFallbackShader = null;
        if (useGameWater)
        {
            foreach (var waterShaderName in ImportedWaterMaterials.GameWaterShaderNames)
            {
                var candidate = Shader.Find(waterShaderName);
                if (candidate != null && candidate.isSupported)
                {
                    gameWaterFallbackShader = candidate;
                    break;
                }
            }
        }
        var gameWaterMaterialCount = 0;
        // Water tiles (the builder's "Water Surface Mat") stay on their local level and are
        // dressed in place; they are not rebound to the game's y-0 water shader.
        var waterTileMaterialCount = 0;
        var waterTileExamples = new List<string>();
        // Debug-only A/B switches beside the loader (see DebugWaterRenderDebug): hide the sheet, or
        // keep the builder's Lit material so a run can tell a misplaced sheet from a game-water
        // material that draws nothing.
        var hideWaterRenderers = DebugWaterRenderDebug.IsEnabled(DebugWaterRenderDebug.HideMarkerFileName);
        var keepWaterLitMaterial = DebugWaterRenderDebug.IsEnabled(DebugWaterRenderDebug.KeepLitMarkerFileName);
        var hiddenWaterDebugCount = 0;
        var keptLitWaterDebugCount = 0;
        LogDebugWaterSheetCensus(scene, courseName);
        var gameWaterExamples = new List<string>();
        var gameWaterWarningCount = 0;
        if (useGameWater)
            Plugin.LogSource.LogInfo($"Imported water for '{courseName}': builder water tiles ('Water Surface Mat') are dressed in place on their local levels; other water materials use the game water handling (base-course water material={(baseCourseWater == null ? "<none found>" : $"'{baseCourseWater.name}'[{baseCourseWater.shader?.name}]")}, shader fallback='{(gameWaterFallbackShader == null ? "<none>" : gameWaterFallbackShader.name)}').");
        var emissionCandidates = new List<Material>();
        var nativeLitExamples = new List<string>();
        var nativeLitWarningCount = 0;
        // DGM uses lit cutout materials on its own courses; their alpha-test variant
        // may be present even when the unlit cutout variant was stripped at build time.
        var litFoliageShader = lighting.UseLitFoliageMaterials || lighting.RealtimeMapShadows ? Shader.Find("Universal Render Pipeline/Lit") : null;
        if (litFoliageShader != null && !litFoliageShader.isSupported)
            litFoliageShader = null;
        var gameFoliageShader = lighting.UseGameFoliageShader ? Shader.Find("DGM/Foliage") : null;
        if (gameFoliageShader != null && !gameFoliageShader.isSupported)
            gameFoliageShader = null;
        var useAlbedoOnly = lighting.ForceUnlitMaterials && unlitShader != null && unlitShader.isSupported;
        var textureProperties = new[]
        {
            Shader.PropertyToID("_BaseMap"),
            Shader.PropertyToID("_MainTex"),
            Shader.PropertyToID("_BaseColorMap"),
            Shader.PropertyToID("_ColorMap"),
            Shader.PropertyToID("_Albedo"),
            Shader.PropertyToID("_AlbedoMap"),
            Shader.PropertyToID("_BaseColorTexture"),
            Shader.PropertyToID("_BaseColorTex"),
            Shader.PropertyToID("_DiffuseMap"),
            Shader.PropertyToID("_Diffuse")
        };
        var colorProperties = new[]
        {
            Shader.PropertyToID("_BaseColor"),
            Shader.PropertyToID("_Color"),
            Shader.PropertyToID("_Tint")
        };
        var shaderCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var processedMaterialIds = new HashSet<int>();
        // The shader combinations the bundle was built with, as the import pinned them. A material no
        // pinned combination covers has nothing compiled behind it and Unity draws it with its error
        // shader - a flat magenta card - so the scan names it instead of leaving the pink shape to be
        // found in a screenshot.
        var pinnedVariants = ImportedShaderVariants.Load(shaderVariantsManifestPath, courseName);
        var variantUncoveredCount = 0;
        var variantExamples = new List<string>();
        const int MaxVariantCoverageExamples = 10;
        // Unity's missing-texture fill is magenta too. Two named causes, one log line each: an empty
        // texture slot, and a keyword combination the bundle never compiled.
        var missingTextureWarnings = 0;
        const int MaxMissingTextureWarnings = 24;
        var magentaTintCount = 0;
        var magentaTintExamples = new List<string>();
        const int MaxMagentaTintExamples = 8;
        const int MaxTexturelessRendererExamples = 8;
        const int MaxTexturelessMaterialUsageLogs = 24;
        var texturelessMaterialUses = new Dictionary<int, (string Name, int RendererCount, List<string> RendererPaths)>();
        var roots = scene.GetRootGameObjects();
        var renderRoots = new List<GameObject>();
        var renderRootIds = new HashSet<int>();
        for (var i = 0; i < roots.Length; i++)
            if (roots[i] != null && renderRootIds.Add(roots[i].GetInstanceID()))
                renderRoots.Add(roots[i]);
        var sceneRootCount = renderRoots.Count;
        if (lighting.RepairTerrainMaterials)
            AddTerrainAssets(scene, roots, renderRoots, renderRootIds, lighting);
        else if (lighting.ExperimentalFoliageInteractions)
        {
            foreach (var root in roots)
            {
                if (root == null) continue;
                foreach (var terrain in root.GetComponentsInChildren<Terrain>(true))
                    if (terrain != null && terrain.terrainData != null)
                        ImportedFoliageInteraction.AddTerrain(terrain, terrain.terrainData.treePrototypes);
            }
        }
        var siblingTextureAliases = BuildSiblingTextureAliases(renderRoots, textureProperties);
        if (lighting.ExperimentalFoliageInteractions)
            ImportedFoliageInteraction.AddSceneRenderers(scene, courseName, foliageManifestPath);
        var rendererCount = 0;
        var materialCount = 0;
        var texturedMaterialCount = 0;
        var unsupportedMaterialCount = 0;
        var repairedMaterialCount = 0;
        var albedoOnlyMaterialCount = 0;
        var albedoConversionWarningLogged = false;
        var directionalLightCount = 0;
        var pointLightCount = 0;
        var spotLightCount = 0;
        const int MaxLocalLightExamples = 12;
        var localLightExamples = new List<string>();
        var disabledCameraCount = 0;
        var lightmappedRendererCount = 0;
        var clearedLightmapCount = 0;
        Light importedSun = null;
        var importedDirectionalLights = new List<Light>();
        var shadowRendererCount = 0;
        var preservedParticleCount = 0;
        var hiddenParticleCount = 0;
        var hiddenFixtureCount = 0;
        var hiddenLightVolumeCount = 0;
        var hiddenSkyboxMeshCount = 0;
        // Do not access LightmapSettings.lightmaps here. On the game's IL2CPP
        // runtime, constructing its Il2CppReferenceArray<LightmapData> wrapper
        // can throw before a try/catch in a helper is entered, aborting all
        // remaining material repairs. When lightmaps are not preserved, every
        // imported renderer's lightmap indices are cleared below regardless, so
        // the count is only diagnostic. When preserved, avoid judging indices
        // without a safely readable active-lightmap count.
        var activeLightmapCount = -1;
        var lightmapRendererReadWarningLogged = false;
        var invalidLightmapRendererCount = 0;
        var invalidLightmapExamples = new List<string>();
        var widenedRendererBoundsCount = 0;
        var widenedRendererBoundsExamples = new List<string>();
        var skippedStaticBatchBoundsCount = 0;
        var skippedStaticBatchBoundsExamples = new List<string>();
        var repairedInvalidLightmapRendererCount = 0;

        for (var rootIndex = 0; rootIndex < renderRoots.Count; rootIndex++)
        {
            var root = renderRoots[rootIndex];
            if (root == null)
                continue;

            var lights = rootIndex < sceneRootCount ? root.GetComponentsInChildren<Light>(true) : null;
            for (var lightIndex = 0; lights != null && lightIndex < lights.Length; lightIndex++)
            {
                var light = lights[lightIndex];
                if (light == null || !light.enabled || !light.gameObject.activeInHierarchy)
                    continue;
                if (light.type == LightType.Directional)
                {
                    directionalLightCount++;
                    importedDirectionalLights.Add(light);
                    if (importedSun == null) importedSun = light;
                }
                else if (light.type is LightType.Point or LightType.Spot)
                {
                    if (light.type == LightType.Point)
                        pointLightCount++;
                    else
                        spotLightCount++;
                    if (localLightExamples.Count < MaxLocalLightExamples)
                        localLightExamples.Add($"{light.type}:{DescribeTransformPath(light.transform)}[intensity={light.intensity:F1},range={light.range:F1},shadows={UnityMember.Get<LightShadows> (light, "shadows")}]");
                }
            }

            var cameras = rootIndex < sceneRootCount ? root.GetComponentsInChildren<Camera>(true) : null;
            for (var cameraIndex = 0; cameras != null && cameraIndex < cameras.Length; cameraIndex++)
            {
                var camera = cameras[cameraIndex];
                if (camera == null || !camera.enabled)
                    continue;
                camera.enabled = false;
                disabledCameraCount++;
            }

            var renderers = root.GetComponentsInChildren<Renderer>(true);
            for (var rendererIndex = 0; rendererIndex < renderers.Length; rendererIndex++)
            {
                var renderer = renderers[rendererIndex];
                if (renderer == null || !renderer.enabled)
                    continue;
                rendererCount++;
                try
                {
                    if (RepairRendererLocalBounds(renderer, out var boundsDiagnostic, out var skippedStaticBatch))
                    {
                        widenedRendererBoundsCount++;
                        if (widenedRendererBoundsExamples.Count < 8)
                            widenedRendererBoundsExamples.Add(boundsDiagnostic);
                    }
                    else if (skippedStaticBatch)
                    {
                        skippedStaticBatchBoundsCount++;
                        if (skippedStaticBatchBoundsExamples.Count < 8)
                            skippedStaticBatchBoundsExamples.Add(boundsDiagnostic);
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogSource.LogDebug($"Could not repair imported renderer bounds for '{renderer.name}': {ex.Message}");
                }
                var canInspectRendererLightmaps = false;
                var bakedLightmapIndex = -1;
                var realtimeLightmapIndex = -1;
                if (!lighting.PreserveLightmaps)
                {
                    try
                    {
                        bakedLightmapIndex = UnityMember.Get<int> (renderer, "lightmapIndex");
                        realtimeLightmapIndex = UnityMember.Get<int> (renderer, "realtimeLightmapIndex");
                        canInspectRendererLightmaps = true;
                    }
                    catch (Exception ex)
                    {
                        if (!lightmapRendererReadWarningLogged)
                        {
                            Plugin.LogSource.LogWarning($"Could not inspect lightmap indices on imported renderers in '{courseName}'; continuing other rendering repairs: {ex.Message}");
                            lightmapRendererReadWarningLogged = true;
                        }
                    }
                }

                if (canInspectRendererLightmaps && (bakedLightmapIndex != -1 || realtimeLightmapIndex != -1))
                {
                    lightmappedRendererCount++;
                    var invalidBakedLightmap = bakedLightmapIndex < -1 ||
                        (activeLightmapCount >= 0 && bakedLightmapIndex >= activeLightmapCount);
                    var invalidRealtimeLightmap = realtimeLightmapIndex < -1 ||
                        (activeLightmapCount >= 0 && realtimeLightmapIndex >= activeLightmapCount);
                    if (invalidBakedLightmap || invalidRealtimeLightmap)
                    {
                        invalidLightmapRendererCount++;
                        if (invalidLightmapExamples.Count < 10)
                            invalidLightmapExamples.Add($"{DescribeTransformPath(renderer.transform)}[lightmap={bakedLightmapIndex},realtime={realtimeLightmapIndex}]");
                    }
                    if (!lighting.PreserveLightmaps || invalidBakedLightmap || invalidRealtimeLightmap)
                    {
                        try
                        {
                            if (lighting.PreserveLightmaps)
                            {
                                var rendererId = renderer.GetInstanceID();
                                if (!RendererLightmapSnapshots.ContainsKey(rendererId))
                                    RendererLightmapSnapshots[rendererId] = new RendererLightmapSnapshot(renderer);
                                if (invalidBakedLightmap) UnityMember.Set(renderer, "lightmapIndex", -1);
                                if (invalidRealtimeLightmap) UnityMember.Set(renderer, "realtimeLightmapIndex", -1);
                                repairedInvalidLightmapRendererCount++;
                            }
                            else
                            {
                                UnityMember.Set(renderer, "lightmapIndex", -1);
                                UnityMember.Set(renderer, "realtimeLightmapIndex", -1);
                                clearedLightmapCount++;
                            }
                        }
                        catch (Exception ex)
                        {
                            Plugin.LogSource.LogDebug($"Couldn't clear an imported renderer lightmap: {ex.Message}");
                        }
                    }
                }
                var materials = renderer.sharedMaterials;
                if (materials == null)
                    continue;

                try
                {
                    if (lighting.HiddenLightFixtureTextures?.Count > 0 && ImportedEmissionFilter.IsDedicatedFixture(materials, lighting.HiddenLightFixtureTextures))
                    {
                        var rendererId = renderer.GetInstanceID();
                        if (!RendererSnapshots.ContainsKey(rendererId))
                            RendererSnapshots[rendererId] = new RendererSnapshot(renderer, renderer.enabled);
                        renderer.enabled = false;
                        hiddenFixtureCount++;
                        continue;
                    }
                }
                catch (Exception ex)
                {
                    Plugin.LogSource.LogWarning($"Could not inspect light fixture '{renderer.name}': {ex.Message}");
                }

                if (lighting.UseBaseSkybox && IsImportedSkyboxRenderer(renderer, materials))
                {
                    var rendererId = renderer.GetInstanceID();
                    if (!RendererSnapshots.ContainsKey(rendererId))
                        RendererSnapshots[rendererId] = new RendererSnapshot(renderer, renderer.enabled);
                    renderer.enabled = false;
                    hiddenSkyboxMeshCount++;
                    continue;
                }

                if (lighting.HideImportedParticles && materials.Any(m => m != null && m.shader != null &&
                    m.shader.name.IndexOf("/Particles/", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    var rendererId = renderer.GetInstanceID();
                    if (!RendererSnapshots.ContainsKey(rendererId))
                        RendererSnapshots[rendererId] = new RendererSnapshot(renderer, renderer.enabled);
                    renderer.enabled = false;
                    hiddenParticleCount++;
                    if (hiddenParticleCount <= 24)
                    {
                        var particleShaders = string.Join(", ", materials.Where(m => m != null && m.shader != null &&
                            m.shader.name.IndexOf("/Particles/", StringComparison.OrdinalIgnoreCase) >= 0).Select(m => m.shader.name).Distinct());
                        Plugin.LogSource.LogInfo($"Hidden imported particle renderer '{renderer.name}' under '{renderer.transform.parent?.name ?? "<root>"}' using shader(s): {particleShaders}.");
                    }
                    continue;
                }

                if (materials.Any(m => m != null && m.shader != null &&
                    (m.shader.name.IndexOf("Luminous Light Volumes", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     m.shader.name.IndexOf("Volumetric Lightbeam", StringComparison.OrdinalIgnoreCase) >= 0)))
                {
                    var rendererId = renderer.GetInstanceID();
                    if (!RendererSnapshots.ContainsKey(rendererId))
                        RendererSnapshots[rendererId] = new RendererSnapshot(renderer, renderer.enabled);
                    renderer.enabled = false;
                    hiddenLightVolumeCount++;
                    continue;
                }

                if (lighting.RealtimeMapShadows && renderer.GetComponent<MeshRenderer>() != null)
                {
                    try
                    {
                        var rendererId = renderer.GetInstanceID();
                        if (!ShadowRendererSnapshots.ContainsKey(rendererId))
                            ShadowRendererSnapshots[rendererId] = new ShadowRendererSnapshot(renderer);
                        UnityMember.Set(renderer, "shadowCastingMode", ShadowCastingMode.On);
                        UnityMember.Set(renderer, "receiveShadows", true);
                        shadowRendererCount++;
                    }
                    catch (Exception ex) { Plugin.LogSource.LogDebug($"Could not enable shadows on '{renderer.name}': {ex.Message}"); }
                }

                if (lighting.HideHoloWalls && rootIndex < sceneRootCount && materials.Length == 1 &&
                    materials[0] != null && materials[0].shader != null &&
                    materials[0].shader.name.IndexOf("Holowall", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var rendererId = renderer.GetInstanceID();
                    if (!RendererSnapshots.ContainsKey(rendererId))
                        RendererSnapshots[rendererId] = new RendererSnapshot(renderer, renderer.enabled);
                    renderer.enabled = false;
                    Plugin.LogSource.LogInfo($"Hidden imported holographic wall renderer '{renderer.name}' to reveal the skybox.");
                    continue;
                }

                // Debug-only A/B (debug-no-water-render.txt): hide the draped water sheet objects.
                // Named on the object, not only on the material, because the three sheets share one
                // material and the first one migrated to the game water is no longer a water
                // candidate for the renderers that follow it.
                if (hideWaterRenderers && (ImportedWaterMaterials.HasWaterNameToken(renderer.name) ||
                    materials.Any(m => m != null && ImportedWaterMaterials.IsWaterMaterial(m))))
                {
                    var waterRendererId = renderer.GetInstanceID();
                    if (!RendererSnapshots.ContainsKey(waterRendererId))
                        RendererSnapshots[waterRendererId] = new RendererSnapshot(renderer, renderer.enabled);
                    renderer.enabled = false;
                    hiddenWaterDebugCount++;
                    continue;
                }

                for (var materialIndex = 0; materialIndex < materials.Length; materialIndex++)
                {
                    var material = materials[materialIndex];
                    if (material == null)
                        continue;
                    var materialId = material.GetInstanceID();
                    if (!processedMaterialIds.Add(materialId))
                    {
                        if (texturelessMaterialUses.TryGetValue(materialId, out var usage))
                        {
                            usage.RendererCount++;
                            if (usage.RendererPaths.Count < MaxTexturelessRendererExamples)
                                usage.RendererPaths.Add(DescribeTransformPath(renderer.transform));
                            texturelessMaterialUses[materialId] = usage;
                        }
                        continue;
                    }
                    materialCount++;
                    emissionCandidates.Add(material);

                    var shader = material.shader;
                    var shaderName = shader == null ? "<missing>" : shader.name;
                    shaderCounts[shaderName] = shaderCounts.TryGetValue(shaderName, out var currentCount) ? currentCount + 1 : 1;

                    if (pinnedVariants != null && shader != null &&
                        !ImportedShaderVariants.IsCovered(pinnedVariants, shaderName, material.shaderKeywords))
                    {
                        variantUncoveredCount++;
                        if (variantExamples.Count < MaxVariantCoverageExamples)
                            variantExamples.Add($"'{material.name}' on '{shaderName}' keywords=[{string.Join(",", material.shaderKeywords ?? Array.Empty<string>())}] at {DescribeTransformPath(renderer.transform)}");
                    }

                    // Particle shaders depend on their own blending and vertex streams;
                    // converting them to opaque map materials produces floating squares.
                    if (shaderName.IndexOf("/Particles/", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        preservedParticleCount++;
                        continue;
                    }

                    // The builder's water tile: dressed in place at its local level (transparent,
                    // reflective Lit) instead of rebound to the game's y-0 water shader, which
                    // discards sheets written high above its plane. Works at any elevation.
                    if (ImportedWaterMaterials.IsWaterTileMaterial(material))
                    {
                        if (ImportedWaterMaterials.DressWaterTile(material, out var tileDressing))
                        {
                            waterTileMaterialCount++;
                            if (waterTileExamples.Count < 4) waterTileExamples.Add(tileDressing);
                        }
                        else if (tileDressing != null && waterTileExamples.Count < 4)
                            waterTileExamples.Add(tileDressing);
                        continue;
                    }
                    // Other water surfaces render through the game's own water handling so a
                    // custom course uses the same water as the built-in courses.
                    if (useGameWater && ImportedWaterMaterials.IsWaterMaterial(material))
                    {
                        if (keepWaterLitMaterial)
                        {
                            keptLitWaterDebugCount++;
                            if (keptLitWaterDebugCount <= 3)
                                Plugin.LogSource.LogInfo($"Debug: kept the imported water material '{material.name}' on '{material.shader?.name ?? "<missing>"}' instead of the game water.");
                            continue;
                        }
                        if (ImportedWaterMaterials.TryUseGameWater(material, baseCourseWater, gameWaterFallbackShader, out var waterMigration))
                        {
                            gameWaterMaterialCount++;
                            if (gameWaterExamples.Count < 8) gameWaterExamples.Add(waterMigration);
                        }
                        else if (waterMigration != null && gameWaterWarningCount++ < 3)
                            Plugin.LogSource.LogWarning(waterMigration);
                        continue;
                    }

                    Texture texture = null;
                    foreach (var propertyId in textureProperties)
                    {
                        if (!material.HasProperty(propertyId))
                            continue;
                        var candidateTexture = material.GetTexture(propertyId);
                        if (candidateTexture == null || ImportedMaterialTextures.IsPlaceholderTexture(candidateTexture))
                            continue;
                        texture = candidateTexture;
                        break;
                    }
                    var sourceAlphaClip = material.IsKeywordEnabled("_ALPHATEST_ON") ||
                        (material.renderQueue >= 2450 && material.renderQueue < 2500) ||
                        (material.HasProperty(Shader.PropertyToID("_AlphaClip")) && material.GetFloat(Shader.PropertyToID("_AlphaClip")) > 0.5f) ||
                        (material.HasProperty(Shader.PropertyToID("_AlphaCutoff")) && material.GetFloat(Shader.PropertyToID("_AlphaCutoff")) > 0f);
                    var isFoliage = shaderName.IndexOf("Leaf", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        shaderName.EndsWith("/Bil", StringComparison.OrdinalIgnoreCase) ||
                        shaderName.IndexOf("Foliage", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        material.name.IndexOf("leaf", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        material.name.IndexOf("billboard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        material.name.IndexOf("plant", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        material.name.IndexOf("bush", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        material.name.IndexOf("branch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        material.name.IndexOf("spruce", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        material.name.IndexOf("cvet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (texture != null && (texture.name.IndexOf("plant", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            texture.name.IndexOf("bush", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            texture.name.IndexOf("branch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            texture.name.IndexOf("spruce", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            texture.name.IndexOf("cvet", StringComparison.OrdinalIgnoreCase) >= 0)) ||
                        sourceAlphaClip;
                    if (texture == null)
                        texture = ImportedMaterialTextures.FindAdditional(material, isFoliage || lighting.IgnoreSourceTint);
                    if (texture == null && TryGetSiblingTexture(material, siblingTextureAliases, out var siblingTexture))
                    {
                        texture = siblingTexture;
                        Plugin.LogSource.LogInfo($"Reused matching sibling texture '{texture.name}' for textureless imported material '{material.name}'.");
                    }
                    var texturelessRendererPath = texture == null ? DescribeTransformPath(renderer.transform) : null;
                    if (texturelessRendererPath != null)
                        texturelessMaterialUses[materialId] = (material.name, 1, new List<string> { texturelessRendererPath });
                    if (texture != null)
                        texturedMaterialCount++;

                    // A map sampler with an empty slot gets Unity's magenta checkerboard - the pink
                    // polygon. Name it: object path, material, shader, and the slot that arrived empty.
                    if (texture == null && missingTextureWarnings < MaxMissingTextureWarnings)
                    {
                        var emptySlots = EmptyTextureSlots(material, textureProperties);
                        if (emptySlots.Count > 0)
                        {
                            missingTextureWarnings++;
                            var emptyBounds = renderer.bounds;
                            Plugin.LogSource.LogWarning(
                                $"Missing texture on '{texturelessRendererPath}': material '{material.name}' on '{shaderName}' has an empty " +
                                $"{string.Join(",", emptySlots)} slot - Unity samples its magenta fill there " +
                                $"(bounds center=({emptyBounds.center.x:F1},{emptyBounds.center.y:F1},{emptyBounds.center.z:F1}, " +
                                $"size={emptyBounds.size.x:F1}x{emptyBounds.size.y:F1}x{emptyBounds.size.z:F1})).");
                        }
                    }

                    // A material tinted Unity's error colour is the same pink, arriving as a colour
                    // rather than an empty slot.
                    foreach (var tintPropertyId in colorProperties)
                    {
                        if (!material.HasProperty(tintPropertyId))
                            continue;
                        var materialTint = material.GetColor(tintPropertyId);
                        if (materialTint.r > 0.85f && materialTint.g < 0.35f && materialTint.b > 0.85f)
                        {
                            magentaTintCount++;
                            if (magentaTintExamples.Count < MaxMagentaTintExamples)
                                magentaTintExamples.Add($"'{material.name}' tint=({materialTint.r:F2},{materialTint.g:F2},{materialTint.b:F2}) at {texturelessRendererPath ?? DescribeTransformPath(renderer.transform)}");
                            break;
                        }
                    }

                    if (lighting.ExportFoliageDiagnostics && texture != null &&
                        (isFoliage || (rootIndex >= sceneRootCount && string.Equals(material.name, "Tree", StringComparison.OrdinalIgnoreCase))))
                        FoliageDiagnostics.Capture(courseName, material, texture);

                    if (lighting.IgnoreSourceTint)
                    {
                        var rendererPath = texturelessRendererPath ?? DescribeTransformPath(renderer.transform);
                        Plugin.LogSource.LogInfo($"Imported material '{material.name}' on renderer '{renderer.name}' at '{rendererPath}': shader='{shaderName}', selected texture='{(texture == null ? "<none>" : texture.name)}'.");
                        if (texture == null)
                        {
                            var bounds = renderer.bounds;
                            Plugin.LogSource.LogInfo($"Imported renderer '{rendererPath}' uses material '{material.name}' with no discovered color texture (bounds center=({bounds.center.x:F1},{bounds.center.y:F1},{bounds.center.z:F1}), size=({bounds.size.x:F1},{bounds.size.y:F1},{bounds.size.z:F1})); this may be intentional vertex-color or tint-only geometry.");
                        }
                    }

                    if (useAlbedoOnly && (lighting.RealtimeMapShadows || shader == null || !string.Equals(shader.name, unlitShader.name, StringComparison.Ordinal)))
                    {
                        if (isFoliage && texture == null)
                        {
                            Plugin.LogSource.LogWarning($"Kept foliage material '{material.name}' unchanged because no color texture was found.");
                            continue;
                        }
                        try
                        {
                            var albedoTint = Color.white;
                            foreach (var propertyId in colorProperties)
                            {
                                if (lighting.IgnoreSourceTint)
                                    break;
                                if (!material.HasProperty(propertyId))
                                    continue;
                                albedoTint = material.GetColor(propertyId);
                                break;
                            }
                            var renderQueue = material.renderQueue;
                    var alphaClip = isFoliage || sourceAlphaClip;
                            var transparent = !isFoliage && material.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT");
                            var surfaceId = Shader.PropertyToID("_Surface");
                            var surface = isFoliage ? 0f : (material.HasProperty(surfaceId) ? material.GetFloat(surfaceId) : 0f);
                            var cullId = Shader.PropertyToID("_Cull");
                            var cull = isFoliage ? 0f : (material.HasProperty(cullId) ? material.GetFloat(cullId) : 2f);

                            var useGameFoliage = gameFoliageShader != null && rootIndex >= sceneRootCount &&
                                material.name.IndexOf("leaf", StringComparison.OrdinalIgnoreCase) >= 0;
                            var replacementShader = useGameFoliage ? gameFoliageShader :
                                ((isFoliage || lighting.RealtimeMapShadows) && litFoliageShader != null ? litFoliageShader : unlitShader);
                            material.shader = replacementShader;
                            if (texture != null)
                            {
                                foreach (var propertyId in new[] { Shader.PropertyToID("_BaseMap"), Shader.PropertyToID("_BaseColorMap"), Shader.PropertyToID("_MainTex") })
                                    if (material.HasProperty(propertyId))
                                        material.SetTexture(propertyId, texture);
                            }
                            var brightness = lighting.AlbedoBrightness;
                            var boostedTint = new Color(albedoTint.r * brightness, albedoTint.g * brightness, albedoTint.b * brightness, albedoTint.a);
                            foreach (var propertyId in new[] { Shader.PropertyToID("_BaseColor"), Shader.PropertyToID("_Color") })
                                if (material.HasProperty(propertyId))
                                    material.SetColor(propertyId, boostedTint);
                            if (material.HasProperty(surfaceId))
                                material.SetFloat(surfaceId, surface);
                            if (material.HasProperty(cullId))
                                material.SetFloat(cullId, cull);
                            if (useGameFoliage)
                            {
                                foreach (var propertyId in new[] { Shader.PropertyToID("_HealthyColor"), Shader.PropertyToID("_DryColor") })
                                    if (material.HasProperty(propertyId)) material.SetColor(propertyId, boostedTint);
                                var tilingId = Shader.PropertyToID("_Tiling_and_Offset");
                                if (material.HasProperty(tilingId)) material.SetVector(tilingId, new Vector4(1f, 1f, 0f, 0f));
                                var impactId = Shader.PropertyToID("_ImpactResponse");
                                if (material.HasProperty(impactId)) material.SetFloat(impactId, 1f);
                                try { material.enableInstancing = true; }
                                catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not enable game foliage instancing: {ex.Message}"); }
                                Plugin.LogSource.LogInfo($"Using DGM foliage shader for '{material.name}' with imported leaf atlas.");
                            }
                            if (replacementShader == litFoliageShader && litFoliageShader != null)
                            {
                                // Do not carry shader-specific PBR state from the source shader.
                                var smoothnessId = Shader.PropertyToID("_Smoothness");
                                var metallicId = Shader.PropertyToID("_Metallic");
                                if (material.HasProperty(smoothnessId)) material.SetFloat(smoothnessId, 0f);
                                if (material.HasProperty(metallicId)) material.SetFloat(metallicId, 0f);
                                material.DisableKeyword("_NORMALMAP");
                                material.DisableKeyword("_METALLICSPECGLOSSMAP");
                                material.DisableKeyword("_OCCLUSIONMAP");
                                if (lighting.RealtimeMapShadows && rootIndex >= sceneRootCount)
                                {
                                    try { material.enableInstancing = true; }
                                    catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not enable tree material instancing on '{material.name}': {ex.Message}"); }
                                }
                                if (isFoliage) Plugin.LogSource.LogInfo($"Using lit cutout shader '{replacementShader.name}' for foliage material '{material.name}'.");
                            }
                            if (alphaClip)
                            {
                                var alphaClipId = Shader.PropertyToID("_AlphaClip");
                                var cutoffId = Shader.PropertyToID("_Cutoff");
                                var gameCutoffId = Shader.PropertyToID("_AlphaCutoff");
                                if (material.HasProperty(alphaClipId)) material.SetFloat(alphaClipId, 1f);
                                if (isFoliage && material.HasProperty(cutoffId)) material.SetFloat(cutoffId, 0.35f);
                                if (isFoliage && material.HasProperty(gameCutoffId)) material.SetFloat(gameCutoffId, 0.35f);
                                material.EnableKeyword("_ALPHATEST_ON");
                            }
                            if (transparent)
                                material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                            else if (isFoliage)
                                material.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                            material.renderQueue = isFoliage ? 2450 : renderQueue;
                            if (lighting.RealtimeMapShadows && !transparent)
                            {
                                try
                                {
                                    if (material.FindPass("ShadowCaster") >= 0)
                                        material.SetShaderPassEnabled("ShadowCaster", true);
                                }
                                catch (Exception ex) { Plugin.LogSource.LogDebug($"Could not enable shadow pass for '{material.name}': {ex.Message}"); }
                            }
                            albedoOnlyMaterialCount++;
                            continue;
                        }
                        catch (Exception ex)
                        {
                            if (!albedoConversionWarningLogged)
                            {
                                Plugin.LogSource.LogWarning($"Could not convert imported map materials to albedo-only rendering: {ex.Message}");
                                albedoConversionWarningLogged = true;
                            }
                        }
                    }

                    if (shader != null && shader.isSupported && !lighting.ForceFallbackMaterials)
                    {
                        // Supported source shaders may still be compiled against a
                        // different URP lighting ABI. Port this known PBR family;
                        // explicit unlit/fallback modes retain their existing behavior.
                        if (!lighting.ForceUnlitMaterials)
                        {
                            if (ImportedLitMaterials.TryMigrate(material, nativeLitShader, out var migration))
                            {
                                nativeLitMaterialCount++;
                                if (nativeLitExamples.Count < 8) nativeLitExamples.Add(migration);
                            }
                            else if (migration != null && nativeLitWarningCount++ < 3)
                                Plugin.LogSource.LogWarning(migration);
                        }
                        continue;
                    }

                    if (shader == null || !shader.isSupported)
                        unsupportedMaterialCount++;
                    if (fallbackShader == null)
                        continue;

                    var tint = Color.white;
                    var hasTint = false;
                    foreach (var propertyId in colorProperties)
                    {
                        if (!material.HasProperty(propertyId))
                            continue;
                        tint = material.GetColor(propertyId);
                        hasTint = true;
                        break;
                    }

                    var fallbackRenderQueue = material.renderQueue;
                    var fallbackAlphaClip = material.IsKeywordEnabled("_ALPHATEST_ON");
                    var fallbackTransparent = material.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT");
                    var fallbackSurfaceId = Shader.PropertyToID("_Surface");
                    var fallbackSurface = material.HasProperty(fallbackSurfaceId) ? material.GetFloat(fallbackSurfaceId) : 0f;
                    var fallbackCullId = Shader.PropertyToID("_Cull");
                    var fallbackCull = material.HasProperty(fallbackCullId) ? material.GetFloat(fallbackCullId) : 2f;
                    var fallbackCutoffId = Shader.PropertyToID("_Cutoff");
                    var fallbackCutoff = material.HasProperty(fallbackCutoffId) ? material.GetFloat(fallbackCutoffId) : 0.5f;

                    material.shader = fallbackShader;
                    if (texture != null)
                    {
                        foreach (var propertyId in new[] { Shader.PropertyToID("_BaseMap"), Shader.PropertyToID("_MainTex") })
                            if (material.HasProperty(propertyId))
                                material.SetTexture(propertyId, texture);
                    }
                    if (hasTint)
                    {
                        foreach (var propertyId in new[] { Shader.PropertyToID("_BaseColor"), Shader.PropertyToID("_Color") })
                            if (material.HasProperty(propertyId))
                                material.SetColor(propertyId, tint);
                    }
                    if (material.HasProperty(fallbackSurfaceId))
                        material.SetFloat(fallbackSurfaceId, fallbackTransparent ? 1f : fallbackSurface);
                    if (material.HasProperty(fallbackCullId))
                        material.SetFloat(fallbackCullId, fallbackCull);
                    if (material.HasProperty(fallbackCutoffId))
                        material.SetFloat(fallbackCutoffId, fallbackCutoff);
                    if (fallbackAlphaClip)
                        material.EnableKeyword("_ALPHATEST_ON");
                    if (fallbackTransparent)
                        material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    material.renderQueue = fallbackRenderQueue;
                    repairedMaterialCount++;
                }
            }
        }

        foreach (var entry in texturelessMaterialUses
            .Where(entry => entry.Value.RendererCount > 1)
            .OrderBy(entry => entry.Value.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxTexturelessMaterialUsageLogs))
        {
            var usage = entry.Value;
            var omittedCount = usage.RendererCount - usage.RendererPaths.Count;
            var omitted = omittedCount > 0 ? $"; {omittedCount} additional renderer(s) omitted" : string.Empty;
            Plugin.LogSource.LogInfo($"Imported material '{usage.Name}' has no discovered color texture and is used by {usage.RendererCount} renderers: {string.Join(" || ", usage.RendererPaths)}{omitted}.");
        }

        if (lighting.RepairTerrainMaterials)
        {
            for (var rootIndex = 0; rootIndex < roots.Length; rootIndex++)
            {
                if (roots[rootIndex] == null)
                    continue;
                var terrains = roots[rootIndex].GetComponentsInChildren<Terrain>(true);
                for (var i = 0; i < terrains.Length; i++)
                {
                    var terrain = terrains[i];
                    if (terrain == null || terrain.terrainData == null)
                        continue;
                    try { UnityMember.Call(terrain, "Flush"); UnityMember.Call(terrain.terrainData, "RefreshPrototypes"); }
                    catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not refresh terrain prototypes for '{terrain.name}': {ex.Message}"); }
                }
            }
        }

        // Diagnostic: what the materials became after the repair pass. If this still reports
        // InternalErrorShader, the fallback assignment did not stick to the material being rendered.
        var postRepairShaderCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var postRoot = 0; postRoot < roots.Length; postRoot++)
        {
            if (roots[postRoot] == null)
                continue;
            var postRenderers = roots[postRoot].GetComponentsInChildren<Renderer>(true);
            foreach (var postRenderer in postRenderers)
            {
                if (postRenderer == null)
                    continue;
                foreach (var postMaterial in postRenderer.sharedMaterials)
                {
                    if (postMaterial == null)
                        continue;
                    var postName = postMaterial.shader == null ? "<missing>" : postMaterial.shader.name;
                    postRepairShaderCounts[postName] = postRepairShaderCounts.TryGetValue(postName, out var postCount) ? postCount + 1 : 1;
                }
            }
        }
        var postRepairSummary = string.Join(", ", postRepairShaderCounts.OrderByDescending(entry => entry.Value).Select(entry => $"{entry.Key} ({entry.Value})"));
        Plugin.LogSource.LogInfo($"Imported map post-repair shader census for '{courseName}': {postRepairSummary}");

        var activeLightmapSummary = activeLightmapCount < 0
            ? (lighting.PreserveLightmaps ? "preserved; not inspected" : "unavailable")
            : activeLightmapCount.ToString();
        var summary = string.Join(
            "; ",
            shaderCounts.OrderByDescending(entry => entry.Value).Take(12).Select(entry => $"{entry.Key} ({entry.Value})"));
        Plugin.LogSource.LogInfo(
            $"Imported map render scan for '{courseName}': {rendererCount} renderers, {materialCount} materials, " +
            $"{texturedMaterialCount} with texture maps, {unsupportedMaterialCount} unsupported shaders, " +
            $"{repairedMaterialCount} repaired, {albedoOnlyMaterialCount} rendered albedo-only; native Lit migrations={nativeLitMaterialCount}, examples={string.Join(" || ", nativeLitExamples)}; water tiles dressed on local levels={waterTileMaterialCount}, examples={string.Join(" || ", waterTileExamples)}; game-water migrations={gameWaterMaterialCount}, examples={string.Join(" || ", gameWaterExamples)}; debug-hidden water renderers={hiddenWaterDebugCount}, debug-kept Lit water materials={keptLitWaterDebugCount}; found lightmaps on {lightmappedRendererCount} renderers, cleared {clearedLightmapCount}, preserved={lighting.PreserveLightmaps}; " +
            $"active lightmap data={activeLightmapSummary}, renderers with out-of-range baked/realtime indices={invalidLightmapRendererCount}, repaired invalid indices={repairedInvalidLightmapRendererCount}, examples={string.Join(" || ", invalidLightmapExamples)}; " +
            $"widened non-batched mesh renderer bounds={widenedRendererBoundsCount}, examples={string.Join(" || ", widenedRendererBoundsExamples)}; " +
            $"static-batch renderer bounds repairs skipped={skippedStaticBatchBoundsCount}, examples={string.Join(" || ", skippedStaticBatchBoundsExamples)}; " +
            $"directional lights={directionalLightCount}; point lights={pointLightCount}; spot lights={spotLightCount}; adjusted point/spot lights={adjustedLocalLightCount} (intensity x{lighting.LocalLightIntensityMultiplier:F2}); local-light examples={string.Join(" || ", localLightExamples)}; disabled imported cameras={disabledCameraCount}; shadow renderers={shadowRendererCount}; preserved particle materials={preservedParticleCount}; hidden particle renderers={hiddenParticleCount}; hidden dedicated light fixtures={hiddenFixtureCount}; hidden incompatible volumetric light renderers={hiddenLightVolumeCount}; hidden source sky meshes={hiddenSkyboxMeshCount}; shaders: {summary}; " +
            $"shader variant coverage={(pinnedVariants == null ? "not checked (the map ships no shader-variants.json)" : $"{materialCount - variantUncoveredCount} of {materialCount} materials covered, {variantUncoveredCount} with no compiled variant, examples={string.Join(" || ", variantExamples)}")}; " +
            $"magenta-tinted materials={magentaTintCount}, examples={string.Join(" || ", magentaTintExamples)}");

        if (lighting.PreferBaseCourseSun && baseSun != null && baseSun.enabled && baseSun.gameObject.activeInHierarchy)
        {
            foreach (var light in importedDirectionalLights)
            {
                try
                {
                    var id = light.GetInstanceID();
                    if (!ShadowLightSnapshots.ContainsKey(id)) ShadowLightSnapshots[id] = new ShadowLightSnapshot(light);
                    light.enabled = false;
                }
                catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not disable an imported directional light: {ex.Message}"); }
            }
            importedSun = baseSun;
            Plugin.LogSource.LogInfo($"Using base-course sun '{baseSun.name}' instead of {importedDirectionalLights.Count} imported directional light(s).");
        }
        else if (lighting.PreferBaseCourseSun)
            Plugin.LogSource.LogWarning($"No active base-course sun found for '{courseName}'; keeping its imported lighting.");

        if (lighting.RealtimeMapShadows && importedSun != null)
        {
            try
            {
                var id = importedSun.GetInstanceID();
                if (!ShadowLightSnapshots.ContainsKey(id)) ShadowLightSnapshots[id] = new ShadowLightSnapshot(importedSun);
                if (!HasSunSnapshot) { OriginalSun = RenderSettings.sun; HasSunSnapshot = true; }
                UnityMember.Set(importedSun, "shadows", LightShadows.Soft);
                if (importedSun.shadowStrength <= 0f) importedSun.shadowStrength = 1f;
                RenderSettings.sun = importedSun;
                try
                {
                    var baking = importedSun.bakingOutput;
                    baking.lightmapBakeType = LightmapBakeType.Realtime;
                    baking.isBaked = false;
                    UnityMember.Set(importedSun, "bakingOutput", baking);
                }
                catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not change the imported light bake mode: {ex.Message}"); }
                Plugin.LogSource.LogInfo($"Enabled realtime shadows on directional light '{importedSun.name}'.");
            }
            catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not enable imported directional light shadows: {ex.Message}"); }
        }

        if (directionalLightCount == 0 || lighting.SupplementLighting || lighting.RealtimeMapShadows)
        {
            if (!HasRenderSettingsSnapshot)
            {
                OriginalAmbientMode = RenderSettings.ambientMode;
                OriginalAmbientColor = UnityMember.GetStatic<Color>(typeof(RenderSettings), "ambientLight");
                OriginalAmbientIntensity = RenderSettings.ambientIntensity;
                HasRenderSettingsSnapshot = true;
            }
            RenderSettings.ambientMode = AmbientMode.Flat;
            var ambient = lighting.AmbientColor ?? new MapColorDefinition();
            UnityMember.SetStatic(typeof(RenderSettings), "ambientLight", new Color(ambient.R, ambient.G, ambient.B, 1f));
            RenderSettings.ambientIntensity = lighting.AmbientIntensity;
            Plugin.LogSource.LogInfo($"Applied imported-map ambient light for '{courseName}' (intensity {lighting.AmbientIntensity:F2}).");
        }

        if ((directionalLightCount == 0 && importedSun == null) || lighting.SupplementLighting)
        {
            var lightObject = new GameObject("DGM_ImportedMap_KeyLight");
            SceneManager.MoveGameObjectToScene(lightObject, scene);
            lightObject.transform.rotation = Quaternion.Euler(lighting.KeyLightPitchDegrees, lighting.KeyLightYawDegrees, 0f);
            var light = lightObject.AddComponent<Light>();
            UnityMember.Set(light, "type", LightType.Directional);
            var keyColor = lighting.KeyLightColor ?? new MapColorDefinition();
            light.color = new Color(keyColor.R, keyColor.G, keyColor.B, 1f);
            light.intensity = lighting.KeyLightIntensity;
            light.cullingMask = -1;
            UnityMember.Set(light, "shadows", directionalLightCount == 0 ? LightShadows.Soft : LightShadows.None);
            if (lighting.RealtimeMapShadows && directionalLightCount == 0)
            {
                try
                {
                    if (!HasSunSnapshot) { OriginalSun = RenderSettings.sun; HasSunSnapshot = true; }
                    RenderSettings.sun = light;
                }
                catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not set the imported map key light as sun: {ex.Message}"); }
            }
            TemporaryObjects.Add(lightObject);
            Plugin.LogSource.LogWarning(directionalLightCount == 0
                ? $"'{courseName}' has no active directional light; added a temporary DGM key light."
                : $"Added a DGM fill light and ambient lighting to '{courseName}' alongside its {directionalLightCount} imported directional light(s).");
        }

        if (lighting.SuppressedEmissionTextures?.Count > 0)
        {
            var count = 0;
            foreach (var material in emissionCandidates)
                if (ImportedEmissionFilter.TrySuppress(material, lighting.SuppressedEmissionTextures, message => Plugin.LogSource.LogWarning(message))) count++;
            Plugin.LogSource.LogInfo($"Suppressed emission on {count} materials in '{courseName}' using configured texture names.");
        }

        if ((unsupportedMaterialCount > 0 || lighting.ForceFallbackMaterials) && fallbackShader == null)
            Plugin.LogSource.LogWarning($"'{courseName}' needs fallback materials, but no compatible DGM fallback shader was found.");
        if (lighting.ForceUnlitMaterials && !useAlbedoOnly)
            Plugin.LogSource.LogWarning($"'{courseName}' requested albedo-only materials but DGM's URP Unlit shader is unavailable.");
        if (lighting.RealtimeMapShadows && litFoliageShader == null)
            Plugin.LogSource.LogWarning($"'{courseName}' requested lit shadow-receiving materials but DGM's URP Lit shader is unavailable.");
        if (lighting.RealtimeMapShadows)
        {
            ImportedShadowDiagnostics.Log(importedSun);
            ImportedShadowDiagnostics.LogSceneLayers(importedSun, renderRoots, sceneRootCount);
        }
    }

    private static int ApplyImportedLocalLightIntensity(Scene scene, string courseName, MapLightingDefinition lighting)
    {
        if (lighting == null || (Mathf.Approximately(lighting.LocalLightIntensityMultiplier, 1f) && !(lighting.SuppressedLightRoots?.Count > 0)))
            return 0;

        var adjustedCount = 0;
        var suppressedCount = 0;
        Il2CppReferenceArray<GameObject> roots;
        try
        {
            roots = scene.GetRootGameObjects();
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"Could not enumerate imported lights in '{courseName}': {ex.Message}");
            return 0;
        }

        for (var rootIndex = 0; rootIndex < roots.Length; rootIndex++)
        {
            var root = roots[rootIndex];
            if (root == null)
                continue;

            Il2CppArrayBase<Light> lights;
            try
            {
                lights = root.GetComponentsInChildren<Light>(true);
            }
            catch (Exception ex)
            {
                Plugin.LogSource.LogWarning($"Could not enumerate lights below imported root '{root.name}' in '{courseName}': {ex.Message}");
                continue;
            }

            for (var lightIndex = 0; lightIndex < lights.Length; lightIndex++)
            {
                var light = lights[lightIndex];
                if (light == null || light.type == LightType.Directional)
                    continue;

                try
                {
                    var lightId = light.GetInstanceID();
                    if (!ShadowLightSnapshots.TryGetValue(lightId, out var snapshot))
                    {
                        snapshot = new ShadowLightSnapshot(light);
                        ShadowLightSnapshots[lightId] = snapshot;
                    }
                    var suppressed = lighting.SuppressedLightRoots?.Count > 0 &&
                        ImportedLightPathPolicy.IsSuppressed(DescribeTransformPath(light.transform), lighting.SuppressedLightRoots);
                    light.intensity = suppressed ? 0f : snapshot.Intensity * lighting.LocalLightIntensityMultiplier;
                    if (suppressed) suppressedCount++;
                    adjustedCount++;
                }
                catch (Exception ex)
                {
                    Plugin.LogSource.LogWarning($"Could not adjust imported local light '{light.name}' in '{courseName}': {ex.Message}");
                }
            }
        }

        Plugin.LogSource.LogInfo($"Applied imported light settings in '{courseName}': adjusted {adjustedCount} non-directional light(s), suppressed {suppressedCount} under configured roots, other intensity x{lighting.LocalLightIntensityMultiplier:F2}.");
        return adjustedCount;
    }

    // The texture slots an imported material may sample, by name as well as id, so a log line can say
    // which slot arrived empty rather than a number.
    private static readonly Dictionary<int, string> TextureSlotNames = new()
    {
        { Shader.PropertyToID("_BaseMap"), "_BaseMap" },
        { Shader.PropertyToID("_MainTex"), "_MainTex" },
        { Shader.PropertyToID("_BaseColorMap"), "_BaseColorMap" },
        { Shader.PropertyToID("_ColorMap"), "_ColorMap" },
        { Shader.PropertyToID("_Albedo"), "_Albedo" },
        { Shader.PropertyToID("_AlbedoMap"), "_AlbedoMap" },
        { Shader.PropertyToID("_BaseColorTexture"), "_BaseColorTexture" },
        { Shader.PropertyToID("_BaseColorTex"), "_BaseColorTex" },
        { Shader.PropertyToID("_DiffuseMap"), "_DiffuseMap" },
        { Shader.PropertyToID("_Diffuse"), "_Diffuse" },
    };

    /// <summary>Texture slots this material declares but leaves empty - the magenta-fill condition.</summary>
    private static List<string> EmptyTextureSlots(Material material, int[] textureProperties)
    {
        var empty = new List<string>();
        foreach (var propertyId in textureProperties)
        {
            if (!material.HasProperty(propertyId))
                continue;
            if (material.GetTexture(propertyId) == null)
                empty.Add(TextureSlotNames.TryGetValue(propertyId, out var name) ? name : $"slot {propertyId}");
        }
        return empty;
    }

    private static void LogImportedTextMeshReferences(Scene scene, string courseName)
    {
        try
        {
            var roots = scene.GetRootGameObjects();
            var componentCount = 0;
            var nullFontCount = 0;
            var nullMaterialCount = 0;
            var nullAtlasCount = 0;
            var examples = new List<string>();

            for (var rootIndex = 0; roots != null && rootIndex < roots.Length; rootIndex++)
            {
                var root = roots[rootIndex];
                if (root == null)
                    continue;

                var textMeshes = root.GetComponentsInChildren<TMP_Text>(true);
                for (var i = 0; textMeshes != null && i < textMeshes.Length; i++)
                {
                    var textMesh = textMeshes[i];
                    if (textMesh == null)
                        continue;

                    componentCount++;
                    var font = textMesh.font;
                    var sharedMaterial = font == null ? null : textMesh.fontSharedMaterial;
                    var atlas = font == null ? null : font.atlasTexture;
                    if (font == null)
                        nullFontCount++;
                    if (font != null && sharedMaterial == null)
                        nullMaterialCount++;
                    if (font != null && atlas == null)
                        nullAtlasCount++;

                    if ((font != null && sharedMaterial != null && atlas != null) || examples.Count >= 32)
                        continue;

                    var fontName = font == null ? "<null>" : font.name;
                    var materialName = sharedMaterial == null ? "<null>" : sharedMaterial.name;
                    examples.Add($"{DescribeImportedTransform(textMesh.transform)}|font={fontName}|material={materialName}|atlas={(atlas == null ? "<null>" : atlas.name)}");
                }
            }

            Plugin.LogSource.LogInfo($"Imported TextMeshPro reference scan for '{courseName}': components={componentCount}, nullFont={nullFontCount}, nullSharedMaterial={nullMaterialCount}, nullAtlas={nullAtlasCount}; incomplete examples={string.Join(" || ", examples)}.");
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogDebug($"Could not inspect imported TextMeshPro references for '{courseName}': {ex.Message}");
        }
    }

    private static string DescribeImportedTransform(Transform transform)
    {
        var names = new Stack<string>();
        for (var current = transform; current != null; current = current.parent)
            names.Push(current.name);
        return string.Join("/", names);
    }

    private static Dictionary<string, Texture> BuildSiblingTextureAliases(List<GameObject> roots, int[] textureProperties)
    {
        var aliases = new Dictionary<string, Texture>(StringComparer.OrdinalIgnoreCase);
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (root == null) continue;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                var materials = renderer.sharedMaterials;
                for (var materialIndex = 0; materials != null && materialIndex < materials.Length; materialIndex++)
                {
                    var material = materials[materialIndex];
                    if (material == null) continue;
                    var key = NormalizeSiblingMaterialName(material.name);
                    if (key.Length < 4 || ambiguous.Contains(key)) continue;

                    Texture texture = null;
                    foreach (var propertyId in textureProperties)
                    {
                        if (!material.HasProperty(propertyId)) continue;
                        texture = material.GetTexture(propertyId);
                        if (texture != null && !ImportedMaterialTextures.IsPlaceholderTexture(texture)) break;
                        texture = null;
                    }
                    texture ??= ImportedMaterialTextures.FindAdditional(material, false);
                    if (texture == null) continue;

                    if (aliases.TryGetValue(key, out var existing) && existing != texture)
                    {
                        aliases.Remove(key);
                        ambiguous.Add(key);
                    }
                    else
                        aliases[key] = texture;
                }
            }
        }
        if (aliases.Count > 0)
            Plugin.LogSource.LogInfo($"Built {aliases.Count} unambiguous texture aliases from matching imported materials.");
        return aliases;
    }

    private static string DescribeTransformPath(Transform transform)
    {
        try
        {
            var names = new List<string>();
            while (transform != null && names.Count < 32)
            {
                names.Add(transform.name);
                transform = transform.parent;
            }
            names.Reverse();
            return names.Count == 0 ? "<unknown>" : string.Join("/", names);
        }
        catch
        {
            return "<unavailable>";
        }
    }

    private static bool TryGetSiblingTexture(Material material, Dictionary<string, Texture> aliases, out Texture texture)
    {
        texture = null;
        if (material == null || aliases == null) return false;
        var key = NormalizeSiblingMaterialName(material.name);
        return key.Length >= 4 && aliases.TryGetValue(key, out texture) && texture != null;
    }

    private static string NormalizeSiblingMaterialName(string name)
    {
        var key = (name ?? string.Empty).Trim();
        var suffixStart = key.Length;
        while (suffixStart > 0 && char.IsDigit(key[suffixStart - 1])) suffixStart--;
        if (suffixStart < key.Length && suffixStart > 0 &&
            (char.IsWhiteSpace(key[suffixStart - 1]) || key[suffixStart - 1] == '.'))
            key = key.Substring(0, suffixStart - 1).TrimEnd();
        return key;
    }

    private static bool IsImportedSkyboxRenderer(Renderer renderer, Material[] materials = null)
    {
        if (renderer == null) return false;
        if (renderer.name.IndexOf("skybox", StringComparison.OrdinalIgnoreCase) >= 0 ||
            renderer.gameObject.name.IndexOf("skybox", StringComparison.OrdinalIgnoreCase) >= 0 ||
            renderer.name.IndexOf("sky dome", StringComparison.OrdinalIgnoreCase) >= 0 ||
            renderer.gameObject.name.IndexOf("sky dome", StringComparison.OrdinalIgnoreCase) >= 0)
            return true;
        materials ??= renderer.sharedMaterials;
        for (var i = 0; materials != null && i < materials.Length; i++)
        {
            var material = materials[i];
            if (material == null) continue;
            var shaderName = material.shader == null ? "" : material.shader.name;
            if (material.name.IndexOf("customskybox", StringComparison.OrdinalIgnoreCase) >= 0 ||
                shaderName.IndexOf("skybox", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        return false;
    }

    private static void AddTerrainAssets(Scene scene, Il2CppReferenceArray<GameObject> roots, List<GameObject> renderRoots, HashSet<int> renderRootIds, MapLightingDefinition lighting)
    {
        var terrainShader = FindCompatibleTerrainShader(scene);
        var initialRootCount = renderRoots.Count;

        for (var rootIndex = 0; rootIndex < roots.Length; rootIndex++)
        {
            var root = roots[rootIndex];
            if (root == null)
                continue;
            var terrains = root.GetComponentsInChildren<Terrain>(true);
            for (var i = 0; i < terrains.Length; i++)
            {
                var terrain = terrains[i];
                if (terrain == null || terrain.terrainData == null)
                    continue;

                if (lighting.RealtimeMapShadows)
                {
                    try
                    {
                        var terrainId = terrain.GetInstanceID();
                        if (!TerrainShadowSnapshots.ContainsKey(terrainId)) TerrainShadowSnapshots[terrainId] = new TerrainShadowSnapshot(terrain);
                        UnityMember.Set(terrain, "shadowCastingMode", ShadowCastingMode.On);
                        Plugin.LogSource.LogInfo($"Enabled tree/terrain shadow casting on '{terrain.name}' (previous={TerrainShadowSnapshots[terrainId].CastingMode}).");
                    }
                    catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not enable terrain shadow casting: {ex.Message}"); }
                }

                if (!lighting.PreserveLightmaps)
                {
                    try
                    {
                        var terrainId = terrain.GetInstanceID();
                        if (!TerrainLightmapSnapshots.ContainsKey(terrainId)) TerrainLightmapSnapshots[terrainId] = new TerrainLightmapSnapshot(terrain);
                        var snapshot = TerrainLightmapSnapshots[terrainId];
                        UnityMember.Set(terrain, "lightmapIndex", -1);
                        UnityMember.Set(terrain, "realtimeLightmapIndex", -1);
                        Plugin.LogSource.LogInfo($"Cleared imported terrain lightmaps on '{terrain.name}' (previous={snapshot.LightmapIndex}/{snapshot.RealtimeLightmapIndex}).");
                    }
                    catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not clear imported terrain lightmaps: {ex.Message}"); }
                }

                var data = terrain.terrainData;
                var treeCount = 0;
                var detailCount = 0;
                try
                {
                    var trees = data.treePrototypes;
                    treeCount = trees == null ? 0 : trees.Length;
                    for (var treeIndex = 0; treeIndex < treeCount; treeIndex++)
                    {
                        var prefab = trees[treeIndex] == null ? null : trees[treeIndex].prefab;
                        if (prefab != null && renderRootIds.Add(prefab.GetInstanceID()))
                        {
                            renderRoots.Add(prefab);
                            if (lighting.ForceTreeMeshLods)
                                RepairTreeMeshLods(prefab);
                        }
                    }
                    if (lighting.GenerateTreeCanopyColliders)
                        Plugin.LogSource.LogWarning("Experimental canopy collision is temporarily disabled after an IL2CPP crash; existing map collision remains active.");
                    if (lighting.ExperimentalFoliageInteractions)
                        ImportedFoliageInteraction.AddTerrain(terrain, trees);
                }
                catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not inspect trees for terrain '{terrain.name}': {ex.Message}"); }

                if (lighting.ForceTreeMeshLods)
                {
                    try
                    {
                        var snapshot = new TerrainTreeSnapshot(terrain);
                        TerrainTreeSnapshots[terrain.GetInstanceID()] = snapshot;
                        UnityMember.Set(terrain, "treeBillboardDistance", Mathf.Max(UnityMember.Get<float> (terrain, "treeDistance"), snapshot.BillboardDistance));
                        UnityMember.Set(terrain, "treeMaximumFullLODCount", Mathf.Max(snapshot.MaximumFullLodCount, 5000));
                        UnityMember.Set(terrain, "treeCrossFadeLength", 0f);
                        Plugin.LogSource.LogInfo($"Set terrain '{terrain.name}' to use tree meshes to its tree draw distance ({UnityMember.Get<float> (terrain, "treeDistance"):F1}).");
                    }
                    catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not adjust terrain tree distances for '{terrain.name}': {ex.Message}"); }
                }

                try
                {
                    var details = data.detailPrototypes;
                    detailCount = details == null ? 0 : details.Length;
                    for (var detailIndex = 0; detailIndex < detailCount; detailIndex++)
                    {
                        var prefab = details[detailIndex] == null ? null : details[detailIndex].prototype;
                        if (prefab != null && renderRootIds.Add(prefab.GetInstanceID()))
                            renderRoots.Add(prefab);
                    }
                    if (lighting.RepairTerrainTextureDetails && details != null)
                        RepairTerrainTextureDetails(scene, data, details);
                }
                catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not inspect details for terrain '{terrain.name}': {ex.Message}"); }

                try
                {
                    var previousMaterial = terrain.materialTemplate;
                    // A fresh material instance carries no splat or detail textures: replacing a
                    // terrain material that already uses the compatible shader would render the
                    // whole terrain black. Swap only when the original shader is the one being
                    // replaced; otherwise keep the map's own material exactly as authored.
                    if (terrainShader != null && (previousMaterial == null || previousMaterial.shader == null || previousMaterial.shader.name != terrainShader.name))
                    {
                        var replacement = new Material(terrainShader) { name = "DGM_Imported_Terrain" };
                        terrain.materialTemplate = replacement;
                        TerrainMaterialSnapshots[terrain.GetInstanceID()] = new TerrainMaterialSnapshot(terrain, previousMaterial);
                        TemporaryMaterials.Add(replacement);
                    }
                    Plugin.LogSource.LogInfo($"Imported terrain '{terrain.name}': tree prototypes={treeCount}, detail prototypes={detailCount}, original shader='{(previousMaterial == null || previousMaterial.shader == null ? "<default>" : previousMaterial.shader.name)}', replacement='{(terrainShader == null ? "<unavailable>" : (previousMaterial != null && previousMaterial.shader != null && previousMaterial.shader.name == terrainShader.name ? "kept (already compatible)" : terrainShader.name))}'.");
                }
                catch (Exception ex)
                {
                    Plugin.LogSource.LogWarning($"Could not fully repair imported terrain '{terrain.name}': {ex.Message}");
                }
            }
        }
        Plugin.LogSource.LogInfo($"Collected {renderRoots.Count - initialRootCount} imported terrain tree/detail prefab root(s) for material repair.");
    }

    private static void RepairTreeMeshLods(GameObject prefab)
    {
        var groups = prefab.GetComponentsInChildren<LODGroup>(true);
        var repairedGroups = 0;
        for (var groupIndex = 0; groupIndex < groups.Length; groupIndex++)
        {
            var group = groups[groupIndex];
            if (group == null)
                continue;
            try
            {
                var originalLods = group.GetLODs();
                if (originalLods == null || originalLods.Length == 0)
                    continue;
                var retained = new List<LOD>();
                var removedBillboard = false;
                for (var lodIndex = 0; lodIndex < originalLods.Length; lodIndex++)
                {
                    var sourceLod = originalLods[lodIndex];
                    if (sourceLod == null || sourceLod.renderers == null)
                        continue;
                    var meshes = new List<Renderer>();
                    var renderers = sourceLod.renderers;
                    for (var rendererIndex = 0; rendererIndex < renderers.Length; rendererIndex++)
                    {
                        var renderer = renderers[rendererIndex];
                        if (renderer == null)
                            continue;
                        if (IsTreeBillboardRenderer(renderer))
                            removedBillboard = true;
                        else
                            meshes.Add(renderer);
                    }
                    if (meshes.Count == 0)
                        continue;
                    var meshArray = new Il2CppReferenceArray<Renderer>(meshes.Count);
                    for (var i = 0; i < meshes.Count; i++) meshArray[i] = meshes[i];
                    retained.Add(new LOD
                    {
                        screenRelativeTransitionHeight = sourceLod.screenRelativeTransitionHeight,
                        fadeTransitionWidth = 0f,
                        renderers = meshArray
                    });
                }

                if (!removedBillboard || retained.Count == 0)
                    continue;
                retained[retained.Count - 1].screenRelativeTransitionHeight = 0.0001f;
                var replacements = new Il2CppReferenceArray<LOD>(retained.Count);
                for (var i = 0; i < retained.Count; i++) replacements[i] = retained[i];
                TreeLodSnapshots[group.GetInstanceID()] = new TreeLodSnapshot(group, originalLods);
                UnityMember.Call(group, "SetLODs", replacements);
                UnityMember.Set(group, "lastLODBillboard", false);
                UnityMember.Set(group, "animateCrossFading", false);
                UnityMember.Set(group, "fadeMode", LODFadeMode.None);
                UnityMember.Call(group, "RecalculateBounds");
                repairedGroups++;
            }
            catch (Exception ex)
            {
                Plugin.LogSource.LogWarning($"Could not replace billboard LODs in '{prefab.name}': {ex.Message}");
            }
        }

        var allRenderers = prefab.GetComponentsInChildren<Renderer>(true);
        var hidden = 0;
        for (var i = 0; i < allRenderers.Length; i++)
        {
            var renderer = allRenderers[i];
            if (renderer == null || !IsTreeBillboardRenderer(renderer))
                continue;
            var id = renderer.GetInstanceID();
            if (!RendererSnapshots.ContainsKey(id))
                RendererSnapshots[id] = new RendererSnapshot(renderer, renderer.enabled);
            renderer.enabled = false;
            hidden++;
        }
        Plugin.LogSource.LogInfo($"Tree prefab '{prefab.name}': repaired {repairedGroups} LOD group(s), hid {hidden} incompatible billboard renderer(s).");
    }

    private static bool IsTreeBillboardRenderer(Renderer renderer)
    {
        var materials = renderer == null ? null : renderer.sharedMaterials;
        if (materials == null)
            return false;
        for (var i = 0; i < materials.Length; i++)
        {
            var material = materials[i];
            if (material == null)
                continue;
            var shaderName = material.shader == null ? "" : material.shader.name;
            if (material.name.IndexOf("billboard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                shaderName.EndsWith("/Bil", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // Rebuild texture-based terrain details (grass) as instanced cutout meshes, in place.
    //
    // TerrainData.detailPrototypes has no setter in this build's interop, so the old approach
    // (building a replacement array and assigning it) cannot run. But this build does answer the
    // DetailPrototype backing fields - m_Prototype, m_UsePrototypeMesh, m_RenderMode,
    // m_UseInstancing, m_HealthyColor, m_DryColor and the size/noise fields - through their
    // generated set_m_* accessors, resolved by name through UnityMember. Mutating the prototype
    // the bundle shipped therefore needs no array assignment at all: flip the fields that turn a
    // texture detail into a mesh prototype, and keep every other field exactly as authored.
    // Each prototype's original values are snapshotted first and written back at cleanup, so the
    // bundle's detail state is restored when the imported round ends. There is no
    // TerrainData.RefreshPrototypes in this build either, so the write-back is the restore.
    private static void RepairTerrainTextureDetails(Scene scene, TerrainData data, Il2CppReferenceArray<DetailPrototype> originals)
    {
        if (TerrainDetailSnapshots.ContainsKey(data.GetInstanceID()))
            return;
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        var useLitCutout = shader != null && shader.isSupported;
        if (!useLitCutout)
        {
            shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader != null && shader.isSupported)
                Plugin.LogSource.LogWarning("URP Lit is unavailable for terrain detail cutouts; falling back to URP Unlit, which may not preserve some source foliage alpha masks.");
        }
        if (shader == null || !shader.isSupported)
        {
            Plugin.LogSource.LogWarning("Cannot repair texture-based terrain details because neither URP Lit nor URP Unlit is available.");
            return;
        }

        Mesh grassMesh = null;
        var converted = 0;
        var snapshots = new List<TerrainDetailPrototypeSnapshot>();
        for (var i = 0; i < originals.Length; i++)
        {
            var source = originals[i];
            if (source == null)
                continue;
            try
            {
                if (source.usePrototypeMesh)
                {
                    Plugin.LogSource.LogInfo($"Terrain detail {i} already uses a mesh prefab and is included in prefab material repair.");
                    continue;
                }
                // No public prototypeTexture getter is generated; m_PrototypeTexture is the
                // generated backing field (see the m_* probe in the method comment).
                var texture = UnityMember.Get<Texture2D>(source, "m_PrototypeTexture");
                if (texture == null)
                {
                    Plugin.LogSource.LogWarning($"Terrain detail {i} has no texture or mesh to repair.");
                    continue;
                }
                if (grassMesh == null)
                    grassMesh = CreateTerrainGrassMesh();
                if (grassMesh == null)
                {
                    Plugin.LogSource.LogWarning($"Terrain detail {i} could not be rebuilt: the cutout mesh was not created.");
                    continue;
                }
                var material = CreateTerrainDetailMaterial(shader, texture, i);
                if (material == null)
                {
                    Plugin.LogSource.LogWarning($"Terrain detail {i} could not be rebuilt: the cutout material was not created.");
                    continue;
                }
                var prefab = new GameObject($"DGM_TerrainDetailPrefab_{i}");
                SceneManager.MoveGameObjectToScene(prefab, scene);
                TemporaryObjects.Add(prefab);
                prefab.AddComponent<MeshFilter>().sharedMesh = grassMesh;
                prefab.AddComponent<MeshRenderer>().sharedMaterial = material;
                prefab.SetActive(false);

                var snapshot = new TerrainDetailPrototypeSnapshot(source);
                if (!snapshot.Captured)
                {
                    Plugin.LogSource.LogWarning($"Terrain detail {i} could not be snapshotted before rebuilding, so it was left as shipped.");
                    continue;
                }
                snapshots.Add(snapshot);
                var ok = UnityMember.Set(source, "m_Prototype", prefab) &&
                         UnityMember.Set(source, "m_UsePrototypeMesh", 1) &&
                         UnityMember.Set(source, "m_RenderMode", (int)DetailRenderMode.VertexLit) &&
                         UnityMember.Set(source, "m_UseInstancing", 1) &&
                         UnityMember.Set(source, "m_HealthyColor", Color.white) &&
                         UnityMember.Set(source, "m_DryColor", Color.white);
                if (!ok)
                {
                    // A failed write may have left the prototype half-flipped; put it back
                    // before moving on so the detail stays as shipped.
                    snapshot.Restore();
                    Plugin.LogSource.LogWarning($"Terrain detail {i} could not be flipped to a mesh prototype; restored to its shipped state.");
                    continue;
                }
                converted++;
                Plugin.LogSource.LogInfo($"Rebuilt terrain texture detail {i} with '{texture.name}' as an instanced cutout mesh using {shader.name}.");
            }
            catch (Exception ex)
            {
                Plugin.LogSource.LogWarning($"Could not rebuild terrain texture detail {i}: {ex.Message}");
            }
        }

        if (converted == 0)
        {
            // Nothing was flipped successfully; put back any prototype a failed flip may
            // have half-moved. Prefabs/materials made for failed prototypes stay in the
            // temporary registries and are destroyed at cleanup.
            foreach (var snapshot in snapshots)
                snapshot.Restore();
            return;
        }
        TerrainDetailSnapshots[data.GetInstanceID()] = snapshots;
        Plugin.LogSource.LogInfo($"Rebuilt {converted} of {originals.Length} terrain detail prototype(s); existing mesh details were retained.");
    }

    private static Material CreateTerrainDetailMaterial(Shader shader, Texture2D texture, int index)
    {
        var material = new Material(shader) { name = $"DGM_TerrainDetail_{index}", renderQueue = 2450 };
        TemporaryMaterials.Add(material);
        try { material.enableInstancing = true; }
        catch (Exception ex) { Plugin.LogSource.LogWarning($"Could not enable detail material instancing: {ex.Message}"); }
        var baseMap = Shader.PropertyToID("_BaseMap");
        var mainTex = Shader.PropertyToID("_MainTex");
        if (material.HasProperty(baseMap)) material.SetTexture(baseMap, texture);
        if (material.HasProperty(mainTex)) material.SetTexture(mainTex, texture);
        var baseColor = Shader.PropertyToID("_BaseColor");
        if (material.HasProperty(baseColor)) material.SetColor(baseColor, Color.white);
        var metallic = Shader.PropertyToID("_Metallic");
        if (material.HasProperty(metallic)) material.SetFloat(metallic, 0f);
        var smoothness = Shader.PropertyToID("_Smoothness");
        if (material.HasProperty(smoothness)) material.SetFloat(smoothness, 0f);
        var surface = Shader.PropertyToID("_Surface");
        if (material.HasProperty(surface)) material.SetFloat(surface, 0f);
        var cutoff = Shader.PropertyToID("_Cutoff");
        if (material.HasProperty(cutoff)) material.SetFloat(cutoff, 0.35f);
        var alphaClip = Shader.PropertyToID("_AlphaClip");
        if (material.HasProperty(alphaClip)) material.SetFloat(alphaClip, 1f);
        var cull = Shader.PropertyToID("_Cull");
        if (material.HasProperty(cull)) material.SetFloat(cull, 0f);
        material.SetOverrideTag("RenderType", "TransparentCutout");
        material.EnableKeyword("_ALPHATEST_ON");
        return material;
    }

    private static Mesh CreateTerrainGrassMesh()
    {
        var mesh = new Mesh { name = "DGM_TerrainDetailCross" };
        var positions = new[]
        {
            new Vector3(-0.5f, 0f, 0f), new Vector3(0.5f, 0f, 0f), new Vector3(-0.5f, 1f, 0f), new Vector3(0.5f, 1f, 0f),
            new Vector3(0f, 0f, -0.5f), new Vector3(0f, 0f, 0.5f), new Vector3(0f, 1f, -0.5f), new Vector3(0f, 1f, 0.5f)
        };
        var uvs = new[]
        {
            new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f),
            new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f)
        };
        var indices = new[] { 0, 2, 1, 2, 3, 1, 4, 6, 5, 6, 7, 5 };
        var vertexArray = new Il2CppStructArray<Vector3>(positions.Length);
        var uvArray = new Il2CppStructArray<Vector2>(uvs.Length);
        var indexArray = new Il2CppStructArray<int>(indices.Length);
        for (var i = 0; i < positions.Length; i++) { vertexArray[i] = positions[i]; uvArray[i] = uvs[i]; }
        for (var i = 0; i < indices.Length; i++) indexArray[i] = indices[i];
        mesh.vertices = vertexArray;
        mesh.uv = uvArray;
        mesh.triangles = indexArray;
        mesh.RecalculateNormals();
        UnityMember.Call(mesh, "RecalculateBounds");
        TemporaryMeshes.Add(mesh);
        return mesh;
    }

    private static Shader FindCompatibleTerrainShader(Scene importedScene)
    {
        var shader = Shader.Find("Universal Render Pipeline/Terrain/Lit");
        if (shader != null && shader.isSupported)
            return shader;
        for (var sceneIndex = 0; sceneIndex < SceneManager.sceneCount; sceneIndex++)
        {
            var candidateScene = SceneManager.GetSceneAt(sceneIndex);
            if (!candidateScene.isLoaded || candidateScene.name == importedScene.name)
                continue;
            var roots = candidateScene.GetRootGameObjects();
            for (var rootIndex = 0; rootIndex < roots.Length; rootIndex++)
            {
                if (roots[rootIndex] == null)
                    continue;
                var terrains = roots[rootIndex].GetComponentsInChildren<Terrain>(true);
                for (var i = 0; i < terrains.Length; i++)
                {
                    var material = terrains[i] == null ? null : terrains[i].materialTemplate;
                    if (material != null && material.shader != null && material.shader.isSupported)
                        return material.shader;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Finds the water material the built-in course uses in the loaded scenes,
    /// preferring one on the game's water shader graph. The imported scene is
    /// excluded by handle; null means the base course exposes no water and the
    /// shader fallback stands in.
    /// </summary>
    private static Material FindBaseCourseWaterMaterial(Scene importedScene)
    {
        try
        {
            Material preferred = null;
            for (var sceneIndex = 0; sceneIndex < SceneManager.sceneCount; sceneIndex++)
            {
                var scene = SceneManager.GetSceneAt(sceneIndex);
                if (!scene.IsValid() || scene.handle == importedScene.handle)
                    continue;
                var sceneRoots = scene.GetRootGameObjects();
                for (var rootIndex = 0; rootIndex < sceneRoots.Length; rootIndex++)
                {
                    var root = sceneRoots[rootIndex];
                    if (root == null)
                        continue;
                    var renderers = root.GetComponentsInChildren<Renderer>(true);
                    for (var rendererIndex = 0; rendererIndex < renderers.Length; rendererIndex++)
                    {
                        var renderer = renderers[rendererIndex];
                        if (renderer == null)
                            continue;
                        var materials = renderer.sharedMaterials;
                        for (var materialIndex = 0; materials != null && materialIndex < materials.Length; materialIndex++)
                        {
                            var material = materials[materialIndex];
                            if (material == null || !ImportedWaterMaterials.IsGameWaterShader(material.shader))
                                continue;
                            if (material.HasProperty("_Deep_Water_Color"))
                                return material;
                            preferred ??= material;
                        }
                    }
                }
            }
            if (preferred != null)
                return preferred;

            // A built-in course can hold its water in loaded assets rather than on a renderer in a
            // loaded scene - Dellwood loads a MinokaSprings base without a pond standing in any scene.
            // The materials already in memory are read-only here; the imported scene's own surface
            // material is skipped so the game's authored state, not the builder's placeholder, is
            // what gets copied.
            foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
            {
                if (material == null || IsImportedSceneMaterial(material))
                    continue;
                if (material.shader == null || !ImportedWaterMaterials.IsGameWaterShader(material.shader) || !material.shader.isSupported)
                    continue;
                if (material.HasProperty("_Deep_Water_Color"))
                    return material;
                preferred ??= material;
            }
            return preferred;
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"Could not find the base-course water material; imported water will use the game water shader fallback: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Debug-only census (debug-water-sheet.txt): what each imported water surface object actually is
    /// in the loaded scene - where its mesh sits, whether it is active and enabled, what material and
    /// shader it draws with, and what the physics surface under its centre is. A sheet can be present
    /// in the bundle and still sit below the drawn ground, or draw with a material that produces
    /// nothing, and this is the read that tells the two apart.
    /// </summary>
    private static void LogDebugWaterSheetCensus(Scene scene, string courseName)
    {
        if (!DebugWaterRenderDebug.IsEnabled(DebugWaterRenderDebug.SheetMarkerFileName))
            return;
        try
        {
            var roots = scene.GetRootGameObjects();
            var found = 0;
            var sheets = new List<(string Name, Transform Transform, Vector3[] Vertices)>();
            foreach (var root in roots)
            {
                if (root == null)
                    continue;
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer == null || !ImportedWaterMaterials.HasWaterNameToken(renderer.name))
                        continue;
                    found++;
                    var mesh = renderer.GetComponent<MeshFilter>()?.mesh;
                    var bounds = renderer.bounds;
                    var material = renderer.sharedMaterial;
                    var meshBounds = mesh == null ? default : mesh.bounds;
                    Plugin.LogSource.LogInfo(
                        $"debug-water-sheet: '{DescribeTransformPath(renderer.transform)}' " +
                        $"activeSelf={renderer.gameObject.activeSelf} activeInHierarchy={renderer.gameObject.activeInHierarchy} enabled={renderer.enabled} " +
                        $"world bounds center=({bounds.center:F1},{bounds.center:F1},{bounds.center:F1}) size=({bounds.size:F1},{bounds.size:F1},{bounds.size:F1}) " +
                        $"local mesh bounds center=({meshBounds.center:F1},{meshBounds.center:F1},{meshBounds.center:F1}) size=({meshBounds.size:F1},{meshBounds.size:F1},{meshBounds.size:F1}) " +
                        $"triangles={(mesh == null || mesh.triangles == null ? -1 : mesh.triangles.Length / 3)} vertices={(mesh == null ? -1 : mesh.vertexCount)} " +
                        $"material='{material?.name ?? "<none>"}' shader='{material?.shader?.name ?? "<none>"}' queue={(material?.renderQueue ?? -1)} " +
                        $"color={(material == null ? "<none>" : material.color.ToString())} " +
                        $"layer={renderer.gameObject.layer} " +
                        DebugWaterGroundProbe(bounds.center));
                    DebugWaterSheetGridProbe(renderer, bounds);
                    DebugWaterGroundMeshCompare(renderer, mesh);
                    if (mesh != null && mesh.vertices != null)
                        sheets.Add((renderer.name, renderer.transform, mesh.vertices));
                }
            }
            Plugin.LogSource.LogInfo($"debug-water-sheet: {found} water-named renderer(s) under {roots.Length} scene root object(s) in '{courseName}'.");
            DebugWaterPointProbes(sheets, courseName);
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"debug-water-sheet census failed for '{courseName}': {ex.Message}");
        }
    }

    /// <summary>
    /// Debug-only part of the water census: reads probe coordinates from debug-water-sheet.txt itself -
    /// lines of 'probe x z' or bare 'x z' - and reports, at each spot, the ground the physics sees and
    /// the height of every sheet's mesh that reaches that spot. The bounds-wide probes above cannot say
    /// what a player standing by the river actually finds; these coordinates answer that.
    /// </summary>
    private static void DebugWaterPointProbes(List<(string Name, Transform Transform, Vector3[] Vertices)> sheets, string courseName)
    {
        var points = DebugWaterProbeCoordinates();
        if (points.Count == 0)
            return;
        foreach (var where in points)
        {
            var origin = new Vector3(where.x, 60f, where.z);
            var hits = Physics.RaycastAll(new Ray(origin, Vector3.down), 120f, ~0);
            var bestDistance = float.MaxValue;
            string bestName = null;
            foreach (var hit in hits)
            {
                var name = hit.collider == null ? null : hit.collider.gameObject.name;
                if (name == null || ImportedWaterMaterials.HasWaterNameToken(name))
                    continue;
                // A canopy is not the ground a player walks on; the river reads under the trees.
                if (name.IndexOf("tree", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("foliage", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("bush", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    name.IndexOf("tuft", StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;
                if (hit.distance < bestDistance)
                {
                    bestDistance = hit.distance;
                    bestName = name;
                }
            }
            var groundY = bestName == null ? float.NaN : origin.y - bestDistance;
            var line = $"debug-water-sheet: probe ({where.x:F1}, {where.z:F1}) in '{courseName}': " +
                (bestName == null ? "nothing hit below" : $"ground y={groundY:F1} ('{bestName}')");
            foreach (var sheet in sheets)
            {
                var sheetY = float.MinValue;
                foreach (var v in sheet.Vertices)
                {
                    var world = sheet.Transform.TransformPoint(v);
                    if (Math.Abs(world.x - where.x) <= 3f && Math.Abs(world.z - where.z) <= 3f)
                        sheetY = Math.Max(sheetY, world.y);
                }
                if (sheetY == float.MinValue)
                    continue;
                line += $" | '{sheet.Name}' sheet y={sheetY:F1} " +
                    (float.IsNaN(groundY) || sheetY > groundY ? "ABOVE the ground" : $"{groundY - sheetY:F1} m BELOW the ground");
            }
            Plugin.LogSource.LogInfo(line);
        }
    }

    /// <summary>Coordinate lines in debug-water-sheet.txt: 'probe x z' or a bare 'x z'; anything else
    /// in the file is ignored, so the marker still works as a plain on/off switch.</summary>
    private static List<Vector3> DebugWaterProbeCoordinates()
    {
        var points = new List<Vector3>();
        try
        {
            var path = DebugMarkerPaths.MarkerPath(DebugWaterRenderDebug.SheetMarkerFileName);
            if (!File.Exists(path))
                return points;
            foreach (var rawLine in File.ReadAllText(path).Split('\n'))
            {
                var line = rawLine.Trim();
                var comment = line.IndexOf('#');
                if (comment >= 0)
                    line = line.Substring(0, comment).Trim();
                if (line.Length == 0)
                    continue;
                var tokens = line.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                var start = tokens.Length > 1 && tokens[0].Equals("probe", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                if (tokens.Length < start + 2)
                    continue;
                if (!float.TryParse(tokens[start], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                    !float.TryParse(tokens[start + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                    continue;
                points.Add(new Vector3(x, 0f, z));
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"debug-water-sheet probe coordinates could not be read: {ex.Message}");
        }
        return points;
    }

    /// <summary>
    /// Debug-only part of the water census: raycasts straight down over a grid spread across the sheet's
    /// bounds, ignoring tree and foliage colliders, and counts how much of the sheet the drawn ground
    /// covers. The sheet's bounds centre can sit on dry ground and its border vertices can sit under
    /// canopy, so neither alone says what happens along the water.
    /// </summary>
    private static void DebugWaterSheetGridProbe(Renderer renderer, Bounds bounds)
    {
        const int steps = 12;
        try
        {
            var originY = bounds.max.y + 40f;
            var stepX = bounds.size.x / steps;
            var stepZ = bounds.size.z / steps;
            var buried = 0;
            var open = 0;
            var noHit = 0;
            var lowestGround = float.MaxValue;
            var highestGround = float.MinValue;
            var worstDepth = 0f;
            string worst = null;
            for (var ix = 0; ix <= steps; ix++)
            {
                var x = bounds.min.x + ix * stepX;
                for (var iz = 0; iz <= steps; iz++)
                {
                    var z = bounds.min.z + iz * stepZ;
                    var originYAtPoint = originY;
                    var origin = new Vector3(x, originYAtPoint, z);
                    var hits = Physics.RaycastAll(new Ray(origin, Vector3.down), 120f, ~0);
                    var bestDistance = float.MaxValue;
                    string bestName = null;
                    foreach (var hit in hits)
                    {
                        var name = hit.collider == null ? null : hit.collider.gameObject.name;
                        if (name == null || ImportedWaterMaterials.HasWaterNameToken(name) ||
                            name.IndexOf("tree", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("foliage", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf("bush", StringComparison.OrdinalIgnoreCase) >= 0)
                            continue;
                        if (hit.distance < bestDistance)
                        {
                            bestDistance = hit.distance;
                            bestName = name;
                        }
                    }
                    if (bestName == null)
                    {
                        noHit++;
                        continue;
                    }
                    var surfaceY = originYAtPoint - bestDistance;
                    lowestGround = Math.Min(lowestGround, surfaceY);
                    highestGround = Math.Max(highestGround, surfaceY);
                    if (surfaceY > bounds.min.y)
                    {
                        buried++;
                        var depth = surfaceY - bounds.min.y;
                        if (depth > worstDepth)
                        {
                            worstDepth = depth;
                            worst = $"({x:F1}, {z:F1}) covered by '{bestName}' at y={surfaceY:F1}, {depth:F1} m above the sheet's low edge";
                        }
                    }
                    else
                    {
                        open++;
                    }
                }
            }
            Plugin.LogSource.LogInfo(
                $"debug-water-sheet: '{renderer.name}' grid over its bounds (sheet level {bounds.min:F1}): " +
                $"{buried} of {(steps + 1) * (steps + 1)} points covered by ground, {open} open, {noHit} with nothing under; " +
                $"ground heights y={lowestGround:F1}..{highestGround:F1}" +
                (worst != null ? $"; deepest burial {worst}" : ""));
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"debug-water-sheet grid probe failed for '{renderer.name}': {ex.Message}");
        }
    }

    /// <summary>
    /// Debug-only part of the water census: compares the sheet's own vertices with the drawn ground
    /// mesh's vertices in the same horizontal cells, so the report says whether the bundle's ground was
    /// carved under the water or still sits at the surveyed height over it. Raycasts can only hit
    /// colliders; this reads the drawn geometry.
    /// </summary>
    private static void DebugWaterGroundMeshCompare(Renderer sheet, Mesh sheetMesh)
    {
        if (sheetMesh == null || sheetMesh.vertexCount == 0)
            return;
        try
        {
            var cells = new Dictionary<(int, int), List<float>>();
            var groundCount = 0;
            foreach (var obj in sheet.gameObject.scene.GetRootGameObjects())
            {
                if (obj == null)
                    continue;
                foreach (var ground in obj.GetComponentsInChildren<Renderer>(true))
                {
                    if (ground == null || ground == sheet || !ground.name.Contains("Ground", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var groundMesh = ground.GetComponent<MeshFilter>()?.mesh;
                    if (groundMesh == null || groundMesh.vertexCount == 0)
                        continue;
                    var groundBounds = ground.bounds;
                    var localBounds = groundMesh.bounds;
                    Plugin.LogSource.LogInfo(
                        $"debug-water-sheet: drawn ground '{DescribeTransformPath(ground.transform)}' " +
                        $"world center=({groundBounds.center.x:F1},{groundBounds.center.y:F1},{groundBounds.center.z:F1}) " +
                        $"size=({groundBounds.size.x:F1},{groundBounds.size.y:F1},{groundBounds.size.z:F1}) " +
                        $"local center=({localBounds.center.x:F1},{localBounds.center.y:F1},{localBounds.center.z:F1}) " +
                        $"size=({localBounds.size.x:F1},{localBounds.size.y:F1},{localBounds.size.z:F1}) " +
                        $"position=({ground.transform.position.x:F1},{ground.transform.position.y:F1},{ground.transform.position.z:F1}) " +
                        $"scale=({ground.transform.localScale.x:F1},{ground.transform.localScale.y:F1},{ground.transform.localScale.z:F1}) vertices={groundMesh.vertexCount}");
                    var toWorld = ground.transform;
                    foreach (var v in groundMesh.vertices)
                    {
                        var world = toWorld.TransformPoint(v);
                        var key = ((int)(world.x / 4f), (int)(world.z / 4f));
                        if (!cells.TryGetValue(key, out var list))
                        {
                            list = new List<float>();
                            cells[key] = list;
                        }
                        list.Add(world.y);
                        groundCount++;
                    }
                }
            }
            if (groundCount == 0)
            {
                Plugin.LogSource.LogInfo($"debug-water-sheet: '{sheet.name}' has no drawn ground mesh to compare against.");
                return;
            }

            var sheetVerts = sheetMesh.vertices;
            var step = Math.Max(1, sheetVerts.Length / 40);
            var buried = 0;
            var above = 0;
            var unmatched = 0;
            float worstOver = 0f;
            string worst = null;
            for (var i = 0; i < sheetVerts.Length; i += step)
            {
                var world = sheet.transform.TransformPoint(sheetVerts[i]);
                var cx = (int)(world.x / 4f);
                var cz = (int)(world.z / 4f);
                float highest = float.MinValue;
                for (var dx = -1; dx <= 1; dx++)
                {
                    for (var dz = -1; dz <= 1; dz++)
                    {
                        if (cells.TryGetValue((cx + dx, cz + dz), out var list))
                        {
                            foreach (var y in list)
                                highest = Math.Max(highest, y);
                        }
                    }
                }
                if (highest == float.MinValue)
                {
                    unmatched++;
                    continue;
                }
                if (highest > world.y + 0.05f)
                {
                    buried++;
                    var over = highest - world.y;
                    if (over > worstOver)
                    {
                        worstOver = over;
                        worst = $"sheet vertex ({world:F1}) under drawn ground at y={highest:F1}, {over:F1} m";
                    }
                }
                else
                {
                    above++;
                }
            }
            Plugin.LogSource.LogInfo(
                $"debug-water-sheet: '{sheet.name}' drawn-ground compare over {groundCount} ground vertices: " +
                $"{buried} of {Math.Max(1, (sheetVerts.Length + step - 1) / step)} sheet vertices are under the drawn ground, " +
                $"{above} above it, {unmatched} with no ground vertex nearby" +
                (worst != null ? $"; deepest {worst}" : ""));
        }
        catch (Exception ex)
        {
            Plugin.LogSource.LogWarning($"debug-water-sheet ground compare failed for '{sheet.name}': {ex.Message}");
        }
    }

    /// <summary>
    /// Drops a ray straight down from above a water sheet centre and reports what it hits, so the
    /// census can say whether the drawn/collided ground sits above the sheet's level.
    /// </summary>
    private static string DebugWaterGroundProbe(Vector3 centre)
    {
        try
        {
            var origin = centre + new Vector3(0f, 40f, 0f);
            var hits = Physics.RaycastAll(new Ray(origin, Vector3.down), 80f, ~0);
            var bestDistance = float.MaxValue;
            string bestName = null;
            foreach (var hit in hits)
            {
                if (hit.collider == null || ImportedWaterMaterials.HasWaterNameToken(hit.collider.gameObject.name))
                    continue;
                if (hit.distance < bestDistance)
                {
                    bestDistance = hit.distance;
                    bestName = hit.collider.gameObject.name;
                }
            }
            if (bestName == null)
                return "nothing hit below the sheet";
            var surfaceY = origin.y - bestDistance;
            return surfaceY > centre.y
                ? $"sheet level {centre.y:F1} is BURIED under ground at y={surfaceY:F1} ('{bestName}')"
                : $"sheet level {centre.y:F1} is above ground at y={surfaceY:F1} ('{bestName}')";
        }
        catch (Exception ex)
        {
            return $"ground probe failed ({ex.Message})";
        }
    }

    // True when a material is the imported bundle's own water surface: the builder's placeholder name,
    // or one the loader has already rebound to the game water.
    private static bool IsImportedSceneMaterial(Material material)
        => material != null &&
           (material.name.StartsWith("Water Surface Mat", StringComparison.Ordinal) || ImportedWaterMaterials.IsMigrated(material));

    private static Shader FindSupportedFallbackShader()
    {
        var candidates = new[]
        {
            "Universal Render Pipeline/Lit",
            "Universal Render Pipeline/Simple Lit",
            "Universal Render Pipeline/Unlit",
            "Standard",
            "Unlit/Texture"
        };
        foreach (var candidate in candidates)
        {
            var shader = Shader.Find(candidate);
            if (shader != null && shader.isSupported)
                return shader;
        }
        return null;
    }
}
