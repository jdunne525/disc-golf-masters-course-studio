# DiscGroundSolver — decompilation attempt (2026-12-30)

Recovered from the installed `GameAssembly.dll` (73 MB, IL2CPP) using Cpp2IL/LibCpp2IL
(`_sandbox/il2cppdump/Program.cs`) to resolve method RVAs, then Capstone disassembly of
the raw bytes (`_sandbox/il2cppdump/solver-current.txt`), with embedded float constants
resolved from the PE. RVAs below are for the current game build; an earlier dump
(`solver-bytes.txt`) differed in some bytes and was discarded.

Confidence: **exact** = small method, every constant and branch accounted for;
**outline** = structure and constants recovered, full line-by-line lift not attempted.

## Exact lifts

### `GroundContact.Friction(float surfaceFriction, float tiltDegrees, float moldModifier)`

```csharp
float t = Mathf.Clamp(tiltDegrees / 15f, 0f, 1f);
return (surfaceFriction - 0.5f * t) * moldModifier;
```

Friction falls linearly with tilt and saturates at **15°**: flat → full
`surfaceFriction * moldModifier`; ≥15° (edge-on included) → `(surfaceFriction - 0.5) *
moldModifier`. For grass (mu 1.4) that is 0.9 × moldModifier edge-on — a reduction, but
not the near-free roll a constant-deceleration model might assume. This is the
coefficient the impulse solver caps tangent impulses by, not a deceleration.

### `GroundContact.Restitution(float softness)`

```csharp
return 1f - softness;
```

Grass (softness 0.571) → **e = 0.429**; dirt (0.583) → 0.417; rock (0.400) → 0.600.
The plan's 0.25 fallback was wrong; use `1 - softness` (or the game's own static call).

### `DiscGroundSolver.Softness(float hertz, float zeta, float h, out float biasRate, out float massScale, out float impulseScale)`

```csharp
float w = hertz * 2f * MathF.PI;          // 6.2831855
float a = w * h;
float denom = a + 2f * zeta;
biasRate = w / denom;
float k = a * denom;
massScale = k / (k + 1f);
impulseScale = 1f / (k + 1f);
```

A standard spring-damper discretisation (bias/mass/impulse scales for the contact
correction in `StepInternal`).

### `DiscGroundSolver.DampingForRestitution(float restitution)`

```csharp
if (restitution <= 0.0001f) return 1f;
float e = MathF.Abs(Mathf.Min(restitution, 0.999f));
return -e / MathF.Sqrt(e * e + MathF.PI * MathF.PI);   // pi^2 = 9.8696
```

Returns a negative value for normal restitution; used inside `StepInternal` for the
damping term. Sign semantics in context not yet established.

## Outline lifts

### `Depth(Vector3 origin, Quaternion rotation)` — exact structure

Thin wrapper: packs origin/rotation into a `Vector3`/`Quaternion` pair and calls
`DeepestDepth` (the real penetration probe over the `IGroundShape`).

### `Step(Rigidbody, DiscGroundState, float dt)` — exact structure

Stopwatch timing wrapper around `StepInternal`: starts a `Stopwatch`, calls
`StepInternal`, stops it, and returns its bool. No physics of its own.

### `PushOut(Rigidbody)` — outline

Gets the rigidbody position/rotation, then:

- early-out if `depth <= slop * 1.5f + 0.05f` (profile field at +0x20);
- computes `DeepestDepth`; if the depth is below a global maximum (a static pair
  read at `[rcx+0x98]`, falling back to a solver field at +0x18), returns false;
- otherwise moves the rigidbody position by `normal * (depth - max)` and returns true.

### `ApplyImpulse` / `Rotate` / `GyroscopicStep` / `FindContacts` / `DeepestDepth`

Not lifted line-by-line. Recovered structure: `ApplyImpulse` applies a linear +
angular impulse through the world inertia tensor (`InertiaWorld`/`InvInertiaWorld`,
which share one native body); `Rotate` rotates a vector by an angle about an axis
(uses 57.29578, degrees→radians); `GyroscopicStep` is inertia/gyroscopic coupling
math (one 1.0 constant); `FindContacts` scans the disc's contact patch (uses 0.5,
1.0, 2.094395 ≈ 2π/3); `DeepestDepth` probes the ground shape for the deepest
penetration over the disc's contact points.

## `StepInternal` — structure only (8,704 bytes)

Not lifted. Call graph and constants recovered: it reads rigidbody position/rotation/
velocity/angular velocity, calls `DeepestDepth`, `FindContacts`, `GyroscopicStep`,
`DampingForRestitution`, `InertiaWorld`, and the `Softness` scales above; it iterates
over the solver's `substeps`/`iterations` with the `cPoint`/`cNormal`/`cFriction`/
`cTarget`/`cNormalImpulse`/`cTangentImpulse`/`cDepth`/`cRestitution`/`cRolling`/
`cZeta` contact arrays, using constants 1.5, 0.05, 0.3, 2π and 1.0. Reconstructing
this faithfully would take days of manual work with no source to check against, and
it still needs the native `IGroundShape` and the `DiscGroundContact` state machine —
see `plans/ground-friction-hard-grass.md` ("Why not rebuild the solver").

## Implications for the ground-friction plan

- Bounce: use `e = 1 - softness` (grass 0.429), not the 0.25 fallback.
- Rolling: the game's friction only drops by 0.5 (× moldModifier) once tilt ≥ 15°,
  so a velocity-space decel model must be calibrated in game rather than copied from
  the friction coefficient — the solver caps impulses, it does not apply `mu * g`.
- The softness spring (`biasRate`/`massScale`/`impulseScale`) is what makes hard
  hits deform rather than reflect cleanly; the plan's single first-contact reflection
  is a deliberate simplification of that.
