using System.IO.Compression;
using System.Text.Json;

namespace DgmCourseStudioManager;

/// <summary>
/// The offline checks, run with no window and no game data: the plan parse and hole-order rules, the
/// ZIP-header rule, the named tee and pin variants, the Studio document and pallet readers, and the
/// library list against a disposable folder in %TEMP%. A check that would write to a person's library
/// asserts the file list instead of writing.
/// </summary>
public static class SelfTest
{
    static readonly List<string> Failures = new();
    static int _checks;

    public static int Run(string appDirectory)
    {
        var root = Path.Combine(Path.GetTempPath(), "dgm-course-studio-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            ZipHeaderRules(root);
            PlanRoundTrip(root);
            HoleOrderRules(root);
            NamedVariants();
            StudioDocumentReader(root);
            CsvPlanRules(root);
            LibraryList(root);
            RemoveMapRules(root);
            LibraryPointerRules(root);
            MapListingRules(root);
            MapFileRules(root);
            LedgerRoundTrip(root);
            PalletReader(root);
            CardConversion(root);
            PreviewCardRules(root, appDirectory);
            CardImageInstallRules(root, appDirectory);
            TrimHoleRules(root, appDirectory);
            PageTextRules(root);
            DraftPlanShapes(root);
            UpdateRules(root);
            SettingsRules(root);
            ScrollRules();
            RowPageScrollRules(root);
            LayoutRules(root);
            ScriptResolution(appDirectory);
            SourceGuardRules(appDirectory);
            SteamLaunchRule();
        }
        finally
        {
            Directory.Delete(root, true);
        }
        foreach (var failure in Failures) Console.Error.WriteLine("FAIL " + failure);
        Console.WriteLine($"{_checks - Failures.Count}/{_checks} self-test checks passed.");
        return Failures.Count;
    }

    static void Check(bool condition, string what, string detail = "")
    {
        _checks++;
        if (!condition) Failures.Add(what + (detail.Length == 0 ? "" : " -- " + detail));
        else Console.WriteLine("ok   " + what);
    }

    /// <summary>The header's Play via Steam button launches the game through Steam's run URL for
    /// App ID 2819400 - the appmanifest the installers read - not a guessed exe path.</summary>
    static void SteamLaunchRule()
    {
        Check(MainForm.SteamRunUrl == "steam://run/2819400", "Play via Steam opens steam://run/2819400");
    }

    static void ZipHeaderRules(string root)
    {
        var src = Path.Combine(root, "zip-src");
        Directory.CreateDirectory(src);
        var notZip = Path.Combine(src, "notes.txt");
        File.WriteAllText(notZip, "This is a plain text file, not a map file.");
        var headerFailed = false;
        try { ImportRunner.ReadZipHeader(notZip); } catch (Exception error) { headerFailed = error.Message.Contains("notes.txt"); }
        Check(headerFailed, "a file without a ZIP header is refused and named");

        var zip = Path.Combine(root, "map-file.zip");
        ZipFile.CreateFromDirectory(src, zip);
        var accepted = false;
        try { ImportRunner.ReadZipHeader(zip); accepted = true; } catch { accepted = false; }
        Check(accepted, "a ZIP archive is accepted by its header, not its file name");

        var folder = Path.Combine(root, "a-folder");
        Directory.CreateDirectory(folder);
        var folderRefused = false;
        try { ImportRunner.ReadZipHeader(folder); } catch (Exception error) { folderRefused = error.Message.Contains("folder"); }
        Check(folderRefused, "a folder chosen through the Open dialog is refused as not a ZIP");
    }

    static StudioDocument WriteDocument(string root, string fileName, int holeCount, string[] teeLevels, string[] pins)
    {
        var layouts = new List<string>
        {
            """{"id":"layout-a","name":"A","tee":"white","pin":"a"}""",
            """{"id":"layout-b","name":"B","tee":"blue","pin":"b"}""",
        };
        var holes = new List<string>();
        var items = new List<string>();
        for (int number = 1; number <= holeCount; number++)
        {
            holes.Add($$"""{"id":"hole-{{number}}","number":{{number}},"par":{{(number % 2) + 3}},"fairwayWidth":42}""");
            foreach (var level in teeLevels)
                items.Add($$"""{"type":"tee","holeId":"hole-{{number}}","level":"{{level}}","x":{{100 + number * 10}},"y":100}""");
            foreach (var pin in pins)
                items.Add($$"""{"type":"basket","holeId":"hole-{{number}}","position":"{{pin}}","x":{{200 + number * 10}},"y":100}""");
        }
        items.Add("""{"type":"area","holeId":"hole-1","kind":"water","ob":false,"points":[]}""");
        items.Add("""{"type":"area","holeId":"hole-2","kind":"water","ob":false,"points":[]}""");
        items.Add("""{"type":"area","holeId":"hole-3","kind":"water","ob":false,"points":[]}""");
        items.Add("""{"type":"area","holeId":"hole-1","ob":true,"points":[]}""");
        items.Add("""{"type":"area","holeId":"hole-2","ob":true,"points":[]}""");
        items.Add("""{"type":"area","holeId":"hole-3","ob":true,"points":[]}""");
        items.Add("""{"type":"line","holeId":"hole-1","kind":"ob","points":[]}""");
        items.Add("""{"type":"mando","holeId":"hole-1"}""");
        for (int tree = 0; tree < 5; tree++) items.Add("{\"type\":\"tree\",\"holeId\":\"hole-" + ((tree % holeCount) + 1) + "\"}");
        items.Add("""{"type":"structure","holeId":"hole-1"}""");
        var json = $$"""
        {
          "version": 1,
          "id": "selftest-course",
          "name": "Self Test Course",
          "activeLayout": "layout-a",
          "canvas": { "width": 1200, "height": 900 },
          "gridSize": 20,
          "terrainHeights": { "0,0": 1.0, "20,0": 2.0 },
          "layouts": [{{string.Join(",", layouts)}}],
          "holes": [{{string.Join(",", holes)}}],
          "items": [{{string.Join(",", items)}}]
        }
        """;
        var path = Path.Combine(root, fileName);
        File.WriteAllText(path, json);
        return StudioDocument.Read(path);
    }

    static void PlanRoundTrip(string root)
    {
        var document = WriteDocument(root, "round-trip.dgcourse.json", 12, new[] { "white", "blue", "green" }, new[] { "a", "b" });
        var plan = HolePlan.FromDocument(document, "layout-a", 9);
        Check(plan.HoleCount == 9, "a plan from a twelve-hole document plays nine holes");
        Check(plan.HoleAt(9).SourceHole == 9, "the ninth game hole plays Studio hole 9");
        Check(plan.HoleAt(1).Par == document.Holes[0].DocumentPar, "the plan carries the document's par");
        Check(plan.HoleAt(1).DistanceFeet > 0, "the plan carries a playing distance read from the document");

        var text = plan.WriteJson();
        Check(text.Contains("\"schemaVersion\": 2") && text.Contains("\"defaultLayout\""), "the plan file is written as layout schema version 2");
        Check(text.Contains("\"layouts\"") && text.Contains("\"holeCount\""), "the plan file names its layouts and the holes played");
        var back = HolePlan.ParseJson(text);
        Check(back.HoleCount == plan.HoleCount && back.HoleAt(4).SourceHole == plan.HoleAt(4).SourceHole, "the plan survives being read back");
        Check(back.HoleAt(1).TeeLevel == plan.HoleAt(1).TeeLevel, "the tee level survives being read back");
    }

    static void HoleOrderRules(string root)
    {
        var document = WriteDocument(root, "order.dgcourse.json", 18, new[] { "white", "blue" }, new[] { "a", "b" });
        var plan = HolePlan.FromDocument(document, "layout-a", 18);
        plan.SetHoleCount(9);
        Check(plan.HoleCount == 9 && !plan.Holes.ContainsKey(10), "trimming to nine drops the rows past the ninth hole");
        plan.SetHoleCount(40);
        Check(plan.HoleCount == HolePlan.MaxHoles, "the plan never plays more than eighteen holes");

        plan.HoleAt(3).SourceHole = 30;
        var problems = plan.ValidateAgainst(document);
        Check(problems.Any(line => line.Contains("Studio hole 30")), "a game hole naming a Studio hole the document lacks is refused by name");

        // A document whose holes carry no number still gets an order, the way the converters number them.
        var path = Path.Combine(root, "unnumbered.dgcourse.json");
        File.WriteAllText(path, """
        {"version":1,"id":"unnumbered","name":"Unnumbered","layouts":[{"id":"l","name":"L","tee":"blue","pin":"a"}],
         "holes":[{"id":"h1"},{"id":"h2"},{"id":"h3"}],
         "items":[{"type":"tee","holeId":"h1","level":"blue","x":0,"y":0},{"type":"basket","holeId":"h1","position":"a","x":40,"y":0},
                  {"type":"tee","holeId":"h2","level":"blue","x":0,"y":10},{"type":"basket","holeId":"h2","position":"a","x":40,"y":10},
                  {"type":"tee","holeId":"h3","level":"blue","x":0,"y":20},{"type":"basket","holeId":"h3","position":"a","x":40,"y":20}]}
        """);
        var unnumbered = StudioDocument.Read(path);
        Check(unnumbered.Holes.Select(hole => hole.Number).SequenceEqual(new[] { 1, 2, 3 }), "holes with no number are numbered in order");

        // A layout is an override: holes the document does not pair with its tee keep the base tee,
        // so a blue layout over a white-only hole validates; only a row that picks another tee the
        // hole lacks is refused.
        var partialPath = Path.Combine(root, "partial.dgcourse.json");
        File.WriteAllText(partialPath, """
        {"version":1,"id":"partial","name":"Partial","layouts":[{"id":"l","name":"L","tee":"blue","pin":"a"}],
         "holes":[{"id":"h1","number":1},{"id":"h2","number":2}],
         "items":[{"type":"tee","holeId":"h1","level":"blue","x":0,"y":0},{"type":"basket","holeId":"h1","position":"a","x":40,"y":0},
                  {"type":"tee","holeId":"h2","level":"white","x":0,"y":10},{"type":"basket","holeId":"h2","position":"a","x":40,"y":10}]}
        """);
        var partial = StudioDocument.Read(partialPath);
        var overridePlan = HolePlan.FromDocument(partial, "l", 2);
        Check(overridePlan.ValidateAgainst(partial).Count == 0, "a layout over a hole without its tee keeps the base tee instead of failing");
        overridePlan.HoleAt(2).TeeLevel = "red";
        Check(overridePlan.ValidateAgainst(partial).Any(line => line.Contains("'red' tee")), "a row picking a tee the hole lacks is refused by name");
    }

    static void NamedVariants()
    {
        Check(HolePlan.PadForLevel("white") == "Default" && HolePlan.PadForLevel("gold") == "Yellow", "the Studio levels that have a game pad name it");
        Check(HolePlan.PadForLevel("green") == "" && HolePlan.PadForLevel("purple") == "", "green and purple are kept as names, not rounded onto a nearby pad");
        Check(HolePlan.StudioLevels.Any(entry => entry.Level == "green") && HolePlan.StudioLevels.Any(entry => entry.Level == "purple"),
            "green and purple appear in the list the window shows");
        Check(HolePlan.StudioWordForPad("Blue") == "blue", "a pad reads back to the Studio level it came from");
        Check(HolePlan.PinForWord("d") == "Yellow" && HolePlan.WordForPin("Red") == "c", "pin labels and the game's pin variants agree");

        var root = Path.Combine(Path.GetTempPath(), "dgm-course-studio-variants-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var document = WriteDocument(root, "levels.dgcourse.json", 4, new[] { "white", "blue", "green", "purple" }, new[] { "a", "b", "c" });
        var levels = HolePlan.LevelsToShow(document);
        Check(levels.Contains("green") && levels.Contains("purple"), "the tee dropdown names every level the document holds");
        Check(HolePlan.PinsToShow(document).Contains("c"), "the pin dropdown carries the labels the document carries");
        Directory.Delete(root, true);
    }

    static void StudioDocumentReader(string root)
    {
        var document = WriteDocument(root, "read.dgcourse.json", 5, new[] { "white", "blue", "gold" }, new[] { "a", "b" });
        Check(document.IsStudioDocument, "a version 1 document with holes reads as a Studio course file");
        Check(document.Layouts.Count == 2 && document.ActiveLayout == "layout-a", "the document's layouts and its default are read");
        Check(document.TeeLevelsPresent.Contains("gold"), "the tee levels the document carries are listed");
        Check(document.TreeCount == 5 && document.WaterOutlineCount == 3 && document.ObAreaCount == 3 && document.ObLineCount == 1,
            "trees, water and out-of-bounds are counted",
            $"trees {document.TreeCount}, water {document.WaterOutlineCount}, ob areas {document.ObAreaCount}, ob lines {document.ObLineCount}");
        var probe = document.ProbeLine;
        Check(probe.Contains("Self Test Course") && probe.Contains("5 holes") && probe.Contains("layouts"), "the probe line says the file in one plain line");

        var notDocument = Path.Combine(root, "layout-only.json");
        File.WriteAllText(notDocument, """{"id":"something","holes":[]}""");
        var refused = StudioDocument.Read(notDocument);
        Check(!refused.IsStudioDocument && refused.ProbeLine.Contains("not a GlideLine Studio course document"), "a file that is not a Studio document is refused, with a use named");

        // The generated game course file shares the source's stem without the .dgcourse part, so picking
        // it must name it as the installed course file, not as a version error, and a rebuild must fall
        // back to the recorded source instead of failing on it.
        var courseJson = Path.Combine(root, "selftest-course.json");
        File.WriteAllText(courseJson, """{"schemaVersion":2,"id":"selftest-course","name":"Self Test Course","baseCourse":"MinokaSprings","holes":[{"par":3,"lengthMeters":96}]}""");
        var picked = StudioDocument.Read(courseJson);
        Check(!picked.IsStudioDocument && picked.IsInstalledCourseJson && picked.SchemaVersion == 2 && picked.CourseJsonId == "selftest-course",
            "an installed course file is recognised by its schema, not by a version error");
        Check(picked.Problems.Any(line => line.Contains("installed course file") && line.Contains(".dgcourse.json")),
            "the refusal says the picked file is the installed course file and a rebuild needs its source");
        var resolved = StudioDocument.ResolveRebuildDocument(courseJson, Path.Combine(root, "read.dgcourse.json"), "selftest-course");
        Check(resolved.IsStudioDocument && resolved.FallbackPickedPath == Path.GetFullPath(courseJson) && resolved.FilePath == Path.GetFullPath(Path.Combine(root, "read.dgcourse.json")),
            "a rebuild picking the installed course file falls back to the recorded source document");
        var otherCourse = StudioDocument.ResolveRebuildDocument(courseJson, Path.Combine(root, "read.dgcourse.json"), "some-other-course");
        Check(!otherCourse.IsStudioDocument && otherCourse.FallbackPickedPath.Length == 0, "a course file for another course does not fall back to this course's source");
        var missingRecord = StudioDocument.ResolveRebuildDocument(courseJson, Path.Combine(root, "no-such.dgcourse.json"), "selftest-course");
        Check(!missingRecord.IsStudioDocument && missingRecord.Problems.Count > 0, "a missing recorded source stays refused, with the reason kept");
        Check(StudioDocument.IsStudioDocumentFile(Path.Combine(root, "read.dgcourse.json")) && !StudioDocument.IsStudioDocumentFile(courseJson) && !StudioDocument.IsStudioDocumentFile(Path.Combine(root, "no-such.dgcourse.json")),
            "only a real Studio document is pre-selected in the rebuild picker, never the generated course file");
    }

    static void CsvPlanRules(string root)
    {
        var document = WriteDocument(root, "csv.dgcourse.json", 10, new[] { "white", "blue", "green" }, new[] { "a", "b" });
        var plan = HolePlan.FromDocument(document, "layout-a", 9);
        plan.HoleAt(2).SourceHole = 5;
        plan.HoleAt(2).TeeLevel = "green";
        plan.HoleAt(2).PinWord = "b";
        plan.HoleAt(2).Par = 4;
        plan.HoleAt(3).PinWord = "a";
        plan.HoleAt(3).Par = null;

        var csv = plan.ToCsv();
        Check(csv.StartsWith("pos,hole,pad,pin,par"), "the table exports the repo hole-plan CSV");
        Check(csv.Contains("2,5,green,B,4"), "a remapped hole writes its Studio hole, its named level, its pin and its par");
        var row3 = csv.Split('\n')[3].Split(',');
        Check(row3[1] == "" && row3[4] == "",
            "a row that plays its own hole leaves the hole column blank, and a blank par means leave it to the document",
            "row 3 reads: " + csv.Split('\n')[3]);
        var read = HolePlan.ParseCsv(csv, "layout-a");
        Check(read.HoleCount == 9, "the last row is the last hole the course plays");
        Check(read.HoleAt(2).SourceHole == 5 && read.HoleAt(2).TeeLevel == "green", "a row's Studio hole and its tee level read back");
        Check(read.HoleAt(2).Par == 4, "a row's par reads back");
        Check(read.HoleAt(2).PadChoice.Length == 0, "green keeps no pad until the person picks one");
        Check(read.HoleAt(3).Par == null, "a blank par stays blank");
        Check(!read.Holes.ContainsKey(10), "rows past the last hole are not read");
        Check(read.Problems.Count == 0, "a plan-shaped file reads with nothing reported");

        // The game pad column names a pad; the document's own level stays in the row behind it.
        var padCsv = "pos,hole,pad,pin,par\n1,,blue,A,3\n2,6,yellow,B,4\n";
        var pads = HolePlan.ParseCsv(padCsv, "layout-a");
        Check(pads.HoleAt(1).Pad == "Blue" && pads.HoleAt(1).TeeLevel == "blue", "a pad word reads as the pad and its document level");
        Check(pads.HoleAt(2).Pad == "Yellow" && pads.HoleAt(2).SourceHole == 6, "gold and yellow are the same pad");

        // The older three-column form the editor used to write still reads.
        var legacy = "hole,tee,pin\n1,white,A\n4,red,B\n";
        var old = HolePlan.ParseCsv(legacy, "layout-a");
        Check(old.HoleCount == 4 && old.HoleAt(1).Pad == "Default" && old.HoleAt(4).PinWord == "b",
            "the older hole,tee,pin file still reads, with position and hole the same number",
            $"count {old.HoleCount}, hole 1 pad '{old.HoleAt(1).Pad}', hole 4 pin '{old.HoleAt(4).PinWord}', problems {string.Join("; ", old.Problems)}");

        var broken = "pos,hole,pad,pin,par\n1,,mauve,A,3\n2,,blue,A,11\n3,,blue,Z\n";
        var refused = HolePlan.ParseCsv(broken, "layout-a");
        Check(refused.Problems.Count == 3, "a row that cannot be used is reported, not guessed");
        Check(refused.Problems.Any(line => line.Contains("mauve")), "the report names the tee pad that is not one");

        var foreign = "layout,pos,hole,pad,pin,par\nB,3,4,blue,b,3\n";
        var skipped = HolePlan.ParseCsv(foreign, "layout-a");
        Check(skipped.Holes.Count == 0 && skipped.Layouts.Count == 1, "rows naming another layout are read and kept beside the plan, not applied");
        Check(skipped.Layouts[0].LayoutId == "B" && skipped.Layouts[0].HoleAt(3).Pad == "Blue", "the other layout's rows are kept as its own plan");
    }

    static void LibraryList(string root)
    {
        var library = Path.Combine(root, "library");
        Directory.CreateDirectory(Path.Combine(library, "Courses"));
        Directory.CreateDirectory(Path.Combine(library, "Maps"));

        var imported = Path.Combine(library, "Courses", "needs-map.json");
        File.WriteAllText(imported, """
        {"schemaVersion":2,"id":"needs-map","name":"Needs Map","baseCourse":"MinokaSprings",
         "courseCardImage":"needs-map-card.png",
         "mapScene":{"scenePath":"Assets/Scenes/needs-map.unity","bundlePath":"Maps/needs-map-map/scene.bundle","dependencyBundlePaths":[]},
         "holes":[{"par":3,"lengthMeters":100,"teeVariant":"Blue","pinVariant":"Default","mapTeePosition":{"x":0,"y":0,"z":0},"mapBasketPosition":{"x":30,"y":0,"z":0}}]}
        """);
        File.WriteAllText(Path.Combine(library, "Courses", "needs-map-card.png"), "not a real png, a stand-in");
        Directory.CreateDirectory(Path.Combine(library, "Maps", "needs-map-map"));
        File.WriteAllText(Path.Combine(library, "Maps", "needs-map-map", "scene.bundle"), "PK\x03\x04 not a real bundle, a stand-in");
        File.WriteAllText(Path.Combine(library, "Courses", "shares-card.json"), """
        {"schemaVersion":2,"id":"shares-card","name":"Shares Card","baseCourse":"CanonPark",
         "courseCardImage":"needs-map-card.png",
         "holes":[{"par":3,"lengthMeters":60,"teeVariant":"Default","pinVariant":"Default"}]}
        """);
        File.WriteAllText(Path.Combine(library, "Courses", "shares-map.json"), """
        {"schemaVersion":2,"id":"shares-map","name":"Shares Map","baseCourse":"CanonPark",
         "mapScene":{"scenePath":"Assets/Scenes/needs-map.unity","bundlePath":"Maps/needs-map-map/scene.bundle","dependencyBundlePaths":[]},
         "holes":[{"par":4,"lengthMeters":120,"teeVariant":"Blue","pinVariant":"Default","mapTeePosition":{"x":0,"y":0,"z":0},"mapBasketPosition":{"x":36,"y":0,"z":0}}]}
        """);

        var playable = Path.Combine(library, "Courses", "original-nine.json");
        File.WriteAllText(playable, """
        {"schemaVersion":2,"id":"original-nine","name":"Original Nine","baseCourse":"CanonPark","holes":[
          {"par":3,"lengthMeters":60,"teeVariant":"Default","pinVariant":"Default"},
          {"par":5,"lengthMeters":150,"teeVariant":"Blue","pinVariant":"Blue"}]}
        """);

        var broken = Path.Combine(library, "Courses", "broken.json");
        File.WriteAllText(broken, "{ this is not json");

        var state = LibraryState.Detect(root);
        state.ContentRoot = library;
        var entries = state.ListCourses();
        Check(entries.Count == 5, "every course file is listed, including one that cannot be read",
            "listed: " + string.Join(", ", entries.Select(entry => entry.Id)));

        var needsMap = entries.First(entry => entry.Id == "needs-map");
        Check(needsMap.MapBadge == "map file", "the bundle beside the library is found");
        Check(needsMap.Problem == "plays fine", "a course with its map and its positions says it plays fine");
        Check(needsMap.HasCard, "the card beside the course JSON is found");
        // The badge is where the course came from, never how its map is stored; a course this app did
        // not install carries no badge at all.
        Check(needsMap.Badge.Length == 0, "a course with no record here carries no badge");
        var original = entries.First(entry => entry.Id == "original-nine");
        Check(original.MapBadge == "original map" && original.Problem == "plays fine", "a playable course carries no complaint");
        Check(original.SummaryLine(true).Contains("tees Default/Blue"), "the courses line names the tee pads the game loads");
        Check(entries.First(entry => entry.Id == "broken").Problem.Length > 0, "a course JSON that cannot be read is shown with its error");

        // A bundle that is not there says which file, relative to the library, not a paraphrase.
        File.Delete(Path.Combine(library, "Maps", "needs-map-map", "scene.bundle"));
        var missing = state.ListCourses().First(entry => entry.Id == "needs-map");
        Check(missing.Problem == "missing: Maps/needs-map-map/scene.bundle", "a missing bundle is named from the library root",
            $"'{missing.Problem}' with library {library}");
        Check(missing.MapBadge == "map missing", "the row says the map is missing");
        Directory.CreateDirectory(Path.Combine(library, "Maps", "needs-map-map"));
        File.WriteAllText(Path.Combine(library, "Maps", "needs-map-map", "scene.bundle"), "PK\x03\x04 stand-in");

        Check(needsMap.FilesToRemove.Count == 2, "a course's own files are the JSON and its card, nothing else");
        Check(original.FilesToRemove.Count == 1, "a course with no card removes only its JSON");

        var runner = new ImportRunner { State = state, Log = _ => { } };
        if (!state.GameRunning)
        {
            runner.RemoveCourse(original);
            Check(!File.Exists(playable), "removing a course takes its JSON out of the library");
            Check(File.Exists(imported), "removing a course leaves every other course alone");
            Check(Directory.Exists(Path.Combine(library, "backups")), "what a removal took out was backed up first");
            runner.RemoveCourse(needsMap);
            Check(!File.Exists(imported), "removing a course takes its own JSON out");
            Check(File.Exists(Path.Combine(library, "Courses", "needs-map-card.png")),
                "a card another course still names is kept");
            Check(Directory.Exists(Path.Combine(library, "Maps", "needs-map-map")),
                "the map folder is kept while another course's bundle still lives there");
            runner.RemoveCourse(state.ListCourses().First(course => course.Id == "shares-map"));
            Check(!Directory.Exists(Path.Combine(library, "Maps", "needs-map-map")),
                "once no course points into the map folder, the removal takes it");
            Check(ImportLedger.Find(state, "needs-map") == null,
                "the ledger no longer claims a removed course is installed");
        }
    }

    /// <summary>
    /// Removing a bundle no course plays: the bundle and its emptied folder go, the other bundle and
    /// the course that plays it stay, and a bundle a course names is refused outright.
    /// </summary>
    static void RemoveMapRules(string root)
    {
        var library = Path.Combine(root, "remove-map-library");
        var orphanFolder = Path.Combine(library, "Maps", "loose");
        var claimedFolder = Path.Combine(library, "Maps", "claimed-map");
        Directory.CreateDirectory(orphanFolder);
        Directory.CreateDirectory(claimedFolder);
        Directory.CreateDirectory(Path.Combine(library, "Courses"));
        File.WriteAllText(Path.Combine(orphanFolder, "scene.bundle"), "orphan stand-in");
        File.WriteAllText(Path.Combine(claimedFolder, "scene.bundle"), "claimed stand-in");
        File.WriteAllText(Path.Combine(library, "Courses", "claimed.json"), """
        {"schemaVersion":2,"id":"claimed","name":"Claimed","baseCourse":"CanonPark",
         "mapScene":{"scenePath":"Assets/Scenes/Claimed.unity","bundlePath":"Maps/claimed-map/scene.bundle"},
         "holes":[{"par":3,"lengthMeters":60}]}
        """);
        var state = LibraryState.Detect(root);
        state.ContentRoot = library;
        var runner = new ImportRunner { State = state, Log = _ => { } };
        if (!state.GameRunning)
        {
            var orphan = state.ListMaps().First(map => !map.HasCourse);
            Check(orphan.BundlePath == "Maps/loose/scene.bundle", "the unclaimed bundle is listed without a course");
            runner.RemoveMap(orphan);
            Check(!File.Exists(Path.Combine(orphanFolder, "scene.bundle")) && !Directory.Exists(orphanFolder),
                "removing an orphan bundle takes the bundle and its emptied folder");
            Check(File.Exists(Path.Combine(claimedFolder, "scene.bundle")) && File.Exists(Path.Combine(library, "Courses", "claimed.json")),
                "the claimed bundle and its course survive an orphan removal");
            Check(Directory.Exists(Path.Combine(library, "backups")), "what the orphan removal took out was backed up first");
            var refused = false;
            try { runner.RemoveMap(state.ListMaps().First(map => map.HasCourse)); } catch (InvalidOperationException) { refused = true; }
            Check(refused && File.Exists(Path.Combine(claimedFolder, "scene.bundle")),
                "a bundle a course plays is refused, and stays on disk");
        }
    }

    /// <summary>
    /// Which folder the library is. The loader reads one pointer line beside its dll, and so do the web
    /// editor and the package installer, so the window reads the same line - a plugin folder that holds
    /// program files is not the person's library.
    /// </summary>
    static void LibraryPointerRules(string root)
    {
        var game = Path.Combine(root, "pointer-game");
        var plugin = Path.Combine(game, @"BepInEx\plugins\CustomCourseLoader");
        Directory.CreateDirectory(plugin);
        File.WriteAllText(Path.Combine(plugin, "CustomCourseLoader.dll"), "a stand-in plugin dll");
        File.WriteAllText(Path.Combine(root, LibraryState.LoaderRecordFileName), game);
        var app = Path.Combine(root, "pointer-app");
        Directory.CreateDirectory(app);
        var library = Path.Combine(root, "pointer-library");
        Directory.CreateDirectory(Path.Combine(library, "Courses"));
        File.WriteAllText(Path.Combine(library, "Courses", "one.json"), """
        {"schemaVersion":2,"id":"one","name":"One","baseCourse":"CanonPark","holes":[{"par":3,"lengthMeters":60}]}
        """);

        var pointer = Path.Combine(plugin, LibraryState.LibraryPointerFileName);
        File.WriteAllText(pointer, library + "\n");
        var state = LibraryState.Detect(app);
        Check(state.LibraryPointerLine == library, "the pointer line beside the dll is read", state.LibraryPointerLine);
        Check(state.ContentRoot == library, "the library the pointer names is the library the window lists");
        Check(state.ContentSource.Contains("course-library.txt"), "the header says the library came from the pointer");
        Check(state.CoursesFolder == Path.Combine(library, "Courses"), "the courses come from the pointer's library");
        Check(state.ListCourses().Count == 1, "the pointer's library is what is counted");

        var elsewhere = Path.Combine(root, "pointer-other-library");
        Directory.CreateDirectory(Path.Combine(elsewhere, "Courses"));
        var settings = new ManagerSettings { ContentFolder = elsewhere };
        settings.Save(app);
        var chosen = LibraryState.Detect(app);
        Check(chosen.ContentRoot == elsewhere, "the folder the person chose in the panel wins over the pointer");
        Check(chosen.ContentSource == "from settings.json", "the header says the library came from settings.json");

        settings.ContentFolder = "";
        settings.Save(app);
        File.Delete(pointer);
        var noPointer = LibraryState.Detect(app);
        Check(noPointer.ContentRoot == plugin, "with no pointer the content stays beside the dll, as an older install does");
        Check(noPointer.ContentSource == "the plugin folder", "the header says the plugin folder is the library");

        File.WriteAllText(pointer, "pointer-library");
        var relative = LibraryState.Detect(app);
        Check(relative.ContentRoot == plugin, "a pointer line that is not an absolute path is not used");

        var gone = Path.Combine(root, "pointer-gone-library");
        File.WriteAllText(pointer, gone);
        var missing = LibraryState.Detect(app);
        Check(missing.ContentRoot == gone, "a pointer naming a folder that is not there is still the library, as the loader reads it");
        Check(missing.ContentSource.Contains("not there"), "the header says the pointer names a folder that is not there");
        Check(missing.ListCourses().Count == 0, "a library folder that is not there lists nothing, with the reason in the header");
    }

    /// <summary>
    /// The installed map bundles, the way the web editor's Map Explorer lists them: a bundle a course
    /// names is that course's map, a bundle in Maps/ that no course names is shown on its own, and a
    /// dependency bundle is never a map of its own.
    /// </summary>
    static void MapListingRules(string root)
    {
        var library = Path.Combine(root, "map-list");
        Directory.CreateDirectory(Path.Combine(library, "Courses"));
        Directory.CreateDirectory(Path.Combine(library, "Maps"));
        File.WriteAllText(Path.Combine(library, "Courses", "hollow.json"), """
        {"schemaVersion":2,"id":"hollow","name":"Thunder Hollow","baseCourse":"CanonPark",
         "mapScene":{"scenePath":"Assets/Scenes/ThunderHollow.unity","bundlePath":"Maps/hollow-map/scene.bundle",
                     "dependencyBundlePaths":["Maps/dependencies/trees.bundle"]},
         "holes":[{"par":3,"lengthMeters":90,"mapTeePosition":{"x":0,"y":0,"z":0},"mapBasketPosition":{"x":40,"y":0,"z":0}},
                  {"par":4,"lengthMeters":130,"mapTeePosition":{"x":40,"y":0,"z":0},"mapBasketPosition":{"x":90,"y":0,"z":10}}]}
        """);
        // A course whose map is named but whose holes sit on the layout is the loader's own shape, so its
        // map row says what is missing rather than counting holes that are not placed.
        File.WriteAllText(Path.Combine(library, "Courses", "half-map.json"), """
        {"schemaVersion":2,"id":"half-map","name":"Half Map","baseCourse":"CanonPark",
         "mapScene":{"scenePath":"Assets/Scenes/HalfMap.unity","bundlePath":"Maps/hollow-map/scene.bundle","dependencyBundlePaths":[]},
         "holes":[{"par":3,"lengthMeters":90}]}
        """);
        File.WriteAllText(Path.Combine(library, "Courses", "meadow.json"), """
        {"schemaVersion":2,"id":"meadow","name":"Meadow","baseCourse":"CanonPark","holes":[{"par":3,"lengthMeters":60}]}
        """);
        Directory.CreateDirectory(Path.Combine(library, "Maps", "hollow-map"));
        File.WriteAllText(Path.Combine(library, "Maps", "hollow-map", "scene.bundle"), "PK\x03\x04 stand-in bundle");
        Directory.CreateDirectory(Path.Combine(library, "Maps", "dependencies"));
        File.WriteAllText(Path.Combine(library, "Maps", "dependencies", "trees.bundle"), "PK\x03\x04 stand-in dependency");
        Directory.CreateDirectory(Path.Combine(library, "Maps", "loose-pine-map"));
        File.WriteAllText(Path.Combine(library, "Maps", "loose-pine-map", "scene.unity3d"), "PK\x03\x04 stand-in bundle");
        File.WriteAllText(Path.Combine(library, "Maps", "loose-pine-map", "readme.txt"), "not a bundle");

        var state = LibraryState.Detect(root);
        state.ContentRoot = library;
        var maps = state.ListMaps();
        Check(maps.Count == 3, "two courses' maps and one loose bundle are the three maps, not four",
            "listed: " + string.Join(", ", maps.Select(map => map.Id)));

        var hollow = maps.First(map => map.Id == "hollow");
        Check(hollow.HasCourse && hollow.CourseId == "hollow", "the bundle a course names is that course's map");
        Check(hollow.BundlePath == "Maps/hollow-map/scene.bundle", "the map is named from the library root, with '/'");
        Check(hollow.Exists && hollow.Bytes > 0, "the bundle on disk is found with its size");
        Check(hollow.ScenePathValid, "the '.unity' path inside the bundle is read as valid");
        Check(hollow.Dependencies.Count == 1 && hollow.Dependencies[0].Exists, "the dependency bundle is counted with its map");
        Check(hollow.Problem == "plays fine", "a map whose holes are placed says it plays fine");
        Check(hollow.PlacedHoleCount == 2, "every hole that names a spot on the map is counted");
        var half = maps.First(map => map.Id == "half-map");
        Check(half.HoleCount == 1 && half.PlacedHoleCount == 0, "a course whose holes sit on the layout has none placed on its map");
        Check(half.Problem.Contains("no holes are placed"), "the map row says the holes are not on the map yet");
        // Two courses naming one bundle: the bundle is one map, named by both rows.
        Check(maps.Count(map => map.BundlePath == "Maps/hollow-map/scene.bundle") == 2,
            "two courses naming the same bundle are two map rows, not one bundle listed twice");
        Check(!maps.Any(map => map.Id == "dependencies"), "a dependencies folder is never a map of its own");
        Check(!maps.Any(map => map.BundlePath.StartsWith("Maps/dependencies")), "a dependency bundle is not listed as an installed map");

        var loose = maps.First(map => map.Id == "loose-pine-map");
        Check(!loose.HasCourse, "a bundle no course names is listed on its own");
        Check(loose.Name == "Loose Pine Map", "the folder's name is read as the map's name", loose.Name);
        Check(loose.MapBadge == "bundle only", "the row says it is a bundle with no course yet");
        Check(loose.Problem.Contains("no course plays it yet"), "the row says what is missing in words a person acts on");
        Check(!maps.Any(map => map.BundlePath.EndsWith("readme.txt")), "a file that is not a bundle is not a map");

        File.Delete(Path.Combine(library, "Maps", "hollow-map", "scene.bundle"));
        var missing = state.ListMaps().First(map => map.Id == "hollow");
        Check(missing.MapBadge == "map missing", "the map's badge changes when its bundle is gone");
        Check(missing.Problem.StartsWith("missing:"), "the missing bundle is named, not paraphrased");

        Check(state.MapCount == maps.Count, "the header's map count is the same list");
    }

    /// <summary>
    /// The map-file rules against a synthetic package and a disposable library: the manifest's own
    /// fields, the id collision, the overwrite refusal, and the fact that the installer inside the
    /// archive is the one that runs. The package's installer is a stub here, so no packaging script
    /// runs and nothing real is hashed.
    /// </summary>
    static void MapFileRules(string root)
    {
        var state = LibraryState.Detect(root);
        if (state.GameRunning)
        {
            Check(false, "the map-file checks need Disc Golf Masters closed", "the game is running, so every install refuses");
            return;
        }

        var tools = Path.Combine(root, "mapfile-tools");
        Directory.CreateDirectory(tools);
        File.WriteAllText(Path.Combine(tools, "FileHashShim.ps1"), "# a stand-in for the repo's hash shim\n");
        File.WriteAllText(Path.Combine(tools, "ValidateCoursePackage.ps1"),
            "param([string]$CoursePath, [string]$PluginDirectory)\nWrite-Host 'Course package validation passed.'\nexit 0\n");

        var courseJson = """
        {"schemaVersion":2,"id":"zip-course","name":"Zip Course","baseCourse":"CanonPark",
         "holes":[{"par":3,"lengthMeters":60,"teeVariant":"Default","pinVariant":"Default"}]}
        """;
        var package = Path.Combine(root, "mapfile-package");
        Directory.CreateDirectory(Path.Combine(package, "Payload", "Courses"));
        File.WriteAllText(Path.Combine(package, "Payload", "Courses", "zip-course.json"), courseJson);
        File.WriteAllText(Path.Combine(package, "manifest.json"), """
        {"schemaVersion":1,"packageType":"DiscGolfMastersCourse","id":"zip-course","name":"Zip Course",
         "version":"1.0.0","minimumCourseStudioVersion":"0.5.118","importedMap":false,
         "assetPermissionReference":"","mapFileFormat":1,"courseIds":["zip-course"],
         "sourceStudioDocument":"selftest.dgcourse.json",
         "files":[{"path":"Courses/zip-course.json","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}]}
        """);
        File.WriteAllText(Path.Combine(package, "Install-CourseModPackage.ps1"), """
        param([string]$PluginRoot, [switch]$Overwrite)
        $courses = Join-Path $PluginRoot 'Courses'
        New-Item -ItemType Directory -Force -Path $courses | Out-Null
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Payload/Courses/zip-course.json') -Destination (Join-Path $courses 'zip-course.json') -Force
        Write-Host "Installed 'Zip Course' (zip-course 1.0.0) into $PluginRoot."
        """);
        var zip = Path.Combine(root, "zip-course.zip");
        ZipFile.CreateFromDirectory(package, zip);

        var log = new List<string>();
        var library = Path.Combine(root, "mapfile-library");
        Directory.CreateDirectory(Path.Combine(library, "Courses"));
        var fresh = LibraryState.Detect(root);
        fresh.ContentRoot = library;
        fresh.PluginFolder = library;
        fresh.ScriptFolder = tools;
        var runner = new ImportRunner { State = fresh, Log = line => log.Add(line) };

        var installed = runner.InstallMapFile(zip, false);
        Check(installed.Count == 1 && File.Exists(Path.Combine(library, "Courses", "zip-course.json")),
            "a map file installs through the installer carried inside the archive");
        Check(log.Any(line => line.Contains("FileHashShim.ps1")),
            "a package that carries no hash shim says this program placed its own copy beside the installer");
        Check(log.Any(line => line.Contains("selftest.dgcourse.json")), "the manifest's own provenance line is printed");
        var record = ImportLedger.Find(fresh, "zip-course");
        Check(record != null && record.Kind == "glideline-map-file" && record.PackageVersion == "1.0.0",
            "the ledger records the map file, its kind and its manifest version");
        Check(ImportLedger.BadgeFor(fresh, "zip-course") == "GLIDELINE",
            "a course that arrived as a map file built from a document badges GLIDELINE from the manifest");

        var again = false;
        try { runner.InstallMapFile(zip, false); } catch (Exception error) { again = error.Message.Contains("Confirm the overwrite"); }
        Check(again, "the file the library already holds is refused without the overwrite confirm");
        var replaced = runner.InstallMapFile(zip, true);
        Check(replaced.Count == 1 && Directory.Exists(Path.Combine(library, "backups")),
            "the confirmed overwrite backs up the file it replaces");

        // A library that answers the package's course id with a differently named file is the installer's
        // collision refusal: writing a second JSON with that id would leave the loader with two courses.
        var held = Path.Combine(root, "mapfile-held");
        Directory.CreateDirectory(Path.Combine(held, "Courses"));
        File.WriteAllText(Path.Combine(held, "Courses", "spelled-differently.json"), courseJson);
        var heldState = LibraryState.Detect(root);
        heldState.ContentRoot = held;
        heldState.PluginFolder = held;
        heldState.ScriptFolder = tools;
        var heldRunner = new ImportRunner { State = heldState, Log = _ => { } };
        var collision = false;
        try { heldRunner.InstallMapFile(zip, false); } catch (Exception error) { collision = error.Message.Contains("spelled-differently.json"); }
        Check(collision, "the course id another file already answers is refused by that file's name");
        Check(!File.Exists(Path.Combine(held, "Courses", "zip-course.json")), "the collision refusal wrote nothing into the library");

        var foreign = Path.Combine(root, "mapfile-foreign");
        Directory.CreateDirectory(Path.Combine(foreign, "Payload", "Courses"));
        File.WriteAllText(Path.Combine(foreign, "Payload", "Courses", "other.json"), courseJson);
        File.WriteAllText(Path.Combine(foreign, "manifest.json"), """
        {"schemaVersion":2,"packageType":"SomeOtherTool","id":"other","version":"1.0.0","files":[]}
        """);
        File.WriteAllText(Path.Combine(foreign, "Install-CourseModPackage.ps1"), "exit 1\n");
        var foreignZip = Path.Combine(root, "foreign.zip");
        ZipFile.CreateFromDirectory(foreign, foreignZip);
        var refusedForeign = false;
        try { runner.InstallMapFile(foreignZip, false); } catch (Exception error) { refusedForeign = error.Message.Contains("packageType"); }
        Check(refusedForeign, "a manifest this Course Studio does not read is refused by its own fields");

        var bare = Path.Combine(root, "mapfile-bare");
        Directory.CreateDirectory(Path.Combine(bare, "Payload", "Courses"));
        File.WriteAllText(Path.Combine(bare, "Payload", "Courses", "bare-course.json"),
            courseJson.Replace("zip-course", "bare-course"));
        File.WriteAllText(Path.Combine(bare, "manifest.json"), """
        {"schemaVersion":1,"packageType":"DiscGolfMastersCourse","id":"bare-course","version":"1.0.0",
         "files":[{"path":"Courses/bare-course.json","sha256":"0000000000000000000000000000000000000000000000000000000000000000"}]}
        """);
        var bareZip = Path.Combine(root, "bare.zip");
        ZipFile.CreateFromDirectory(bare, bareZip);
        var noInstaller = false;
        try { runner.InstallMapFile(bareZip, false); } catch (Exception error) { noInstaller = error.Message.Contains("Install-CourseModPackage.ps1"); }
        Check(noInstaller, "an archive with no installer of its own is refused as not a Course Studio map file");
    }

    static void LedgerRoundTrip(string root)
    {
        var library = Path.Combine(root, "ledger");
        Directory.CreateDirectory(library);
        var state = LibraryState.Detect(root);
        state.ContentRoot = library;
        ImportLedger.Record(state, new LedgerEntry
        {
            CourseId = "ledger-course",
            InstalledUtc = "2026-02-14T09:00:00Z",
            Action = "layout-only port",
            StudioDocument = "C:/example/selftest.dgcourse.json",
            StudioVersion = "1.4.2",
            HoleCount = 9,
            LayoutCount = 2,
            TeeLevels = "white, blue",
            PinLabels = "a, b",
            AssetPermissionReference = "https://example.test/selftest",
        });
        var read = ImportLedger.Load(state);
        var entry = ImportLedger.Find(state, "ledger-course");
        Check(entry != null && entry.StudioDocument.Contains("selftest.dgcourse.json"), "the ledger names the document a course came from");
        Check(entry!.HoleCount == 9 && entry.LayoutCount == 2, "the ledger carries the holes and layouts installed");
        Check(entry.Action == "layout-only port", "the ledger says which path installed it");
        Check(read.Entries.Count == 1, "the ledger holds one record per install");

        // The badge is the import source: a record with no kind still says the source through its
        // action, a pallet says BONELAB, and a course installed from neither carries no badge.
        Check(ImportLedger.BadgeFor(state, "ledger-course") == "GLIDELINE", "an older record still badges the course it installed");
        ImportLedger.Record(state, new LedgerEntry
        {
            CourseId = "pallet-course", InstalledUtc = "2026-02-14T09:30:00Z", Kind = "bonelab-pallet",
            Action = "BONELAB pallet scene installed", PalletPage = "https://mod.io/g/bonelab/m/self-test-isle",
        });
        ImportLedger.Record(state, new LedgerEntry
        {
            CourseId = "built-course", InstalledUtc = "2026-02-14T09:40:00Z", Kind = "glideline-built",
            Action = "built map installed", AssetStoreVersion = "1.4.2",
        });
        ImportLedger.Record(state, new LedgerEntry
        {
            CourseId = "sample-course", InstalledUtc = "2026-02-14T09:50:00Z", Kind = "sample",
            Action = "bundled sample course installed",
        });
        Check(ImportLedger.BadgeFor(state, "pallet-course") == "BONELAB", "a pallet record badges BONELAB");
        Check(ImportLedger.BadgeFor(state, "built-course") == "GLIDELINE", "a built map badges GLIDELINE");
        Check(ImportLedger.BadgeFor(state, "sample-course").Length == 0, "the shipped sample carries no badge");
        Check(ImportLedger.BadgeFor(state, "never-installed").Length == 0, "a course with no record carries no badge");
        Check(ImportLedger.Find(state, "pallet-course")!.PalletPage.Contains("self-test-isle"),
            "the pallet's mod page is kept as attribution");
        Check(ImportLedger.Find(state, "built-course")!.AssetStoreVersion == "1.4.2",
            "the asset-store version a built map was built against is kept");
    }

    static void PalletReader(string root)
    {
        // A Marrow PC pallet: one catalog_<name>.json whose m_InternalIds bundle index names every
        // shipped bundle as `PALLET_BARCODE:<package>:<relative path>`, one *.pallet.json descriptor,
        // and the scene assets the catalog references. Synthetic - no shipped pallet content.
        var staged = Path.Combine(root, "pallet-stage");
        Directory.CreateDirectory(Path.Combine(staged, "isle_levels_scenes_level"));
        Directory.CreateDirectory(Path.Combine(staged, "scenes"));
        File.WriteAllText(Path.Combine(staged, "catalog_isle.json"), """
        {"label":"Self Test Isle","version":"1.2.0","thumbnailFile":"t.png","m_InternalIds":[
          "PALLET_BARCODE:pkg:isle_levels_scenes_level/island.bundle",
          "PALLET_BARCODE:pkg:scenes/island.unity",
          "PALLET_BARCODE:pkg:scenes/hollow.unity",
          "PALLET_BARCODE:pkg:isle_monoscripts.bundle",
          "PALLET_BARCODE:pkg:isle_unitybuiltinshaders.bundle"]}
        """);
        File.WriteAllText(Path.Combine(staged, "self_test_isle.pallet.json"), """
        {"name":"Self Test Isle","version":"1.2.0","thumbnailFile":"t.png"}
        """);
        File.WriteAllText(Path.Combine(staged, "isle_levels_scenes_level", "island.bundle"), "unity bundle stub");
        File.WriteAllText(Path.Combine(staged, "isle_monoscripts.bundle"), "monoscript stub");
        // The built-in shader bundle is deliberately absent: the read must report what is missing.
        var zip = Path.Combine(root, "pallet.zip");
        ZipFile.CreateFromDirectory(staged, zip);

        var source = PalletSource.Read(zip, "https://mod.io/g/bonelab/m/self-test-isle#description");
        Check(source.IsArchive, "a pallet archive is read by its header");
        Check(source.Pallets.Count == 1 && source.Pallets[0].Name == "Self Test Isle", "the pallet's name and version are read from its catalog");
        Check(source.Pallets[0].BundleCount == 3, "the catalog's bundle index is counted as the adapter counts it");

        var scenes = source.Scenes(source.Pallets[0]);
        Check(scenes.Count == 2, "every scene the catalog names is read");
        var island = scenes.Single(scene => scene.Name == "island");
        var hollow = scenes.Single(scene => scene.Name == "hollow");
        Check(island.HasUnityScene && island.Bundle == "isle_levels_scenes_level/island.bundle",
            "a scene is offered with the bundle the catalog pairs with it");
        Check(!hollow.HasUnityScene && hollow.Summary.Contains("no Unity scene"),
            "a scene with no bundle says it has no Unity scene");
        Check(island.Dependencies.Count == 2, "the monoscripts and shader bundles are carried with the scene");
        Check(island.Missing.Count == 1 && island.Missing[0] == "isle_unitybuiltinshaders.bundle",
            "a dependency the pallet does not carry is reported, not guessed");
        Check(source.ScenesWithUnityContent(source.Pallets[0]).Count == 1, "only scenes with Unity content are offered");

        var folderSource = PalletSource.Read(staged, "");
        Check(folderSource.Pallets.Count == 1, "a pallet folder is read as well as an archive");

        var notPallet = Path.Combine(root, "plain.zip");
        ZipFile.CreateFromDirectory(Path.Combine(root, "library"), notPallet);
        var refused = PalletSource.Read(notPallet, "");
        Check(refused.Problems.Count > 0, "an archive with no pallet catalog is refused with a reason");
    }

    static void CardConversion(string root)
    {
        // A 2x2 24-bit BMP: 14-byte file header, 40-byte BITMAPINFOHEADER, then bottom-up rows padded
        // to a multiple of 4 - exactly what Tools/RenderGlideLineTopDown.cjs writes.
        var bmp = Path.Combine(root, "preview.bmp");
        var stream = File.Create(bmp);
        void WriteU32(uint value) => stream.Write(BitConverter.GetBytes(value));
        void WriteU16(ushort value) => stream.Write(BitConverter.GetBytes(value));
        stream.Write(new byte[] { (byte)'B', (byte)'M' });
        WriteU32(54 + 8 * 2);
        WriteU32(0);
        WriteU32(54);
        WriteU32(40);
        WriteU32(2);
        WriteU32(2);
        WriteU16(1);
        WriteU16(24);
        WriteU32(0);
        WriteU32(0);
        WriteU32(0);
        WriteU32(0);
        WriteU32(0);
        WriteU32(0);
        for (int row = 0; row < 2; row++)
        {
            // BMP rows are B,G,R: red then green, padded to four bytes.
            stream.Write(new byte[] { 0, 0, 255, 0, 255, 0, 0, 0 });
        }
        stream.Dispose();

        var png = Path.Combine(root, "preview.png");
        CardImage.BmpToPng(bmp, png);
        var bytes = File.ReadAllBytes(png);
        Check(bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4e && bytes[3] == 0x47,
            "the preview is written as a PNG");
        Check(BigEndianInt(bytes, 16) is 2 && BigEndianInt(bytes, 20) is 2,
            "the PNG carries the BMP's own width and height",
            "IHDR is " + string.Join(" ", bytes.Skip(16).Take(13).Select(b => b.ToString("x2"))));

        using (var decoded = new System.Drawing.Bitmap(png))
        {
            Check(decoded.Width == 2 && decoded.Height == 2, "the PNG decodes as an image the window can show");
            Check(decoded.GetPixel(0, 0).R == 255 && decoded.GetPixel(1, 1).G == 255, "the pixels survive the flip and the channel swap");
        }

        var broken = Path.Combine(root, "broken.bmp");
        File.WriteAllText(broken, "not a bmp");
        var refused = false;
        try { CardImage.BmpToPng(broken, Path.Combine(root, "broken.png")); } catch (Exception error) { refused = error.Message.Contains("BMP"); }
        Check(refused, "a file that is not a BMP is refused rather than converted");
    }

    /// <summary>
    /// The preview the window offers for a document: the real renderer draws a BMP into staging, the
    /// PNG lands beside the course, and the course JSON names it. Staging is the part a preview run on
    /// its own has never created, so this covers the folder the renderer writes into.
    /// </summary>
    static void PreviewCardRules(string root, string appDirectory)
    {
        var library = Path.Combine(root, "preview-library");
        Directory.CreateDirectory(Path.Combine(library, "Courses"));
        File.WriteAllText(Path.Combine(library, "Courses", "preview-course.json"), """
        {"schemaVersion":2,"id":"preview-course","name":"Preview Course","baseCourse":"CanonPark",
         "defaultLayout":"layout-a","holes":[{"number":1,"par":3,"teePad":"Default","pin":"White"}]}
        """);
        var document = WriteDocument(root, "preview.dgcourse.json", 3, new[] { "blue" }, new[] { "a" });

        var state = LibraryState.Detect(appDirectory);
        state.ContentRoot = library;
        state.PluginFolder = library;
        // The script folder Detect found, the same one ScriptResolution checks: the repo's Tools, an
        // ancestor of the built program. Pointing at the bin folder would name nothing.
        var runner = new ImportRunner { State = state, Log = line => Console.WriteLine(line) };
        var entry = CourseEntry.Read(Path.Combine(library, "Courses", "preview-course.json"), library);

        if (string.IsNullOrEmpty(state.NodeExe))
        {
            Check(runner.WriteCardPreview(document.FilePath, entry) == false, "with no node the preview says it was not drawn");
            return;
        }

        var drawn = runner.WriteCardPreview(document.FilePath, entry);
        var png = Path.Combine(library, "Courses", "preview-course-card.png");
        Check(drawn && File.Exists(png), "the document's preview is drawn and lands beside the course");
        Check(File.Exists(Path.Combine(runner.StagingRoot, "preview.bmp")), "the renderer's BMP sits in this run's staging folder");
        if (File.Exists(png))
        {
            var bytes = File.ReadAllBytes(png);
            Check(bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50, "the card is a PNG");
            using var decoded = new System.Drawing.Bitmap(png);
            Check(decoded.Width > 0 && decoded.Height > 0, "the card decodes as an image the window can show");
            var courseJson = File.ReadAllText(Path.Combine(library, "Courses", "preview-course.json"));
            Check(courseJson.Contains("preview-course-card.png"), "the course JSON names the preview card");
        }
    }

    /// <summary>A 2x2 24-bit BMP, the shape Tools/RenderGlideLineTopDown.cjs writes.</summary>
    static void WriteTinyBmp(string path)
    {
        var stream = File.Create(path);
        void WriteU32(uint value) => stream.Write(BitConverter.GetBytes(value));
        void WriteU16(ushort value) => stream.Write(BitConverter.GetBytes(value));
        stream.Write(new byte[] { (byte)'B', (byte)'M' });
        WriteU32(54 + 8 * 2);
        WriteU32(0);
        WriteU32(54);
        WriteU32(40);
        WriteU32(2);
        WriteU32(2);
        WriteU16(1);
        WriteU16(24);
        WriteU32(0); WriteU32(0); WriteU32(0); WriteU32(0); WriteU32(0); WriteU32(0);
        for (int row = 0; row < 2; row++) stream.Write(new byte[] { 0, 0, 255, 0, 255, 0, 0, 0 });
        stream.Dispose();
    }

    /// <summary>The card picture a person chooses: copied beside the course, named in its JSON, refused when it is not a PNG.</summary>
    static void CardImageInstallRules(string root, string appDirectory)
    {
        var library = Path.Combine(root, "card-install-library");
        Directory.CreateDirectory(Path.Combine(library, "Courses"));
        var coursePath = Path.Combine(library, "Courses", "card-course.json");
        File.WriteAllText(coursePath, """
        {"schemaVersion":2,"id":"card-course","name":"Card Course","baseCourse":"CanonPark",
         "courseCardImage":"authored-card.png",
         "holes":[{"par":3,"lengthMeters":60},{"par":4,"lengthMeters":90}]}
        """);
        File.WriteAllText(Path.Combine(library, "Courses", "authored-card.png"), "the card the course shipped with");
        File.WriteAllText(Path.Combine(library, "Courses", "not-a-card.png"), "text wearing a .png name");

        var bmp = Path.Combine(root, "chosen-card.bmp");
        WriteTinyBmp(bmp);
        var png = Path.Combine(root, "chosen-card.png");
        CardImage.BmpToPng(bmp, png);

        var state = LibraryState.Detect(appDirectory);
        state.ContentRoot = library;
        state.PluginFolder = library;
        var runner = new ImportRunner { State = state, Log = _ => { } };
        var entry = CourseEntry.Read(coursePath, library);

        Check(CardImage.ReadPngHeader(png)!.Value.Width == 2, "a chosen PNG's size is read from its header");
        Check(CardImage.ReadPngHeader(Path.Combine(library, "Courses", "not-a-card.png")) == null, "a file that is not a PNG has no header");
        Check(runner.InstallCardImage(Path.Combine(library, "Courses", "not-a-card.png"), entry) == false,
            "a file that is not a PNG is not installed as the card");
        Check(File.ReadAllText(coursePath).Contains("authored-card.png"), "the refused card left the course naming its own card");

        Check(runner.InstallCardImage(png, entry), "a chosen PNG is installed as the card");
        var installed = Path.Combine(library, "Courses", "card-course-card.png");
        Check(File.Exists(installed), "the picture lands beside the course under the course's own card name");
        var json = File.ReadAllText(coursePath);
        Check(json.Contains("card-course-card.png"), "the course JSON now names the chosen card", json.Substring(0, Math.Min(140, json.Length)));
        var kept = Directory.GetDirectories(Path.Combine(library, "backups"), "card-card-course-*");
        Check(kept.Length == 1 && File.Exists(Path.Combine(kept[0], "authored-card.png")),
            "the card it replaced was kept", string.Join(", ", kept.Select(Path.GetFileName)));
    }

    /// <summary>Trimming an installed course: the hole list shortens, overrides past it go, and the file is backed up.</summary>
    static void TrimHoleRules(string root, string appDirectory)
    {
        var library = Path.Combine(root, "trim-library");
        Directory.CreateDirectory(Path.Combine(library, "Courses"));
        var coursePath = Path.Combine(library, "Courses", "trim-course.json");
        File.WriteAllText(coursePath, """
        {"schemaVersion":2,"id":"trim-course","name":"Trim Course","baseCourse":"CanonPark",
         "holes":[{"par":3,"lengthMeters":60},{"par":3,"lengthMeters":70},{"par":4,"lengthMeters":80},
                   {"par":3,"lengthMeters":40},{"par":5,"lengthMeters":120}],
         "layouts":[{"id":"white-a","name":"White A","default":true},
                    {"id":"red-b","name":"Red B","holes":[{"hole":3,"par":5},{"hole":4,"par":4},{"hole":5,"par":6}]}]}
        """);

        var state = LibraryState.Detect(appDirectory);
        state.ContentRoot = library;
        state.PluginFolder = library;
        var runner = new ImportRunner { State = state, Log = _ => { } };
        var entry = CourseEntry.Read(coursePath, library);

        Check(runner.TrimCourseHoles(entry, 3), "the course is trimmed to three holes");
        var trimmed = JsonDocument.Parse(File.ReadAllText(coursePath)).RootElement;
        Check(trimmed.GetProperty("holes").GetArrayLength() == 3, "the course plays three holes now");
        var layoutHoles = trimmed.GetProperty("layouts")[1].GetProperty("holes").EnumerateArray().ToList();
        Check(layoutHoles.Count == 1, "one override survives the trim", $"{layoutHoles.Count} override(s)");
        Check(layoutHoles[0].GetProperty("hole").GetInt32() == 3, "the override kept is the one naming a hole the course still has");
        var backup = Directory.GetFiles(Path.Combine(library, "_layout-backups"), "trim-course-*.json");
        Check(backup.Length == 1, "the course JSON before the trim is kept", string.Join(", ", backup.Select(Path.GetFileName)));
        Check(JsonDocument.Parse(File.ReadAllText(backup[0])).RootElement.GetProperty("holes").GetArrayLength() == 5,
            "the kept copy still holds the five holes");
        Check(runner.TrimCourseHoles(entry, 9) == false, "trimming to more holes than the course has is refused");
        Check(runner.TrimCourseHoles(entry, 0) == false, "a course of zero holes is refused");
        Check(runner.TrimCourseHoles(entry, HolePlan.MaxHoles + 1) == false, "more holes than a course may play is refused");
        Check(JsonDocument.Parse(File.ReadAllText(coursePath)).RootElement.GetProperty("holes").GetArrayLength() == 3,
            "the refusals changed nothing");
    }

    /// <summary>What the pages say: no par on the course rows, the hole count on the layouts page, no duplicated controls on Import.</summary>
    static void PageTextRules(string root)
    {
        var app = Path.Combine(root, "page-app");
        var plugin = Path.Combine(app, "Game", "BepInEx", "plugins", "CustomCourseLoader");
        var library = Path.Combine(root, "page-library");
        Directory.CreateDirectory(plugin);
        Directory.CreateDirectory(Path.Combine(library, "Courses"));
        Directory.CreateDirectory(Path.Combine(library, "Maps", "page-map-map"));
        File.WriteAllText(Path.Combine(plugin, LibraryState.DefaultPluginDllName), "a stand-in plugin dll");
        File.WriteAllText(Path.Combine(plugin, LibraryState.LibraryPointerFileName), library);
        File.WriteAllText(Path.Combine(app, "settings.json"),
            "{\"pluginFolder\":\"" + plugin.Replace("\\", "\\\\") + "\",\"contentFolder\":\"" + library.Replace("\\", "\\\\") + "\"}");
        File.WriteAllText(Path.Combine(library, "Courses", "page-course.json"), """
        {"schemaVersion":2,"id":"page-course","name":"Page Course","baseCourse":"CanonPark",
         "mapScene":{"scenePath":"Assets/Scenes/PageCourse.unity","bundlePath":"Maps/page-map-map/scene.bundle","dependencyBundlePaths":[]},
         "holes":[{"par":3,"lengthMeters":60,"mapTeePosition":{"x":0,"y":0,"z":0},"mapBasketPosition":{"x":40,"y":0,"z":0}},
                   {"par":4,"lengthMeters":90,"mapTeePosition":{"x":40,"y":0,"z":0},"mapBasketPosition":{"x":90,"y":0,"z":10}}],
         "layouts":[{"id":"white-a","name":"White A","default":true}]}
        """);
        File.WriteAllText(Path.Combine(library, "Maps", "page-map-map", "scene.bundle"), "PK\x03\x04 stand-in bundle");

        var form = new MainForm(app);
        _ = form.Handle;
        try
        {
            Check(form.GlideLineDemoButtonText() == "GlideLine Studio demo", "the header offers a GlideLine Studio demo button");
            Check(MainForm.GlideLineDemoUrl == "https://demo.glidelinestudio.com", "the demo button opens the public GlideLine Studio demo");
            Check(form.SelectTab("Installed courses"), "the courses tab opens");
            var courseText = form.CourseRowText();
            Check(courseText.Any(text => text.Contains("Page Course")), "the course row names the course", string.Join(" | ", courseText));
            Check(!courseText.Any(text => text.Contains("par ")), "the course rows say nothing about par - it depends on the layout",
                string.Join(" | ", courseText));
            Check(courseText.Any(text => text.Contains("Export as map file")), "the course row keeps its map-export action",
                string.Join(" | ", courseText));
            Check(courseText.Any(text => text.Contains("Remove installed course")), "the course row names the installed-course removal action",
                string.Join(" | ", courseText));
            var courseGeometry = form.CourseRowGeometry();
            Check(courseGeometry.Count >= 1, "the course row is listed", $"{courseGeometry.Count} row(s)");
            Check(courseGeometry.All(row => row.ButtonsTop > row.LowestTextBottom),
                "the course buttons sit below every wrapped text line", string.Join(" | ", courseGeometry.Select(row => row.Text)));
            var courseButtons = form.CourseRowButtonGeometry();
            Check(courseButtons.Any(button => button.Text == "Export as map file"), "the export button is laid out");
            Check(courseButtons.Any(button => button.Text == "Remove installed course"), "the removal button is laid out");
            Check(courseButtons.All(button => button.Left >= 0 && button.Top >= 0 && button.Right <= button.RowWidth && button.Bottom <= button.RowHeight),
                "every course button is inside its row, including a wrapped second line",
                string.Join(" | ", courseButtons.Select(button => $"{button.Text}: {button.Left},{button.Top}..{button.Right},{button.Bottom} in {button.RowWidth}x{button.RowHeight}")));

            Check(form.SelectTab("Maps installed in the library"), "the maps tab opens");
            var geometry = form.MapRowGeometry();
            Check(geometry.Count >= 1, "the map row is listed", $"{geometry.Count} row(s)");
            Check(geometry.All(row => row.ButtonsTop > row.LowestTextBottom), "the buttons sit under every line of text, not beside or over it",
                string.Join(" | ", geometry.Select(row => row.Text)));

            Check(form.SelectTab("Import new content"), "the import tab opens");
            var importText = form.ImportPageText();
            Check(importText.Any(text => text.Contains("Import card PNG")), "the Import page can take a card picture", string.Join(" | ", importText));
            Check(importText.Any(text => text.Contains("Credit note")), "the permission field is named as credit", string.Join(" | ", importText));
            Check(importText.Any(text => text.Contains("Build the GlideLine map")), "the build choice is still offered");
            Check(importText.Any(text => text.Contains("Include every layout in the document")),
                "the Import page offers the all-layouts choice");
            var choiceDocument = WriteDocument(root, "choice.dgcourse.json", 3, new[] { "white", "blue" }, new[] { "a", "b" });
            form.PlanDocumentForChecks(choiceDocument, true);
            Check(form.ImportDraftLayoutIds().SequenceEqual(new[] { "layout-a", "layout-b" }),
                "the checked Import choice seeds every document layout");
            form.PlanDocumentForChecks(choiceDocument, false);
            Check(form.ImportDraftLayoutIds().SequenceEqual(new[] { "layout-a" }),
                "the unchecked Import choice seeds only the active layout");
            Check(importText.Any(text => text.Contains("started by the build")), "the dev servers are said to be started for you", string.Join(" | ", importText));
            Check(importText.Any(text => text.Contains("Course name")) && importText.Any(text => text.Contains("Course id")),
                "the name and id boxes carry their own labels", string.Join(" | ", importText));
            Check(importText.Any(text => text.Contains("Recommended base course")), "the base course says what is recommended", string.Join(" | ", importText));
            foreach (var title in new[] { "Unity editor", "Unity project", "Node.js", "GlideLine checkout", "npm install run in that checkout" })
                Check(importText.Any(text => text.Contains(title)), $"'{title}' is its own block on the Import page", string.Join(" | ", importText));
            foreach (var link in new[] { "Get Unity with Unity Hub", "Get Node.js", "Get GlideLine on GitHub", "About npm install" })
                Check(importText.Any(text => text.Contains(link)), $"'{link}' says where to get it", string.Join(" | ", importText));
            Check(importText.Count(text => text == "Point to it\u2026") == 3,
                "each thing that can be named by hand has a Point to it button", $"{importText.Count(text => text == "Point to it\u2026")} button(s)");
            // The checks answer from the same state the build runs on: found things name a path, missing
            // ones say what to do, and the npm check waits for a checkout instead of claiming one is bare.
            Check(form.PrereqState("unity").Found && form.PrereqState("unity").Located.EndsWith("Unity.exe"),
                "the Unity editor check reads the found editor", form.PrereqState("unity").Located);
            Check(form.PrereqState("node").Found, "the Node.js check reads the found node", form.PrereqState("node").Located);
            Check(!form.PrereqState("unityProject").Found && form.PrereqState("unityProject").Detail.Contains("Point to it")
                && form.PrereqState("unityProject").Detail.Contains("What the build project is"),
                "a missing Unity project is reported with what to do and where it looked", form.PrereqState("unityProject").Detail);
            Check(!form.MapBuildChosen && !form.MapBuildReady(),
                "a machine with no project opens on Play on a game course", $"ready={form.MapBuildReady()} chosen={form.MapBuildChosen}");
            Check(importText.Any(text => text.Contains("What the build project is")) && !importText.Any(text => text.Contains("About Unity projects")),
                "the Unity project block answers in the window, not at a generic Unity page", string.Join(" | ", importText));
            Check(MainForm.UnityProjectGuide.Contains("_sandbox\\thunder-unity") && MainForm.UnityProjectGuide.Contains("build\\scene"),
                "the guide names the scratch project and where the bundle comes from", MainForm.UnityProjectGuide);
            Check(!form.PrereqState("studio").Found && form.PrereqState("studio").Detail.Contains("Clone"),
                "a missing GlideLine checkout is reported with what to do", form.PrereqState("studio").Detail);
            Check(!form.PrereqState("studioModules").Found && form.PrereqState("studioModules").State.Contains("nothing to check"),
                "the npm check waits for a checkout rather than calling a missing one bare", form.PrereqState("studioModules").State);
            Check(!importText.Any(text => text.Contains("Install the bundled sample")), "the bundled sample button is gone", string.Join(" | ", importText));
            Check(!importText.Any(text => text.Contains("Export CSV")), "the CSV controls live on the Course layouts page only", string.Join(" | ", importText));
            Check(!importText.Any(text => text.Contains("Pad for")), "the pad-for-a-level column is gone with the import table", string.Join(" | ", importText));
            Check(!importText.Any(text => text.Contains("Studio hole")), "no hole table is duplicated on the Import page", string.Join(" | ", importText));

            // A second window over a machine where everything is in place: the same checks read "in place",
            // including the npm one, which a plain File.Exists test always got wrong.
            var readyApp = Path.Combine(root, "ready-app");
            var readyPlugin = Path.Combine(readyApp, "Game", "BepInEx", "plugins", "CustomCourseLoader");
            var readyLibrary = Path.Combine(root, "ready-library");
            var readyProject = Path.Combine(root, "ready-project");
            var readyStudio = Path.Combine(root, "ready-glideline");
            Directory.CreateDirectory(Path.Combine(readyPlugin, "CourseEditor", "runtime"));
            Directory.CreateDirectory(Path.Combine(readyLibrary, "Courses"));
            Directory.CreateDirectory(Path.Combine(readyProject, "Assets"));
            Directory.CreateDirectory(Path.Combine(readyProject, "ProjectSettings"));
            File.WriteAllText(Path.Combine(readyProject, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 6000.3.27f1\n");
            Directory.CreateDirectory(readyStudio);
            File.WriteAllText(Path.Combine(readyStudio, "package.json"), "{\"name\":\"glideline\",\"version\":\"1.2.3\"}");
            Directory.CreateDirectory(Path.Combine(readyStudio, "node_modules", "vite"));
            File.WriteAllText(Path.Combine(readyPlugin, LibraryState.DefaultPluginDllName), "a stand-in plugin dll");
            File.WriteAllText(Path.Combine(readyPlugin, LibraryState.LibraryPointerFileName), readyLibrary);
            File.WriteAllText(Path.Combine(readyApp, "settings.json"),
                "{\"pluginFolder\":\"" + readyPlugin.Replace("\\", "\\\\") + "\",\"contentFolder\":\"" + readyLibrary.Replace("\\", "\\\\")
                + "\",\"studioRoot\":\"" + readyStudio.Replace("\\", "\\\\") + "\",\"unityProject\":\"" + readyProject.Replace("\\", "\\\\") + "\"}");
            var readyForm = new MainForm(readyApp);
            _ = readyForm.Handle;
            try
            {
                Check(readyForm.PrereqState("unityProject").Found && readyForm.PrereqState("unityProject").Located.Contains("ready-project"),
                    "a Unity project named in settings is found", readyForm.PrereqState("unityProject").Located);
                Check(readyForm.PrereqState("studio").Found && readyForm.PrereqState("studio").Located.Contains("ready-glideline"),
                    "a GlideLine checkout named in settings is found", readyForm.PrereqState("studio").Located);
                Check(readyForm.PrereqState("studioModules").Found,
                    "a checkout with node_modules passes the npm check", readyForm.PrereqState("studioModules").Located);
                Check(readyForm.PrereqState("node").Found, "the portable node beside the editor is found", readyForm.PrereqState("node").Located);
                // This window has the editor, a project, node, a checkout and its node_modules - every
                // thing a built map needs - so it opens on Build the GlideLine map, the way this machine's
                // courses were built, not on the port.
                Check(readyForm.MapBuildReady() && readyForm.MapBuildChosen,
                    "a machine that can build opens on Build the GlideLine map", $"ready={readyForm.MapBuildReady()} chosen={readyForm.MapBuildChosen}");
                var recommendation = readyForm.RecommendBaseLine();
                Check(recommendation.Contains("Recommended base course"), "the base course line answers even with no catalog", recommendation);
            }
            finally
            {
                readyForm.Dispose();
            }

            // Install and removal change the library on disk, so the rows must re-read it: a render-only
            // refresh would keep a removed course on screen and hide a newly installed one until Refresh.
            var reloadApp = Path.Combine(root, "reload-app");
            var reloadPlugin = Path.Combine(reloadApp, "Game", "BepInEx", "plugins", "CustomCourseLoader");
            var reloadLibrary = Path.Combine(root, "reload-library");
            Directory.CreateDirectory(reloadPlugin);
            Directory.CreateDirectory(Path.Combine(reloadLibrary, "Courses"));
            File.WriteAllText(Path.Combine(reloadPlugin, LibraryState.DefaultPluginDllName), "a stand-in plugin dll");
            File.WriteAllText(Path.Combine(reloadPlugin, LibraryState.LibraryPointerFileName), reloadLibrary);
            File.WriteAllText(Path.Combine(reloadApp, "settings.json"),
                "{\"pluginFolder\":\"" + reloadPlugin.Replace("\\", "\\\\") + "\",\"contentFolder\":\"" + reloadLibrary.Replace("\\", "\\\\") + "\"}");
            var reloadCoursePath = Path.Combine(reloadLibrary, "Courses", "reload-course.json");
            File.WriteAllText(reloadCoursePath, "{\"schemaVersion\":2,\"id\":\"reload-course\",\"name\":\"Reload Course\",\"baseCourse\":\"CanonPark\",\"holes\":[{\"par\":3,\"lengthMeters\":60}]}");
            var reloadForm = new MainForm(reloadApp);
            _ = reloadForm.Handle;
            try
            {
                Check(reloadForm.CourseRowText().Any(text => text.Contains("Reload Course")), "the reload fixture starts with its course shown");
                File.Delete(reloadCoursePath);
                reloadForm.ReloadLibrary();
                Check(!reloadForm.CourseRowText().Any(text => text.Contains("Reload Course")), "removing the course file drops its row without pressing Refresh");
                File.WriteAllText(Path.Combine(reloadLibrary, "Courses", "added-course.json"), "{\"schemaVersion\":2,\"id\":\"added-course\",\"name\":\"Added Course\",\"baseCourse\":\"CanonPark\",\"holes\":[{\"par\":3,\"lengthMeters\":60}]}");
                reloadForm.ReloadLibrary();
                Check(reloadForm.CourseRowText().Any(text => text.Contains("Added Course")), "installing a course file shows its row without pressing Refresh");
            }
            finally
            {
                reloadForm.Dispose();
            }

            Check(form.SelectTab("Course layouts"), "the layouts tab opens");
            var layoutText = form.LayoutPageText();
            Check(layoutText.Any(text => text.Contains("Holes this course plays")), "the hole count lives on the layouts page", string.Join(" | ", layoutText));
            Check(layoutText.Any(text => text.Contains("Trim to this many")), "trimming is offered there", string.Join(" | ", layoutText));
            Check(layoutText.Any(text => text.Contains("Export CSV")), "the CSV controls are on the layouts page", string.Join(" | ", layoutText));
            Check(form.LayoutHoleCount() == 2, "the page reads the hole count from the course", form.LayoutHoleCount().ToString());
            Check(form.TrimLayoutHolesForChecks(1), "the course is trimmed from the page");
            Check(form.LayoutHoleCount() == 1, "the page reads the trimmed count back", form.LayoutHoleCount().ToString());
        }
        finally
        {
            form.Dispose();
        }
    }

    static void DraftPlanShapes(string root)
    {
        var document = WriteDocument(root, "draft.dgcourse.json", 12, new[] { "white", "blue", "green" }, new[] { "a", "b" });

        var merged = new ConversionDraft
        {
            DocumentPath = Path.Combine(root, "draft.dgcourse.json"),
            CourseId = "draft-course",
            BaseCourse = "MinokaSprings",
            ConvertAllLayouts = true,
            MergeIntoOneCourse = true,
            EditedLayoutId = "layout-a",
        };
        merged.PlanFor("layout-a").Holes = HolePlan.FromDocument(document, "layout-a", 9).Holes;
        merged.PlanFor("layout-a").HoleCount = 9;
        merged.PlanFor("layout-b").Holes = HolePlan.FromDocument(document, "layout-b", 9).Holes;
        merged.PlanFor("layout-b").HoleCount = 9;
        var mergedPlan = merged.BuildPlanFile(document);
        Check(mergedPlan.Layouts.Count == 2, "converting every layout writes one plan entry per layout");
        Check(mergedPlan.Layouts.Any(entry => entry.LayoutId == "layout-b" && entry.Tee == "blue"), "a layout's own tee level is what its entry carries");
        Check(mergedPlan.Layouts.All(entry => entry.HoleCount == 9), "every layout plays the same number of holes the table set");

        var perHole = new ConversionDraft
        {
            DocumentPath = Path.Combine(root, "draft.dgcourse.json"),
            CourseId = "draft-per-hole",
            BaseCourse = "MinokaSprings",
            MergeIntoOneCourse = true,
            OneLayoutPerGameHole = true,
            EditedLayoutId = "layout-a",
        };
        perHole.PlanFor("layout-a").Holes = HolePlan.FromDocument(document, "layout-a", 2).Holes;
        perHole.PlanFor("layout-a").HoleCount = 2;
        perHole.PlanFor("layout-b").Holes = HolePlan.FromDocument(document, "layout-b", 2).Holes;
        perHole.PlanFor("layout-b").HoleCount = 2;
        var perHolePlan = perHole.BuildPlanFile(document);
        Check(perHolePlan.Layouts.Count == 0 && perHolePlan.HoleCount == 2, "one layout per game hole writes one course layout");
        Check(perHolePlan.HoleAt(1).TeeLevel == "white" && perHolePlan.HoleAt(2).TeeLevel == "blue", "each game hole plays a different layout's tee");

        var staging = Path.Combine(root, "staging");
        var written = perHole.WritePlanFile(staging);
        Check(File.Exists(written) && File.ReadAllText(written).Contains("\"schemaVersion\": 2"), "the plan file the converters read is written into the staging folder");
    }

    /// <summary>
    /// The Update path's rules: a layout read back from an installed course re-lands on the new
    /// document, and anything the new document does not hold is reported rather than guessed.
    /// </summary>
    static void UpdateRules(string root)
    {
        var document = WriteDocument(root, "new-doc.dgcourse.json", 10, new[] { "white", "blue" }, new[] { "a", "b" });
        var plan = HolePlan.FromDocument(document, "layout-a", 9);
        plan.HoleAt(3).SourceHole = 30;
        plan.HoleAt(4).TeeLevel = "purple";
        plan.HoleAt(5).PinWord = "e";
        var notes = new List<string>();
        plan.RemapOnto(document, notes);
        Check(plan.HoleAt(3).SourceHole == 30, "a missing Studio hole stays named so the update is refused");
        Check(notes.Any(line => line.Contains("Studio hole 30") && line.Contains("must be stopped")), "the hole that moved is named, not changed quietly");
        Check(notes.Any(line => line.Contains("purple") && line.Contains("must be stopped")), "a tee level the new document lacks is reported");
        Check(notes.Any(line => line.Contains("'e'") && line.Contains("must be stopped")), "a pin the new document lacks is reported");
        Check(plan.HoleAt(4).TeeLevel == "purple", "the unavailable tee level stays named instead of being replaced");
        Check(plan.HoleAt(1).Par == document.Holes[0].DocumentPar, "a kept layout keeps the par it read back");
        Check(plan.HoleAt(1).DistanceFeet > 0, "a kept layout takes its distance from the new document");

        var whole = HolePlan.FromDocument(document, "layout-a", 9);
        whole.Layouts.Add(whole.Clone("layout-a", "A"));
        whole.Layouts.Add(whole.Clone("layout-b", "B"));
        var back = HolePlan.ParseJson(whole.WriteJson());
        Check(back.Layouts.Count == 2, "a plan file with several layouts reads back with all of them");
        Check(back.DefaultLayout().LayoutId == "layout-a", "the layout the window shows is the file's default");
        Check(back.DefaultLayout().HoleAt(2).PinWord == whole.HoleAt(2).PinWord, "a layout's pins survive the round trip");

        var custom = HolePlan.FromDocument(document, "custom-a", 2);
        custom.InstalledCourse = true;
        custom.CourseHasLayouts = true;
        custom.HoleAt(1).PinChoice = "c";
        custom.HoleAt(1).LengthMeters = 77;
        var variant = custom.Clone("custom-b", "B");
        var installed = new HolePlan
        {
            CourseId = "custom-course",
            LayoutId = "custom-a",
            InstalledCourse = true,
            CourseHasLayouts = true,
            Layouts = new List<HolePlan> { custom, variant },
        };
        var installedBack = HolePlan.ParseJson(installed.WriteJson());
        Check(installedBack.InstalledCourse && installedBack.CourseHasLayouts, "an installed-course plan keeps its all-layout marker");
        Check(installedBack.Layouts.Count == 2 && installedBack.Layouts.Any(entry => entry.LayoutId == "custom-b"), "custom layout ids survive the manager's plan file");
        Check(installedBack.DefaultLayout().HoleAt(1).PinChoice == "c" && installedBack.DefaultLayout().HoleAt(1).LengthMeters == 77,
            "a custom pin variant and length survive the round trip");
        var customDraft = new ConversionDraft
        {
            DocumentPath = document.FilePath,
            CourseId = "custom-course",
            EditedLayoutId = "custom-a",
            ConvertAllLayouts = true,
        };
        customDraft.LayoutPlans["custom-a"] = custom;
        customDraft.LayoutPlans["custom-b"] = variant;
        var customFile = customDraft.BuildPlanFile(document);
        Check(customFile.InstalledCourse && customFile.Layouts.Count == 2 && customFile.Layouts.Any(entry => entry.LayoutId == "custom-b"),
            "the draft converts every recovered layout rather than replacing custom ids with document ids");
        var incompatibleDraft = new ConversionDraft
        {
            DocumentPath = document.FilePath,
            CourseId = "custom-course",
            EditedLayoutId = "custom-a",
            OneLayoutPerGameHole = true,
            LayoutPlans = new Dictionary<string, HolePlan> { ["custom-a"] = custom, ["custom-b"] = variant },
        };
        try
        {
            incompatibleDraft.BuildPlanFile(document);
            Check(false, "an installed-course plan cannot be split one layout per game hole");
        }
        catch (InvalidOperationException error)
        {
            Check(error.Message.Contains("cannot be split one layout per game hole"), "an installed-course plan cannot be split one layout per game hole");
        }
    }

    /// <summary>
    /// The folder choices the Folders dialog writes. They are checked here rather than by driving the
    /// dialog: the dialog's job is to write settings.json and hand the answers back to LibraryState.
    /// </summary>
    static void SettingsRules(string root)
    {
        var app = Path.Combine(root, "settings-app");
        Directory.CreateDirectory(app);
        var game = Path.Combine(root, "settings-game");
        var plugin = Path.Combine(game, "BepInEx", "plugins", "CustomCourseLoader");
        Directory.CreateDirectory(plugin);
        File.WriteAllText(Path.Combine(plugin, "CustomCourseLoader.dll"), "a stand-in plugin dll");
        File.WriteAllText(Path.Combine(root, LibraryState.LoaderRecordFileName), game);

        var chosen = new ManagerSettings { PluginFolderOverride = plugin };
        chosen.Save(app);
        Check(ManagerSettings.Load(app).PluginFolderOverride == plugin, "settings.json keeps the chosen plugin folder");
        var withChoice = LibraryState.Detect(app);
        Check(withChoice.PluginFolder == plugin, "the chosen plugin folder is the folder the library answers");
        Check(withChoice.PluginSource.Contains("settings.json"), "the header says the folder came from settings.json");
        Check(withChoice.ContentRoot == plugin, "the course library follows the chosen plugin folder");

        var cleared = ManagerSettings.Load(app);
        cleared.PluginFolderOverride = "";
        cleared.Save(app);
        var fallback = LibraryState.Detect(app);
        Check(fallback.PluginFolder == plugin, "a cleared choice falls back to the folder the loader record names");
        Check(!fallback.PluginSource.Contains("settings.json"), "a cleared choice is not claimed as settings.json");

        var bogus = ManagerSettings.Load(app);
        bogus.PluginFolderOverride = Path.Combine(root, "no-such-folder");
        bogus.ContentFolder = Path.Combine(root, "no-such-library");
        bogus.Save(app);
        var ignored = LibraryState.Detect(app);
        Check(ignored.PluginFolder == plugin, "a typed path that is not a folder is ignored rather than used");
        Check(!ignored.PluginSource.Contains("settings.json"), "an unusable typed path is not claimed as settings.json");
        Check(ignored.ContentRoot == plugin, "a typed course library that is not a folder falls back to the plugin folder");
        Check(ignored.ContentSource.Contains("not a folder"), "the header says the typed library is not a folder rather than showing an empty library");
    }

    static void ScriptResolution(string appDirectory)
    {
        var state = LibraryState.Detect(appDirectory);
        var script = state.FindScript("ConvertGlideLineCourse.ps1");
        Check(File.Exists(script), $"the port script is found from {state.ScriptFolder}");
        var validator = state.FindScript("ValidateCoursePackage.ps1");
        Check(File.Exists(validator), "the package validator is found");
        Check(File.Exists(state.FindScript("ConvertBonelabPallet.ps1")), "the BONELAB adapter is found");
        Check(File.Exists(state.FindScript("Install-CourseModPackage.ps1")), "the map file installer is found");
        Check(File.Exists(state.FindScript("ImportStudioCourse.ps1")), "the Studio import is found");
        Check(File.Exists(state.FindScript("RenderGlideLineTopDown.cjs")), "the preview renderer is found");
        Check(File.Exists(state.FindScript("CourseLayouts.cjs")), "the layout script an Update reads the installed layout back with is found");
        Check(File.Exists(state.PowerShellExe), "Windows PowerShell, which these scripts are written for, is found",
            $"looked for '{state.PowerShellExe}' (SystemRoot={(Environment.GetEnvironmentVariable("SystemRoot") ?? "unset")})");
    }

    static void ScrollRules()
    {
        Check(RowScrollPanel.WheelOffset(0, -120) == -RowScrollPanel.WheelNotchPixels, "one wheel notch down moves the content up by the notch");
        Check(RowScrollPanel.WheelOffset(-40, -120) == -80, "a second notch continues from where the page sits");
        Check(RowScrollPanel.WheelOffset(0, 120) == RowScrollPanel.WheelNotchPixels, "the wheel the other way moves the content back down");
        Check(RowScrollPanel.KeyOffset(0, Keys.Down, 400, -1200) == -24, "Down moves one step down");
        Check(RowScrollPanel.KeyOffset(-1200, Keys.Down, 400, -1200) == -1200, "Down stops at the last row");
        Check(RowScrollPanel.KeyOffset(-1200, Keys.Up, 400, -1200) == -1176, "Up moves one step back up");
        Check(RowScrollPanel.KeyOffset(-20, Keys.Up, 400, -1200) == 0, "Up stops at the first row");
        Check(RowScrollPanel.KeyOffset(0, Keys.PageDown, 400, -1200) == -200, "PageDown moves half a page");
        Check(RowScrollPanel.KeyOffset(0, Keys.End, 400, -1200) == -1200, "End goes to the last row");
        Check(RowScrollPanel.KeyOffset(-1200, Keys.Home, 400, -1200) == 0, "Home goes back to the first row");
        Check(RowScrollPanel.KeyOffset(-600, (Keys)9999, 400, -1200) == -600, "a key that is not a scroll key leaves the page where it sits");

        // The scroll offset only exists once the panel has drawn its scrollbars, so the page is put in a
        // window that is never shown: the handle is made, no window appears.
        var page = new RowScrollPanel { AutoScroll = true, Dock = DockStyle.Fill };
        var host = new Form { ClientSize = new Size(400, 300) };
        host.Controls.Add(page);
        page.Controls.Add(new Panel { Location = new Point(0, 0), Size = new Size(300, 1200) });
        _ = host.Handle;
        Check(page.ContentBottom == -900, "the page says where End has to stop, counted down from the top");
        page.ScrollWheel(-120);
        Check(page.AutoScrollPosition.Y == 0, "the wheel is accepted by a page that has not been shown", page.AutoScrollPosition.ToString());
        Check(page.ScrollKey(Keys.End), "a shown page takes End");
        Check(page.ScrollKey(Keys.Home), "a shown page takes Home");
    }

    /// <summary>
    /// The real window's row pages, built against a disposable library and never shown: twelve courses
    /// whose rows hang past the page, a wheel notch that moves the page, and End and Home that reach the
    /// last row and the first one. The scroll offset is invisible to UI Automation, so this is the check
    /// that says the pages scroll at all.
    /// </summary>
    static void RowPageScrollRules(string root)
    {
        var app = Path.Combine(root, "scroll-app");
        var plugin = Path.Combine(app, "Game", "BepInEx", "plugins", "CustomCourseLoader");
        var library = Path.Combine(root, "scroll-library");
        Directory.CreateDirectory(plugin);
        Directory.CreateDirectory(Path.Combine(plugin, "CourseEditor"));
        Directory.CreateDirectory(library);
        Directory.CreateDirectory(Path.Combine(library, "Courses"));
        Directory.CreateDirectory(Path.Combine(library, "Maps"));
        File.WriteAllText(Path.Combine(plugin, LibraryState.DefaultPluginDllName), "a stand-in plugin dll");
        File.WriteAllText(Path.Combine(plugin, LibraryState.LibraryPointerFileName), library);
        File.WriteAllText(Path.Combine(plugin, "CourseEditor", "catalog.js"),
            "window.DgmCourseCatalog = { courses: [{ id: 'canon-park', name: 'Canon Park', holes: [{ par: 3, lengthFeet: 300 }] }] };\n");
        File.WriteAllText(Path.Combine(app, "settings.json"),
            "{\"pluginFolder\":\"" + plugin.Replace("\\", "\\\\") + "\",\"contentFolder\":\"" + library.Replace("\\", "\\\\") + "\"}");
        for (var i = 1; i <= 12; i++)
        {
            File.WriteAllText(Path.Combine(library, "Courses", $"ridge-run-{i}.json"),
            "{\"schemaVersion\":2,\"id\":\"ridge-run-" + i + "\",\"name\":\"Ridge Run " + i + "\",\"baseCourse\":\"CanonPark\"," +
            "\"mapScene\":{\"bundlePath\":\"Maps/ridge-run-" + i + "-map/scene.bundle\",\"scenePath\":\"Assets/Scenes/RidgeRun" + i + ".unity\"}," +
            "\"holes\":[{\"par\":3,\"lengthMeters\":90,\"tee\":{\"x\":0,\"y\":0},\"basket\":{\"x\":0,\"y\":90}}]}");
            var mapFolder = Path.Combine(library, "Maps", $"ridge-run-{i}-map");
            Directory.CreateDirectory(mapFolder);
            File.WriteAllText(Path.Combine(mapFolder, "scene.bundle"), "a stand-in bundle");
        }

        var form = new MainForm(app);
        _ = form.Handle;
        Check(form.SelectTab("Installed courses"), "the Courses tab opens without a window being shown");
        form.LayoutRowPages();
        try
        {
            Check(form.ActiveRowCount == 12, "the Courses page holds the twelve fixture courses", $"{form.ActiveRowCount} rows");
            Check(form.ActiveLibrary.Contains(library), "the window reads the library the settings name", form.ActiveLibrary);
            Check(form.RowNameLabel(0).StartsWith("Ridge Run"), "a course row says the name the course JSON holds", form.RowNameLabel(0));
            Check(form.ActiveRowContentHeight > form.ActiveRowPageHeight, "twelve course rows hang past the page they sit in",
                $"rows {form.ActiveRowContentHeight} px, page {form.ActiveRowPageHeight} px");
            Check(form.ScrollActiveRowPage(-120), "the wheel is aimed at the page of the tab that is open");
            Check(form.ScrollActiveRowPageKey(Keys.End), "End scrolls to the last row");
            var bottom = form.ActiveRowContentHeight - form.ActiveRowPageHeight;
            Check(bottom > 0, "the rows past the page are what End has to reach", $"{bottom} px");
            Check(form.ScrollActiveRowPageKey(Keys.Home), "Home scrolls back to the first row");
            Check(form.ScrollActiveRowPageKey(Keys.Down), "Down scrolls one step", $"down->{form.ScrollActiveRowPageKey(Keys.Down)} offset {form.ActiveRowScrollOffsetY}");
            Check(!form.ScrollActiveRowPageKey((Keys)9999), "a key that is not a scroll key is left to the window");

            Check(form.SelectTab("Maps"), "the Maps tab opens too");
            Check(form.ActiveRowCount >= 1, "the Maps page holds the installed bundles", $"{form.ActiveRowCount} rows");
            Check(form.RowNameLabel(0).Length > 0, "a map row names its bundle", form.RowNameLabel(0));
            Check(form.ScrollActiveRowPage(-120), "the Maps page scrolls the same way");
            Check(form.ScrollActiveRowPageKey(Keys.End), "End works on the Maps page");
        }
        finally
        {
            form.Dispose();
        }
    }

    /// <summary>
    /// The Layouts page against a disposable library: the course is named by its own JSON, the variants
    /// come from the layouts the course carries, the base holes are the first entry, and the file the page
    /// writes holds an override only where a variant differs from the base. Nothing is written to the
    /// course here - that is Set-CourseLayouts.ps1's job, checked by Tools/TestSetCourseLayouts.ps1.
    /// </summary>
    static void LayoutRules(string root)
    {
        var app = Path.Combine(root, "layout-app");
        var plugin = Path.Combine(app, "Game", "BepInEx", "plugins", "CustomCourseLoader");
        var library = Path.Combine(root, "layout-library");
        Directory.CreateDirectory(plugin);
        Directory.CreateDirectory(Path.Combine(library, "Courses"));
        File.WriteAllText(Path.Combine(plugin, LibraryState.DefaultPluginDllName), "a stand-in plugin dll");
        File.WriteAllText(Path.Combine(plugin, LibraryState.LibraryPointerFileName), library);
        File.WriteAllText(Path.Combine(app, "settings.json"),
            "{\"pluginFolder\":\"" + plugin.Replace("\\", "\\\\") + "\",\"contentFolder\":\"" + library.Replace("\\", "\\\\") + "\"}");
        File.WriteAllText(Path.Combine(library, "Courses", "ridge.json"), """
        {"schemaVersion":2,"id":"ridge","name":"Ridge Run","baseCourse":"CanonPark",
         "holes":[{"par":3,"lengthMeters":60},{"par":3,"lengthMeters":70},{"par":4,"lengthMeters":80}],
         "layouts":[
           {"id":"white-a","name":"White A","default":true},
           {"id":"red-b","name":"Red B","holes":[{"hole":2,"par":4,"teeVariant":"Red"}]}]}
        """);
        File.WriteAllText(Path.Combine(library, "Courses", "z-all-red.json"), """
        {"schemaVersion":2,"id":"z-all-red","name":"All Red","baseCourse":"CanonPark",
         "holes":[{"par":3,"lengthMeters":60},{"par":4,"lengthMeters":70}],
         "layouts":[
           {"id":"white-a","name":"White A","default":true},
           {"id":"red-b","name":"Red B","holes":[{"hole":1,"teeVariant":"Red","pinVariant":"Blue"},{"hole":2,"teeVariant":"Red","pinVariant":"Blue"}]}]}
        """);
        File.WriteAllText(Path.Combine(library, "Courses", "z-legacy-layouts.json"), """
        {"schemaVersion":2,"id":"z-legacy-layouts","name":"Legacy Layouts","baseCourse":"CanonPark",
         "holes":[{"par":3,"lengthMeters":60},{"par":4,"lengthMeters":70}],
         "layouts":[
           {"id":"white-a","name":"White A","default":true},
           {"id":"red-a","name":"Red A","holes":[{"hole":1,"par":3,"lengthMeters":50},{"hole":2,"par":4,"lengthMeters":55}]},
           {"id":"red-b","name":"Red B","holes":[{"hole":1,"par":3,"lengthMeters":45},{"hole":2,"par":4,"lengthMeters":48}]}]}
        """);
        File.WriteAllText(Path.Combine(library, "Courses", "moved-tees.json"), """
        {"schemaVersion":2,"id":"moved-tees","name":"Moved Tees","baseCourse":"CanonPark",
         "mapScene":{"scenePath":"Assets/Scenes/MovedTees.unity","bundlePath":"Maps/moved-tees-map/scene.bundle"},
         "holes":[{"par":3,"lengthMeters":60,"mapTeePosition":{"x":100,"y":8,"z":0},"mapBasketPosition":{"x":200,"y":11,"z":0}},
                   {"par":3,"lengthMeters":70,"mapTeePosition":{"x":100,"y":8,"z":60},"mapBasketPosition":{"x":200,"y":11,"z":60}}],
         "layouts":[
           {"id":"white-a","name":"White A","default":true},
           {"id":"blue-a","name":"Blue A","holes":[{"hole":1,"lengthMeters":87,"mapTeePosition":{"x":406.0,"y":8.4,"z":266.8}}]}]}
        """);

        var form = new MainForm(app);
        _ = form.Handle;
        try
        {
            Check(form.SelectTab("Course layouts"), "the Layouts tab opens without a window being shown");
            Check(form.TabCaptions()[0] == "Installed courses", "the first tab says what it holds", form.TabCaptions()[0]);
            Check(form.TabCaptions()[2] == "Course layouts", "the layouts tab says Course layouts", form.TabCaptions()[2]);
            Check(form.LayoutCourseNames().Contains("Ridge Run"), "the Layouts page names the course, not a stand-in",
                string.Join(", ", form.LayoutCourseNames()));

            var variants = form.LayoutVariantNames();
            Check(variants[0].StartsWith("Base holes"), "the base holes come first, because every layout falls back to them", variants[0]);
            Check(variants.Count == 3, "the course's own layouts are listed", $"{variants.Count}: {string.Join(", ", variants)}");
            Check(variants.Any(line => line.Contains("White A") && line.Contains("default")), "the default layout is marked on the picker", string.Join(", ", variants));

            form.ChooseLayoutCourse("ridge");
            Check(form.LayoutCourseNames().Contains("Moved Tees"), "both courses in the library are offered", string.Join(", ", form.LayoutCourseNames()));
            form.ChooseLayoutVariant("red-b");
            Check(form.LayoutDropDownCount("tee") == 5, "the tee drop-down holds each name once, not once per show",
                $"{form.LayoutDropDownCount("tee")} items");
            Check(form.LayoutDropDownCount("pin") == 5, "the pin drop-down holds each name once", $"{form.LayoutDropDownCount("pin")} items");
            form.RefreshLayoutView();
            Check(form.LayoutDropDownCount("tee") == 5, "showing the variant again does not repeat the colours", $"{form.LayoutDropDownCount("tee")} items");
            Check(form.LayoutDropDownCount("pin") == 5, "nor the pins", $"{form.LayoutDropDownCount("pin")} items");
            Check(form.LayoutLengthHeader() == "Length (ft)", "a feet library says the length column is in feet", form.LayoutLengthHeader());
            Check(form.LayoutCellText(1, "length") == "197", "a 60 m hole reads as 197 ft", form.LayoutCellText(1, "length"));
            form.SetUnits("meters");
            Check(form.LayoutLengthHeader() == "Length (m)", "choosing metres renames the column", form.LayoutLengthHeader());
            Check(form.LayoutCellText(1, "length") == "60", "and shows the metres the course file holds", form.LayoutCellText(1, "length"));
            Check(form.LayoutCellText(1, "tee") == "White", "the tee column reads the pad colour, not the variant name", form.LayoutCellText(1, "tee"));
            Check(form.LayoutCellText(1, "pin") == "A", "the pin column reads a basket letter, not a pad colour", form.LayoutCellText(1, "pin"));
            Check(form.LayoutDropDownHas("pin", "A") && form.LayoutDropDownHas("pin", "E"),
                "the pin drop-down offers the basket letters A-E", string.Join(" ", form.LayoutDropDownItems("pin")));
            Check(form.LayoutCellText(2, "tee") == "Red", "Red B's overridden tee reads as its colour", form.LayoutCellText(2, "tee"));

            var csv = form.LayoutCsvText();
            Check(csv.StartsWith("layout,pos,hole,pad,pin,par"), "the export is the hole & tee CSV with a layout column when the course has several layouts", csv.Split('\n')[0]);
            Check(csv.Contains("red-b,2,,red,a,4"), "a layout's row carries the pad word, the basket letter and the par", csv.Replace("\n", " | "));
            Check(!csv.Contains("Base holes"), "the base holes are not written as a layout", csv.Replace("\n", " | "));

            var rows = form.LayoutEditRows();
            Check(rows.Any(row => row.Id == "red-b" && row.Overrides == 1), "Red B reads as one overridden hole - the moved par and the red tee sit on it",
                string.Join(", ", rows.Select(row => $"{row.Id}:{row.Overrides}")));

            var json = form.LayoutJsonForChecks().Replace(" ", "").Replace("`n", "");
            Check(json.Contains("\"id\":\"white-a\"") && json.Contains("\"id\":\"red-b\""), "both layouts are written", json);
            Check(json.Contains("\"teeVariant\":\"Red\""), "the red tee is written as an override", json);
            Check(json.Contains("\"2\""), "the override names the hole it changes", json);
            Check(!json.Contains("\"lengthMeters\""), "a hole the layout does not change carries no override", json);

            form.ChooseLayoutVariant("");
            Check(form.LayoutJsonForChecks().Replace(" ", "").Replace("`n", "").Contains("\"id\":\"white-a\""), "the base holes are shown but never written as a layout");

            Check(form.AddLayoutVariant("blue-c", "Blue C"), "a new variant is added as a copy of the one shown");
            Check(form.LayoutEditRows().Count == 3, "the added variant counts as a layout");
            Check(!form.AddLayoutVariant("blue-c", "Another Blue C"), "a second layout with the same id is refused");
            Check(!form.AddLayoutVariant("Blue C!", "Shouted"), "an id the loader would refuse is refused before anything is written");

            Check(form.MakeDefaultVariant("blue-c"), "a variant can be made the default");
            var defaults = form.LayoutEditRows().Count(row => row.IsDefault);
            Check(defaults == 1, "only one layout is marked default", $"{defaults} marked");
            Check(form.LayoutJsonForChecks().Replace(" ", "").Replace("`n", "").Contains("\"id\":\"blue-c\""), "the new variant is in the file the page would write");

            Check(form.SetLayoutHole(2, 5, null, null, null), "a hole can be edited on the variant shown");
            Check(form.LayoutJsonForChecks().Replace(" ", "").Replace("`n", "").Contains("\"par\":5"), "the edited par is written as an override");

            Check(form.RemoveLayoutVariant("red-b"), "a variant can be dropped from the page");
            Check(!form.LayoutJsonForChecks().Replace(" ", "").Replace("`n", "").Contains("\"red-b\""), "the dropped variant is gone from the file the page would write");
            Check(!form.RemoveLayoutVariant(""), "the base holes are not a layout and stay");

            // A course whose layouts move a tee by map position cannot be written here: the page only
            // carries par, length, pad and pin, so saving would drop the position the file already has.
            form.ChooseLayoutCourse("moved-tees");
            Check(form.LayoutUnsupportedFields().Contains("mapTeePosition"), "a layout that moves a tee by map position is named", string.Join(", ", form.LayoutUnsupportedFields()));
            Check(!form.LayoutSaveAllowed(), "Save is closed for a course whose layouts carry positions the page cannot write");
            Check(form.LayoutVariantNames().Count == 3, "its layouts are still listed for reading", string.Join(", ", form.LayoutVariantNames()));
            Check(!form.LayoutJsonForChecks().Replace(" ", "").Replace("`n", "").Contains("mapTeePosition"), "the page never writes a map position it cannot hold");
            form.ChooseLayoutCourse("ridge");
            Check(form.LayoutSaveAllowed(), "a course with only the fields the page writes can be saved");

            // A hole & tee CSV lands on the layouts in the page, in the face the web editor writes:
            // pad colour words and basket letters. Lengths are not in that CSV, so they stay as they are.
            form.ChooseLayoutVariant("red-b");
            Check(form.ImportLayoutCsv("pos,hole,pad,pin,par\n3,,blue,c,2\n") == 1, "a CSV row lands on the layout shown");
            Check(form.LayoutCellText(3, "tee") == "Blue" && form.LayoutCellText(3, "pin") == "C" && form.LayoutCellText(3, "par") == "2",
                "the imported pad, pin and par read back on the row", $"{form.LayoutCellText(3, "tee")}/{form.LayoutCellText(3, "pin")}/{form.LayoutCellText(3, "par")}");
            var jsonAfterCsv = form.LayoutJsonForChecks().Replace(" ", "").Replace("`n", "");
            Check(jsonAfterCsv.Contains("\"teeVariant\":\"Blue\"") && jsonAfterCsv.Contains("\"pinVariant\":\"Red\""),
                "the imported pad and pin are written as variant names, not colours and letters", jsonAfterCsv.Substring(0, Math.Min(160, jsonAfterCsv.Length)));
            Check(form.ImportLayoutCsv("pos,hole,pad,pin,par\n1,,green,a,3\n") == 1, "a level with no game pad still lands on the hole");
            Check(form.LayoutCellText(1, "tee") == "White", "and the pad it plays stays the pad it played", form.LayoutCellText(1, "tee"));
            Check(form.ImportLayoutCsv("pos,hole,pad,pin,par\n1,,blue,z,3\n") == 0, "a pin that is not A-E is refused", form.LayoutCellText(1, "pin"));
            Check(form.ImportLayoutCsv("pos,hole,pad,pin,par\n19,,blue,c,3\n") == 0, "a hole the course does not have is reported");
            form.ChooseLayoutVariant("white-a");
            Check(form.LayoutCellText(1, "tee") == "White", "White A's hole 1 plays the course's base pad", form.LayoutCellText(1, "tee"));
            Check(form.ImportLayoutCsv("layout,pos,hole,pad,pin,par\nwhite-a,1,,red,c,3\n") == 1, "a row naming another layout lands on that layout");
            Check(form.LayoutCellText(1, "tee") == "Red", "the layout named in the CSV got the red tee", form.LayoutCellText(1, "tee"));
            Check(form.ImportLayoutCsv("layout,pos,hole,pad,pin,par\nnobody-here,1,,red,c,3\n") == 0, "a row naming a layout this course does not have is reported");

            // A layout that overrides every hole's tee and pin must show those values on every
            // row when it is selected, and White/A again when the default layout is selected.
            form.ChooseLayoutCourse("z-all-red");
            form.ChooseLayoutVariant("red-b");
            Check(form.LayoutCellText(1, "tee") == "Red" && form.LayoutCellText(1, "pin") == "B",
                "every hole of a layout that overrides every hole reads its tee and pin",
                $"{form.LayoutCellText(1, "tee")}/{form.LayoutCellText(1, "pin")}");
            Check(form.LayoutCellText(2, "tee") == "Red" && form.LayoutCellText(2, "pin") == "B",
                "the second hole reads Red/B too, not the base White/A",
                $"{form.LayoutCellText(2, "tee")}/{form.LayoutCellText(2, "pin")}");
            form.ChooseLayoutVariant("white-a");
            Check(form.LayoutCellText(1, "tee") == "White" && form.LayoutCellText(1, "pin") == "A",
                "switching back to the default layout restores White/A",
                $"{form.LayoutCellText(1, "tee")}/{form.LayoutCellText(1, "pin")}");

            // A legacy layout file with geometry overrides but no tee/pin variants still
            // names what it plays: selecting red-a must show Red/A and red-b Red/B, not White/A.
            form.ChooseLayoutCourse("z-legacy-layouts");
            form.ChooseLayoutVariant("red-a");
            Check(form.LayoutCellText(1, "tee") == "Red" && form.LayoutCellText(1, "pin") == "A",
                "a variant-less red-a layout reads Red/A from its name",
                $"{form.LayoutCellText(1, "tee")}/{form.LayoutCellText(1, "pin")}");
            Check(form.LayoutCellText(2, "tee") == "Red" && form.LayoutCellText(2, "pin") == "A",
                "the second hole reads Red/A too",
                $"{form.LayoutCellText(2, "tee")}/{form.LayoutCellText(2, "pin")}");
            form.ChooseLayoutVariant("red-b");
            Check(form.LayoutCellText(1, "tee") == "Red" && form.LayoutCellText(1, "pin") == "B",
                "a variant-less red-b layout reads Red/B from its name",
                $"{form.LayoutCellText(1, "tee")}/{form.LayoutCellText(1, "pin")}");
        }
        finally
        {
            form.Dispose();
        }
    }
    /// <summary>
    /// A marshalled call that takes parameters must pass them: Control.BeginInvoke(delegate) with no
    /// argument array hands DynamicInvoke zero arguments for a one-parameter method, which threw
    /// TargetParameterCountException on the window's thread while a Validate run streamed its log. The
    /// source tree is checked when it is beside the program; an installed copy has none.
    /// </summary>
    static void SourceGuardRules(string appDirectory)
    {
        var repoRoot = "";
        foreach (var root in LibraryState.AncestorRoots(appDirectory))
        {
            if (File.Exists(Path.Combine(root, "CustomCourseLoader.csproj"))) { repoRoot = root; break; }
        }
        if (string.IsNullOrEmpty(repoRoot))
        {
            Check(true, "the source guard is skipped when no source tree is beside the program");
            return;
        }
        var source = File.ReadAllText(Path.Combine(repoRoot, "Tools", "CourseStudioManager", "MainForm.cs"));
        var offenders = source.Split('\n')
            .Where(line => line.Contains("BeginInvoke(new Action<"))
            .Where(line => !line.Contains("new object[]"))
            .ToList();
        Check(offenders.Count == 0, "a marshalled call with parameters carries its arguments",
            string.Join(" | ", offenders.Select(line => line.Trim())));
    }

    /// <summary>A big-endian 4-byte integer, the way PNG stores its chunk sizes and IHDR fields.</summary>
    static int BigEndianInt(byte[] bytes, int offset) =>
        (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];
}
