# Import and validation tools

The dotnet-run checks below require an SDK. Use the current .NET 10 SDK for contributor work; .NET 6 remains a legacy fallback because the plugin targets the game's observed .NET 6 host. These pure-code check projects also target net6.0. With .NET 10, the scripts suppress only the SDK's out-of-support target warning and use major runtime roll-forward if .NET 6 is not installed; this does not run the game plugin on .NET 10. Maintainer checkouts with .tools\dotnet\dotnet.exe should use the project-local SDK and CLI-home setup in the AI project guide. The release archive omits .tools; a runtime-only dotnet on PATH cannot run SDK commands.

Run Tools/TestOfflineChecks.ps1 from the source root to execute the contributor checks without a local DGM installation. It prefers a stable .NET 10-or-newer SDK and falls back to the project-local .NET 6 SDK, uses isolated temporary .NET/NuGet state, and checks converters, package validation, editor scripts, PowerShell syntax, and all seven pure C# check projects. The Windows GitHub Actions workflow runs the same command. This does not compile the game plugin against DGM assemblies or replace the full release preflight below.

Run the complete offline release preflight from the source root with `.\Tools\TestReleasePreflight.ps1 -ReferenceGameRoot 'C:\Games\Disc Golf Masters'`. It checks build/install preservation, converter and package-validation fixtures, the tracked synthetic sample, blocked/allowed release-asset policy examples, Git ignore boundaries in a disposable repository, Course Editor Node tests, and all pure C# check projects. Add `-ArchivePath '<path to the exact ZIP>'` to audit and install-test that archive. The script uses disposable fixtures and does not install into or start the reference game; it does not replace a clean real-game launch.

Run `dotnet run --project .\Tools\CourseLoadingChecks\CourseLoadingChecks.csproj` to check selector loading delays, layout stability and timeout behavior without Unity. This does not test the in-game overlay.

Run `dotnet run --project .\Tools\CoursePreviewChecks\CoursePreviewChecks.csproj` to check course-definition fingerprints and UTF-8 BOM handling. This does not test camera rendering or the badge in-game.

Run `dotnet run --project .\Tools\ImportedCoursePlannerChecks\ImportedCoursePlannerChecks.csproj` to check the pure long-hole selection on synthetic samples. It does not test Unity physics, fairway reachability or water.

For authors building a native importer for another game, see [the converter adapter guide](../docs/CONVERTER_ADAPTERS.md) for the coordinate contract, shared package flow, fixture requirements, and support-claim boundaries.

All tools are Windows PowerShell scripts. Run commands from the source project folder or release archive root, and always pass the game's `PluginDirectory` explicitly. The scene converters refuse existing outputs. The layout converter only replaces existing JSON/card files when you pass `-Overwrite`; it restores both if validation fails.

## BONELAB PC pallet adapter

Use `ConvertBonelabPallet.ps1` with the PC pallet folder produced by Marrow SDK or a ZIP containing that folder's files. A mod.io page URL is a source reference, not converter input; download and extract the PC mod first, or point the tool at the locally installed packed pallet folder. The source must contain one `catalog_*.json`, one `.pallet.json`, and the bundle files referenced by the catalog. This converter targets PC pallets; Quest-only bundles have not been verified in DGM's Windows player. It extracts one selected Unity scene plus common shared bundles and explicit dependencies, then calls `Modules/CoursePackage.psm1` to write the DGM course package.

~~~powershell
.\Tools\ConvertBonelabPallet.ps1 `
  -ArchivePath 'C:\Maps\Author.MapName' `
  -SceneName 'Gm_HoodCorner Day' `
  -Id 'bonelab-hoodcorner' `
  -CourseName 'Hood Corner DGC' `
  -PluginDirectory 'C:\Games\Disc Golf Masters\BepInEx\plugins\CustomCourseLoader'
~~~

You can pass a ZIP instead, for example `-ArchivePath 'C:\Maps\Pallet.zip'`. The folder form works directly with the packed PC output described by the [official Marrow SDK packing guide](https://github.com/StressLevelZero/MarrowSDK/blob/main/Docs/BuildPallet.md).

The ID must be unique. Review the source's sharing terms before distributing converted files. The converter creates default hole records; it does not extract BONELAB tee/basket placements or scoring rules.

## GlideLine Studio course-document adapter

Use `ConvertGlideLineCourse.ps1` with one course document saved by GlideLine Studio (the JSON file, commonly named `<course>.dgcourse.json`). It writes interchange JSON with `coordinateSpace: 'courseOffsets'`; `ConvertCourseLayoutJson.ps1` then writes the DGM course JSON and card. GlideLine plans in feet with `x` east and `y` south, so the adapter converts feet to metres and turns the plan into each hole's own right/forward frame. `units` only changes how GlideLine displays distances, so it is never read as a scale.

The adapter needs the base course's per-hole distances and tee/pin variants: pass the Course Editor catalog with `-CatalogPath` (the generated `CourseEditor/catalog.js` inside the plugin folder), or give every hole's base distance in `-BaseLengths`. It stops rather than guessing. With no `-BaseCourse` or `-BaseLayout` it searches the catalog's built-in courses and takes the layout with the same hole count whose per-hole distances sit closest to the ported course's, because a hole laid onto a base hole of a very different length would drag its basket a long way across the base ground; name a course and layout when you want a particular ground. Each ported hole writes `basketAnchor: "tee"`, so its basket lands on the hole's own tee-to-basket vector measured from the base tee, which needs nothing about where the base basket stands. `-TeeLevel` and `-Pin` choose the GlideLine tee colour and pin when the document holds several, `-ObZones $false` drops out-of-bounds polygons, and the layout file is only replaced with `-Overwrite`.

`-LayoutFile <plan>` ports a **hole plan** instead of the document's own layout list: a `Tools/CourseLayouts.cjs` layout file (schema version 2) says which Studio hole each game hole plays, its tee, pin, par and game tee pad, and how many holes the course plays. `-PlanLayout <id>` ports one layout of that plan; without it the plan's default layout is ported. The played holes are scored against the base holes in the plan's order, not the document's order, and a hole whose Studio hole the document no longer carries is reported rather than guessed.

~~~powershell
.\Tools\ConvertGlideLineCourse.ps1 `
  -ProjectPath 'C:\Maps\thunder-hollow.dgcourse.json' `
  -LayoutPath 'C:\Maps\thunder-hollow.layout.json' `
  -CatalogPath 'C:\Games\Disc Golf Masters\BepInEx\plugins\CustomCourseLoader\CourseEditor\catalog.js' `
  -CourseId 'thunder-hollow'

.\Tools\ConvertCourseLayoutJson.ps1 `
  -LayoutPath 'C:\Maps\thunder-hollow.layout.json' `
  -PluginDirectory 'C:\Games\Disc Golf Masters\BepInEx\plugins\CustomCourseLoader'
~~~

Ported: hole order, the played layout's tee colour and pin, the tee-to-basket line with its doglegs, the tee's aim, each hole's length and par (GlideLine's own PDGA rule, so climb, doglegs and foliage carry the par), and out-of-bounds areas and lines as per-hole OB polygons clipped to that hole's corridor. Left out: the terrain shape as ground, trees, structures, amenities, paths and roads, mandos, drop zones, and out-of-play areas that are not OB. A `courseOffsets` course plays the base course's ground and scenery, so every hole sits in its own tee's frame and holes are not placed relative to one another. `Tools/Samples/glideline-course.example.dgcourse.json` is a synthetic fixture, not a real course.

## The Course Studio Manager window

`Tools/CourseStudioManager` is the player's front end: one WinForms window, four tabs (**Installed courses**,
**Maps installed in the library**, **Course layouts**, **Import new content**), that lists the library and runs
the scripts in this folder — it implements no conversion of its
own. The Installed courses rows print what the course file always carries; no par line, because which par a
hole plays depends on the layout the game is on and that is the Layouts page's table. The Import page is six
numbered steps - file, what it is, course, how it plays, card, install - and installs a GlideLine document's
holes as the document holds them: it carries no hole table, no hole-count picker and no CSV controls, because
editing holes, pars, pads, pins and the hole count belongs to the Layouts page. Its card step draws the
document top-down or takes a PNG picture, and the credit note is where the course's art came from. The build
step names the three things a map build needs - Unity, Node, and a GlideLine checkout with `npm install` run
in it - and says which is missing; the dev servers the tree export needs are started by the build itself and
stopped when it finishes. The library is the folder the loader's `course-library.txt` pointer names beside the plugin dll, read the
same way `Runtime/ContentRoots.cs` and `CourseEditor/server.js` read it; **Maps** lists the bundles under that
library's `Maps/`, mirroring `CourseEditor/map-catalog.js`, so a bundle installed with no course naming it is
visible rather than silently missing. It is
built and shipped with Course Studio (`New-ReleasePackage.ps1` builds it and puts `CourseStudioManager.exe`
and its dll at the archive root; `Tools/build-installer.ps1` stages the same four files into the installer
payload; `Setup-CourseStudio.ps1` makes it the desktop shortcut and the mod loader's control panel), and the
web editor stays installed as it was, opened from a button inside the window.

Build it with the project-local CLI:

~~~powershell
.\Tools\build-manager.ps1
~~~

Run the window with no arguments. Every other verb is the same program from a command line:

~~~powershell
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --status
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --list-maps   # every installed map bundle, with the course that plays it
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --selftest
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --install-zip <map-file.zip> [--overwrite]
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --validate <course-id>
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --remove-course <course-id>
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --export-zip <course-id> [--out <zip>] [--permission <url or written permission>]
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --import-doc <doc.dgcourse.json> [same switches]   # the window's own choice: build when Unity and its project are here, port when they are not
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --port-course <doc.dgcourse.json> [--base-course <course>] [--plan <json|csv>] [--layout <id>] [--all-layouts] [--per-hole-layouts]
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --build-map <doc.dgcourse.json> [same switches]
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --import-pallet <pallet.zip|folder> --scene <name> [--base-course <course>] [--holes <n>] [--page <mod.io url>]
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --render-preview <doc.dgcourse.json> [--id <course-id>]
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --set-layouts <course-id> <layouts.json>
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --trim-holes <course-id> <count>   # shorten an installed course; overrides naming holes past them are dropped
.\Tools\CourseStudioManager\bin\Release\net8.0-windows\CourseStudioManager.exe --install-card <course-id> <card.png>   # a PNG picture as the selector card, named in the course JSON
~~~

An installed map file is installed by the installer **inside** the archive, which is what a package made by
any Course Studio version installs under; `Tools/Install-CourseModPackage.ps1` in this folder has no
manifest beside it and refuses anything but an extracted package. The window reads the manifest the same way
that installer and the editor's Install page do — `files[]` paths under `courses/` — and refuses on
**course ids**: a library that answers an id in a differently named file is refused by that file's name,
because a second course JSON with the same id is something the loader will not load.

`--selftest` runs the offline checks with no window, no game and no player data: ZIP header rules, the map-file
rules against a synthetic package and a disposable library (the installer carried inside the archive is the
one that runs, the manifest's own fields, the course-id collision naming the file that holds it, the overwrite
refusal and its backup, the ledger kind and manifest version), the layout file and CSV round trip, hole-order
rules, named layout variants, the document reader, the library
list and its bundle paths, the ledger round trip and its badges, the pallet reader over a synthetic Marrow
catalog, the BMP-to-PNG card conversion, the plan shapes an Install writes, the Update rules, and script
resolution. It exits non-zero when a check fails. The window refuses to write anything while DGM is
running, keeps every install record in `import-ledger.json` beside the library, backs up what it replaces,
and never offers a ZIP export for a BONELAB course, whose bundle is someone else's packed pallet content.

## The hole plan and its CSV

`Tools/CourseLayouts.cjs` is the record of which Studio hole, tee, pin, par and game pad each in-game hole
plays, and the CSV face of the same plan (`pos,hole,pad,pin,par`, optional leading layout column):

~~~powershell
node .\Tools\CourseLayouts.cjs export --document <doc> [--course <installed json>] --out <plan.json>
node .\Tools\CourseLayouts.cjs check  --document <doc> --layout-file <plan.json>
node .\Tools\CourseLayouts.cjs csv-out --document <doc> --layout-file <plan.json> --out <csv>
node .\Tools\CourseLayouts.cjs csv-in  --document <doc> --csv <csv> --out <plan.json>
~~~

The web editor's Hole & tee table, this script and the manager write and read the same file; see
`docs/COURSE_LAYOUT_WORKFLOW.md` and `Tools/Samples/hole-plan.example.csv`. Run
`node --test .\Tools\TestCourseLayouts.cjs` and `node --test .\Tools\TestCourseLayoutTable.cjs` for the
plan file, the CSV, the legacy three-column form and the generator's use of the plan.

## Layout variants on an installed course

`Tools/Set-CourseLayouts.ps1` writes a layout table onto one installed course JSON. It never touches the
course itself: the new JSON is written to `-StagingPath` and the course's current JSON is copied to
`-BackupPath` first.

~~~powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Tools\Set-CourseLayouts.ps1 `
  -CoursePath <installed course json> -LayoutsPath <layouts json> `
  -StagingPath <where the staged course goes> -BackupPath <where the old course is kept> [-Overwrite]
~~~

The layout file is `{ "layouts": [ { "id", "name", "default", "holes": { "<hole number>":
{ "par", "lengthMeters", "teeVariant", "pinVariant" } } } ] }`: only the fields a variant changes are
written, and a hole the variant leaves alone keeps the course's base value. The script refuses an empty
layout list, more than twelve layouts, a repeated or malformed id, two default layouts, a hole number past
the course, a par or length outside the loader's limits, a tee or pin variant the game's baskets do not
answer to (`Default`, `Blue`, `Red`, `Yellow`, `Black`), a course that uses `autoLayout`, a hole row that
overrides nothing, and a hole row carrying a field this script does not write - `mapTeePosition`,
`mapBasketPosition`, `teeOffset`, `basketOffset`, `teeYawDegrees`, `basketYawDegrees` are refused rather than
quietly dropped, since the browser editor owns the geometry. Replacing layouts a course already carries needs
explicit `-Overwrite`.

`CourseStudioManager.exe --set-layouts <course-id> <layouts.json>` runs this script and then reads the
staged JSON through the loader's own schema (`CourseDefinition.Read`), installing it only if the loader
accepts it and restoring the backup if it does not. The window's **Course layouts** page is the same path.
That page shows tee pads as pad colours and pins as basket letters, and its **Export CSV** / **Import CSV**
buttons move the same holes through the repo's hole & tee CSV - `pos,hole,pad,pin,par`, with a leading
`layout` column when the course carries several layouts - the file `Tools/CourseLayouts.cjs csv-out/csv-in`
and the browser editor's Hole & tee table read and write. The CSV carries no length, so importing one leaves
lengths alone.
Run `powershell -NoProfile -ExecutionPolicy Bypass -File .\Tools\TestSetCourseLayouts.ps1` for the offline
checks against disposable folders: staging, the fields the course keeps, the backup, and every refusal above
(26 checks).

## Normalized course-layout converter

`ConvertCourseLayoutJson.ps1` converts a portable layout description to DGM course JSON. It handles either local offsets on a built-in DGM course (`courseOffsets`) or absolute Unity coordinates on an already-installed imported scene (`unityWorld`). Any source game can use this path if its exporter or a separate mapping step can produce the documented interchange JSON; the converter does not parse proprietary formats itself.

The examples are in `Tools/Samples`. To convert a built-in-course layout:

~~~powershell
.\Tools\ConvertCourseLayoutJson.ps1 `
  -LayoutPath '.\Tools\Samples\course-layout-offsets.example.json' `
  -PluginDirectory 'C:\Games\Disc Golf Masters\BepInEx\plugins\CustomCourseLoader'
~~~

For the example BONELAB flow, first run the pallet converter with ID `bonelab-hoodcorner`. Then edit `course-layout-unityworld.example.json` so its internal scene path and coordinates match the selected scene. If you used a different ID, update `id` and the bundle/dependency paths too. Pass `-Overwrite` to replace the pallet converter's default hole definition while keeping the imported bundle files. Existing JSON and card files are backed up during the update and restored if package validation fails.

Coordinates in `courseOffsets` are meters in DGM local right/up/forward axes. `unityWorld` uses absolute Unity X/Y/Z positions in meters. OB polygon points always use local right/forward coordinates relative to each hole's tee. See `Schemas/course-layout-interchange.schema.json` for the input contract.

## Generic Unity scene adapter

Use `ConvertUnitySceneBundle.ps1` when a source game provides a UnityFS scene bundle as a file. The caller supplies the exact scene path inside that bundle and any external dependencies:

~~~powershell
.\Tools\ConvertUnitySceneBundle.ps1 `
  -SceneBundlePath 'C:\Maps\scene.bundle' `
  -ScenePath 'Assets/Levels/Map.unity' `
  -Id 'ported-map' `
  -CourseName 'Ported Map DGC' `
  -DependencyBundlePaths @('C:\Maps\MonoScripts.bundle') `
  -PluginDirectory 'C:\Games\Disc Golf Masters\BepInEx\plugins\CustomCourseLoader'
~~~

The bundle must have a UnityFS header. The tool leaves its bytes unchanged. Unity version, platform, source game's scripts, shaders, and scene conventions determine whether the DGM player can load it.

## Validate a course package

~~~powershell
.\Tools\ValidateCoursePackage.ps1 `
  -CoursePath 'C:\Games\Disc Golf Masters\BepInEx\plugins\CustomCourseLoader\Data\ported-map.json' `
  -PluginDirectory 'C:\Games\Disc Golf Masters\BepInEx\plugins\CustomCourseLoader'
~~~

The validator checks course schema limits, image references, safe paths, imported scene and dependency bundle existence and UnityFS headers, and per-hole imported positions. It does not launch the game or prove visual/physics compatibility.

Run the isolated validation smoke checks with `.\Tools\TestCoursePackageValidation.ps1`. They create temporary fixtures outside the game folder and cover valid packages, malformed JSON, missing bundle/dependency/image files, invalid scene/dependency bundle headers, unsafe paths, and duplicate IDs.

## Share a course as a separate ZIP

`New-CourseModPackage.ps1` creates a versioned, checksummed ZIP for one course JSON and the card images it references. For a layout on a built-in DGM course:

~~~powershell
.\Tools\New-CourseModPackage.ps1 `
  -CoursePath 'C:\Games\Disc Golf Masters\BepInEx\plugins\CustomCourseLoader\Data\my-layout.json' `
  -PluginDirectory 'C:\Games\Disc Golf Masters\BepInEx\plugins\CustomCourseLoader' `
  -OutputPath 'C:\CoursePackages\my-layout-1.0.0.zip' `
  -PackageVersion '1.0.0' `
  -Author 'Your name'
~~~

For an imported course, add `-IncludeImportedAssets -AssetPermissionReference '<source URL or written permission record>'` only when redistribution of every included scene and dependency bundle is allowed. The manifest records the author's reference; it does not grant rights or establish that redistribution is permitted. If permission is absent or unclear, distribute the layout separately and point players to the original map source so they obtain compatible assets themselves.

The release set is the executable installer plus the three course zips, and nothing else in `dist/`: `Tools\build-installer.ps1` compiles `installer\course-studio.iss` with Inno Setup 6 into `DiscGolfMasters-CourseStudio-Setup-<version>.exe` (the same Inno Setup install system the Tech Disc mod uses; copy it into `dist/` and write its `.sha256` sidecar), and `Tools\New-CourseReleaseZips.ps1 -PluginDirectory <course library>` writes each course's `<id>.zip` plus its `.sha256` sidecar into `dist/`, carrying the course's Studio document and card under `Maps/` (the generated course JSON goes under `Data/`) and recording the author's own source document as the permission reference. A course that holds its card as `<id>-card.png` without naming it in `courseCardImage` still ships that card, because `New-CourseModPackage.ps1` includes the conventional card when no card is named. The `New-ReleasePackage.ps1` DRAFT archives are a separate contributor archive, not the release.

Recipients install Course Studio at the minimum version shown in the package README or newer, close DGM, extract the ZIP, and run `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install-CourseModPackage.ps1 -GameRoot 'C:\Games\Disc Golf Masters'`. The Course Studio Manager's **Install map file…** button does the same through the ZIP's own installer, and its **Play via Steam** button then starts the game through Steam. The installer checks hashes, course IDs, referenced images and bundles, refuses collisions unless `-Overwrite` is specified, and refuses to replace a bundle or image referenced by another course with different bytes. The archive includes only the selected course package and its referenced assets; it does not contain the loader or original DGM files. `Tools/TestCourseModPackage.ps1` runs synthetic ZIP creation, installation, collision, overwrite, shared-asset, hash-tampering, and imported-asset permission-gate checks.

Run `.\Tools\TestCourseConverters.ps1` for repeatable converter fixtures. It converts both layout examples, checks current imported-map lighting settings, packages a synthetic Unity scene bundle, rejects invalid dependency headers, simulates a locked dependency during copy to confirm partial staging cleanup, exercises BONELAB PC pallet folder and ZIP inputs with nested Marrow catalogs, `PALLET_BARCODE` bundle IDs and scene variants, validates each output, and verifies JSON/card rollback after an invalid overwrite. Fixtures are synthetic and do not establish compatibility with real game maps or redistribution rights.

Maintainer smoke checks also converted two user-provided, locally authorized BONELAB PC pallets (Tree Land and Hood Corner Day) in temporary folders. Their selected scene and dependency bundles matched the source bytes, starter cards were generated, package validation passed, and the temporary outputs were removed. This result covers those two pallets only; their assets are not included here or in release packages, and it does not test BONELAB course-layout extraction.

The generic Unity adapter was separately exercised with the authorized Tree Land scene bundle and dependencies. It preserved the scene bytes and generated a valid temporary package; those exact map assets had already loaded in DGM through the BONELAB package. The generic-adapter output itself was not launched as a separate course.

## Build/install smoke check

The archive-root `Install-CourseStudio.ps1` installs a built package into an existing BepInEx 6 IL2CPP game folder. Run it from the extracted archive with `-GameRoot 'C:\Games\Disc Golf Masters'`. It requires the game to be closed and preserves existing courses, maps, generated catalog data, previews, and personal-best data during updates. Run `.\Tools\TestCourseStudioInstaller.ps1` to check fresh install and update preservation using temporary fixtures. To verify a built archive end to end, pass its path with `-ArchivePath` so the test extracts that archive and installs it into a disposable game folder while checking existing data sentinels.

Run `.\Tools\TestBuildInstall.ps1 -ReferenceGameRoot 'C:\Games\Disc Golf Masters'` to exercise `build.ps1` without installing into the live game folder. The check copies only the project's referenced compiler assemblies into two temporary fake game roots. A fresh install verifies the plugin hash, the synthetic sample from Tools/Samples, and editor files; it also verifies no ignored local course files leak from the source Data folder. An update case starts with a same-named sample course and existing course/card/map/catalog/preview data, then verifies those user files survive while the DLL and editor update. It removes both temporary roots afterward. This check does not launch DGM or prove startup from a clean BepInEx installation.

Run `dotnet run --project .\Tools\PersonalBestChecks\PersonalBestChecks.csproj` to check local custom personal-best persistence, reloads, score comparisons, incomplete rounds, and preservation of unreadable data. It does not invoke the game hooks or prove that the selector displays the result.

Run the installed-map discovery checks with `node --test .\Tools\TestMapCatalog.cjs`. This uses temporary fixture folders to cover configured maps, missing files and invalid paths, and standalone scene bundles. It does not read or change the live game map folders.

To serve the current source editor against an existing installed plugin folder without copying editor files into the game, set `DGM_COURSE_EDITOR_PLUGIN_DIR` to that absolute folder path before running `node .\CourseEditor\server.js`. The editor then reads its course JSON, map bundles, generated original-course catalog, and map previews from that folder; its `/api/install` endpoint writes there by default. Set `DGM_COURSE_EDITOR_READ_ONLY=1` as well when reviewing a live installation to block editor API writes. The server binds only to `127.0.0.1`.

Run the Course Editor export-flow check with `node --test .\Tools\TestCourseEditorExport.cjs`. It executes the actual `app-files.js` export branches against the actual local-server request handler and temporary plugin folders, checking direct installation, map rescanning, selected data-root routing for courses/catalogs/previews, read-only API rejection, path allowlists, folder-picker writes, and multi-file download names. Browser permission prompts are mocked; verify those in a real browser before release.

## Shared module

`Modules/CoursePackage.psm1` provides safe ID/path checks, UnityFS header inspection, preview card generation, staging, refusal to overwrite, and rollback for partial package installation. New source-game adapters should extract or translate into this module's input shape instead of duplicating the DGM package writer.

`TestReleasePackage.ps1` verifies a generated archive's SHA-256 sidecar, manifest, required player/contributor files (including the foliage geometry checks, both `CourseScenePatcher` source files, the release asset-policy module/fixtures, and the Git ignore fixture), third-party dependency/license notices, Markdown relative links, editor script load order, license status, the seven supplied BONELAB source URLs in both packaged porting-guide copies, required `.gitignore` rules for local courses/maps/previews/backups/build outputs, exclusions for build outputs, game binaries, Unity bundles/scenes/materials, pallet manifests, images, textures, fonts, map previews, and user course files, and text-file rejection of machine-specific Windows profile paths. `New-ReleasePackage.ps1` runs this audit automatically before reporting success.
