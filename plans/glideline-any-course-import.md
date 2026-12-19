# Plan: import any GlideLine Studio course through Course Studio

Written 2026-12-19 at `X0.(main).129` (`5957f00`). Companion to
`docs/GLIDELINE_IMPORT_PROCESS.md`, which inventories the current pipeline stage by stage; this plan
is what changes so that a stranger can do the whole thing:

> Build a course in the online GlideLine Studio → export it with Studio's export tool → drop the
> `.dgcourse` file into Course Studio → get a fully detailed, playable map with all the right models,
> using only Course Studio.

The Canyons at Dellwood document (`maps/The Canyons at Dellwood-disc-golf-disc-golf-course.dgcourse (5).json`)
is the worked example: it is a real-world LiDAR-scanned course whose document is richer than
Thunder Hollow's, and its gaps are the ones an arbitrary course will hit.

## Goals and non-goals

**Goal.** One documented, repeatable import path from a Studio `.dgcourse` export to an installed
map, driven by a tool inside Course Studio, with per-course fidelity to Studio's own 3D view
(terrain, trees, underbrush, fairways, paths/roads, buildings, signs) verified by the existing
validators.

**Non-goals for the first cut.** Publishing/sharing courses between players (the course library and
`New-CourseModPackage.ps1` already cover packaging); importing non-Studio formats; editing a Studio
course inside Course Studio; LOD or streaming work.

## Where the data lives (the storage decision)

The runtime game never reads GlideLine data: the loader consumes the built `scene.bundle` plus
`trees-manifest.json` from the course library. Everything Studio-derived is needed only at **build
time**. That settles the task's open question — generic model data should be **separate from
per-course data**, in two stores:

1. **Studio asset store (shared, generic).** Course-independent assets Studio publishes: the
   ground/road/building scan sheets, sign graphics, sky/backdrop plates, ez grass/flower models,
   bark/leaf atlases, and the exported tree-mesh protos. Stored once per machine, content-addressed
   by Studio version (a small `manifest.json` recording source repo/commit + file hashes), under
   the course library's parent or a sibling folder — proposed:
   `<library-root>/studio-assets/<studio-version>/…`. Most users only *play* courses, so they never
   need this store at all; only whoever builds a map does. It is never committed to this repo
   (AGPL derivative assets; see `docs/PORTING_GUIDE.md` and `THIRD_PARTY_NOTICES.md`).
2. **Per-course data (specific).** Everything derived from one `.dgcourse` document: the
   `gen-unity-data` outputs (`terrain/trees/ground/scenery/holes.json`), the tree manifest, the
   built bundle, the loader course JSON, the card. These stay exactly where they are today:
   course library `Courses/` and `Maps/<id>-map/`, plus a git-ignored build workspace per course
   (`_sandbox/<course-id>/` until a stable build folder is defined).

Keeping them separate means updating Studio's textures or the tree exporter invalidates one store
version, not every installed map, and a shared asset store makes building five Dellwood-layout
courses cheap.

## Tools necessary, and where the models come from

| Tool | Status | Source of its inputs |
| --- | --- | --- |
| `Tools/ImportGlideLineAssets.cjs` | exists, generic | A local GlideLine Studio checkout's `public/` tree (AGPL-3.0). Models/textures come **only** from there — Studio's repo is the single source; nothing is hand-authored. |
| `Tools/UnitySceneBuild/gen-unity-data.cjs` | exists, generic (verified on 2 documents) | The `.dgcourse` document itself. |
| `Tools/ExportStudioTrees` | exists, argument-driven | Studio's own `create3dTree` (`@dgreenheck/ez-tree`) run headless; needs the Studio checkout + npm install + Playwright. |
| `Tools/UnitySceneBuild/ThunderHollowBuilder.cs` | Thunder-named literals | The generated data files + exported tree meshes. |
| Course-JSON assembly | **manual today** | The document + a base course's layout ids. |
| `Tools/VerifyGlideLineHoles.cjs`, `VerifyWorldMapping.cjs` | exist, generic | The document + installed course JSON. |
| Unity (headless batchmode) | external | The game's Unity version (6000.3.27f1 per builder header); interop stubs per `docs/AI_PROJECT_GUIDE.md`. |
| Node + a headless Chromium | external | Studio checkout's Playwright, or any Chromium via `--chromium`. |

The two external dependencies that block "Course Studio only" are **the Studio checkout** (asset
store source + the tree export harness) and **Unity** (bundle build). Phase 1 below removes the
checkout by vendoring the asset store; the Unity dependency is the hard one and is addressed in
Phase 3 options.

## Phases

### Phase 1 — Vendor the Studio asset store (kills the checkout dependency for assets)

- Add `Tools/VendorStudioAssets.ps1` (or extend `ImportGlideLineAssets.cjs`): given a Studio
  checkout, copy the full `public/` allowlist (already enumerated in that script, plus
  `parts/trees-*` atlases and `looks/`) into `<library-root>/studio-assets/<studio-version>/` and
  write a `manifest.json` (source URL/commit, date, per-file SHA-256).
- Extend the license bookkeeping: the store's manifest records provenance; a release that ships any
  of these files must carry the AGPL text and `public/ez/LICENSE.txt` + `SOURCES.md` verbatim, per
  `docs/PORTING_GUIDE.md`. Building locally needs no sign-off.
- Point `ImportGlideLineAssets.cjs` at the store instead of the checkout when a matching store
  version exists; the checkout remains the fallback and the refresh source.

### Phase 2 — Parameterize the builder (one `CourseMapBuilder`, N courses)

Rename/extend `ThunderHollowBuilder.cs` into a config-driven builder; a small
`course-build.json` per course replaces the literals:

- `scenePath`, `courseId`, GameObject name prefixes (also fixes the runtime's
  `"ThunderHollowTeeFurniture"` check — emit a stable `<id>TeeFurniture` or read the name from the
  course JSON instead of matching a literal in `CourseScenePatch.cs`).
- `mirrorAxis` (default `x`; the validator decides, never assume) and `sunAzimuthDeg` read from the
  document's `style.sunAngle` / `look3d.sunFrom` in `gen-unity-data.cjs` and passed through, so
  Dellwood's `sunFrom: 240` lands instead of Thunder's baked `-250`.
- Keep the stale-bundle guard: delete `build/scene*` before building, and fail loudly if
  `BuildPipeline` produced nothing.

### Phase 3 — Close the Dellwood fidelity gaps (in the order they bite)

1. **Course-JSON generator** — `Tools/UnitySceneBuild/gen-course-json.cjs`: document + base course
   + mirror axis → loader-format `Courses/<id>.json` (schemaVersion 2, `mapScene`,
   `mapWorldBounds` from terrain size, `mapLighting` with `experimentalFoliageInteractions: true`,
   hole numbers from document order when `number` is absent, `par` from the document when present,
   `lengthMeters` computed from the tee→basket playing distance with dogleg turns, yaws from the
   tee/basket pair). This removes the most error-prone manual step.
2. **Rocks** — export `rock` items (`boulder`/`block`) in `gen-unity-data.cjs` and build them in
   the builder from Studio's `public/rocks/` scans.
3. **`clearTrees`** — honour the hole flag by dropping trees inside the fairway corridor at build
   time (data-side; no runtime change).
4. **Shaped fairways** — consume `fairwayShape`/`fairwayShift`/`fairwayStations` for the grass
   override and corridor definition; check Studio's own 3D fairway geometry first so the definition
   matches what players saw in Studio.
5. **Tree fidelity** — use per-item `leaf`/`variant` where the export harness can honour them;
   decide whether `lidar.trees` should seed placed trees when a course places few (investigate what
   the online Studio actually renders in 3D first).
6. **Multi-layout** — decision: emit one loader course per Studio layout (each with its own
   `baseLayout`/tee level) or import `activeLayout` only. Recommendation: `activeLayout` only for
   the first cut; a "layout" picker in the import tool later.

### Phase 4 — The Course Studio import tool ("import any course" button)

A Course Studio feature (editor page + `server.js` endpoint) that runs the whole chain for a chosen
`.dgcourse` file and reports each stage:

1. Validate the document (schema probe: version, canvas, gridSize, terrainHeights, holes with
   tee/basket pairs in the active layout; refuse with a readable message otherwise).
2. Resolve the Studio asset store (Phase 1), vendoring from a configured checkout path if missing.
3. Run `gen-unity-data.cjs`, then `ExportStudioTrees` (headless; falls back to `StudioTreeKit`
   shapes with a visible warning if no Chromium/Studio harness is available).
4. Run the parameterized builder (Phase 2) in headless Unity; on any Unity absence, the tool can
   emit everything up to the data files and hand off a documented "build on a machine with Unity"
   command — honest about the boundary rather than pretending.
5. Generate the course JSON (Phase 3.1), assemble the library layout (`Courses/`, `Maps/<id>-map/`),
   and run both validators, reporting results in the editor UI.

### Phase 5 — Acceptance

- Import Dellwood end-to-end through the tool; both validators pass; in-game: terrain reads, trees
  stand on ground, holes play, foliage drags.
- Re-import Thunder Hollow to prove no regression (its numbers are the validators' baseline:
  1 122 trees, worst plan offset 0.0070 m, mirror x).
- A stranger-test: the process document plus the tool must be enough without this repo's history.

## Risks

- **Unity is the irreducible dependency** for bundle building. Options if "Course Studio only" must
  hold on a machine without Unity: (a) a prebuilt-bundle service (out of scope here), (b) an
  in-browser glTF→bundle path (large, uncertain), (c) ship the builder as a documented remote step.
  Phase 4's hand-off mode is the honest first answer.
- **Studio export schema drift** — the documents carry `version: 1` but no validated schema; the
  tool's step-1 probe is the guard, and a schema-failure message must name the missing field.
- **AGPL scope** — anything distributed that contains Studio `public/` files or exported tree meshes
  is derivative; the asset-store manifest and the release audit (`Tools/TestReleasePackage.ps1`)
  must keep telling the truth about what shipped.
- **Mirror/chirality** is per-course; the tool must run `VerifyWorldMapping` per import, not inherit
  Thunder Hollow's `x`.

## Explicit decisions made here (and why)

- **Separate stores** (generic assets vs per-course data) because the game never touches Studio data
  at runtime, most users only play, and a shared versioned store makes multi-course builds cheap
  and Studio updates cheap to roll forward.
- **Studio's repo is the only model source** — no hand-authored stand-ins; fidelity and attribution
  both come from vendoring `public/` verbatim.
- **`activeLayout` only** for the first multi-layout cut: the loader format is one record per
  layout set, and a layout picker is a UX problem best solved after one course plays in game.
- **Hole order = document order** when `number` is absent, matching what stage 1b already does, and
  recorded in the generated course JSON so the card order is reproducible.