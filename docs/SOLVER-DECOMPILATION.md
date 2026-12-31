# DiscGroundSolver — full recreation (2026-12-30, gaps closed)

Recovered from the installed `GameAssembly.dll` (IL2CPP) via Cpp2IL/LibCpp2IL
(`_sandbox/il2cppdump/`) + Capstone disassembly of raw method bytes
(`solver-current.txt`, `solver2.txt`, `solver3.txt`, `flight2.txt`, `remain.txt`,
`contact2.txt`), float constants resolved from the PE, call targets resolved to
method names (`_sandbox/il2cppdump/annotate_calls.py`). An earlier dump
(`solver-bytes.txt`) came from an older build and was discarded.

Confidence: **exact** = every constant/branch accounted for; **lifted** = full
pseudocode from register flow (field names `~` are inferred); **outline** =
structure/constants only. This is a faithful *recreation* of the logic, not
source — it still cannot run without a native `IGroundShape` and the
`DiscGroundContact` state machine (see `plans/ground-friction-hard-grass.md`).

## Static values (cctor dumps — exact)

### `DiscFlightBehaviour` cctor — 8 writes, static struct `[class + 0x98]`

| Offset | Value | Field |
|---|---|---|
| +0x00 | 0.4 | `GroundBlendInSeconds` (decay divisor in `UpdateGroundBlend`) |
| +0x04 | 1.0 | `GroundBlendOutSeconds` |
| +0x08 | 1.0 | `RollingResistanceScale` |
| +0x0c | 1.0 | `RollingResistanceFadeSlip` |
| +0x10 | -0.02 | `GroundTangentialLift` |
| +0x14 | 0.004 | `GroundEdgeCm` |
| +0x18 | 0.29 | `GroundEdgeCmPerStability` |
| +0x1c | 0.5 | `EdgeOnFrom` |

`EdgeOnFull`, `SettleBelowSpeed`, `SettleAboveSpeed` are **never written** by any
ctor — native default 0.0 in the shipped build. `RollerEdgeCm(mold)`:
`base = (mold[+0x3c] + mold[+0x40]) - 2.0` (fallback 2.0 when mold is null);
`value = base * static+0x14 (0.004) + static+0x10 (-0.02)`, clamped ≥ -0.04.

### `DiscGroundSolver` cctor — static struct `[class + 0x98]`

| Offset | Value | Field |
|---|---|---|
| +0x00 | 0.0 | `SoftGroundHertz` (also the `Softness` hertz) |
| +0x04 | 0.009 | `SoftMaxDepth` (penetration tolerance when flag > 0) |
| +0x08 | 4.0 | `SoftMaxPushSpeed` |
| +0x0c | byte 1 | `Gyroscopic` |
| +0x0d | byte 1 | `GyroscopicNearGround` |
| +0x10 | `Stopwatch` | Timer object |
| +0x18 | `Vector3` | default contact normal (ctor initialises `contactPoint`/`contactNormal` z from it) |
| +0x20 | int 0 | `MaxContacts` |

`InterimRestitutionScale` is never written (native default 0.0). The
+0x00/+0x04 pair is a flag + tolerance: when `static+0x00 > 0` the penetration
tolerance is `static+0x04` (0.009), otherwise it falls back to `slop` (0.002) —
so with defaults the PushOut/`StepInternal` nudge threshold is 2 mm.

### `DiscGroundSolver` instance ctor

```csharp
substeps = 8; iterations = 4; slop = 0.002f;
restitutionThreshold = 0.5f; restitutionScale = 1.0f;
gyroscopic = static Gyroscopic; patchDegrees = 4.0f;
profile = profile; ground = ground; surface = surface; moldModifier = moldModifier;
// contact arrays allocated: cPoint, cNormal, cFriction, cDepth, cNormalImpulse,
// cTangentImpulse, cTarget, cRestitution, cRolling, cZeta
```

### `GroundContact` — no cctor

`DefaultRollingResistance`, `GripZoneFriction`, `GripZoneSoftness` are static
floats never initialised by a cctor (native default 0.0). Only `Friction` and
`Restitution` are callable.

### `DiscProfiles` cctor

Six static float arrays (sizes 17, 17, 13, 13, 14, 14) stored at
`[class + 0x98]` offsets +0x00, +0x08, +0x10, +0x18, +0x20, +0x28, initialised
from indirection blobs in the PE data section (not directly readable as floats).
The arrays are harvested at runtime via `DiscProfiles.For(mold)` — no static
decode needed.

## Instance layout

| Offset | Field |
|---|---|
| +0x10 | `substeps` | +0x14 | `iterations` | +0x18 | `slop` |
| +0x1c | `restitutionThreshold` | +0x20 | `restitutionScale` | +0x24 | `gyroscopic` |
| +0x28 | `patchDegrees` | +0x30 | `profile` | +0x38 | `ground` |
| +0x40 | `surface` | +0x48 | `moldModifier` |
| +0x50 | `cPoint` | +0x58 | `cNormal` | +0x60 | `cFriction` |
| +0x68 | `cDepth` | +0x70 | `cNormalImpulse` | +0x78 | `cTangentImpulse` |
| +0x80 | `cTarget` | +0x88 | `cRestitution` | +0x90 | `cRolling` |
| +0x98 | `cZeta` | +0xa0 | `contactPoint` | +0xa8 | `contactNormal` |
| +0xb8 | `contactSlipSpeed` |

`DiscGroundState` (confirmed): +0x10 `moldModifier`, +0x14 `firstContactPending`
(byte), +0x15 `touchedGround` (byte), +0x18 `groundNormal` (Vector3),
+0x24 `bounceScale`, +0x28 `rollingResistanceScale`,
+0x2c `surfaceRollingResistance`, +0x30 `contactSlipSpeed`.

`DiscProfile`: `ringY`, `ringRadius` (float arrays), `reach`; ctor
`DiscProfile(Il2CppStructArray<float> ringY, Il2CppStructArray<float> ringRadius)`.
`DiscProfiles.For(moldType)` caches per mold type, computes `reach` = max ring
radius, and caches at static +0x30/+0x38.

## Exact lifts (formulas)

### `GroundContact.Friction(float surfaceFriction, float tiltDegrees, float moldModifier)`

```csharp
float t = Mathf.Clamp(tiltDegrees / 15f, 0f, 1f);
return (surfaceFriction - 0.5f * t) * moldModifier;
```

Friction falls linearly with tilt, saturating at **15°**. Flat → full
`surfaceFriction * moldModifier`; ≥15° → `(surfaceFriction - 0.5) * moldModifier`
(grass edge-on = 0.9 × moldModifier). This caps tangent impulses; it is not a
deceleration.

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

`StepInternal` never calls this method — it **inlines** the math. `hertz` is
static `+0x00` (default 0.0), `zeta` is `cZeta[i] = DampingForRestitution(cRestitution[i])`
from the per-contact setup. With the default `hertz = 0` the soft path is dead and
the hard path runs: `cNormalImpulse = (cDepth - h) / effectiveMass + cNormalImpulse`,
clamped ≥ 0.

### `DiscGroundSolver.DampingForRestitution(float restitution)`

```csharp
if (restitution <= 0.0001f) return 1f;
float e = MathF.Abs(Mathf.Min(restitution, 0.999f));
return -e / MathF.Sqrt(e * e + MathF.PI * MathF.PI);
```

### `DiscProfile.SupportRing(Vector3 direction, out Vector2 azimuth)` — exact

Normalises `direction` (fallback `(1, 0)` if length ≤ 1e-6), then scans the
profile's two ring tables (`ringY`, `ringRadius`) for the index maximising
`table1[i] * direction.y + table2[i] * len`. Returns that index.

### `DiscGroundSolver.Rotate(Quaternion q, Vector3 w, float h)` — exact

Quaternion integration: if `|w| > 1e-9`, `q = Quaternion.AngleAxis(|w| * h, w/|w|) * q`;
otherwise unchanged. (Not a vector rotation.)

### `DiscGroundSolver.GyroscopicStep(Quaternion q, Quaternion tensorRotation, Vector3 inertia, Vector3 w, float h)` — lifted algorithm

```csharp
Vector3 cross = Vector3.Cross(w, inertia * w);   // inline cross product
Vector3 body = Quaternion.Inverse(q) * cross;    // into body frame
body = inertiaTensorRotation * body;             // into inertia frame
Matrix4x4 invI = Matrix4x4.Inverse(inertiaMatrix);
Vector3 delta = invI * body * h;                // inverse-inertia torque step
return w + Quaternion.Inverse(q) * delta;       // back to world frame
```

### `DiscGroundSolver.InertiaWorld` / `InvInertiaWorld` — one native body, outline

Transforms a vector between body and world inertia frames using
`Quaternion.Inverse` and `Quaternion.op_Multiply` with `inertiaTensorRotation`.
Both are **public static and callable** from IL2CPP.

## Helpers

### `DeepestDepth(Vector3 pos, Quaternion rot, out Vector3 normal)` — lifted

```csharp
normal = ground.Normal(pos.x, pos.z);            // IGroundShape interface call
dir = Quaternion.Inverse(rot) * normal;          // disc-local normal
int idx = profile.SupportRing(dir, out Vector2 n);
support = (ringRadius[idx], ringY[idx]) rotated by rot;   // local disc support point
world = pos + support;
return ground.Height(world.x, world.z) - world.y;      // penetration depth
```

### `FindContacts(Vector3 pos, Quaternion rot, float h, …)` — lifted

```csharp
int count = patchDegrees > angle ? 3 : 1;       // angle from disc normal vs up
for (int i = 0; i < count; i++) {
    float a = baseAngle + i * 2.094395f;        // 120° apart
    Vector3 support = Rotate(cos(a), sin(a)) * rot + pos;   // ring support point
    float depth = ground.Height(support.x, support.z) - support.y;
    if (depth <= -slop) continue;
    Vector3 n = ground.Normal(support.x, support.z);
    surface.Sample(support, out friction, out softness, out rolling);  // ISurfaceSource
    float tilt = angle between disc normal and n (degrees);
    float f = GroundContact.Friction(friction, tilt, moldModifier);
    if (firstContactPending) f *= 0.5f;
    cPoint[i] = support; cNormal[i] = n; cDepth[i] = depth;
    cFriction[i] = Mathf.Max(0f, f);
    cRestitution[i] = (1f - softness) * restitutionScale;
    cRolling[i] = rolling;
    cNormalImpulse[i] = 0; cTangentImpulse[i] = zero; cTarget[i] = zero;
}
return contactCount;
```

### `ApplyImpulse(Vector3 impulse, Vector3 contactPoint, Quaternion q, Quaternion tensorRotation, Vector3 invInertia, ref Vector3 v, ref Vector3 w)` — lifted

```csharp
Vector3 r = contactPoint - centreOfMass;          // local frame
Vector3 torque = Vector3.Cross(r, impulse);
v += impulse * invMass;
w += InvInertiaWorld(q, tensorRotation, invInertia, torque);
```

### `PushOut(Rigidbody rb)` — lifted

```csharp
Vector3 pos = rb.position; Quaternion rot = rb.rotation;
float tolerance = static+0x00 > 0 ? static+0x04 (0.009) : slop (0.002);
if (DeepestDepth(pos, rot, out n) <= tolerance) return false;
pos += n * (depth - tolerance);
rb.position = pos; return true;
```

(Pre-check: returns false early if the disc is more than `slop*1.5 + 0.05` above
the ground, mirroring `StepInternal`'s early-out.)

## `StepInternal(Rigidbody rb, DiscGroundState state, float h)` — lifted

`Step` is a `Stopwatch` timing wrapper around it (Start → StepInternal → Stop).

```csharp
if (rb == null || ground == null) throw;          // IL2CPP null-check handler
state.contactSlipSpeed = 0;
Vector3 pos = rb.position, rot = rb.rotation;
Vector3 v = rb.linearVelocity, w = rb.angularVelocity;
float slop = profile.slop;

// Early-out: too far above the ground
if (pos.y - ground.Height(pos.x, pos.z) > slop * 1.5f + 0.05f + h * |v| + slop * |w|)
    return false;

// Physics state
float invMass = 1f / rb.mass;
Vector3 invInertia = 1f / rb.inertiaTensor;       // per component
Vector3 gravity = rb.useGravity ? Physics.gravity : Vector3.zero;
Vector3 accForce  = rb.GetAccumulatedForce()  + gravity * mass;
Vector3 accTorque = rb.GetAccumulatedTorque() + gravity-moment terms;

// Contact probing
float tolerance = (staticFlag > 0f) ? staticTolerance : slop;
if (DeepestDepth(pos, rot, out n) > tolerance)
    pos += n * (depth - tolerance);              // PushOut-style nudge

if (gyroscopic && state.firstContactPending)
    w = GyroscopicStep(rot, rb.inertiaTensorRotation, rb.inertiaTensor, w, h);

int count = FindContacts(pos, rot, h, …);

// Per-contact setup
for each contact i:
    float vn = dot(pointVelocity(v, w, cPoint[i]), cNormal[i]);
    if (vn != 0) {
        // Sign convention confirmed: vn < -restitutionThreshold (0.5) -> bounce target
        // via cRestitution; vn > 0 -> rolling target via cRolling; else target 0.
        float target = vn < -restitutionThreshold ? cRestitution[i]
                     : (vn > 0 ? cRolling[i] : 0f);
        cNormalImpulse[i] = (target - vn) / (invMass + rotationalTerm);
        if (soft) cZeta[i] = DampingForRestitution(cRestitution[i]);  // soft path dead by default
    }
    cTarget[i] = InvInertiaWorld(rot, tensorRotation, invInertia, tangent);

// Substep × iteration loop (8 × 4)
for (int s = 0; s < substeps; s++) {
    for (int it = 0; it < iterations; it++) {
        for each contact:
            // recompute point velocity from current v/w
            // normal impulse with Softness(hertz, zeta, h) bias/mass/impulse scales
            // tangent impulse capped by cFriction[i] * |normalImpulse|
    }
    // advance position by Rotate() about the contact normal, re-probe DeepestDepth
}

// Commit
rb.position = pos; rb.rotation = rot;
rb.AddForce(deltaForce, velocityChange);   // velocity delta
rb.AddTorque(deltaTorque);                 // angular velocity delta
if (state.firstContactPending) {
    state.contactPoint = deepest contact point;
    state.contactNormal = deepest contact normal;
    state.bounceScale / rollingResistanceScale / surfaceRollingResistance = deepest contact;
    state.firstContactPending = false; state.touchedGround = true;
}
return count > 0;
```

Residual uncertainty: the exact split of `accForce`/`accTorque` gravity terms
and the softness `hertz`/`zeta` source values inside the iteration loop are
reconstructed from register flow, not verified against a reference. The
state-write order is confirmed: `word [state+0x14] = 0x100` (firstContactPending
false, touchedGround true), `bounceScale` at +0x24, `rollingResistanceScale` at
+0x28, `surfaceRollingResistance` at +0x2c, `contactSlipSpeed` at +0x30.

## `DiscGroundContact` — state machine

### `FixedUpdate` — lifted

```csharp
if (rb == null || rb.isKinematic || disc == null || !disc.active) { fire Left if onGround; return; }
if (ChainRig.OwnsStep(rb)) { fire Left if onGround; return; }
SurfaceMapper mapper = SurfaceMapper.Under(rb.position);
if (mapper != this.mapper) this.mapper = mapper;
if (mapper != null && !IgnoresTerrainOf(mapper)) {
    DiscProfile profile = DiscProfiles.For(moldType);
    IGroundShape shape = mapper.GroundShape;
    float moldMod = state != null ? state.moldModifier : 1.0f;
    solver = new DiscGroundSolver(profile, shape, mapper, moldMod);
    solver.restitutionScale = state.bounceScale * 0.25f;   // state+0x24 * 0.25 (confirmed)
    if (solver.Step(rb, state, Time.fixedDeltaTime)) {
        if (stepsOffGround < 3 && solver.contactSlipSpeed < 1.0f) { /* no Landed yet */ }
        else {
            Landed(contactPoint, contactNormal, slipSpeed, velocity);
            stepsOffGround = 0; onGround = true;
            Touching(contactPoint);
        }
    } else {
        stepsOffGround++;
        if (stepsOffGround >= 3 && onGround) { Left(); onGround = false; }
    }
}
```

### `BeginThrow` — outline

`ReleaseIgnored()` (restores `Physics.IgnoreCollision`), then iterates terrain
colliders and calls `Physics.IgnoreCollision(rb, collider)` for enabled, active
colliders — so PhysX does not fight the solver.

### `IgnoresTerrainOf(SurfaceMapper)` — outline

Returns true when the mapper's terrain collider is in the ignored-terrain set
built by `BeginThrow`.

### `AfterPhysicsSteps` — outline

Returns an iterator state object (`+0x10 = 0`, `+0x20 = this`); the coroutine
waits until physics has run, then `PushOut` runs. (The decompiled class also
carries a `_KeepCheckingIfInWater` iterator for water checks.)

## `DiscFlightBehaviour` ground handling

### `UpdateGroundBlend` — exact

```csharp
if (groundState == null) {
    groundBlend = max(0, groundBlend - h / 0.4f);   // static+0x00
} else {
    bool touched = groundState.touchedGround;       // byte +0x15
    groundState.touchedGround = false;
    if (touched) groundBlend = min(1, groundBlend + h / 0.03f);
    else groundBlend = max(0, groundBlend - h / 0.4f);
}
```

### `GroundResistance` — lifted

Gated by `groundBlend > 0` ([this+0x78]) and a non-null ground state ([this+0x70]).

```csharp
float scale = mass * |gravity| * state.surfaceRollingResistance      // state+0x2c
            * state.rollingResistanceScale * staticScale * 0.5f       // state+0x28
            * [this+0x28] * groundBlend;
if (staticFade > 0) scale *= clamp(1 - state.contactSlipSpeed / staticFade, 0, 1);
if (scale <= 0) return;
Vector3 w = rb.angularVelocity;
if (|w| <= 1e-4f) return;
// Spin-decay direction: cross(w, body-axis) through inertiaTensorRotation,
// inverse-rotated by rb.rotation, then applied as angular-velocity delta:
rb.angularVelocity = w - scale * h * normalizedCross;
```

This is the rolling/spin resistance driven by `DiscGroundContact` state, which
never exists on imported maps because the solver never runs.

## `SurfaceMapper` seams (for context)

- `Under(Vector3)`: iterates the static mapper list; returns the first mapper whose
  `Terrain.terrainData.size` bounds contain the point. (576 bytes, outline.)
- `Sample(worldPos, out friction, out softness, out rollingResistance)`: builds a
  cached `TerrainSurfaceMap` (`BuildSurfaceMap`), samples it, then overrides with
  `IceSheets.IsIceOnTop` (ice) or `SnowGround.BareAt` (snow) when applicable.
- `GroundShape`: returns `terrainShape` (`TerrainGroundShape`) or `groundShape`
  (`IceOverlayGroundShape`).
- `TerrainGroundShape.Height(x, z)`: `TerrainData.GetInterpolatedHeight((x-origin.x)*scaleX,
  (z-origin.z)*scaleZ) + heightOffset`. `Normal(x, z)`:
  `TerrainData.GetInterpolatedNormal` with the same local transform. Bilinear
  interpolation via Unity's heightfield — the reason a managed `IGroundShape`
  cannot be supplied from IL2CPP.

## Audio chain — exact (the metallic-sound cause)

`SurfaceType` enum: `Undefined 0, Grass 1, Rock 2, Dirt 3, Sand 4, ThickGrass 5,
Metal 6, Wood 7, Water 8, Leafs 9, Chains 10, BasketMetal 11`.

- `AudioDiscComponent.OnDiscCollisionEnter(Collision)` → `PlayCollisionSound` →
  `TryResolveSurface(collision, out Surface asset)`:
  1. If `collision.contacts` non-empty, direction = normalized
     `(contactPoint - transform.position)`; `Physics.Raycast` from position along
     that direction, distance `[disc+0x54]`, layer mask from a sub-object.
     **If the raycast hits, it returns `GetSurfaceAsset(7)` — `SurfaceType.Metal` —
     unconditionally, regardless of what was hit.** This is the metallic sound on
     imported maps: the downward raycast hits the ground `MeshCollider` (layer 0).
  2. Else, if `surfaceManager != null` and `TryGetSurfaceFromTag(gameObject.tag)`
     succeeds, return that asset.
  3. Else `DetectCurrentSurface(position)` (mapper `GetMainTexture` →
     `GetSurfaceAsset`) and return `[this+0x88]`.
- `AudioDiscComponent.OnGroundImpact(point, velocity, entityId)`: uses
  `get_CurrentGroundSurfaceType()` — returns `[this+0x88].surfaceType` if set,
  else **1 (Grass)** — then `TriggerCollisionSound`. It does **not** use tags.
- `AudioDiscComponent.NotifyGroundContactBegin(point)`: sets `[this+0x80] = 1`,
  records `Time.time`, calls `DetectCurrentSurface(point)`. Whoever calls it
  decides the current surface; on imported maps it never fires because
  `DiscGroundContact` (its caller on built-in courses) never runs.
- `AudioDiscComponent.OnGrassCollision(velocity, point)`: `GetSurfaceAsset(5)`
  (ThickGrass bank), cooldown-tracked, volume from a fade curve.
- `AudioDiscComponent.ResolveCollisionSurfaceType(Collision)`: tag lookup via
  `SurfaceTypeManager.TryGetSurfaceFromTag`, else `CurrentGroundSurfaceType`.
