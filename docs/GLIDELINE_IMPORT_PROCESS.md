# GlideLine Studio course import process

This document describes how a GlideLine Studio course document becomes an in-game map today, what a
second course needs with the current code, and where the pieces live. It is written for the state
of the repository as it stands now (commit `5957f00`, `X0.(main).129`). The previous revision was
pinned to `.105`; everything that changed since (the course library, the Studio tree-mesh export as
the primary tree path, path/road overlays, hole signs, underbrush, fairway grass, the generalized
autostart gate) is folded in below.

The forward-looking plan — what to change so someone can import *any* Studio course through Course
Studio alone — is `plans/glideline-any-course-import.md`. This document is the honest inventory of
what exists now.

## The shape of the import

A Studio course becomes an in-game map through six stages:

1. **Document → Studio's public assets.** A Node script copies the texture scans, sign graphics,
   sky plates and ez models from a local GlideLine Studio checkout into the Unity project
   (`Tools/ImportGlideLineAssets.cjs`).
1b. **Document → data files.** A Node script reads the Studio `.dgcourse` document and emits the
   geometry/colour data the Unity builder consumes (`Tools/UnitySceneBuild/gen-unity-data.cjs`). With
   `--layout-file <plan>` the hole plan decides which holes the world carries and which Studio hole
   each one plays, so `holes.json` describes the holes actually played.
1c. **Document → Studio's exact tree meshes.** A headless browser grows every course tree through
   Studio's own `create3dTree` code path and exports the near-detail meshes, textures and a
   per-tree manifest (`Tools/ExportStudioTrees`).
2. **Data files → Unity scene + asset bundle.** A C# Unity builder constructs the terrain, trees,
   ground, path/road overlays, underbrush, fairway grass, scenery, tee furniture and hole signs,
   saves a `.unity` scene, and builds an AssetBundle (`Tools/UnitySceneBuild/ThunderHollowBuilder.cs`).
3. **Scene + bundle → installed map package.** The bundle, the tree manifest, the course JSON and a
   card image are placed in the player's **course library** (see stage 3 below).
4. **Loader runtime → in-game round.** The BepInEx loader loads the bundle, places the holes,
   spawns the player, repairs rendering, and builds foliage-slowdown volumes from the map's tree
   manifest.
5. **Validation.** Two parameterized validators check placement and chirality against the document.

Stages 1, 1b and 5 are course-agnostic and run against any Studio document with the standard export
schema today. Stage 1c is parameterized by arguments. Stages 2 and 3 are Thunder-Hollow-specific in
named constants and manual assembly; stage 4 is generic apart from two literals.

---

## Stage 1 — Document → Studio's public assets

Tool: `Tools/ImportGlideLineAssets.cjs`

```
node Tools/ImportGlideLineAssets.cjs [studioRoot] [unityAssetsDir] [courseDocument]
```

- **Source of every model and texture:** a local checkout of the GlideLine Studio repo
  (`G:\work\git\GlideLine` by default), specifically its `public/` tree — the ground colour/normal
  scan sheets, building siding/roofing scans (`board`, `brick`, `clay`, `lap`, `metal`,
  `roofmetal`, `shakes`, `shingles`, `slate`, `stone`, `stucco`), sign graphics (`classic`,
  `fieldguide`, `openview`, `trailhead`), sky plates, backdrop plates, the chainlink fence texture,
  and the ez grass/flower models. Every copied file is one Studio publishes in its `public/` tree,
  byte for byte.
- **Destination:** `<unity project>/Assets/Data`, under git-ignored paths. Nothing from `public/`
  is ever committed to this repository.
- The script also re-runs `gen-unity-data.cjs` afterwards, so ground/tree colours come from the
  document's own `style` and `style.look3d` blocks.

**Licensing:** GlideLine Studio is AGPL-3.0, and `public/ez` and `public/ground/SOURCES.md` carry
their own notices. Anything pulled from Studio into a distributable bundle is derivative work; see
`docs/PORTING_GUIDE.md` and `THIRD_PARTY_NOTICES.md` for the attribution requirements.

---

## Stage 1b — Document → data files (generalizes, verified on two courses)

Tool: `Tools/UnitySceneBuild/gen-unity-data.cjs`

```
node Tools/UnitySceneBuild/gen-unity-data.cjs <courseDocument.json> <outputDirectory>
```

- **Input:** any GlideLine Studio `.dgcourse` document using the standard export schema.
- **Output directory** receives:
  - `terrain.json` — heightmap grid (always resampled to 257×257) in metres, plus size and height
    range. The document's `terrainHeights` may be any grid spacing (Thunder Hollow: 13 ft, Dellwood:
    20 ft) and any density; the script samples bilinearly with nearest-cell fallback.
  - `trees.json` — every tree in metres with `{x, z, height, radius, color, type, rotY}`. Crown
    colours are Studio's own `look3d.treeMix` (or the script's autumn-mix default) picked per tree
    from a seed over the item id, matching Studio's `foliageTint`.
  - `ground.json` — ground-bake inputs: plan bounds, area polygons (all `area` kinds, with Studio's
    per-kind default colours under the course's own `style` colours), path/road/stream lines, and
    the document's painted `groundPaint` squares.
  - `scenery.json` — structure footprints (wall/roof colours, heights) and amenity marks.
  - `holes.json` — per-hole tee position and yaw, basket pairing filtered to the active layout's
    tee level and pin position, and the fairway corridor (throw line widened by half the hole's
    fairway width) for the builder's grass override.
  - `background.jpg` — the document's embedded site photo, decoded.

This step is **course-agnostic by design**: it takes the document path and output directory as
arguments and contains no course specifics. It has been run clean on both courses in `maps/`:

| | Thunder Hollow | Canyons at Dellwood |
| --- | --- | --- |
| Document size | 8.4 MB | 4.4 MB |
| Canvas / grid | 2002×1794 ft, 13 ft grid | 3200×1540 ft, 20 ft grid |
| Terrain height samples | dense grid | 12 557 sparse samples |
| Trees in `items` | 1 122 | 160 (93 deciduous, 47 conifer, 20 bush) |
| Areas / lines | baked | 94 areas, 46 lines |
| Structures / amenities | baked | 151 structures, 5 amenities |
| Holes with tee+basket in active layout | 18 | 18 |
| Background photo | decoded | decoded (2.9 MB JPEG) |

> Caveat: the Studio document schema is not versioned or validated here. A course exported by a
> different Studio version, or one with unusual tree types or a different canvas convention, may
> produce data the builder mis-reads. The validators in stage 5 are the safety net.

---

## Stage 1c — Studio's exact tree meshes (headless export)

Tool: `Tools/ExportStudioTrees` (see its README for setup and arguments)

```
node Tools\ExportStudioTrees\serve-doc.cjs "<course document>"        # + vite on 5199 in the Studio repo
node Tools\ExportStudioTrees\run-export.cjs --doc "<course document>" --unity <project> --glideline <studio repo>
```

`Tools/ImportStudioCourse.ps1` runs this export by default, before the data stage - gen-unity-data
appends the manifest's trees to `trees.json` one-to-one and the builder refuses a manifest and a
`trees.json` that disagree - and starts the two dev servers it needs when nothing answers on their
ports, stopping them again afterwards when it started them. `-SkipTreeExport` remains as an explicit
opt-out; the log says its result does not match a course built with Studio trees, because the
look-alikes the builder then places are flat crowns on bare cylinders and the measured forest area
of the document simply is not there.

A headless Chromium grows all course trees through Studio's real `create3dTree` path
(`@dgreenheck/ez-tree`) and writes, per unique tree proto (Thunder Hollow: 117 protos):
`tree_N_{bark,leaves}.obj` (positions, normals, UVs), the 12 runtime textures as vertically
flipped PNGs into the Unity project's `Assets/Data/studio-trees/textures/`, and
`studio-tree-export/manifest.json` mapping every course tree (and its underbrush spots) to its
proto, tint, height, spread and lean. On lidar-surveyed courses the manifest also carries the
survey's measured trees (`src: "lidar"`) that no drawn item names — `gen-unity-data.cjs` folds
those into `trees.json` so the built scene gets the real forest, not just the hand-placed trees.
The run cross-checks its OBJ writer against three's `GLTFExporter` + `Tools/GlbToObj.cjs` before
writing the manifest.

All four paths are arguments (`--doc`, `--unity`, `--glideline`, `--chromium`); nothing here is
Thunder Hollow-specific in code, only in defaults. **It requires a working local GlideLine Studio
checkout** (`npm install` + Playwright + esbuild in that repo) — this is the one stage that cannot
run from the Course Studio release alone today.

The builder consumes the manifest when present (`ThunderHollow: trees use Studio's exported meshes`)
and falls back to the classic `StudioTreeKit` shapes when absent. Visual scale follows the manifest;
colliders, `tree-dump.json` and the runtime tree manifest keep the stage-1b `trees.json` numbers,
so the validators are unaffected. Known fidelity limits (leaf `onBeforeCompile` tint, no LOD ladder,
unwired bark AO) are listed in `Tools/ExportStudioTrees/README.md`.

---

## Stage 2 — Data files → Unity scene + bundle (parameterized per course)

Tool: `Tools/UnitySceneBuild/ThunderHollowBuilder.cs` (the class name stays for the documented
`-executeMethod` entry point), run headless through Unity:

```
Unity.exe -batchmode -nographics -projectPath <unity-project> \
  -executeMethod ThunderHollowBuilder.Run -logFile <log> -quit
```

The builder reads `Assets/Data/{terrain,trees,ground,scenery,holes}.json` and the Studio tree
export, constructs the scene, and writes:

- `Assets/Scenes/ThunderHollow.unity` — the scene.
- `build/scene` — the AssetBundle (`assetBundleName = "scene"`, `assetNames = { ScenePath }`).
- `Assets/Data/trees-manifest.json` — `{x, z, y, h, t}` per tree, written beside the data so the
  runtime can read it as a plain file (streamed scene bundles refuse `LoadAsset`).
- `build/tree-dump.json` — computed tree positions, used only by the validators.

Beyond terrain, trees and ground, the current builder also produces: path/road ribbon overlays with
Studio's scan tiles, instanced cutout underbrush bushes, fairway grass override (tall grass region
replaced by mown tufts and weeds along each hole's corridor), tee pads, HOLE signs on Studio's sign
model, and scenery structures from `scenery.json`.

**What the builder takes from `course-build.json`** (written by `gen-unity-data.cjs` beside the
scene data; absent means the Thunder Hollow defaults, so the historic flow is unchanged):

| Item | Source | Where |
| --- | --- | --- |
| Course id → GameObject prefix and owned `Assets/<courseId>/` folder | `--course-id` or the document name | builder `CourseBuildConfig.courseId` |
| Scene asset path | `Assets/Scenes/<sceneId>.unity` | builder `ScenePath` |
| Sun azimuth / elevation | the document's `style.sunAngle` / `style.sunHeight` (`look3d.sunFrom` fallback) | `gen-unity-data.cjs` → builder leaf-shader setup |
| Mirror axis | `x` only; anything else is refused loudly | builder + validators + loader placement all mirror about X |
| Bundle name | `scene` (unchanged) | `AssetBundleBuild.assetBundleName` |

The *geometry logic* (terrain sampling, tree construction from Studio's exported meshes, ground
bake, overlays, scenery, tee furniture in metres) reads the JSON and is data-driven. Thunder Hollow
was rebuilt headless with the parameterized builder and re-validated (1 122 trees, mirror x, both
validators pass), so the second-course path is the same code path, not a fork.

> Build pitfall (recorded in the runbook): `BuildPipeline.BuildAssetBundles` success is reported from
> `File.Exists`, so a **stale** `build/scene` from a failed build silently passes and gets deployed.
> Always `rm -f build/scene build/scene.manifest build.manifest` before rebuilding.

> Bundle pitfall: keep the streamed scene bundle's `assetNames` to the scene only. Adding the tree
> manifest to `assetNames` makes the bundle build produce no `scene` file; the manifest ships as a
> plain file beside the bundle instead.

---

## Stage 3 — Assemble and install the map package

**One command runs the creator chain.** `Tools/ImportStudioCourse.ps1 -DocumentPath <course.dgcourse>
-BaseCourse <game course> [-CourseId <id>] [-Id <course id>] [-LayoutFile <hole plan>]` runs the document probe, the Studio
tree export (stage 2, with its dev servers started and stopped by the script), the Studio asset
store (see `Tools/VendorStudioAssets.ps1`) and the asset import and data regeneration, the Unity
scene build, `Tools/UnitySceneBuild/gen-course-json.cjs` (one loader-format
record per document; a multi-layout document merges into a single course whose `layouts` array
carries the variants - see `docs/COURSE_FORMAT.md#course-layouts` - with provenance) and both
validators, reporting each stage. `-LayoutFile` is the `Tools/CourseLayouts.cjs` hole plan (schema
version 2): it goes to `gen-unity-data.cjs` as well, because `holes.json` drives the builder's fairway
grass and tee furniture, so the built scene carries furniture for the holes actually played rather than
the document's full list. When the tree
harness or Unity is missing it prints the hand-off command instead of failing silently. Creators set
up the layer once with `Tools/Setup-CourseStudioCreator.ps1 -PluginRoot <plugin folder>`.
`--split-layouts` keeps the older one-record-per-layout emission, and `-Id` writes the loader
course id into the JSON and its `Maps/<id>-map` bundle folder, so one document can be built under
 a second id - a pipeline test that must not touch the installed course.

The tree export page reads the woods through Studio's own library, so it follows the shape Studio
hands back rather than an older one: `three/woods createWoods` returns the woods **group** now
(`forest.group`, with `userData.spots` on it), where an earlier build returned the `Forest` wrapper
and the page read `woods.group.userData.spots`. `Tools/ExportStudioTrees/export-trees.html` takes
whichever shape answers; reading only the wrapper makes the export die with
`forest plan: TypeError: Cannot read properties of undefined (reading 'userData')`, which loses the
measured and woods-grown trees - the ones a forest course is mostly made of - and leaves a stale
`studio-tree-export/manifest.json` beside the project for the next build to join.

The course JSON is **generated, not hand-assembled**: `gen-course-json.cjs` writes
`schemaVersion 2` records with document-direct positions, terrain-sampled heights, dogleg playing
distances and the proven `mapLighting` block. Its required fields (from
`Domain/CourseDefinition.cs`):

Since `X0.(main).115` player content lives in the **course library**: a folder outside the game and
mod folders, named by `course-library.txt` beside the plugin dll (default
`C:\Games\DiscGolfMasters_Courses`, or `Documents\Disc Golf Masters Courses`; with no pointer,
content stays in `BepInEx/plugins/CustomCourseLoader/` as before — see the player guide's "Where
your custom courses and maps live"). The installed layout is:

```
<library>/Courses/<id>.json          loader-format course definition (schemaVersion 2)
<library>/Courses/<id>-card.png      card image
<library>/Maps/<id>-map/scene.bundle        the AssetBundle
<library>/Maps/<id>-map/trees-manifest.json the tree manifest (plain file)
<library>/Maps/<id>-map/water-manifest.json  the water outlines (plain file, optional)
```

The scene builder drapes a real water surface over every `water` area of the document (the OSM
river and lake imports), named `Water Surface n` with the `Water Surface Mat` material. That
material is a water tile: the loader dresses it in place (transparent, reflective Lit) at the
sheet's local level - at any elevation - instead of rebinding it to the game's y-0 water shader,
and registers hazards. The drape sits at the level Studio
would show, not at the surveyed ground: `Tools/UnitySceneBuild/waterBed.cjs` ports Studio's
`lib/waterBed.ts` - banks within 90 ft set a flowing outline's level, a still area flattens to the
level of the ground around its edge, and the sheet lies at those banks plus the outline's lift. Studio
lifts 0.2 ft; the import chain went 0.7 ft (Knoch Knolls hole 3, 2026-12-23, asked for about six
inches higher) and 1.5 ft (Dellwood hole 2, 2026-12-25, the sheet lay under the ground beside
the channel), then -1.5 ft on 2026-12-29/30 when the tile's appearance was right but the sheet
sat about 3 ft too high over the banks. The lift is now per outline, derived from the document:
`FLAT_BANK_LIFT_FT` (0.7 ft) where the banks barely vary (interquartile range ≤ 3 ft, so the
lowest bank is the local bank and -1.5 ft buries the sheet under the floodplain ground), and
`LIFT_FT` (-1.5 ft) everywhere else, so steep-bank water rebuilds at the same level (its stream
ribbon still follows its drawn `widths`). The lift is
written into `ground.json` as `liftFt` per water area, so a rebuild needs no course-specific
setting. The bed floor is `sheet - lift - bedDepthFt`, so the
lift moves only the sheet, not the bed. Water is still asked for only where the ground lies
below the level, so the lift cannot float water over a bank. The bed is carved
up to 9 ft under that level, shallowing from the bank - Studio's 0.5 ft per foot for still water, and
1 ft per foot (`CHANNEL_SHELVE_FT_PER_FT`) down a river, never shallower than 0.5 ft - so water lies
in a channel instead of reading as wet ground. Height sampling for the terrain, the tee and basket
heights the validator expects, and the tree positions all read the bedded survey.

The banks are read `OUTER_BANK_FT` (14 ft) *past* the drawn outline, not on it. The survey cannot see
under water, so it flattens a water body: sampling the outline itself read the channel's flattened
bottom and called it a bank, and every spot within reach of the lowest such point inherited it.
Dellwood's stream came out a few feet under the ground beside it at hole 2 and up to 17 ft under its
own survey further along, so the sheet lay buried and the bed was carved into a trench; a bank is
land, so it is read past the edge.

The sheet stops at the outline the map drew: the areas written into `ground.json` carry `shoreFt: 0`,
so no water is laid past the shoreline even where the carved ground lies under the level. It used to
run up to `SHORE_FT` (26 ft) past the outline wherever the ground was below the level, which put water
over land the map paints as bank.

A river drawn as a map LINE is expanded into a ribbon before any of that, at the width the map drew
for it: the base width (`item.width`, default 6 ft for a stream) times each point's `widths`
factor, exactly Studio's `widthFactors`/`widthAlong` (a bank dragged out makes the creek wider
there; `widths` are factors, one per point, streams only). The drawn stroke is the shoreline:
the sheet and the bed both follow it, so the water ends where the map says it ends. Ignoring
`widths` drew Knoch Knolls' 42-108 ft stream as a uniform 6 ft ribbon, which read as 1-2 m
wide in game.

A nominal channel width was tried on 2026-12-25 - a 24 ft floor, outward push for narrow areas and
`max(item.width, 24)` for lines - and it is the wrong rule. Dellwood hole 2 read as no water at all
while the sheet sat 24 ft wide past the drawn stream, and a player standing at the map's river edge
was being shown water over ground the map draws as bank. Depth does not need the width: the bed is
floored inside the outline (`BED_FLOOR_FT`), so a narrow drawn channel is carved deep enough for the
game's depth-based water to read it as water (Dellwood's three outlines rebuilt on 2026-12-25 carry
mean depths inside the outline of 5.2-5.9 ft at 5-6 ft across). Widening is gone; a water area keeps
the document's own points, and the bed depth comes from the floor.

Inside an outline the bed is also floored at 3 ft (`BED_FLOOR_FT`). The shelf measures distance from
the drawn edge, but the ground the game walks on is a heightmap whose nodes sit about 13 ft apart, so
a narrow river's bed was a chain of carved nodes with surveyed ground interpolated between them: much
of the ribbon stayed within a foot of the water's level. Dellwood's surfaces read 2.1-2.4 ft deep in
the middle and stayed translucent enough to show the ground under them; the floor took them to
2.5-2.8 ft.

The bed is written at the heightmap's own resolution, not the survey grid's: `gen-unity-data.cjs`
lowers every terrain texel inside an outline to its shelf, so a channel is carved continuously instead
of at a few 13 ft nodes with the survey interpolated back over them. That is what makes the draped
sheet cover the outline rather than only the sliver where the survey happened to dip below the level.

The texels within one texel step *past* an outline are lowered to `BED_MIN_FT` under the water's level
as well. Read on Dellwood hole 2 on 2026-12-26: the sheet sat exactly where the map draws the channel
and drew fine with the builder's own Lit material, but the game's water painted nothing over the same
mesh. The game's water graph is depth-based - a sheet with opaque ground in front of it is discarded -
and the heightmap is about 12.5 ft per texel against a 6 ft channel, so the mesh interpolated back up
to the survey at the sheet's edge and hid it. A probe at `(634, 212)` read ground `y=6.5` under a sheet
at `y=5.9` before the pad and `y=4.2` after, with the sheet above it. The pad is one texel step, so
the lowered ground stops just outside the shoreline and the banks beyond it rise out of the water as
they do in Studio.

The Unity builder reads `Assets/Data/*.json` straight from disk, not as imported `TextAsset`s. A
batch build can be handed Unity's cached import of a data file it has not re-imported, and the build
then drapes water and carves beds from a survey loaded before the generator carved it: the Dellwood
bundle installed on 2026-12-25 held the surveyed ground heights over a sheet laid at the carved bed's
level, which is why nothing showed at hole 2 whatever the level was raised to.

In game the loader cuts ground collision triangles that rise above the waterline inside a water
footprint, so a ridge in the river cannot stop a disc that entered the water, and keeps the triangles
at or below it as the bottom. Cutting the bed instead - the first version of the waterline cutoff -
left nothing under the surface and a submerged disc fell forever; the bed's collision is what a disc
that sinks below the sheet lands on, and it is below the surface, so the water OB area still reports
it wet.

The ground bake paints the bed as a bottom, not as the map's blue fill: inside a water outline the
texels take mud and silt, and they are left out of the hillshade and the turf squash that darken
real slopes. The draped mesh carries the water; what shows through it is the bottom, and a dark one
made the carved trough read as a dry ditch - the "no water at all" report on Dellwood.

Each surface sits at its own banks' level, at any elevation, and only the bed inside its outline
is carved below it. `Shader Graphs/WaterShader` paints a sheet near y 0 and discards one written
high above it: Knoch Knolls' river sits near y 0 and reads as reflective water, while Dellwood's
channel written at the survey's height read as nothing over the same mesh its Lit material painted
(5.8 m at hole 2), and the same channel brought down to about y 0 painted again. Read in game on
2026-12-26. That is why the tile exists: `gen-unity-data.cjs` keeps surveyed heights everywhere
(no datum shift, no high-reach cap), floors the bed inside each outline at
`sheet - lift - bedDepthFt`, and writes the area's banks and `uniformLevelFt` at their local
heights, as sheet-minus-lift, so the builder's `h + liftFt` lands the sheet on its level. The
dressed tile paints at whatever height the sheet stands; `--water-drop` is accepted and ignored.
See `docs/IMPORTED_WATER.md`.

`water-manifest.json` carries each surface's outline (`{"surfaces":[{"name":"Water Surface 1",
"outline":[[x,z],...]}]}`, scene metres) plus the depth the bed actually gave: `depthFt` over the
wet cells - the drawn outline plus Studio's `SHORE_FT` band, where the ground still lies under the
level - and `outlineDepthFt` and `outlineDepthMeanFt` inside the drawn outline only, which is where
the bed was carved. The loader's water OB registration
follows those outlines instead of bounding boxes; a map without it falls back to bounding-box OB.
`Tools/VerifyGlideLineHoles.cjs` fails a surface whose bed never reaches 0.5 ft, or averages under
it, because that is a flat sheet the player reads as ground, not a hazard.

Trees the survey puts inside a water outline are exported with `inWater` and planted by nothing -
Studio grows trees "where no tree stands" - so they do not poke up through the surface. The entry
stays in `trees.json` because the builder joins that file to the exported tree manifest one-to-one
and in order; the planted `trees-manifest.json` carries only the trees that grow.

- `schemaVersion` — must be `1` or `2` (the loader rejects anything else with
  `Unsupported schemaVersion`). **This is the field most often broken by hand-editing.**
- `id`, `name`, `baseCourse` (e.g. `MinokaSprings`), `baseLayout`, `description`,
  `courseCardImage`, `autoLayout`, `waterLandingClearanceMeters`.
- `holes[]` — per hole: `par`, `lengthMeters`, `pinVariant`, `teeVariant`, `teeYawDegrees`,
  `basketYawDegrees`, `teeEnabled`, `cardEnabled`, `basketEnabled`, `shotLimit`, `obZones`,
  `mapTeePosition`, `mapBasketPosition`.
- `layouts[]` — optional; a multi-layout document merges into one course whose variants override
  per-hole fields over the base (active-layout) holes. Holes a variant does not override play the
  base (white) tee. See `docs/COURSE_FORMAT.md#course-layouts`.
- `mapScene` — `{ scenePath, bundlePath, dependencyBundlePaths }`.
- `mapWorldBounds` — `{ minX, maxX, minZ, maxZ, groundY }`.
- `mapLighting` — rendering/physics flags; the generator writes `experimentalFoliageInteractions: true`
  for the foliage drag (the runtime default is now `true`; an explicit `false` opts out).

The record's runtime `CourseLayout` is cloned from a base course layout matched by `baseCourse` /
`baseLayout` (`Services/CourseRegistry.cs`), so `baseCourse` must name a real game course
(`MinokaSprings`, `CanonPark`, …) for the layout — and therefore the autostart swap — to resolve.

**Multi-layout map files.** A multi-layout Studio document now generates **one** course record
whose `layouts` array carries the variants (the loader plays them as one course with a layout
list); `--split-layouts` still emits the older separate course records over one shared map folder
(`New-CourseModPackage.ps1 -AdditionalCoursePaths`, manifest
`mapFileFormat 1` with `sourceStudioDocument`/`assetStoreVersion` provenance). Players install it
either with `Install-CourseModPackage.ps1` or through the Course Editor GUI: the **Install map
file…** button posts the ZIP to `/api/install-package`, which validates manifest, format version,
hashes, ID collisions and overwrite refusal before writing anything into the library.

---

## Stage 4 — Runtime (mostly generic now)

Since `.105` the runtime is generic in the parts that matter for a second course:

- The foliage drag indexes the drawn trees' actual leaf-card meshes from the loaded scene (the
  builder's `tree_*`/`leaves`/`mass` hierarchy; `brush_leaves` underbrush never drags) and hands
  hits to the game's own `FoliageCollider.HitLeaf`. The tree manifest is the fallback for maps
  whose foliage does not follow that contract, read **from the course's own bundle path**
  (`ImportedFoliageInteraction.ManifestPathFor` resolves
  `Maps/<folder>/scene.bundle` → `<library>/Maps/<folder>/trees-manifest.json`), not a hardcoded
  path. A map that ships no manifest falls back to a scene renderer scan.
- The autostart gate is generic: `autostart.txt` beside the plugin, first line a course id or name,
  forces any started round to resolve to that course (`Services/CourseRegistry.Selection.cs`). The
  old `autostart-thunder.txt` gate remains only for the Thunder Hollow verification session.

Remaining Thunder Hollow literals:

| Hardcoded item | Where | Effect on a second course |
| --- | --- | --- |
| Thunder-first card ordering and `FocusThunderCard` fallback | `Services/CourseRegistry.Selection.cs` | Cosmetic; the generic `autostart.txt` gate works regardless |

(The tee-furniture scene-name check is no longer a literal: `CourseScenePatch.cs` matches any root
named `<CourseId>TeeFurniture`, which is what the builder emits for every course.)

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

## Case study: The Canyons at Dellwood

`maps/The Canyons at Dellwood-disc-golf-disc-golf-course.dgcourse (5).json` is a real-world course
scanned from USGS LiDAR 2014 and satellite imagery — a good probe because its document is *richer*
than Thunder Hollow's in content and *different* in shape. Stage 1b was run against it and completes
cleanly (table above). What it reveals beyond Thunder Hollow:

### What already works

- Terrain at a different grid spacing (20 ft vs 13 ft) and sparse height samples — handled.
- The new item schema: `area` (woods/rough/green/field/water/sand), `line` (road/path/stream),
  `structure` (148 buildings with wall/trim/roof colours, 3 shelters), `amenity` (parking,
  restrooms) — all exported by stage 1b.
- Tee/basket pairing across multiple layouts: Dellwood's export carries 3 layouts (Blue/White/Red,
  all pin A) and its `items` hold 25 tees (18 white, 6 red, 1 blue) and 27 baskets (18 at position
  A, 9 at B). The generator filters by the active layout's tee level and pin position and pairs all
  18 holes. The local document copy (backed up before editing) was later extended to six layouts -
  the A set renamed "Blue/White/Red A" plus "Blue/White/Red B" over the same 9 B-pin baskets - and
  the generator merges them into the one installed course.
- The embedded background photo decodes.

### What Dellwood needs that Thunder Hollow never exercised

Closed by the any-course-import work (`plans/glideline-any-course-import.md`):

| Gap | Resolution |
| --- | --- |
| **Rocks are dropped** | `gen-unity-data.cjs` exports `rock` items to `rocks.json`; the builder places noise-displaced boulders and slabs from Studio's rock scans (`Assets/Dellwood` build placed all 12, visual only, no colliders). |
| **Holes carry no `number`** | Stage 1b, both validators and `gen-course-json.cjs` fall back to document order and record the choice; `holes.json` carries `holeNumber` per hole. |
| **`clearTrees` honoured nowhere** | Tree-type items inside a `clearTrees` hole's fairway corridor (throw line incl. doglegs, widened by `fairwayWidth/2`) are dropped data-side; both validators apply the same filter. Dellwood's one `clearTrees` hole keeps a 4.13 ft margin. |
| **Sun comes from the document** | `course-build.json` carries the document's `style.sunAngle`/`sunHeight` (Thunder 250/80, Dellwood 315/38); the builder reads it. |
| **`par` mostly missing** | `gen-course-json.cjs` takes the document's `par` when present (1–8), else 3, and computes `lengthMeters` along the dogleg line. |
| **No `mapLighting` block** | The generator writes the proven `mapLighting` block (`experimentalFoliageInteractions: true` and the render flags). |
| **Multi-layout courses** | A multi-layout document generates **one** course record whose `layouts` array carries the variants over the base (active-layout) holes; holes a variant does not override play the base (white) tee. Dellwood merged that way into six layouts - Blue/White/Red on pin A (White 18 base holes, Red 6 overrides, Blue 1) plus Blue/White/Red on pin B (1/9/3 overrides over the document's nine B-pin baskets). `VerifyGlideLineHoles.cjs` validates the base and every variant (or one with `--layout`); `--split-layouts` still emits the older separate records (`mapFileFormat 1`). |
| **Rough grass streaked green lines across the sky** | Dellwood's single merged rough-grass renderer (7,690 tufts, 92,280 verts) streaked thin green lines across the sky in game on 2026-12-19 while every smaller tuft renderer stayed clean; the renderer was disabled in `.144` pending a cause. Fixed 2026-12-21: the game's own grass handling was checked first and is not usable on imported maps (the game grows grass as Terrain detail prototypes — `Dgm.FoliageSpawner`/`Dgm.GrassDetailField`/`Dgm.GrassDetailSystem` all key off a `UnityEngine.Terrain` — and the imported ground is a mesh with no Terrain), so the fix stays in the builder: merged tuft meshes pin 32-bit indices (the same 16-bit-wrap fix as the ground mesh, `.147`), and rough grass is chunked into ≤3,800-tuft renderers (≤45,600 verts, inside the range the fairway grass already proves clean) each with its own material asset so static batching cannot re-merge them into the oversized batch the shared tuft material once made. Rebuilt and verified in game: the loader census gained exactly the three chunk renderers (LeafCutout 8,554 → 8,557), tufts render, and no sky lines across the checked views. |

Still open (fidelity, awaiting in-game acceptance to prioritise):

| Gap | Detail | Where it would land |
| --- | --- | --- |
| **Per-hole fairway shaping unused** | Both documents carry `fairwayShape`, `fairwayShift` and `fairwayStations` (Studio's shaped fairway profile); the builder only uses the simple widened-corridor definition. Thunder Hollow's shape is ≈ `[1,1,1,1,1]`, which is why the verified baseline never needed it; Dellwood's holes vary 1.6–2.6× and would read blockier than in Studio. The plan says check Studio's own 3D fairway geometry before implementing. | `gen-unity-data.cjs` + builder |
| **Per-tree `leaf`/`variant` unused** | 43 of Dellwood's 160 tree items carry per-item leaf colours/variants; the export harness derives bark/leaf from Studio's proto materials. | `Tools/ExportStudioTrees` + builder |
| **1 400+ LiDAR trees not placed** | The document's `lidar.trees` holds 1 585 survey trees; only the 160 placed `items` become map trees. Whether Studio itself draws all of them in 3D needs checking before calling the sparse forest a fidelity loss. | investigation, then generator |
| **Multi-layout tee furniture** | The scene carries one layout's tee furniture (the data folder's active layout); the merged course's Red/Blue layouts show the White pads until the builder emits per-layout furniture into the bundle. The plan's fallback (one map folder per layout) is the escape if multi-scene bundles prove flaky. | builder |

### Bottom line for a second course

`Tools/ImportStudioCourse.ps1` runs the whole chain per course and reports each stage; it has been
run end to end for Dellwood (validate → assets → data → course JSONs → validators). Stage 1c runs
with `--doc`/`--unity` arguments but needs a local Studio checkout and its dev servers; the Unity
stage needs the 6000.3.27f1 editor and otherwise hands off with the documented command. The
course JSON is generated (`Tools/UnitySceneBuild/gen-course-json.cjs`), not hand-written.

---

## Known environment constraints (affect any in-game verification)

- The imported scene marshals **zero roots** to managed code on this build, so scene-enumeration
  approaches (renderer scans, foliage cloning) cannot see the baked trees. The manifest-driven
  foliage volumes exist precisely to work around this.
- Keyboard throw automation is blocked, so gameplay-side effects of imported content need a person
  at the keyboard for empirical checks.
- The game self-updates; interop stubs are regenerated per metadata version. Interop type mismatches
  are a recurring compile wall (e.g. `System.Type` vs `Il2CppSystem.Type`, missing constructors).
## Foliage shaders and the render-safety pass

Imported foliage does not ship on the builder's custom `ThunderHollow/LeafCutout` shader: that
shader reaches the game bundle, but its cards rendered as flat magenta quads in the shipped game
(the pink shapes reported over Knoch Knolls' open ground, 2026-12-21). Leaf cards - exported Studio
foliage, the classic crown cards and their solid cores - and grass tufts now ship as URP Lit with
alpha clipping (`_ALPHATEST_ON`, cutoff 0.42), the cutout path the game itself renders with.

The scene build ends with a render-safety pass (`SanitizeRenderers` in `ThunderHollowBuilder.cs`):
it inventories every material the scene carries (name, shader, whether its main texture arrived)
in the build log, and repairs or drops every renderer whose material cannot render - a magenta card
in a player's forest is worse than a missing decoration. `Tools/BundleProbe.cs` is the offline
companion that loads a built bundle and reports the same missing-material state; the TechDisc
mod's `Debug.MagentaScan` config does it in game for renderers near the player.

## Re-importing a newer version of a document

When the Studio document changes and the course already carries a layout setup, the layout setup
travels as a layout file: `Tools/CourseLayouts.cjs export` records which tee and pin each in-game
hole plays (with optional per-hole splits), and `ImportStudioCourse.ps1 -LayoutFile <file>` applies
it to the freshly generated course. Positions still come from the document, so new tee pads and
moved items flow in. The file is schema version 2: each hole also names the Studio hole behind it,
which is what keeps a plan pointed at the right hole when a newer document renumbers. Its spreadsheet
form, `pos,hole,pad,pin,par`, is read and written by `csv-in`/`csv-out`, by the web editor's Hole &
tee table, and by the **Course Studio Manager** window. The full procedure, the file format and the
hole-numbering rules are in `docs/COURSE_LAYOUT_WORKFLOW.md`.
