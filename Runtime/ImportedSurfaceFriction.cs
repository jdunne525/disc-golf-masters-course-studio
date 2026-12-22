using System.Collections.Generic;
using Dgm;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace DgmCustomCourses;

// The player-visible half of the friction fix: on an imported map the disc slides too far
// because no ground friction ever runs there. The game applies ground friction only through its
// disc ground solver (DiscGroundContact -> DiscGroundSolver), and that solver contacts the world
// through the mapper's native IGroundShape - which a mod cannot supply on this game's interop
// (generated interop types wrap native objects; a managed IGroundShape subclass is never callable
// from native code, and this build's generated TerrainData has no constructor or setters to stand
// a replacement Terrain up for the game's native TerrainGroundShape). The suspended base mappers
// are re-registered for the game's effects and audio (ImportedSurfaceSupport), so what is left to
// restore is the friction itself.
//
// This class applies the game's own Surface friction value per physics step while the disc is
// grounded on the map's own ground: a Coulomb deceleration a = mu * g opposing the horizontal
// velocity, with mu read from the game's Dgm.Surface asset for the surface type the map's Studio
// plan classifies at the contact point (grass 1.400, dirt 1.000, rock 1.000, ... - the game's own
// numbers, not new constants). It hooks the same proven seam the foliage interaction uses
// (DiscCollision.FixedUpdate fires every physics step on this IL2CPP build family) and dedupes to
// one application per disc per step. Every path is guarded: a failure leaves the pre-bridge
// PhysX-only behaviour exactly in place.
internal static class ImportedSurfaceFriction
{
    // The disc counts as grounded when the map's own ground lies within this gap below it.
    private const float GroundGapMeters = 0.55f;
    private const float RayStartAboveMeters = 0.25f;
    private const float MinSupportNormalY = 0.5f;
    // Below this horizontal speed the deceleration is a no-op anyway; skipping keeps resting
    // discs and the wind-up swing from burning cycles on raycasts.
    private const float MinApplySpeed = 0.1f;

    private static readonly Dictionary<int, float> LastStep = new();
    private static readonly HashSet<Dgm.Surface.SurfaceType> ReportedTypes = new();
    private static readonly HashSet<Dgm.Surface.SurfaceType> ReportedEffectTypes = new();
    private static readonly Il2CppStructArray<RaycastHit> RayBuffer = new(8);
    private static bool _reportedFailure;

    internal static void Reset()
    {
        LastStep.Clear();
        ReportedTypes.Clear();
        ReportedEffectTypes.Clear();
    }

    internal static void OnDiscPhysicsStep(DiscCollision disc)
    {
        if (!ImportedSurfaceSupport.Ready || disc == null)
            return;
        try
        {
            var id = disc.GetInstanceID();
            var fixedTime = Time.fixedTime;
            if (LastStep.TryGetValue(id, out var last) && last == fixedTime)
                return;
            LastStep[id] = fixedTime;
            if (LastStep.Count > 64)
            {
                foreach (var stale in LastStep.Keys.ToList())
                    LastStep.Remove(stale);
            }

            var body = disc.rb;
            if (body == null)
                return;
            var position = disc.transform.position;
            if (!float.IsFinite(position.x) || !float.IsFinite(position.y) || !float.IsFinite(position.z))
                return;
            var velocity = body.linearVelocity;
            var horizontal = new Vector3(velocity.x, 0f, velocity.z);
            var speed = horizontal.magnitude;
            if (!float.IsFinite(speed) || speed < MinApplySpeed)
                return;

            // Grounded means the map's own ground collider lies just below the disc with an
            // upward-facing surface - trees, fences, baskets and the hidden base terrain are not
            // ground for this (IsImportedGround only holds the "<course>Ground" colliders).
            var ray = new Ray(position + Vector3.up * RayStartAboveMeters, Vector3.down);
            var hits = Physics.RaycastNonAlloc(ray, RayBuffer, GroundGapMeters + RayStartAboveMeters, ~0, QueryTriggerInteraction.Ignore);
            var best = float.PositiveInfinity;
            var point = Vector3.zero;
            for (var i = 0; i < hits; i++)
            {
                var hit = RayBuffer[i];
                if (hit.collider == null || !ImportedSurfaceSupport.IsImportedGround(hit.collider))
                    continue;
                if (hit.normal.y < MinSupportNormalY || hit.distance < best)
                {
                    if (hit.normal.y >= MinSupportNormalY)
                    {
                        best = hit.distance;
                        point = hit.point;
                    }
                }
            }
            if (float.IsPositiveInfinity(best))
                return;

            var type = ImportedSurfaceSupport.Classify(point);
            if (type == null)
                return;
            var surface = ImportedSurfaceSupport.SurfaceFor(type.Value);
            if (surface == null)
                return;
            var mu = surface.friction;

            // The game's own ground effects: SpawnGroundEffect is the game's method (cooldown,
            // minimum impact velocity, Under -> texture mix -> effect prefab all its own), and on
            // an imported map the game itself never calls it because its ground solver never runs.
            // Handing it this step's contact gives the map its dust and grass kick without the
            // mod authoring any effect. The bridge answers the mapper to this caller through the
            // Under patch, and the texture-mix patch tells it the classified surface type.
            var effects = disc.discEffects;
            if (effects != null && mu > 0f)
            {
                var minImpact = 0f;
                try { minImpact = DiscEffectComponent.k_MinImpactVelocity; } catch { }
                if (speed >= minImpact)
                {
                    effects.SpawnGroundEffect(point, speed, velocity.normalized);
                    if (ReportedEffectTypes.Add(type.Value))
                        Plugin.LogSource.LogInfo($"Imported ground contact at ({point.x:F1},{point.y:F1},{point.z:F1}) asked the game's own SpawnGroundEffect for its {type} effect (impact {speed:F2} m/s, its minimum {minImpact:F2}).");
                }
            }

            if (mu <= 0f)
                return;

            var newSpeed = Mathf.Max(0f, speed - mu * Physics.gravity.magnitude * Time.fixedDeltaTime);
            var scale = newSpeed / speed;
            body.linearVelocity = new Vector3(horizontal.x * scale, velocity.y, horizontal.z * scale);

            if (ReportedTypes.Add(type.Value))
                Plugin.LogSource.LogInfo($"Imported ground friction is slowing the disc on {type} at ({point.x:F1},{point.y:F1},{point.z:F1}) with the game's own Surface friction {mu:F2} (a = mu*g = {mu * Physics.gravity.magnitude:F2} m/s^2 opposing the slide).");
        }
        catch (Exception ex)
        {
            if (!_reportedFailure)
            {
                _reportedFailure = true;
                Plugin.LogSource.LogWarning($"Imported ground friction could not run ({ex.GetType().Name}: {ex.Message}); the disc keeps its PhysX-only sliding.");
            }
        }
    }
}