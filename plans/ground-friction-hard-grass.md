# Plan: ground friction on imported maps — one hard-grass value, fixed sound and dust

Status: **PLAN ONLY. No code has been changed.** This plan is **fully ready for
implementation**: every constant is read live from the game, comes from a callable
game helper, or is a decompiled default (`docs/SOLVER-DECOMPILATION.md`). There is
no tuning and no open question. Phase 0 is verification only.

## Symptoms

1. Friction is very aggressive: a roller stops almost immediately; normal shots
   stop very quickly once they hit the ground.
2. Ground impact sounds metallic even on grass.
3. The visual effect looks like the disc digs into the ground and kicks up a lot
   of dirt.

## Decision taken (no question was asked)

- **One friction value for all imported ground, treated as hard grass.** No
  concrete-vs-grass (or dirt/rock/leaf) distinction in the friction model.
  Classification stays for *presentation* (effect prefab / audio bank) only.
- Fix at the import/runtime cause, not by hand-editing course bundles.
- Keep the `DiscGroundSolver` door shut: `DiscGroundContact` needs a native
  `IGroundShape` (`TerrainGroundShape` = bilinear `TerrainData.GetInterpolatedHeight`)
  that cannot be supplied from IL2CPP, and opening it put discs on the hidden
  base-terrain heightfield. All friction stays in the per-step replacement.

## Current state (verified)

`Runtime/ImportedSurfaceFriction.cs` `OnDiscPhysicsStep(DiscCollision)`, called from
the `DiscCollision.FixedUpdate` postfix (`ImportedSurfaceFrictionPatch`). Per physics
step while "grounded": raycast down from `position + 0.25 m`, length `0.55 + 0.25`,
only `*Ground` colliders with `hit.normal.y >= 0.5`; `Classify(point)` maps through
`surfaces-manifest.json`; deceleration is raw Coulomb `mu * g` on horizontal velocity
only, `mu` from the game's per-type `Surface.friction` (grass 1.400, dirt/rock 1.000,
leafs 1.320). `SpawnGroundEffect` fires every step while grounded and horizontal
speed ≥ `k_MinImpactVelocity`.

Defects, in order: no rolling-vs-sliding distinction; no slope term; applies within
a 0.55 m gap regardless of vertical velocity; no low-speed fade; grass grips harder
than dirt/rock; effect fires repeatedly along the slide; audio resolves to Metal
(see below). Grass `mu*g` = 13.73 m/s² (stops 15 m/s in 8.2 m).

## Audio — cause confirmed, fix exact

`AudioDiscComponent.OnDiscCollisionEnter` → `PlayCollisionSound` →
`TryResolveSurface(Collision, Vector3, out Surface)` (returns bool). If
`collision.contacts` is non-empty, it raycasts from the disc position along the
normalised `(contactPoint - position)` direction. **If the raycast hits, it returns
`GetSurfaceAsset(7)` — `SurfaceType.Metal` — unconditionally.** On imported maps
the raycast hits the ground `MeshCollider` (layer 0), so every ground contact
plays the Metal bank. On built-in courses `DiscGroundContact` ignores terrain
collisions (`BeginThrow` → `Physics.IgnoreCollision`), so the raycast misses and
the tag/`DetectCurrentSurface` path runs. `OnGroundImpact` uses
`CurrentGroundSurfaceType` (default Grass when unset) and never fires on imported
maps because its caller (`DiscGroundContact` landed events) never runs.

Fix (two guarded parts, both in `ImportedSurfaceBridgePatch`):

1. Harmony **postfix** on `TryResolveSurface`: signature
   `Postfix(AudioDiscComponent __instance, Collision __0, Vector3 __1, ref Surface __3, ref bool __result)`.
   Only when `__result` is true, `__3.surfaceType == SurfaceType.Metal`, and
   `__0.otherCollider` is an imported `*Ground` collider
   (`ImportedSurfaceSupport.IsImportedGround`), replace `__3` with
   `SurfaceTypeManager.GetSurfaceAsset(SurfaceType.Grass)` via a new
   `ImportedSurfaceSupport.GrassSurfaceAsset()` helper (uses the bridge's
   `_surfaceManager`). Tag-resolved Metal on real metal objects is untouched.
2. On the landing edge, call `audioDiscComponent.NotifyGroundContactBegin(point)`
   then `audioDiscComponent.OnGroundImpact(point, max(0, -velocity.y),
   disc.gameObject.GetEntityId())` — the exact built-in entry sequence.
   Guarded and episode-flagged so it fires once per landing.

## New model — impulse-space, zero unknowns

Replace `mu * g` with a replication of `StepInternal`'s per-contact math, using
raycast geometry instead of the heightfield. Run the full substep × iteration
loop from `DiscProfiles.For(disc.type)` — `substeps` and `iterations` are read
live (defaults 8 × 4), so the loop is parameter-free. Cache the profile per
`DiscMold.MouldType` in a `Dictionary<DiscMold.MouldType, DiscProfile>` in
`ImportedSurfaceFriction`.

### Per physics step

1. **Profile & inputs.** `profile = cache.GetOrAdd(disc.type)` via
   `DiscProfiles.For`. `moldModifier` = `disc.groundContact.state.moldModifier`
   if readable, else 1.0. `v`, `w`, `q`, `mass`, `inertiaTensor`,
   `inertiaTensorRotation`, `centreOfMass` from `body`. `h = Time.fixedDeltaTime`.
2. **Contact gate.** Raycast down from `position + Vector3.up * 0.25` with length
   `slop * 1.5f + 0.05f + h * |v| + slop * |w| + 0.25f` (the solver's early-out,
   `slop` from the profile). Only `*Ground` colliders with `hit.normal.y >= 0.5`
   count. No hit → airborne: clear the landing-episode flag, decay local
   `groundBlend` (below), return.
3. **Support point (two-pass).** From the first hit's normal, compute the
   disc-local normal `Quaternion.Inverse(q) * normal`, then
   `idx = profile.SupportRing(localNormal, out azimuth)`, support offset =
   `q * Vector3(profile.ringRadius[idx], profile.ringY[idx], 0)`. Raycast again
   from `position + supportOffset` (same length) for the authoritative
   `hit.point`/`hit.normal`. If the second raycast misses, fall back to the
   first hit.
4. **Pre-step.** If `profile.gyroscopic && firstContactPending`,
   `w = DiscGroundSolver.GyroscopicStep(q, body.inertiaTensorRotation,
   body.inertiaTensor, w, h)` (public static).
5. **Substep × iteration loop** (`substeps` × `iterations`, single contact):
   - `pointVel = v + Cross(w, r)`, `r = hit.point - centreOfMass`.
   - `vn = Dot(pointVel, normal)`.
   - Target: `vn < -profile.restitutionThreshold` (default 0.5) →
     `GroundContact.Restitution(grass.softness)`; `vn > 0` → `grass.rollingResistance`
     (0.300); else 0.
   - Effective mass: `effMass = invMass + Dot(InvInertiaWorld(q,
     tensorRotation, invInertia, Cross(r, normal)), Cross(r, normal))`.
   - Normal impulse: `impulseN = (target - vn) / effMass` (hard path only;
     `SoftGroundHertz` default 0.0 means the soft path never runs).
   - Tangent impulse: `tangentDir = Normalise(pointVel - vn * normal)` (skip if
     magnitude ≤ 1e-6); `impulseT = min(|slip|, Friction(grass.friction,
     tiltDegrees, moldModifier) * |impulseN|)` along `tangentDir`, where
     `tiltDegrees = Vector3.Angle(disc.transform.up, normal)`.
   - `v += (impulseN * normal + impulseT * tangentDir) * invMass`;
     `w += InvInertiaWorld(q, tensorRotation, invInertia,
     Cross(r, impulseN * normal + impulseT * tangentDir))`.
   - Advance orientation with `q = DiscGroundSolver.Rotate(q, w, h)` and
     re-probe the support-point raycast once per substep (recompute `hit`).
6. **Commit.** Set `body.linearVelocity = v` and `body.angularVelocity = w`
   directly (the proven approach — `AddForce`/`AddTorque` velocity-change mode
   would be equivalent but setting velocity is what the current code already does).
7. **Landing edge.** On the first grounded step of an episode (per-disc flag,
   reset when the raycast finds no ground or `velocity.y` is clearly positive):
   `firstContactPending = true` for that step only; fire `SpawnGroundEffect`
   once with `impactVelocity = max(0, -velocity.y)` and horizontal velocity
   direction; call the audio fix 2; set local `groundBlend` rise.
8. **groundBlend (local, exact rule).** Track per disc: on first contact
   `groundBlend = min(1, groundBlend + h / 0.03f)`; on airborne steps
   `groundBlend = max(0, groundBlend - h / 0.4f)` (the `UpdateGroundBlend`
   constants). When `groundBlend > 0`, apply `GroundResistance`'s formula
   inline: `scale = mass * |gravity| * grass.rollingResistance *
   rollingResistanceScale * 1.0 * 0.5 * groundBlend` (statics read live:
   `RollingResistanceScale` = 1.0, `RollingResistanceFadeSlip` = 1.0), spin-decay
   via `Cross(w, body-axis)` through `inertiaTensorRotation`, inverse-rotated by
   `q`, `w -= scale * h * normalisedCross` when `|w| > 1e-4`.
   `SettleBelowSpeed`/`SettleAboveSpeed` are 0.0 (never initialised) — if the
   live read confirms 0, skip settle logic entirely; the impulse model settles
   naturally.
9. **Grass values.** One `Surface` via `ImportedSurfaceSupport.SurfaceFor(Grass)`
   (friction 1.400 / softness 0.571 / rollingResistance 0.300). `Classify` stays
   for effect/audio presentation. `SupplySurfaceValues` returns the Grass
   asset's `friction`/`softness`/`rolling` for every classified type.

### State

`ImportedSurfaceFriction` gains a `Dictionary<int, LandingEpisode>` keyed by
`disc.GetInstanceID()` (flag, `groundBlend`, `firstContactPending`), cleared in
`Reset()` (already called from `ImportedSurfaceSupport.Reset()`). Keep `LastStep`
dedupe and the exception guard.

### PhysX

`Tools/UnitySceneBuild/ThunderHollowBuilder.cs`, ground `MeshCollider` creation:
create a `PhysicMaterial` asset (`dynamicFriction = 0`, `staticFriction = 0`,
`bounciness = 0`, `frictionCombine = Minimum`), `AssetDatabase.CreateAsset`,
assign `mc.sharedMaterial`. Combined friction is 0 regardless of the disc's
material; the impulse model is the single source. This is the single builder
for all imported courses: rebuild/reimport every existing bundle.

## Exact change list

1. `Runtime/ImportedSurfaceFriction.cs` — impulse-space model above (profile cache,
   two-pass support raycast, substep×iteration loop, landing-episode state,
   `groundBlend` tracking, `GroundResistance` inline). Delete per-type `mu`
   lookup from the friction path.
2. `Runtime/ImportedSurfaceSupport.cs` — `SupplySurfaceValues` always uses the
   Grass asset; add `GrassSurfaceAsset()` helper for the audio postfix. Header
   comment updated to single hard-grass value.
3. `Runtime/Patches/ImportedSurfaceBridgePatch.cs` — `TryResolveSurface` postfix
   (fix 1) and the landing-edge `NotifyGroundContactBegin` + `OnGroundImpact`
   call (fix 2). No seam changes otherwise.
4. `Tools/UnitySceneBuild/ThunderHollowBuilder.cs` — ground `MeshCollider`
   `sharedMaterial` assignment (new `PhysicMaterial` asset beside the scene).
5. `docs/SURFACE-FRICTION-BRIDGE.md` — rewrite the friction section.
   `CHANGELOG.md` entry on implementation.
6. No changes to: `ImportedTerrainIsolation`, the `Under` null answers for
   `DiscGroundContact`/`PhysicsChaseWorld`, `Classify`/`LoadManifest` region
   logic, course JSON schema, or any `Surface` asset value.

## Phases

- **Phase 0 — verify only.** Confirm live: `DiscProfiles.For` per mold
  (`slop`, `restitutionThreshold`, `substeps`, `iterations`, `ringY`/`ringRadius`,
  `reach`), `DiscFlightBehaviour` statics (`SettleBelowSpeed` = 0,
  `RollingResistanceScale` = 1.0), Grass `Surface` values, disc rigidbody
  material, `TryResolveSurface` Metal fallback on imported ground, hit-distance
  distribution for flat vs edge-on. One consolidated in-game session; close the
  game when done.
- **Phase 1 — friction model** (changes 1–2). Build with the installed game's
  interop. Acceptance: roller, flat drive and putter distances within 20% of
  the same throws on a built-in course; hard-hit drive bounces once then settles.
- **Phase 2 — landing-edge effect** (change 1, effect half). One burst per
  landing, not a trail.
- **Phase 3 — audio** (change 3). Grass sound on imported ground; no Metal bank
  on `*Ground` contacts.
- **Phase 4 — PhysX material** (change 4). Rebuild all bundles; consolidated
  acceptance pass incl. the 0.5.118 baseline (71.7 m drive on Dellwood hole 1).
- **Phase 5 — docs** (change 5). Report compiled / package-validated / in-game
  separately, per AGENTS.md.

## Risks / non-goals

- Do not reopen the `DiscGroundSolver` door, re-enable suspended mappers, or edit
  game interop assemblies.
- Do not author new effects or audio banks; reuse the game's own.
- Do not reintroduce per-surface friction — that is the complaint.
- Keep every patch body guarded so a failure leaves the previous PhysX-only
  behaviour.
- The only approximation left is raycast support point vs heightfield
  `DeepestDepth` (validated in Phase 0). The substep×iteration loop is the
  game's own structure with live-read parameters — no tuning anywhere.
