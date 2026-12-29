using DgmCustomCourses;

namespace DgmCourseStudioManager;

/// <summary>
/// The entry point. With no arguments this is the window; with one of the switches below it is the
/// same program from a command line, which is what the self test runs and what a person scripting an
/// import uses. The window is the only thing that opens a window.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var appDirectory = AppContext.BaseDirectory;
        var mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";

        switch (mode)
        {
            case "--help":
            case "-h":
                Console.WriteLine(Usage());
                return 0;
            case "--status":
                return Status(LibraryState.Detect(appDirectory));
            case "--list-maps":
                // One line per installed map bundle, the way the window's Maps tab lists them.
                foreach (var map in LibraryState.Detect(appDirectory).ListMaps())
                    Console.WriteLine($"{map.Name} ({map.Id}) | {map.BundlePath} | {LibraryState.ShortSize(map.Bytes)}"
                        + $" | {(map.HasCourse ? map.HoleCount + " hole(s) on the map" : "no course yet")}"
                        + $" | scene {map.ScenePath} | {map.Problem}");
                return 0;
            case "--roots":
                // Contributor diagnostic: the folders this program searched, nearest first.
                foreach (var root in LibraryState.AncestorRoots(appDirectory)) Console.WriteLine(root);
                return 0;
            case "--convert-card":
                // The renderer's BMP to the selector card PNG, on its own, so a person or a script can
                // convert a preview without an import.
                try
                {
                    CardImage.BmpToPng(Require(args, 1, "a BMP from RenderGlideLineTopDown.cjs"), Require(args, 2, "the PNG to write"));
                    Console.WriteLine("card PNG written");
                    return 0;
                }
                catch (Exception error)
                {
                    Console.WriteLine(error.Message);
                    return 1;
                }
            case "--selftest":
                return SelfTest.Run(appDirectory);
            case "--install-zip":
                return RunCommand(appDirectory, runner =>
                {
                    var zip = Require(args, 1, "a map file ZIP");
                    var installed = runner.InstallMapFile(zip, args.Contains("--overwrite"));
                    // The count goes to the log, not the exit code: a successful install must exit 0.
                    runner.Log($"installed {installed.Count} course(s)");
                    return 0;
                });
            case "--validate":
                return RunCommand(appDirectory, runner =>
                {
                    var id = Require(args, 1, "a course id");
                    var entry = FindCourse(runner.State, id);
                    return runner.ValidateCourse(entry) ? 0 : 1;
                });
            case "--remove-course":
                return RunCommand(appDirectory, runner =>
                {
                    var id = Require(args, 1, "a course id");
                    runner.RemoveCourse(FindCourse(runner.State, id));
                    return 0;
                });
            case "--remove-map":
                // A bundle no course plays, by its library-relative path (e.g. Maps/loose/scene.bundle).
                return RunCommand(appDirectory, runner =>
                {
                    var relative = Require(args, 1, "a bundle path under Maps/");
                    var map = runner.State.ListMaps().FirstOrDefault(candidate =>
                        !candidate.HasCourse && string.Equals(candidate.BundlePath, relative.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"No unclaimed bundle at '{relative}' in {runner.State.MapsFolder}. A bundle a course plays is removed with that course.");
                    runner.RemoveMap(map);
                    return 0;
                });
            case "--set-layouts":
                // The layout table onto an installed course, the same path the Layouts page uses: staged,
                // read back through the loader's schema, then installed, with the previous JSON kept.
                return RunCommand(appDirectory, runner =>
                {
                    var id = Require(args, 1, "a course id");
                    var entry = FindCourse(runner.State, id);
                    return runner.SetCourseLayouts(entry, Require(args, 2, "a layout table JSON")) ? 0 : 1;
                });
            case "--trim-holes":
                // Shorten an installed course to its first N holes, dropping layout overrides past them.
                return RunCommand(appDirectory, runner =>
                {
                    var id = Require(args, 1, "a course id");
                    var entry = FindCourse(runner.State, id);
                    if (!int.TryParse(Require(args, 2, "a hole count"), out var count))
                    {
                        Console.WriteLine("The hole count is a number of holes, not '" + args[2] + "'.");
                        return 2;
                    }
                    return runner.TrimCourseHoles(entry, count) ? 0 : 1;
                });
            case "--install-card":
                // A PNG picture as the course's selector card, named in the course JSON; the card it
                // replaces is backed up.
                return RunCommand(appDirectory, runner =>
                {
                    var id = Require(args, 1, "a course id");
                    var entry = FindCourse(runner.State, id);
                    return runner.InstallCardImage(Require(args, 2, "a PNG card picture"), entry) ? 0 : 1;
                });
            case "--export-zip":
                return RunCommand(appDirectory, runner =>
                {
                    var id = Require(args, 1, "a course id");
                    var entry = FindCourse(runner.State, id);
                    var outPath = Option(args, "--out") ?? Path.Combine(appDirectory, id + ".zip");
                    runner.ExportZip(entry, outPath, Option(args, "--permission") ?? "");
                    return 0;
                });
            case "--import-doc":
                // The same choice the window makes: the Studio map when its tools are here, the layout-only
                // port when they are not.
                return RunCommand(appDirectory, runner =>
                {
                    var draft = DraftFromArgs(args, runner.State);
                    var canBuild = !string.IsNullOrEmpty(runner.State.UnityExe) && !string.IsNullOrEmpty(runner.State.UnityProject);
                    runner.Log(canBuild
                        ? "the map build's tools are here, so this builds the GlideLine map (--port-course lays the holes on a game course instead)"
                        : "Unity or its project is not here, so this ports the layout onto a game course (--build-map once the tools are installed)");
                    var entry = canBuild ? runner.BuildMap(draft) : runner.PortLayout(draft);
                    return entry.Validated ? 0 : 1;
                });
            case "--port-course":
                return RunCommand(appDirectory, runner =>
                {
                    var draft = DraftFromArgs(args, runner.State);
                    var entry = runner.PortLayout(draft);
                    return entry.Validated ? 0 : 1;
                });
            case "--build-map":
                return RunCommand(appDirectory, runner =>
                {
                    var draft = DraftFromArgs(args, runner.State);
                    var entry = runner.BuildMap(draft);
                    return entry.Validated ? 0 : 1;
                });
            case "--import-pallet":
                return RunCommand(appDirectory, runner =>
                {
                    var source = PalletSource.Read(Require(args, 1, "a pallet ZIP or folder"), Option(args, "--page"));
                    var pallet = source.Pallets.FirstOrDefault() ?? throw new InvalidOperationException("The pallet archive carries no catalog.");
                    var scene = source.ScenesWithUnityContent(pallet).FirstOrDefault(candidate =>
                        string.Equals(candidate.Name, Option(args, "--scene"), StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException(
                            $"'{Option(args, "--scene")}' is not a scene in this pallet with a Unity bundle; a scene with no bundle cannot be installed.");
                    var entry = runner.ImportPallet(source, pallet, scene,
                        Option(args, "--id") ?? scene.Slug, Option(args, "--name") ?? scene.Name,
                        Option(args, "--base-course") ?? "CanonPark",
                        ParseInt(Option(args, "--holes"), 9));
                    return entry.Validated ? 0 : 1;
                });
            case "--render-preview":
                return RunCommand(appDirectory, runner =>
                {
                    var document = Require(args, 1, "a Studio course document");
                    var entry = new CourseEntry { Id = Option(args, "--id") ?? Path.GetFileNameWithoutExtension(document), CourseJson = new CourseDefinition() };
                    return runner.WriteCardPreview(document, entry) ? 0 : 1;
                });
            default:
                if (mode.StartsWith("-"))
                {
                    Console.Error.WriteLine("Unknown switch '" + mode + "'.");
                    Console.Error.WriteLine(Usage());
                    return 2;
                }
                ApplicationConfiguration.Initialize();
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                try
                {
                    Application.Run(new MainForm(appDirectory));
                }
                catch (Exception error)
                {
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "dgm-manager-crash.txt"), error.ToString());
                    return 1;
                }
                return 0;
        }
    }

    static int RunCommand(string appDirectory, Func<ImportRunner, int> action)
    {
        var runner = new ImportRunner
        {
            State = LibraryState.Detect(appDirectory),
            Log = line => Console.WriteLine(line),
        };
        try
        {
            return action(runner);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("Stopped: " + error.Message);
            return 1;
        }
    }

    static string Usage() => string.Join(Environment.NewLine,
        "Course Studio Manager - one window for the library, GlideLine course files and BONELAB pallets.",
        "",
        "  CourseStudioManager.exe                      open the window",
        "  CourseStudioManager.exe --status             where the game, plugin folder and course library are",
        "  CourseStudioManager.exe --list-maps          every installed map bundle, with the course that plays it",
        "  CourseStudioManager.exe --selftest           the offline checks, no window and no game data",
        "  CourseStudioManager.exe --install-zip <map-file.zip> [--overwrite]",
        "  CourseStudioManager.exe --validate <course-id>",
        "  CourseStudioManager.exe --remove-course <course-id>",
        "  CourseStudioManager.exe --remove-map <Maps/.../scene.bundle>",
        "      removes a bundle no course plays; a bundle a course plays is removed with that course",
        "  CourseStudioManager.exe --set-layouts <course-id> <layouts.json>",
        "      writes the layout table onto an installed course; the previous course JSON is kept",
        "  CourseStudioManager.exe --trim-holes <course-id> <count>",
        "      shortens an installed course to its first holes; overrides naming holes past them are dropped",
        "  CourseStudioManager.exe --install-card <course-id> <card.png>",
        "      installs a PNG picture as the course's card and names it in the course JSON",
        "  CourseStudioManager.exe --export-zip <course-id> [--out <zip>] [--permission <url or written permission>]",
        "  CourseStudioManager.exe --import-doc <document.dgcourse.json> [same switches]",
        "      builds the GlideLine map when Unity and its project are here, ports the layout when they are not",
        "  CourseStudioManager.exe --port-course <document.dgcourse.json> [--id <id>] [--name <name>]",
        "      [--base-course <course>] [--plan <json|csv>] [--layout <layout-id>] [--all-layouts] [--per-hole-layouts]",
        "  CourseStudioManager.exe --build-map <document.dgcourse.json> [same switches]",
        "  CourseStudioManager.exe --import-pallet <pallet.zip|folder> --scene <name> [--id <id>] [--name <name>]",
        "      [--base-course <course>] [--holes <n>] [--page <mod.io url>]",
        "  CourseStudioManager.exe --render-preview <document.dgcourse.json> [--id <course-id>]",
        "  CourseStudioManager.exe --convert-card <preview.bmp> <card.png>");

    static string Require(string[] args, int index, string what)
    {
        if (args.Length <= index || args[index].StartsWith("-")) throw new InvalidOperationException($"Expected {what} after the switch.");
        return args[index];
    }

    static string? Option(string[] args, string name)
    {
        for (int index = 0; index < args.Length; index++)
        {
            if (args[index] == name && index + 1 < args.Length) return args[index + 1];
        }
        return null;
    }

    static int ParseInt(string? text, int fallback) => int.TryParse(text, out var value) ? value : fallback;

    static CourseEntry FindCourse(LibraryState state, string id)
    {
        var entry = state.ListCourses().FirstOrDefault(candidate =>
            string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileNameWithoutExtension(candidate.FilePath), id, StringComparison.OrdinalIgnoreCase));
        if (entry == null) throw new InvalidOperationException($"No installed course named '{id}' in {state.CoursesFolder}.");
        return entry;
    }

    static ConversionDraft DraftFromArgs(string[] args, LibraryState state)
    {
        var document = Require(args, 1, "a GlideLine course document");
        var read = StudioDocument.Read(document);
        if (!read.IsStudioDocument) throw new InvalidOperationException(read.ProbeLine);

        var draft = new ConversionDraft
        {
            DocumentPath = document,
            CourseId = Option(args, "--id") ?? "",
            CourseName = Option(args, "--name") ?? "",
            BaseCourse = Option(args, "--base-course") ?? "MinokaSprings",
            WaterDrop = double.TryParse(Option(args, "--water-drop"), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var drop) ? drop : 5,
            ConvertAllLayouts = args.Contains("--all-layouts"),
            OneLayoutPerGameHole = args.Contains("--per-hole-layouts"),
            MergeIntoOneCourse = !args.Contains("--split-layouts"),
            EditedLayoutId = Option(args, "--layout") ?? read.ActiveLayout,
            AssetPermissionReference = Option(args, "--permission") ?? "",
        };
        draft.PlanLayoutId = draft.EditedLayoutId;

        var planPath = Option(args, "--plan");
        var layoutId = draft.EditedLayoutId;
        if (!string.IsNullOrEmpty(planPath))
        {
            var text = File.ReadAllText(planPath);
            var plan = text.TrimStart().StartsWith("{") ? HolePlan.ParseJson(text) : HolePlan.ParseCsv(text, layoutId);
            if (plan.InstalledCourse)
            {
                draft.EditedLayoutId = string.IsNullOrEmpty(plan.LayoutId) ? layoutId : plan.LayoutId;
                draft.PlanLayoutId = draft.EditedLayoutId;
                draft.LayoutPlans.Clear();
                if (plan.Layouts.Count > 0)
                    foreach (var entry in plan.Layouts) draft.LayoutPlans[entry.LayoutId] = entry;
                else draft.LayoutPlans[draft.EditedLayoutId] = plan;
                draft.ConvertAllLayouts = plan.Layouts.Count > 0;
                return draft;
            }
            draft.PlanFor(layoutId).Holes = plan.Holes;
            draft.PlanFor(layoutId).HoleCount = plan.HoleCount;
            draft.PlanFor(layoutId).Tee = plan.Tee;
            draft.PlanFor(layoutId).Pin = plan.Pin;
        }
        else
        {
            var plan = HolePlan.FromDocument(read, layoutId, read.Holes.Count);
            draft.PlanFor(layoutId).Holes = plan.Holes;
            draft.PlanFor(layoutId).HoleCount = plan.HoleCount;
            draft.PlanFor(layoutId).Tee = plan.Tee;
            draft.PlanFor(layoutId).Pin = plan.Pin;
        }
        if (draft.ConvertAllLayouts)
        {
            foreach (var layout in read.Layouts)
            {
                if (layout.Id == layoutId) continue;
                var plan = HolePlan.FromDocument(read, layout.Id, draft.PlanFor(layoutId).HoleCount);
                draft.PlanFor(layout.Id).Holes = plan.Holes;
                draft.PlanFor(layout.Id).HoleCount = plan.HoleCount;
                draft.PlanFor(layout.Id).Tee = plan.Tee;
                draft.PlanFor(layout.Id).Pin = plan.Pin;
            }
        }
        return draft;
    }

    static int Status(LibraryState state)
    {
        Console.WriteLine($"Game: {state.GameRoot} ({state.GameSource}); running: {state.GameRunning}");
        Console.WriteLine($"Plugin: {state.PluginFolder} ({state.PluginSource}); dll: {state.PluginDllName}");
        Console.WriteLine($"Courses: {state.ContentRoot} ({state.ContentSource}); {state.ListCourses().Count} course(s)");
        Console.WriteLine($"Maps: {state.MapsFolder}; {state.ListMaps().Count} map bundle(s)");
        Console.WriteLine($"Scripts: {state.ScriptFolder}");
        Console.WriteLine($"Catalog: {state.CatalogPath}");
        Console.WriteLine($"Unity editor: {(string.IsNullOrEmpty(state.UnityExe) ? "not found" : state.UnityExe)}");
        Console.WriteLine($"Unity project: {(string.IsNullOrEmpty(state.UnityProject) ? "not found" : state.UnityProject)}"
            + (string.IsNullOrEmpty(state.UnityVersion) ? "" : $", editor version {state.UnityVersion}"));
        Console.WriteLine($"GlideLine checkout: {(string.IsNullOrEmpty(state.StudioRoot) ? "not found" : state.StudioRoot)}"
            + (string.IsNullOrEmpty(state.StudioVersion) ? "" : $", version {state.StudioVersion}"));
        Console.WriteLine($"Sample course: {(string.IsNullOrEmpty(state.SampleCourseJson) ? "not found" : state.SampleCourseJson)}");
        Console.WriteLine($"node: {(string.IsNullOrEmpty(state.NodeExe) ? "not found" : state.NodeExe)}");
        Console.WriteLine($"Ledger: {state.LedgerPath}");
        return 0;
    }
}
