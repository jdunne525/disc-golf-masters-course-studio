using DgmCustomCourses;

static void Check(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
    Console.WriteLine("PASS " + message);
}

var gate = new CourseSelectionLoadGate();
gate.Begin(100, 10f);
Check(!gate.ReadyToPrepare(101), "waits for the loading screen to render before preparation");
Check(gate.ReadyToPrepare(102), "allows preparation after two frames");
Check(!gate.ObserveLayout(1200f, 800f), "growing layout does not release the screen");
Check(!gate.ObserveLayout(1200f, 1200f), "first stable layout pass waits");
Check(!gate.ObserveLayout(1200f, 1200f), "second stable layout pass waits");
Check(gate.ObserveLayout(1200f, 1200f), "third stable layout pass releases the screen");
gate.ResetLayout();
Check(!gate.ObserveLayout(float.NaN, 1200f), "invalid layout height cannot settle");
Check(!gate.ObserveLayout(30100f, 1200f), "unreasonable layout height cannot settle");
Check(!gate.TimedOut(17.9f), "selector does not time out early");
Check(gate.TimedOut(18f), "selector timeout releases an unavailable layout");
gate.End();
Check(!gate.TimedOut(100f) && !gate.ReadyToPrepare(1000), "ended loading remains inactive");

var defaultHole = System.Text.Json.JsonSerializer.Deserialize<HoleDefinition>("{}");
Check(!defaultHole.TeeEnabled && !defaultHole.CardEnabled && defaultHole.BasketEnabled, "tee and card default off while the basket remains visible");
var teeOnly = System.Text.Json.JsonSerializer.Deserialize<HoleDefinition>("{\"teeEnabled\":true,\"cardEnabled\":false}");
var cardOnly = System.Text.Json.JsonSerializer.Deserialize<HoleDefinition>("{\"teeEnabled\":false,\"cardEnabled\":true}");
Check(teeOnly.TeeEnabled && !teeOnly.CardEnabled, "tee can be enabled independently");
Check(!cardOnly.TeeEnabled && cardOnly.CardEnabled, "card can be enabled independently");

// ---- Course layouts: one course, several selectable tee variants ----
var layoutChecksDir = Path.Combine(Path.GetTempPath(), "dgm-layout-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(layoutChecksDir);
string WriteCourse(string name, string json)
{
    var path = Path.Combine(layoutChecksDir, name);
    File.WriteAllText(path, json);
    return path;
}

const string HoleJson = "{\"par\":3,\"lengthMeters\":70,\"mapTeePosition\":{\"x\":10,\"y\":1,\"z\":20},\"mapBasketPosition\":{\"x\":40,\"y\":1,\"z\":60}}";
string CourseJson(string layouts, int holes = 2) =>
    "{\"schemaVersion\":2,\"id\":\"layout-check\",\"name\":\"Layout Check\",\"baseCourse\":\"CanonPark\",\"mapScene\":{\"scenePath\":\"Assets/Scenes/X.unity\",\"bundlePath\":\"Maps/layout-check/scene.bundle\"},\"holes\":[" +
    string.Join(",", System.Linq.Enumerable.Repeat(HoleJson, holes)) + "],\"layouts\":" + layouts + "}";

try
{
    // No layouts: the single-layout behaviour every course had before is untouched.
    var plain = CourseDefinition.Read(WriteCourse("plain.json", CourseJson("null")));
    Check(!plain.HasMultipleLayouts && plain.DefaultLayout == null, "a course without layouts stays single-layout");
    Check(ReferenceEquals(plain.GetEffectiveHoles(""), plain.Holes), "the implicit layout plays the base holes");
    Check(plain.RuntimeLayoutId(null) == "custom_layout-check" && plain.RuntimeLayoutId("red") == "custom_layout-check__red", "runtime layout ids keep the plain course id for the default");

    // The Dellwood shape: a white default over 2 holes, a red variant overriding one tee.
    var multi = CourseDefinition.Read(WriteCourse("multi.json", CourseJson(
        "[{\"id\":\"white\",\"name\":\"White\",\"default\":true}," +
        "{\"id\":\"red\",\"name\":\"Red\",\"holes\":[{\"hole\":1,\"lengthMeters\":52,\"mapTeePosition\":{\"x\":5,\"y\":1,\"z\":8}}]}]")));
    Check(multi.HasMultipleLayouts && multi.DefaultLayout.Id == "white", "the marked layout is the default");
    var white = multi.GetEffectiveHoles("white");
    Check(white.Count == 2 && ReferenceEquals(white[0], multi.Holes[0]), "the default layout without overrides plays the base holes");
    var red = multi.GetEffectiveHoles("red");
    Check(red.Count == 2, "a layout keeps every hole of the course");
    Check(red[0].LengthMeters == 52 && Math.Abs(red[0].MapTeePosition.X - 5f) < 0.001f, "the override replaces its fields");
    Check(Math.Abs(red[0].MapTeePosition.Z - 8f) < 0.001f && Math.Abs(red[0].MapTeePosition.Y - 1f) < 0.001f, "the override position replaces whole");
    Check(ReferenceEquals(red[1], multi.Holes[1]), "holes the layout does not override fall back to the base (white) hole");
    Check(Math.Abs(red[0].MapBasketPosition.Z - 60f) < 0.001f, "the override keeps the base basket when it moves only the tee");
    Check(multi.Holes[0].LengthMeters == 70, "merging a variant never mutates the base holes");

    // A layout that names the pad and pin instead of moving positions: the editor's hole & tee table.
    var named = CourseDefinition.Read(WriteCourse("named.json", CourseJson(
        "[{\"id\":\"white\",\"name\":\"White\",\"default\":true}," +
        "{\"id\":\"red-b\",\"name\":\"Red B\",\"holes\":[{\"hole\":1,\"teeVariant\":\"Red\",\"pinVariant\":\"Black\"}," +
        "{\"hole\":2,\"teeVariant\":\"red\"}]}]")));
    var redB = named.GetEffectiveHoles("red-b");
    Check(redB[0].TeeVariant == "Red" && redB[0].PinVariant == "Black", "a layout plays the tee pad and pin basket it names");
    Check(redB[1].TeeVariant == "red" && redB[1].PinVariant == "Default", "a tee-only override keeps the base pin basket");
    Check(Math.Abs(redB[0].LengthMeters - 70f) < 0.001f, "naming variants leaves the hole's length alone");
    Check(named.Holes[0].TeeVariant == "Default" && named.Holes[0].PinVariant == "Default", "naming variants in a layout never changes the base holes");
    Check(named.GetEffectiveHoles("white")[0].TeeVariant == "Default", "the default layout plays the base tee and pin");

    Refuse("bad-tee.json", "[{\"id\":\"pink\",\"name\":\"Pink\",\"holes\":[{\"hole\":1,\"teeVariant\":\"Pink\"}]}]", "must name a DGM tee variant");
    Refuse("bad-pin.json", "[{\"id\":\"seven\",\"name\":\"Seven\",\"holes\":[{\"hole\":1,\"pinVariant\":\"Pin 7\"}]}]", "must name a DGM basket pin variant");

    // An explicit default wins over list order.
    var implicitDefault = CourseDefinition.Read(WriteCourse("implicit.json", CourseJson(
        "[{\"id\":\"red\",\"name\":\"Red\",\"holes\":[{\"hole\":2,\"lengthMeters\":44}]}," +
        "{\"id\":\"blue\",\"name\":\"Blue\",\"holes\":[{\"hole\":1,\"lengthMeters\":99}]}," +
        "{\"id\":\"white\",\"name\":\"White\",\"default\":true}]")));
    Check(implicitDefault.DefaultLayout.Id == "white", "an explicit default wins over list order");
    Check(implicitDefault.GetEffectiveHoles("red")[1].LengthMeters == 44 && implicitDefault.GetEffectiveHoles("blue")[0].LengthMeters == 99, "each variant resolves its own overrides");
    Check(implicitDefault.GetEffectiveHoles("white")[0].LengthMeters == 70, "a marked default with no overrides plays the base holes");

    void Refuse(string name, string layouts, string expected)
    {
        try
        {
            CourseDefinition.Read(WriteCourse(name, CourseJson(layouts)));
            throw new InvalidOperationException($"{expected} was accepted");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains(expected))
        {
            Check(true, ex.Message);
        }
    }

    Refuse("dup.json", "[{\"id\":\"red\",\"name\":\"Red\",\"holes\":[{\"hole\":1}]},{\"id\":\"red\",\"name\":\"Red 2\",\"holes\":[{\"hole\":2}]}]", "Duplicate course layout id");
    Refuse("range.json", "[{\"id\":\"red\",\"name\":\"Red\",\"holes\":[{\"hole\":3}]}]", "hole number between 1 and 2");
    Refuse("repeat.json", "[{\"id\":\"red\",\"name\":\"Red\",\"holes\":[{\"hole\":1},{\"hole\":1}]}]", "overrides hole 1 more than once");
    Refuse("empty.json", "[{\"id\":\"red\",\"name\":\"Red\",\"holes\":[{\"hole\":1}]},{\"id\":\"white\",\"name\":\"White\"}]", "must override at least one hole");
    Refuse("two-defaults.json", "[{\"id\":\"red\",\"name\":\"Red\",\"default\":true,\"holes\":[{\"hole\":1}]},{\"id\":\"white\",\"name\":\"White\",\"default\":true}]", "At most one layout may be marked default");
    Refuse("upper.json", "[{\"id\":\"Red\",\"name\":\"Red\",\"holes\":[{\"hole\":1}]}]", "lowercase slug");
    Refuse("par.json", "[{\"id\":\"red\",\"name\":\"Red\",\"holes\":[{\"hole\":1,\"par\":9}]}]", "par must be between 1 and 8");
    var autoLayoutCourse = CourseJson("[{\"id\":\"red\",\"name\":\"Red\",\"holes\":[{\"hole\":1}]}]")
        .Replace("\"mapScene\":", "\"autoLayout\":\"long\",\"mapScene\":")
        .Replace(",\"mapTeePosition\":{\"x\":10,\"y\":1,\"z\":20},\"mapBasketPosition\":{\"x\":40,\"y\":1,\"z\":60}}", "}");
    try
    {
        CourseDefinition.Read(WriteCourse("auto.json", autoLayoutCourse));
        throw new InvalidOperationException("autoLayout with layouts was accepted");
    }
    catch (InvalidDataException ex) when (ex.Message.Contains("autoLayout cannot be combined with layouts"))
    {
        Check(true, ex.Message);
    }

    Console.WriteLine("All course layout checks passed.");
}
finally
{
    try { Directory.Delete(layoutChecksDir, true); } catch { }
}
