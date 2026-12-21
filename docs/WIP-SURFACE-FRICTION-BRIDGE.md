# WIP: surface friction / surface effects for imported maps

Status: unfinished, parked here at the user's request on 2026-12-20. The player-visible
symptom ("the disc slides too far on imported maps") is still open; the game keeps its
existing behavior for now (no bridge, no probe, no manifest shipped).

This branch holds the whole surface-friction attempt so nothing is lost. It was never
verified in game beyond the diagnostic traces below, and it produced two player-visible
regressions (details below) that must be root-caused before any of it ships.

## What the task asked

Imported (GlideLine/Studio) courses give the disc too little friction - it slides too far.
Use the game's own per-surface friction values (grass, dirt, ...) and, ideally, the game's
own surface impact effects (dust cloud on dirt, grass kick, ...) by telling the game what
type of surface each collider is. Do not author new effects.

## What the investigation established (all verified in game with a temporary probe)

- The game resolves ground effects, surface audio and ground friction through
  `Dgm.SurfaceMapper`: `DiscEffectComponent.SpawnGroundEffect` / audio / the disc ground
  solver ask `SurfaceMapper.Under` for the mapper at a point, read the texture mix
  (`GetTextureMix` -> `GetMainTexture` -> `TryGetSurfaceEffect`) and play the effect prefab
  the matching `Dgm.Surface` asset carries.
- Every base-terrain `SurfaceMapper` on an imported map is suspended by
  `ImportedTerrainIsolation.SuspendMapper`, so `Under` answers null and none of that runs.
  The disc lands with no dust, no grass kick, and - because the suspended mapper also takes
  the disc's native ground solver (`DiscGroundContact` -> `DiscGroundSolver`) with it -
  PhysX alone decides how far the disc slides. Probe evidence:
  `DIAG surfaces (under-first): SurfaceMapper.Active count=0.`
- The game's own surface data (dumped from the installed game's Surface assets):
  - Grass: friction 1.400, softness 0.571, rolling 0.300, effect `GrassHitEffect`
  - Dirt: friction 1.000, softness 0.583, rolling 0.300, effect `GroundHitEffect` (dust)
  - Rock: friction 1.000, softness 0.400, rolling 0.300, effect `StoneHitEffect`
  - Leafs: friction 1.320, softness 0.696, rolling 0.300, effect `BeechLeafHitParticles`
  - `SurfaceMapper.GetSurfaceAsset(index)` maps indices 0,1 -> Grass; 2,3,4,6,7,10,11 ->
    Dirt; 5 -> Rock; 8 -> Leafs; 9 -> Grass.
- The disc's flight is a game-side sim, not free PhysX: a probe showed the disc's transform
  stopping at the "landing" point ~35 m above the ground (the sim was consulting the hidden
  base terrain's heightfield for ground heights). This is why the disc neither lands on the
  visible imported ground nor rolls: the whole ground-contact pipeline is missing on
  imported maps.
- The disc and the imported ground share Unity layer 0, and `DiscCollision.FixedUpdate`
  raycasts hit the disc's own collider first - a plain downward ray from the disc cannot see
  the ground below it.
- Plugin.cs only applies patch classes that carry a class-level `[HarmonyPatch]` (it filters
  `GetTypes()` on the attribute, then `PatchAll`). Method-level attributes on a plain static
  class are silently skipped - that cost one diagnostic cycle.

## What this branch contains

- `Runtime/Patches/ImportedSurfaceProbe.cs` - temporary, file-gated diagnostic probe
  (`surface-probe.txt` beside the plugin). Delete before any ship decision.
- `Runtime/ImportedSurfaceSupport.cs` - the bridge: classifies ground points into
  `Dgm.Surface.SurfaceType` from the course's surface plan (painted areas + path/road lines
  from the Studio document), resolves the game's `Surface` assets, and builds the ground
  height grid for the game's solver (from the ground mesh's vertices, or by probing the
  ground collider when the mesh cannot be read).
- `Runtime/ImportedGroundShape.cs` - an `IGroundShape` implementation over that grid, for the
  game's `DiscGroundSolver` (the generated interop carries `IGroundShape` as a class over
  `Il2CppObjectBase`, so this derives from it with the pointer ctor).
- `Runtime/Patches/ImportedSurfaceBridgePatch.cs` - the four seams: `Under` (answer the
  bridge mapper to the solver/effects/audio callers, null to the chase camera),
  `get_GroundShape` (hand the solver the imported grid), `Sample` (answer with the game's
  Surface values for the classified type), `GetTextureMix` (favour the texture index that
  resolves to the classified type so the game picks its own effect prefab).
- Wiring in `CourseScenePatch.cs` (prepare/reset), `ImportedTerrainIsolation.cs` (keep the
  bridge mapper registered), `ImportedGroundDistancePatch.cs` (don't re-suspend it).
- `Tools/ExportSurfacesManifest.cjs` - writes `surfaces-manifest.json` beside a map's scene
  bundle from the Studio document's ground.json (94 areas + 46 lines for Dellwood).
  Dellwood's map folder got one during testing; Thunder Hollow did not (its
  `_sandbox/thunder-unity` ground.json turned out to be stale Dellwood data).

## Verification state

- Build: clean, 0 warnings. Patches install (62 applied). The bridge prepares, the manifest
  loads, classification works (tee -> Grass, second basket -> ThickGrass), `Sample` answers
  with the game's values, `Under` returns the bridge mapper, and texture-mix answers fire.
- NOT verified: a completed throw with correct distance/landing, any spawned effect, or the
  solver running on the imported grid. The ground-shape build never succeeded in game.

## Known failures to root-cause first

1. `BuildGroundShape` throws `NullReferenceException` inside
   `Il2CppObjectBase.CreateGCHandle` when the bridge touches the ground object's mesh or
   collider (`TransformPoint` and `Collider.bounds` both fault this way on the imported
   scene's marshalled object). The mesh itself reads fine (66,049 verts, name `ground`).
   Until this is fixed the shape stays null, the solver door stays shut, and the bridge is
   inert for ground physics.
2. Player-visible regressions observed with an earlier build of this branch in game:
   - the player standing on top of a tree (hole 1 test), later above the hole 5 basket -
     the disc/player ending up on hidden base terrain heights;
   - the first throw off the tee going "insanely high", and a disc landing on top of a tree
     with the next throw starting from there.
   Both point at the disc's ground model resolving against the wrong surface (the hidden
   base terrain) somewhere the guards did not hold, most likely while the shape build fails
   but the mapper/effects paths are already bridged.
3. `CompatibilityCheck` raises a report-only coexistence error for a patch on
   `DiscGroundContact.FixedUpdate` (the probe's). Any future patch here must answer that
   check, per the probe-before-patch design in `Runtime/CompatibilityCheck.cs`.

## Suggested next steps

1. Root-cause the marshalling fault: read the ground grid via a path that does not box the
   imported scene's interop objects (e.g. copy vertices through the raw mesh pointer, or
   bake the height grid into `surfaces-manifest.json` at export time and skip runtime
   mesh access entirely - the manifest already travels beside the bundle).
2. Keep the solver door (`Under` -> DiscGroundContact) fully shut until the shape is proven:
   a null shape must mean the pre-bridge behavior exactly.
3. Re-verify with the probe on: landing height matches the visible ground, throw distance
   drops toward the course's par on Dellwood white hole 1 (74 m), and `GrassHitEffect` /
   `GroundHitEffect` spawn on contact.
4. Only then remove the probe, resolve the `CompatibilityCheck` entry, and run the
   consolidated acceptance pass.
