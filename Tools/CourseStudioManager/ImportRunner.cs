using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using DgmCustomCourses;

namespace DgmCourseStudioManager;

/// <summary>
/// What a course file is turned into: the hole plan, the layouts to convert, the game course the
/// runtime layouts sit over, and the id and name the library records it under. One record drives
/// both paths - the layout-only install and the built map - so the same setup is what a re-import of
/// a newer document lands on.
/// </summary>
public sealed class ConversionDraft
{
    public string DocumentPath = "";
    public string CourseId = "";
    public string CourseName = "";
    public string BaseCourse = "MinokaSprings";

    /// <summary>Retired water-drop value (ft), kept for compatibility with older import
    /// scripts. Water tiles sit at their own banks' level at any elevation, so the data
    /// stage, course JSON and hole check ignore it; passing it is harmless.</summary>
    public double WaterDrop = 5;

    /// <summary>Every layout the document holds, rather than only the one being edited.</summary>
    public bool ConvertAllLayouts = false;

    /// <summary>The layouts go into one course file's layouts array; off writes one file per layout.</summary>
    public bool MergeIntoOneCourse = true;

    /// <summary>Each game hole plays a different layout's tee, so a nine-hole course shows nine tees.</summary>
    public bool OneLayoutPerGameHole = false;

    /// <summary>The layout whose holes the table edits; the merged course's base holes come from it.</summary>
    public string EditedLayoutId = "";

    /// <summary>The plan's layouts, keyed by document layout id. Rows carry per-game-hole choices.</summary>
    public Dictionary<string, HolePlan> LayoutPlans = new();

    /// <summary>The plan entry the generator reads for the base holes, named for the layout it emits.</summary>
    public string PlanLayoutId = "";

    /// <summary>Where the person says the map's assets may be shared; recorded, never guessed.</summary>
    public string AssetPermissionReference = "";

    public List<string> LayoutIdsToConvert(StudioDocument document)
    {
        if (LayoutPlans.Values.Any(plan => plan.InstalledCourse))
            return LayoutPlans.Keys.ToList();
        var ids = ConvertAllLayouts
            ? document.Layouts.Select(layout => layout.Id).ToList()
            : new List<string> { EditedLayoutId };
        if (OneLayoutPerGameHole)
        {
            // A tee per game hole needs one layout per hole; the document's own order is the assignment.
            ids = document.Layouts.Select(layout => layout.Id).Take(Math.Max(PlanFor(EditedLayoutId).HoleCount, 1)).ToList();
        }
        return ids.Where(id => !string.IsNullOrEmpty(id)).ToList();
    }

    public HolePlan PlanFor(string layoutId)
    {
        if (LayoutPlans.TryGetValue(layoutId, out var plan)) return plan;
        var fresh = new HolePlan();
        LayoutPlans[layoutId] = fresh;
        return fresh;
    }

    /// <summary>The layout entries to play, in game order, as the layout file's layouts array.</summary>
    public List<HolePlan> OrderedPlans(StudioDocument document)
    {
        var ids = LayoutIdsToConvert(document);
        var plans = new List<HolePlan>();
        foreach (var id in ids)
        {
            var plan = PlanFor(id);
            var layout = document.Layouts.FirstOrDefault(candidate => candidate.Id == id);
            if (!plan.InstalledCourse && layout != null)
            {
                plan.LayoutId = id;
                plan.LayoutName = layout.Name;
                if (string.IsNullOrEmpty(plan.Tee)) plan.Tee = layout.Tee;
                if (string.IsNullOrEmpty(plan.Pin)) plan.Pin = layout.Pin;
            }
            plans.Add(plan);
        }
        return plans;
    }

    /// <summary>
    /// The layout file (Tools/CourseLayouts.cjs schema version 2) this draft plays, written into the
    /// staging folder so the converters read it and it travels with the built output.
    /// </summary>
    public HolePlan BuildPlanFile(StudioDocument document)
    {
        var plans = OrderedPlans(document);
        if (plans.Count == 0) throw new InvalidOperationException("No layout selected to convert.");
        var edited = PlanFor(string.IsNullOrEmpty(EditedLayoutId) ? plans[0].LayoutId : EditedLayoutId);

        if (plans.Any(plan => plan.InstalledCourse) && OneLayoutPerGameHole)
            throw new InvalidOperationException("An installed-course layout plan cannot be split one layout per game hole.");

        if (OneLayoutPerGameHole)
        {
            // One course, one layout, a different Studio tee on each game hole: the rows carry each
            // layout's own level and pin, so the game's pads land on the holes rather than on a variant.
            var merged = new HolePlan
            {
                CourseId = CourseId,
                LayoutId = plans[0].LayoutId,
                LayoutName = plans[0].LayoutName,
                Tee = plans[0].Tee,
                Pin = plans[0].Pin,
                HoleCount = Math.Min(Math.Max(edited.HoleCount, plans.Count), HolePlan.MaxHoles),
            };
            for (int position = 1; position <= merged.HoleCount; position++)
            {
                var source = position <= plans.Count ? plans[position - 1].HoleAt(position).SourceHole : position;
                var fromLayout = position <= plans.Count ? plans[position - 1] : edited;
                var row = fromLayout.HoleAt(position);
                merged.Holes[position] = new HoleSelection
                {
                    GameHoleNumber = position,
                    SourceHole = source > 0 ? source : position,
                    TeeLevel = row.TeeLevel ?? plans[position - 1].Tee,
                    PinWord = row.PinWord ?? plans[position - 1].Pin,
                    Par = position <= plans.Count ? plans[position - 1].HoleAt(position).Par : null,
                    DistanceFeet = position <= plans.Count ? plans[position - 1].HoleAt(position).DistanceFeet : 0,
                    Foliage = position <= plans.Count ? plans[position - 1].HoleAt(position).Foliage : "",
                };
            }
            merged.NormalizeLevels(document);
            return merged;
        }

        var installedPlan = plans.FirstOrDefault(plan => plan.InstalledCourse);
        var file = new HolePlan
        {
            CourseId = CourseId,
            Layouts = plans,
            InstalledCourse = installedPlan != null,
            CourseHasLayouts = installedPlan?.CourseHasLayouts ?? true,
        };
        var defaultId = string.IsNullOrEmpty(EditedLayoutId) ? plans[0].LayoutId : EditedLayoutId;
        file.LayoutId = defaultId;
        file.LayoutName = PlanFor(defaultId).LayoutName;
        file.Tee = PlanFor(defaultId).Tee;
        file.Pin = PlanFor(defaultId).Pin;
        foreach (var plan in plans) plan.NormalizeLevels(document);
        return file;
    }

    public string WritePlanFile(string stagingDirectory)
    {
        var document = StudioDocument.Read(DocumentPath);
        var plan = BuildPlanFile(document);
        PlanLayoutId = plan.LayoutId;
        var path = Path.Combine(stagingDirectory, "hole-plan.json");
        Directory.CreateDirectory(stagingDirectory);
        File.WriteAllText(path, plan.WriteJson());
        return path;
    }

    public string DefaultCourseId()
    {
        if (!string.IsNullOrEmpty(CourseId)) return CourseId;
        var slug = new string(Path.GetFileNameWithoutExtension(DocumentPath).Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray()).ToLowerInvariant();
        return slug.Length == 0 ? "ImportedCourse" : slug.Length > 24 ? slug[..24] : slug;
    }

    public string DefaultCourseName()
    {
        if (!string.IsNullOrEmpty(CourseName)) return CourseName;
        return StudioDocument.Read(DocumentPath).Name;
    }
}

/// <summary>
/// The window's actions. Every one of them runs a Tools script as a child process and streams its
/// output into the log - nothing here re-implements a converter, a validator or a package writer.
/// Content writes go through the same rules the scripts already enforce: the game must be closed,
/// an existing course is refused unless the person confirmed, a staging folder is the runner's own,
/// and what a replacement overwrites is backed up first.
/// </summary>
public sealed class ImportRunner
{
    public LibraryState State = new();
    public ScriptRunner Scripts = new();
    public Action<string> Log = _ => { };

    /// <summary>A folder under %TEMP% this runner made and cleans up; never the library.</summary>
    public string StagingRoot = Path.Combine(Path.GetTempPath(), "dgm-course-studio-" + Guid.NewGuid().ToString("N"));

    public void Say(string line) => Log(line);

    /// <summary>The plan's own refusal, before anything reaches the library.</summary>
    public void RequireGameClosed()
    {
        if (State.GameRunning) throw new InvalidOperationException("Disc Golf Masters is running. Close it before installing, importing or removing a course.");
    }

    /// <summary>
    /// A ZIP header, read from the first bytes rather than the file name. A folder picked through the
    /// Open dialog, or a file that is not a zip at all, is refused with the file named.
    /// </summary>
    public static string ReadZipHeader(string path)
    {
        if (string.IsNullOrEmpty(path)) throw new InvalidOperationException("No file chosen.");
        if (Directory.Exists(path)) throw new InvalidOperationException("That is a folder, not a map file ZIP: " + path);
        if (!File.Exists(path)) throw new InvalidOperationException("No file at " + path);
        var stream = File.OpenRead(path);
        try
        {
            var head = new byte[4];
            var read = stream.Read(head, 0, 4);
            if (read < 4) throw new InvalidOperationException($"{path} is {read} byte(s) long, which is not a ZIP.");
            if (!(head[0] == 0x50 && head[1] == 0x4b && head[2] == 0x03 && head[3] == 0x04) &&
                !(head[0] == 0x50 && head[1] == 0x4b && head[2] == 0x00 && head[3] == 0x00) &&
                !(head[0] == 0x50 && head[1] == 0x4b && head[2] == 0x53 && head[3] == 0x69))
            {
                throw new InvalidOperationException($"{path} does not carry a ZIP header (first bytes {head[0]:X2} {head[1]:X2} {head[2]:X2} {head[3]:X2}); a map file is a ZIP archive.");
            }
        }
        finally
        {
            stream.Dispose();
        }
        return path;
    }

    void CleanupStaging()
    {
        // Only this run's own staging folder, which this runner named; the library is never touched here.
        if (Directory.Exists(StagingRoot)) Directory.Delete(StagingRoot, true);
    }

    void RunScript(string script, IEnumerable<string> args, string label) => RunScriptPath(State.FindScript(script), args, label);

    /// <summary>Run a script by its exact path: the installer a map file carries inside itself.</summary>
    void RunScriptPath(string path, IEnumerable<string> args, string label)
    {
        if (!File.Exists(path)) throw new InvalidOperationException($"{Path.GetFileName(path)} is not installed. Look under {State.AppDirectory} and the plugin folder.");
        var arguments = args.ToList();
        var result = Scripts.RunPowerShell(path, arguments);
        if (!result.RanClean)
        {
            Say("command: " + ScriptRunner.ShowCommandLine(path, arguments));
            var why = result.Ran ? $"exit {result.ExitCode}" : result.Detail;
            var reason = result.LastLine;
            throw new InvalidOperationException(reason.Length > 0 ? $"{label} failed ({why}): {reason}" : $"{label} failed ({why})");
        }
    }

    /// <summary>One installed course, validated by the same validator the release tools run.</summary>
    public bool ValidateCourse(CourseEntry entry)
    {
        var script = State.FindScript("ValidateCoursePackage.ps1");
        if (!File.Exists(script))
        {
            Say("ValidateCoursePackage.ps1 is not installed; this course was not validated.");
            entry.Problem = "not validated (no validator installed)";
            return false;
        }
        var result = Scripts.RunPowerShell(script, new[] { "-CoursePath", entry.FilePath, "-PluginDirectory", State.ContentRoot });
        entry.Validated = result.ExitCode == 0;
        entry.Problem = entry.Validated ? "" : SummarizeFailure(result);
        return entry.Validated;
    }

    /// <summary>
    /// Write a layout list onto an installed course. Set-CourseLayouts.ps1 holds the rules and stages the
    /// new JSON outside the library; the staged file is then read back through the loader's own schema,
    /// because "what the game would reject" is the loader's answer. Only when that passes does the course
    /// file change; anything rejected puts the backup copy back, and the backup stays in the library's
    /// _layout-backups folder for the person.
    /// </summary>
    public bool SetCourseLayouts(CourseEntry entry, string layoutsJsonPath)
    {
        RequireGameClosed();
        var script = State.FindScript("Set-CourseLayouts.ps1");
        if (!File.Exists(script))
        {
            Say("Set-CourseLayouts.ps1 is not installed, so layouts cannot be written onto a course.");
            return false;
        }
        if (!File.Exists(layoutsJsonPath))
        {
            Say("No layout table to write.");
            return false;
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var backup = Path.Combine(State.ContentRoot, "_layout-backups", $"{entry.Id}-{stamp}.json");
        var staged = Path.Combine(StagingRoot, $"{entry.Id}-layouts.json");
        Directory.CreateDirectory(StagingRoot);
        try
        {
            RunScript(script,
                new[]
                {
                    "-CoursePath", entry.FilePath,
                    "-LayoutsPath", layoutsJsonPath,
                    "-StagingPath", staged,
                    "-BackupPath", backup,
                    "-Overwrite",
                },
                "writing the layouts");
        }
        catch (Exception error)
        {
            Say(error.Message);
            return false;
        }

        // The loader's schema is the test: this is the same read the plugin performs on the course file.
        try
        {
            var definition = CourseDefinition.Read(staged);
            Say($"The loader accepts the new course: {definition.Name} ({definition.Id}), {definition.Holes.Count} hole(s), {definition.DefinedLayouts.Count} layout(s).");
        }
        catch (Exception error)
        {
            Say($"The loader would reject the new course: {error.Message}");
            if (File.Exists(backup))
            {
                File.Copy(backup, entry.FilePath, true);
                Say("The course is as it was before this attempt.");
            }
            return false;
        }

        File.Copy(staged, entry.FilePath, true);
        File.Delete(staged);
        Say($"Layouts written onto '{entry.Id}'. The previous course JSON is at {backup}.");
        return true;
    }

    /// <summary>The hole number a layout's override entry names, or nothing when it does not name one.</summary>
    static int HoleNumberOf(JsonNode? entry) =>
        entry?["hole"] is JsonValue value && value.TryGetValue<int>(out var number) ? number : 0;

    /// <summary>
    /// Trim an installed course to the first N holes. The course's own hole list is shortened and any layout
    /// override naming a hole past N is dropped, so a layout keeps pointing at holes the course still has.
    /// The staged file is read back through the loader's own schema before it is installed, and the previous
    /// course JSON is kept beside it - the same guard the layout save uses. The holes past N are gone; only
    /// importing the course again brings them back.
    /// </summary>
    public bool TrimCourseHoles(CourseEntry entry, int count)
    {
        RequireGameClosed();
        if (count < 1 || count > HolePlan.MaxHoles)
        {
            Say($"A course plays between 1 and {HolePlan.MaxHoles} holes; {count} is not one.");
            return false;
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(File.ReadAllText(entry.FilePath));
        }
        catch (Exception error)
        {
            Say($"The course JSON could not be read: {error.Message}");
            return false;
        }
        var holes = node?["holes"] as JsonArray;
        if (holes == null)
        {
            Say("The course JSON carries no holes, so there is nothing to trim.");
            return false;
        }
        if (holes.Count <= count)
        {
            Say($"'{entry.Id}' already plays {holes.Count} hole(s); nothing was trimmed.");
            return false;
        }
        int dropped = holes.Count - count;

        var kept = new JsonArray();
        for (int index = 0; index < count; index++) kept.Add(JsonNode.Parse(holes[index].ToJsonString()));
        node!["holes"] = kept;

        int droppedOverrides = 0;
        if (node["layouts"] is JsonArray layouts)
        {
            foreach (var layout in layouts)
            {
                // The documented form is an array of overrides each naming its hole; a file keyed by hole
                // number is read the same way.
                if (layout?["holes"] is JsonArray overrides)
                {
                    foreach (var overrideEntry in overrides.Where(item => HoleNumberOf(item) > count).ToList())
                    {
                        overrides.Remove(overrideEntry);
                        droppedOverrides++;
                    }
                }
                else if (layout?["holes"] is JsonObject keyed)
                {
                    foreach (var pair in keyed.Where(pair => int.TryParse(pair.Key, out var number) && number > count).Select(pair => pair.Key).ToList())
                    {
                        keyed.Remove(pair);
                        droppedOverrides++;
                    }
                }
            }
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var backup = Path.Combine(State.ContentRoot, "_layout-backups", $"{entry.Id}-{stamp}.json");
        var staged = Path.Combine(StagingRoot, $"{entry.Id}-trimmed.json");
        Directory.CreateDirectory(StagingRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.Copy(entry.FilePath, backup, true);
        File.WriteAllText(staged, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        try
        {
            var definition = CourseDefinition.Read(staged);
            Say($"The loader accepts the trimmed course: {definition.Name} ({definition.Id}), {definition.Holes.Count} hole(s), {definition.DefinedLayouts.Count} layout(s).");
        }
        catch (Exception error)
        {
            Say($"The loader would reject the trimmed course: {error.Message}");
            File.Copy(backup, entry.FilePath, true);
            File.Delete(staged);
            Say("The course is as it was before this attempt.");
            return false;
        }

        File.Copy(staged, entry.FilePath, true);
        File.Delete(staged);
        Say($"'{entry.Id}' now plays {count} hole(s); {dropped} hole(s) and {droppedOverrides} layout override(s) past them were dropped. The previous course JSON is at {backup}.");
        return true;
    }

    static string SummarizeFailure(ScriptResult result)
    {
        var line = result.OutputLines.LastOrDefault(text => text.Contains("FAIL")) ?? result.OutputLines.LastOrDefault();
        if (!string.IsNullOrEmpty(line)) return "validation failed: " + line.Trim();
        return result.Ran ? $"validation failed (exit {result.ExitCode})" : "validation did not run: " + result.Detail;
    }

    /// <summary>An integer manifest field, or nothing when it is absent or not a number.</summary>
    static int ReadInt(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : 0;

    /// <summary>
    /// Install a map file ZIP into the library. The package's own Install-CourseModPackage.ps1 does
    /// the copying and its own manifest checks - including its refusal while the game runs; this adds
    /// the ZIP-header check, the overwrite refusal and the ledger.
    /// </summary>
    public List<CourseEntry> InstallMapFile(string zipPath, bool overwrite)
    {
        RequireGameClosed();
        ReadZipHeader(zipPath);
        // A staging folder of its own for this file: a run that failed left its extraction behind, and
        // unzipping onto it would refuse the files it already holds.
        var extracted = Path.Combine(StagingRoot, "package-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(extracted);
        ZipFile.ExtractToDirectory(zipPath, extracted);

        var manifestPath = Path.Combine(extracted, "manifest.json");
        if (!File.Exists(manifestPath)) throw new InvalidOperationException("The archive carries no manifest.json, so it is not a Course Studio course package.");
        var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath)).RootElement;
        if (LibraryState.ReadString(manifest, "packageType") != "DiscGolfMastersCourse" ||
            !manifest.TryGetProperty("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number || schema.GetInt32() != 1)
        {
            throw new InvalidOperationException($"{Path.GetFileName(zipPath)} carries a manifest this Course Studio does not read: packageType '{LibraryState.ReadString(manifest, "packageType")}', schemaVersion {ReadInt(manifest, "schemaVersion")}. Update Course Studio, or make the file with Tools/New-CourseModPackage.ps1.");
        }
        // The manifest lists its payload paths from the package root, and data/<id>.json is the file
        // the installer puts at <library>/Data/<id>.json - the same reading the package installer and
        // the editor's Install page use. Packages written before the rename list courses/<id>.json;
        // the installer maps those into Data/ on install.
        var courseNames = manifest.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Array
            ? files.EnumerateArray().Select(item => LibraryState.ReadString(item, "path"))
                .Where(path => (path.StartsWith("data/", StringComparison.OrdinalIgnoreCase) ||
                                path.StartsWith("courses/", StringComparison.OrdinalIgnoreCase)) &&
                               path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                .Select(path => Path.GetFileName(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
            : new List<string>();
        if (courseNames.Count == 0) throw new InvalidOperationException($"The manifest in {Path.GetFileName(zipPath)} lists no course JSON under data/, so nothing in it is a course.");
        var mapFileFormat = ReadInt(manifest, "mapFileFormat");
        var studioDocument = LibraryState.ReadString(manifest, "sourceStudioDocument");
        // A source document ships under Maps/ beside the card and the bundle, and lands in the
        // library's Maps folder; record its path, not just its name, so the Rebuild button can find
        // it again. Older packages carried it under Studio/; the installer maps those into Maps/.
        var studioFile = manifest.TryGetProperty("files", out var studioFiles) && studioFiles.ValueKind == JsonValueKind.Array
            ? studioFiles.EnumerateArray().Select(item => LibraryState.ReadString(item, "path"))
                .FirstOrDefault(path => ((path.StartsWith("Maps/", StringComparison.OrdinalIgnoreCase) ||
                                         path.StartsWith("Studio/", StringComparison.OrdinalIgnoreCase)) &&
                                         path.EndsWith(".dgcourse.json", StringComparison.OrdinalIgnoreCase)))
            : null;
        if (!string.IsNullOrEmpty(studioFile))
            studioDocument = Path.Combine(State.MapsFolder, Path.GetFileName(studioFile));
        Say($"Map file package: {courseNames.Count} course(s), manifest version {LibraryState.ReadString(manifest, "version")}, mapFileFormat {mapFileFormat}"
            + (string.IsNullOrEmpty(studioDocument) ? "" : $", built from {studioDocument}"));

        // Refuse an accidental overwrite before anything is copied, naming the course it would land on.
        // The ids this package writes are its manifest id plus the layout ids a multi-layout map file
        // carries; the library answers those ids, not the file names.
        var packageIds = new List<string>();
        var manifestId = LibraryState.ReadString(manifest, "id");
        if (manifestId.Length > 0) packageIds.Add(manifestId);
        if (manifest.TryGetProperty("courseIds", out var idList) && idList.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in idList.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(item.GetString())) packageIds.Add(item.GetString()!);
        }
        foreach (var name in courseNames) packageIds.Add(Path.GetFileNameWithoutExtension(name));

        var sameFile = courseNames.Select(name => Path.Combine(State.DataFolder, name))
            .Where(File.Exists)
            .ToList();
        var sameIdElsewhere = State.ListCourses()
            .Where(course => packageIds.Any(id => string.Equals(id, course.Id, StringComparison.OrdinalIgnoreCase)))
            .Where(course => !sameFile.Contains(course.FilePath, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (sameIdElsewhere.Count > 0)
        {
            // The package would write a second course JSON with an id the library already answers, and
            // the loader refuses a duplicate id. The file the library holds is not the one this package
            // replaces, so this says which file to remove rather than producing two courses.
            throw new InvalidOperationException(
            $"'{Path.GetFileName(zipPath)}' writes course id(s) {string.Join(", ", sameIdElsewhere.Select(course => course.Id))}, "
            + $"which the library already holds as {string.Join(", ", sameIdElsewhere.Select(course => Path.GetFileName(course.FilePath)))}. "
            + "Remove that course from the Courses tab first, or install this map file under a different id.");
        }
        var conflicts = sameFile.Select(path => Path.GetFileNameWithoutExtension(path)).ToList();
        if (conflicts.Count > 0 && !overwrite)
            throw new InvalidOperationException($"The library already holds {string.Join(", ", conflicts)}. Confirm the overwrite to replace them.");
        if (conflicts.Count > 0) Backup(conflicts.SelectMany(name => FilesOf(name)), "overwrite");

        // The ZIP carries its own installer, and that installer takes the package beside itself - the
        // copy under Tools/ has no manifest next to it and refuses anything but an extracted package.
        // So a package installs by its own rules, whatever Course Studio wrote it.
        var packageInstaller = Path.Combine(extracted, "Install-CourseModPackage.ps1");
        if (!File.Exists(packageInstaller))
            throw new InvalidOperationException($"{Path.GetFileName(zipPath)} carries no Install-CourseModPackage.ps1, so it is not a Course Studio map file. Export one from a course, or rebuild it with Tools/New-CourseModPackage.ps1.");
        // Windows PowerShell 5.1 has no Get-FileHash of its own; the shim sits beside the script in the
        // repo, and a package written before the packaging tool started carrying it needs that same
        // shim next to its own installer.
        var shim = State.FindScript("FileHashShim.ps1");
        if (!File.Exists(Path.Combine(extracted, "FileHashShim.ps1")) && File.Exists(shim))
        {
            File.Copy(shim, Path.Combine(extracted, "FileHashShim.ps1"));
            Say("the package carries no FileHashShim.ps1; this program's own copy was placed beside its installer.");
        }
        RunScriptPath(packageInstaller,
            overwrite ? new[] { "-PluginRoot", State.PluginFolder, "-Overwrite" } : new[] { "-PluginRoot", State.PluginFolder },
            "install");

        var installed = courseNames.Select(name => CourseEntry.Read(Path.Combine(State.DataFolder, name))).ToList();
        foreach (var entry in installed)
        {
            Say($"{entry.Id}: {(ValidateCourse(entry) ? "validates" : entry.Problem)}");
            ImportLedger.Record(State, new LedgerEntry
            {
                CourseId = entry.Id,
                InstalledUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                Kind = string.IsNullOrEmpty(studioDocument) ? "zip" : "glideline-map-file",
                Action = conflicts.Count > 0 ? "installed over an existing course" : "installed",
                PackageVersion = LibraryState.ReadString(manifest, "version"),
                AssetStoreVersion = LibraryState.ReadString(manifest, "assetStoreVersion"),
                StudioDocument = studioDocument,
                AssetPermissionReference = LibraryState.ReadString(manifest, "assetPermissionReference"),
                PalletPage = LibraryState.ReadString(manifest, "sourcePage"),
                BackupFolder = _lastBackup,
            });
        }
        CleanupStaging();
        return installed;
    }

    IEnumerable<string> FilesOf(string courseId)
    {
        var json = Path.Combine(State.DataFolder, courseId + ".json");
        if (!File.Exists(json)) return Array.Empty<string>();
        return CourseEntry.Read(json).FilesToRemove;
    }

    string _lastBackup = "";

    /// <summary>
    /// Every file a replacement or removal touches, copied aside first. Backups live in the library's
    /// own backups folder named `<course>-<date>-pre-<reason>`, newest first, and are never pruned here.
    /// </summary>
    public string Backup(IEnumerable<string> paths, string label)
    {
        var folder = Path.Combine(State.ContentRoot, "backups", $"{label}-{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")}");
        Directory.CreateDirectory(folder);
        foreach (var path in paths)
        {
            if (!File.Exists(path)) continue;
            var target = Path.Combine(folder, Path.GetFileName(path));
            File.Copy(path, target, true);
            Say("backed up " + Path.GetFileName(path));
        }
        _lastBackup = folder;
        return folder;
    }

    /// <summary>
    /// Remove a course and the files only it uses: its JSON, its card, and the map folder no other
    /// course points into. Inside the content root only, never a linked file, and an image another
    /// course still names is kept - the same deletion rules Course Editor's map catalog follows.
    /// </summary>
    public void RemoveCourse(CourseEntry entry)
    {
        RequireGameClosed();
        var everyOther = State.ListCourses().Where(candidate => candidate.Id != entry.Id).ToList();
        var files = new List<string>();
        foreach (var path in entry.FilesToRemove)
        {
            if (!InsideContentRoot(path))
            {
                Say("kept " + path + ": it is not inside the course library");
                continue;
            }
            if (IsLinked(path))
            {
                Say("kept " + path + ": it is a linked file, not a file this library holds");
                continue;
            }
            if (everyOther.Any(course => course.ReferencesFile(path)))
            {
                Say("kept " + Path.GetFileName(path) + ": another course still names it");
                continue;
            }
            files.Add(path);
        }

        var folder = Backup(files, entry.Id + "-pre-remove");
        foreach (var path in files)
        {
            File.Delete(path);
            Say("removed " + Path.GetFileName(path));
        }

        var mapFolder = entry.MapFolder;
        if (!string.IsNullOrEmpty(mapFolder) && Directory.Exists(mapFolder) && InsideContentRoot(mapFolder) && !IsLinked(mapFolder))
        {
            if (everyOther.Any(course => !string.IsNullOrEmpty(course.MapFolder) &&
                string.Equals(course.MapFolder, mapFolder, StringComparison.OrdinalIgnoreCase)))
            {
                Say("kept the map folder " + Path.GetFileName(mapFolder) + ": another course's map lives there");
            }
            else
            {
                Directory.Delete(mapFolder, true);
                Say("removed the map folder " + Path.GetFileName(mapFolder));
            }
        }

        ImportLedger.Remove(State, entry.Id);
        Say($"Removed {entry.Name} ({entry.Id}). Nothing else in the library was touched.");
    }

    /// <summary>
    /// Remove a map bundle no course plays - the orphan rows on the Maps page. Only the bundle file
    /// (and its generated overview, when no course shares that id) is taken out; the bundle is backed
    /// up first, and the check is re-run against the library as it is now, so a bundle that has since
    /// become a course's map is kept. Inside <c>Maps/</c> only, never a linked file or folder.
    /// </summary>
    public void RemoveMap(MapEntry map)
    {
        RequireGameClosed();
        if (map.HasCourse)
            throw new InvalidOperationException($"'{map.Name}' is played by {map.CourseName}. Remove that course instead, so its JSON goes with its map.");
        var bundle = string.IsNullOrEmpty(map.BundleFile) ? "" : Path.GetFullPath(map.BundleFile);
        if (string.IsNullOrEmpty(bundle) || !InsideContentRoot(bundle) ||
            !bundle.StartsWith(Path.GetFullPath(State.MapsFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"'{map.BundlePath}' is not a bundle inside the library's Maps folder.");
        if (!File.Exists(bundle))
        {
            Say($"'{map.Name}' is already gone: {map.BundlePath} is not on disk.");
            return;
        }
        var folder = Path.GetDirectoryName(bundle) ?? "";
        while (!string.IsNullOrEmpty(folder) && !string.Equals(folder, Path.GetFullPath(State.MapsFolder), StringComparison.OrdinalIgnoreCase))
        {
            if (IsLinked(folder)) throw new InvalidOperationException($"'{folder}' is a linked folder; its bundle was kept.");
            folder = Path.GetDirectoryName(folder) ?? "";
        }
        if (IsLinked(bundle)) throw new InvalidOperationException($"'{bundle}' is a linked file; it was kept.");
        if (State.ListCourses().Any(course => course.ReferencesFile(bundle)))
        {
            Say($"kept {map.BundlePath}: a course now names it");
            return;
        }

        var files = new List<string> { bundle };
        var preview = string.IsNullOrEmpty(State.PluginFolder) || string.IsNullOrEmpty(map.Id)
            ? ""
            : Path.Combine(State.PluginFolder, "CourseEditor", "assets", "maps", "imported-" + map.Id + ".png");
        if (!string.IsNullOrEmpty(preview) && File.Exists(preview) &&
            !State.ListCourses().Any(course => string.Equals(course.Id, map.Id, StringComparison.OrdinalIgnoreCase)))
        {
            files.Add(preview);
            var bounds = preview + ".bounds.json";
            if (File.Exists(bounds)) files.Add(bounds);
        }
        Backup(files, map.Id + "-pre-remove-map");
        foreach (var path in files)
        {
            File.Delete(path);
            Say("removed " + Path.GetFileName(path));
        }
        // Take an emptied bundle folder out with it, but never a folder that still holds anything.
        var current = Path.GetDirectoryName(bundle) ?? "";
        while (!string.IsNullOrEmpty(current) &&
               !string.Equals(Path.GetFullPath(current), Path.GetFullPath(State.MapsFolder), StringComparison.OrdinalIgnoreCase) &&
               current.StartsWith(Path.GetFullPath(State.MapsFolder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            try { Directory.Delete(current); } catch (IOException) { break; }
            current = Path.GetDirectoryName(current) ?? "";
        }
        Say($"Removed the bundle {map.BundlePath}. No course file was touched.");
    }

    bool InsideContentRoot(string path) =>
        path.StartsWith(Path.GetFullPath(State.ContentRoot), StringComparison.OrdinalIgnoreCase);

    static bool IsLinked(string path) =>
        (new FileInfo(path).Attributes & FileAttributes.ReparsePoint) != 0;

    /// <summary>
    /// Export an installed course back as a map file ZIP. The package writer is the same one the
    /// release tools run; an imported map needs the person to name where those assets may be shared,
    /// because the installer refuses an imported-map package without that reference.
    /// </summary>
    public string ExportZip(CourseEntry entry, string outputPath, string permissionReference, string author = "")
    {
        RequireGameClosed();
        var args = new List<string>
        {
            "-CoursePath", entry.FilePath,
            "-PluginDirectory", State.ContentRoot,
            "-OutputPath", outputPath,
        };
        if (!string.IsNullOrEmpty(author)) args.AddRange(new[] { "-Author", author });
        var siblings = State.ListCourses()
            .Where(course => course.Id != entry.Id && course.HasImportedMap && !string.IsNullOrEmpty(entry.MapFolder)
                && string.Equals(course.MapFolder, entry.MapFolder, StringComparison.OrdinalIgnoreCase))
            .Select(course => course.FilePath)
            .ToList();
        if (siblings.Count > 0) args.AddRange(new[] { "-AdditionalCoursePaths", string.Join(",", siblings) });
        if (entry.HasImportedMap)
        {
            if (string.IsNullOrWhiteSpace(permissionReference))
                throw new InvalidOperationException("This course carries an imported map; name where its assets may be shared before exporting it as a map file.");
            args.Add("-IncludeImportedAssets");
            args.AddRange(new[] { "-AssetPermissionReference", permissionReference });
        }
        var record = ImportLedger.Find(State, entry.Id);
        if (!string.IsNullOrEmpty(record?.StudioDocument))
        {
            // The filename is provenance; the full path packs the document itself under Maps/,
            // so a course installed from this zip can be edited and rebuilt from it.
            args.AddRange(new[] { "-SourceStudioDocument", Path.GetFileName(record!.StudioDocument) });
            if (File.Exists(record.StudioDocument)) args.AddRange(new[] { "-StudioDocumentPath", Path.GetFullPath(record.StudioDocument) });
        }
        RunScript("New-CourseModPackage.ps1", args, "export");
        Say("map file written: " + outputPath);
        return outputPath;
    }

    /// <summary>
    /// The layout-only path, step 6: holes, tee pads, pins, card and par from the document and the
    /// plan, with no Unity build. ConvertGlideLineCourse ports the placement, ConvertCourseLayoutJson
    /// writes the course JSON and its card into the library and validates them.
    /// </summary>
    public CourseEntry PortLayout(ConversionDraft draft)
    {
        RequireGameClosed();
        if (draft.LayoutPlans.Values.Any(plan => plan.InstalledCourse))
            throw new InvalidOperationException("Keeping every installed layout is only safe on a built-map update. Use the document's layouts for a layout-only port, or choose Build the GlideLine map.");
        var document = StudioDocument.Read(draft.DocumentPath);
        foreach (var plan in draft.OrderedPlans(document))
        {
            var problems = plan.ValidateAgainst(document);
            if (problems.Count > 0)
                throw new InvalidOperationException($"Layout '{plan.LayoutId}' is not playable: {string.Join(" ", problems)}");
        }
        var planPath = draft.WritePlanFile(StagingRoot);
        var layoutPath = Path.Combine(StagingRoot, "course-layout.json");
        var courseId = draft.DefaultCourseId();

        var portArgs = new List<string>
        {
            "-ProjectPath", draft.DocumentPath,
            "-LayoutPath", layoutPath,
            "-CatalogPath", State.CatalogPath,
            "-BaseCourse", draft.BaseCourse,
            "-LayoutFile", planPath,
            "-PlanLayout", draft.PlanLayoutId,
            "-CourseId", courseId,
            "-CourseName", draft.DefaultCourseName(),
        };
        if (File.Exists(Path.Combine(State.DataFolder, courseId + ".json")))
        {
            Backup(FilesOf(courseId), "reimport-" + courseId);
            portArgs.Add("-Overwrite");
        }
        RunScript("ConvertGlideLineCourse.ps1", portArgs, "port");

        var convertArgs = new List<string> { "-LayoutPath", layoutPath, "-PluginDirectory", State.ContentRoot };
        if (File.Exists(Path.Combine(State.DataFolder, courseId + ".json"))) convertArgs.Add("-Overwrite");
        RunScript("ConvertCourseLayoutJson.ps1", convertArgs, "convert");

        var entry = CourseEntry.Read(Path.Combine(State.DataFolder, courseId + ".json"));
        WriteCardPreview(draft.DocumentPath, entry);
        ValidateCourse(entry);
        ImportLedger.Record(State, new LedgerEntry
        {
            CourseId = entry.Id,
            InstalledUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            Kind = "glideline-port",
            Action = draft.OneLayoutPerGameHole ? "layout-only port, one layout per game hole" : "layout-only port",
            StudioDocument = draft.DocumentPath,
            StudioVersion = State.StudioVersion.Length > 0 ? State.StudioVersion : document.Version.ToString(),
            HoleCount = entry.HoleCount,
            LayoutCount = entry.LayoutCount,
            TeeLevels = string.Join(", ", draft.OrderedPlans(document).Select(plan => plan.Tee)),
            PinLabels = string.Join(", ", draft.OrderedPlans(document).Select(plan => plan.Pin)),
            AssetPermissionReference = draft.AssetPermissionReference,
            BackupFolder = _lastBackup,
        });
        Say($"Installed {entry.Name} ({entry.Id}) over {draft.BaseCourse}: {entry.HoleCount} holes, {entry.LayoutCount} layout(s).");
        CleanupStaging();
        return entry;
    }

    /// <summary>
    /// The built path: ImportStudioCourse stages the assets, the scene build and the course JSONs,
    /// and this places the bundle and its manifests into the library beside them. The fresh manifests
    /// are what go - a leftover water or shader list covers materials the new bundle dropped.
    /// </summary>
    public CourseEntry BuildMap(ConversionDraft draft)
    {
        RequireGameClosed();
        var versionNote = string.IsNullOrEmpty(State.UnityVersion) ? "" : $" - this project names {State.UnityVersion}";
        if (string.IsNullOrEmpty(State.UnityExe))
            throw new InvalidOperationException(
            $"No Unity editor found{versionNote}. Install it with Unity Hub (https://unity.com/download), then press Refresh.");
        if (string.IsNullOrEmpty(State.StudioRoot))
            throw new InvalidOperationException(
                "No GlideLine Studio checkout found, so the asset stage cannot run. Clone and build GlideLine Studio "
                + "(https://github.com/Sulphuric6297/GlideLine, then npm install there), set Studio root in settings.json, press Refresh; "
                + "or run the stage yourself: " + ScriptRunner.ShowCommandLine(
                    State.FindScript("ImportStudioCourse.ps1"),
                    new[] { "-DocumentPath", draft.DocumentPath, "-CourseId", draft.DefaultCourseId(), "-StudioRoot", "<the Studio checkout>" }));
        var document = StudioDocument.Read(draft.DocumentPath);
        foreach (var plan in draft.OrderedPlans(document))
        {
            var problems = plan.ValidateAgainst(document);
            if (problems.Count > 0)
                throw new InvalidOperationException($"Layout '{plan.LayoutId}' is not playable: {string.Join(" ", problems)}");
        }
        var planPath = draft.WritePlanFile(StagingRoot);
        var courseId = draft.DefaultCourseId();
        var output = Path.Combine(StagingRoot, "output");

        var args = new List<string>
        {
            "-DocumentPath", draft.DocumentPath,
            "-BaseCourse", draft.BaseCourse,
            "-CourseId", courseId,
            "-Id", courseId,
            "-LayoutFile", planPath,
            "-CourseName", draft.DefaultCourseName(),
            "-OutputDir", output,
            "-StudioRoot", State.StudioRoot,
        };
        if (!string.IsNullOrEmpty(State.UnityProject)) args.AddRange(new[] { "-UnityProject", State.UnityProject });
        args.AddRange(new[] { "-UnityExe", State.UnityExe });
        args.AddRange(new[] { "-WaterDrop", draft.WaterDrop.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        RunScript("ImportStudioCourse.ps1", args, "import");

        // Only course JSONs: shader-variants.json is a manifest for the map folder, and reading
        // it as a course (it carries no schemaVersion) stops every import after the first one
        // left a copy in Courses.
        var jsons = Directory.GetFiles(output, "*.json").Where(name => !Path.GetFileName(name).EndsWith("-manifest.json")
            && Path.GetFileName(name) != "provenance.json" && Path.GetFileName(name) != "hole-plan.json"
            && Path.GetFileName(name) != "shader-variants.json").ToList();
        if (jsons.Count == 0) throw new InvalidOperationException("The import wrote no course JSON into " + output);

        var bundle = Path.Combine(State.UnityProject ?? "", "build", "scene");
        if (!File.Exists(bundle)) throw new InvalidOperationException("Unity wrote no scene bundle at " + bundle);

        var mapFolder = Path.Combine(State.MapsFolder, courseId + "-map");
        var targets = jsons.Select(path => Path.Combine(State.DataFolder, Path.GetFileName(path))).ToList();
        Backup(targets, "rebuild-" + courseId);

        // What the copies replace, held in memory as well as in the backup folder, so a course that does
        // not validate puts its own JSON and card back rather than leaving a half-written course live.
        var previous = new List<(string Path, byte[]? Content)>();
        foreach (var target in targets)
            previous.Add((target, File.Exists(target) ? File.ReadAllBytes(target) : null));
        var liveCourse = targets.FirstOrDefault(path => File.Exists(path));
        if (!string.IsNullOrEmpty(liveCourse))
        {
            var namedCard = CourseEntry.Read(liveCourse!, State.ContentRoot).CourseJson.CourseCardImage;
            var cardPath = string.IsNullOrEmpty(namedCard) ? "" : Path.Combine(State.MapsFolder, namedCard);
            if (!string.IsNullOrEmpty(cardPath) && File.Exists(cardPath))
                previous.Add((cardPath, File.ReadAllBytes(cardPath)));
        }

        Directory.CreateDirectory(mapFolder);
        foreach (var json in jsons)
        {
            var target = Path.Combine(State.DataFolder, Path.GetFileName(json));
            File.Copy(json, target, true);
            Say("installed " + Path.GetFileName(json));
        }
        File.Copy(bundle, Path.Combine(mapFolder, "scene.bundle"), true);
        Say("installed scene.bundle (" + LibraryState.ShortSize(new FileInfo(bundle).Length) + ")");
        foreach (var (source, name) in Manifests(output, State.UnityProject))
        {
            if (!File.Exists(source)) continue;
            File.Copy(source, Path.Combine(mapFolder, name), true);
            Say("installed " + name);
        }
        // The hole plan travels with the map, so a re-import of a newer document lands on these holes.
        var holePlan = Path.Combine(output, "hole-plan.json");
        if (File.Exists(holePlan))
        {
            File.Copy(holePlan, Path.Combine(mapFolder, "hole-plan.json"), true);
            Say("installed hole-plan.json");
        }

        var entry = CourseEntry.Read(Path.Combine(State.DataFolder, courseId + ".json"));
        WriteCardPreview(draft.DocumentPath, entry);
        if (!ValidateCourse(entry))
        {
            // The build wrote into the library; the validator says the course the game would load is
            // broken, so the files this build replaced go back exactly as they were.
            foreach (var (path, content) in previous)
            {
                if (content == null) { if (File.Exists(path)) File.Delete(path); }
                else File.WriteAllBytes(path, content);
            }
            Say($"restored {previous.Count} file(s) the build replaced");
            throw new InvalidOperationException(
            $"'{courseId}' did not validate: {entry.Problem}. The course files this build replaced are restored; "
            + LibraryState.RelativeTo(State.ContentRoot, mapFolder) + " is left in the library and can be removed from the Courses tab.");
        }
        ImportLedger.Record(State, new LedgerEntry
        {
            CourseId = entry.Id,
            InstalledUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            Kind = "glideline-built",
            Action = "built map installed",
            StudioDocument = draft.DocumentPath,
            StudioVersion = State.StudioVersion.Length > 0 ? State.StudioVersion : document.Version.ToString(),
            AssetStoreVersion = State.StudioVersion,
            HolePlanPath = "../Maps/" + courseId + "-map/hole-plan.json",
            HoleCount = entry.HoleCount,
            LayoutCount = entry.LayoutCount,
            TeeLevels = string.Join(", ", draft.OrderedPlans(document).Select(plan => plan.Tee)),
            PinLabels = string.Join(", ", draft.OrderedPlans(document).Select(plan => plan.Pin)),
            AssetPermissionReference = draft.AssetPermissionReference,
            BackupFolder = _lastBackup,
        });
        Say($"Built and installed {entry.Name} ({entry.Id}): {entry.HoleCount} holes, {entry.LayoutCount} layout(s).");
        CleanupStaging();
        return entry;
    }

    static IEnumerable<(string Source, string Name)> Manifests(string output, string? unityProject)
    {
        yield return (Path.Combine(output, "water-manifest.json"), "water-manifest.json");
        yield return (Path.Combine(output, "shader-variants.json"), "shader-variants.json");
        yield return (Path.Combine(output, "surfaces-manifest.json"), "surfaces-manifest.json");
        if (!string.IsNullOrEmpty(unityProject))
            yield return (Path.Combine(unityProject, "Assets", "Data", "trees-manifest.json"), "trees-manifest.json");
    }

    /// <summary>
    /// The document's top-down preview as the course's card. RenderGlideLineTopDown.cjs keeps writing
    /// BMP, so the PNG conversion here is what the library's card format needs; the converter's own
    /// generated card is replaced only when the preview was actually drawn. A built course whose JSON
    /// names no card is given the preview's own file name, because the selector reads the field.
    /// </summary>
    public bool WriteCardPreview(string documentPath, CourseEntry entry)
    {
        var node = State.NodeExe;
        if (string.IsNullOrEmpty(node))
        {
            Say("No node on this machine, so the document preview was not drawn; the card the converter generated stays.");
            return false;
        }
        var script = State.FindScript("RenderGlideLineTopDown.cjs");
        if (!File.Exists(script))
        {
            Say("RenderGlideLineTopDown.cjs is not installed, so the document preview was not drawn.");
            return false;
        }
        var bmp = Path.Combine(StagingRoot, "preview.bmp");
        var png = Path.Combine(State.MapsFolder, entry.Id + "-card.png");
        // The renderer writes its BMP into staging; a preview run on its own has staged nothing yet.
        Directory.CreateDirectory(StagingRoot);
        Directory.CreateDirectory(State.MapsFolder);
        var result = Scripts.Run(node, new[] { script, documentPath, bmp });
        if (!result.RanClean || !File.Exists(bmp))
        {
            var why = result.Ran ? $"exit {result.ExitCode}" : result.Detail;
            var reason = result.LastLine;
            Say(reason.Length > 0 ? $"The preview did not render ({why}): {reason}; the card in the library stays as it was." : $"The preview did not render ({why}); the card in the library stays as it was.");
            return false;
        }
        var card = Path.Combine(State.MapsFolder, entry.CourseJson.CourseCardImage);
        if (!string.IsNullOrEmpty(entry.CourseJson.CourseCardImage) && File.Exists(card))
        {
            if (!string.Equals(Path.GetFileName(card), Path.GetFileName(png), StringComparison.OrdinalIgnoreCase))
            {
                // An authored card is the person's artwork; the preview is offered beside it rather
                // than named over it. Same file name means the preview simply replaces it.
                Say($"The course keeps its own card '{entry.CourseJson.CourseCardImage}'; the preview was written as '{Path.GetFileName(png)}' but not named in the JSON.");
                return true;
            }
            Backup(new[] { card }, "card-" + entry.Id);
        }
        CardImage.BmpToPng(bmp, png);
        var named = NameCourseCard(entry.FilePath, Path.GetFileName(png));
        if (named != null) Say(named);
        Say("card preview written: " + Path.GetFileName(png));
        return true;
    }

    /// <summary>
    /// Install a card picture the person chose. The PNG is copied into the course library under the course's
    /// own card name and named in the course JSON; the card it replaces is copied to a backup first. A file
    /// whose header is not a PNG is refused rather than written.
    /// </summary>
    public bool InstallCardImage(string sourcePng, CourseEntry entry)
    {
        var size = CardImage.ReadPngHeader(sourcePng);
        if (size == null)
        {
            Say($"'{Path.GetFileName(sourcePng)}' is not a readable PNG; the course keeps the card it has.");
            return false;
        }
        var target = Path.Combine(State.MapsFolder, entry.Id + "-card.png");
        Directory.CreateDirectory(State.MapsFolder);
        var namedCard = entry.CourseJson.CourseCardImage;
        var previous = string.IsNullOrEmpty(namedCard) ? "" : Path.Combine(State.MapsFolder, namedCard);
        if (!string.IsNullOrEmpty(previous) && File.Exists(previous) && !string.Equals(previous, target, StringComparison.OrdinalIgnoreCase))
            Backup(new[] { previous }, "card-" + entry.Id);
        File.Copy(sourcePng, target, true);
        var named = NameCourseCard(entry.FilePath, Path.GetFileName(target));
        if (named != null) Say(named);
        Say($"card installed: {Path.GetFileName(target)} ({size.Value.Width}x{size.Value.Height})");
        return true;
    }

    /// <summary>
    /// Point the course JSON at the card just written, when it names no card at all. The field is part
    /// of the documented schema (docs/COURSE_FORMAT.md); nothing else in the file is changed. Returns a
    /// line for the log, or nothing when the file already names this card.
    /// </summary>
    static string? NameCourseCard(string courseJsonPath, string cardFileName)
    {
        if (!File.Exists(courseJsonPath)) return null;
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(courseJsonPath));
            if (node == null) return null;
            var named = node["courseCardImage"]?.GetValue<string>() ?? "";
            if (string.Equals(named, cardFileName, StringComparison.OrdinalIgnoreCase)) return null;
            node["courseCardImage"] = cardFileName;
            File.WriteAllText(courseJsonPath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            return $"the course JSON now names '{cardFileName}' as its card.";
        }
        catch (Exception error)
        {
            // A course JSON this version cannot read keeps its own card field; the PNG is still there.
            return "the course JSON's card field was left as it was: " + error.Message;
        }
    }

    /// <summary>
    /// Every installed course layout, read back with <c>CourseLayouts.cjs export --document … --course …</c>
    /// so an Update can keep custom ids, hole remaps, pads, pins, pars and lengths. The map's saved
    /// hole plan disambiguates tee levels that share a position. The document named is the one the
    /// course was built from, from the ledger, falling back to the document being imported.
    /// </summary>
    public RecoveredLayout? RecoverInstalledLayout(string courseId, string documentPath)
    {
        var installed = Path.Combine(State.DataFolder, courseId + ".json");
        if (!File.Exists(installed))
        {
            Say($"'{courseId}' is not installed, so there is no layout to read back.");
            return null;
        }
        var node = State.NodeExe;
        var script = State.FindScript("CourseLayouts.cjs");
        if (string.IsNullOrEmpty(node) || !File.Exists(script))
        {
            Say("node or CourseLayouts.cjs is not on this machine, so the installed layout cannot be read back.");
            return null;
        }
        var document = LedgerDocumentFor(courseId, documentPath);
        if (string.IsNullOrEmpty(document) || !File.Exists(document))
        {
            Say($"The document '{courseId}' was built from is not on this machine, so its layout cannot be read back: {document}");
            return null;
        }
        Directory.CreateDirectory(StagingRoot);
        var outPath = Path.Combine(StagingRoot, "keep-layout.json");
        var args = new List<string> { script, "export", "--document", document, "--course", installed, "--out", outPath };
        var record = ImportLedger.Find(State, courseId);
        var savedPlan = record?.HolePlanPath ?? "";
        if (string.IsNullOrEmpty(savedPlan))
        {
            // Older libraries may not have a ledger record. The course's own mapScene still names
            // the map folder, so read its saved plan without changing any player data.
            try
            {
                var courseJson = JsonNode.Parse(File.ReadAllText(installed));
                var bundlePath = courseJson?["mapScene"]?["bundlePath"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrEmpty(bundlePath))
                {
                    var bundle = Path.GetFullPath(Path.Combine(State.ContentRoot, bundlePath.Replace('/', Path.DirectorySeparatorChar)));
                    var mapPlan = Path.Combine(Path.GetDirectoryName(bundle) ?? "", "hole-plan.json");
                    if (File.Exists(mapPlan)) savedPlan = mapPlan;
                }
            }
            catch
            {
                // A malformed course is left to the normal validator; recovery remains a refusal.
            }
        }
        if (!string.IsNullOrEmpty(savedPlan))
        {
            var fullPlan = Path.IsPathRooted(savedPlan) ? savedPlan : Path.Combine(State.DataFolder, savedPlan);
            if (File.Exists(fullPlan)) args.AddRange(new[] { "--plan", fullPlan });
            else Say($"The map's saved hole plan '{fullPlan}' is missing; ambiguous tee positions will be refused.");
        }
        else Say("No saved hole plan was found; ambiguous tee positions will be refused.");
        var result = Scripts.Run(node, args);
        if (!result.RanClean || !File.Exists(outPath))
        {
            Say("The installed course's layouts could not all be read back. " + (result.LastLine.Length > 0 ? result.LastLine : "Choose Use the document's layouts."));
            return null;
        }
        var plan = HolePlan.ParseJson(File.ReadAllText(outPath));
        var report = result.OutputLines.ToList();
        report.AddRange(plan.Problems);
        return new RecoveredLayout { Plan = plan, Report = report };
    }

    /// <summary>
    /// The document an installed course came from: the ledger's record first, because that is the file
    /// whose holes the course plays; the document being imported only when there is no record.
    /// </summary>
    public string LedgerDocumentFor(string courseId, string fallbackDocument)
    {
        var record = ImportLedger.Find(State, courseId);
        var recorded = record?.StudioDocument ?? "";
        if (string.IsNullOrEmpty(recorded)) return string.IsNullOrEmpty(fallbackDocument) ? "" : Path.GetFullPath(fallbackDocument);
        if (!string.IsNullOrEmpty(recorded))
        {
            if (File.Exists(recorded)) return Path.GetFullPath(recorded);
            Say($"The ledger names '{Path.GetFileName(recorded)}' for {courseId}, but that file is not where it was recorded; the document being imported is used instead.");
        }
        return string.IsNullOrEmpty(fallbackDocument) ? "" : Path.GetFullPath(fallbackDocument);
    }

    /// <summary>The course JSON's own layout read back from an installed course.</summary>
    public sealed class RecoveredLayout
    {
        public HolePlan Plan = new();
        public List<string> Report = new();
    }

    /// <summary>The minimal BONELAB path: one scene from the pallet, baskets at its pin spots.</summary>
    public CourseEntry ImportPallet(PalletSource source, PalletSource.PalletRow pallet, PalletSource.SceneRow scene, string courseId, string courseName,
        string baseCourse, int holeCount)
    {
        RequireGameClosed();
        var args = new List<string>
        {
            "-ArchivePath", source.Path_,
            "-SceneName", scene.Name,
            "-Id", courseId,
            "-CourseName", courseName,
            "-BaseCourse", baseCourse,
            "-HoleCount", holeCount.ToString(),
            "-PluginDirectory", State.ContentRoot,
        };
        if (!string.IsNullOrEmpty(scene.Bundle)) args.AddRange(new[] { "-SceneBundlePath", scene.Bundle });
        if (scene.Dependencies.Count > 0) args.AddRange(new[] { "-DependencyBundlePaths", string.Join(",", scene.Dependencies) });
        if (File.Exists(Path.Combine(State.DataFolder, courseId + ".json"))) Backup(FilesOf(courseId), "pallet-" + courseId);
        RunScript("ConvertBonelabPallet.ps1", args, "pallet import");

        var entry = CourseEntry.Read(Path.Combine(State.DataFolder, courseId + ".json"));
        ValidateCourse(entry);
        ImportLedger.Record(State, new LedgerEntry
        {
            CourseId = entry.Id,
            InstalledUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            Kind = "bonelab-pallet",
            Action = "BONELAB pallet scene installed",
            PalletPage = source.Page,
            AssetPermissionReference = source.Page,
            HoleCount = entry.HoleCount,
            LayoutCount = entry.LayoutCount,
            BackupFolder = _lastBackup,
        });
        Say($"Added {entry.Name} ({entry.Id}) from '{pallet.Name}' with {entry.HoleCount} hole(s).");
        Say("The pallet's holes and tees are not read; set holes, tee pads and pins in the Course Studio editor when this course needs them.");
        return entry;
    }

    /// <summary>
    /// The bundled sample course, installed as it is: one file copied into the library, refused when a
    /// course with that id is already there. This is the path a person takes before choosing a document.
    /// </summary>
    public CourseEntry InstallSampleCourse()
    {
        RequireGameClosed();
        var source = State.SampleCourseJson;
        if (string.IsNullOrEmpty(source) || !File.Exists(source))
            throw new InvalidOperationException(
            "The bundled sample course is not beside this program (Tools/Samples/SampleMeadowNine.json).");
        var target = Path.Combine(State.DataFolder, Path.GetFileName(source));
        if (File.Exists(target))
            throw new InvalidOperationException($"'{Path.GetFileName(target)}' is already in the library. Remove it first if you want a fresh copy.");
        Directory.CreateDirectory(State.DataFolder);
        File.Copy(source, target);
        var entry = CourseEntry.Read(target, State.ContentRoot);
        ValidateCourse(entry);
        ImportLedger.Record(State, new LedgerEntry
        {
            CourseId = entry.Id,
            InstalledUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            Kind = "sample",
            Action = "bundled sample course installed",
            HoleCount = entry.HoleCount,
            LayoutCount = entry.LayoutCount,
        });
        Say($"Installed {entry.Name} ({entry.Id}): {entry.HoleCount} holes, nothing to build. Open it in the Course Studio editor to change it.");
        return entry;
    }

    public void OpenFolder(string path)
    {
        if (!Directory.Exists(path))
        {
            Say("No folder to open at " + path);
            return;
        }
        Scripts.Run(Path.Combine(Environment.GetEnvironmentVariable("SystemRoot") ?? "C:\\Windows", "explorer.exe"), new[] { path });
    }

    /// <summary>Open the web editor, finding the plugin folder the game actually loads.</summary>
    public void OpenWebEditor()
    {
        var launcher = Path.Combine(State.PluginFolder, "CourseEditor", "Launch-Course-Editor.ps1");
        if (!File.Exists(launcher))
        {
            Say("The Course Editor is not installed at " + State.PluginFolder + ". Install Course Studio first.");
            return;
        }
        Say("Opening the Course Studio editor from " + State.PluginFolder + ".");
        Scripts.RunDetached(State.PowerShellExe, new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", launcher });
    }
}
