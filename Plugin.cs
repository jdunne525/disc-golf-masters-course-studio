using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace DgmCustomCourses;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
[BepInProcess("Disc Golf Masters.exe")]
public sealed class Plugin : BasePlugin
{
    public const string PluginGuid = "local.dgm.customcourse.loader";
    public const string PluginName = "Disc Golf Masters Custom Course Loader";
    public const string PluginVersion = "0.5.118";

    internal static ManualLogSource LogSource { get; private set; }
    internal static CourseRegistry Registry { get; private set; }
    internal static CustomPersonalBests PersonalBests { get; private set; }

    public override void Load()
    {
        LogSource = Log;
        PersonalBests = new CustomPersonalBests(Path.Combine(Paths.ConfigPath, "CustomCourseLoader.personal-bests.json"), message => LogSource.LogWarning(message));
        Log.LogInfo("Initializing the custom course loader.");
        var courseFolder = ContentRoots.CoursesFolder;
        Log.LogInfo($"Course content root: {ContentRoots.LibraryFolder}{(ContentRoots.UsesLibraryPointer ? " (course-library.txt)" : " (plugin folder)")}.");
        Registry = new CourseRegistry(courseFolder, LogSource);
        Registry.LoadDefinitions();
        Log.LogInfo($"Parsed {Registry.Definitions.Count} custom course definition(s).");
        Registry.RegisterCoursesIntoSoloConfiguration();

        try
        {
            var loadingDriver = AddComponent<CourseLoadingDriver>();
            UnityEngine.Object.DontDestroyOnLoad(loadingDriver.gameObject);
            CourseLoadingDriver.Available = true;
        }
        catch (Exception ex)
        {
            Log.LogWarning($"Loading screen driver is unavailable; loading will continue synchronously: {ex.Message}");
        }

        // What this build answers, and what this plugin would patch on the game's own disc and throw
        // lifecycle, said before any patch is installed: a call to a member this build's interop does
        // not answer throws when the calling method is compiled, and a patch on one of the game's own
        // Unity messages then takes the game's body down with it.
        CompatibilityCheck.ReportAtLoad();

        // Apply patches type by type: the 2026-12-16 game update renamed or removed some of the
        // types we hook, and a single undefined target must not abort the whole plugin load.
        var harmony = new Harmony(PluginGuid);
        int applied = 0;
        int skipped = 0;
        foreach (var patchType in typeof(Plugin).Assembly.GetTypes())
        {
            if (patchType.GetCustomAttributes(typeof(HarmonyLib.HarmonyPatch), true).Length == 0) continue;
            try
            {
                harmony.PatchAll(patchType);
                applied++;
            }
            catch (Exception ex)
            {
                skipped++;
                Log.LogWarning($"Skipped patch {patchType.Name}: {ex.Message}");
            }
        }
        Log.LogInfo($"Installed custom course patches: {applied} applied, {skipped} skipped.");

        Log.LogInfo($"Loaded {Registry.Definitions.Count} custom course definition(s). Open the Offline course selector to play them.");
    }
}
