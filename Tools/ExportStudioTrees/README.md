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

## Known fidelity limits

- Studio's leaf material patches `onBeforeCompile` (hue-dependent tint, a mip/LOD alpha "cover"
  boost). Neither survives an export round-trip. The Unity side reproduces the tint as the material
  colour on the existing `ThunderHollow/LeafCutout` shader and drops mipmaps entirely on cutout
  textures, which keeps alpha binary at every level the mip-boost was compensating for.
- Near-detail geometry only (what Studio shows up close); no LOD ladder is exported.
- Bark AO maps are exported but not wired (they need a second UV set); color and normal are used.