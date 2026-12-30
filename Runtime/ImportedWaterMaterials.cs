using UnityEngine;

namespace DgmCustomCourses;

/// <summary>
/// Routes imported-map water materials onto the game's own water handling: the
/// water shader graph and material state the built-in DGM courses use, so a
/// custom course renders the same water instead of an unmigratable source
/// shader. Gameplay-side water (WaterHazard triggers, OB areas, splashes) stays
/// with ImportedMapPhysicsSupport; this file only covers rendering. Original
/// material state is snapshotted here and restored during course cleanup.
/// </summary>
internal static class ImportedWaterMaterials
{
    // The water shader graphs the built-in courses use. The first is preferred
    // when a fallback material has to be built without a live reference.
    internal static readonly string[] GameWaterShaderNames =
    {
        "Shader Graphs/WaterShader",
        "Shader Graphs/WaterDepthBased",
    };

    private static readonly Dictionary<int, WaterSnapshot> Originals = new();

    private sealed class WaterSnapshot
    {
        public Material Target { get; }
        public Material Original { get; }
        public int Queue { get; }

        public WaterSnapshot(Material target, Material original, int queue)
        {
            Target = target;
            Original = original;
            Queue = queue;
        }
    }

    internal static bool IsGameWaterShader(Shader shader)
    {
        var name = shader?.name;
        if (string.IsNullOrEmpty(name))
            return false;
        foreach (var candidate in GameWaterShaderNames)
            if (string.Equals(name, candidate, StringComparison.Ordinal))
                return true;
        return name.IndexOf("Water", StringComparison.OrdinalIgnoreCase) >= 0 &&
               name.IndexOf("Shader Graphs", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>
    /// True when this material is the import builder's water tile: the one shared
    /// material every draped water sheet carries. A tile sits at its own banks'
    /// level, at any elevation, and is dressed in place (see DressWaterTile)
    /// instead of being rebound to the game's depth-based water shader, which
    /// only paints near y 0. The name is the contract: the builder names it
    /// "Water Surface Mat" and the loader recognises exactly that name.
    /// </summary>
    internal static bool IsWaterTileMaterial(Material material)
        => material != null && string.Equals(material.name, "Water Surface Mat", StringComparison.Ordinal);

    /// <summary>
    /// True when this material stands for a water surface: its source shader is
    /// a water family, or its name carries a water token. Materials already on a
    /// game water shader are not water candidates for migration, and neither are
    /// water tiles, which DressWaterTile handles instead.
    /// </summary>
    internal static bool IsWaterMaterial(Material material)
    {
        if (material == null || IsGameWaterShader(material.shader) || IsWaterTileMaterial(material))
            return false;
        var shaderName = material.shader?.name;
        if (!string.IsNullOrEmpty(shaderName) && shaderName.IndexOf("Water", StringComparison.OrdinalIgnoreCase) >= 0)
            return true;
        return HasWaterNameToken(material.name);
    }

    /// <summary>
    /// The canonical water-name token test shared with the imported physics
    /// support so rendering and hazard detection agree on what is water.
    /// </summary>
    internal static bool HasWaterNameToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var tokens = value.Split(new[] { ' ', '_', '-', '|', ':', '/', '\\', '.', '(', ')', '[', ']', '{', '}', ';', ',' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var token in tokens)
        {
            if (token.Equals("bath", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("cooler", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("decal", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("decals", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("fountain", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("foam", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("heater", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("pipe", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("splash", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("tank", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("tree", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("trees", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("tower", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("border", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("seat", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("diner", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        foreach (var token in tokens)
        {
            if (token.Equals("water", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("ocean", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("sea", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("lake", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Dresses the builder's water tile in place so it reads like the game's
    /// water - transparent, high-gloss and reflecting the sky - without moving
    /// the sheet off its local level. The game water shader is depth-based
    /// against the scene's y 0 plane and discards sheets written high above it,
    /// so a tile at a high reach (Dellwood's channel at 5.8 m) painted as
    /// nothing on it while the same mesh painted on Lit. This keeps the URP Lit
    /// shader the builder shipped and sets the water look on it: dark neutral
    /// grey at alpha 0.35 over the muddy bed (no blue in the base colour, so
    /// only the sky reflection can make it blue), smoothness 0.97 and white
    /// specular for a mirror-like sky reflection, environment reflections on.
    /// Original
    /// state is snapshotted
    /// and restored by RestoreAll, like a migration. Returns false, untouched,
    /// when the tile is not on a supported Lit shader; repeated calls are
    /// silent no-ops.
    /// </summary>
    internal static bool DressWaterTile(Material material, out string diagnostic)
    {
        diagnostic = null;
        if (material == null || material.shader == null || !material.shader.isSupported)
            return false;
        if (!string.Equals(material.shader.name, "Universal Render Pipeline/Lit", StringComparison.Ordinal))
            return false;
        var id = material.GetInstanceID();
        if (Originals.ContainsKey(id))
            return false;
        Material original = null;
        var queue = material.renderQueue;
        var renderType = material.GetTag("RenderType", false, "");
        try
        {
            original = new Material(material);
            if (material.HasProperty("_BaseColor"))
                // Dark neutral grey, no blue at all: at alpha 0.35 the sky reflection
                // and the muddy bed show through, and the reflection makes the water
                // blue only when the sky is blue, the way the game's water reads.
                material.SetColor("_BaseColor", new Color(0.16f, 0.16f, 0.16f, 0.35f));
            if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0.97f);
            if (material.HasProperty("_SpecularColor")) material.SetColor("_SpecularColor", new Color(1f, 1f, 1f, 1f));
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0f);
            if (material.HasProperty("_EnvironmentReflections")) material.SetFloat("_EnvironmentReflections", 1f);
            if (material.HasProperty("_GlossyReflections")) material.SetFloat("_GlossyReflections", 1f);
            if (material.HasProperty("_ScreenSpaceReflections")) material.SetFloat("_ScreenSpaceReflections", 1f);
            if (material.HasProperty("_Surface")) material.SetFloat("_Surface", 1f);
            if (material.HasProperty("_ZWrite")) material.SetFloat("_ZWrite", 0f);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.renderQueue = 3000;
            material.SetOverrideTag("RenderType", "Transparent");
            Originals[id] = new WaterSnapshot(material, original, queue);
            diagnostic = $"Dressed water tile '{material.name}' on its local level (transparent Lit, smoothness 0.97, sky-reflective) instead of the game water shader.";
            return true;
        }
        catch (Exception ex)
        {
            var rollback = "";
            if (original != null)
            {
                try { Restore(material, original, queue); }
                catch (Exception restoreError) { rollback = $" Rollback failed: {restoreError.Message}"; }
                UnityEngine.Object.Destroy(original);
            }
            diagnostic = $"Could not dress water tile '{material.name}': {ex.Message}.{rollback}";
            return false;
        }
    }

    /// <summary>
    /// Rebinds one imported water material to the game water. When the loaded
    /// base course exposes its own water material, that material's full state
    /// (properties, keywords, queue) is copied so the imported water is the same
    /// water, not a guess at the graph's properties. Without a live reference the
    /// material keeps its same-named properties and switches to the game water
    /// shader. Returns false, untouched, when no supported game water is
    /// available; repeated calls for one material are silent no-ops.
    /// </summary>
    internal static bool TryUseGameWater(Material material, Material gameWater, Shader fallbackWaterShader, out string diagnostic)
    {
        diagnostic = null;
        if (material == null || material.shader == null)
            return false;
        var id = material.GetInstanceID();
        if (Originals.ContainsKey(id))
            return false;

        Shader target = null;
        var source = "<none>";
        if (gameWater != null && gameWater.shader != null && gameWater.shader.isSupported)
        {
            target = gameWater.shader;
            source = $"'{gameWater.name}'[{target.name}]";
        }
        else if (fallbackWaterShader != null && fallbackWaterShader.isSupported)
        {
            // The game's own water handling, which read correctly on Knoch Knolls: the sheet goes onto
            // the game water graph and the bed's depth (BED_FLOOR_FT, see Tools/UnitySceneBuild/waterBed.cjs)
            // is what makes it read as water rather than a translucent skin. Dellwood's invisible sheet
            // on 2026-12-25 came from a bed shallower than the graph colours by, not from the graph.
            target = fallbackWaterShader;
            source = $"<shader fallback [{target.name}]>";
        }
        else
        {
            diagnostic = $"No game water shader was found; retained the imported water material '{material.name}' (queue={material.renderQueue}, shader '{material.shader?.name}').";
            return false;
        }
        if (target == null)
        {
            diagnostic = $"No supported game water shader was found; retained the imported water material '{material.name}'.";
            return false;
        }

        Material original = null;
        var queue = material.renderQueue;
        var renderType = material.GetTag("RenderType", false, "");
        try
        {
            // Clone the material state, not its textures; keep the source for
            // rollback and course cleanup.
            original = new Material(material);

            material.shader = target;
            if (gameWater != null && gameWater.shader != null && gameWater.shader.isSupported)
            {
                // The built-in course's water state: shared textures, colors,
                // wave and depth values, keywords and render queue.
                material.CopyPropertiesFromMaterial(gameWater);
                material.renderQueue = gameWater.renderQueue;
                material.shaderKeywords = gameWater.shaderKeywords;
            }
            else
            {
                // A shader swap retains same-named properties (for example a
                // _BaseColor tint); drop source-only keywords the graph does
                // not define and let the graph defaults stand.
                material.shaderKeywords = Array.Empty<string>();
            }
            material.SetOverrideTag("RenderType", renderType);

            Originals[id] = new WaterSnapshot(material, original, queue);
            diagnostic = $"Rebound imported water material '{material.name}' to the game water from {source} (queue={material.renderQueue}).";
            if (gameWater == null)
            {
                // The graph's own inputs decide how a sheet on it looks; name them in the log.
                diagnostic += $" Game water shader properties: {DescribeShaderProperties(target)}.";
            }
            return true;
        }
        catch (Exception ex)
        {
            var rollback = "";
            if (original != null)
            {
                try { Restore(material, original, queue); }
                catch (Exception restoreError) { rollback = $" Rollback failed: {restoreError.Message}"; }
                UnityEngine.Object.Destroy(original);
            }
            diagnostic = $"Could not migrate imported water material '{material.name}': {ex.Message}.{rollback}";
            return false;
        }
    }

    /// <summary>
    /// The property table of a shader, for the log: which inputs a shader graph
    /// reads. Used when water falls onto the game shader without a live course
    /// material to copy, because the graph's defaults are then the whole state.
    /// </summary>
    internal static string DescribeShaderProperties(Shader shader)
    {
        if (shader == null)
            return "<none>";
        try
        {
            var count = shader.GetPropertyCount();
            var parts = new List<string>();
            for (var i = 0; i < count && parts.Count < 48; i++)
            {
                var name = shader.GetPropertyName(i);
                var type = shader.GetPropertyType(i);
                var part = $"{name}[{type}]";
                try
                {
                    var v = shader.GetPropertyDefaultVectorValue(i);
                    part += $" ({v.x:F2},{v.y:F2},{v.z:F2},{v.w:F2})";
                }
                catch
                {
                    // Some property kinds have no default vector; the name is enough.
                }
                parts.Add(part);
            }
            return parts.Count == 0 ? "<no properties>" : string.Join(", ", parts);
        }
        catch (Exception ex)
        {
            return $"<property census failed: {ex.Message}>";
        }
    }

    /// <summary>
    /// True when this material has already been rebound to the game water by this
    /// loader, so a search for the base course's own water does not mistake the
    /// imported surface for it.
    /// </summary>
    internal static bool IsMigrated(Material material)
        => material != null && Originals.ContainsKey(material.GetInstanceID());

    internal static void RestoreAll(Action<string> warning)
    {
        foreach (var snapshot in Originals.Values)
        {
            try
            {
                if (snapshot.Target != null && snapshot.Original != null)
                    Restore(snapshot.Target, snapshot.Original, snapshot.Queue);
            }
            catch (Exception ex) { warning?.Invoke($"Could not restore an imported water material: {ex.Message}"); }
            finally
            {
                if (snapshot.Original != null) UnityEngine.Object.Destroy(snapshot.Original);
            }
        }
        Originals.Clear();
    }

    private static void Restore(Material target, Material original, int queue)
    {
        target.shader = original.shader; // CopyPropertiesFromMaterial does not copy the shader.
        target.CopyPropertiesFromMaterial(original);
        target.renderQueue = queue;
        target.SetOverrideTag("RenderType", original.GetTag("RenderType", false, ""));
    }
}