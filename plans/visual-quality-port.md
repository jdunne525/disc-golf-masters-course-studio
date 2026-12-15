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