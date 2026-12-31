# How water works in Disc Golf Masters, and how an imported map gets it

Written from the reads made on 2026-12-26 on Knoch Knolls and The Canyons at Dellwood.

## The game's own water

DGM ships one water shader: `Shader Graphs/WaterShader`. It is **depth-based**, and the stock courses
all place their water near the scene's **y 0**. Two things follow from that:

1. **It compares the sheet with the opaque scene depth.** Ground standing in front of the sheet
   discards that part of the sheet. A sheet laid *under* the ground mesh paints as nothing.
2. **It paints a sheet near y 0, not at any height.** The graph is authored against the plane the game's
   own water sits at. A sheet written high above that plane is discarded even when nothing stands in
   front of it.

Reads that establish this, all in game:

| case | sheet height | result |
| --- | --- | --- |
| Knoch Knolls river, as the survey sits it | y ≈ -0.3 m | reflective water |
| Knoch Knolls river forced up 5 ft | y ≈ +1.5 m | reflective water |
| Dellwood channel, as the survey sits it | y ≈ 5.9 m | nothing painted, while the builder's Lit material painted the same mesh |
| Dellwood channel forced to a flat 0.2 m | y ≈ 0.2 m | reflective water |

So the cutoff is somewhere between 1.5 m and 5 m, and the safe place is **within a metre or two of
y 0**.

Other imported water (foreign maps, not the GlideLine builder's sheets) is rebound onto that
 graph (`Runtime/ImportedWaterMaterials.cs`): it copies a live course water material when the loaded
scene exposes one, otherwise it takes the graph on its own inputs. The log line says which:
`game-water migrations=1`, `Rebound imported water material 'PondWater' to the game water from
<shader fallback [Shader Graphs/WaterShader]> (queue=3000)`.

## The water tile (GlideLine imports)

Because the game shader only paints near y 0, GlideLine imports do not use it for their rivers:
the builder drapes each sheet at its own banks' level - at any elevation - on one shared
material, `Water Surface Mat`, and the loader **dresses that tile in place** instead of
rebinding it. Dressing (`ImportedWaterMaterials.DressWaterTile`) keeps the URP Lit shader
and sets the water look on it: dark neutral grey `_BaseColor` (no blue at all) at alpha 0.35
over the muddy bed, so only the sky reflection can make it blue, `_Smoothness` 0.97 and white
`_SpecularColor` with environment reflections for a mirror-like sky reflection, transparent
render queue 3000, and (on fresh builds) a ripple `_BumpMap` so it breaks up under the sun.
The sheet's vertices already carry its local height, so a high reach (Dellwood's channel at
5.8 m) paints exactly like a low one. The log line is `water tiles dressed on local levels=1`.
Original material state is snapshotted and restored at course cleanup, like a migration.

**Read in game 2026-12-29/30 (Dellwood hole 2):** the appearance is right — mirror-like
reflection, pale and translucent, dark grey base with blue only from the sky — and must not
change. The height was about 3 ft too high over the banks; that was fixed by the steep-bank
lift going from 1.5 ft to -1.5 ft (see **Level** above), which moves only the sheet. Re-check
the height on the next hole 2 look; do not retune the colour or smoothness.

**Good viewing spot (future reference):** (614.21, 5.23, 209.82), turned roughly 45° right
of the hole 1 basket from that location — the water reads correctly from there.
Gameplay water is unaffected: hazards and OB follow the sheet's own triangle heights via
`water-manifest.json`, at any elevation.

There is no datum shift and no high-reach cap any more. The old plan shifted the whole map so
hole 2's water sat at `WATER_ANCHOR_FT - WATER_DROP_FT` and lowered ground around high reaches
to that plane; that distorted surveyed terrain to satisfy a shader that no longer renders
the sheets. `gen-unity-data.cjs`, `gen-course-json.cjs` and `VerifyGlideLineHoles.cjs` now
keep surveyed heights everywhere and carve only the bed inside each outline below the sheet's
local level. `--water-drop` is accepted by the import scripts for compatibility and ignored.

The game also has a `Water` layer. A disc that lands on it reads as wet, and the loader registers each
surface as a hazard from the outlines in `water-manifest.json` beside the bundle.

## What the map data has to supply

Studio's document gives an outline, not a depth. Three separate jobs, all in the import chain:

**Level.** `Tools/UnitySceneBuild/waterBed.cjs` reads the banks `OUTER_BANK_FT` (14 ft) *past* the
outline — a bank is land, and the survey flattens anything under water — and sets the sheet at the
lowest of them plus the outline's lift. The lift is chosen per outline from the document itself, not
per course: an outline whose banks barely vary (interquartile range ≤ 3 ft) takes `FLAT_BANK_LIFT_FT`
(0.7 ft, the lift read in game on Knoch Knolls hole 3), because on flat floodplain banks the lowest
bank is the local bank, so -1.5 ft also puts the sheet under the floodplain ground beside the
channel and only the carved ribbon shows (Knoch Knolls read as 1-2 m wide after the -1.5 ft
change). Every other outline keeps `LIFT_FT` (-1.5 ft), so the sheet lies 1.5 ft under the lowest
nearby bank and the banks rise out of the water; on steep banks the lowest bank within reach is a
distant low point, so a higher lift would float the sheet over the local banks (Dellwood hole 2,
2026-12-29/30, read about 3 ft too high at +1.5 ft). The lift is written into `ground.json` as
`liftFt` per water area, so a rebuild reproduces it with no course-specific setting. Still water
keeps one level; a river slopes along its banks, which the scene builder recomputes per cell from
the nearest bank within `REACH_FT`. The bed floor is `level - lift - bedDepthFt`, so the bed does
not move when the lift changes — only the sheet does.

**Bed.** The heightmap inside the outline is carved under that level so the water has real depth: the
floor is `level - lift - bedDepthFt(distance to the outline)`, floored at `BED_FLOOR_FT`. Texels
The sheet is inset by about a cell from the drawn edge, where the mesh interpolates from the bed up
to the surveyed bank — the ground past the outline is not carved, so banks rise out of the water as
they do in Studio. The bake paints the bed as mud and silt and
leaves it out of the hillshade, so a trough does not read as a dry ditch.

**No datum.** The map keeps its surveyed absolute heights. Each sheet's level, bed and
banks are written at their local heights (sheet-minus-lift for `uniformLevelFt`, so the
builder's `h + liftFt` lands the sheet on its level), and the tile drapes at that level
wherever it stands. The sheet is inset by about a cell from the drawn edge, where the mesh
interpolates from the bed up to the bank. High reaches are not lowered: Dellwood's hole 2
channel keeps its surveyed height and paints on the dressed tile.

## Where the sheet actually ends

The scene builder drapes a ~1 m grid over the outline widened by `shoreFt` (Studio's `SHORE_FT`, 26 ft)
and marks a cell wet when the ground under it lies below the level **and** the cell is inside the
outline or within the shore band of it. A quad is emitted only when all four corners are wet.

So:

- **Inside the outline the water is always full.** The bed is carved below the level, so every cell
  there is wet. Dellwood's lake area carries 6,397 wet cells against a drawn outline of 6,399 m².
- **Past the outline it follows the ground.** The sheet runs up to 26 ft beyond the drawn line and
  stops where the ground rises out of the water. That is intentional: Studio's outline is only roughly
  where the water ends. Knoch Knolls' stream is drawn with per-point `widths` factors (42-108 ft
  across), so its ribbon covers 10,328 outline cells, all wet inside, instead of the 6 ft even
  ribbon the chain used before `widths` were honoured. A Dellwood rebuild with the current chain
  keeps all three lifts at -1.5 ft and both area surfaces byte-identical; only its stream ribbon
  follows its drawn `widths` (up to ~3.9 m wider where Studio dragged the banks out), at the same
  level. Verified in game 2026-12-30/31: all 12 Knoch river-centre probes read the sheet above the
  ground, and Dellwood's stream probes read above the ground at the installed bundle.
- **The edge stair-steps** at 1 m where the mask alternates wet and dry. It is visible looking across
  the near bank. Ramping the bed out to the shoreline would smooth it, at the cost of laying water over
  ground the map draws as bank, so it is left alone.
- **The hazard is the drawn outline, not the sheet.** `water-manifest.json` writes the outline the map
  drew (`{"surfaces":[{"name":"Water Surface 1","outline":[[x,z],...],"depthFt":[lo,hi],
  "outlineDepthFt":[lo,hi],"outlineDepthMeanFt":mean}`), and the loader registers OB from those points.
  Water you can see past the outline is not wet for the game. `outlineDepthFt` describes the carved bed
  inside the outline; `depthFt` includes the shallower shore band.
- **A disc in the water lands on the bed.** The loader cuts ground collision triangles that rise above
  the waterline inside a water footprint, and keeps the triangles at or below it. Cutting the bed itself
  leaves nothing under the surface and a submerged disc falls forever.

## Exporting a fresh level

Yes — a fresh export through the chain gets working water, because the level, bed and plane rules live
in the committed tools, not in a fix applied to a bundle. The chain is:

1. Serve the document and export trees:
   `Tools/StudioExportServers.ps1 -Action start -DocumentPath maps/<doc>.json`, then
   `Tools/ExportStudioTrees/run-export.cjs --doc maps/<doc>.json --unity _sandbox/thunder-unity --glideline G:/work/git/GlideLine`.
   Servers are started and stopped **by tracked PID**; never by image name.
2. Generate scene data: `node Tools/UnitySceneBuild/gen-unity-data.cjs <doc> Assets/Data --course-id <id>`.
   The `water:` line names each outline, whether it flows, its level, and how many cells it carved.
3. Build the scene: Unity batchmode `-executeMethod ThunderHollowBuilder.Run`. The log reports
   `water surface N over X wet cell(s), depth a..b ft, mean m ft; inside the outline K cell(s) ...`.
4. Install with backup: `Tools/InstallImportedMapFiles.ps1 -CourseId <id> -BackupDirectory ...`, plus
   `Tools/ExportSurfacesManifest.cjs` for `surfaces-manifest.json`.
5. Validate: `Tools/ValidateCoursePackage.ps1`, `Tools/VerifyGlideLineHoles.cjs` (fails a surface whose
   bed never reaches 0.5 ft, or averages under it, which is a flat sheet the player reads as ground).

Things that still bite:

- **The tree export has to match the data you build.** `trees.json` and `studio-tree-export/manifest.json`
  are from *one* document; the builder refuses a mismatch, and a stale manifest from the last course is
  easy to leave behind. Check the doc server actually serves the document you think it does.
- **Unity can hand a batch build its cached import** of a data file the generator rewrote; the builder
  reads `Assets/Data/*.json` from disk for that reason.
- **Water far above y 0 in the survey** keeps its local level: the sheet drapes at the banks'
  height and the bed inside the outline is carved below it, while the ground outside the outline
  stays surveyed. Tee pads and baskets near a river keep their surveyed heights — read a hole
  near the water once after exporting a hilly course to confirm the channel, not the fairway,
  is what moved.

## Proving it in game

Exact positioning, not screenshots alone: `debug-view.txt` and `debug-teleport.txt` beside the loader,
and `debug-water-sheet.txt` with `probe x z` lines, which answer the ground physics sees and the height
of every sheet reaching that spot:

```
probe (634.0, 212.0) in 'The Canyons at Dellwood': ground y=-2.0 | 'Water Surface 3' sheet y=-0.2 ABOVE the ground
probe (24.6, 176.0) in 'Knoch Knolls Park Disc Golf Course': ground y=-0.9 | 'Water Surface 1' sheet y=-0.3 ABOVE the ground
```

An A/B with `debug-no-water-render.txt` says whether the pixels are the sheet or the ground beneath it.
`debug-water-lit.txt` forces the builder's Lit material, which separates "mesh is there" from "the graph
paints it". Finish a debug run with `Tools/DisableDebugSettings.ps1`: it clears the markers and restores
the TechDisc harness keys for normal play, keeping `course-library.txt`.
