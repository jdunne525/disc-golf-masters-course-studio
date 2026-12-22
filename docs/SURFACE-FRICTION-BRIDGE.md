# Surface friction / surface effects for imported maps

Status: implemented and verified in game on 0.5.118 (Dellwood white, hole 1). This file
replaces the earlier parked-attempt notes (docs/WIP-SURFACE-FRICTION-BRIDGE.md in the
branch history); the investigation findings there still explain why the design looks
the way it does.

## What the task asked

Imported (GlideLine/Studio) courses give the disc too little friction - it slides too far.
Use the game's own per-surface friction values (grass, dirt, ...) and, ideally, the game's
own surface impact effects (dust cloud on dirt, grass kick, ...) by telling the game what
type of surface each collider is. Do not author new effects.

## What the game does (established by probing the installed game)

- The game resolves ground effects, surface audio and ground friction through
  `Dgm.SurfaceMapper`: `DiscEffectComponent.SpawnGroundEffect` / audio / the disc ground
  solver ask `SurfaceMapper.Under` for the mapper at a point, read the texture mix
  (`GetTextureMix` -> `GetMainTexture` -> `TryGetSurfaceEffect`) and play the effect prefab
  the matching `Dgm.Surface` asset carries.
- Every base-terrain `SurfaceMapper` on an imported map is suspended by
  `ImportedTerrainIsolation.SuspendMapper`, so `Under` answers null and none of that runs.
  The disc lands with no dust, no grass kick, and - because the game's ground friction runs
  through the suspended mapper's disc ground solver (`DiscGroundContact` ->
  `DiscGroundSolver`) - PhysX alone decides how far the disc slides.
- The game's own surface data (Surface assets in the installed base course):
  - Grass: friction 1.400, softness 0.571, rolling 0.300, effect `GrassHitEffect`
  - Dirt: friction 1.000, softness 0.583, rolling 0.300, effect `GroundHitEffect` (dust)
  - Rock: friction 1.000, softness 0.400, rolling 0.300, effect `StoneHitEffect`
  - Leafs: friction 1.320, softness 0.696, rolling 0.300, effect `BeechLeafHitParticles`

## Why the ground solver stays out of it

The disc ground solver contacts the world through the mapper's native `IGroundShape`, and
neither route to a shape works on this game's interop:

- A managed `IGroundShape` subclass is never callable from native code: generated interop
  types wrap native objects, and `Il2CppObjectBase.CreateGCHandle` throws on a null native
  pointer, so constructing one faults before any native call.
- Standing a replacement Unity `Terrain` up for the game's native `TerrainGroundShape`
  needs `TerrainData` construction: this build's generated `TerrainData` carries no
  constructor and its `heightmapResolution`/`size` properties are read-only.
- Adding the game's `SurfaceMapper` component from code does not work either (its native
  `Awake` dereferences serialized state a bare component lacks - see PORTING_GUIDE.md).

So the bridge never hands the solver a mapper: the `Under` patch answers `null` to
`DiscGroundContact` and to the chase-camera probe, always. An earlier build that answered
the disc's ground contact put discs - and players - on the hidden base terrain's
heightfield (treetops, mid-air landings); that door stays shut.

## What ships instead

- `Runtime/ImportedSurfaceSupport.cs` - the bridge. Adopts one suspended base mapper
  (left suspended - enabling it would re-register the hidden heightfield), loads the
  course's surface plan (`surfaces-manifest.json` beside the scene bundle), classifies
  world points into `Dgm.Surface.SurfaceType` (path/road corridors over painted areas
  over a grass default), and exposes the game's own `Surface` assets.
- `Runtime/Patches/ImportedSurfaceBridgePatch.cs` - the seams:
  - `Under`: answers the bridge mapper to the effects, audio and dirt-trail callers, and
    null to `DiscGroundContact` and `PhysicsChaseWorld`.
  - `Sample`: answers with the game's Surface values for the classified type.
  - `GetTextureMix`: favours the texture index that resolves to the classified type, so
    the game selects its own effect prefab for the surface.
  - `DiscCollision.FixedUpdate`: per-physics-step friction and effects (below). This is
    the same seam the foliage interaction proved fires every step on this IL2CPP build.
- `Runtime/ImportedSurfaceFriction.cs` - the player-visible fix. While a thrown disc is
  grounded on the map's own ground colliders (downward ray, upward-facing support), it
  applies the game's Surface friction for the classified surface as a Coulomb deceleration
  `a = mu * g` opposing the horizontal velocity, and hands the contact to the game's own
  `DiscEffectComponent.SpawnGroundEffect` (the game's own cooldown, minimum impact
  velocity and prefab selection decide what plays). All values are the game's; no new
  effect or physics constant is authored. Failures fall back to the pre-bridge
  PhysX-only behaviour exactly.
- `Tools/ExportSurfacesManifest.cjs` - writes `surfaces-manifest.json` (schemaVersion 2)
  beside a map's scene bundle from the scene-side `ground.json`: painted areas and
  path/road lines converted to world metres at export time, so the loader reads world
  coordinates directly and the canvas chirality cannot leak into classification.
  `Tools/ImportStudioCourse.ps1` runs it whenever generated scene data exists.

## In-game verification (0.5.118, Dellwood white hole 1, TechDisc game-controls swing)

- The manifest loads (94 painted areas, 46 path/road lines) and classification answers
  the tee and basket as Grass.
- A 53 mph drive from the tee lands **71.7 m** out on a 74 m par 3 (pre-bridge the disc
  slid far past), comes to rest on the visible ground
  (`support=imported:DellwoodGround@Y=10.7`), and the player walks to that lie - no
  treetop or mid-air placement.
- The log shows the friction applied with the game's own value
  (`Surface friction 1.40 ... a = mu*g = 13.73 m/s^2`) and the game's own
  `SpawnGroundEffect` asked for its Grass effect at the contact (impact 6.26 m/s over the
  game's 3.00 m/s minimum); the game's `GetTextureMix` answered Grass at the contact
  point through the bridge.

Not yet covered: a visual capture of the grass-kick/dust particles (the pipeline provably
runs - `SpawnGroundEffect` completes and the game's mix resolves to Grass - but no
screenshot caught the burst), non-grass surface feels (dirt/rock landings), and surface
*audio* on the imported ground (the game's audio trigger rides its own ground-contact
path; the mainline audio fallback patch keeps the mapper safe for it). Fold these into
the next consolidated acceptance pass.