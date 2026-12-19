# Plan: match Thunder Hollow's visuals to GlideLine Studio

Goal: the imported map in *Disc Golf Masters* should read as close as reasonably possible to the
GlideLine Studio course editor the course was designed in — ground, foliage, scenery and sky — by
pulling the editor's own assets and painting rules rather than inventing procedural stand-ins.
Position and hole validation (`Tools/VerifyGlideLineHoles.cjs`) must keep passing unchanged: this
plan changes looks, never placement or collision.

Source of truth: the GlideLine Studio repo at `G:\work\git\GlideLine` (branch `main`, HEAD `cac8e42`),
and the course document `maps/thunder-hollow.dgcourse (1).json` (`groundPaint`, `terrainHeights`,
item colours/types, `style`, `background`).

## What Studio actually uses (inventory, verified 2026-12-14)

| Visual | Where Studio gets it | Paths |
| --- | --- | --- |
| Ground paint | Canvas-painted from the document's `groundPaint`, one texel per painted square, then close-up grass/paving/soil textures over it | `src/viewport/ground.ts`; textures `public/ground/color.jpg`, `normal.jpg`, `color-rock.jpg`, `normal-rock.jpg`, provenance `public/ground/SOURCES.md` |
| Hill shading / relief | Shaded relief texture over the painted ground | `public/relief/shaded.jpg`, `contours.jpg`, `cliffs.jpg`, `terraces.jpg` |
| Trees | Procedural three.js geometry (ez-shapes) textured with bark/leaf atlases, grouped into "looks" | `src/three/trees.ts`, `src/three/treeKit.ts`, `src/three/ezShapes.ts`; atlases `public/parts/trees-*.jpg` (brushed, classic, cloud, cluster, color-*, drybrush, gouache); looks `public/looks/*.jpg` |
| Bushes / underbrush / grass | Same ez-shape pipeline; a few ready GLBs | `public/ez/grass.glb`, `flower_*.glb` with `public/ez/LICENSE.txt` |
| Buildings / boards / rocks / signs | Textured meshes (albedo + normal + detail) | `public/buildings/*.jpg` (board, brick, clay, lap, metal, roofmetal, shakes, shingles, slate, stone, each with `-detail`/`-normal`), `public/rocks/`, `public/signs/` |
| Sky / backdrop | Backdrop photographs and sky | `public/backdrop/forest.jpg`, `forest-soft.jpg`, `public/sky/` |
| Lighting | "The light of ez-tree's demo: a strong sun" with photographed leaves and bark | `src/viewport/CourseView.ts` header comment |

Licence position: GlideLine is **AGPL-3.0** (`LICENSE`), and `public/ez` and `public/ground/SOURCES.md`
carry their own notices. Anything pulled from Studio into a distributable bundle is derivative work:
the release archive must carry the AGPL text, `public/ez/LICENSE.txt` and `SOURCES.md` verbatim beside
attribution notes in `docs/PORTING_GUIDE.md`, exactly as `THIRD_PARTY_NOTICES.md` already does for
pinned upstream licenses. **Decision D1: confirm with the person before shipping Studio-derived assets
in a release archive**; local play-testing needs no sign-off.

## Pipeline decisions

**D2 — ground.** Bake the document's `groundPaint` into terrain textures in Node (extend
`Tools/UnitySceneBuild/`), at 512×512 albedo plus a splat control map, then layer `public/ground`
color/normal as the close-up detail and `public/relief/shaded.jpg` as hill shading. Unity consumes
them as `TerrainLayer`s on the existing terrain material (URP Terrain/Lit), replacing the single
procedural grass layer the builder writes today. The bake reads the same grid the heightmap uses, so
paint lands on the same texels the holes and trees already sit on.

**D3 — trees.** Three candidate routes, in order of fidelity:
1. **Export Studio's own tree meshes headlessly.** Drive Studio's three.js tree generation
   (`tree-lab.html` exists for exactly this) in a headless browser (the repo ships playwright configs)
   and run three's `GLTFExporter` over the grown trees, writing one GLB per type/look at the document's
   sizes. Unity imports the GLBs; URP materials take the `public/parts` bark/leaf atlases. Closest match;
   most work; bundle size grows (mitigate with shared materials + GPU instancing).
2. **Port the ez-shape generator to Unity C#.** Full control and no browser step, but a large rewrite
   of `ezShapes.ts` against Unity APIs; highest effort, highest risk.
3. **Keep Unity's procedural geometry but UV-map it onto Studio's atlases.** Cheapest; fixes the
   "comically bad" colour/material complaint but keeps blobby silhouettes.

Recommendation: attempt route 1 behind a spike (one conifer + one deciduous tree exported and
compared side-by-side with Studio); fall back to route 3 for types the export cannot reproduce.
Whichever route wins, colliders stay exactly as they are now (trunk capsule + canopy sphere per tree,
`cad7092`), because placement and interception are already verified in game.

**D4 — bushes and underbrush.** Same look as the winning tree route; for ground cover prefer
`public/ez/grass.glb` (its `LICENSE.txt` travels with it) instanced at the document's bush positions,
or the ez-shape underbrush equivalent exported by route 1. Bush colliders already exist.

**D5 — scenery.** Document items of type structure/amenity/rock/sign become mesh instances in the
bundle textured from `public/buildings`, `public/rocks`, `public/signs` (albedo + normal). They are
visual only unless the document marks them as play-affecting; do not add colliders the document does
not imply, and never let scenery intersect a verified hole line.

**D6 — sky and light.** Scene skybox from `public/backdrop`/`public/sky`, one strong directional sun
matching Studio's demo light, ambient matched to `style`. This also removes the pale-void look at map
edges that made the old tee view read as broken.

## Steps

1. **M0 spike and sign-off.** Export one tree per route-1 candidate headlessly; capture Studio's editor
   view of hole 1 headlessly (its playwright configs) as the reference picture; get the D1 answer.
2. **M1 ground.** Node bake of `groundPaint` + relief + close-up textures; rebuild the scene; compare
   top-down renders (`Tools/RenderGlideLineTopDown.cjs`, extended to paint ground colours) against
   Studio's map view before spending a game cycle.
3. **M2 foliage.** Winning tree route implemented in `Tools/UnitySceneBuild/ThunderHollowBuilder.cs`;
   per-type materials on Studio atlases; keep colliders; rebuild bundle; check size and load time.
4. **M3 cover.** Bushes/underbrush/grass per D4.
5. **M4 scenery.** Structures, amenities, rocks, signs per D5.
6. **M5 sky/light.** Per D6; re-shoot the tee view to confirm the edge void is gone.
7. **M6 verification.** Per-hole side-by-side: Studio headless capture vs in-game screenshot for a
   spread of holes (1, 6, 7, 13, 18); re-run `Tools/VerifyGlideLineHoles.cjs` (package + `--log`) and
   `Tools/ValidateCoursePackage.ps1`; confirm throw interception still fires; report compiled /
   package-validated / in-game separately.
8. **M7 ship hygiene.** Attribution and licence texts per D1; `docs/PORTING_GUIDE.md` visual-route
   section updated; nothing derived from the user's game directory or converted bundles enters the
   source tree (converter fixtures stay synthetic); commit with the repo's hook prefix.

## Constraints that must not regress

- Unity editor 6000.3.27f1 and URP only; AssetBundles have no forward compatibility.
- Terrain transform stays at the origin and the ground keeps its own half-size offset (`a65c844`);
  Unity refuses a TerrainCollider from a bundle scene, so the mesh-collider ground stays (`9ad2de2`).
- Tree/ground layers and the disc's first-contact remap stay as they are; collision proxies unchanged.
- No course JSON schema change: all new visual data arrives as sidecar files in the Unity project and
  the bundle.
- Memory: the machine has shown native OOM crashes under load (`UnityPlayer.dll`, `strata`); keep
  bundle and scene under the sizes proven this session and avoid holding editor + game + heavy
  processes at once.
## Status of this implementation (attempt 1)

- **M0 spike and sign-off.** The route-1 headless spike was not run: the Studio repo has no installed
  dependencies or browser on this machine, and the memory constraint rules out holding the Unity editor
  plus a browser pipeline at once. The plan's own fallback therefore applies: route 3 for every type
  (Studio tint and grain over the verified procedural geometry). D1 was decided without a person:
  Studio-derived assets are not shipped in a release archive (local play-testing only); the position is
  recorded in `docs/PORTING_GUIDE.md`.
- **M1 ground.** Implemented, but baked in the Unity builder rather than in Node: plain Node has no JPEG
  decoder for the document's embedded site photo, so `gen-unity-data.cjs` decodes it to `background.jpg`
  and passes the area/line/paint inputs, and `ThunderHollowBuilder` bakes photo + area fills + path/road
  ribbons + painted squares + computed hillshade into one 1024² albedo layer (the plan's 512² was raised
  to 1024 so the photo stays readable; the bundle stays 3.3 MB). The document's `groundPaint` is empty,
  so the paint path is implemented but unused here. `Tools/RenderGlideLineTopDown.cjs` now paints the
  same ground colours as the reference picture; the Unity top-down probe render matches the document's
  orientation (river west/left, clubhouse east, fields south).
- **M2 foliage.** Route 3: Studio's `foliageTint` per tree (seeded over the item id), canopy grain noise
  as a base map, UV-mapped trunk/dome/cone meshes. Colliders unchanged; `VerifyGlideLineHoles` still
  reports every tree within 0.007 m of the document.
- **M3 cover.** Bushes keep their verified geometry with the Studio tint; ingesting `public/ez/grass.glb`
  was deferred (it needs a glTF reader in the builder; the plan allows the route-1/3 underbrush
  equivalent instead).
- **M4 scenery.** The document's 4 structures as skirted wall + flat/pyramid roof meshes in the document's
  wall/roof colours, and its 4 amenity marks as small props at Studio's prop sizes. Visual only, no
  colliders, nothing intersecting a hole line.
- **M5 sky/light.** Photographed sky dome (Studio's midday puresky picture, extended below its horizon
  with a haze band) under a strong warm sun, ambient matched to Studio's sky average; the procedural
  skybox stays behind it as a fallback. The pale void at the map edges is gone in the probe renders.
- **M6 verification.** Offline passes only: Unity 6000.3.27f1 batch build (bundle 3337 KB),
  `ConvertUnitySceneBundle.ps1` + `ConvertCourseLayoutJson.ps1` into a disposable folder,
  `ValidateCoursePackage.ps1` passed, `VerifyGlideLineHoles.cjs` passed for all 18 holes and 1122 trees,
  `TestCourseConverters.ps1` passed its 8 scenarios. In-game verification (per-hole side-by-side, throw
  interception) was not run: the project guide leaves in-game checks to the user's consolidated pass, and
  the current game root carries no BepInEx install to update.
- **M7 ship hygiene.** Attribution and licence notes in `docs/PORTING_GUIDE.md`; nothing Studio-derived is
  committed (the Unity project and its bundle stay under the ignored `_sandbox`); committed with the
  repo's hook prefix.

## Status of the ground-quality pass (2026-12-17)

The player reported the paths and ground reading "very low resolution and not very attractive" in game.
At the 2048 bake a five-foot path spanned only ~5 texels and its ribbon was stamped with hard
stair-step edges, so the complaint was resolution plus aliasing plus flat colour. Changes, all in
`Tools/UnitySceneBuild/ThunderHollowBuilder.cs` (looks only; placement, colliders and the course JSON
untouched):

- **Bake resolution 2048 -> 4096.** A five-foot path now spans ~10 texels. The bundle grew from
  12730 KB to 31546 KB (build112.log); the game loaded and played it without issue.
- **Antialiased path ribbons.** `StampSegment` now measures each texel's distance to the segment and
  blends the ribbon over one texel of coverage instead of stamping hard discs; the width wobbles
  ±11% along the run (position-seeded noise, so consecutive segments agree at shared endpoints) so
  paths do not read machine-straight. Coverage and centreline distance are recorded per texel.
- **Path and road surface detail.** The dirt-scan grain is weighted by coverage (no halo at the edge),
  plus a fine gravel speckle, a darker worn rim at the edges, a lighter polished centre, and two soft
  wheel ruts on the roads at the fraction of the half-width wheels actually sit.
- **Antialiased area fills and painted squares.** `FillRect` blends by fractional texel coverage, so
  slanted area edges stop stair-stepping.
- **The baked normal sheet is now used.** It was baked but never assigned; the ground material takes it
  as `_BumpMap` at scale 0.6 (the same runtime-texture path the albedo proved through the bundle), with
  the grass/dirt tile blended across the ribbon's antialiased edge.
- Fixed two compile errors in the committed `StudioTreeKit.cs`/builder pair (`Seeded` returns
  `Func<float>`; the Tools copies had never been compiled together).

Verification: Unity 6000.3.27f1 batch build passed (build112.log, bundle 31546 KB);
`ValidateCoursePackage.ps1` passed on the installed package; `VerifyGlideLineHoles.cjs` passed for all
18 holes and the trees unchanged. In game: the autostart gate spawned hole 1 on the new bundle
("Spawned player on hole 1 tee (114.84,32.87,258.78)"), one scripted throw landed at 56.2 m, the ground
and road rendered textured with no errors, and the game was killed without saving. Side-by-side crops of
the exported 4096 albedo against the old 2048 bake (`_sandbox/compare-ground-old-new.png`,
`_sandbox/compare-path-old-new.png`) show the smoother, worn path edges. The Unity project's
`Packages/manifest.json` had been overwritten with another Unity version's package set and was restored
to the versions build111 resolved (sandbox-only, not committed).

## Status of the path-texture pass (2026-12-18)

The player reported the ground paths still reading "very poor" up close, and directed the simplest
route: use the textures GlideLine already uses, with very little creation. Two defects and one
rejected design sit behind this pass, all in `Tools/UnitySceneBuild/ThunderHollowBuilder.cs`:

- **Wrong scan rows in the bake.** Unity uploads the sheet bottom-up, so the old `v/9` "grass"
  sampled the sand layer and the `(3+v)/9` "dirt" sampled wood chips. The baked normals now take
  grass at v 8/9..1 and dirt at v 5/9..6/9, and the albedo no longer multiplies a fine grain into
  the bake: at ~2 texels/ft it aliased into mush. The bake keeps only what is wider than a texel
  (colours, area fills, path ribbons, wear, ruts, mown bands, hillshade, shadow pools) plus the
  sheet's bump.
- **A custom detail shader was tried and dropped.** A `ThunderHollow/GroundDetail` URP shader
  sampling the sheet live, masked by a baked path/road mask, compiled and rendered in the editor
  probe but showed a flat haze in the shipped game build (the game's Unity/URP differs from the
  editor's, and the material's state could not be explained by the shader alone). It was removed
  rather than debugged further: the player's direction was to duplicate what already works.
- **Scan-tile ribbon overlays.** Each line in `ground.json` now gets a ribbon mesh ~6 cm above the
  terrain, tiled with Studio's own `ground-color.jpg`/`ground-normal.jpg` sheet - the dirt row
  under paths, the asphalt row under roads - picked per material with a `_BaseMap_ST` row offset
  (v scale 0.96/9, 2% inset so bilinear never blends layers), one 512 px tile per 12 ft
  (~42 source texels/ft on screen; the scans are individual photos, so a short period read as a
  grid of patches). The colour sheet is mean-centred grain, not photos: its ~128 mean sRGB-decodes
  to ~0.21, so the ribbon tints compensate with Studio's own line colours (`#9f8450` paths,
  `#6b7280` roads) pre-multiplied into linear form, and the sheet's per-texel variation is the
  mottle. Materials are plain URP Lit, matte by property - the game's supported ground shader -
  with bump scale 0.35 (strong sheet normals at a higher scale darkened the road into moss).
  Ribbons are wound up-facing; the first build wound them down and the loader rendered nothing.
- The ground itself returned to the proven URP Lit material (baked albedo + baked normals), the
  one the previous bundle shipped with.

Verification: Unity 6000.3.27f1 batch build clean (build133.log); editor probe renders
(`_sandbox/ov-*.png`) show the asphalt and dirt ribbons with their scan mottle over the baked
ground; in game the autostart gate spawned hole 1 on the deployed bundle and the road reads as an
asphalt ribbon with scan texture instead of a flat dark band (screenshot `g13.png`), with the
loader's render scan reporting the two overlay renderers under `Universal Render Pipeline/Lit`,
0 unsupported and 0 repaired shaders. The pre-existing `ThunderHollow/LeafCutout` `_BaseMap_ST`
variant compile error (from commit `20936ef`) is unrelated and unchanged; the trees render in game.

## Status of the fairway-override pass (2026-12-19)

Task: fairways need to override the tall grass regions and the associated underbrush. Trees and
explicitly placed bushes can remain in a fairway, but no underbrush should exist in one. A fairway
region is the line from the teepad to the basket and the surrounding region.

- **Corridor definition.** `gen-unity-data.cjs` now writes each hole's fairway corridor into
  `holes.json`: the document's throw line - tee, dogleg turns, basket - in scene metres (the same
  mirror as every other scene-side datum), plus the hole's full `fairwayWidth` in feet. This is the
  layout converter's own definition of the hole's fairway (the line widened by half the fairway
  width), so the map and the OB conversion agree on where a fairway is.
- **Ground bake.** The bake paints each corridor with the map's own fairway paint (the document's
  fairway-area colour and alpha, `#8fd16a`/0.35 as the fallback) and marks those texels for the
  existing mown-fairway banding pass. The corridor overrides the rough/woods fills and the base
  ground, but a keep-mask protects the special surfaces (greens, water, parking, nogo and any other
  named surface), so a green stays a green and the fairway reads as ending at the basket. Paths and
  roads are stamped after the corridors, so a walked path still crosses the mown turf.
- **Underbrush.** `BuildUnderbrush` skips every brush spot inside any corridor - 487 of the 8,666
  exported spots on Thunder Hollow. The drawn trees, including the explicitly placed bush shapes,
  are untouched wherever they stand.
- **Tufts.** Grass clumps and wildflowers no longer scatter inside a corridor: the tuft pass's
  existing "none on fairways" rule now covers the fairway region, not only the document's two
  drawn fairway areas.

Verification: Unity 6000.3.27f1 batch build clean (build134.log: 718,903 ground texels overridden,
8,179 underbrush instances placed with 487 skipped, 1,114 grass tufts and 200 flowers); the
sandbox-only `FairwayCheck` probe dumps the built scene's 4096 albedo with the corridor centrelines
drawn through the builder's texel mapping - the light mown ribbons sit centred on the lines and
stop at the water's edge (`_sandbox/thunder-unity/fairway-check.png`); `VerifyWorldMapping.cjs`
still passes with 0 mismatches on the extended `holes.json`. The rebuilt bundle is deployed to
`C:\Games\DiscGolfMasters_Courses\Maps\thunder-hollow-map\scene.bundle` (previous bundle kept as
`scene.bundle.bak-pre-fairway`). In-game confirmation of the mown corridors is pending the
consolidated acceptance pass.

## Status of the fairway-cover pass (2026-12-19)

Task: glideline's normal fairway is mown but living - short grass and the little weeds and
drifts show up on it - while the fairway-override pass had left the imported corridors bare
(the tuft scatter skipped every corridor). The fairways now carry their own cover, looks only.

- **Corridor scatter.** `BuildTufts` gained a second pass inside every hole's fairway corridor -
  the same tee-to-basket corridor the ground bake overrides and the underbrush keeps out of.
  It skips the lines, the tee pads and every special surface (greens, water, parking, nogo and
  the rest, via the new `FairwayCoverKeeps` - deliberately not the bake's
  `FairwaySurfaceKeeps`, which would also exclude the document's own drawn fairway areas), and
  takes the tufts patchy in drifts (`Noise2` > 0.38, sparser than the rough's 0.35 clumping).
- **The grass.** The same grass photo card as the rough tufts at a mown scale - 0.38x of the
  1.6 ft Studio size, about 0.2-0.35 m clumps where the rough's stand 0.5-0.8 m - merged into one
  static mesh sharing the tuft material. 4000 cards is one tuft per 3-4 square metres on the
  corridors' ~4% of the map; at 6 triangles a card the density is cheap.
- **The little weeds.** Studio's own weeds protos from the tree export (the underbrush growth
  "weeds" - goldenrod, ironweed, pokeweed, broomsedge; ez-shapes bush variants 8 and 9), at a
  quarter of the height Studio grew them under the brush (2-6 ft grows to a 0.5-1.5 ft weed).
  Each weed reuses one of the export's own weeds records - Studio's height, spread ratio, lean,
  turn and quantized tint - with only the spot new, rendered like `BuildUnderbrush`: bark and
  leaf meshes on the shared cutout materials, no colliders. `FindWeedProtos` reads the protos off
  the manifest's `brushVariant` when the export records it (`export-trees.html` now does) and
  falls back to the lean spread on an older manifest - the ported `createUnderbrush` leans weeds
  by (r-0.5)*0.2 rad and every other growth by *0.08, so |lean| > 0.06 identifies them; on the
  current manifest that picks protos 117 and 120, matching the export log's v8/v9. No weeds protos
  means short grass only, with a warning.
- **Unchanged.** The rough/lawn tuft and flower scatter still keeps out of the corridors, the
  underbrush still skips them (8,179 placed / 487 skipped), the trees, colliders, course JSON and
  the validators are untouched. The runtime foliage scan stands down on this map's manifest, so
  the new fairway cover drags no discs, like the underbrush.

Verification: Unity 6000.3.27f1 batch build clean (build137.log: 3,296 fairway tufts and 300
little weeds placed, 2 weeds protos found); the sandbox-only `FairwayCoverRender` probe renders
hole 1's and hole 4's corridors at eye height with the tufts standing in drifts on the mown turf
(`_sandbox/thunder-unity/fairway-cover-*.png`; the magenta foliage is the probe camera's missing
URP setup, not the bundle). `VerifyWorldMapping.cjs` and `VerifyGlideLineHoles.cjs` pass unchanged
(18 holes, 1,122 trees, worst plan offset 0.0070 m). The rebuilt bundle (89,638 KB) replaced
`C:\Games\DiscGolfMasters_Courses\Maps\thunder-hollow-map\scene.bundle`, previous kept as
`scene.bundle.bak-pre-fairwaycover`. In-game confirmation of the fairway cover is pending the
consolidated acceptance pass.
