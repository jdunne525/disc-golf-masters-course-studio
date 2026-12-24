using System;
using System.Globalization;
using System.IO;
using Dgm;
using UnityEngine;

namespace DgmCustomCourses;

// Debug-only move to an exact scene coordinate, gated by debug-teleport.txt beside the loader.
//
// The file is written by whoever is debugging - a script, or an editor - and the loader applies it on
// its own frame tick, so no keyboard, menu or game UI has to be reached. Its contents:
//
//   12.5 0.8 -30.0            scene metres (x, y, z); an optional 4th token is the facing yaw
//   pos 12.5 0.8 -30.0        the same, spelled
//   yaw 90                    facing in degrees, 0 facing +Z, 90 facing +X
//   target basket | tee       stand at the current hole's basket or tee pad instead
//   hold                      re-assert the coordinate every frame
//   # ...                     comments and blank lines are ignored
//
// The move goes through the game's own TeleportPlayer when this build answers it, because that is the
// door the game itself uses to place the body: it carries whatever bookkeeping the body owns. When the
// door is absent, or when it did not actually land the body on the coordinate, a plain transform write
// follows - the same write the loader already uses to place a player on a tee. Facing goes through the
// game's aim-holder rotation, because a bare transform rotation is trampled by the game's own facing
// authority (see ImportedSpawnAim).
//
// Every move is logged with both numbers: what was asked for and where the game now stands. A move is
// refused while the game is mid-flight, mid-runup or mid-walk-to-a-lie; those are the moments where
// moving the body would fight the throw. The marker is deleted when the debugging session ends.
internal static class DebugTeleport
{
    internal const string MarkerFileName = "debug-teleport.txt";

    private const float PollSeconds = 0.25f;
    private const float RefusalLogSeconds = 5f;
    private const float ApplyLogSeconds = 2f;
    private const float SettleTolerance = 0.1f;

    private sealed class Request
    {
        public bool HasPosition;
        public Vector3 Position;
        public string Target = "pos";   // "pos", "basket", "tee"
        public bool HasYaw;
        public float YawDeg;
        public bool Hold;
    }

    private static Request _request;
    private static DateTime _stamp = DateTime.MinValue;
    private static DateTime _appliedStamp = DateTime.MinValue;
    private static int _appliedPlayerId = -1;
    private static float _nextPoll;
    private static float _nextRefusalLog;
    private static float _nextApplyLog;
    private static bool _applyLogged;
    private static bool _holdFightLogged;
    private static Vector3 _lastRequested;
    private static bool _verifyPending;
    private static float _nextVerify;
    private static string _describe = "";

    internal static bool Active => _request != null;
    internal static string Describe() => _describe;

    public static void Tick(PlayerBehaviour player)
    {
        Poll();

        var request = _request;
        if (request == null) return;
        if (player == null) return;

        if (!IsSafeToMove(player))
        {
            if (Time.unscaledTime >= _nextRefusalLog)
            {
                _nextRefusalLog = Time.unscaledTime + RefusalLogSeconds;
                Plugin.LogSource?.LogInfo(
                    $"debug-teleport: waiting for the throw to settle (player state {player.playerState}); " +
                    "the move is not applied yet.");
            }
            return;
        }

        if (!request.Hold && _appliedStamp == _stamp && _appliedPlayerId == player.GetInstanceID())
        {
            // A move was applied; the game may still place the body somewhere of its own. Say so
            // half a second later, because the requested coordinate is not the standing coordinate.
            if (_verifyPending && Time.unscaledTime >= _nextVerify)
            {
                _verifyPending = false;
                var settled = player.transform.position;
                if (Vector3.Distance(settled, _lastRequested) > SettleTolerance)
                    Plugin.LogSource?.LogInfo(
                        $"debug-teleport: the game put the player at ({settled.x:F2},{settled.y:F2},{settled.z:F2}) " +
                        $"instead of ({_lastRequested.x:F2},{_lastRequested.y:F2},{_lastRequested.z:F2}); " +
                        "write the marker again, or add 'hold', to stand where you asked.");
            }
            return;
        }

        if (!Apply(player, request)) return;
        _appliedStamp = _stamp;
        _appliedPlayerId = player.GetInstanceID();
    }

    private static void Poll()
    {
        if (Time.unscaledTime < _nextPoll) return;
        _nextPoll = Time.unscaledTime + PollSeconds;

        var path = DebugMarkerPaths.MarkerPath(MarkerFileName);
        DateTime stamp;
        try
        {
            if (!File.Exists(path))
            {
                if (_request != null) Plugin.LogSource?.LogInfo("debug-teleport.txt removed; no further move.");
                _request = null;
                _stamp = DateTime.MinValue;
                _appliedStamp = DateTime.MinValue;
                _verifyPending = false;
                _describe = "";
                return;
            }
            stamp = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"debug-teleport.txt could not be checked ({ex.Message}); no move.");
            return;
        }

        if (_request != null && stamp == _stamp) return;

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            // A half-written file is retried on the next beat rather than moving the player somewhere wrong.
            Plugin.LogSource?.LogWarning($"debug-teleport.txt could not be read ({ex.Message}); keeping the previous move.");
            return;
        }

        var parsed = Parse(text);
        if (parsed == null)
        {
            Plugin.LogSource?.LogWarning(
                $"debug-teleport.txt has no usable coordinate; expected '<x y z [yaw]>', 'pos x y z', " +
                "'target basket' or 'target tee'. No move.");
            _request = null;
            _stamp = stamp;
            _describe = "";
            return;
        }

        _request = parsed;
        _stamp = stamp;
        _appliedStamp = DateTime.MinValue;
        _appliedPlayerId = -1;
        _applyLogged = false;
        _holdFightLogged = false;
        _verifyPending = false;
        _describe = DescribeRequest(parsed);
        Plugin.LogSource.LogInfo($"debug-teleport.txt: {_describe}");
    }

    private static Request Parse(string text)
    {
        var request = new Request();

        foreach (var rawLine in (text ?? "").Split('\n'))
        {
            var line = rawLine.Trim();
            var comment = line.IndexOf('#');
            if (comment >= 0) line = line.Substring(0, comment).Trim();
            if (line.Length == 0) continue;

            var tokens = line.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var head = tokens[0].ToLowerInvariant();

            switch (head)
            {
                case "pos":
                    if (TryVector(tokens, 1, out var spelled))
                    {
                        request.HasPosition = true;
                        request.Position = spelled;
                        request.Target = "pos";
                    }
                    break;

                case "target":
                    if (tokens.Length >= 2)
                    {
                        var name = tokens[1].ToLowerInvariant();
                        request.Target = name == "basket" || name == "tee" ? name : "pos";
                    }
                    break;

                case "basket":
                    request.Target = "basket";
                    break;

                case "tee":
                    request.Target = "tee";
                    break;

                case "yaw":
                    if (tokens.Length >= 2 && TryFloat(tokens[1], out var yaw))
                    {
                        request.HasYaw = true;
                        request.YawDeg = yaw;
                    }
                    break;

                case "hold":
                    request.Hold = true;
                    break;

                case "nohold":
                    request.Hold = false;
                    break;

                default:
                    // The bare form: 'x y z' and an optional facing yaw after it.
                    if (TryVector(tokens, 0, out var bare))
                    {
                        request.HasPosition = true;
                        request.Position = bare;
                        request.Target = "pos";
                        if (tokens.Length >= 4 && TryFloat(tokens[3], out var bareYaw))
                        {
                            request.HasYaw = true;
                            request.YawDeg = bareYaw;
                        }
                    }
                    break;
            }
        }

        if (request.Target == "pos" && !request.HasPosition) return null;
        return request;
    }

    private static bool TryVector(string[] tokens, int start, out Vector3 value)
    {
        value = Vector3.zero;
        if (tokens.Length < start + 3) return false;
        if (!TryFloat(tokens[start], out var x)) return false;
        if (!TryFloat(tokens[start + 1], out var y)) return false;
        if (!TryFloat(tokens[start + 2], out var z)) return false;
        value = new Vector3(x, y, z);
        return true;
    }

    private static bool TryFloat(string token, out float value) =>
        float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
        float.TryParse(token, NumberStyles.Float, CultureInfo.CurrentCulture, out value);

    private static string DescribeRequest(Request request)
    {
        var where = request.Target switch
        {
            "basket" => "the current hole's basket",
            "tee" => "the current hole's tee pad",
            _ => $"({request.Position.x:F2},{request.Position.y:F2},{request.Position.z:F2}) m"
        };
        return $"move to {where}" +
               (request.HasYaw ? $" yaw {request.YawDeg:F1}" : "") +
               (request.Hold ? " (holding)" : "");
    }

    private static bool IsSafeToMove(PlayerBehaviour player)
    {
        try
        {
            if (UnityMember.CallValue<bool>(player, "IsPerformingMovingToLie")) return false;
            var state = player.playerState;
            return state != PlayerState.RunupOngoing && state != PlayerState.InFlight &&
                   state != PlayerState.HoleComplete && state != PlayerState.HoleCompleteSpectate &&
                   state != PlayerState.WatchingLocalReplay;
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"Could not check whether the player may move: {ex.Message}");
            return false;
        }
    }

    // Returns false when there was nothing to move to - the request is kept so it lands once the
    // round has a basket or a tee pad, rather than being spent on a failed attempt.
    private static bool Apply(PlayerBehaviour player, Request request)
    {
        var target = ResolveTarget(player, request);
        if (target == null) return false;
        var position = target.Value;

        var rotation = request.HasYaw ? Quaternion.Euler(0f, request.YawDeg, 0f) : player.transform.rotation;

        // The game's own door first; a move it made is a move its own bookkeeping agrees with.
        var usedGameDoor = UnityMember.Call(player, "TeleportPlayer", position);
        var afterDoor = player.transform.position;

        if (Vector3.Distance(afterDoor, position) > SettleTolerance)
            player.transform.SetPositionAndRotation(position, rotation);
        else if (request.HasYaw)
            player.transform.rotation = rotation;

        if (request.HasYaw)
        {
            // The aim holder is the game's facing authority, exactly as the imported spawn aim uses it.
            var forward = Quaternion.Euler(0f, request.YawDeg, 0f) * Vector3.forward;
            UnityMember.Call(player, "SetAimHolderRotation", forward);
            var holder = UnityMember.CallValue<Transform>(player, "GetAimHolder");
            if (holder != null) holder.rotation = rotation;
            player.transform.rotation = rotation;
        }

        var landed = player.transform.position;
        _lastRequested = position;
        _verifyPending = !request.Hold;
        _nextVerify = Time.unscaledTime + 0.5f;

        // A held move re-asserts every frame, so its line is written once for the request and again
        // only when the game has pulled the body off the coordinate - the fight is the news.
        var offCoordinate = Vector3.Distance(landed, position) > SettleTolerance;
        if (!_applyLogged || (offCoordinate && Time.unscaledTime >= _nextApplyLog))
        {
            _applyLogged = true;
            _nextApplyLog = Time.unscaledTime + ApplyLogSeconds;
            Plugin.LogSource.LogInfo(
                $"debug-teleport: asked for ({position.x:F2},{position.y:F2},{position.z:F2})" +
                (request.HasYaw ? $" yaw {request.YawDeg:F1}" : "") +
                $"; game now at ({landed.x:F2},{landed.y:F2},{landed.z:F2}) yaw {player.transform.eulerAngles.y:F1}" +
                $" via {(usedGameDoor ? "TeleportPlayer" : "a transform write")}{(request.Hold ? ", holding" : "")}.");
        }
        if (offCoordinate && request.Hold && !_holdFightLogged)
        {
            // Say once per held request that the game is moving the body away, so the session knows
            // to pick a coordinate on the ground rather than pinning against the game's own placement.
            _holdFightLogged = true;
            Plugin.LogSource?.LogWarning(
                $"debug-teleport: the game moved the player away from ({position.x:F2},{position.y:F2},{position.z:F2}); " +
                "the hold is re-asserting it every frame.");
        }
        return true;
    }

    private static Vector3? ResolveTarget(PlayerBehaviour player, Request request)
    {
        switch (request.Target)
        {
            case "basket":
            {
                var hole = DebugPlayerView.CurrentHole();
                var basket = hole == null ? null : hole.ActiveBasket;
                if (basket == null)
                {
                    LogRefusal("debug-teleport: 'target basket' has no basket in this round yet; no move.");
                    return null;
                }
                return basket.transform.position;
            }

            case "tee":
            {
                var pad = UnityMember.CallValue<TeePadBehaviour>(player, "GetTeepad");
                if (pad == null)
                {
                    LogRefusal("debug-teleport: 'target tee' found no tee pad for this player; no move.");
                    return null;
                }
                return pad.transform.position;
            }

            default:
                if (!request.HasPosition)
                {
                    LogRefusal("debug-teleport: no coordinate in the marker; no move.");
                    return null;
                }
                return request.Position;
        }
    }

    private static void LogRefusal(string message)
    {
        if (Time.unscaledTime < _nextRefusalLog) return;
        _nextRefusalLog = Time.unscaledTime + RefusalLogSeconds;
        Plugin.LogSource?.LogInfo(message);
    }
}
