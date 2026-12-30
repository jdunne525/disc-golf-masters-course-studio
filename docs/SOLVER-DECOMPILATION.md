# DiscGroundSolver — decompilation (2026-12-30)

Recovered from the installed `GameAssembly.dll` (IL2CPP) via Cpp2IL/LibCpp2IL
(`_sandbox/il2cppdump/`) + Capstone disassembly of raw method bytes
(`_sandbox/il2cppdump/solver-current.txt`, `solver2.txt`), with float constants
resolved from the PE and call targets resolved to method names
(`_sandbox/il2cppdump/annotate_calls.py`). An earlier dump (`solver-bytes.txt`) came
from an older game build and was discarded.

Confidence: **exact** = small method, all constants/branches accounted for;
**lifted** = full pseudocode reconstruction, field names tentative where marked;
**outline** = structure/constants only.

Field offsets are from the decompiled layout; names marked `~` are inferred from
use, not from metadata.

## Exact lifts (formulas)

### `GroundContact.Friction(float surfaceFriction, float tiltDegrees, float moldModifier)`

```csharp
float t = Mathf.Clamp(tiltDegrees / 15f, 0f, 1f);
return (surfaceFriction - 0.5f * t) * moldModifier;
```

Friction falls linearly with tilt, saturating at **15°**. Flat → full
`surfaceFriction * moldModifier`; ≥15° (edge-on included) → `(surfaceFriction - 0.5) *
moldModifier`. Grass edge-on = 0.9 × moldModifier. This caps tangent impulses in the
solver; it is not a deceleration.

### `GroundContact.Restitution(float softness)`

```csharp
return 1f - softness;   // grass 0.429, dirt 0.417, rock 0.600
```

### `DiscGroundSolver.Softness(float hertz, float zeta, float h, out float biasRate, out float massScale, out float impulseScale)`

```csharp
float w = hertz * 2f * MathF.PI;
float a = w * h;
float denom = a + 2f * zeta;
biasRate = w / denom;
float k = a * denom;
massScale = k / (k + 1f);
impulseScale = 1f / (k + 1f);
```

### `DiscGroundSolver.DampingForRestitution(float restitution)`

```csharp
if (restitution <= 0.0001f) return 1f;
float e = MathF.Abs(Mathf.Min(restitution, 0.999f));
return -e / MathF.Sqrt(e * e + MathF.PI * MathF.PI);
```

## Instance layout (`DiscGroundSolver`)

| Offset | Field |
|---|---|
| +0x10 | `substeps` (int) — outer loop count |
| +0x14 | `iterations` (int) — inner impulse loop count |
| +0x18 | `~softMaxDepth fallback` (float) |
| +0x1c | `~restitutionThreshold` (float) |
| +0x24 | `gyroscopic` (bool) |
| +0x30 | `profile` (`DiscProfile`) |
| +0x38 | `ground` (`IGroundShape`) |
| +0x50 | `cPoint` (Vector3 array) |
| +0x58 | `cNormal` (Vector3 array) |
| +0x60 | `cFriction` (float array) |
| +0x68 | `cDepth` (float array) |
| +0x70 | `cNormalImpulse` (float array) |
| +0x78 | `cTangentImpulse` (Vector3 array) |
| +0x80 | `cTarget` (Vector3 array) |
| +0x88 | `cRestitution` (float array) |
| +0x90 | `cRolling` (float array) |
| +0x98 | `cZeta` (float array) |
| +0xa0 | `contactPoint` (Vector3) |
| +0xa8 | `contactNormal` (Vector3) |
| +0xb8 | `contactSlipSpeed` (float) |

Static data (`[class + 0x98]`): +0x00 int `0`, +0x04 float `0.009`,
+0x08 float `4.0`, +0x0c byte `1`, +0x0d byte `1`, +0x10 `Stopwatch` (Timer).
Exact mapping of these five to the declared statics (`SoftGroundHertz`,
`SoftMaxDepth`, `SoftMaxPushSpeed`, `Gyroscopic`, `GyroscopicNearGround`,
`InterimRestitutionScale`, `MaxContacts`) is not established.

`DiscProfile` fields used: +0x20 `slop` (float). `DiscGroundState` fields used:
`moldModifier`, `firstContactPending`, `touchedGround`, `groundNormal`,
`bounceScale`, `rollingResistanceScale`, `surfaceRollingResistance`, `contactSlipSpeed`.

## `StepInternal(Rigidbody rb, DiscGroundState state, float h)` — lifted

Signature from the decompiled stub: `StepInternal(Rigidbody, DiscGroundState, float)`.
`Step` is a Stopwatch timing wrapper around it.

```csharp
// 1. Snapshot
if (rb == null || this.ground == null) throw;          // null-check handler
state.contactSlipSpeed = 0;
Vector3 pos = rb.position, rot = rb.rotation;
Vector3 v = rb.linearVelocity, w = rb.angularVelocity;
float slop = profile.slop;

// 2. Early-out: too far above the ground
float groundHeight = ground.Height(pos.x, pos.z);
if (pos.y - groundHeight > slop * 1.5f + 0.05f + h * |v| + slop * |w|)
    return false;

// 3. Physics state
invMass = 1f / rb.mass;
invInertia = invInertiaTensor * (1 / mass-ish, per component)   // 1/inertiaTensor
gravity = rb.useGravity ? Physics.gravity : Vector3.zero;
accForce  = rb.GetAccumulatedForce()  + gravity * mass  (scaled by h)
accTorque = rb.GetAccumulatedTorque() + gravity-moment terms
invInertiaWorld = InvInertiaWorld(rotation, inertiaTensorRotation, invInertia)

// 4. Contact probing
maxDepth = staticSoftMaxDepth > 0 ? staticSoftMaxDepth : this.???  // [rsi+0x18]
depth = DeepestDepth(pos, rot, out normal);          // support-ring probe
if (depth > maxDepth) pos += normal * (depth - maxDepth);   // PushOut-style nudge
// world-space centre-of-mass position; first-contact flag from state
contactNormal / contactPoint primed from the ground sample.

// 5. Gyroscopic pre-step (only if gyroscopic)
if (this.gyroscopic && state.firstContactPending)
    w = GyroscopicStep(q, inertiaTensorRotation, inertiaTensor, w, h);

// 6. FindContacts
contactCount = FindContacts(pos, rot, h, ...);
//    fills cPoint/cNormal/cFriction (via GroundContact.Friction)
//    cDepth/cNormalImpulse(=0)/cTangentImpulse/cTarget/cRestitution/cRolling/cZeta

// 7. Per-contact setup
for each contact i:
    vn = dot(relativeVelocity, normal)               // point velocity at contact
    if (|vn| > 0) {
        target = clamp(vn, -restitutionThreshold, ...)   // normal-impulse target
        cNormalImpulse[i] = (target - vn) / (invMass + rotational term)
        // rolling target: if vn > 0 use cRolling-based target, else 0
        // restitution: if vn < -restitutionThreshold, scale by cRestitution
        if (soft) cZeta[i] = DampingForRestitution(cRestitution[i]);
    }
    // cTarget computed from InvInertiaWorld of the tangent direction

// 8. Substep / iteration loops
for substep in 0..substeps:
    for iteration in 0..iterations:
        for each contact:
            // recompute point velocity from current v/w, apply normal impulse
            // with Softness(hertz, zeta, h) bias/mass/impulse scales,
            // tangent impulse capped by cFriction * |normalImpulse|
//    after iterations: apply accumulated delta-v / delta-w (position advance
//    via Rotate() about the contact normal, then DeepestDepth re-probe)

// 9. Commit
rb.position = pos; rb.rotation = rot;
rb.AddForce(deltaForce, ForceMode.VelocityChange-ish);   // velocity delta
rb.AddTorque(deltaTorque);                                // angular velocity delta
if (state.firstContactPending) {
    state.contactPoint / contactNormal / bounceScale / rollingResistanceScale /
    surfaceRollingResistance written from the deepest contact;
    state.firstContactPending = false;
}
return touchedGround;   // set from contactCount > 0
```

Key behaviours visible in the lift: the solver works on **velocity deltas**
(`AddForce`/`AddTorque` with a `VelocityChange`-style flag), not on absolute
velocities; it recomputes `DeepestDepth` every substep; and it only writes
`DiscGroundState` on the first contact of a landing (`firstContactPending`).

## Helpers — outline

- **`Depth`** — wrapper → `DeepestDepth(pos, rot, out normal)`.
- **`DeepestDepth`** — probes the ground shape over `DiscProfile.SupportRing`
  (support points rotated by the disc quaternion), returns deepest penetration.
- **`FindContacts`** — scans the support ring, builds contact arrays; calls
  `GroundContact.Friction` per contact (tilt from the disc normal vs ground
  normal, `2.094395 ≈ 2π/3` angular step).
- **`ApplyImpulse`** — linear + angular impulse via `InvInertiaWorld`.
- **`Rotate`** — rotates a vector by an angle about an axis
  (`Quaternion.AngleAxis`, 57.29578 deg→rad).
- **`GyroscopicStep`** — inertia/gyroscopic coupling: `w` update through
  `Matrix4x4.Inverse` of the inertia tensor rotation.
- **`InertiaWorld` / `InvInertiaWorld`** — one native body, shared; transforms
  a vector between body and world inertia frames via quaternion inverse/multiply.
- **`PushOut`** — early-out at `slop * 1.5 + 0.05`; if `DeepestDepth` exceeds the
  soft max depth, moves the rigidbody by `normal * (depth - max)`; returns bool.

## `DiscGroundContact` — the state machine (outline)

- **`FixedUpdate`**: if kinematic or chain-rig-owned, skip. `mapper = SurfaceMapper.Under(rb.position)`;
  skip if `IgnoresTerrainOf(mapper)` (terrain ignored via `Physics.IgnoreCollision`
  from `BeginThrow`); `profile = DiscProfiles.For(mold)`; `shape = mapper.GroundShape`;
  `solver = new DiscGroundSolver(profile, shape, surfaceSource, moldModifier)`;
  `solver.Step(rb, state, Time.fixedDeltaTime)`.
- **`BeginThrow`**: `ReleaseIgnored()` then `Physics.IgnoreCollision` between the
  disc and terrain colliders (so PhysX does not fight the solver).
- **`AfterPhysicsSteps`**: thin wrapper (112 bytes) that runs the post-physics
  `PushOut`/state update after `FixedUpdate`.

## `DiscFlightBehaviour.GroundResistance` — outline

Reads mass, `Physics.gravity`, angular velocity, rotation, inertia tensor
rotation, and `Time.fixedDeltaTime`; computes a spin-decay torque through the
inertia tensor and writes `rb.angularVelocity`. This is the game's rolling/
ground spin resistance — it is driven by `DiscGroundContact` state
(`groundBlend`, `RollingResistanceScale`/`RollingResistanceFadeSlip`), which is
shut on imported maps because the solver never runs.

## Implications for the ground-friction plan

- Bounce: `e = 1 - softness` (grass 0.429) — already corrected in the plan.
- Friction: `GroundContact.Friction` only drops 0.5 × moldModifier at 15°+ tilt;
  the solver caps impulses, so a velocity-space decel model must be calibrated
  in game, not derived from the coefficient.
- The solver's real work is velocity-delta integration with inertia, gyroscopic
  coupling and a softness spring — the plan's per-step horizontal deceleration +
  single first-contact reflection is a deliberate, much coarser approximation.
- `StepInternal`'s early-out (`pos.y - ground.Height(x,z) > slop*1.5 + 0.05 +
  h*|v| + slop*|w|`) is the shape the plan's contact gate should mirror: a gap
  scaled by speed, not a fixed 0.55 m window.
