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
        var courseFolder = Path.Combine(Paths.PluginPath, "CustomCourseLoader", "Courses");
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

        // The 2026-12-16 update broke injected mouse input and the TechDisc UI driver, so the menu
        // cannot be driven from outside. When autostart-probe.txt sits in the plugin folder, dump the
        // game's own solo-start surface from the loaded interop instead of guessing at it.
        if (File.Exists(Path.Combine(Paths.PluginPath, "CustomCourseLoader", "autostart-probe.txt")))
            ProbeSoloStartSurface();

        Log.LogInfo($"Loaded {Registry.Definitions.Count} custom course definition(s). Open the Offline course selector to play them.");
    }

    private static void ProbeSoloStartSurface()
    {
        string[] wanted = { "SoloRoundManager", "SoloModeViewController", "SoloConfiguration", "CourseManager", "RoundManager", "GameManager", "CourseSelectionViewController" };
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException partial)
            {
                types = partial.Types.Where(t => t != null).ToArray();
            }
            catch
            {
                continue;
            }

            foreach (var type in types)
            {
                if (Array.IndexOf(wanted, type.Name) < 0) continue;
                LogSource.LogInfo($"AUTOSTART {assembly.GetName().Name}::{type.FullName} static={type.IsAbstract && type.IsSealed}");
                MethodInfo[] methods;
                try
                {
                    methods = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                }
                catch (Exception ex)
                {
                    LogSource.LogWarning($"AUTOSTART cannot list methods of {type.FullName}: {ex.Message}");
                    continue;
                }

                foreach (var method in methods)
                {
                    if (method.IsPrivate) continue;
                    LogSource.LogInfo($"AUTOSTART M {method.Name}({string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name))}) static={method.IsStatic}");
                }
            }
        }
    }
}
