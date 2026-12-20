# Headless export of GlideLine Studio's exact tree models

The in-game Thunder Hollow trees must be **Studio's own meshes** — the geometry `create3dTree`
grows in the browser through `@dgreenheck/ez-tree` — not a C# look-alike. These tools grow every
course tree in a headless Chromium through Studio's real code path and export, per unique tree
proto: the near-detail bark and leaves meshes as OBJ text (positions, normals, UVs), the runtime
textures as vertically flipped PNGs, and a manifest that maps every course tree to its proto,
tint, height, spread and lean.

`ThunderHollowBuilder.cs` consumes the result: `studio-tree-export/manifest.json` plus
`studio-tree-export/meshes/*.obj` and `Assets/Data/studio-trees/textures/*.png` inside the Unity
project. When the manifest is present the builder instantiates the exported meshes; when it is
absent it falls back to the classic `StudioTreeKit` shapes.

## One-time setup

- `npm install` in the GlideLine repo (`G:\work\git\GlideLine`), then approve and run esbuild's
  install script: `npm install-scripts approve esbuild` and `node node_modules/esbuild/install.js`.
- Playwright must resolve from that repo (`node_modules/playwright`). The default Chromium is the
  installed 1243 headless shell; override with `--chromium <exe>` if the build number differs.

## Running the export

Three terminals (or background the two servers):

```
# 1. vite serves the GlideLine app and the /src TypeScript modules   (port 5199)
cd G:\work\git\GlideLine && npx vite --port 5199 --strictPort

# 2. the doc server exposes the course document with CORS            (port 8791)
node Tools\ExportStudioTrees\serve-doc.cjs "maps\thunder-hollow.dgcourse (1).json"

# 3. the export itself
node Tools\ExportStudioTrees\run-export.cjs
```

`run-export.cjs` copies `export-trees.html` into the GlideLine root for the duration of the run and
removes it afterwards. Arguments (all optional): `--doc <course.json>`, `--unity <project dir>`,
`--glideline <studio repo>`, `--chromium <headless shell exe>`.

The run ends with a built-in cross-check: proto 0's bark also goes through three's own
`GLTFExporter` + `Tools/GlbToObj.cjs`, and both OBJ writers must produce identical `v/vn/vt/f`
lines before the manifest is written.

## What lands where

| Output | Location (inside the Unity project) | Consumer |
| --- | --- | --- |
| `studio-tree-export/manifest.json` | project root (outside `Assets/`) | `ThunderHollowBuilder.BuildTrees` |
| `studio-tree-export/meshes/tree_N_{bark,leaves}.obj` | project root | parsed by the builder at build time |
| `Assets/Data/studio-trees/textures/*.png` | `Assets/` (Unity imports them) | builder materials; leaf textures are cutout-imported (no mips) |

Manifest notes:

- `unit` is **feet**; tree `x`/`y` are document coordinates, unmirrored — the builder mirrors about
  X exactly as it does for `trees.json`.
- `protos[i]` carries the mesh paths, leaf/bark texture names, bark tint, bark UV repeat/offset and
  triangle counts; `trees[i]` carries `p` (proto index), per-tree `tint`, `h`, `sx`, optional `lean`
  (radians) and the document `id`.
- The OBJs write `vt` as `1-v` and the PNGs are drawn vertically flipped, so the two cancel and
  Unity samples what three.js shows (the same convention as `Tools/GlbToObj.cjs`).
- Bush heights in `trees` are what Studio actually grows (`bark.scale.y`), which for the document's
  14 default-height bushes is far below `trees.json`'s default `item.height || 30` feet; the visual
  scale follows the manifest, the colliders and the tree manifest keep the validated `trees.json`
  numbers, and the validators are unaffected.

## Underbrush (manifest version 2)

Studio auto-grows underbrush at the viewport — bushes, briars, weeds, thicket shrubs and young
trees in its woods and tall-grass areas (`CourseView`'s underbrush block → `three/woods`
`createUnderbrush` → `lib/brushSpots` `underbrushSpots`). The drawn tree items never carry it, so
the export grew a second phase for it:

- `underbrushSpots` itself is imported (not reimplemented): placement, sizes and the light/medium/
  heavy levels are Studio's own code. The per-spot variant/tint/lean/turn mapping is `createUnderbrush`
  ported line for line; the per-instance transform is `treeKit` `Forest`'s compose
  (`Euler(lean·cos t, t, lean·sin t)`, scale `(h·sx, h, h·sx)`, `sx = woodsSpread(width/height/natural)`).
- Keep-out matches `CourseView`'s `growClearings` (fairway/green/water/parking/building/sand/rock/
  nogo/field polygons, paths/roads/walks as thick lines, tee and basket discs, structures), the hand
  cut spots (`cutTrees`, 4 ft) and the grown measured trees' canopies over woods that fill themselves
  (simplified to every grown tree not cut — the play-clearing filters only remove trees the area
  clearings already exclude). Ground heights come from `heightAt` over the document's
  `terrainHeights`.
- `brush[i]` carries `p` (proto), document `x`/`y` in feet (unmirrored), `g` (Studio's ground height,
  ft — the builder samples its own terrain instead), `h`, `sx`, `lean`, `turn` (radians) and `tint`.
  The underbrush's own protos (briars, weeds, thicket shrubs — bush variants 6–11) are appended to
  `protos` with `brushProto: true`; variants a drawn tree already grew are deduped by geometry uuid.
- Each brush proto records `brushVariant` (the ez-shapes bush variant: briars 6–7, weeds 8–9,
  thicket 10–11); the builder picks the weeds protos off it to scatter little weeds on the mown
  fairway cover. Manifests written before this field fall back to the lean-spread read described in
  `ThunderHollowBuilder.FindWeedProtos`.
- The builder (`BuildUnderbrush`) places them mirrored about X on the scene's terrain grid, with no
  colliders (Studio's underbrush is walk-through; the runtime foliage volumes stay tree-only) and
  GPU-instanced materials: tints quantize into hue/saturation/value buckets (the spread is narrow —
  the landscape's own greens) and `ThunderHollow/LeafCutout` carries `multi_compile_instancing`.
- Deviations: Studio's distance LOD ladder (mid/far/brush versions) is not exported — every bush is
  near detail — and the water-bed height tweak is not applied (bushes in water are kept out anyway).

## Forest (manifest version 2, `src` on trees)

Courses surveyed from lidar carry trees the drawn items never name: the survey's measured trees
(`lib/lidar` `standingTrees`: grown, minus removed/cut, play-clearings, nowhere polygons, height
floor, twin dedup) and the fill of true woods areas (`three/woods` `createWoods`). A drawn-only
export drops them — Dellwood showed 160 drawn trees where the course really has ~1,474 standing
measured ones. The export grew a third phase for them:

- `standingTrees`, `grownTrees`, `playClearing`, `createWoods` and the tree-mix helpers are
  imported and called, not reimplemented; only CourseView's two inline filter shapes
  (`clearingsFor(true)` and `nowhereFor()`) are rebuilt here from the document's items.
- Every forest tree then goes through `create3dTree` — the same builder the drawn trees use — so
  proto, bark scale, tint, height and spread come out of Studio's own code. The synthetic item
  passes `radius = max(h/1.2, 0.1)` so `create3dTree`'s bush height clamp never fires, and
  `lean`/`leanDir` reproduce `Forest`'s Euler tilt.
- `trees[i]` gains `src`: absent or `"drawn"` for the hand-placed items, `"lidar"` for measured
  trees, `"woods"` for woods fill. Forest records follow the drawn ones in the manifest, and
  `Tools/UnitySceneBuild/gen-unity-data.cjs` converts every non-drawn entry to metres and appends
  it to `trees.json` in the same order, so the builder's 1-to-1 manifest join holds. Manifests
  without `src` behave exactly as before.
- Dellwood's 76 woods areas all carry `bushes=1` (brush-only), so `createWoods` contributes 0
  trees there; the forest phase added the 1,474 measured trees (export total 1,634).

## Known fidelity limits

- Studio's leaf material patches `onBeforeCompile` (hue-dependent tint, a mip/LOD alpha "cover"
  boost). Neither survives an export round-trip. The Unity side reproduces the tint as the material
  colour on the existing `ThunderHollow/LeafCutout` shader and drops mipmaps entirely on cutout
  textures, which keeps alpha binary at every level the mip-boost was compensating for.
- Near-detail geometry only (what Studio shows up close); no LOD ladder is exported.
- Bark AO maps are exported but not wired (they need a second UV set); color and normal are used.