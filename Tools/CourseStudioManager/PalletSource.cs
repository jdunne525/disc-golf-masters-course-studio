using System.Text.Json;

namespace DgmCourseStudioManager;

/// <summary>
/// A BONELAB pallet archive or folder, read for the two things the minimal import needs: which pallet
/// this is, and which scenes it carries that have Unity content. The read follows the same bundle index
/// ConvertBonelabPallet.ps1 reads - catalog_*.json's m_InternalIds, where every shipped bundle is named
/// as `PALLET_BARCODE:<package>:<relative path>` and every scene as its `.unity` asset - so the scene
/// dropdown offers only what the adapter can actually install. Nothing is copied here; the adapter reads
/// the archive itself. Holes, tees and baskets are never read - a pallet's objects are not disc-golf
/// holes - so the window says what the import does and does not do.
/// </summary>
public sealed class PalletSource
{
    public string Path_ = "";
    public string Page = "";
    public List<PalletRow> Pallets = new();
    public List<string> Entries = new();
    public List<string> Problems = new();

    public bool IsArchive => Path_.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder a Marrow catalog ships a scene's bundle in, beside the scene's own folder.</summary>
    const string SceneFolderMarker = "_levels_scenes_level/";

    public sealed class PalletRow
    {
        public string CatalogPath = "";
        public string PalletJsonPath = "";
        public string Name = "";
        public string Version = "";
        public string Thumbnail = "";

        /// <summary>The catalog's bundle index, exactly as it is stored.</summary>
        public List<string> InternalIds = new();

        /// <summary>The `.unity` scene assets the catalog names.</summary>
        public List<string> ScenePaths = new();

        /// <summary>Scene bundles the catalog indexes, which is what a scene can be installed from.</summary>
        public int BundleCount => InternalIds.Count(id => RelativeBundlePath(id).EndsWith(".bundle", StringComparison.OrdinalIgnoreCase));

        public string Summary => $"{Name} v{Version} - {ScenePaths.Count} scene{(ScenePaths.Count == 1 ? "" : "s")}, {BundleCount} bundle(s)";
    }

    public sealed class SceneRow
    {
        public string Name = "";
        public string ScenePath = "";

        /// <summary>The scene's own bundle inside the archive, as the archive names it; empty lets the adapter look for one.</summary>
        public string Bundle = "";

        public List<string> Dependencies = new();
        public List<string> Missing = new();

        /// <summary>False when no scene bundle is paired with this scene, so it cannot be installed.</summary>
        public bool HasUnityScene => Bundle.Length > 0;

        public string Slug => Slugify(Name);

        public string Summary => HasUnityScene
            ? $"{Name} - {Path.GetFileName(Bundle)}"
            : $"{Name} - no Unity scene (no scene bundle for it)";
    }

    /// <summary>Read the archive or folder without writing anything.</summary>
    public static PalletSource Read(string path, string page = "")
    {
        var source = new PalletSource { Path_ = Path.GetFullPath(path), Page = page };
        if (source.IsArchive)
        {
            ImportRunner.ReadZipHeader(source.Path_);
            using var archive = System.IO.Compression.ZipFile.OpenRead(source.Path_);
            foreach (var entry in archive.Entries)
            {
                if (!string.IsNullOrEmpty(entry.FullName)) source.Entries.Add(entry.FullName.Replace('\\', '/'));
            }
        }
        else if (Directory.Exists(source.Path_))
        {
            foreach (var file in Directory.GetFiles(source.Path_, "*", SearchOption.AllDirectories))
            {
                source.Entries.Add(Relative(file, source.Path_));
            }
        }
        else
        {
            source.Problems.Add($"No pallet archive or folder at {source.Path_}.");
            return source;
        }

        var catalogPaths = source.Entries.Where(IsCatalogEntry).ToList();
        var palletJsonPaths = source.Entries.Where(IsPalletDescriptor).ToList();
        if (catalogPaths.Count == 0)
        {
            source.Problems.Add("This archive carries no catalog_<name>.json, so it is not a BONELAB pallet. Install a map file ZIP for a course bundle.");
            return source;
        }
        // The adapter refuses anything but one catalog and one pallet descriptor, so the window says the
        // same thing before a scene is chosen rather than letting the script name it mid-import.
        if (catalogPaths.Count != 1 || palletJsonPaths.Count != 1)
        {
            source.Problems.Add($"A BONELAB PC pallet is one catalog_*.json and one *.pallet.json; this source carries {catalogPaths.Count} catalog(s) and {palletJsonPaths.Count} pallet descriptor(s).");
            return source;
        }

        try
        {
            var catalog = JsonDocument.Parse(source.ReadEntry(catalogPaths[0])).RootElement;
            var descriptor = JsonDocument.Parse(source.ReadEntry(palletJsonPaths[0])).RootElement;
            var row = ReadCatalog(catalog, descriptor, catalogPaths[0], palletJsonPaths[0], source);
            if (row != null) source.Pallets.Add(row);
        }
        catch (Exception error)
        {
            source.Problems.Add($"The pallet catalog could not be read: {error.Message}");
        }

        if (source.Pallets.Count == 0 && source.Problems.Count == 0)
            source.Problems.Add("The pallet catalog names no scene, so there is nothing to add from it.");
        return source;
    }

    static bool IsCatalogEntry(string relative) =>
        Path.GetFileName(relative).StartsWith("catalog_", StringComparison.OrdinalIgnoreCase)
        && relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    static bool IsPalletDescriptor(string relative) =>
        Path.GetFileName(relative).EndsWith(".pallet.json", StringComparison.OrdinalIgnoreCase);

    static PalletRow ReadCatalog(JsonElement catalog, JsonElement descriptor, string catalogPath, string palletJsonPath, PalletSource source)
    {
        var row = new PalletRow
        {
            CatalogPath = catalogPath,
            PalletJsonPath = palletJsonPath,
            Name = LibraryState.ReadString(descriptor, "name"),
            Version = LibraryState.ReadString(descriptor, "version"),
            Thumbnail = LibraryState.ReadString(descriptor, "thumbnailFile"),
        };
        if (string.IsNullOrEmpty(row.Name)) row.Name = LibraryState.ReadString(catalog, "label");
        if (string.IsNullOrEmpty(row.Version)) row.Version = LibraryState.ReadString(catalog, "version");
        if (string.IsNullOrEmpty(row.Name)) row.Name = CatalogTitle(catalogPath);

        if (catalog.TryGetProperty("m_InternalIds", out var ids) && ids.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in ids.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String) row.InternalIds.Add(item.GetString() ?? "");
            }
        }
        else
        {
            source.Problems.Add("The catalog carries no m_InternalIds bundle index, so its scenes cannot be read.");
        }

        foreach (var id in row.InternalIds)
        {
            if (id.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)) row.ScenePaths.Add(id.Replace('\\', '/'));
        }
        return row;
    }

    /// <summary>The pallet's shipped name: catalog_<name>.json is a name the archive itself gives.</summary>
    static string CatalogTitle(string catalogPath)
    {
        var fileName = Path.GetFileNameWithoutExtension(catalogPath);
        var trimmed = fileName.StartsWith("catalog_", StringComparison.OrdinalIgnoreCase) ? fileName[8..] : fileName;
        return string.IsNullOrEmpty(trimmed) ? "an unnamed pallet" : trimmed;
    }

    /// <summary>
    /// The archive-relative path a bundle reference names, the way ConvertBonelabPallet.ps1 reads it:
    /// everything after the reference's last colon. A reference with no colon is not a bundle path.
    /// </summary>
    public static string RelativeBundlePath(string internalId)
    {
        var marker = internalId.LastIndexOf(':');
        if (marker < 0) return "";
        var relative = internalId.Substring(marker + 1).TrimStart('\\', '/').Replace('\\', '/');
        return relative.Length == 0 || relative.Split('/').Contains("..") ? "" : relative;
    }

    /// <summary>The catalog's scene bundles for a pallet, as archive-relative paths.</summary>
    public List<string> SceneBundlePaths(PalletRow pallet) => pallet.InternalIds
        .Select(RelativeBundlePath)
        .Where(relative => relative.Length > 0
            && relative.Contains(SceneFolderMarker, StringComparison.OrdinalIgnoreCase)
            && relative.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>
    /// The dependency bundles a Marrow catalog names, the same two the adapter carries with a scene: the
    /// pallet's monoscripts bundle and its built-in shader bundle.
    /// </summary>
    public List<string> DependencyPaths(PalletRow pallet) => pallet.InternalIds
        .Select(RelativeBundlePath)
        .Where(relative => relative.Length > 0 && SceneDependency(relative))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    static bool SceneDependency(string relative) =>
        relative.EndsWith("_monoscripts.bundle", StringComparison.OrdinalIgnoreCase)
        || relative.EndsWith("_unitybuiltinshaders.bundle", StringComparison.OrdinalIgnoreCase);

    /// <summary>The scenes the catalog names, each with the bundle it pairs with and what it needs.</summary>
    public List<SceneRow> Scenes(PalletRow pallet)
    {
        var sceneBundles = SceneBundlePaths(pallet);
        var dependencies = DependencyPaths(pallet);
        var scenes = new List<SceneRow>();
        foreach (var scenePath in pallet.ScenePaths)
        {
            var name = Path.GetFileNameWithoutExtension(scenePath);
            var row = new SceneRow { ScenePath = scenePath, Name = name };
            var slug = Canonical(name);
            var paired = sceneBundles.Where(bundle => Canonical(Path.GetFileNameWithoutExtension(bundle)) == slug).ToList();
            if (paired.Count == 0)
            {
                // A variant scene ("Hood Corner Day") ships inside its base scene's bundle.
                var baseSlug = TrimTimeOfDay(slug);
                paired = sceneBundles.Where(bundle => Canonical(Path.GetFileNameWithoutExtension(bundle)) == baseSlug).ToList();
            }
            if (paired.Count == 1) row.Bundle = paired[0];
            if (paired.Count > 1) row.Missing.Add($"scene '{name}' pairs with {paired.Count} bundles; the adapter names one itself");
            foreach (var dependency in dependencies)
            {
                row.Dependencies.Add(dependency);
                if (!HasEntry(dependency)) row.Missing.Add(dependency);
            }
            if (!HasEntry(row.Bundle)) row.Missing.Add(row.Bundle);
            scenes.Add(row);
        }
        return scenes;
    }

    /// <summary>Marrow's own comparison for a scene and its bundle: lower case, non-alphanumerics dropped.</summary>
    static string Canonical(string value) =>
        new string(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    static string TrimTimeOfDay(string slug)
    {
        foreach (var word in new[] { "day", "night", "sunset", "sunrise", "dawn", "dusk", "evening" })
        {
            if (slug.EndsWith(word) && slug.Length > word.Length) return slug[..^word.Length];
        }
        return slug;
    }

    public List<SceneRow> ScenesWithUnityContent(PalletRow pallet) => Scenes(pallet).Where(scene => scene.HasUnityScene).ToList();

    bool HasEntry(string relativePath) => Entries.Contains(relativePath, StringComparer.OrdinalIgnoreCase);

    string ReadEntry(string relativePath)
    {
        if (IsArchive)
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(Path_);
            var entry = archive.Entries.FirstOrDefault(candidate =>
                string.Equals(candidate.FullName.Replace('\\', '/'), relativePath, StringComparison.OrdinalIgnoreCase));
            return entry == null ? "" : new System.IO.StreamReader(entry.Open()).ReadToEnd();
        }
        var fullPath = Path.Combine(Path_, relativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(fullPath) ? File.ReadAllText(fullPath) : "";
    }

    static string Relative(string fullPath, string root)
    {
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(fullPath);
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full.Substring(prefix.Length).Replace('\\', '/') : full;
    }

    static string Slugify(string name)
    {
        var slug = new string(name.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
        if (slug.Length == 0) slug = "bonelab-scene";
        if (slug.Length > 40) slug = slug[..40];
        return slug;
    }

    public string SummaryLine => string.IsNullOrEmpty(Page)
        ? $"{Pallets.Count} pallet(s): {string.Join(", ", Pallets.Select(pallet => pallet.Summary))}"
        : $"{Pallets.Count} pallet(s) from {Page}";
}
