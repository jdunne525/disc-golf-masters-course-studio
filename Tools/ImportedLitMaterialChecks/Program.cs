using DgmCustomCourses;
using UnityEngine;

// Executes production migration code with synthetic material state. These checks
// establish transfer/rollback policy, not Unity shader variant or visual correctness.
var assertions = 0;
void Check(bool condition, string message)
{
    assertions++;
    if (!condition) throw new Exception(message);
}
var source = new Shader(ImportedLitMaterials.SourceShaderName);
var native = new Shader(ImportedLitMaterials.TargetShaderName, native: true);
var leafTexture = new object();
var normalTexture = new object();
var leaf = new Material(source) { name = "synthetic leaf", renderQueue = 2467 };
leaf.SetFloat("_AlphaClip", 1);
leaf.SetFloat("_Cutoff", 0.35f);
leaf.SetFloat("_Cull", 0);
leaf.SetFloat("_Smoothness", 0.28f);
leaf.SetTexture("_BaseMap", leafTexture);
leaf.SetTexture("_BumpMap", normalTexture);
leaf.Properties["_BaseMap_ST"] = (2f, 3f, 0.1f, 0.2f);
leaf.EnableKeyword("_NORMALMAP");
leaf.EnableKeyword("_SOURCE_ONLY_VARIANT");
leaf.EnableKeyword("_DETAIL_MULX2");
leaf.SetTexture("_DetailMap", new object());
leaf.SetOverrideTag("RenderType", "SourceCutoutTag");
Check(ImportedLitMaterials.TryMigrate(leaf, native, out _), "Known Lit family must migrate");
Check(leaf.shader == native && leaf.renderQueue == 2467, "Native shader with authored queue");
Check(ReferenceEquals(leaf.GetTexture("_BaseMap"), leafTexture) && ReferenceEquals(leaf.GetTexture("_BumpMap"), normalTexture), "Albedo and normals must remain shared, not substituted");
Check(Equals(leaf.Properties["_BaseMap_ST"], (2f, 3f, 0.1f, 0.2f)), "UV scale and offset must survive");
Check(leaf.IsKeywordEnabled("_ALPHATEST_ON") && leaf.GetFloat("_Cutoff") == 0.35f && leaf.GetFloat("_Cull") == 0, "Cutout threshold and double-sided leaves");
Check(leaf.GetFloat("_Smoothness") == 0.28f && leaf.IsKeywordEnabled("_NORMALMAP"), "Preserve PBR detail");
Check(!leaf.IsKeywordEnabled("_SOURCE_ONLY_VARIANT") && !leaf.IsKeywordEnabled("_DETAIL_MULX2"), "Do not select incompatible packed-detail/source variants");
Check(!ImportedLitMaterials.TryMigrate(leaf, native, out _), "Repeated repair must be idempotent");

foreach (var mode in new[] { 0, 1, 2, 3 })
{
    var glass = new Material(source) { name = "synthetic glass", renderQueue = 3020 + mode };
    glass.SetFloat("_Surface", 1);
    glass.SetFloat("_Blend", mode);
    glass.SetFloat("_ZWrite", 0);
    glass.SetFloat("_SrcBlend", mode == 3 ? 2 : mode == 1 ? 1 : 5);
    glass.SetFloat("_DstBlend", mode == 3 ? 0 : mode == 2 ? 1 : 10);
    var src = glass.GetFloat("_SrcBlend");
    var dst = glass.GetFloat("_DstBlend");
    glass.Properties["_EmissionColor"] = (0.1f, 0.4f, 1f, 1f);
    glass.EnableKeyword("_EMISSION");
    Check(ImportedLitMaterials.TryMigrate(glass, native, out _) && glass.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT") && glass.GetFloat("_ZWrite") == 0 && glass.renderQueue == 3020 + mode, $"Transparent mode {mode} retains depth/queue");
    Check(glass.GetFloat("_SrcBlend") == src && glass.GetFloat("_DstBlend") == dst, $"Transparent mode {mode} retains authored RGB blending");
    Check(glass.GetFloat("_SrcBlendAlpha") == (mode == 3 ? 0 : 1) && glass.GetFloat("_DstBlendAlpha") == (mode >= 2 ? 1 : 10), $"Transparent mode {mode} initializes separate alpha blending");
    Check(glass.IsKeywordEnabled("_EMISSION") && Equals(glass.Properties["_EmissionColor"], (0.1f, 0.4f, 1f, 1f)), "Do not extinguish authored emissive signs");
}

foreach (var shaderName in new[] { "Custom/Water", "Custom/Foliage", "Universal Render Pipeline/Particles/Lit", ImportedLitMaterials.TargetShaderName })
{
    var shader = new Shader(shaderName);
    var untouched = new Material(shader);
    Check(!ImportedLitMaterials.TryMigrate(untouched, native, out _) && untouched.shader == shader, $"Do not migrate {shaderName}");
}
var unavailable = new Material(source);
Check(!ImportedLitMaterials.TryMigrate(unavailable, null, out var missing) && missing != null && unavailable.shader == source, "Missing target must not mutate the material");
Check(!ImportedLitMaterials.TryMigrate(unavailable, new Shader(ImportedLitMaterials.TargetShaderName) { isSupported = false }, out _) && unavailable.shader == source, "Unsupported target must not mutate the material");

var broken = new Material(source) { renderQueue = 2470, FailNextNativeCopy = true };
broken.SetOverrideTag("RenderType", "OriginalTag");
Check(!ImportedLitMaterials.TryMigrate(broken, native, out var failure) && failure.Contains("synthetic copy failure"), "Copy failure must be reported");
Check(broken.shader == source && broken.renderQueue == 2470 && broken.GetTag("RenderType", false, "") == "OriginalTag", "Failure must restore original state");
var warnings = new List<string>();
ImportedLitMaterials.RestoreAll(warnings.Add);
Check(warnings.Count == 0 && leaf.shader == source && leaf.renderQueue == 2467, "Cleanup must restore source shader and queue");
Check(leaf.IsKeywordEnabled("_SOURCE_ONLY_VARIANT") && leaf.IsKeywordEnabled("_DETAIL_MULX2") && !leaf.IsKeywordEnabled("_ALPHATEST_ON"), "Cleanup must restore source keyword set exactly");
Check(leaf.GetTag("RenderType", false, "") == "SourceCutoutTag", "Cleanup must restore original RenderType");
Check(Material.LiveClones == 0, "All snapshot resources must be released");
ImportedLitMaterials.RestoreAll(warnings.Add);
Check(warnings.Count == 0, "Cleanup is idempotent");
Console.WriteLine($"PASS: {assertions} material transfer/scope/rollback assertions. Unity rendering still requires manual verification.");

var emissionWarnings = new List<string>();
var glow = new Material(source);
var glowTexture = new UnityEngine.Object { name = "BrightNoiseLight" };
var glowColor = new Color(1, 0.8f, 0.6f, 1);
glow.SetTexture("_EmissionMap", glowTexture);
glow.SetColor("_EmissionColor", glowColor);
glow.SetFloat("_Emission", 1);
glow.EnableKeyword("_EMISSION");
glow.EnableKeyword("_EMISSION_ON");
Check(ImportedEmissionFilter.IsDedicatedFixture(new[] { glow }, new[] { "brightnoiselight" }), "Single fixture renderer matches case-insensitively");
Check(!ImportedEmissionFilter.IsDedicatedFixture(new[] { glow, new Material(source) }, new[] { "BrightNoiseLight" }), "Mixed scenery renderer must remain visible");
Check(!ImportedEmissionFilter.IsDedicatedFixture(Array.Empty<Material>(), new[] { "BrightNoiseLight" }), "Empty renderer is not a fixture");
Check(!ImportedEmissionFilter.IsDedicatedFixture(new Material[] { glow, null }, new[] { "BrightNoiseLight" }), "A missing material must not hide mixed scenery");
Check(!ImportedEmissionFilter.TrySuppress(glow, new[] { "OtherTexture" }, emissionWarnings.Add), "Unmatched emission texture remains unchanged");
Check(ImportedEmissionFilter.TrySuppress(glow, new[] { "brightnoiselight" }, emissionWarnings.Add), "Matching emission texture is suppressed case-insensitively");
Check(glow.GetFloat("_Emission") == 0 && glow.GetColor("_EmissionColor") == Color.black && !glow.IsKeywordEnabled("_EMISSION") && !glow.IsKeywordEnabled("_EMISSION_ON"), "Suppression disables both supported emission keywords");
ImportedEmissionFilter.RestoreAll(emissionWarnings.Add);
Check(glow.GetFloat("_Emission") == 1 && glow.GetColor("_EmissionColor") == glowColor && glow.IsKeywordEnabled("_EMISSION") && glow.IsKeywordEnabled("_EMISSION_ON"), "Cleanup restores both original emission keywords");
Check(emissionWarnings.Count == 0, "Emission suppression has no warnings");
Check(ImportedLightPathPolicy.IsSuppressed("Enviroment/711/Ceiling/Area Light", new[] { "Enviroment/711" }), "Light suppression applies within the selected building");
Check(!ImportedLightPathPolicy.IsSuppressed("Enviroment/7112/Lamp", new[] { "Enviroment/711" }), "Light suppression does not include sibling names with the same prefix");
Check(!ImportedLightPathPolicy.IsSuppressed("Enviroment/Street/Lamp", new[] { "Enviroment/711" }), "Light suppression leaves other buildings and street lights alone");

// Water migration: imported water must render with the game's own water state.
Check(ImportedWaterMaterials.IsGameWaterShader(new Shader(ImportedWaterMaterials.GameWaterShaderNames[0])), "The built-in water shader graph is the game water");
Check(ImportedWaterMaterials.IsGameWaterShader(new Shader("Shader Graphs/WaterDepthBased")), "The depth-based water graph is game water");
Check(!ImportedWaterMaterials.IsGameWaterShader(new Shader("Custom/Water")), "An arbitrary water shader is not the game water");
var sourceWaterShader = new Shader("Custom/WaterSource");
var importedWater = new Material(sourceWaterShader) { name = "PondWater", renderQueue = 2460 };
importedWater.SetColor("_Color", new Color(0.1f, 0.4f, 0.7f, 1));
importedWater.SetTexture("_BaseMap", new object());
importedWater.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
importedWater.SetOverrideTag("RenderType", "SourceWaterTag");
Check(ImportedWaterMaterials.IsWaterMaterial(importedWater), "A source water shader marks a water material");
Check(ImportedWaterMaterials.IsWaterMaterial(new Material(source) { name = "Lake Surface" }), "A water-named material marks water even on an ordinary shader");
Check(!ImportedWaterMaterials.IsWaterMaterial(new Material(source) { name = "Fountain Water Jet" }), "Excluded fountain tokens stay out of water");
Check(!ImportedWaterMaterials.IsWaterMaterial(new Material(source) { name = "TreesBark" }), "Tree materials are never water");
Check(!ImportedWaterMaterials.IsWaterMaterial(new Material(new Shader(ImportedWaterMaterials.GameWaterShaderNames[0]))), "Already-game water is not a migration candidate");

var gameWaterShader = new Shader(ImportedWaterMaterials.GameWaterShaderNames[0]);
var gameWater = new Material(gameWaterShader) { name = "DGMWater", renderQueue = 2450 };
gameWater.SetColor("_Deep_Water_Color", new Color(0.02f, 0.1f, 0.25f, 1));
gameWater.SetFloat("_Wavelength", 12);
gameWater.EnableKeyword("_WATER_FOAM");
gameWater.SetOverrideTag("RenderType", "Transparent");
Check(ImportedWaterMaterials.TryUseGameWater(importedWater, gameWater, null, out var waterDiagnostic) && waterDiagnostic.Contains("DGMWater"), "Water migrates onto the base-course water material");
Check(importedWater.shader == gameWaterShader && importedWater.renderQueue == 2450, "Game water shader and render queue take over");
Check(importedWater.GetColor("_Deep_Water_Color") == gameWater.GetColor("_Deep_Water_Color") && importedWater.GetFloat("_Wavelength") == 12, "The game water state replaces the source water state");
Check(importedWater.IsKeywordEnabled("_WATER_FOAM") && !importedWater.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT"), "Game water keywords replace source keywords");
Check(importedWater.GetTexture("_BaseMap") == null, "Source-only textures do not survive onto the game water");
Check(!ImportedWaterMaterials.TryUseGameWater(importedWater, gameWater, null, out var repeat) && repeat == null, "Repeated water repair is a silent no-op");

var fallbackWater = new Material(source) { name = "OceanPlane", renderQueue = 2470 };
fallbackWater.SetColor("_BaseColor", new Color(0f, 0.2f, 0.5f, 1));
fallbackWater.EnableKeyword("_SOURCE_ONLY_WATER_VARIANT");
var waterFallbackShader = new Shader(ImportedWaterMaterials.GameWaterShaderNames[0]);
Check(ImportedWaterMaterials.TryUseGameWater(fallbackWater, null, waterFallbackShader, out var fallbackDiagnostic) && fallbackDiagnostic.Contains("shader fallback"), "Without a base-course water material the shader fallback stands in");
Check(fallbackWater.shader == waterFallbackShader && fallbackWater.GetColor("_BaseColor") == new Color(0f, 0.2f, 0.5f, 1), "Fallback keeps same-named source properties");
Check(!fallbackWater.IsKeywordEnabled("_SOURCE_ONLY_WATER_VARIANT"), "Fallback drops source-only keywords");

// The log names the graph's inputs when water lands on the game shader with no course material to copy,
// because the graph's own defaults are then the whole water state.
var waterGraph = new Shader("Shader Graphs/WaterShader")
    .WithProperty("_Deep_Water_Color", ShaderPropertyType.Color, new Vector4(0.02f, 0.1f, 0.25f, 1f))
    .WithProperty("_Wavelength", ShaderPropertyType.Float, new Vector4(12f, 0f, 0f, 0f));
var graphDescription = ImportedWaterMaterials.DescribeShaderProperties(waterGraph);
Check(graphDescription.Contains("_Deep_Water_Color[Color]") && graphDescription.Contains("_Wavelength[Float]"), "The graph's inputs are named with their kinds");
Check(graphDescription.Contains("0.02") && graphDescription.Contains("12.00"), "The graph's default values are reported with the inputs");
Check(ImportedWaterMaterials.DescribeShaderProperties(new Shader("Unlit/Color")) == "<no properties>", "A shader with no inputs says so");
Check(ImportedWaterMaterials.DescribeShaderProperties(null) == "<none>", "No shader at all is reported, not an exception");

// Water tiles: the builder's "Water Surface Mat" is dressed in place at its local level
// instead of being rebound to the game's y-0 water shader, so a high reach still paints.
var litShader = new Shader("Universal Render Pipeline/Lit");
var tile = new Material(litShader) { name = "Water Surface Mat", renderQueue = 2000 };
tile.SetColor("_BaseColor", new Color(0.16f, 0.42f, 0.55f, 1));
tile.SetFloat("_Smoothness", 0f);
tile.SetOverrideTag("RenderType", "Opaque");
Check(ImportedWaterMaterials.IsWaterTileMaterial(tile), "The builder's tile material is recognised by name");
Check(!ImportedWaterMaterials.IsWaterMaterial(tile), "A water tile is not a game-water migration candidate");
Check(!ImportedWaterMaterials.IsWaterTileMaterial(new Material(litShader) { name = "Water Surface Mat 2" }), "Only the exact tile name is a tile");
Check(ImportedWaterMaterials.DressWaterTile(tile, out var tileDiagnostic) && tileDiagnostic.Contains("local level"), "The tile is dressed in place");
Check(tile.shader == litShader && tile.renderQueue == 3000 && tile.GetTag("RenderType", false, "") == "Transparent", "Dressing keeps the Lit shader and makes the tile transparent");
Check(tile.GetColor("_BaseColor") == new Color(0.16f, 0.16f, 0.16f, 0.35f) && tile.GetFloat("_Smoothness") == 0.97f && tile.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT"), "Dressing sets the dark grey, translucent, mirror-like reflective water look");
Check(!ImportedWaterMaterials.DressWaterTile(tile, out var tileRepeat) && tileRepeat == null, "Repeated tile dressing is a silent no-op");
Check(!ImportedWaterMaterials.DressWaterTile(new Material(sourceWaterShader) { name = "Water Surface Mat" }, out var tileWrongShader) && tileWrongShader == null, "A tile on a non-Lit shader is left untouched");

var unsupportedFallback = new Shader(ImportedWaterMaterials.GameWaterShaderNames[0]) { isSupported = false };
var strandedWater = new Material(source) { name = "StrandedWater", renderQueue = 2455 };
Check(!ImportedWaterMaterials.TryUseGameWater(strandedWater, null, unsupportedFallback, out var strandedDiagnostic) && strandedDiagnostic != null, "Missing game water is reported");
Check(strandedWater.shader == source && strandedWater.renderQueue == 2455, "Missing game water leaves the material untouched");

var waterWarnings = new List<string>();
ImportedWaterMaterials.RestoreAll(waterWarnings.Add);
Check(waterWarnings.Count == 0, "Water cleanup has no warnings");
Check(importedWater.shader == sourceWaterShader && importedWater.renderQueue == 2460 && importedWater.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT") && !importedWater.IsKeywordEnabled("_WATER_FOAM"), "Cleanup restores source shader, queue and keywords");
Check(importedWater.GetTexture("_BaseMap") != null && importedWater.GetColor("_Color") == new Color(0.1f, 0.4f, 0.7f, 1), "Cleanup restores the source water textures and tint");
Check(importedWater.GetTag("RenderType", false, "") == "SourceWaterTag", "Cleanup restores the original RenderType");
Check(fallbackWater.shader == source && fallbackWater.renderQueue == 2470 && fallbackWater.IsKeywordEnabled("_SOURCE_ONLY_WATER_VARIANT"), "Fallback cleanup restores the source state");
Check(tile.renderQueue == 2000 && tile.GetFloat("_Smoothness") == 0f && tile.GetColor("_BaseColor") == new Color(0.16f, 0.42f, 0.55f, 1) && tile.GetTag("RenderType", false, "") == "Opaque" && !tile.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT"), "Cleanup restores the undressed tile");
Check(Material.LiveClones == 0, "All water snapshot resources must be released");
ImportedWaterMaterials.RestoreAll(waterWarnings.Add);
Check(waterWarnings.Count == 0, "Water cleanup is idempotent");
Console.WriteLine($"PASS: {assertions} total material assertions including game-water migration.");
