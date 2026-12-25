using System;
using System.IO;

namespace DgmCustomCourses;

/// <summary>
/// Debug-only switches for an imported map's water surfaces, marker files beside the loader dll in the
/// same folder as autostart.txt (the same convention as debug-view.txt and debug-teleport.txt).
///
///   debug-no-water-render.txt  hides the water surface renderers for the course that loads while the
///     marker exists. A run then sees the ground with no sheet on it: anything still blue is the blue
///     water the ground albedo bake paints, and what disappears is the draped sheet.
///   debug-water-lit.txt        keeps the builder's own Lit water material instead of rebinding it to
///     the game's water shader graph. The mesh then draws as a flat blue plane at the sheet's level, so
///     a run can tell a sheet that is placed wrong from a sheet whose game-water material draws nothing.
///   debug-water-sheet.txt      writes a census of every imported water surface object: where its mesh
///     sits, whether it is active and enabled, its material/shader/queue/colour, and what the physics
///     surface under its centre is, so a "the water is not on screen" report can say whether the sheet
///     is buried under the drawn ground or drawing with a material that produces nothing. Its optional
///     `probe x z` lines (a bare `x z` reads the same) ask for one named spot instead of the whole
///     bounds: the ground under it and the height of every sheet reaching it, which is what a player
///     standing beside the river actually finds.
///
/// Both affect rendering only; water hazards, OB checks and disc water contact stay as they are, and
/// hidden renderers come back through the shared renderer snapshots when the course is cleaned up. A
/// normal player has neither marker, so nothing here changes what a round looks like.
/// </summary>
internal static class DebugWaterRenderDebug
{
    internal const string HideMarkerFileName = "debug-no-water-render.txt";
    internal const string KeepLitMarkerFileName = "debug-water-lit.txt";
    internal const string SheetMarkerFileName = "debug-water-sheet.txt";

    internal static bool IsEnabled(string fileName)
    {
        try
        {
            if (!File.Exists(DebugMarkerPaths.MarkerPath(fileName)))
                return false;
            Plugin.LogSource?.LogInfo($"Debug mode on: {fileName} found; this course's imported water rendering is changed for debugging (water hazards and OB stay).");
            return true;
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Debug: {fileName} could not be checked ({ex.Message}); water renders normally.");
            return false;
        }
    }
}
