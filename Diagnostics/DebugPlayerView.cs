using System;
using System.IO;
using System.Text;
using Dgm;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.UI;

namespace DgmCustomCourses;

// Debug-only marker files, beside the loader dll, in the same folder as autostart.txt.
// A file that is absent leaves every feature off; a debug session writes the file, reads what
// the game did, and deletes the file again. Nothing here is player content and nothing here is
// shipped: the install and release scripts select files explicitly, so these never enter a package.
internal static class DebugMarkerPaths
{
    public static string MarkerPath(string fileName) => System.IO.Path.Combine(ContentRoots.PluginFolder, fileName);
}

// Debug-only readout of where the player stands and which way it faces.
//
// The marker is debug-view.txt beside the loader (see DebugTeleport for the move). While it exists,
// a small panel sits in the bottom-left corner of the screen with the player's scene coordinates and
// its direction angles, and the same numbers are written to the BepInEx log every couple of seconds,
// so a run driven from the log alone gets the truth without a screenshot. While the marker is absent
// no canvas is created and no line is written; a normal player never sees this.
//
// The numbers are the game's own transform numbers: what the overlay says is where the game actually
// put the body, not where the mod asked it to go. That is the point of the readout - a requested
// coordinate and the standing coordinate differ whenever the game's own grounding or lie walk moves
// the player afterwards.
internal static class DebugPlayerView
{
    internal const string ViewMarkerFileName = "debug-view.txt";

    private const float PollSeconds = 0.5f;
    private const float TextSeconds = 0.25f;
    private const float LogSeconds = 2f;
    private const float FeetPerMetre = 3.28084f;

    private static GameObject _root;
    private static Text _lines;
    private static bool _creationFailed;
    private static bool _debugOn;
    private static bool _showFeet;
    private static bool _quiet;
    private static float _nextPoll;
    private static float _nextText;
    private static float _nextLog;
    private static PlayerBehaviour _player;

    internal static bool DebugOn => _debugOn;
    internal static PlayerBehaviour Player => _player;

    public static void Tick()
    {
        PollMarkers();

        if (!_debugOn)
        {
            if (_root != null) _root.SetActive(false);
            return;
        }

        RefreshPlayer();
        try
        {
            // The move rides on this tick so the overlay and the teleport resolve the same player object.
            DebugTeleport.Tick(_player);
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Debug teleport tick failed: {ex.Message}");
        }

        EnsureCreated();
        if (_root == null) return;
        _root.SetActive(true);

        try
        {
            if (Time.unscaledTime >= _nextText)
            {
                _nextText = Time.unscaledTime + TextSeconds;
                if (_lines != null)
                {
                    var text = BuildText();
                    _lines.text = text;
                    FitPanel(text);
                }
            }
            if (!_quiet && Time.unscaledTime >= _nextLog)
            {
                _nextLog = Time.unscaledTime + LogSeconds;
                Plugin.LogSource?.LogInfo(SummaryLine());
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not read the player for the debug overlay: {ex.Message}");
        }
    }

    // The markers are re-read on a half-second beat: writing a file from outside the game takes
    // effect within a second, and stat calls on the plugin folder are cheap enough to poll.
    private static void PollMarkers()
    {
        if (Time.unscaledTime < _nextPoll) return;
        _nextPoll = Time.unscaledTime + PollSeconds;

        var viewPath = DebugMarkerPaths.MarkerPath(ViewMarkerFileName);
        var teleportPath = DebugMarkerPaths.MarkerPath(DebugTeleport.MarkerFileName);

        bool on;
        try
        {
            on = File.Exists(viewPath) || File.Exists(teleportPath);
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Debug markers could not be checked: {ex.Message}");
            on = false;
        }

        if (!on)
        {
            if (_debugOn) Plugin.LogSource?.LogInfo("Debug markers removed; the debug overlay is off.");
            _debugOn = false;
            _showFeet = false;
            _quiet = false;
            return;
        }

        if (!_debugOn)
        {
            Plugin.LogSource.LogInfo(
                $"Debug mode on: markers found beside the loader ({(File.Exists(viewPath) ? ViewMarkerFileName : "")}" +
                $"{(File.Exists(teleportPath) ? (File.Exists(viewPath) ? " + " : "") + DebugTeleport.MarkerFileName : "")}).");
            _debugOn = true;
        }

        // Optional keys in debug-view.txt: 'ft' also prints feet (course documents are written in
        // feet), 'quiet' stops the periodic log lines and leaves only the on-screen panel.
        try
        {
            if (File.Exists(viewPath))
            {
                var text = File.ReadAllText(viewPath);
                _showFeet = ContainsKey(text, "ft");
                _quiet = ContainsKey(text, "quiet");
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"debug-view.txt could not be read ({ex.Message}); showing metres only.");
        }
    }

    private static bool ContainsKey(string text, string key)
    {
        foreach (var rawLine in (text ?? "").Split('\n'))
        {
            var line = rawLine.Trim();
            var comment = line.IndexOf('#');
            if (comment >= 0) line = line.Substring(0, comment).Trim();
            if (string.Equals(line, key, StringComparison.OrdinalIgnoreCase)) return true;
            var space = line.IndexOf(' ');
            if (space > 0 && string.Equals(line.Substring(0, space), key, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // The player object is the game's own, found rather than held across rounds: this must answer on
    // a built-in course too, where no custom-course record owns the round.
    private static void RefreshPlayer()
    {
        if (_player != null) return;
        try
        {
            _player = UnityEngine.Object.FindObjectOfType<PlayerBehaviour>();
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not find the round's player for the debug overlay: {ex.Message}");
        }
    }

    internal static HoleSettings CurrentHole()
    {
        try
        {
            var round = RoundManager.currentRound;
            return round == null ? null : round.GetCurrentHole();
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not read the current hole for the debug overlay: {ex.Message}");
            return null;
        }
    }

    private static string BuildText()
    {
        var player = _player;
        if (player == null) return "DBG no player in this scene";

        var pos = player.transform.position;
        var angles = player.transform.eulerAngles;

        var sb = new StringBuilder();
        sb.Append($"pos {pos.x:F2}, {pos.y:F2}, {pos.z:F2} m");
        if (_showFeet)
            sb.Append($"   ft {pos.x * FeetPerMetre:F1}, {pos.y * FeetPerMetre:F1}, {pos.z * FeetPerMetre:F1}");

        sb.Append('\n');
        sb.Append($"yaw {angles.y:F1} pitch {angles.x:F1} roll {angles.z:F1}");

        var holder = UnityMember.CallValue<Transform>(player, "GetAimHolder");
        if (holder != null) sb.Append($"   aim {holder.eulerAngles.y:F1}");

        sb.Append('\n');
        var hole = CurrentHole();
        if (hole != null)
        {
            sb.Append($"hole {hole.HoleNr}");
            var basket = hole.ActiveBasket;
            if (basket != null)
                sb.Append($"  basket {Vector3.Distance(pos, basket.transform.position):F1} m");
        } else
        {
            sb.Append("no hole in this round");
        }

        if (DebugTeleport.Active)
        {
            sb.Append('\n');
            sb.Append(DebugTeleport.Describe());
        }
        return sb.ToString();
    }

    private static string SummaryLine()
    {
        var player = _player;
        if (player == null) return "debug-view: no player in this scene";

        var pos = player.transform.position;
        var angles = player.transform.eulerAngles;
        var holder = UnityMember.CallValue<Transform>(player, "GetAimHolder");
        var hole = CurrentHole();

        var sb = new StringBuilder();
        sb.Append($"debug-view: pos=({pos.x:F2},{pos.y:F2},{pos.z:F2}) yaw={angles.y:F1} pitch={angles.x:F1} roll={angles.z:F1}");
        if (holder != null) sb.Append($" aimYaw={holder.eulerAngles.y:F1}");
        if (hole != null)
        {
            sb.Append($" hole={hole.HoleNr}");
            var basket = hole.ActiveBasket;
            if (basket != null) sb.Append($" basketDist={Vector3.Distance(pos, basket.transform.position):F1}m");
        }
        sb.Append($" state={player.playerState}");
        if (DebugTeleport.Active) sb.Append($" tel={DebugTeleport.Describe()}");
        return sb.ToString();
    }

    private static RectTransform _panelRect;

    // The panel is sized to the line it has to hold: Unity's Text wraps inside the rect, and this
    // build's interop does not answer the overflow options that would stop it, so the rect is grown
    // to fit rather than letting a long line wrap onto a fifth row.
    private static void FitPanel(string text)
    {
        if (_panelRect == null || _lines == null) return;

        int longest = 0;
        int lineCount = 0;
        foreach (var line in (text ?? "").Split('\n'))
        {
            lineCount++;
            if (line.Length > longest) longest = line.Length;
        }

        var width = longest * _lines.fontSize * 0.6f + 16f;
        if (width < 220f) width = 220f;
        if (width > 480f) width = 480f;
        // Unity's Text wraps and truncates inside the rect, and this build's interop does not answer
        // the overflow options that would stop it, so the panel is sized for the rows it has to hold
        // (about 1.5 em a row) plus the 4 px insets.
        var height = lineCount * _lines.fontSize * 1.5f + 8f;
        if (height < 40f) height = 40f;
        if (height > 110f) height = 110f;

        _panelRect.sizeDelta = new Vector2(width, height);
    }

    private static void EnsureCreated()
    {
        if (_root != null || _creationFailed) return;
        try
        {
            _root = new GameObject("DGM_DebugPlayerView", new Il2CppSystem.Type[]
            {
                Il2CppType.Of<RectTransform>(), Il2CppType.Of<Canvas>(), Il2CppType.Of<CanvasScaler>()
            });
            UnityEngine.Object.DontDestroyOnLoad(_root);

            var canvas = _root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.overrideSorting = true;
            // Below the loading screen's own canvas, and with no GraphicRaycaster at all, so the
            // panel draws over the game's HUD but never takes a click or a navigation event.
            canvas.sortingOrder = 16000;

            var scaler = _root.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);

            var panel = new GameObject("Panel", new Il2CppSystem.Type[]
            {
                Il2CppType.Of<RectTransform>(), Il2CppType.Of<CanvasRenderer>(), Il2CppType.Of<Image>()
            });
            var panelRect = panel.GetComponent<RectTransform>();
            _panelRect = panelRect;
            panelRect.SetParent(_root.transform, false);
            panelRect.anchorMin = Vector2.zero;
            panelRect.anchorMax = Vector2.zero;
            panelRect.pivot = new Vector2(0f, 0f);
            panelRect.sizeDelta = new Vector2(360f, 70f);
            var background = panel.GetComponent<Image>();
            background.color = new Color(0.04f, 0.05f, 0.06f, 0.62f);
            background.raycastTarget = false;

            var textObject = new GameObject("Lines", new Il2CppSystem.Type[]
            {
                Il2CppType.Of<RectTransform>(), Il2CppType.Of<CanvasRenderer>(), Il2CppType.Of<Text>()
            });
            var textRect = textObject.GetComponent<RectTransform>();
            textRect.SetParent(panelRect, false);
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(8f, 4f);
            textRect.offsetMax = new Vector2(-8f, -4f);

            _lines = textObject.GetComponent<Text>();
            try { _lines.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); }
            catch { _lines.font = UnityFont.CreateDynamicFontFromOSFont("Consolas", 13); }
            if (_lines.font == null) _lines.font = UnityFont.CreateDynamicFontFromOSFont("Arial", 13);
            if (_lines.font == null)
            {
                Plugin.LogSource.LogWarning("No font is available for the debug overlay.");
                UnityEngine.Object.Destroy(_root);
                _root = null;
                _creationFailed = true;
                return;
            }
            _lines.fontSize = 12;
            _lines.lineSpacing = 1.2f;
            _lines.alignment = TextAnchor.UpperLeft;
            _lines.color = new Color(0.85f, 1f, 0.8f, 1f);
            _lines.raycastTarget = false;
            _lines.text = "DBG waiting for a player";

            _root.SetActive(false);
        }
        catch (Exception ex)
        {
            _creationFailed = true;
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _root = null;
            _lines = null;
            Plugin.LogSource.LogWarning($"Could not create the debug overlay: {ex.Message}");
        }
    }
}
