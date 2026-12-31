using System.Text.Json;

namespace DgmCourseStudioManager;

/// <summary>
/// A GlideLine Studio document (.dgcourse.json), read before anything is written so the window can say
/// what the file is. Hole numbers follow the rule the converters use: a hole's own number, or the first
/// free one, in the order the game plays them. Studio's own labels never appear in the window - only
/// these numbers.
/// </summary>
public sealed class StudioDocument
{
    public sealed class Hole
    {
        public string Id = "";
        public int Number;
        public double FairwayWidthFeet;
        public int? DocumentPar;
        public string Foliage = "";
        public List<string> TeeLevels = new();
        public List<string> Pins = new();
        /// <summary>Straight tee-to-basket distance in feet for the hole's own default tee and pin.</summary>
        public double DistanceFeet;
    }

    public sealed class Layout
    {
        public string Id = "";
        public string Name = "";
        public string Tee = "";
        public string Pin = "";
    }

    public string FilePath = "";
    public string Name = "";
    public string DocumentId = "";
    public int Version;
    public int CanvasWidth;
    public int CanvasHeight;
    public int GridSize = 20;
    public bool HasTerrain;
    public bool HasBackgroundPhoto;
    public string ActiveLayout = "";
    /// <summary>The document's items, kept so tee/basket positions can be read back for distances.</summary>
    public List<JsonElement> Items = new();
    public List<Hole> Holes = new();
    public List<Layout> Layouts = new();
    public int TreeCount;
    public int StructureCount;
    public int AmenityCount;
    public int MandoCount;
    public int ObAreaCount;
    public int ObLineCount;
    public int WaterOutlineCount;
    public List<string> TeeLevelsPresent = new();
    public List<string> PinLabelsPresent = new();
    public List<string> Problems = new();
    /// <summary>
    /// The generated game course file (schemaVersion, baseCourse, holes) rather than a Studio source.
    /// It shares the course's file stem with its .dgcourse.json, so picking it must say what it is.
    /// </summary>
    public bool IsInstalledCourseJson;
    public int SchemaVersion;
    public string CourseJsonId = "";
    /// <summary>Set when ResolveRebuildDocument substitutes the recorded source for a picked course file.</summary>
    public string FallbackPickedPath = "";

    public bool IsStudioDocument => Version == 1 && Holes.Count > 0;

    /// <summary>The plain line step 2 prints before anything is written.</summary>
    public string ProbeLine
    {
        get
        {
            if (!IsStudioDocument)
                return "This is not a GlideLine Studio course document." +
                    (IsInstalledCourseJson
                        ? " It is the installed course file, not the .dgcourse.json it was built from."
                        : " Use Install map file for a course ZIP.") +
                    (Problems.Count > 0 ? " " + Problems[0] : "");
            var parts = new List<string>
            {
                string.IsNullOrEmpty(Name) ? "(no name in the document)" : Name,
                Holes.Count + (Holes.Count == 1 ? " hole" : " holes"),
                "tee pads " + (TeeLevelsPresent.Count == 0 ? "none" : string.Join("/", TeeLevelsPresent)),
                "pins " + (PinLabelsPresent.Count == 0 ? "none" : string.Join("/", PinLabelsPresent)),
                Layouts.Count + (Layouts.Count == 1 ? " layout" : " layouts") +
                    (string.IsNullOrEmpty(ActiveLayout) ? "" : " (" + LayoutName(ActiveLayout) + " is the default)"),
            };
            if (TreeCount > 0) parts.Add(TreeCount + " trees");
            if (WaterOutlineCount > 0) parts.Add(WaterOutlineCount + (WaterOutlineCount == 1 ? " water outline" : " water outlines"));
            if (ObAreaCount + ObLineCount > 0) parts.Add(ObAreaCount + ObLineCount + " out-of-bounds");
            if (HasBackgroundPhoto) parts.Add("site photo present");
            if (HasTerrain) parts.Add("terrain grid " + GridSize);
            return string.Join(", ", parts);
        }
    }

    public string LayoutName(string id) => Layouts.FirstOrDefault(layout => layout.Id == id)?.Name ?? id;

    public Hole HoleByNumber(int number) => Holes.FirstOrDefault(hole => hole.Number == number);

    public static StudioDocument Read(string path)
    {
        var document = new StudioDocument { FilePath = Path.GetFullPath(path) };
        JsonElement root;
        try
        {
            using var parsed = JsonDocument.Parse(File.ReadAllText(path));
            root = parsed.RootElement.Clone();
        }
        catch (Exception exception)
        {
            document.Problems.Add("Could not read '" + Path.GetFileName(path) + "' as JSON: " + exception.Message);
            return document;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            document.Problems.Add("The file is not a course document object.");
            return document;
        }

        document.Version = ReadInt(root, "version");
        if (root.TryGetProperty("schemaVersion", out var schema) && schema.TryGetInt32(out var schemaVersion)
            && root.TryGetProperty("holes", out var holeArray) && holeArray.ValueKind == JsonValueKind.Array
            && root.TryGetProperty("baseCourse", out var baseCourse) && baseCourse.ValueKind == JsonValueKind.String)
        {
            document.IsInstalledCourseJson = true;
            document.SchemaVersion = schemaVersion;
            document.CourseJsonId = LibraryState.ReadString(root, "id");
        }
        if (document.Version != 1)
        {
            document.Problems.Add(document.IsInstalledCourseJson
                ? "This is an installed course file (schemaVersion " + document.SchemaVersion + "), not a GlideLine Studio course document. A rebuild needs the .dgcourse.json it was built from."
                : "GlideLine course document version must be 1; found " + document.Version + ".");
            return document;
        }

        document.Name = LibraryState.ReadString(root, "name");
        document.DocumentId = LibraryState.ReadString(root, "id");
        document.ActiveLayout = LibraryState.ReadString(root, "activeLayout");
        if (root.TryGetProperty("canvas", out var canvas))
        {
            document.CanvasWidth = ReadInt(canvas, "width");
            document.CanvasHeight = ReadInt(canvas, "height");
        }
        document.GridSize = ReadInt(root, "gridSize") is > 0 ? ReadInt(root, "gridSize") : 20;
        document.HasTerrain = root.TryGetProperty("terrainHeights", out var terrain) && terrain.ValueKind == JsonValueKind.Object &&
            terrain.EnumerateObject().Any();
        document.HasBackgroundPhoto = root.TryGetProperty("background", out var background) &&
            background.ValueKind == JsonValueKind.String && background.GetString().StartsWith("data:image");

        if (root.TryGetProperty("layouts", out var layouts))
        {
            foreach (var layout in layouts.EnumerateArray())
            {
                document.Layouts.Add(new Layout
                {
                    Id = LibraryState.ReadString(layout, "id"),
                    Name = LibraryState.ReadString(layout, "name"),
                    Tee = (LibraryState.ReadString(layout, "tee") ?? "").ToLowerInvariant(),
                    Pin = (LibraryState.ReadString(layout, "pin") ?? "").ToLowerInvariant(),
                });
            }
        }
        if (string.IsNullOrEmpty(document.ActiveLayout) && document.Layouts.Count > 0)
            document.ActiveLayout = document.Layouts[0].Id;

        var items = new List<JsonElement>();
        if (root.TryGetProperty("items", out var itemList) && itemList.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in itemList.EnumerateArray()) items.Add(item);
        }
        document.Items = items;
        foreach (var item in items)
        {
            var type = LibraryState.ReadString(item, "type");
            switch (type)
            {
                case "tree": document.TreeCount++; break;
                case "structure": document.StructureCount++; break;
                case "amenity": document.AmenityCount++; break;
                case "mando": document.MandoCount++; break;
                case "area":
                    if (IsOb(item)) document.ObAreaCount++;
                    if (IsWater(item)) document.WaterOutlineCount++;
                    break;
                case "line":
                    if (IsOb(item)) document.ObLineCount++;
                    break;
            }
        }

        var assigned = new HashSet<int>();
        var rawHoles = new List<JsonElement>();
        if (root.TryGetProperty("holes", out var holeList) && holeList.ValueKind == JsonValueKind.Array)
        {
            foreach (var hole in holeList.EnumerateArray()) rawHoles.Add(hole);
        }
        foreach (var hole in rawHoles)
        {
            var number = ReadInt(hole, "number");
            if (number > 0) assigned.Add(number);
        }
        var nextFree = 1;
        var ordered = new List<(JsonElement Hole, int Number)>();
        foreach (var hole in rawHoles)
        {
            var number = ReadInt(hole, "number");
            if (number <= 0)
            {
                while (assigned.Contains(nextFree)) nextFree++;
                number = nextFree;
                assigned.Add(number);
            }
            ordered.Add((hole, number));
        }
        ordered = ordered.OrderBy(entry => entry.Number).ToList();

        foreach (var entry in ordered)
        {
            var hole = new Hole
            {
                Id = LibraryState.ReadString(entry.Hole, "id"),
                Number = entry.Number,
                FairwayWidthFeet = ReadDouble(entry.Hole, "fairwayWidth"),
                DocumentPar = ReadNullableInt(entry.Hole, "par"),
                Foliage = (LibraryState.ReadString(entry.Hole, "foliage") ?? "").ToLowerInvariant(),
            };
            foreach (var item in items.Where(item => LibraryState.ReadString(item, "type") == "tee" && LibraryState.ReadString(item, "holeId") == hole.Id))
            {
                var level = (LibraryState.ReadString(item, "level") ?? "").ToLowerInvariant();
                if (!string.IsNullOrEmpty(level) && !hole.TeeLevels.Contains(level)) hole.TeeLevels.Add(level);
            }
            foreach (var item in items.Where(item => LibraryState.ReadString(item, "type") == "basket" && BasketBelongsTo(item, hole.Id)))
            {
                var pin = (LibraryState.ReadString(item, "position") ?? "").ToLowerInvariant();
                if (!string.IsNullOrEmpty(pin) && !hole.Pins.Contains(pin)) hole.Pins.Add(pin);
            }
            var layout = document.Layouts.FirstOrDefault(candidate => candidate.Id == document.ActiveLayout);
            var teeLevel = layout?.Tee ?? (hole.TeeLevels.Count > 0 ? hole.TeeLevels[0] : "blue");
            var pinWord = layout?.Pin ?? (hole.Pins.Count > 0 ? hole.Pins[0] : "a");
            hole.DistanceFeet = HoleDistance(document, hole.Id, teeLevel, pinWord);
            document.Holes.Add(hole);
        }

        document.TeeLevelsPresent = document.Holes.SelectMany(hole => hole.TeeLevels).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(level => OrderIn(HolePlan.TeeLevels, level)).ToList();
        document.PinLabelsPresent = document.Holes.SelectMany(hole => hole.Pins).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(pin => OrderIn(HolePlan.PinPositions, pin)).ToList();

        if (document.Holes.Count == 0) document.Problems.Add("The document carries no holes.");
        if (document.Holes.Count > HolePlan.MaxHoles)
            document.Problems.Add("The document carries " + document.Holes.Count + " holes; a course holds at most " + HolePlan.MaxHoles + ".");
        return document;
    }

    /// <summary>
    /// The document a rebuild should use for a picked file. A picked .dgcourse.json is used as picked.
    /// A picked installed course file for the same course is the output of a previous rebuild, not its
    /// source, so the recorded source document is substituted when it reads as a Studio document; the
    /// returned document then names the picked file in FallbackPickedPath so the window can say why.
    /// Anything else is returned refused, with its problems intact.
    /// </summary>
    /// <summary>True only when the path exists and reads as a Studio document, so a picker can
    /// pre-select it without pre-selecting a generated course file that shares the course's name.</summary>
    public static bool IsStudioDocumentFile(string path) => !string.IsNullOrEmpty(path) && File.Exists(path) && Read(path).IsStudioDocument;

    public static StudioDocument ResolveRebuildDocument(string pickedPath, string recordedPath, string expectedCourseId)
    {
        var picked = Read(pickedPath);
        if (picked.IsStudioDocument || !picked.IsInstalledCourseJson || string.IsNullOrEmpty(recordedPath) || !File.Exists(recordedPath))
            return picked;
        if (!string.IsNullOrEmpty(expectedCourseId) && !string.Equals(picked.CourseJsonId, expectedCourseId, StringComparison.OrdinalIgnoreCase))
            return picked;
        var recorded = Read(recordedPath);
        if (!recorded.IsStudioDocument) return picked;
        recorded.FallbackPickedPath = Path.GetFullPath(pickedPath);
        return recorded;
    }

    static int OrderIn(string[] order, string value)
    {
        var index = Array.IndexOf(order, value.ToLowerInvariant());
        return index < 0 ? order.Length : index;
    }

    static bool BasketBelongsTo(JsonElement item, string holeId)
    {
        if (string.Equals(LibraryState.ReadString(item, "holeId"), holeId, StringComparison.OrdinalIgnoreCase)) return true;
        if (!item.TryGetProperty("alsoHoles", out var also)) return false;
        if (also.ValueKind != JsonValueKind.Array) return false;
        foreach (var other in also.EnumerateArray())
        {
            if (other.ValueKind == JsonValueKind.String && string.Equals(other.GetString(), holeId, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// An out-of-bounds item: an area flagged ob, or a line drawn as an ob / ob-way line - the same
    /// kinds ConvertGlideLineCourse.ps1 turns into the game's OB zones.
    /// </summary>
    static bool IsOb(JsonElement item) =>
        (item.TryGetProperty("ob", out var ob) && ob.ValueKind == JsonValueKind.True)
        || LibraryState.ReadString(item, "kind") is "ob" or "ob-way";

    static bool IsWater(JsonElement item) =>
        LibraryState.ReadString(item, "kind") is "water" or "stream";

    /// <summary>Straight tee-to-basket distance in feet, using the tee of the level the layout plays.</summary>
    static double HoleDistance(StudioDocument document, string holeId, string teeLevel, string pin)
    {
        var tee = FindPoint(document, "tee", holeId, teeLevel, "level");
        var basket = FindPoint(document, "basket", holeId, pin, "position");
        if (tee == null || basket == null) return 0;
        var dx = tee.Value.x - basket.Value.x;
        var dy = tee.Value.y - basket.Value.y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    struct PointValue
    {
        public double x;
        public double y;
    }

    static PointValue? FindPoint(StudioDocument document, string type, string holeId, string level, string fieldName)
    {
        var order = type == "tee" ? HolePlan.TeeLevels : HolePlan.PinPositions;
        var wanted = Array.IndexOf(order, (level ?? "").ToLowerInvariant());
        PointValue? nearest = null;
        var nearestDistance = double.MaxValue;
        foreach (var item in document.Items)
        {
            if (LibraryState.ReadString(item, "type") != type) continue;
            if (type == "basket") { if (!BasketBelongsTo(item, holeId)) continue; }
            else if (!string.Equals(LibraryState.ReadString(item, "holeId"), holeId, StringComparison.OrdinalIgnoreCase)) continue;
            var word = (LibraryState.ReadString(item, fieldName) ?? "").ToLowerInvariant();
            var value = new PointValue { x = ReadDouble(item, "x"), y = ReadDouble(item, "y") };
            if (!string.IsNullOrEmpty(level) && word == level.ToLowerInvariant()) return value;
            var index = Array.IndexOf(order, word);
            if (index < 0 || wanted < 0) continue;
            var distance = Math.Abs(index - wanted);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = value;
            }
        }
        return nearest;
    }

    /// <summary>A whole number from a document field, rounded the way the converters round what they read.</summary>
    static int TryInt(JsonElement element, string name) => ReadNullableInt(element, name) ?? 0;

    /// <summary>A whole number, or nothing when the document does not carry the field at all.</summary>
    static int? ReadNullableInt(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value)) return null;
        if (value.TryGetInt32(out var number)) return number;
        return value.TryGetDouble(out var asDouble) ? (int)Math.Round(asDouble) : null;
    }

    static int ReadInt(JsonElement element, string name) => TryInt(element, name);

    static double ReadDouble(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetDouble(out var number) ? number : 0;
}
