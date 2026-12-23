using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using UnityEngine;

namespace DgmCustomCourses;

/// <summary>
/// The shader keyword combinations an imported map's bundle was built with. The scene builder pins
/// every combination the game's render pipeline can ask a bundled material for - the material's own
/// keywords plus whichever main-light shadow variant, soft shadows and additional lights the pipeline
/// writes while drawing - and writes that list beside the bundle as shader-variants.json. A material
/// whose keywords no pinned combination covers has no compiled variant behind it in the bundle, and
/// Unity draws it with its error shader: a flat magenta card standing in the map. Checking the list
/// here names that material in the loader log instead of leaving the pink quad to be guessed at from
/// a screenshot. A map built before the list existed is skipped, not warned about.
/// </summary>
internal static class ImportedShaderVariants
{
    /// <summary>The list a map ships beside its bundle, resolved from the course's bundle path, or null.</summary>
    internal static string ManifestPathFor(string bundleRelativePath)
    {
        if (string.IsNullOrWhiteSpace(bundleRelativePath)) return null;
        var normalized = bundleRelativePath.Replace('/', System.IO.Path.DirectorySeparatorChar)
                                           .Replace('\\', System.IO.Path.DirectorySeparatorChar);
        var folder = Path.GetDirectoryName(normalized);
        if (string.IsNullOrEmpty(folder)) return null;
        return Path.Combine(ContentRoots.LibraryFolder, folder, "shader-variants.json");
    }

    /// <summary>
    /// Shader name to the keyword combinations its bundle carries, or null when the map ships no list.
    /// A malformed or empty list is reported and treated as no list.
    /// </summary>
    internal static Dictionary<string, List<string[]>> Load(string manifestPath, string courseName)
    {
        if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
            return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("shaders", out var shaders) ||
                shaders.ValueKind != JsonValueKind.Array)
            {
                Plugin.LogSource.LogWarning($"Shader variant list '{manifestPath}' has no 'shaders' array; variant coverage was not checked for '{courseName}'.");
                return null;
            }

            var pinned = new Dictionary<string, List<string[]>>(StringComparer.OrdinalIgnoreCase);
            foreach (var shaderElement in shaders.EnumerateArray())
            {
                if (shaderElement.ValueKind != JsonValueKind.Object ||
                    !shaderElement.TryGetProperty("shader", out var shaderName) ||
                    shaderName.ValueKind != JsonValueKind.String ||
                    !shaderElement.TryGetProperty("variants", out var variants) ||
                    variants.ValueKind != JsonValueKind.Array)
                    continue;
                var name = shaderName.GetString();
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!pinned.TryGetValue(name, out var sets))
                {
                    sets = new List<string[]>();
                    pinned[name] = sets;
                }
                foreach (var variant in variants.EnumerateArray())
                {
                    if (variant.ValueKind != JsonValueKind.Object ||
                        !variant.TryGetProperty("keywords", out var keywords) ||
                        keywords.ValueKind != JsonValueKind.Array)
                        continue;
                    sets.Add(keywords.EnumerateArray()
                        .Where(element => element.ValueKind == JsonValueKind.String)
                        .Select(element => element.GetString()!)
                        .ToArray());
                }
            }

            if (pinned.Count == 0)
            {
                Plugin.LogSource.LogWarning($"Shader variant list '{manifestPath}' names no shaders; variant coverage was not checked for '{courseName}'.");
                return null;
            }
            return pinned;
        }
        catch (Exception e)
        {
            Plugin.LogSource.LogWarning($"Could not read the shader variant list for '{courseName}': {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Keyword names as the shader variant is actually keyed. Unity keeps a legacy name alongside the
    /// underscored one for some keywords - a material loaded from an asset can report both
    /// `_NORMALMAP` and `NORMALMAP` - and both mean the same variant. Left alone, the duplicate reads
    /// as a combination the bundle never pinned and every rock reports a missing variant.
    /// </summary>
    internal static string[] Canonical(string[] keywords)
    {
        if (keywords == null || keywords.Length == 0)
            return Array.Empty<string>();
        var all = new HashSet<string>(keywords, StringComparer.Ordinal);
        return keywords
            .Where(k => !string.IsNullOrEmpty(k) && (k[0] == '_' || !all.Contains("_" + k)))
            .ToArray();
    }

    /// <summary>
    /// True when some pinned combination for this shader covers the material's keywords. The pipeline
    /// adds keywords on top of the material's own, so a pinned combination only has to contain them.
    /// </summary>
    internal static bool IsCovered(Dictionary<string, List<string[]>> pinned, string shaderName, string[] materialKeywords)
    {
        if (!pinned.TryGetValue(shaderName, out var sets))
            return false;
        var keywords = Canonical(materialKeywords);
        foreach (var set in sets)
        {
            var canonicalSet = Canonical(set);
            var allPresent = true;
            foreach (var keyword in keywords)
                if (Array.IndexOf(canonicalSet, keyword) < 0)
                {
                    allPresent = false;
                    break;
                }
            if (allPresent) return true;
        }
        return false;
    }
}
