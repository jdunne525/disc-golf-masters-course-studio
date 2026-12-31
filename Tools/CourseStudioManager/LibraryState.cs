using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using DgmCustomCourses;
using Microsoft.Win32;

namespace DgmCourseStudioManager;

/// <summary>
/// Where the three things live: the game, the plugin folder the game actually loads, and the course
/// library that holds a person's Courses, Maps and catalog. They are separate folders and a person
/// moves them, so this resolves them from the mod loader's records and the pointer file rather than
/// from any path this program assumes. Course Studio's plugin folder holds program files; the library
/// is the player's content. Nothing here writes anything - LibraryState reads.
/// </summary>
public sealed class LibraryState
{
    public const string GameRecordFileName = "game-root.txt";
    public const string LoaderRecordFileName = "loader-root.txt";
    public const string LibraryPointerFileName = "course-library.txt";
    public const string PluginFolderTail = @"BepInEx\plugins\CustomCourseLoader";
    public const string DefaultPluginDllName = "CustomCourseLoader.dll";

    /// <summary>The folder this program runs from; its records and scripts sit beside it or above it.</summary>
    public string AppDirectory = "";

    /// <summary>The folders searched for records and scripts, nearest first: the exe's folder and its ancestors.</summary>
    public List<string> SearchRoots = new();

    public string GameRoot = "";
    public string GameSource = "";
    public bool GameRunning;

    public string LoaderRoot = "";
    public string PluginFolder = "";
    public string PluginSource = "";
    public string PluginDllName = DefaultPluginDllName;

    public string ContentRoot = "";
    public string ContentSource = "";

    /// <summary>The loader's own pointer file beside the plugin dll, which names the player's library folder.</summary>
    public string LibraryPointerPath => string.IsNullOrEmpty(PluginFolder) ? "" : Path.Combine(PluginFolder, LibraryPointerFileName);

    /// <summary>The path that pointer names, or nothing when it is absent, empty or not an absolute path.</summary>
    public string LibraryPointerLine = "";

    /// <summary>The scripts the window runs: the plugin folder's Tools first, then the package's.</summary>
    public string ScriptFolder = "";

    /// <summary>The generated course catalog the game writes, which the port reads base hole lengths from.</summary>
    public string CatalogPath = "";

    public string UnityExe = "";
    public string UnityProject = "";
    /// <summary>The editor version the Unity project names in ProjectSettings/ProjectVersion.txt.</summary>
    public string UnityVersion = "";
    public string StudioRoot = "";
    /// <summary>The GlideLine checkout's own version, from its package.json.</summary>
    public string StudioVersion = "";
    public string NodeExe = "";
    public string PowerShellExe = "";
    /// <summary>The bundled sample course the Import page installs as it is.</summary>
    public string SampleCourseJson = "";

    public ManagerSettings Settings = new();

    /// <summary>The import ledger, kept in the library beside the content it describes.</summary>
    public string LedgerPath => Path.Combine(ContentRoot, "import-ledger.json");

    public string DataFolder => Path.Combine(ContentRoot, "Data");
    public string MapsFolder => Path.Combine(ContentRoot, "Maps");

    public static LibraryState Detect(string appDirectory)
    {
        var state = new LibraryState
        {
            AppDirectory = Path.GetFullPath(appDirectory),
            Settings = ManagerSettings.Load(appDirectory),
            PowerShellExe = FindPowerShell(),
            NodeExe = FindNode(appDirectory),
        };
        state.SearchRoots = AncestorRoots(state.AppDirectory);

        var gameRecord = FirstRecord(state.SearchRoots, GameRecordFileName);
        var loaderRecord = FirstRecord(state.SearchRoots, LoaderRecordFileName);
        state.GameRoot = FindGameFolder(state, gameRecord);
        state.LoaderRoot = FindLoaderRoot(state, loaderRecord);

        var pluginDll = FindPluginDll(state);
        state.PluginDllName = pluginDll.Name;
        state.PluginFolder = pluginDll.Folder;
        state.PluginSource = pluginDll.Source;

        // The plugin folder is found first because the library pointer lives beside the dll, exactly
        // where the loader and the web editor read it.
        state.LibraryPointerLine = ReadPointerLine(state.LibraryPointerPath);

        // The person's own plugin folder wins before the scripts, the catalog and the sample course are
        // looked for, so every action runs against the folder the header names rather than a folder a
        // fallback search happened to find - which can be somebody's backup copy of an older install.
        if (!string.IsNullOrEmpty(state.Settings.PluginFolderOverride) && Directory.Exists(state.Settings.PluginFolderOverride))
        {
            state.PluginFolder = Path.GetFullPath(state.Settings.PluginFolderOverride);
            state.PluginSource = "from settings.json";
        }
        else if (!string.IsNullOrEmpty(state.PluginFolder))
        {
            state.PluginSource = "from " + LoaderRecordFileName;
        }

        state.ScriptFolder = FindScriptFolder(state);
        state.CatalogPath = FindCatalog(state);
        state.UnityProject = FindUnityProject(state);
        state.UnityVersion = ReadProjectEditorVersion(state.UnityProject);
        state.UnityExe = FindUnityEditor(state);
        state.StudioRoot = FindStudioCheckout(state);
        state.StudioVersion = ReadStudioVersion(state.StudioRoot);
        state.SampleCourseJson = FindSampleCourse(state);

        state.GameRunning = Process.GetProcessesByName("Disc Golf Masters").Length > 0;

        string settingsNote = "";
        if (!string.IsNullOrEmpty(state.Settings.ContentFolder) && Path.IsPathRooted(state.Settings.ContentFolder))
        {
            var chosen = Path.GetFullPath(state.Settings.ContentFolder);
            if (Directory.Exists(chosen))
            {
                state.ContentRoot = chosen;
                state.ContentSource = "from settings.json";
            }
            else
            {
                // A typed library path that is not a folder is not used: an empty folder would read as
                // "no courses installed", which is a lie about somebody's library.
                settingsNote = "settings.json names a course library that is not a folder";
            }
        }

        // Without the person's own choice, the loader's pointer answers. It is read the way
        // Runtime/ContentRoots.cs and CourseEditor/server.js read it: one line, an absolute path, and
        // the plugin folder when there is no usable line. A pointer naming a folder that is not there is
        // still the answer - the game reads nothing from it either - but the window says so instead of
        // showing an empty library as if it were the person's own.
        if (string.IsNullOrEmpty(state.ContentRoot))
        {
            if (!string.IsNullOrEmpty(state.LibraryPointerLine))
            {
                state.ContentRoot = Path.GetFullPath(state.LibraryPointerLine);
                state.ContentSource = Directory.Exists(state.ContentRoot)
                    ? "from " + LibraryPointerFileName
                    : "from " + LibraryPointerFileName + ", which names a folder that is not there";
            }
            else if (!string.IsNullOrEmpty(state.PluginFolder))
            {
                state.ContentRoot = state.PluginFolder;
                state.ContentSource = "the plugin folder";
            }
        }

        if (string.IsNullOrEmpty(state.ContentRoot) && !string.IsNullOrEmpty(state.PluginFolder))
        {
            state.ContentRoot = state.PluginFolder;
            state.ContentSource = "the plugin folder";
        }

        // The header keeps the refusal visible while naming the folder it actually uses.
        if (settingsNote.Length > 0 && !string.IsNullOrEmpty(state.ContentRoot))
            state.ContentSource = settingsNote + "; using " + state.ContentRoot;

        return state;
    }

    /// <summary>The exe's folder and the folders above it, nearest first. A bin folder is not the package.</summary>
    public static List<string> AncestorRoots(string appDirectory)
    {
        var roots = new List<string>();
        var current = appDirectory;
        for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(current); depth++)
        {
            if (Directory.Exists(current) && !roots.Contains(current, StringComparer.OrdinalIgnoreCase)) roots.Add(current);
            var parent = Path.GetDirectoryName(current);
            current = string.IsNullOrEmpty(parent) ? "" : parent;
        }
        return roots;
    }

    /// <summary>The first folder holding a record file that names an absolute path.</summary>
    public static string FirstRecord(IEnumerable<string> roots, string fileName)
    {
        foreach (var root in roots)
        {
            var candidate = Path.Combine(root, fileName);
            if (ReadPointerLine(candidate).Length > 0) return candidate;
        }
        return "";
    }
    /// <summary>A string field from a JSON document, or nothing when the field is absent or not a string.</summary>
    public static string ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    /// <summary>The first line of a pointer file: an absolute path, or nothing. Mirrors ContentRoots.</summary>
    public static string ReadPointerLine(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
        try
        {
            var first = File.ReadAllText(path).Split('\n')[0].Trim();
            return Path.IsPathRooted(first) ? first : "";
        }
        catch
        {
            return "";
        }
    }

    static string FindGameFolder(LibraryState state, string recordPath)
    {
        var line = ReadPointerLine(recordPath);
        if (LooksLikeGameFolder(line))
        {
            state.GameSource = "from " + GameRecordFileName;
            return Path.GetFullPath(line);
        }
        foreach (var candidate in SteamGameFolders())
        {
            if (LooksLikeGameFolder(candidate))
            {
                state.GameSource = "from Steam's own record";
                return Path.GetFullPath(candidate);
            }
        }
        return "";
    }

    static bool LooksLikeGameFolder(string path) =>
        !string.IsNullOrEmpty(path) && File.Exists(Path.Combine(path, "Disc Golf Masters.exe")) &&
        File.Exists(Path.Combine(path, "GameAssembly.dll"));

    /// <summary>Steam's own record of where its libraries are; the game normally lives under one of them.</summary>
    static List<string> SteamGameFolders()
    {
        var folders = new List<string>();
        foreach (var common in ScriptRunner.SteamCommonFolders())
        {
            foreach (var folder in Directory.GetDirectories(common))
            {
                // A folder ending in .bak is somebody's copy of an install, not an install: never a candidate.
                if (folder.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;
                if (folder.Contains("Disc Golf Masters", StringComparison.OrdinalIgnoreCase) && !folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                    folders.Add(folder);
            }
        }
        return folders;
    }

    static string FindLoaderRoot(LibraryState state, string recordPath)
    {
        var recorded = ReadPointerLine(recordPath);
        if (!string.IsNullOrEmpty(recorded) && Directory.Exists(recorded)) return Path.GetFullPath(recorded);

        if (!string.IsNullOrEmpty(state.GameRoot) && Directory.Exists(Path.Combine(state.GameRoot, PluginFolderTail)))
            return Path.GetFullPath(state.GameRoot);

        foreach (var root in state.SearchRoots)
        {
            var candidate = Path.Combine(root, PluginFolderTail);
            if (Directory.Exists(candidate)) return Path.GetFullPath(root);
        }
        foreach (var folder in SteamGameFolders())
        {
            if (Directory.Exists(Path.Combine(folder, PluginFolderTail))) return Path.GetFullPath(folder);
        }
        return "";
    }

    /// <summary>
    /// Which plugin folder the game loads. A loader folder means the plugin sits in its BepInEx and the
    /// dll may be renamed by the manager's switch, so both spellings are looked for; a folder that
    /// carries the dll directly wins over the record, because that is what is on disk.
    /// </summary>
    static (string Folder, string Name, string Source) FindPluginDll(LibraryState state)
    {
        if (!string.IsNullOrEmpty(state.LoaderRoot))
        {
            var folder = Path.Combine(state.LoaderRoot, PluginFolderTail);
            if (Directory.Exists(folder))
            {
                var live = Path.Combine(folder, DefaultPluginDllName);
                if (File.Exists(live)) return (folder, DefaultPluginDllName, "loader plugin folder");
                var switched = Directory.Exists(folder)
                    ? Directory.GetFiles(folder, "*.dll.disabled").FirstOrDefault(name => Path.GetFileName(name).StartsWith("CustomCourseLoader", StringComparison.OrdinalIgnoreCase))
                    : null;
                if (!string.IsNullOrEmpty(switched)) return (folder, Path.GetFileName(switched), "switched off in the loader");
            }
        }
        foreach (var root in state.SearchRoots)
        {
            var folder = Path.Combine(root, PluginFolderTail);
            if (File.Exists(Path.Combine(folder, DefaultPluginDllName))) return (folder, DefaultPluginDllName, "folder beside this program");
        }
        return ("", DefaultPluginDllName, "no plugin folder found");
    }

    /// <summary>The editor version a Unity project names, the same file ImportStudioCourse.ps1 reads.</summary>
    static string ReadProjectEditorVersion(string unityProject)
    {
        var versionFile = string.IsNullOrEmpty(unityProject) ? "" : Path.Combine(unityProject, "ProjectSettings", "ProjectVersion.txt");
        if (!File.Exists(versionFile)) return "";
        foreach (var line in File.ReadAllLines(versionFile))
        {
            if (!line.StartsWith("m_EditorVersion:")) continue;
            return line.Split(':', 2)[1].Trim();
        }
        return "";
    }

    /// <summary>The GlideLine checkout's version, as its own package.json says it.</summary>
    static string ReadStudioVersion(string studioRoot)
    {
        if (string.IsNullOrEmpty(studioRoot)) return "";
        var packageJson = Path.Combine(studioRoot, "package.json");
        if (!File.Exists(packageJson)) return "";
        try
        {
            return JsonNode.Parse(File.ReadAllText(packageJson))?["version"]?.GetValue<string>() ?? "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>The bundled sample course, beside the scripts this program runs.</summary>
    static string FindSampleCourse(LibraryState state)
    {
        foreach (var root in state.SearchRoots)
        {
            var candidate = Path.Combine(root, "Tools", "Samples", "SampleMeadowNine.json");
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }
        return "";
    }

    /// <summary>Where the app-runnable scripts are: the plugin's Tools folder, then the package's.</summary>
    static string FindScriptFolder(LibraryState state)
    {
        foreach (var root in state.SearchRoots)
        {
            var tools = Path.Combine(root, "Tools");
            if (File.Exists(Path.Combine(tools, "ConvertGlideLineCourse.ps1"))) return tools;
        }
        foreach (var root in state.SearchRoots)
        {
            var tools = Path.Combine(root, "Tools");
            if (Directory.Exists(tools)) return tools;
        }
        return Path.Combine(state.PluginFolder, "Tools");
    }

    /// <summary>A script the window runs, resolved the same way for every action.</summary>
    public string FindScript(string fileName) => Path.Combine(ScriptFolder, fileName);

    static string FindCatalog(LibraryState state)
    {
        foreach (var root in state.SearchRoots)
        {
            var candidate = Path.Combine(root, "CourseEditor", "catalog.js");
            if (File.Exists(candidate)) return candidate;
        }
        var pluginCatalog = Path.Combine(state.PluginFolder, "CourseEditor", "catalog.js");
        // The plugin folder's catalog is where the game writes it; when it is not there yet the port
        // says the base hole lengths are missing rather than inventing them.
        return pluginCatalog;
    }

    /// <summary>The Unity sandbox project the scene build runs in, when this folder carries one.</summary>
    static string FindUnityProject(LibraryState state)
    {
        if (!string.IsNullOrEmpty(state.Settings.UnityProject) && Directory.Exists(state.Settings.UnityProject))
            return Path.GetFullPath(state.Settings.UnityProject);
        foreach (var root in state.SearchRoots)
        {
            var candidate = Path.Combine(root, "_sandbox", "thunder-unity");
            if (Directory.Exists(Path.Combine(candidate, "Assets"))) return Path.GetFullPath(candidate);
        }
        return "";
    }

    /// <summary>
    /// The Unity editor: the person's setting, then the version the sandbox project names, looked for
    /// where editors install. ImportStudioCourse.ps1 settles the same thing itself; this only decides
    /// whether the window offers the built path at all.
    /// </summary>
    static string FindUnityEditor(LibraryState state)
    {
        if (!string.IsNullOrEmpty(state.Settings.UnityEditorPath) && File.Exists(state.Settings.UnityEditorPath))
            return Path.GetFullPath(state.Settings.UnityEditorPath);
        var version = ReadProjectEditorVersion(state.UnityProject);
        foreach (var root in new[] { @"C:\UnityEditors", @"C:\Program Files\Unity\Hub\Editor" })
        {
            if (!Directory.Exists(root)) continue;
            if (!string.IsNullOrEmpty(version))
            {
                var exact = Path.Combine(root, version, "Editor", "Unity.exe");
                if (File.Exists(exact)) return exact;
            }
            foreach (var folder in Directory.GetDirectories(root).OrderByDescending(name => name))
            {
                var candidate = Path.Combine(folder, "Editor", "Unity.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }
        return "";
    }

    /// <summary>The GlideLine checkout the asset stage reads. Nothing is downloaded or cloned here.</summary>
    static string FindStudioCheckout(LibraryState state)
    {
        if (!string.IsNullOrEmpty(state.Settings.StudioRoot) && Directory.Exists(state.Settings.StudioRoot))
            return Path.GetFullPath(state.Settings.StudioRoot);
        foreach (var root in state.SearchRoots)
        {
            var parent = Path.GetDirectoryName(root);
            if (string.IsNullOrEmpty(parent)) continue;
            var candidate = Path.Combine(parent, "GlideLine");
            if (File.Exists(Path.Combine(candidate, "package.json"))) return Path.GetFullPath(candidate);
        }
        return "";
    }

    /// <summary>Windows PowerShell 5.1, which is what every Tools script here is written for.</summary>
    /// <summary>Windows PowerShell 5.1, found the way ScriptRunner starts it.</summary>
    static string FindPowerShell() => ScriptRunner.PowerShellExe;

    /// <summary>node, from the editor's own portable copy first, then the machine's PATH.</summary>
    static string FindNode(string appDirectory)
    {
        var state = new LibraryState { AppDirectory = Path.GetFullPath(appDirectory) };
        state.SearchRoots = AncestorRoots(state.AppDirectory);
        foreach (var root in state.SearchRoots)
        {
            var portable = Path.Combine(root, "CourseEditor", "runtime", "node.exe");
            if (File.Exists(portable)) return portable;
        }
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrEmpty(entry)) continue;
            var candidate = Path.Combine(entry, "node.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return "";
    }

    public string PluginDllPath => string.IsNullOrEmpty(PluginFolder) ? "" : Path.Combine(PluginFolder, PluginDllName);

    /// <summary>The course list, newest first by file order; every course carries its own state.</summary>
    public List<CourseEntry> ListCourses()
    {
        var entries = new List<CourseEntry>();
        if (!Directory.Exists(DataFolder)) return entries;
        foreach (var file in Directory.GetFiles(DataFolder, "*.json").OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var entry = CourseEntry.Read(file, ContentRoot);
                entry.Problem = StateNote(entry, ContentRoot);
                entry.Badge = ImportLedger.BadgeFor(this, entry.Id);
                entries.Add(entry);
            }
            catch (Exception error)
            {
                entries.Add(new CourseEntry { FilePath = file, Id = Path.GetFileNameWithoutExtension(file), Name = Path.GetFileNameWithoutExtension(file), Problem = error.Message });
            }
        }
        return entries;
    }

    /// <summary>
    /// The map bundles installed in the library, the way the web editor's Map Explorer lists them: every
    /// bundle a course names, plus every bundle sitting in Maps/ that no course names yet. A bundle in a
    /// dependencies folder belongs to the map that asks for it and is never shown as a map of its own.
    /// </summary>
    public List<MapEntry> ListMaps()
    {
        var courses = ListCourses();
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var maps = new List<MapEntry>();
        foreach (var course in courses)
        {
            var scene = course.CourseJson.MapScene;
            if (scene == null) continue;
            var own = ResolveInLibrary(scene.BundlePath);
            if (own.Length > 0) referenced.Add(own);
            foreach (var dependency in scene.DependencyBundlePaths)
            {
                var resolved = ResolveInLibrary(dependency);
                if (resolved.Length > 0) referenced.Add(resolved);
            }
            maps.Add(MapEntry.FromCourse(course, this));
        }
        foreach (var file in BundleFiles(MapsFolder))
        {
            if (referenced.Contains(RelativeTo(ContentRoot, file))) continue;
            maps.Add(MapEntry.Orphan(file, this));
        }
        return maps.OrderBy(map => map.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A bundle path a course JSON names, resolved the way the loader resolves it and keyed the way the library shows it.</summary>
    public string ResolveInLibrary(string relativePath) =>
        string.IsNullOrEmpty(relativePath) || Path.IsPathRooted(relativePath)
            ? ""
            : RelativeTo(ContentRoot, Path.Combine(ContentRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));

    /// <summary>Bundle files under a folder, recursively: the three bundle spellings, no links, no dependency folders.</summary>
    static IEnumerable<string> BundleFiles(string directory)
    {
        if (!Directory.Exists(directory)) yield break;
        foreach (var entry in Directory.GetFileSystemEntries(directory, "*", SearchOption.TopDirectoryOnly)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
            if ((attributes & FileAttributes.Directory) != 0)
            {
                if (Regex.IsMatch(Path.GetFileName(entry), "^(?:dependencies|deps)$", RegexOptions.IgnoreCase)) continue;
                foreach (var nested in BundleFiles(entry)) yield return nested;
                continue;
            }
            var extension = Path.GetExtension(entry).ToLowerInvariant();
            if (extension is ".bundle" or ".unity3d" or ".assetbundle") yield return entry;
        }
    }

    /// <summary>How many map bundles the library holds - the header's map answer.</summary>
    public int MapCount => ListMaps().Count;

    /// <summary>Why a course is not playable yet, in the words the person acts on.</summary>
    static string StateNote(CourseEntry entry, string contentRoot)
    {
        if (entry.HoleCount == 0) return "needs setup: no holes set";
        if (entry.HasImportedMap && !entry.HasBundle)
            return "missing: " + RelativeTo(contentRoot, entry.BundlePathFull);
        if (entry.HasImportedMap && string.IsNullOrEmpty(entry.CourseJson.AutoLayout))
        {
            var unplaced = entry.CourseJson.GetEffectiveHoles(entry.CourseJson.DefaultLayout?.Id ?? "")
                .Count(hole => hole.MapTeePosition == null || hole.MapBasketPosition == null);
            if (unplaced > 0) return $"needs setup: {unplaced} hole(s) have no tee or basket on the map";
        }
        return "plays fine";
    }

    /// <summary>A path shown the way the library shows it: relative to the library root, with '/' separators.</summary>
    public static string RelativeTo(string root, string path)
    {
        var full = Path.GetFullPath(path);
        var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return full;
        return full.Substring(prefix.Length).Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>The base courses the game's own catalog names, in id order. Empty means not written yet.</summary>
    public List<BaseCourse> ReadBaseCatalog()
    {
        if (!File.Exists(CatalogPath)) return new List<BaseCourse>();
        var raw = File.ReadAllText(CatalogPath);
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start) return new List<BaseCourse>();
        try
        {
            var node = JsonNode.Parse(raw.Substring(start, end - start + 1));
            var courses = new List<BaseCourse>();
            foreach (var item in node?["courses"]?.AsArray() ?? new JsonArray())
            {
                if (item is not JsonObject course) continue;
                var id = ReadStringNode(course, "id");
                if (!BaseCourseIds.Contains(id)) continue;
                var entry = new BaseCourse { Id = id, Name = ReadStringNode(course, "name") };
                foreach (var layoutItem in course["layouts"]?.AsArray() ?? new JsonArray())
                {
                    if (layoutItem is not JsonObject layout) continue;
                    var lengths = new List<double>();
                    foreach (var hole in layout["holes"]?.AsArray() ?? new JsonArray())
                    {
                        var length = hole?["lengthMeters"]?.GetValue<double>() ?? 0;
                        if (length > 0) lengths.Add(length);
                    }
                    entry.Layouts.Add(new BaseCourseLayout
                    {
                        Id = ReadStringNode(layout, "id"),
                        Name = ReadStringNode(layout, "name"),
                        HoleLengthsMeters = lengths,
                    });
                }
                entry.Layouts.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
                if (entry.Layouts.Count > 0) courses.Add(entry);
            }
            courses.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
            return courses;
        }
        catch
        {
            // A catalog the loader wrote in a shape this version cannot read leaves the dropdown empty
            // with the same one-line answer as no catalog: the game's export is the authority.
            return new List<BaseCourse>();
        }
    }

    /// <summary>The built-in course ids a port may sit its holes over; the converter refuses any other.</summary>
    public static readonly string[] BaseCourseIds =
    {
        "CanonPark", "MinokaSprings", "BaldurDgc", "MapleHill", "ChampionsLanding", "WinthropGold", "NokiaDiscGolfPark", "Terminalen",
    };

    static string ReadStringNode(JsonObject item, string name) => item[name]?.GetValue<string>() ?? "";

    /// <summary>How many courses the catalog carries - the header's catalog line.</summary>
    public int CatalogCourseCount => ReadBaseCatalog().Count;

    public static string ShortSize(long bytes) => bytes > 1024 * 1024
        ? $"{Math.Round(bytes / (1024.0 * 1024), 1)} MB"
        : $"{Math.Max(1, Math.Round(bytes / 1024.0))} KB";
}

/// <summary>
/// One installed map bundle as the window shows it. A bundle a course names is shown with that course's
/// holes and scene path; a bundle no course names is shown on its own, because it is installed content
/// the person can see, and it is not playable until a course names its scene.
/// </summary>
public sealed class MapEntry
{
    public string Id = "";
    public string Name = "";
    /// <summary>The bundle inside the library, with '/' separators, e.g. Maps/thunder-hollow-map/scene.bundle.</summary>
    public string BundlePath = "";
    public string BundleFile = "";
    public bool Exists;
    public long Bytes;
    public string ScenePath = "";
    public bool ScenePathValid;
    public List<(string Path, bool Exists)> Dependencies = new();
    public int HoleCount;
    public int PlacedHoleCount;
    public bool HasCourse;
    public string CourseName = "";
    public string CourseId = "";
    public string PreviewFile = "";
    public string Problem = "";

    /// <summary>The map a course plays, from that course's own JSON.</summary>
    public static MapEntry FromCourse(CourseEntry course, LibraryState state)
    {
        var scene = course.CourseJson.MapScene;
        var entry = new MapEntry
        {
            Id = course.Id,
            Name = course.Name,
            BundlePath = course.HasImportedMap ? LibraryState.RelativeTo(state.ContentRoot, course.BundlePathFull) : "",
            BundleFile = course.HasImportedMap ? course.BundlePathFull : "",
            Exists = course.HasBundle,
            Bytes = course.BundleBytes,
            ScenePath = scene?.ScenePath ?? "",
            ScenePathValid = ValidScenePath(scene?.ScenePath ?? ""),
            HoleCount = course.HoleCount,
            PlacedHoleCount = course.CourseJson.Holes.Count(hole => hole.MapTeePosition != null && hole.MapBasketPosition != null),
            HasCourse = true,
            CourseName = course.Name,
            CourseId = course.Id,
            PreviewFile = GeneratedPreview(state, course.Id),
        };
        foreach (var dependency in scene?.DependencyBundlePaths ?? new List<string>())
        {
            var resolved = state.ResolveInLibrary(dependency);
            entry.Dependencies.Add((resolved.Length > 0 ? resolved : dependency, resolved.Length > 0 && File.Exists(Path.Combine(state.ContentRoot, resolved.Replace('/', Path.DirectorySeparatorChar)))));
        }
        entry.Problem = !entry.Exists ? "missing: " + entry.BundlePath
            : !entry.ScenePathValid ? "needs setup: the course names no .unity scene in this bundle"
            : entry.HoleCount == 0 ? "needs setup: no holes set"
            : entry.PlacedHoleCount == 0 ? "needs setup: no holes are placed on the map yet"
            : entry.PlacedHoleCount < entry.HoleCount ? $"needs setup: {entry.HoleCount - entry.PlacedHoleCount} hole(s) have no tee or basket on the map"
            : entry.Dependencies.Any(dependency => !dependency.Exists) ? $"missing: {entry.Dependencies.Count(dependency => !dependency.Exists)} dependency bundle(s)"
            : "plays fine";
        return entry;
    }

    /// <summary>A bundle in Maps/ that no course names. Its folder's name is its id, as the web explorer says.</summary>
    public static MapEntry Orphan(string bundleFile, LibraryState state)
    {
        var directoryName = Path.GetFileName(Path.GetDirectoryName(bundleFile) ?? "");
        var fileBase = Path.GetFileNameWithoutExtension(bundleFile);
        var id = SafeId(directoryName) ?? SafeId(fileBase) ?? "installed-map";
        return new MapEntry
        {
            Id = id,
            Name = Humanize(directoryName.Length > 0 ? directoryName : fileBase),
            BundlePath = LibraryState.RelativeTo(state.ContentRoot, bundleFile),
            BundleFile = Path.GetFullPath(bundleFile),
            Exists = File.Exists(bundleFile),
            Bytes = File.Exists(bundleFile) ? new FileInfo(bundleFile).Length : 0,
            ScenePathValid = false,
            PreviewFile = GeneratedPreview(state, id),
            Problem = "installed scene bundle - no course plays it yet",
        };
    }

    /// <summary>The overview the game's editor generated for this map, when it wrote one.</summary>
    static string GeneratedPreview(LibraryState state, string id) =>
        string.IsNullOrEmpty(id) || string.IsNullOrEmpty(state.PluginFolder)
            ? ""
            : Path.Combine(state.PluginFolder, "CourseEditor", "assets", "maps", "imported-" + id + ".png");

    /// <summary>The '.unity' path inside the bundle, the way the loader and the editor check it.</summary>
    static bool ValidScenePath(string value)
    {
        var normalized = value.Trim().Replace('\\', '/');
        if (normalized.Length == 0 || Path.IsPathRooted(normalized) || !normalized.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)) return false;
        return normalized.Split('/').All(segment => segment.Length > 0 && segment != "." && segment != "..");
    }

    /// <summary>An id the loader would accept, or null.</summary>
    static string? SafeId(string value) =>
        Regex.IsMatch(value, "^[a-z0-9_-]{1,48}$", RegexOptions.IgnoreCase) ? value.ToLowerInvariant() : null;

    /// <summary>A folder or file name read as a person would name the map.</summary>
    static string Humanize(string value) =>
        Regex.Replace(
            Regex.Replace(value, "\\.[^.]+$", "").Replace("-", " ").Replace("_", " ").Trim(),
            "\\b\\w", match => match.Value.ToUpperInvariant());

    public string MapBadge => HasCourse ? (Exists ? "map file" : "map missing") : "bundle only";

    public string SummaryLine(bool feet) =>
        $"{BundlePath}, {LibraryState.ShortSize(Bytes)}"
        + (Dependencies.Count > 0 ? $"; {Dependencies.Count} dependency bundle(s)" : "")
        + (ScenePath.Length > 0 ? $"; scene {ScenePath}" : "; no scene path")
        + (HasCourse ? $"; {HoleCount} hole(s) on the map" : "");
}

/// <summary>One built-in course the game's catalog lists, with its layouts' hole lengths in metres.</summary>
public sealed class BaseCourse
{
    public string Id = "";
    public string Name = "";
    public List<BaseCourseLayout> Layouts = new();

    public string Display => string.IsNullOrEmpty(Name) ? Id : $"{Name} ({Id})";
    public int HoleCount => Layouts.FirstOrDefault()?.HoleLengthsMeters.Count ?? 0;
    public override string ToString() => Display;
}

public sealed class BaseCourseLayout
{
    public string Id = "";
    public string Name = "";
    public List<double> HoleLengthsMeters = new();
}

/// <summary>Settings kept beside the exe, so moving the program keeps its answers. Same shape as the loader manager's.</summary>
public sealed class ManagerSettings
{
    public string ContentFolder = "";
    public string PluginFolderOverride = "";
    public string StudioRoot = "";
    public string UnityEditorPath = "";
    public string UnityProject = "";
    public string Units = "feet";

    public static ManagerSettings Load(string appDirectory)
    {
        var path = Path.Combine(appDirectory, "settings.json");
        var settings = new ManagerSettings();
        if (!File.Exists(path)) return settings;
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(path));
            if (node == null) return settings;
            settings.ContentFolder = node["contentFolder"]?.GetValue<string>() ?? "";
            settings.PluginFolderOverride = node["pluginFolder"]?.GetValue<string>() ?? "";
            settings.StudioRoot = node["studioRoot"]?.GetValue<string>() ?? "";
            settings.UnityEditorPath = node["unityEditor"]?.GetValue<string>() ?? "";
            settings.UnityProject = node["unityProject"]?.GetValue<string>() ?? "";
            settings.Units = node["units"]?.GetValue<string>() ?? "feet";
        }
        catch
        {
            // A settings file this version cannot read is left alone; the defaults are the answers.
        }
        return settings;
    }

    public void Save(string appDirectory)
    {
        var document = new JsonObject
        {
            ["contentFolder"] = ContentFolder,
            ["pluginFolder"] = PluginFolderOverride,
            ["studioRoot"] = StudioRoot,
            ["unityEditor"] = UnityEditorPath,
            ["unityProject"] = UnityProject,
            ["units"] = Units,
        };
        File.WriteAllText(Path.Combine(appDirectory, "settings.json"), document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// <summary>
/// One installed course as the window shows it. It reads the loader's own schema, so the layout and
/// variant names here are exactly what the game loads; a JSON that cannot be read is shown with the
/// error rather than skipped.
/// </summary>
public sealed class CourseEntry
{
    /// <summary>The course JSON's own path. Named FilePath so the class can still call System.IO.Path.</summary>
    public string FilePath = "";

    /// <summary>The loader's own schema for this course, read from its JSON. Internal: the loader's type is internal.</summary>
    internal CourseDefinition CourseJson = new();
    public string Id = "";
    public string Name = "";
    public string BaseCourse = "";
    public string Description = "";
    public int HoleCount;
    public int LayoutCount;
    public bool HasAutoLayout;
    public List<string> TeePads = new();
    public List<string> PinVariants = new();
    public bool HasCard;
    public string MapFolder = "";
    public bool HasBundle;
    public long BundleBytes;
    public bool HasImportedMap;
    public bool Validated;
    public string Problem = "";
    public string SourceDocument = "";

    /// <summary>
    /// Read one course JSON. `contentRoot` is the library the bundle paths are relative to - the
    /// loader resolves `Maps/<id>-map/scene.bundle` from the library root, not from the Courses folder.
    /// </summary>
    public static CourseEntry Read(string path, string contentRoot = "")
    {
        var entry = new CourseEntry { FilePath = Path.GetFullPath(path) };
        var bundleBase = string.IsNullOrEmpty(contentRoot) ? Path.GetDirectoryName(path) ?? "" : contentRoot;
        entry.CourseJson = CourseDefinition.Read(path);
        entry.Id = entry.CourseJson.Id;
        entry.Name = entry.CourseJson.Name;
        entry.BaseCourse = entry.CourseJson.BaseCourse;
        entry.Description = entry.CourseJson.Description;
        entry.HoleCount = entry.CourseJson.Holes.Count;
        entry.LayoutCount = entry.CourseJson.DefinedLayouts.Count;
        entry.HasAutoLayout = !string.IsNullOrEmpty(entry.CourseJson.AutoLayout);
        entry.TeePads = entry.CourseJson.GetEffectiveHoles(entry.CourseJson.DefaultLayout?.Id ?? "").Select(hole => hole.TeeVariant)
            .Where(variant => !string.IsNullOrEmpty(variant)).Distinct().ToList();
        entry.PinVariants = entry.CourseJson.GetEffectiveHoles(entry.CourseJson.DefaultLayout?.Id ?? "").Select(hole => hole.PinVariant)
            .Where(variant => !string.IsNullOrEmpty(variant)).Distinct().ToList();
        // Cards live in Maps\ beside the source document and the bundle, not beside the JSON.
        var cardBase = string.IsNullOrEmpty(contentRoot) ? Path.GetDirectoryName(path) ?? ""
            : Path.Combine(contentRoot, "Maps");
        entry.HasCard = !string.IsNullOrEmpty(entry.CourseJson.CourseCardImage)
            && File.Exists(Path.Combine(cardBase, entry.CourseJson.CourseCardImage));

        var mapScene = entry.CourseJson.MapScene;
        entry.HasImportedMap = mapScene != null && !string.IsNullOrEmpty(mapScene.BundlePath);
        if (entry.HasImportedMap)
        {
            entry.BundlePathFull = Path.GetFullPath(Path.Combine(bundleBase, mapScene!.BundlePath.Replace('/', Path.DirectorySeparatorChar)));
            entry.MapFolder = Path.GetDirectoryName(entry.BundlePathFull) ?? "";
            entry.HasBundle = File.Exists(entry.BundlePathFull);
            entry.BundleBytes = entry.HasBundle ? new FileInfo(entry.BundlePathFull).Length : 0;
        }

        var provenance = Path.Combine(Path.GetDirectoryName(path) ?? "", "provenance.json");
        if (File.Exists(provenance))
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(provenance));
                entry.SourceDocument = node?["document"]?.GetValue<string>() ?? "";
            }
            catch
            {
                // Provenance is a note; a broken note says nothing about whether the course loads.
            }
        }
        return entry;
    }

    /// <summary>The bundle file the course's mapScene names, resolved the way the loader resolves it.</summary>
    public string BundlePathFull = "";

    /// <summary>The files that belong to this course alone: its JSON in Data\, its card and per-hole
    /// cards in Maps\, and its map folder.</summary>
    public List<string> FilesToRemove
    {
        get
        {
            var files = new List<string> { FilePath };
            var maps = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(FilePath) ?? "") ?? "", "Maps");
            if (!string.IsNullOrEmpty(CourseJson.CourseCardImage)) files.Add(Path.Combine(maps, CourseJson.CourseCardImage));
            foreach (var hole in CourseJson.Holes)
            {
                if (!string.IsNullOrEmpty(hole.CardImage)) files.Add(Path.Combine(maps, hole.CardImage));
            }
            return files.Where(File.Exists).ToList();
        }
    }

    /// <summary>
    /// Whether this course names a file - its JSON, a card, or its map bundle. A removal keeps a file
    /// another course still points at, which is what makes a shared map folder safe.
    /// </summary>
    public bool ReferencesFile(string path)
    {
        var full = Path.GetFullPath(path);
        if (string.Equals(FilePath, full, StringComparison.OrdinalIgnoreCase)) return true;
        var maps = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(FilePath) ?? "") ?? "", "Maps");
        if (!string.IsNullOrEmpty(CourseJson.CourseCardImage) &&
            string.Equals(Path.Combine(maps, CourseJson.CourseCardImage), full, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var hole in CourseJson.Holes)
        {
            if (!string.IsNullOrEmpty(hole.CardImage) &&
                string.Equals(Path.Combine(maps, hole.CardImage), full, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return HasImportedMap && string.Equals(BundlePathFull, full, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// How the course got its map, which is separate from where it came from: a course with a bundled
    /// scene, a course whose bundle is not on disk, or a course playing the game's own map.
    /// </summary>
    public string MapBadge => HasBundle ? "map file" : HasImportedMap ? "map missing" : "original map";

    /// <summary>
    /// GLIDELINE or BONELAB, from the ledger record this app wrote; empty for a course this app did not
    /// install. The courses list shows nothing else.
    /// </summary>
    public string Badge = "";

    /// <summary>The line the courses list shows, in feet or metres as the window says.</summary>
    public string SummaryLine(bool feet)
    {
        var holes = HoleCount + (HoleCount == 1 ? " hole" : " holes");
        var layouts = LayoutCount > 0 ? $"{LayoutCount} layout{(LayoutCount == 1 ? "" : "s")}" : "1 layout";
        var pads = TeePads.Count > 0 ? "tees " + string.Join("/", TeePads) : "no tee pads set";
        var map = MapBadge + (HasBundle ? $" ({LibraryState.ShortSize(BundleBytes)})" : "");
        return $"{holes}, {layouts}; {pads}; {map}";
    }

    /// <summary>The length in the plan's units: metres with one decimal, feet rounded.</summary>
    public static string LengthText(double feet, bool showFeet) =>
        showFeet ? $"{Math.Round(feet)} ft" : $"{Math.Round(feet * 0.3048, 1)} m";

    // No par line here: which par a hole plays depends on the layout the game is on, so the course list
    // does not print one. The Course layouts page is where a layout's pars are shown and edited.
}
