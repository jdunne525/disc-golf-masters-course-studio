# Plan: ground friction on imported maps — one hard-grass value, fixed sound and dust

Status: **PLAN ONLY. No code has been changed.** Revised 2026-12-30 with a **no-tuning
revision** (below): every constant is read live from the game or comes from a callable
game helper; the invented tuning ranges in the old model are fallbacks only.
This file records the investigation and the exact changes to make, so the next session
implements without re-deriving the current state.

## Symptoms (user report)

1. Friction is very aggressive: a roller stops almost immediately; normal shots stop very
   quickly once they hit the ground.
2. Ground impact sounds metallic even on grass.
3. The visual effect looks like the disc digs into the ground and kicks up a lot of dirt.

## Decision taken (no question was asked)

- **One friction value for all imported ground, treated as hard grass.** No
  concrete-vs-grass (or dirt/rock/leaf) distinction in the friction model, as the user
  explicitly allowed. Classification may still be kept for *presentation* (which dust/grass
  effect prefab plays, which audio bank), but friction itself must not depend on the
  classified surface type.
- Fix the friction, the sound and the dust at their causes in the import/runtime path,
  not by hand-editing individual course bundles (per AGENTS.md: prefer fixing the import
  tool / loader over fixing a course).

## No-tuning revision — read live, call the game's own math

Supersedes the invented tuning constants (`HardGrassDeceleration`, `RollingFactor`,
`FadeStartSpeed`, `BounceThreshold`, `MaxFallingSpeed`) in the model below. Principle:
**no invented numbers.** Every value comes from (a) a runtime-readable game static,
asset or profile, (b) a callable game helper, or (c) a decompiled default recorded in
`docs/SOLVER-DECOMPILATION.md`, used only if a live read fails. Phase 0 is a harvest
plus a built-in baseline, not a tuning session.

### Harvest (Phase 0 diagnostics — log once, then use everywhere)

- `DiscFlightBehaviour` statics: `EdgeOnFrom`, `EdgeOnFull`, `SettleBelowSpeed`,
  `SettleAboveSpeed`, `RollingResistanceScale`, `RollingResistanceFadeSlip`,
  `GroundBlendInSeconds`, `GroundBlendOutSeconds`, `GroundTangentialLift`,
  `GroundEdgeCm`, `RollerEdgeCm(mold)` per mold.
- `DiscGroundSolver` statics: `SoftGroundHertz`, `SoftMaxDepth`, `SoftMaxPushSpeed`,
  `Gyroscopic`, `GyroscopicNearGround`, `InterimRestitutionScale`, `MaxContacts`.
- `DiscProfiles.For(mold)` per mold: `reach`, `ringY`/`ringRadius`, `substeps`,
  `iterations`, `slop`, `restitutionThreshold`, `restitutionScale`, `gyroscopic`,
  `patchDegrees` — all obtainable without a ground shape.
- `Surface` assets via the bridge `SurfaceManager`: Grass `friction`, `softness`,
  `rollingResistance` (confirm live; decompiled defaults recorded in the doc).
- Disc rigidbody `sharedMaterial` (dynamic/static friction, bounciness, combine) and
  the ground `MeshCollider` material — read before deciding the PhysX material.
- Built-in baseline: same throw on a built-in course (solver active) — log
  `DiscFlightBehaviour.GroundState` (`bounceScale`, `rollingResistanceScale`,
  `surfaceRollingResistance`, `contactSlipSpeed`, `touchedGround`), `groundBlend`
  over time, and which `AudioDiscComponent`/`DiscEffectComponent` entry fires with
  what arguments. Imported: same log set, to see whether `GroundResistance` /
  `groundBlend` ever move.

### Model change: impulse-space, not deceleration-space

Replace the decel constants with a single-contact replication of `StepInternal`'s
per-contact math, using raycast geometry instead of the heightfield:

- **Contact gate**: the solver's early-out, with `profile.slop` read live:
  `pos.y - hitPoint.y > slop*1.5 + 0.05 + h*|v| + slop*|w|` — no fixed gap guess.
- **Support point**: `DiscProfile.SupportRing` (disc-local normal) gives the support
  offset; raycast from `position + supportOffset` (not the centre) for normal/point.
  This removes the centre-height guess entirely.
- **Impulse**: point velocity `v + w × r`; `vn = dot(pointVel, normal)`; target =
  `vn < -profile.restitutionThreshold ? GroundContact.Restitution(softness) :
  (vn > 0 ? rolling : 0)`; normal impulse from `(target - vn) / (invMass + rotational
  term)`; tangent impulse capped by `GroundContact.Friction(grassFriction, tiltDegrees,
  moldModifier) * |normalImpulse|`; apply with the game's own public statics
  `DiscGroundSolver.InvInertiaWorld` / `InertiaWorld` / `GyroscopicStep` / `Rotate` /
  `Softness` / `DampingForRestitution` (all callable; `SoftGroundHertz` default 0
  means the hard path runs). Slope emerges from the normal/tangent decomposition —
  no separate slope term.
- **Settle**: `SettleBelowSpeed`/`SettleAboveSpeed` read live; no invented fade.
- **Bounce**: first-contact only, `restitutionThreshold` from the profile,
  `GroundContact.Restitution(softness)` callable.
- **PhysX**: ground `PhysicMaterial` friction/bounciness 0 — the impulse model is
  the single source of friction and bounce; the material only resolves contact.
  Confirm against the disc-material read before finalising.
- **Audio/effects**: replicate the built-in baseline's entry and arguments exactly
  on the landing edge; no invented entry point.

What remains is validation, not tuning: single-contact vs the 8×4 substep/iteration
loop (substeps/iterations are read from the profile, so substepping the impulse
computation is also parameter-free), and raycast support point vs heightfield
`DeepestDepth` (validate hit-distance distribution against the baseline).

## Current state (verified from source, 2026-12-30)

### Friction path — the only friction that runs on imported maps

`Runtime/ImportedSurfaceFriction.cs`, `OnDiscPhysicsStep(DiscCollision)`, called from the
`DiscCollision.FixedUpdate` postfix in `Runtime/Patches/ImportedSurfaceBridgePatch.cs`
(`ImportedSurfaceFrictionPatch`). Per physics step, while a disc is "grounded":

1. Raycast straight down from `position + 0.25 m` with length `GroundGapMeters + 0.25`
   (constants at the top of the file: `GroundGapMeters = 0.55`, `RayStartAboveMeters = 0.25`).
   Only colliders named `*Ground` (collected in `ImportedSurfaceSupport.CollectGroundColliders`)
   with `hit.normal.y >= 0.5` count.
2. `ImportedSurfaceSupport.Classify(point)` maps the point through the course's
   `surfaces-manifest.json` (paths/roads over painted areas over a grass default) to a
   `Dgm.Surface.SurfaceType`; `SurfaceFor(type)` returns the game's own `Surface` asset.
3. Deceleration is raw Coulomb: `newSpeed = max(0, speed - mu * Physics.gravity.magnitude *
   Time.fixedDeltaTime)`, scaled onto the horizontal velocity only. `mu` is
   `surface.friction` — the per-type game value.
4. The same step calls `disc.discEffects.SpawnGroundEffect(point, speed, velocity.normalized)`
   whenever horizontal `speed >= DiscEffectComponent.k_MinImpactVelocity` (see "Visual" below).

Game `Surface` values (from `docs/SURFACE-FRICTION-BRIDGE.md`, probed from the installed
game; re-verify live before tuning — see Phase 0):

| Surface | friction | softness | rollingResistance | effect prefab |
|---|---|---|---|---|
| Grass | 1.400 | 0.571 | 0.300 | `GrassHitEffect` |
| Dirt | 1.000 | 0.583 | 0.300 | `GroundHitEffect` (dust) |
| Rock | 1.000 | 0.400 | 0.300 | `StoneHitEffect` |
| Leafs | 1.320 | 0.696 | 0.300 | `BeechLeafHitParticles` |

`SurfaceType` enum (IL2CPP decompile): `Undefined, Grass, Rock, Dirt, Sand, ThickGrass,
Metal, Wood, Water, Leafs, Chains, BasketMetal`.

### Why this is aggressive — arithmetic

`mu * g` with `g = 9.81`:

| mu | deceleration | stop from 10 m/s | stop from 15 m/s | stop from 20 m/s |
|---|---|---|---|---|
| 1.40 (grass) | 13.73 m/s² | 0.73 s, 3.6 m | 1.09 s, 8.2 m | 1.46 s, 14.6 m |
| 1.00 (dirt/rock) | 9.81 m/s² | 1.02 s, 5.1 m | 1.53 s, 11.4 m | 2.04 s, 20.4 m |

The 0.5.118 verification (Dellwood hole 1, 53 mph drive) logged exactly this:
`Surface friction 1.40 ... a = mu*g = 13.73 m/s^2`, landing at 71.7 m on a 74 m par 3 —
acceptable for a driver landing flat, but the same constant kills a roller, whose whole
point is to keep travelling on its edge. The model's defects, in order of impact:

1. **No rolling-vs-sliding distinction.** The game's real model (`DiscGroundSolver` +
   `DiscFlightBehaviour.GroundResistance`) modulates friction by disc tilt/mold
   (`GroundContact.Friction(surfaceFriction, tiltDegrees, moldModifier)`), softness and
   rolling resistance, with edge-on thresholds (`EdgeOnFrom`, `EdgeOnFull`,
   `RollerEdgeCm(mold)`). The replacement applies full `mu*g` to a disc lying flat and to
   a disc rolling on its rim alike.
2. **No slope term.** Horizontal-only deceleration ignores gravity along the ground
   surface: downhill discs should gain speed, uphill discs should lose extra. The hit
   normal is currently used only as a gate (`normal.y >= 0.5`).
3. **Applies while still airborne.** "Grounded" is a 0.55 m gap above the ground, and
   there is no check on vertical velocity. Friction therefore eats horizontal speed while
   the disc is still falling through the last half-metre and during bounces.
4. **No low-speed fade.** Above `MinApplySpeed = 0.1` the full deceleration applies until
   the disc is dead stopped — no creep, no settle behaviour (the game has
   `SettleBelowSpeed`/`SettleAboveSpeed` for this).
5. **Per-type mu is backwards for feel.** Grass (1.4) grips harder than dirt/rock (1.0),
   so "concrete" slides *more* than grass — the opposite of the user's expectation, and
   the reason a single hard-grass value is wanted.

### The game's own solver is deliberately shut (do not reopen)

`ImportedSurfaceBridgePatch` answers `null` to `DiscGroundContact` on `SurfaceMapper.Under`,
and `ImportedTerrainIsolation.RemoveHiddenGroundModel` nulls `contact.mapper`/`solver`.
`docs/SURFACE-FRICTION-BRIDGE.md` documents why: the solver needs a native `IGroundShape`
that cannot be supplied from IL2CPP, and answering the solver put discs on the hidden
base terrain's heightfield (treetops). **This plan keeps the door shut.** All friction
stays in the per-step replacement.

### Second friction consumer — check for double-counting

`ImportedSurfaceSamplePatch` (`SurfaceMapper.Sample` postfix) calls
`ImportedSurfaceSupport.SupplySurfaceValues`, which overwrites `friction`, `softness` and
`rolling` from the classified surface's `Surface` asset. Any game consumer of
`ISurfaceSource.Sample` — notably `DiscFlightBehaviour.GroundResistance` and the
`DiscGroundSolver`'s surface source — may still apply resistance on top of the
per-step Coulomb drag. Whether `GroundResistance` actually runs on imported maps
(its `GroundState`/`groundBlend` are normally fed by `DiscGroundContact`, which is shut)
is **unverified** and must be settled in Phase 0 before the new constant is tuned, or
the tuning will be chasing a double application.

### PhysX friction — unassigned

`Tools/UnitySceneBuild/ThunderHollowBuilder.cs` (~line 480) creates the `*Ground`
`MeshCollider` with no `sharedMaterial`. It therefore uses Unity's default
`PhysicMaterial`, combined with the disc rigidbody's material by `frictionCombine`
(default Average). This is a second, uncontrolled friction/bounce layer under the
Coulomb drag. (The diagnostics in `Runtime/ImportedMapPhysicsSupport.cs`
`DescribeColliderPhysicsMaterial` already read these values for traces.)

### Sound — hypotheses (in priority order; Phase 0 must discriminate)

`AudioDiscComponent` has separate entry points (`OnGroundImpact`, `OnTerrainGroundCollision`,
`OnGrassCollision`, `NotifyGroundContactBegin`, `OnDiscCollisionEnter` →
`ResolveCollisionSurfaceType`, slide/flight sounds). The bridge answers the suspended
mapper to `AudioDiscComponent` callers on `Under`, and `ImportedAudioSurfacePatch` clamps
`GetTextureMix` samples to the base terrain so the audio mapper does not throw.

- **H1 (most likely): the ground-contact audio events never fire on imported maps.**
  They are driven by `DiscGroundContact` landed/touching events, which need the shut
  solver. The disc's PhysX `OnDiscCollisionEnter` path then resolves the surface from
  the collider — the imported ground `MeshCollider` has no surface tag and no
  `PhysicMaterial`, so the resolution plausibly falls back to a default/metallic bank.
- **H2: texture-mix fallback.** When `GetTextureMix` cannot resolve a type
  (`TextureIndexFor` returns -1), the mix patch leaves the base course's mix in place,
  which can select `StoneHitEffect` / a stone audio bank for a grass landing.
- **H3: slide audio bank.** `UpdateSlideSound`/`StartSlideSound` may pick the bank from
  `__currentSurface`, which may be stale/undefined after the first contact.

No audio entry point is currently logged on ground contact. Phase 0 adds that logging
before any audio change is attempted.

### Visual — dust kicked up as if digging in

`ImportedSurfaceFriction` calls `SpawnGroundEffect` **every physics step** while grounded
and horizontal speed ≥ `k_MinImpactVelocity` (3.00 m/s in the 0.5.118 log), passing
horizontal speed as `impactVelocity` and the full 3-D velocity direction. The game's
cooldown (`k_ImpactCooldown` / `impactCooldown`) is the only gate, so a disc sliding at
10 m/s re-fires the effect repeatedly along its path instead of once on touchdown.
That reads as continuous dirt excavation. It should fire once per landing episode, with
the *vertical* impact speed.

## Proposed model

Single hard-grass deceleration, applied only in true contact, with slope and rolling
awareness. All tuning constants live in one place in `ImportedSurfaceFriction`
(keep the existing guarded-failure behaviour: on exception, fall back to PhysX-only).
The constants below are **superseded** by the no-tuning revision above: they are
fallbacks only if a live read fails, and the model should be implemented in
impulse-space as described there.

| Constant | Start value | Range to tune | Meaning |
|---|---|---|---|
| `HardGrassDeceleration` | 6.0 m/s² | 4.0–8.0 | Base (sliding/flat) ground deceleration, all surfaces, all maps. Target: a flat landing from 15 m/s stops in ~12–18 m (current grass value gives 8.2 m) |
| `RollingFactor` | 0.40 | 0.30–0.55 | Multiplier when the disc is edge-on (rolling). Target: a roller from 15 m/s travels ~35–50 m (decel ≈ 2.4 m/s² at the start values) |
| `ContactGapMeters` | 0.12 | 0.08–0.20 | Max gap above ground before friction applies (was 0.55); see the centre-height note under Rollers. Decompiled `StepInternal` early-out (`docs/SOLVER-DECOMPILATION.md`): the solver ignores the disc when `pos.y − ground.Height(x,z) > slop·1.5 + 0.05 + h·\|v\| + slop·\|ω\|` — i.e. the contact window scales with speed; consider mirroring that shape instead of a fixed gap |
| `MaxFallingSpeed` | 0.5 m/s | 0.0–1.0 | Apply only when `velocity.y <= MaxFallingSpeed` |
| `FadeStartSpeed` | 1.5 m/s | 1.0–2.5 | Deceleration fades linearly to 0 at 0.3 m/s |
| `MinSupportNormalY` | 0.5 | unchanged | Keep the upward-facing gate |
| `BounceThreshold` | 1.0 m/s | 0.5–2.0 | Minimum normal impact speed for a bounce (see Bounce) |
| `Restitution` | `1 - softness` (decompiled, `docs/SOLVER-DECOMPILATION.md`): grass **0.429** | clamped 0–0.5 | Normal-velocity reflection coefficient on first contact (see Bounce). Call the game's own `GroundContact.Restitution(grass softness)`; the 0.25 fallback in earlier drafts was wrong |

Slope term: add gravity's component along the ground-surface tangent to the
deceleration (uphill adds, downhill subtracts, clamped so downhill never accelerates
beyond the rolling/sliding model — i.e. clamp total deceleration at ≥ 0, and re-test
sign against a downhill throw). Rolling detection: use the disc's orientation/up-vector
against the hit normal (edge-on when the disc's up-vector is far from the surface normal),
mirroring the game's `EdgeOnFrom`/`EdgeOnFull` idea. If orientation proves unreliable in
Phase 0, ship the single deceleration without the rolling factor rather than guessing —
the single value alone already fixes the roller complaint relative to 13.73 m/s².
Decompiled note (`docs/SOLVER-DECOMPILATION.md`): the game's own friction only drops by
0.5 × moldModifier once tilt ≥ 15°, so `RollingFactor` must be calibrated in game; it
cannot be derived from the friction coefficient, which caps impulses rather than
decelerating the disc.

Effect change: edge-trigger on first grounded step of a landing episode (track a
per-disc "was airborne" flag, reset when the raycast finds no ground or `velocity.y`
is clearly positive). Pass `impactVelocity = max(0, -velocity.y)` at that first contact,
and the horizontal velocity direction. Keep the game's cooldown and minimum as backstops;
keep effect-type classification (grass kick vs dust) via the existing bridge.

Audio change: decided by Phase 0 evidence. Preferred order:
1. If `OnGroundImpact`/`NotifyGroundContactBegin` never fire, call the game's
   grass ground-impact entry from the same landing edge-trigger as the effect
   (`audioDiscComponent.OnGrassCollision(speed, point)` — the foliage interaction already
   proves calling `AudioDiscComponent` methods from a patch is safe), gated on the same
   episode flag so it fires once per landing.
2. If `OnDiscCollisionEnter` resolves the ground as Metal/Undefined, patch
   `AudioDiscComponent.ResolveCollisionSurfaceType` (postfix) to return `Grass` for
   `*Ground` colliders — presentation only, no physics change.
3. Only if neither works: fall back to forcing the classified type to Grass in the
   audio path (i.e. `GetTextureMix` for audio callers), accepting one less distinction.

PhysX change: in `ThunderHollowBuilder` ground creation, assign an explicit
`PhysicMaterial` to the ground `MeshCollider` (dynamic friction ~0.15, static ~0.20,
bounciness 0, frictionCombine Average). This removes the uncontrolled default-material
layer and the metallic-bounce component of the sound. Requires a bundle rebuild; the
loader's runtime `DescribeColliderPhysicsMaterial` diagnostic should then show it.
Do **not** change the disc rigidbody's material (game-owned).

`SupplySurfaceValues` change: return the Grass `Surface` asset's `friction`/`softness`/
`rolling` for every classified type (single hard-grass story for any game consumer),
while `Classify` itself stays for effect/audio presentation. If Phase 0 shows
`GroundResistance` does not run, this is a no-op safety measure; if it does run, it
prevents a second, per-type friction layer.

## Rollers — how they should work

A roller is thrown low and flat, arrives rim-first, and travels on its edge, spinning
about a horizontal axis, with almost no lift. That needs three things the current code
has none of:

1. **Low resistance while edge-on.** Rolling resistance (the game's `Surface.rollingResistance`
   = 0.300, scaled by `DiscFlightBehaviour.RollingResistanceScale`/`RollingResistanceFadeSlip`)
   is far below sliding friction. Current code applies full `mu*g` (13.73 m/s²) whether
   the disc is flat or on its rim, so a roller is stopped in under a second.
2. **Rolling detection.** Decide at first contact from the angle between the disc's
   up-vector (`transform.up`) and the hit normal: edge-on when the angle is at or above
   the game's `EdgeOnFrom`/`EdgeOnFull` thresholds (read live in Phase 0; fallback 60°).
   Latch the decision for the landing episode — a rolling disc wobbles, and re-testing
   every step would flip it back to full friction mid-roll. Unlatch when the disc leaves
   the ground or drops below the fade speed. While latched, decel is
   `HardGrassDeceleration * RollingFactor` plus the slope term.
3. **Centre height.** An edge-on disc's centre sits ~one radius above the ground; a flat
disc's centre sits ~half its thickness above it. A single fixed ray gap either misses
   edge-on contact or applies friction too early. Phase 0 logs the actual hit distance
   at first contact for flat vs edge-on landings; the contact test then uses a gap
   scaled by tilt (flat gap for flat discs, radius-scaled gap for edge-on discs), or the
   per-episode latch set at first contact.

Known limit: without the game's solver, nothing actively keeps the disc on its edge —
PhysX may flatten it on contact, after which the latch is what preserves the roll.
Orientation is not forced; if Phase 0 shows discs flattening immediately, that is a
separate follow-up (small corrective torque while latched), not part of this change.

## Bounce — restitution on hard ground

Currently there is **no bounce at all**: `ImportedSurfaceFriction` only scales the
horizontal velocity and never touches `velocity.y`, and the ground `MeshCollider` uses
Unity's default `PhysicMaterial` (bounciness 0) via an unassigned `sharedMaterial`. On
built-in courses the bounce comes from the `DiscGroundSolver`, which reflects the
normal velocity component with restitution derived from the surface's softness
(`GroundContact.Restitution(softness)`, `DiscGroundState.bounceScale`,
`firstContactPending` — one bounce per landing, not per step).

Proposed, in the same first-contact edge as the effect and friction:

- Compute the normal impact speed `vn = velocity · hit.normal` at first contact. If
  `vn < -BounceThreshold`, reflect it: `velocity -= (1 + e) * vn * hit.normal`, with
  `e = GroundContact.Restitution(grass softness)` = **1 − softness = 0.429** for grass
  (decompiled, `docs/SOLVER-DECOMPILATION.md`; clamped 0–0.5). A drive hitting at
  `vy = -6 m/s` rebounds at +2.57 m/s and rises ~0.34 m — a visible bounce, then a
  second, softer contact below threshold that settles. (The 0.25 fallback in earlier
  drafts was wrong.)
- Only on the first contact of an episode (re-arm when the disc leaves the ground).
  Reflecting every step would jitter the disc on the ground forever.
- Horizontal speed is left to the friction model on that step; angular velocity is
  untouched initially (spin decay stays with `DiscFlightBehaviour`).
- PhysX bounciness on the ground material stays **0** deliberately, so the reflection
  above is the single source of bounce and cannot double-bounce with a `PhysicMaterial`.
  Phase 0 logs the disc rigidbody's material bounciness to confirm nothing else bounces.

## Why not rebuild the solver from the game's code

There is no game code to rebuild from. `DiscGroundSolver.Step` / `StepInternal` /
`ApplyImpulse` / `Softness` are native IL2CPP methods: the decompiled output is only
interop stubs that invoke native code, with no managed bodies, constants or formulas.
"Rebuilding it" would mean reverse-engineering the native binary and reimplementing a
substep/iteration impulse solver (contact depth, normal/tangent impulses, inertia
tensor, gyroscopic step, softness spring, restitution damping) from disassembly —
large, unverifiable, and high-risk next to a native physics path that has already
produced an uncatchable `AccessViolationException` once in this codebase
(`Dgm.FoliageSweep.Classify`, 0.5.18). And a reimplementation would still need the two
inputs the game has: an `IGroundShape` (native-only, see above) and the
`DiscGroundContact` state machine (begin-throw, `PushOut` timing, `Landed`/`Touching`
events, `groundBlend` feeding) — i.e. rebuilding half the disc system, not just the
solver. The velocity-space model in this plan reuses the game's own constants where
they are callable (`GroundContact.Restitution`, `EdgeOnFrom`/`EdgeOnFull`, `Surface`
values) and approximates the rest. Revisit only if Phase 0 shows the approximation
fails in a way a spike can fix — e.g. test whether a `Terrain` component auto-creates
a usable `TerrainData` with `SetHeights` in this interop, or whether `DiscGroundSolver`
can be constructed directly with a cloned base `TerrainData`; both are untested and
neither restores the contact state machine.

## Exact change list (implementation session)

1. `Runtime/ImportedSurfaceFriction.cs` — replace the `mu * g` block with the
   impulse-space model from the no-tuning revision (support-point raycast, contact gate
   from `profile.slop`, `GroundContact.Friction`/`Restitution`, `InvInertiaWorld` /
   `GyroscopicStep` statics, settle speeds read live); add landing-episode tracking
   and the first-contact restitution reflection; move the `SpawnGroundEffect` call to
   the landing edge; keep `LastStep` dedupe and the exception guard. Delete the
   now-unused per-type `mu` lookup from the friction path (keep `Classify`/`SurfaceFor`
   calls only for the effect, if any).
2. `Runtime/ImportedSurfaceSupport.cs` — `SupplySurfaceValues`: always use the Grass
   asset. Update the header comment to say friction is a single hard-grass value.
3. `Runtime/Patches/ImportedSurfaceBridgePatch.cs` — no seam changes expected; the
   `DiscCollision.FixedUpdate` postfix already reaches the friction code. Add the audio
   landing call only if Phase 0 supports option 1 (guarded, episode-flagged).
4. `Tools/UnitySceneBuild/ThunderHollowBuilder.cs` — ground `MeshCollider`
   `sharedMaterial` assignment (new `PhysicMaterial` asset written beside the scene).
5. `docs/SURFACE-FRICTION-BRIDGE.md` — rewrite the friction section: single hard-grass
   model, slope/rolling/fade, landing-edge effects, audio fix, PhysX material.
   `CHANGELOG.md` entry on implementation.
6. No changes to: `ImportedTerrainIsolation`, the `Under` null answers for
   `DiscGroundContact`/`PhysicsChaseWorld`, `Classify`/`LoadManifest` region logic,
   course JSON schema, or any `Surface` asset value.

## Phases

- **Phase 0 — harvest + baseline (no tuning).** Harvest every live constant in the
  no-tuning revision (statics, `DiscProfiles.For` per mold, Surface assets, rigidbody
  material), then throw the same roller/drive/putter on a built-in course and on an
  imported map, logging `GroundState`, `groundBlend`, hit distances, and which
  `AudioDiscComponent`/`DiscEffectComponent` entry fires with what arguments. One
  consolidated in-game session; close the game when the data is collected.
- **Phase 1 — friction model** (changes 1–2). Build with the installed game's interop;
  tune `HardGrassDeceleration`/`RollingFactor` from Phase 0 numbers. Verify: roller
  distance (target 35–50 m from 15 m/s), flat landing stop (target 12–18 m), and a
  hard-hit drive visibly bouncing once before settling.
- **Phase 2 — landing-edge effect** (change 1, effect half). Verify one burst per
  landing, not a trail of bursts.
- **Phase 3 — audio** (change 3, per Phase 0 evidence).
- **Phase 4 — PhysX material** (change 4), rebuild affected bundles, re-run the
  consolidated acceptance pass: roller distance, drive landing distance, putter stop,
  uphill/downhill, and confirm the 0.5.118 baseline (71.7 m drive on Dellwood hole 1)
  is not regressed into overshoot.
- **Phase 5 — docs** (change 5). Report compiled / package-validated / in-game
  separately, per AGENTS.md.

## Risks / non-goals

- Do not reopen the `DiscGroundSolver` door, re-enable suspended mappers, or edit
  game interop assemblies.
- Do not author new effects or audio banks; reuse the game's own.
- Do not reintroduce per-surface friction (grass/dirt/rock) — that is the complaint.
- Keep every patch body guarded so a failure leaves the previous PhysX-only behaviour.
- The tuning constants are starting values, not measurements: the first in-game pass
  may move `HardGrassDeceleration` outside 2.0–4.0; record the final values in the doc
  and changelog, not just in code.
