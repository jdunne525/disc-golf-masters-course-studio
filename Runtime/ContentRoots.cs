using System;
using System.IO;
using BepInEx;

namespace DgmCustomCourses
{
    /// <summary>
    /// The folder player content lives in: the course JSON and card images under Courses\ and the
    /// imported map bundles under Maps\. By default that is the plugin folder beside the dll, which
    /// is where every install made before the library existed keeps its content. A player, or the
    /// setup program, can instead put content in a library folder outside the game and mod folders
    /// and name it in a course-library.txt pointer file beside the dll: one line holding an absolute
    /// path. With the pointer present and readable the library is the single source of truth and the
    /// plugin folder holds program files only; with the pointer absent, empty, or unreadable every
    /// root falls back to the plugin folder, so nothing about an older install changes. The pointer
    /// is read once, when the plugin loads; moving it is a game restart.
    /// </summary>
    internal static class ContentRoots
    {
        internal const string PointerFileName = "course-library.txt";

        /// <summary>The plugin's own folder: program files, the pointer file, and the fallback content root.</summary>
        internal static readonly string PluginFolder;

        /// <summary>The content root: the library folder when the pointer names one, else the plugin folder.</summary>
        internal static readonly string LibraryFolder;

        /// <summary>True when the content root comes from the pointer file rather than the plugin folder.</summary>
        internal static readonly bool UsesLibraryPointer;

        // The generated course JSONs live in Data\; cards, source documents and bundles live in Maps\.
        // An install that still holds its JSONs in the old Courses\ folder is read from there until
        // the next install moves them, so nothing breaks on first upgrade.
        internal static string DataFolder => Directory.Exists(Path.Combine(LibraryFolder, "Data"))
            ? Path.Combine(LibraryFolder, "Data") : Path.Combine(LibraryFolder, "Courses");
        internal static string MapsFolder => Path.Combine(LibraryFolder, "Maps");

        static ContentRoots()
        {
            PluginFolder = Path.GetFullPath(Path.Combine(Paths.PluginPath, "CustomCourseLoader"));
            var pointer = Path.Combine(PluginFolder, PointerFileName);
            string line = null;
            if (File.Exists(pointer))
            {
                try
                {
                    line = (File.ReadAllText(pointer) ?? "").Split('\n')[0].Trim();
                }
                catch (Exception ex)
                {
                    Plugin.LogSource?.LogWarning($"Course library pointer '{pointer}' could not be read ({ex.Message}); using the plugin folder for content.");
                }
            }

            if (!string.IsNullOrEmpty(line) && Path.IsPathRooted(line))
            {
                LibraryFolder = Path.GetFullPath(line);
                UsesLibraryPointer = true;
            }
            else
            {
                LibraryFolder = PluginFolder;
            }
        }
    }
}