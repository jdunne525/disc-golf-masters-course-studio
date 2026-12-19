using Dgm;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DgmCustomCourses
{
    // An imported map's content - its renderers and, a moment later, its colliders - is instantiated
    // after the round scene loads, on the main thread. Placement that runs before the content exists
    // finds no ground at all and, skipping the course, leaves the base course's holes standing in the
    // imported scenery: tees and baskets at heights the map's own terrain was never built for. The
    // patch therefore defers the whole application instead of waiting inside it: a synchronous wait
    // would block the very main-thread callbacks that bring the content in. The frame loop that
    // already drives the loading screens re-asks once per second, side-effect-free, until the scene
    // has content and a grounded layout; a bounded number of looks, then the last-resort pass that
    // reports the old failure.
    internal static class ImportedPlacementRetry
    {
        private const int MaxAttempts = 120;
        private const float RetryIntervalSec = 1f;

        private static CourseManager _manager;
        private static PlayerBehaviour _player;
        private static int _startHoleIndex;
        private static CustomCourseRecord _custom;
        private static Scene _scene;
        private static float _nextAt;
        private static int _attempts;

        // True while a deferred placement is pending. The round-setup caller uses this to tell a
        // "content has not arrived yet" defer apart from a genuine failure: a defer has applied
        // nothing, so it must not roll the round back - the frame loop will apply once content lands.
        internal static bool IsPending => _custom != null;

        internal static void Defer(CourseManager manager, PlayerBehaviour player, int startHoleIndex, CustomCourseRecord custom, Scene scene, string reason)
        {
            _manager = manager;
            _player = player;
            _startHoleIndex = startHoleIndex;
            _custom = custom;
            _scene = scene;
            _attempts = 0;
            _nextAt = Time.unscaledTime + RetryIntervalSec;
            Plugin.LogSource.LogInfo($"Imported placement for '{custom?.Definition.Name}' deferred: {reason}; retrying from the frame loop until the map's content arrives.");
        }

        internal static void Tick()
        {
            if (_custom == null)
                return;

            if (Time.unscaledTime < _nextAt)
                return;

            _nextAt = Time.unscaledTime + RetryIntervalSec;
            _attempts++;

            var custom = _custom;
            if (_attempts >= MaxAttempts)
            {
                Plugin.LogSource.LogError($"Imported placement for '{custom.Definition.Name}' waited {MaxAttempts} s for the map's content and is giving up.");
                Clear();
                CourseScenePatcher.ApplyImportedMap(_manager, _player, _startHoleIndex, custom, _scene, finalPass: true);
                return;
            }

            if (!_scene.IsValid())
            {
                // The round is gone; nothing to place into.
                Clear();
                return;
            }

            if (CourseScenePatcher.ApplyImportedMap(_manager, _player, _startHoleIndex, custom, _scene))
            {
                Plugin.LogSource.LogInfo($"Deferred imported placement for '{custom.Definition.Name}' ran after the map's content arrived.");
                Clear();
            }
        }

        private static void Clear()
        {
            _manager = null;
            _player = null;
            _startHoleIndex = 0;
            _custom = null;
            _scene = default;
            _attempts = 0;
        }
    }
}