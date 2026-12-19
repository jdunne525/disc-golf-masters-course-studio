# Plan: import any GlideLine Studio course through Course Studio

Written 2026-12-19 at `X0.(main).129` (`5957f00`); revised the same day to add the map-file format,
the GUI import path, and the runtime/creator installer split. Companion to
`docs/GLIDELINE_IMPORT_PROCESS.md`, which inventories the current pipeline stage by stage; this plan
is what changes so that the workflow splits cleanly into two kinds of user:

- **A player** downloads a **map file** from whoever built a course, and installs it through Course
  Studio's existing web interface. No Unity, no Node toolchain, no GlideLine checkout — just the
  runtime Course Studio install they already have.
- **A creator** takes a `.dgcourse` export from the online GlideLine Studio, runs the **creator
  toolchain** (a separate installer that carries the assets and the Unity dependency), and produces
  that map file.

## Goals and non-goals

**Goal.** One documented, repeatable path from a Studio `.dgcourse` export to a downloadable map
file, and one clean GUI step from map file to playable in-game map — with per-course fidelity to
Studio's own 3D view (terrain, trees, underbrush, fairways, paths/roads, buildings, signs) verified
by the existing validators.

**Non-goals for the first cut.** A course-sharing site or catalog (map files can be hosted anywhere
a ZIP can); importing non-Studio formats; editing a Studio course inside Course Studio; LOD or
streaming work; mobile/remote play.

## The boundary between Course Studio and the GlideLine tooling

Decision: **the two never merge into one program.** They meet at files, and only at files:

```
online GlideLine Studio --export--> .dgcourse document
        |  (creator machine only)
        v
creator toolchain: assets + gen-unity-data + tree export + Unity builder + course-JSON generator
        |
        v
map file (.zip)  ----downloaded, anywhere---->  Course Studio web GUI  ->  course library  ->  game
```

Why not merge them into the editor:

- The Course Editor is the *player-facing* tool: loopback-only server, classic scripts, no build
  step, installed on machines that only play. Pulling Unity, headless Chromium, npm and a GlideLine
  checkout into it would bloat every player install and turn the editor server into a build server.
- The GlideLine tooling is a *build* toolchain with heavy, occasionally-broken dependencies
  (Unity editor, Playwright, esbuild). Wiring it into the editor server means every editor bug can
  take down a build, and every build failure surfaces in player UI.
- The file boundary is already proven: the editor today *exports* course packages and the loader
  *installs* them; nothing else crosses the seam.

What **does** combine, safely: the creator toolchain's front end can be a small local script (or a
later creator-mode page in the editor, gated off by default) that shells out to the same scripts in
`Tools/` — but the player-facing editor gains exactly one new thing: **import a map file**.

## The map file format

The map file is the existing **course package** format (`Tools/New-CourseModPackage.ps1` output),
extended rather than replaced, because the runtime install path (`Install-CourseModPackage.ps1`)
and the library pointer logic already work:

```
<dellwood-blue.zip>
  manifest.json               name, version, author, min Course Studio version,
                              mapFileFormat: 1, sourceStudioDocument (name + Studio version),
                              assetStoreVersion (creator build metadata; provenance only)
  Install-CourseModPackage.ps1
  Payload/
    Courses/<id>.json          loader-format course definition (schemaVersion 2);
                               one per Studio layout when the document carries several
    Courses/<id>-card.png      card image
    Maps/<id>-map/scene.bundle
    Maps/<id>-map/trees-manifest.json
```

Properties:

- **Everything needed to play is inside.** Bundle, manifest, course JSON, card — the game reads
  only these; nothing is fetched at play time.
- **Unity is not needed to play or to install.** Confirmed against the current code: the runtime
  consumes the prebuilt AssetBundle through the game's own engine (`Runtime/MapSceneRuntime.cs`,
  BepInEx loader); the Unity *editor* is only ever needed to produce the bundle. The runtime
  installer therefore stays exactly what it is today (`Setup-CourseStudio.ps1` / release archive)
  and gains nothing heavy.
- **Version gate.** `manifest.json`'s minimum Course Studio version uses the mechanism
  `New-CourseModPackage.ps1` already writes, so an old runtime refuses a map file it cannot load
  instead of half-loading it.
- **Provenance, not dependencies.** `assetStoreVersion` and `sourceStudioDocument` are recorded for
  attribution and rebuilds (AGPL bookkeeping, `docs/PORTING_GUIDE.md`), never loaded by the game.
- **Self-contained, not a shared model file.** Measured: Thunder Hollow's `scene.bundle` is ~90 MB,
  while the *entire* GlideLine `public/` tree is 24 MB and only ~9 MB of it (ground/building/sky
  scans, sign graphics, ez models, tree atlases) ever enters a bundle. A map's size is dominated by
  per-course content — grown tree meshes (1 122 for Thunder Hollow), baked terrain, per-course
  geometry — and the tree protos are course-specific anyway (grown from the document's own seeds).
  A shared "common models" bundle would therefore save only a few MB of texture duplication per
  extra map, while adding a second download, install ordering, and a version-coupling failure mode
  (a map built against store v3 misbehaving on store v2). The format already has
  `mapScene.dependencyBundlePaths` for genuinely shared large content, so the option stays open if a
  future shared payload ever earns it — but today the map file ships whole.
- **Licensing gate stays.** Packaging an imported map already requires
  `-IncludeImportedAssets -AssetPermissionReference <source>`; the map file inherits that rule —
  a creator publishing a GlideLine-derived map records the Studio source, and the release/package
  audits keep checking attribution.

## Two installers

### 1. Runtime installer (players) — unchanged in substance

`Setup-CourseStudio.ps1` / the release archive, exactly as today: game folder detection, shared
mod loader, course library, Course Editor. **No Unity, no Node toolchain, no Studio assets.** The
only addition in this plan is the GUI map-file import (below) and its validation endpoint.

### 2. Creator installer (new) — `Setup-CourseStudioCreator.ps1`

A separate installer/artifact that layers the build capability on top of a normal Course Studio
install. What it must provide and how, cheapest first:

| Dependency | Needed for | How the creator installer gets it |
| --- | --- | --- |
| GlideLine `public/` assets (scan sheets, sign graphics, sky plates, ez models, tree atlases) | ground, scenery, signs, foliage look | **Vendored asset store** (Phase 1), shipped beside the creator installer or fetched once into `<library-root>/studio-assets/<studio-version>/` with a hash manifest. The AGPL text and `public/ez/LICENSE.txt` + `SOURCES.md` travel with it verbatim. |
| GlideLine app code (`create3dTree`, `@dgreenheck/ez-tree`) + esbuild + Playwright/Chromium | exact tree-mesh export (stage 1c) | Clone the public GlideLine repo at install time and `npm install` (recorded in the asset-store manifest), **or** pre-bake the tree protos for a course at authoring time so player builds never need it. Chromium comes from Playwright's own installer or `--chromium`. |
| Unity Editor 6000.3.27f1 (batchmode) | AssetBundle build (stage 2) | **Not redistributable as bytes.** The installer checks for a matching editor and, if absent, drives the official Unity Hub/download installer with the user's own Unity license — it cannot bundle the editor into the artifact. If this is unacceptable to users, the fallback is Phase 5's hand-off mode (see Risks). |
| Node.js | the generator scripts | Already a hard dependency of the Course Editor server; the creator installer reuses the same requirement. |

The creator installer writes a `creator` marker beside the plugin so the editor UI can show
creator-only affordances without changing player behavior.

## The GUI path (Course Studio web interface)

Yes — add it to the existing Course Editor; that is the right home and there are no blocking
issues, four things to respect:

1. **Loopback only.** `server.js` binds loopback by design and must stay that way. Consequence:
   importing happens on the machine running Course Studio; a map file received on a phone or
   another PC must be copied over first (or the editor re-run there). Acceptable, and the honest
   constraint.
2. **Read-only gate.** `DGM_COURSE_EDITOR_READ_ONLY=1` must block the new endpoint exactly as it
   blocks `/api/install` today.
3. **Validation.** The new endpoint reuses the existing rules: destination path allowlist inside
   `contentRoot` (the library), archive path-traversal rejection, refuse accidental overwrites
   without an explicit confirm, and only clean up its own staging directories — the same import
   safety rules the project's import tools follow.
4. **Restart to play.** Installing a map file does not hot-load; the editor already tells the user
   to restart the game after an install, and the new flow says the same.

The UI addition is small, in the existing file/import area (`app-files.js`):

- An **"Install map file…"** button: file picker for the `.zip`, show manifest summary (name,
  version, holes, min Course Studio version), validate, then `PUT` the package to a new
  `/api/install-package` endpoint that extracts into the library and reports per-file results.
- Failure states name the problem (bad manifest, unknown format version, id collision) instead of
  a generic error — matching the existing toast/error patterns.

This is additive: nothing in the existing export/install flows changes, and a player who prefers
scripts can still extract and run `Install-CourseModPackage.ps1` by hand (documented today in the
player guide).

## Where the data lives (storage decision, unchanged)

The runtime game never reads GlideLine data: the loader consumes the built `scene.bundle` plus
`trees-manifest.json` from the course library. Everything Studio-derived is needed only at **build
time**, so generic model data stays **separate from per-course data**, in two stores:

1. **Studio asset store (shared, generic).** Course-independent assets Studio publishes, stored
   once per machine, content-addressed by Studio version (a `manifest.json` with source
   repo/commit + per-file hashes), under `<library-root>/studio-assets/<studio-version>/…`. Players
   never download it; only creators do. Never committed to this repository.
2. **Per-course data (specific).** Everything derived from one `.dgcourse`: the `gen-unity-data`
   outputs, tree manifest, built bundle, loader course JSON, card — today's course library
   `Courses/` and `Maps/<id>-map/`, plus a git-ignored per-course build workspace
   (`_sandbox/<course-id>/` until a stable creator build folder is defined).

Separation means updating Studio textures or the tree exporter bumps one store version instead of
invalidating every installed map, and building several courses from one Studio generation is cheap.

## Phases

### Phase 1 — Vendor the Studio asset store (creator side)

- `Tools/VendorStudioAssets.ps1`: given a Studio checkout, copy the `public/` allowlist (as
  enumerated in `ImportGlideLineAssets.cjs`, plus `parts/trees-*` atlases and `looks/`) into the
  asset store and write the hash/provenance manifest.
- Point `ImportGlideLineAssets.cjs` at the store when a matching version exists; the checkout
  remains the refresh source.
- License bookkeeping: AGPL text + `public/ez/LICENSE.txt` + `SOURCES.md` verbatim in the store and
  in any release that ships Studio-derived files (`docs/PORTING_GUIDE.md`, release audit).

### Phase 2 — Parameterize the builder (one builder, N courses)

- Config-driven `course-build.json` per course replaces the Thunder literals: scene path, course
  id, GameObject prefixes (which also lets `CourseScenePatch.cs` stop matching the literal
  `"ThunderHollowTeeFurniture"`), mirror axis (default `x`; the validator decides per course), and
  sun azimuth read from the document's `style.sunAngle` / `look3d.sunFrom`.
- Keep the stale-bundle guard: delete `build/scene*` before building; fail loudly on empty output.

### Phase 3 — Course-JSON generator (removes the most error-prone manual step)

- `Tools/UnitySceneBuild/gen-course-json.cjs`: document + base course + mirror axis →
  loader-format `Courses/<id>.json` (schemaVersion 2, `mapScene`, `mapWorldBounds` from terrain
  size, `mapLighting` with `experimentalFoliageInteractions: true`, hole numbers from document
  order when `number` is absent, `par` from the document when present, `lengthMeters` from the
  tee→basket playing distance with dogleg turns, yaws from the tee/basket pair).
- Wire it into the packaging flow so `New-CourseModPackage.ps1 -IncludeImportedAssets` packages a
  generated map file with its provenance fields.

### Phase 4 — Close the Dellwood fidelity gaps (in the order they bite)

1. **Rocks** — export `rock` items in `gen-unity-data.cjs`; build them from Studio's
   `public/rocks/` scans (already copied by the asset import).
2. **`clearTrees`** — honour the hole flag by dropping trees inside the fairway corridor at build
   time (data-side; no runtime change).
3. **Shaped fairways** — consume `fairwayShape`/`fairwayShift`/`fairwayStations`; check Studio's own
   3D fairway geometry first so the definition matches what players saw in Studio.
4. **Tree fidelity** — per-item `leaf`/`variant` where the export harness honours them; decide
   whether `lidar.trees` should seed placed trees when a course places few (investigate what online
   Studio renders in 3D first).
5. **Multi-layout — settled design.** Studio layouts are first-class: a layout is
   `{name, tee: TeeLevel, pin: PinPosition}` (six tee levels, pins A–D), Studio auto-generates one
   per placed tee level, and Dellwood ships three (Blue/White/Red) with all 25 tee pads and 27
   baskets in the document. The per-layout difference in the scene is only the tee furniture (pads
   and signs at that level's pads); terrain, trees, scenery and fairways are identical, and basket
   placement is runtime data (`mapTeePosition`/`mapBasketPosition` in the course JSON). So a map
   file carries **all of the document's layouts as multiple course records over one shared map
   folder**: the builder emits one scene per layout's tee furniture into a single bundle
   (`scene-<layout>` asset paths — `mapScene.scenePath` selects the scene inside the bundle), the
   package holds one course JSON per Studio layout (`<course>-<blue>`, `<course>-<white>`, …, each
   with its own tee/basket positions and a shared `trees-manifest.json`), and the player sees one
   selector card per layout, like Studio's own layout list. If multi-scene-per-bundle proves flaky
   in the runtime, the fallback is one map folder per layout inside the same ZIP (still one
   download, no runtime change), and the last resort stays activeLayout-only.

   Mixed layouts — a round that alternates pads and pins hole by hole — are **not** a Studio layout
   (Studio's layout is one tee+pin for every hole) and are authored in **Course Studio**: the
   loader format is per-hole (`mapTeePosition`/`mapBasketPosition`/`teeVariant`/`pinVariant` per
   hole, editable in the editor). For any mix to have geometry, the builder puts **every** pad and
   pin the document places into the shared scene, not just the selected layout's furniture; the
   uniform per-layout records above then become a convenience on top, not a restriction.

### Phase 5 — Creator toolchain front end + creator installer

- `Setup-CourseStudioCreator.ps1` per the table above (asset store, Studio repo/npm/Playwright,
  Unity editor check-or-drive, creator marker).
- A `Tools/ImportStudioCourse.ps1` (or thin Node orchestrator) that runs the whole chain for a
  `.dgcourse` file — validate document → resolve asset store → gen-unity-data → tree export →
  builder → gen-course-json → package — and reports each stage. When Unity or the tree harness is
  unavailable it emits everything up to the data files and prints the documented hand-off command
  instead of failing silently (honest boundary, per Risks).

### Phase 6 — Runtime GUI import (the player path)

- `POST/PUT /api/install-package` in `server.js`: receive the map-file ZIP, validate manifest and
  format version, extract through the existing allowlist/staging rules, honour
  `DGM_COURSE_EDITOR_READ_ONLY=1`, report per-file results.
- "Install map file…" button and flow in `app-files.js` / `index.html` per the GUI section above;
  `node --check` and `node --test` for the new server route alongside `TestCourseEditorExport.cjs`.

### Phase 7 — Acceptance

- Import Dellwood end-to-end: creator toolchain produces the map file; install it on a second
  machine's Course Studio through the GUI; both validators pass; in-game the terrain reads, trees
  stand on ground, holes play, foliage drags.
- Re-import Thunder Hollow to prove no regression (baseline: 1 122 trees, worst plan offset
  0.0070 m, mirror x).
- A stranger-test: player guide + creator guide written from this plan alone must be enough
  without this repo's history.

## Risks

- **Unity is the irreducible dependency for building.** The editor cannot be redistributed as bytes
  in the creator installer; the installer can only check-for-or-drive the official installer with
  the user's own license. If a creator-less path is ever required, the options are (a) a
  prebuilt-bundle build service, (b) an in-browser glTF→bundle path (large, uncertain), or (c) the
  documented hand-off mode of Phase 5. The runtime is and stays Unity-free.
- **Studio export schema drift** — documents carry `version: 1` but no validated schema; the
  creator tool's document probe must refuse with a readable message naming the missing field.
- **AGPL scope** — anything distributed containing Studio `public/` files, exported tree meshes, or
  map files derived from them is derivative work; the asset-store manifest, the packaging
  `-AssetPermissionReference` gate, and `Tools/TestReleasePackage.ps1` must keep telling the truth
  about what shipped.
- **Mirror/chirality** is per-course; every import runs `VerifyWorldMapping`, never inherits
  Thunder Hollow's `x`.
- **GUI import surface** is small but it is new write access to the library: it must pass the same
  overwrite-refusal and traversal tests as the existing install path before it ships.

## Open questions to settle before implementing (person's calls; defaults proposed)

1. **Base course/layout for generated courses.** The loader clones a runtime layout from a real game
   course (`baseCourse`), so every generated course must name one. Default: the creator tool offers
   a dropdown of the game's original courses (MinokaSprings, CanonPark, …) and records the choice in
   the map-file manifest; no silent global default.
2. ~~Mirror axis per course.~~ **Settled:** GlideLine exports are chirality-consistent, so every
   course mirrors about **x** by default — Thunder Hollow's approach. No user-facing switch. The
   per-course `mirrorAxis` config key stays in the builder for safety, and `VerifyWorldMapping`
   still runs as an automated check, but nothing asks the person.
3. **Course card image.** Default: derive the card from the document's embedded background photo
   (every document carries one); the existing editor card flow stays available for replacement.
4. **Course id / name collisions in a library.** Default: refuse to overwrite an installed map with
   a different content hash; require an explicit `--Overwrite`-style confirm, matching the project's
   existing overwrite-refusal rule. Same-name different-content is an error, not a merge.
5. **Unity version tolerance in the creator installer.** Default: require exactly the builder's
   tested version (6000.3.27f1) and refuse others, because interop/URP behaviour has bitten before;
   widening the range is a later, tested change.
6. **Where the creator toolchain lives.** Default: in this repository under `Tools/` (the scripts
   are already here), with the creator installer as an extra release artifact — not a separate repo,
   to keep one review and one history.
7. **Acceptance course.** Default: Dellwood (Blue layout, `activeLayout`) is the end-to-end acceptance
   course, with Thunder Hollow re-imported as the no-regression baseline. In-game verification needs
   a person at the keyboard for the consolidated pass.

Things that do **not** need a decision: document schema probing details, asset-store hashing,
endpoint safety rules (all follow existing project rules), and the `lidar.trees` question (an
investigation item inside Phase 4, decided from what online Studio actually renders).

## Explicit decisions made here (and why)

- **Map file = the existing course package, extended** (manifest provenance + format version)
  rather than a new container: the installer, library pointer and validation rules already work and
  are already tested.
- **Map files are self-contained; the shared model store lives on the creator side only.** The
  shared payload is ~9 MB of textures against a ~90 MB bundle dominated by per-course geometry, so
  sharing buys little per map and costs version coupling; the asset store exists to make *building*
  cheap, not to make *downloads* smaller.
- **Separate installers**: runtime stays light and Unity-free (the runtime never needed Unity —
  verified: the loader consumes prebuilt bundles through the game's engine); the creator artifact
  carries the heavy, optional build dependency so players never see it.
- **No merger of the two toolchains**; they meet at the `.dgcourse` file (creator input) and the
  map file (player input). The editor gains exactly one import button.
- **Separate stores** (generic assets vs per-course data) because the game never touches Studio
  data at runtime, most users only play, and a shared versioned store makes multi-course builds and
  Studio updates cheap.
- **Studio's repo is the only model source** — no hand-authored stand-ins; fidelity and attribution
  both come from vendoring `public/` verbatim.
- **All Studio layouts ship in one map file** as multiple course records over one shared map
  folder (one scene per layout's tee furniture in a single bundle), because the layouts already
  exist in the document, the per-layout scene difference is only tee furniture, and one download
  keeps the player path simple. Fallbacks: per-layout map folders in the same ZIP, then
  activeLayout-only.
- **Hole order = document order** when `number` is absent, matching what stage 1b already does, and
  recorded in the generated course JSON so the card order is reproducible.