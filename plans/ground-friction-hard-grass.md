# Plan: ground friction on imported maps — one hard-grass value, fixed sound and dust

Status: **PLAN ONLY. No code has been changed.** This plan has **zero unknowns**:
every constant is read live from the game or comes from a callable game helper or
a decompiled default (`docs/SOLVER-DECOMPILATION.md`). There is no tuning.
Phase 0 is verification only.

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

## Audio — cause confirmed (no hypothesis left)

`AudioDiscComponent.OnDiscCollisionEnter` → `PlayCollisionSound` →
`TryResolveSurface`: if `collision.contacts` is non-empty, it raycasts from the
disc position along the normalised `(contactPoint - position)` direction. **If the
raycast hits, it returns `GetSurfaceAsset(7)` — `SurfaceType.Metal` — unconditionally.**
On imported maps the raycast hits the ground `MeshCollider` (layer 0), so every
ground contact plays the Metal bank. On built-in courses `DiscGroundContact` ignores
terrain collisions (`BeginThrow` → `Physics.IgnoreCollision`), so the raycast misses
and the tag/`DetectCurrentSurface` path runs. `OnGroundImpact` uses
`CurrentGroundSurfaceType` (default Grass when unset) and never fires on imported
maps because its caller (`DiscGroundContact` landed events) never runs.

Fix (exact, two guarded parts):
1. Harmony postfix on `AudioDiscComponent.TryResolveSurface`: when the returned
   asset is the Metal asset and the collision's `otherCollider` is an imported
   `*Ground` collider, replace it with `SurfaceTypeManager.GetSurfaceAsset(1)`
   (Grass). Tag-resolved Metal on real metal objects is untouched.
2. On the landing edge, call `NotifyGroundContactBegin(point)` then
   `OnGroundImpact(point, verticalImpactSpeed, discEntityId)` — the exact
   built-in entry sequence, using `CurrentGroundSurfaceType` (default Grass).

## New model — impulse-space, zero unknowns

Replace `mu * g` with a single-contact replication of `StepInternal`'s per-contact
math, using raycast geometry instead of the heightfield. Every constant is sourced:

| Item | Source (exact) |
|---|---|
| Contact gate | Solver early-out: `pos.y - hitPoint.y > slop*1.5 + 0.05 + h*\|v\| + slop*\|w\|`; `slop` from `DiscProfiles.For(mold)` (ctor default 0.002) |
| Support point | `DiscProfile.SupportRing(disc-local normal)` → `(ringRadius[idx], ringY[idx])` rotated by disc quaternion; raycast from `position + supportOffset` |
| Point velocity | `v + w × r`, `r = hitPoint - centreOfMass` |
| Normal target | `vn < -restitutionThreshold` (profile, default 0.5) → `GroundContact.Restitution(softness)`; `vn > 0` → `rollingResistance`; else 0 |
| Normal impulse | `(target - vn) / (invMass + rotational term)`; hard path only (`SoftGroundHertz` default 0.0) |
| Tangent impulse | capped by `GroundContact.Friction(grassFriction, tiltDegrees, moldModifier) * \|normalImpulse\|` (15° saturation curve) |
| Apply | game's own public statics `DiscGroundSolver.InvInertiaWorld` / `GyroscopicStep` / `Rotate` (quaternion `AngleAxis` integration) |
| Settle | `SettleBelowSpeed`/`SettleAboveSpeed` read live (native default 0.0 — if 0, no settle fade; verified in Phase 0) |
| Bounce | first contact only, `restitutionThreshold` from profile, `Restitution(softness)` callable |
| Grass values | `Surface` asset via `SurfaceManager` (friction 1.400 / softness 0.571 / rollingResistance 0.300) |
| Edge-on | `EdgeOnFrom` = 0.5 (cctor); `EdgeOnFull` = 0.0 (never initialised) — tilt interpolation comes from `Friction`'s 15° curve, not a latch guess |
| PhysX | ground `PhysicMaterial` dynamic/static friction 0, bounciness 0, `frictionCombine = Minimum` — combined friction is 0 regardless of the disc's material; the impulse model is the single source |

Slope emerges from the normal/tangent decomposition — no separate slope term.
`SupplySurfaceValues` returns the Grass asset's `friction`/`softness`/`rolling`
for every classified type, while `Classify` stays for effect/audio presentation.

Rolling: no invented `RollingFactor`. When `vn > 0` the target is
`rollingResistance` (0.300), and `GroundResistance`'s formula
(`mass*|g| * surfaceRollingResistance * rollingResistanceScale * static * 0.5 *
groundBlend`) is applied as an angular-velocity decay via the same
`InvInertiaWorld` path when `groundBlend` is set by the landing edge.

Effects: `SpawnGroundEffect` once per landing episode (per-disc "was airborne"
flag, reset when the raycast finds no ground or `velocity.y` is clearly
positive), `impactVelocity = max(0, -velocity.y)`, direction = horizontal
velocity normalised. Game cooldown/minimum remain as backstops.

## Exact change list

1. `Runtime/ImportedSurfaceFriction.cs` — impulse-space model above; landing-episode
   tracking; first-contact restitution; `SpawnGroundEffect` on the landing edge;
   keep `LastStep` dedupe and the exception guard. Delete per-type `mu` lookup
   from the friction path.
2. `Runtime/ImportedSurfaceSupport.cs` — `SupplySurfaceValues` always uses the
   Grass asset. Header comment updated to single hard-grass value.
3. `Runtime/Patches/ImportedSurfaceBridgePatch.cs` — add the `TryResolveSurface`
   postfix (fix 1) and the landing-edge `NotifyGroundContactBegin` +
   `OnGroundImpact` call (fix 2), both guarded and episode-flagged.
4. `Tools/UnitySceneBuild/ThunderHollowBuilder.cs` — ground `MeshCollider`
   `sharedMaterial` assignment (new `PhysicMaterial` asset beside the scene).
   This is the single builder for all imported courses: rebuild/reimport every
   existing bundle.
5. `docs/SURFACE-FRICTION-BRIDGE.md` — rewrite the friction section.
   `CHANGELOG.md` entry on implementation.
6. No changes to: `ImportedTerrainIsolation`, the `Under` null answers for
   `DiscGroundContact`/`PhysicsChaseWorld`, `Classify`/`LoadManifest` region
   logic, course JSON schema, or any `Surface` asset value.

## Phases

- **Phase 0 — verify only.** Confirm live: `DiscProfiles.For` per mold
  (`slop`, `restitutionThreshold`, `substeps`, `iterations`, `ringY`/`ringRadius`,
  `reach`), `DiscFlightBehaviour` statics (incl. `SettleBelowSpeed` = 0),
  Grass `Surface` values, disc rigidbody material, `TryResolveSurface` Metal
  fallback on imported ground, hit-distance distribution for flat vs edge-on.
  One consolidated in-game session; close the game when done.
- **Phase 1 — friction model** (change 1–2). Build with the installed game's
  interop; verify roller/flat drive/putter against the built-in baseline.
- **Phase 2 — landing-edge effect** (change 1, effect half). One burst per
  landing.
- **Phase 3 — audio** (change 3). Verify grass sound on imported ground.
- **Phase 4 — PhysX material** (change 4), rebuild all bundles, consolidated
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
- The only approximation left is single-contact vs the 8×4 substep/iteration
  loop (substeps/iterations are read from the profile, so substepping is
  parameter-free) and raycast support point vs heightfield `DeepestDepth` —
  both validated in Phase 0, not tuned.
