using System.Text.Json;
using System.Text.Json.Nodes;

namespace DgmCourseStudioManager;

/// <summary>
/// One game hole as the plan names it: the Studio hole it plays, the tee the document gives it, the
/// game tee pad that tee lands on, the pin, par, distance and foliage. The plan is written in the
/// layout file shape Tools/CourseLayouts.cjs reads (schema version 2), so the same file travels with
/// the built map and a re-import of a newer document lands on these holes.
/// </summary>
public sealed class HoleSelection
{
    public int GameHoleNumber;
    public int SourceHole;
    /// <summary>The Studio tee level, named the way the document names it, including levels with no game pad.</summary>
    public string TeeLevel = "";
    /// <summary>The Studio pin label: a, b, c, d, e, or whatever else the document carries.</summary>
    public string PinWord = "";
    /// <summary>The game pin variant, kept separately when it differs from the document basket's own label.</summary>
    public string PinChoice = "";
    public int? Par;
    public int LengthMeters;
    public double DistanceFeet;
    public string Foliage = "";
    public string Card = "";

    /// <summary>The game tee pad this tee plays. A level with no pad plays the pad the person picked.</summary>
    public string Pad => PadChoice.Length > 0 ? PadChoice : (LevelHasGamePad ? HolePlan.PadForLevel(TeeLevel) : "");

    /// <summary>
    /// The pad picked for a document level the game has no equivalent for - green, purple. Never
    /// rounded to a nearby colour: the level stays named and the pad is asked for.
    /// </summary>
    public string PadChoice = "";

    /// <summary>Whether the game has a pad for the level the document names.</summary>
    public bool LevelHasGamePad => HolePlan.PadForLevel(TeeLevel).Length > 0;
}

/// <summary>
/// The hole plan one course plays, as the window shows it and as the layout file writes it.
/// </summary>
public sealed class HolePlan
{
    public const int MaxHoles = 18;

    public string CourseId = "";
    public string LayoutId = "";
    public string LayoutName = "";
    public string Tee = "";
    public string Pin = "";
    public int HoleCount = 9;

    /// <summary>An installed-course export carries every layout, including ids the document does not have.</summary>
    public bool InstalledCourse;
    public bool CourseHasLayouts = true;

    /// <summary>Rows keyed by game hole number, 1-based, in the order the game plays them.</summary>
    public Dictionary<int, HoleSelection> Holes = new();

    /// <summary>When this plan carries the whole layout file: one entry per layout the course plays.</summary>
    public List<HolePlan> Layouts = new();

    /// <summary>Rows a hole-plan CSV could not use, reported the way CourseLayouts.cjs reports them.</summary>
    public List<string> Problems = new();

    /// <summary>The document's tee levels in Studio's own order, named in full rather than folded onto pads.</summary>
    public static readonly string[] TeeLevels = { "white", "blue", "gold", "red", "green", "purple", "black" };

    /// <summary>The document's pin labels, in order.</summary>
    public static readonly string[] PinPositions = { "a", "b", "c", "d", "e", "f", "g", "h" };

    /// <summary>Every Studio tee level, with the game tee pad it plays. Levels with no pad stay named.</summary>
    public static readonly (string Level, string Pad)[] StudioLevels =
    {
        ("white", "Default"),
        ("blue", "Blue"),
        ("gold", "Yellow"),
        ("red", "Red"),
        ("green", ""),
        ("purple", ""),
        ("black", "Black"),
    };

    /// <summary>
    /// The words a hole-plan CSV's pad column takes: the document's own levels and the game's pad
    /// names, since white reads as default and gold as yellow in files that already exist.
    /// </summary>
    static readonly Dictionary<string, string> PadWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["white"] = "Default",
        ["default"] = "Default",
        ["blue"] = "Blue",
        ["red"] = "Red",
        ["gold"] = "Yellow",
        ["yellow"] = "Yellow",
        ["black"] = "Black",
    };

    public static string PadForLevel(string level) =>
        PadWords.TryGetValue((level ?? "").Trim(), out var pad) ? pad : "";

    /// <summary>The game's pad names, the order the window's Pad column offers them in.</summary>
    public static readonly string[] PadNames = { "Default", "Blue", "Red", "Yellow", "Black" };

    /// <summary>A pad the person typed or picked, normalised: white reads as Default, gold as Yellow.</summary>
    public static string PadFromWord(string word) =>
        PadWords.TryGetValue((word ?? "").Trim(), out var pad) ? pad : "";

    public static string StudioWordForPad(string pad) =>
        StudioLevels.FirstOrDefault(entry => entry.Pad == (pad ?? "").Trim()).Level;

    public static string PinForWord(string word) => (word ?? "").Trim().ToLowerInvariant() switch
    {
        "a" => "Default",
        "b" => "Blue",
        "c" => "Red",
        "d" => "Yellow",
        "e" => "Black",
        _ => "",
    };

    public static string WordForPin(string variant) => (variant ?? "").Trim().ToLowerInvariant() switch
    {
        "default" => "a",
        "blue" => "b",
        "red" => "c",
        "yellow" => "d",
        "black" => "e",
        _ => "",
    };

    /// <summary>
    /// GlideLine's own par rule, the same table and the same ladder ConvertGlideLineCourse.ps1 applies:
    /// the three lengths name where par 4, 5 and 6 begin, and the converter decides par 3, 4, 5 or 6
    /// from the hole's effective length - par 3 below the par-5 length, par 4 below the par-6 length,
    /// par 5 below twice that band, par 6 past it. Used only where the document gives no par; a blank
    /// row stays blank and the document or base course decides it.
    /// </summary>
    public static int ParForDistance(double feet, string teeLevel, string foliage = "")
    {
        var effective = foliage.Equals("heavy", StringComparison.OrdinalIgnoreCase) ? feet * HeavyFoliageFactor : feet;
        var limits = ParThresholds(teeLevel);
        if (effective < limits[1]) return 3;
        if (effective < limits[2]) return 4;
        if (effective < limits[2] + (limits[2] - limits[1])) return 5;
        return 6;
    }

    /// <summary>The factor ConvertGlideLineCourse.ps1 applies to a hole whose foliage is heavy.</summary>
    public const double HeavyFoliageFactor = 1.12;

    /// <summary>The par a row shows: what the person or the document set, else GlideLine's rule for its distance.</summary>
    public int ParToShow(int position)
    {
        var row = HoleAt(position);
        return row.Par ?? ParForDistance(row.DistanceFeet, row.TeeLevel, row.Foliage);
    }

    public HoleSelection HoleAt(int position)
    {
        if (Holes.TryGetValue(position, out var existing)) return existing;
        var fresh = new HoleSelection { GameHoleNumber = position, SourceHole = position };
        Holes[position] = fresh;
        return fresh;
    }

    public void SetHoleCount(int count)
    {
        HoleCount = Math.Min(Math.Max(count, 1), MaxHoles);
        foreach (var key in Holes.Keys.Where(key => key > HoleCount).ToList()) Holes.Remove(key);
    }

    /// <summary>
    /// A copy of this plan under a new layout id and name: what Add layout does. The rows, their
    /// distances and their pars carry over; only the layout's own tee and pin labels change.
    /// </summary>
    public HolePlan Clone(string layoutId, string layoutName)
    {
        var copy = new HolePlan
        {
            CourseId = CourseId,
            LayoutId = layoutId,
            LayoutName = layoutName,
            Tee = Tee,
            Pin = Pin,
            HoleCount = HoleCount,
            InstalledCourse = InstalledCourse,
            CourseHasLayouts = CourseHasLayouts,
        };
        foreach (var pair in Holes)
        {
            copy.Holes[pair.Key] = new HoleSelection
            {
                GameHoleNumber = pair.Value.GameHoleNumber,
                SourceHole = pair.Value.SourceHole,
                TeeLevel = pair.Value.TeeLevel,
                PinWord = pair.Value.PinWord,
                PinChoice = pair.Value.PinChoice,
                Par = pair.Value.Par,
                LengthMeters = pair.Value.LengthMeters,
                DistanceFeet = pair.Value.DistanceFeet,
                Foliage = pair.Value.Foliage,
                Card = pair.Value.Card,
                PadChoice = pair.Value.PadChoice,
            };
        }
        return copy;
    }

    /// <summary>
    /// Fill each row's tee, pin and distance from the document: the level the document gives that
    /// Studio hole and the pin it carries, so the table starts on what the document actually holds.
    /// </summary>
    public void NormalizeLevels(StudioDocument document)
    {
        foreach (var position in Enumerable.Range(1, HoleCount))
        {
            var row = HoleAt(position);
            var source = row.SourceHole > 0 ? row.SourceHole : position;
            row.SourceHole = source;
            var hole = document.Holes.FirstOrDefault(candidate => candidate.Number == source);
            if (hole == null) continue;
            // A row on the layout's own tee and pin is an override, and only a hole the document
            // pairs with both carries them: the plan names neither on the rest, so the converter
            // skips those rows and leaves the hole on its base tee. A row the person set already
            // keeps its choice; validation refuses it when the document lacks it.
            var pairs = !string.IsNullOrEmpty(Tee) && !string.IsNullOrEmpty(Pin)
                && hole.TeeLevels.Contains(Tee.ToLowerInvariant()) && hole.Pins.Contains(Pin.ToLowerInvariant());
            // A hole the document does not pair with the layout's tee and pin keeps the base
            // hole: name neither, so the converter skips the row instead of failing on a
            // white/a selection the layout does not own. An explicit non-default choice the
            // person set is left alone for ValidateAgainst to refuse.
            if (!pairs && !string.IsNullOrEmpty(Tee) && !string.IsNullOrEmpty(Pin)
                && (!string.Equals(row.TeeLevel, Tee, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(row.PinWord, Pin, StringComparison.OrdinalIgnoreCase)))
            { row.TeeLevel = ""; row.PinWord = ""; }
            if (string.IsNullOrEmpty(row.TeeLevel) && pairs) row.TeeLevel = Tee;
            else if (string.IsNullOrEmpty(row.TeeLevel) && string.IsNullOrEmpty(Tee))
                row.TeeLevel = FirstLevel(hole, TeeLevels);
            if (string.IsNullOrEmpty(row.PinWord) && pairs) row.PinWord = Pin;
            else if (string.IsNullOrEmpty(row.PinWord) && string.IsNullOrEmpty(Pin))
                row.PinWord = FirstLevel(hole, PinPositions);
            if (row.DistanceFeet <= 0) row.DistanceFeet = hole.DistanceFeet;
            if (string.IsNullOrEmpty(row.Foliage)) row.Foliage = hole.Foliage;
            if (row.Par == null) row.Par = hole.DocumentPar ?? ParForDistance(row.DistanceFeet, row.TeeLevel, row.Foliage);
        }
    }

    static string FirstLevel(StudioDocument.Hole hole, string[] order) =>
        hole.TeeLevels.Concat(hole.Pins).FirstOrDefault(level => Array.IndexOf(order, level) >= 0) ?? "";

    public double TotalFeet() => Holes.Values.Sum(row => row.DistanceFeet);

    public string DistanceText(bool feet) => feet
        ? $"{Math.Round(TotalFeet())} ft"
        : $"{Math.Round(TotalFeet() * 0.3048)} m";

    public List<string> ValidateAgainst(StudioDocument document)
    {
        var problems = new List<string>();
        if (HoleCount < 1 || HoleCount > MaxHoles) problems.Add($"A course plays 1-{MaxHoles} holes; this plan says {HoleCount}.");
        foreach (var position in Enumerable.Range(1, HoleCount))
        {
            var row = HoleAt(position);
            var source = row.SourceHole > 0 ? row.SourceHole : position;
            var hole = document.Holes.FirstOrDefault(candidate => candidate.Number == source);
            if (hole == null)
            {
                problems.Add($"Game hole {position} names Studio hole {source}, which the document does not carry.");
                continue;
            }
            // A row on the layout's own tee is an override, not a demand: holes the document pairs
            // with that tee play it, and the rest keep the base hole's tee, exactly as the converter
            // reads the plan. Only a row that picks a different tee than the layout's is refused when
            // the document has no such tee on that hole.
            var level = string.IsNullOrEmpty(row.TeeLevel) ? Tee : row.TeeLevel;
            if (!string.IsNullOrEmpty(level) && !string.Equals(level, Tee, StringComparison.OrdinalIgnoreCase)
                && !hole.TeeLevels.Contains(level.ToLowerInvariant()) && hole.TeeLevels.Count > 0)
                problems.Add($"Game hole {position} (Studio hole {source}) has no '{level}' tee in the document.");
            if (!string.IsNullOrEmpty(level) && HolePlan.PadForLevel(level).Length == 0 && string.IsNullOrEmpty(row.PadChoice))
                problems.Add($"Game hole {position} plays the document's '{level}' tee, which the game has no pad for; pick the pad it plays.");
            // The same override rule for baskets: a row on the layout's own pin keeps the base
            // basket on holes the document does not pair with that pin.
            var word = string.IsNullOrEmpty(row.PinWord) ? Pin : row.PinWord;
            if (!string.IsNullOrEmpty(word) && !string.Equals(word, Pin, StringComparison.OrdinalIgnoreCase)
                && !hole.Pins.Contains(word.ToLowerInvariant()) && hole.Pins.Count > 0)
                problems.Add($"Game hole {position} (Studio hole {source}) has no '{word}' basket in the document.");
            if (row.Par is not null && row.Par < 1 || row.Par is not null && row.Par > 8)
                problems.Add($"Game hole {position} par {row.Par} is outside 1-8.");
        }
        return problems;
    }

    /// <summary>The layout file the converters read: schema version 2, one entry per layout played.</summary>
    public string WriteJson()
    {
        var entries = Layouts.Count > 0 ? Layouts : new List<HolePlan> { this };
        var defaultId = string.IsNullOrEmpty(LayoutId) ? entries[0].LayoutId : LayoutId;
        var layouts = new JsonArray();
        foreach (var entry in entries)
        {
            var holes = new JsonObject();
            foreach (var position in Enumerable.Range(1, entry.HoleCount))
            {
                var row = entry.HoleAt(position);
                var hole = new JsonObject
                {
                    ["source"] = row.SourceHole > 0 ? row.SourceHole : position,
                    ["tee"] = row.TeeLevel,
                    ["pin"] = row.PinWord,
                    ["pad"] = row.Pad.Length > 0 ? row.Pad.ToLowerInvariant() : null,
                    ["pinVariant"] = row.PinChoice.Length > 0 ? row.PinChoice.ToLowerInvariant() : null,
                    ["length"] = row.LengthMeters > 0 ? row.LengthMeters : null,
                    ["distance"] = row.DistanceFeet > 0 ? Math.Round(row.DistanceFeet, 1) : null,
                    ["foliage"] = row.Foliage,
                };
                if (row.Par != null) hole["par"] = row.Par.Value;
                holes[position.ToString()] = hole;
            }
            var layout = new JsonObject
            {
                ["id"] = entry.LayoutId,
                ["name"] = string.IsNullOrEmpty(entry.LayoutName) ? entry.LayoutId : entry.LayoutName,
                ["tee"] = entry.Tee,
                ["pin"] = entry.Pin,
                ["holes"] = holes,
            };
            // Only the default layout carries a hole count: it is the course's hole list, and the
            // converter reads it as the course. A variant with a hole count is read as a remapped
            // course and must play every hole, so variants stay pairing-filtered - holes the document
            // does not pair with their tee and pin keep the base hole, exactly as the layouts the
            // document's own setup lands on.
            if (entry.LayoutId == defaultId) layout["holeCount"] = entry.HoleCount;
            layouts.Add(layout);
        }
        var document = new JsonObject
        {
            ["schemaVersion"] = 2,
            ["courseId"] = CourseId,
            ["defaultLayout"] = defaultId,
            ["layouts"] = layouts,
        };
        if (InstalledCourse)
        {
            document["installedCourse"] = true;
            document["courseHasLayouts"] = CourseHasLayouts;
        }
        return document.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static HolePlan ParseJson(string text)
    {
        var file = JsonNode.Parse(text) ?? throw new InvalidOperationException("The layout plan is not JSON.");
        var plan = new HolePlan
        {
            CourseId = file["courseId"]?.GetValue<string>() ?? "",
            LayoutId = file["defaultLayout"]?.GetValue<string>() ?? "",
            InstalledCourse = file["installedCourse"]?.GetValue<bool>() ?? false,
            CourseHasLayouts = file["courseHasLayouts"]?.GetValue<bool>() ?? true,
        };
        var entries = file["layouts"]?.AsArray() ?? new JsonArray();
        if (entries.Count == 0) throw new InvalidOperationException("The layout plan carries no layouts.");
        foreach (var entry in entries)
        {
            var layout = new HolePlan
            {
                CourseId = plan.CourseId,
                LayoutId = entry?["id"]?.GetValue<string>() ?? "",
                LayoutName = entry?["name"]?.GetValue<string>() ?? "",
                Tee = entry?["tee"]?.GetValue<string>() ?? "",
                Pin = entry?["pin"]?.GetValue<string>() ?? "",
                HoleCount = ClampCount(entry?["holeCount"]?.GetValue<double>() ?? 9),
                InstalledCourse = plan.InstalledCourse,
                CourseHasLayouts = plan.CourseHasLayouts,
            };
            foreach (var pair in (entry?["holes"]?.AsObject() ?? new JsonObject()))
            {
                if (!int.TryParse(pair.Key, out var position) || position < 1) continue;
                var row = pair.Value?.AsObject() ?? new JsonObject();
                var selection = layout.HoleAt(position);
                selection.SourceHole = (int)Math.Round(row["source"]?.GetValue<double>() ?? position);
                selection.TeeLevel = row["tee"]?.GetValue<string>() ?? "";
                selection.PinWord = row["pin"]?.GetValue<string>() ?? "";
                selection.PadChoice = row["pad"]?.GetValue<string>() ?? "";
                selection.PinChoice = row["pinVariant"]?.GetValue<string>() ?? "";
                selection.LengthMeters = (int)Math.Round(row["length"]?.GetValue<double>() ?? 0);
                selection.Par = row["par"] is null ? null : (int)Math.Round(row["par"]!.GetValue<double>());
                selection.DistanceFeet = row["distance"]?.GetValue<double>() ?? 0;
                selection.Foliage = row["foliage"]?.GetValue<string>() ?? "";
            }
            plan.Layouts.Add(layout);
        }
        if (plan.Layouts.Count == 1)
        {
            var only = plan.Layouts[0];
            plan.LayoutId = string.IsNullOrEmpty(plan.LayoutId) ? only.LayoutId : plan.LayoutId;
            plan.LayoutName = only.LayoutName;
            plan.Tee = only.Tee;
            plan.Pin = only.Pin;
            plan.HoleCount = only.HoleCount;
            plan.Holes = only.Holes;
            plan.Layouts.Clear();
        }
        return plan;
    }

    static int ClampCount(double value) => Math.Min(Math.Max((int)Math.Round(value), 1), MaxHoles);

    /// <summary>The layout the file names as its default, or this plan when it carries only one.</summary>
    public HolePlan DefaultLayout()
    {
        if (Layouts.Count == 0) return this;
        return Layouts.FirstOrDefault(candidate => candidate.LayoutId == LayoutId) ?? Layouts[0];
    }

    /// <summary>
    /// Re-land a plan read back from an installed course onto a newer document without guessing. A
    /// source, tee level or pin the new document cannot supply stays named, so validation stops the
    /// update and the person can choose the document's layouts instead of losing the customization.
    /// </summary>
    public void RemapOnto(StudioDocument document, List<string> notes)
    {
        var numbers = document.Holes.Select(hole => hole.Number).ToList();
        foreach (var position in Enumerable.Range(1, HoleCount))
        {
            var row = HoleAt(position);
            if (row.SourceHole <= 0 || !numbers.Contains(row.SourceHole))
                notes.Add($"game hole {position} named Studio hole {row.SourceHole}, which the new document does not hold; the update must be stopped");
            var hole = document.Holes.FirstOrDefault(candidate => candidate.Number == row.SourceHole);
            if (hole != null)
            {
                row.DistanceFeet = hole.DistanceFeet;
                if (!string.IsNullOrEmpty(hole.Foliage)) row.Foliage = hole.Foliage;
            }
            if (!string.IsNullOrEmpty(row.TeeLevel) && !document.TeeLevelsPresent.Contains(row.TeeLevel))
                notes.Add($"game hole {position} names tee level '{row.TeeLevel}', which the new document does not carry; the update must be stopped");
            if (!string.IsNullOrEmpty(row.PinWord) && !document.PinLabelsPresent.Contains(row.PinWord))
                notes.Add($"game hole {position} names pin '{row.PinWord}', which the new document does not carry; the update must be stopped");
        }
        if (HoleCount > numbers.Count)
            notes.Add($"the plan plays {HoleCount} holes but the new document holds {numbers.Count}; the last {HoleCount - numbers.Count} cannot be played");
    }

    /// <summary>
    /// The repo's hole-plan CSV - the same file <c>Tools/CourseLayouts.cjs csv-in/csv-out</c> and the web
    /// editor's Hole &amp; tee table read and write: <c>pos,hole,pad,pin,par</c>, with a leading
    /// <c>layout</c> column when the file carries several layouts, and the older
    /// <c>hole,tee,pin</c> form still read. Blank and <c>#</c> lines are ignored, a row may be partial,
    /// and a row that cannot be used is reported in <see cref="Problems"/> rather than guessed.
    /// </summary>
    public static HolePlan ParseCsv(string text, string layoutId = "")
    {
        var plan = new HolePlan { LayoutId = layoutId, HoleCount = 0 };
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var form = "plan";
        var hasLayout = false;
        var byLayout = new Dictionary<string, HolePlan>(StringComparer.OrdinalIgnoreCase);

        for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var line = lines[lineIndex].Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            var cells = line.Split(',').Select(cell => cell.Trim()).ToList();
            var head = cells[0].ToLowerInvariant();
            if (head == "layout") { form = "plan"; hasLayout = true; continue; }
            if (head == "pos") { form = "plan"; hasLayout = false; continue; }
            if (head == "hole") { form = "legacy"; hasLayout = false; continue; }

            var label = "";
            var body = cells;
            if (hasLayout)
            {
                if (cells.Count < 2)
                {
                    plan.Problems.Add($"line {lineIndex + 1}: needs a layout name then a hole number");
                    continue;
                }
                label = cells[0];
                body = cells.Skip(1).ToList();
            }
            var position = ParseWhole(body[0]);
            if (position < 1 || position > MaxHoles)
            {
                plan.Problems.Add($"line {lineIndex + 1}: the position must be a whole number from 1 to {MaxHoles}");
                continue;
            }

            int source = position;
            string padText = "", pinText = "", parText = "";
            if (form == "legacy")
            {
                padText = body.Count > 1 ? body[1] : "";
                pinText = body.Count > 2 ? body[2] : "";
                if (body.Count > 3)
                {
                    plan.Problems.Add($"line {lineIndex + 1}: too many columns for hole,tee,pin");
                    continue;
                }
            }
            else
            {
                // A blank hole means this game hole plays the Studio hole of the same number.
                if (body.Count > 1 && body[1].Length > 0)
                {
                    var parsedSource = ParseWhole(body[1]);
                    if (parsedSource < 1 || parsedSource > 99)
                    {
                        plan.Problems.Add($"line {lineIndex + 1}: the Studio hole must be a whole number from 1 to 99");
                        continue;
                    }
                    source = parsedSource;
                }
                padText = body.Count > 2 ? body[2] : "";
                pinText = body.Count > 3 ? body[3] : "";
                parText = body.Count > 4 ? body[4] : "";
                if (body.Count > 5)
                {
                    plan.Problems.Add($"line {lineIndex + 1}: too many columns for pos,hole,pad,pin,par");
                    continue;
                }
            }

            var level = "";
            var padChoice = "";
            var word = padText.Trim();
            if (word.Length > 0)
            {
                padChoice = PadForLevel(word);
                if (padChoice.Length > 0) level = StudioWordForPad(padChoice);
                else if (Array.IndexOf(TeeLevels, word.ToLowerInvariant()) >= 0) level = word.ToLowerInvariant();
                else
                {
                    plan.Problems.Add($"line {lineIndex + 1}: '{padText}' is not a tee pad this course can play");
                    continue;
                }
            }
            if (pinText.Length > 0 && PinForWord(pinText).Length == 0)
            {
                plan.Problems.Add($"line {lineIndex + 1}: '{pinText}' is not a basket pin A-E");
                continue;
            }
            int? par = null;
            if (parText.Length > 0)
            {
                var parsedPar = ParseWhole(parText);
                if (parsedPar < 1 || parsedPar > 8)
                {
                    plan.Problems.Add($"line {lineIndex + 1}: '{parText}' is not a par of 1-8");
                    continue;
                }
                par = parsedPar;
            }

            HolePlan target;
            if (string.IsNullOrEmpty(label) || string.IsNullOrEmpty(layoutId) || label.Equals(layoutId, StringComparison.OrdinalIgnoreCase))
            {
                target = plan;
            }
            else
            {
                if (!byLayout.TryGetValue(label, out var other))
                {
                    other = new HolePlan { CourseId = plan.CourseId, LayoutId = label, LayoutName = label };
                    byLayout[label] = other;
                }
                target = other;
            }
            var row = target.HoleAt(position);
            row.SourceHole = source;
            if (level.Length > 0) row.TeeLevel = level;
            if (padChoice.Length > 0) row.PadChoice = padChoice;
            if (pinText.Length > 0) row.PinWord = pinText.ToLowerInvariant();
            if (par != null) row.Par = par;
            target.HoleCount = Math.Max(target.HoleCount, position);
        }

        // Rows for another layout are kept beside the plan rather than applied to it; a table with no
        // rows for this layout is an empty plan, which the window answers with "nothing applied".
        foreach (var entry in byLayout.Values)
        {
            if (!plan.Layouts.Contains(entry)) plan.Layouts.Add(entry);
        }
        plan.HoleCount = Math.Max(plan.HoleCount, plan.Holes.Keys.Count > 0 ? plan.Holes.Keys.Max() : 0);
        return plan;
    }

    static int ParseWhole(string text) => int.TryParse(text, out var value) ? value : 0;

    /// <summary>
    /// The plan written as the repo's hole-plan CSV. The pad column takes the game pad, or the
    /// document's own level when the level has no pad at all, so a green or purple tee survives the
    /// round trip instead of vanishing as a blank.
    /// </summary>
    public string ToCsv()
    {
        var entries = Layouts.Count > 0 ? Layouts : new List<HolePlan> { this };
        var multi = entries.Count > 1;
        var lines = new List<string> { multi ? "layout,pos,hole,pad,pin,par" : "pos,hole,pad,pin,par" };
        foreach (var entry in entries)
        {
            var label = multi ? (string.IsNullOrEmpty(entry.LayoutId) ? entry.LayoutName : entry.LayoutId) : "";
            for (int position = 1; position <= entry.HoleCount; position++)
            {
                var row = entry.HoleAt(position);
                var parts = new List<string>
                {
                    position.ToString(),
                    row.SourceHole != position ? row.SourceHole.ToString() : "",
                    row.Pad.Length > 0 ? row.Pad.ToLowerInvariant() : row.TeeLevel,
                    row.PinWord.Length > 0 ? row.PinWord.ToUpperInvariant() : "",
                    row.Par?.ToString() ?? "",
                };
                if (multi) parts.Insert(0, label);
                lines.Add(string.Join(",", parts));
            }
        }
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>A plan for a document: every hole the document holds, in its order, up to the count played.</summary>
    public static HolePlan FromDocument(StudioDocument document, string layoutId, int holeCount)
    {
        var layout = document.Layouts.FirstOrDefault(candidate => candidate.Id == layoutId);
        var plan = new HolePlan
        {
            CourseId = document.DocumentId,
            LayoutId = layoutId,
            LayoutName = layout?.Name ?? layoutId,
            Tee = layout?.Tee ?? (document.TeeLevelsPresent.FirstOrDefault() ?? "blue"),
            Pin = layout?.Pin ?? (document.PinLabelsPresent.FirstOrDefault() ?? "a"),
            HoleCount = ClampCount(holeCount > 0 ? holeCount : Math.Min(document.Holes.Count, MaxHoles)),
        };
        for (int position = 1; position <= plan.HoleCount; position++)
        {
            var source = document.Holes.FirstOrDefault(hole => hole.Number == position)?.Number ?? position;
            plan.HoleAt(position).SourceHole = source;
        }
        plan.NormalizeLevels(document);
        return plan;
    }

    /// <summary>The tee pad dropdown: every Studio level the document holds, named in full.</summary>
    public static List<string> LevelsToShow(StudioDocument document)
    {
        var present = document.TeeLevelsPresent.Where(level => Array.IndexOf(TeeLevels, level) >= 0).ToList();
        return present.Count > 0 ? present : TeeLevels.ToList();
    }

    /// <summary>The pin dropdown: the labels the document carries, in Studio's order.</summary>
    public static List<string> PinsToShow(StudioDocument document)
    {
        var present = document.PinLabelsPresent.Where(label => Array.IndexOf(PinPositions, label) >= 0).ToList();
        return present.Count > 0 ? present : PinPositions.Take(5).ToList();
    }

    /// <summary>A pad's colour for the table, the same colours the game's pads carry.</summary>
    public static System.Drawing.Color PadColor(string pad) => pad switch
    {
        "Default" => System.Drawing.Color.FromArgb(235, 235, 235),
        "Blue" => System.Drawing.Color.FromArgb(64, 120, 200),
        "Red" => System.Drawing.Color.FromArgb(200, 70, 60),
        "Yellow" => System.Drawing.Color.FromArgb(220, 180, 60),
        "Black" => System.Drawing.Color.FromArgb(40, 40, 40),
        _ => System.Drawing.Color.FromArgb(120, 140, 120),
    };

    /// <summary>
    /// GlideLine's par table in feet per tee colour, copied from ConvertGlideLineCourse.ps1: where
    /// par 4, par 5 and par 6 begin. The same three numbers separate the tee bands the window names -
    /// a hole below the par-4 length plays a short tee, one below par 5 a medium tee, one below par 6
    /// a long tee. This is the reference the plan's distances are checked against, not a decision the
    /// manager makes on its own.
    /// </summary>
    static double[] ParThresholds(string teeLevel) => (teeLevel ?? "").Trim().ToLowerInvariant() switch
    {
        "gold" => new[] { 250.0, 625.0, 1000.0 },
        "blue" => new[] { 200.0, 525.0, 800.0 },
        "white" => new[] { 160.0, 450.0, 675.0 },
        "red" => new[] { 140.0, 375.0, 550.0 },
        "green" => new[] { 100.0, 325.0, 475.0 },
        "purple" => new[] { 80.0, 275.0, 400.0 },
        _ => new[] { 200.0, 525.0, 800.0 },
    };

    /// <summary>The band one hole's length lands on for its tee level: short, medium or long.</summary>
    public static string TeeBand(string teeLevel, double feet)
    {
        var limits = ParThresholds(teeLevel);
        if (feet < limits[0]) return "short";
        if (feet < limits[1]) return "medium";
        if (feet < limits[2]) return "long";
        return "extra long";
    }
}
