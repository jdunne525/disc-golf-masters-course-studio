using System.Text.Json;
using System.Text.Json.Nodes;

namespace DgmCourseStudioManager;

/// <summary>
/// The import ledger: &lt;library&gt;/import-ledger.json, owned by this app. One record per install says
/// what the course came from - the Studio document, the pallet page, the holes, layouts, tee levels and
/// pin labels - so Re-import knows which document a course was built from, Update knows what is
/// installed, and attribution survives a re-import. It is app metadata, not a course JSON schema
/// change: docs/COURSE_FORMAT.md, the loader and the package format stay as they are.
/// </summary>
public sealed class ImportLedger
{
    public List<LedgerEntry> Entries = new();
    public string FilePath = "";

    public static ImportLedger Load(LibraryState state)
    {
        var ledger = new ImportLedger { FilePath = state.LedgerPath };
        if (string.IsNullOrEmpty(ledger.FilePath) || !File.Exists(ledger.FilePath)) return ledger;
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(ledger.FilePath));
            if (node is not JsonObject document) return ledger;
            if (document["records"] is not JsonArray records) return ledger;
            foreach (var item in records.OfType<JsonObject>())
            {
                ledger.Entries.Add(new LedgerEntry
                {
                    CourseId = Read(item, "courseId"),
                    Kind = Read(item, "kind"),
                    Action = Read(item, "action"),
                    StudioDocument = Read(item, "sourceDocument"),
                    StudioVersion = Read(item, "studioVersion"),
                    PackageVersion = Read(item, "packageVersion"),
                    AssetStoreVersion = Read(item, "assetStoreVersion"),
                    AssetPermissionReference = Read(item, "assetPermissionReference"),
                    PalletPage = Read(item, "palletPage"),
                    InstalledUtc = Read(item, "installedUtc"),
                    HoleCount = (int)Math.Round(item["holeCount"]?.GetValue<double>() ?? 0),
                    LayoutCount = (int)Math.Round(item["layoutCount"]?.GetValue<double>() ?? 0),
                    TeeLevels = Read(item, "teeLevels"),
                    PinLabels = Read(item, "pinLabels"),
                    BackupFolder = Read(item, "backupFolder"),
                    HolePlanPath = Read(item, "holePlanPath"),
                });
            }
        }
        catch
        {
            // A ledger that cannot be read leaves the courses listed and unbadged; the library itself
            // is the authority on what is installed, and Validate still answers for each course.
            ledger.Entries.Clear();
        }
        return ledger;
    }

    public void Save()
    {
        if (string.IsNullOrEmpty(FilePath)) return;
        var records = new JsonArray();
        foreach (var entry in Entries)
        {
            records.Add(new JsonObject
            {
                ["courseId"] = entry.CourseId,
                ["kind"] = entry.Kind,
                ["action"] = entry.Action,
                ["sourceDocument"] = entry.StudioDocument,
                ["studioVersion"] = entry.StudioVersion,
                ["packageVersion"] = entry.PackageVersion,
                ["assetStoreVersion"] = entry.AssetStoreVersion,
                ["assetPermissionReference"] = entry.AssetPermissionReference,
                ["palletPage"] = entry.PalletPage,
                ["installedUtc"] = entry.InstalledUtc,
                ["holeCount"] = entry.HoleCount,
                ["layoutCount"] = entry.LayoutCount,
                ["teeLevels"] = entry.TeeLevels,
                ["pinLabels"] = entry.PinLabels,
                ["backupFolder"] = entry.BackupFolder,
                ["holePlanPath"] = entry.HolePlanPath,
            });
        }
        var document = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["writtenBy"] = "Course Studio Manager",
            ["records"] = records,
        };
        File.WriteAllText(FilePath, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public LedgerEntry Find(string courseId) => Entries.FirstOrDefault(
        entry => string.Equals(entry.CourseId, courseId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Records for a document's file name, so an Update can find the course a document made.</summary>
    public List<LedgerEntry> FindByDocument(string fileName) => Entries.Where(
        entry => string.Equals(Path.GetFileName(entry.StudioDocument), fileName, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>
    /// The badge the courses list shows: GLIDELINE for a course that came from a Studio document or a
    /// map file built from one, BONELAB for a scene taken from a pallet. Anything else carries no badge,
    /// because this app did not install it.
    /// </summary>
    public static string BadgeFor(LibraryState state, string courseId)
    {
        var record = Find(state, courseId);
        if (record == null) return "";
        return record.Kind switch
        {
            "glideline-map-file" or "glideline-port" or "glideline-built" => "GLIDELINE",
            "bonelab-pallet" => "BONELAB",
            // A record written before the kind field still says which path installed the course.
            _ => record.Action switch
            {
                _ when record.Action.Contains("glideline", StringComparison.OrdinalIgnoreCase)
                    || record.Action.Contains("layout-only", StringComparison.OrdinalIgnoreCase)
                    || record.Action == "built map installed" => "GLIDELINE",
                _ when record.Action.Contains("bonelab", StringComparison.OrdinalIgnoreCase) => "BONELAB",
                _ => "",
            },
        };
    }

    /// <summary>One install: the newest record for that course replaces the older one.</summary>
    public static LedgerEntry Record(LibraryState state, LedgerEntry entry)
    {
        var ledger = Load(state);
        var existing = ledger.Find(entry.CourseId);
        if (existing != null) ledger.Entries.Remove(existing);
        if (string.IsNullOrEmpty(entry.InstalledUtc)) entry.InstalledUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        ledger.Entries.Add(entry);
        ledger.Save();
        return entry;
    }

    /// <summary>A removal takes its record out too; the ledger only says what is in the library.</summary>
    public static void Remove(LibraryState state, string courseId)
    {
        var ledger = Load(state);
        ledger.Entries.RemoveAll(entry => string.Equals(entry.CourseId, courseId, StringComparison.OrdinalIgnoreCase));
        ledger.Save();
    }

    public static LedgerEntry? Find(LibraryState state, string courseId) => Load(state).Find(courseId);

    static string Read(JsonObject item, string name) => item[name]?.GetValue<string>() ?? "";
}

/// <summary>One install, as the ledger stores it.</summary>
public sealed class LedgerEntry
{
    public string CourseId = "";

    /// <summary>
    /// How the course landed in the library: glideline-map-file, glideline-port, glideline-built,
    /// bonelab-pallet, zip or sample. This is what the courses row badges.
    /// </summary>
    public string Kind = "";

    public string Action = "";
    public string StudioDocument = "";
    public string StudioVersion = "";
    public string PackageVersion = "";

    /// <summary>The vendored Studio asset-store version the map was built against, when one is recorded.</summary>
    public string AssetStoreVersion = "";
    public string AssetPermissionReference = "";
    public string PalletPage = "";
    public string InstalledUtc = "";
    public int HoleCount;
    public int LayoutCount;
    public string TeeLevels = "";
    public string PinLabels = "";
    public string BackupFolder = "";
    /// <summary>Where the hole plan travels, when it travels with a built map bundle.</summary>
    public string HolePlanPath = "";

    public string Summary => $"{CourseId} - {Action}"
        + (HoleCount > 0 ? $", {HoleCount} holes" : "")
        + (LayoutCount > 0 ? $", {LayoutCount} layout(s)" : "")
        + (!string.IsNullOrEmpty(AssetPermissionReference) ? $", permission: {AssetPermissionReference}" : "");
}
