# GlideLine Studio course import process

This document describes exactly how the **Thunder Hollow** course was imported from a GlideLine
Studio course document, and what it would take to import a *different* Studio course with the
current code. It is written for the state of the repository as it stands now (commit `9614635`,
`X0.(main).105`). Generalizing the pipeline into a turnkey "import any Studio course" tool is
deferred; this note is the honest inventory of what exists, what is hardcoded, and what extra work
a second course would need.

## The shape of the import

A Studio course becomes an in-game map through five stages:

1. **Document → data files.** A Node script reads the Studio `.dgcourse` document and emits the
   geometry/colour data the Unity builder consumes.
1b. **Document → Studio's exact tree meshes.** A headless browser grows every course tree through
   Studio's own `create3dTree` code path and exports the near-detail meshes, textures and a per-tree
   manifest (`Tools/ExportStudioTrees`).
2. **Data files → Unity scene + asset bundle.** A C# Unity builder constructs the terrain, trees,
   ground, scenery and tee furniture, saves a `.unity` scene, and builds an AssetBundle. When the
   Studio tree export is present the builder instantiates Studio's own meshes instead of the
   classic look-alike shapes.
3. **Scene + bundle → installed map package.** The bundle, the tree manifest, the course JSON and a
   card image are placed under the loader's plugin data folder.
4. **Loader runtime → in-game round.** The BepInEx loader loads the bundle, places the holes, spawns
   the player, repairs rendering, and (since `.105`) builds foliage-slowdown volumes from the tree
   manifest.

Stages 1 and 1b produce the data; stage 2 turns it into everything visual and geometric. Stage 3 is
file placement. Stage 4 is the runtime that makes it playable.

---

## Stage 1 — Document → data files (generalizes)

Tool: `Tools/UnitySceneBuild/gen-unity-data.cjs`

```
node Tools/UnitySceneBuild/gen-unity-data.cjs <courseDocument.json> <outputDirectory>
```

- **Input:** any GlideLine Studio `.dgcourse` document (Thunder Hollow's is
  `maps/thunder-hollow.dgcourse (1).json`, ~8.2 MB).
- **Output directory** receives:
  - `terrain.json` — heightmap grid (Thunder Hollow: 257×257) in metres, plus size and height range.
  - `trees.json` — every tree in metres with `{x, z, height, radius, color, type, rotY}`
    (Thunder Hollow: 1122 trees; types `deciduous` / `conifer` / `bush`).
  - `ground.json` — ground-bake inputs: plan bounds and area polygons with their colours.
  - `scenery.json` — structure footprints (wall/roof colours, heights) and amenity marks.
  - `holes.json` — the 18 tees/baskets with yaw and positions.
  - `background.jpg` — the card/backdrop image.

This step is **course-agnostic by design**: it takes the document path and output directory as
arguments and contains no Thunder Hollow specifics. It will run against a different Studio course
provided that course uses the same Studio export schema (same tree/terrain/hole field names).

> Caveat: the Studio document schema is not versioned or validated here. A course exported by a
> different Studio version, or one with unusual tree types or a different canvas convention, may
> produce data the builder mis-reads. The validators in Stage 5 are the safety net.

---

## Stage 1b — Studio's exact tree meshes (headless export)

Tool: `Tools/ExportStudioTrees` (see its README for setup and arguments)

```
node Tools\ExportStudioTrees\serve-doc.cjs "maps\thunder-hollow.dgcourse (1).json"   # + vite on 5199
node Tools\ExportStudioTrees\run-export.cjs
```

A headless Chromium grows all 1122 course trees through Studio's real `create3dTree` path
(`@dgreenheck/ez-tree`) and writes, per unique tree proto (Thunder Hollow: 117 protos):
`tree_N_{bark,leaves}.obj` (positions, normals, UVs), the 12 runtime textures as vertically
flipped PNGs into the Unity project's `Assets/Data/studio-trees/textures/`, and
`studio-tree-export/manifest.json` mapping every course tree to its proto, tint, height, spread and
lean. The run cross-checks its OBJ writer against three's `GLTFExporter` + `Tools/GlbToObj.cjs`
before writing the manifest.

The builder consumes the manifest when present (`ThunderHollow: trees use Studio's exported meshes`)
and falls back to the classic `StudioTreeKit` shapes when absent. Visual scale follows the manifest;
colliders, `tree-dump.json` and the runtime tree manifest keep the Stage 1 `trees.json` numbers, so
the Stage 5 validators are unaffected. Known fidelity limits (leaf `onBeforeCompile` tint, no LOD
ladder, unwired bark AO) are listed in `Tools/ExportStudioTrees/README.md`.

---

## Stage 2 — Data files → Unity scene + bundle (Thunder-specific)

Tool: `Tools/UnitySceneBuild/ThunderHollowBuilder.cs`, run headless through Unity:

```
Unity.exe -batchmode -nographics -projectPath <unity-project> \
  -executeMethod ThunderHollowBuilder.Run -logFile <log> -quit
```

The builder reads `Assets/Data/{terrain,trees,ground,scenery,holes}.json`, constructs the scene, and
writes:

- `Assets/Scenes/ThunderHollow.unity` — the scene.
- `build/scene` — the AssetBundle (`assetBundleName = "scene"`, `assetNames = { ScenePath }`).
- `Assets/Data/trees-manifest.json` — `{x, z, y, h, t}` per tree, written beside the data so the
  runtime can read it as a plain file (streamed scene bundles refuse `LoadAsset`).
- `build/tree-dump.json` — computed tree positions, used only by the validators.

**What is hardcoded to Thunder Hollow here:**

| Item | Value | Where |
| --- | --- | --- |
| Scene asset path | `Assets/Scenes/ThunderHollow.unity` | `ThunderHollowBuilder.cs` `ScenePath` |
| Class / log names | `ThunderHollowBuilder`, `"ThunderHollow: …"` | throughout |
| GameObject names | `ThunderHollowTerrain`, `ThunderHollowTrees`, `ThunderHollowTeeFurniture` | builder |
| Bundle name | `scene` | `AssetBundleBuild.assetBundleName` |
| Sun azimuth | `-250°` (mirrored with the scene) | builder |
| Mirror axis | about **X** (engine handedness) | builder + validators |

The *geometry logic* (terrain sampling, tree construction from Studio's ez-tree species, ground
bake, scenery, tee furniture in metres) reads the JSON and is therefore data-driven — but the class
name, scene path, GameObject names and mirror/sun constants are Thunder Hollow literals. A second
course needs either a parameterized builder or a duplicated/renamed one.

> Build pitfall (recorded in the runbook): `BuildPipeline.BuildAssetBundles` success is reported from
> `File.Exists`, so a **stale** `build/scene` from a failed build silently passes and gets deployed.
> Always `rm -f build/scene build/scene.manifest build.manifest` before rebuilding.

> Bundle pitfall: keep the streamed scene bundle's `assetNames` to the scene only. Adding the tree
> manifest to `assetNames` makes the bundle build produce no `scene` file; the manifest ships as a
> plain file beside the bundle instead.

---

## Stage 3 — Assemble and install the map package (manual today)

The installed layout under the loader's plugin data folder
(`BepInEx/plugins/CustomCourseLoader/`) is:

```
Courses/<id>.json          loader-format course definition (schemaVersion 2)
Courses/<id>-card.png      card image
Maps/<id>-map/scene.bundle        the AssetBundle
Maps/<id>-map/trees-manifest.json the tree manifest (plain file)
```

**The course JSON is hand-assembled, not generated.** There is no script that turns the Studio
document into the loader-format `Courses/<id>.json`. The Thunder Hollow file was reconstructed from
the `_sandbox/pkg-test` backup. Its required fields (from `Domain/CourseDefinition.cs`):

- `schemaVersion` — must be `1` or `2` (the loader rejects anything else with
  `Unsupported schemaVersion`). **This is the field most often broken by hand-editing.**
- `id`, `name`, `baseCourse` (e.g. `MinokaSprings`), `baseLayout`, `description`,
  `courseCardImage`, `autoLayout`, `waterLandingClearanceMeters`.
- `holes[]` — per hole: `par`, `lengthMeters`, `pinVariant`, `teeVariant`, `teeYawDegrees`,
  `basketYawDegrees`, `teeEnabled`, `cardEnabled`, `basketEnabled`, `shotLimit`, `obZones`,
  `mapTeePosition`, `mapBasketPosition`.
- `mapScene` — `{ scenePath, bundlePath, dependencyBundlePaths }`.
- `mapWorldBounds` — `{ minX, maxX, minZ, maxZ, groundY }`.
- `mapLighting` — rendering/physics flags. Since `.105` this must include
  `experimentalFoliageInteractions: true` for the foliage slowdown to run.

The record's runtime `CourseLayout` is cloned from a base course layout matched by `baseCourse` /
`baseLayout` (`Services/CourseRegistry.cs`), so `baseCourse` must name a real game course
(`MinokaSprings`, `CanonPark`, …) for the layout — and therefore the autostart swap — to resolve.

---

## Stage 4 — Runtime (partly hardcoded)

The loader runtime is mostly generic, but a few literals are Thunder Hollow:

| Hardcoded item | Where | Effect on a second course |
| --- | --- | --- |
| Tree manifest path `Maps/thunder-hollow-map/trees-manifest.json` | `ImportedFoliageInteraction.AddFromManifest` | Foliage slowdown reads the wrong/missing file |
| Scene-name checks `"ThunderHollowTeeFurniture"` | `CourseScenePatch.cs` | Tee-furniture rotation misses the new scene |
| Autostart gate `autostart-thunder.txt` and id match `"thunder-hollow"` | `Services/CourseRegistry.Selection.cs` (3 places) | Gate/swap only targets Thunder Hollow |

The foliage slowdown itself (`.105`) is **data-driven and reusable**: `AddFromManifest()` builds
ellipsoid volumes per tree from the manifest and decelerates the disc (0.82× per 0.2 s) when its
swept segment enters a volume, with canopy colliders kept as triggers so discs pass through rather
than bouncing. Only the manifest *path* is hardcoded.

---

## Stage 5 — Validation (generalizes)

Two validators must pass before a course is considered correct. Both are already course-parameterized
(they take the document, data files, installed course JSON, mirror axis and hole number as arguments):

```
node Tools/VerifyGlideLineHoles.cjs <document> <installed-course.json> <trees.json>
node Tools/VerifyWorldMapping.cjs <document> <trees.json> <holes.json> <scenery.json> \
  <installed-course.json> <mirror-axis> <hole-number> <tree-dump.json>
```

- `VerifyGlideLineHoles` checks every hole and all trees against the Studio document
  (Thunder Hollow: 1122 trees, worst plan offset 0.0070 m).
- `VerifyWorldMapping` checks the mirror/chirality (Thunder Hollow mirrors about **x**) and that the
  bundle tree dump agrees with the data files.

These catch placement and chirality mistakes on a new course. They do **not** check visuals.

---

## What importing a different course actually requires

### If the new course uses the same Studio export schema

1. **Run Stage 1** — `gen-unity-data.cjs` on the new document. No code change.
2. **Stage 2** — duplicate or parameterize `ThunderHollowBuilder` (rename the class, scene path,
   GameObject names; confirm the mirror axis and sun angle for the new course's orientation).
3. **Stage 3** — hand-assemble `Courses/<id>.json` in loader format (schemaVersion 2), set
   `baseCourse` to a real game course, include `mapScene` / `mapWorldBounds` / `mapLighting` with
   `experimentalFoliageInteractions: true`. Place the bundle and manifest under `Maps/<id>-map/`.
4. **Stage 4** — point the manifest path, scene-name checks and autostart gate at the new course id
   (or generalize them).
5. **Stage 5** — run both validators with the new course's mirror axis and hole count.

### Per-course risks that are not just plumbing

- **Terrain resolution / canvas size.** The builder assumes a heightmap grid and metre scale; a
  course with a different canvas, grid (Studio uses 13 ft) or terrain resolution may sample wrongly.
- **Chirality / mirror axis.** Thunder Hollow mirrors about X for the engine's handedness. A new
  course may need a different axis or none. `VerifyWorldMapping` is the check; do not assume.
- **Tree species and atlases.** The builder uses Studio's ez-tree species atlases and bark photos.
  Tree types or palettes outside what has been imported will degrade visually.
- **Hole / tee / basket variants.** The pin/tee variant movement was tuned for Thunder Hollow's
  variant set; a course with different variants needs its mapping checked.
- **Course JSON assembly is manual.** No script generates the loader-format JSON; this is the most
  error-prone step (the `schemaVersion` field in particular).

### Bottom line

It is **not** just "run an import." The data-extraction half (Stage 1) and the validators (Stage 5)
generalize. The builder (Stage 2), the course-JSON assembly (Stage 3), and a handful of runtime
literals (Stage 4) are Thunder Hollow-specific and need parameterization or duplication. For a single
additional course the practical path is: run Stage 1, duplicate/rename the builder, hand-write the
course JSON, swap the hardcoded ids/paths, and validate with both scripts. Generalizing all of this
into one reusable pipeline is the larger piece of work deferred to later.

---

## Known environment constraints (affect any in-game verification)

- The imported scene marshals **zero roots** to managed code on this build, so scene-enumeration
  approaches (renderer scans, foliage cloning) cannot see the baked trees. The manifest-driven
  foliage volumes exist precisely to work around this.
- Keyboard throw automation is blocked, so the foliage slowdown's *in-game* trigger (a real throw
  through a crown) is not empirically verified; the mechanism is wired and the volumes are built for
  all 1122 trees, and the swept-segment ray-vs-ellipsoid detection is sound by construction.
- The game self-updates; interop stubs are regenerated per metadata version. Interop type mismatches
  are a recurring compile wall (e.g. `System.Type` vs `Il2CppSystem.Type`, missing constructors).