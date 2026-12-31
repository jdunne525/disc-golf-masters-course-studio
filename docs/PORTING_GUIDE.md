# Course and map porting guide

Course Studio separates course layout data from imported terrain. A layout converter can map par, distance, tee/basket coordinates, shot limits, and OB into the DGM course format. A map adapter must also provide a scene bundle, the exact `.unity` asset path, required dependencies, and a DGM-compatible Unity build.

## Current import tools

| Tool | Input | Output | What it does |
| --- | --- | --- | --- |
| `Tools/ConvertBonelabPallet.ps1` | BONELAB **PC** packed pallet folder or ZIP plus a scene name | DGM `Data/<id>.json`, card image in `Maps/`, and `Maps/<id>` bundles | Reads the pallet catalog, selects a scene bundle, extracts common MonoScripts/Unity built-in shader bundles and requested dependencies, then creates a starter DGM course definition. |
| `Tools/ConvertUnitySceneBundle.ps1` | UnityFS scene AssetBundle, its internal `.unity` path, and optional dependency bundles | Same DGM package structure | Packages an already-extracted compatible scene from another Unity game. It leaves bundle data unchanged. |
| `Tools/ConvertGlideLineCourse.ps1` | GlideLine Studio course document (`.dgcourse.json`) plus the Course Editor catalog or `-BaseLengths` | Interchange layout JSON (`courseOffsets`, or `unityWorld` with `-CoordinateSpace unityWorld`, `-ScenePath`, `-BundlePath`) | Reads the plan in feet, the terrain height grid, tees, baskets, doglegs and out-of-bounds areas and lines; converts to metres in each hole's own frame, or to imported-scene world coordinates when a scene bundle is named. Writes no course JSON, card, or bundles. |
| `Tools/ConvertCourseLayoutJson.ps1` | Normalized course-layout interchange JSON | DGM `Data/<id>.json` and generated card in `Maps/` | Converts hole settings and either DGM local offsets or imported-scene world coordinates. Can update a starter definition after explicit `-Overwrite`; it does not parse source-game files or copy bundles. |
| Course Studio **Open JSON…** | DGM course JSON v1/v2 | Editable draft | Opens an existing DGM course definition. Game-specific adapters can translate a game's exported layout to this format. |
| Course Studio **Manager window** (`Tools/CourseStudioManager`) | A Course Studio course package ZIP, a GlideLine `.dgcourse.json`, or a BONELAB pallet ZIP or folder | The same outputs, installed into the course library | A front end over the tools above: lists the library, reads the input, offers the scene/layout/hole choices, runs the script and streams its output. It implements no conversion of its own. |

The BONELAB pallet converter packages the scene; it does not extract a BONELAB course layout. The official [MarrowSDK level documentation](https://github.com/StressLevelZero/MarrowSDK/blob/main/Docs/Levels.md) describes levels as one or more Unity scenes with environment and gameplay components; it does not document a DGM-style export for tee/basket positions, OB, par, or shot limits. Combine the pallet converter with `ConvertCourseLayoutJson.ps1` when you have a layout export or have mapped the source coordinates into the interchange format. The layout converter supports multiple source games through this common format, but does not parse their native files. Native proprietary exports still need a game-specific adapter that produces interchange JSON. The generic bundle tool only works when a compatible scene AssetBundle is available.

## Convert a BONELAB PC map

1. [Install Course Studio](PLAYER_GUIDE.md#1-install-or-update-course-studio) and close Disc Golf Masters. Download the source map's **PC** pallet ZIP, or locate its installed packed pallet folder. A mod.io page is a source reference: the tool does not download it. Quest-only bundles have not been verified.
2. Download the Course Studio **release ZIP** from [GitHub Releases](https://github.com/josesantosdigital/disc-golf-masters-course-studio/releases), extract it outside the game folder, and open PowerShell in the extracted folder that contains `Tools`. The one-click setup installs the editor and loader, but the separate ZIP provides these converter scripts. The **Course Studio Manager** window offers the same conversion as its **Import → BONELAB pallet** page: it reads the pallet's catalog, lists the scenes that actually carry a Unity bundle, and records the mod page you named as attribution — a recorded URL is not a legal determination.
3. Run the command below. Replace all example paths with your own. `-ArchivePath` accepts the downloaded ZIP **or** the packed pallet folder. `-PluginDirectory` must point to the `CustomCourseLoader` folder inside the same game installation, not to the game root. Use a new, unique ID made of letters, numbers, hyphens or underscores (up to 48 characters).
4. Set `-SceneName` to the scene's name without `.unity`. For Hood Corner, `Gm_HoodCorner Day` is an example; other maps need their own scene name. If the name is wrong, the tool lists available scenes. Select the appropriate scene and run the command again.

~~~powershell
.\Tools\ConvertBonelabPallet.ps1 `
  -ArchivePath 'C:\Downloads\hoodcorner-pc.zip' `
  -SceneName 'Gm_HoodCorner Day' `
  -Id 'bonelab-hoodcorner' `
  -CourseName 'Hood Corner DGC' `
  -PluginDirectory 'C:\Games\Disc Golf Masters\BepInEx\plugins\CustomCourseLoader'
~~~

5. Check for the success output. The tool creates `Data\bonelab-hoodcorner.json`, a starter card in `Maps\`, and scene/dependency files under `Maps\bonelab-hoodcorner` in the plugin folder. Existing output is not overwritten; choose a different ID rather than overwriting an existing course.
6. Start the game and open the offline course selector once, then open Course Studio. In **Installed maps**, use **Scan maps** and **Edit course**. Review map bounds, every hole's tee and basket, par, distance and OB; export to game, restart the game, and test the course. A generated selector card is a placeholder; the loader attempts to capture scenic imagery when the course is played.

The input must contain a `catalog_*.json`, a `.pallet.json`, and the bundles referenced by the catalog. See [Marrow SDK's packing guide](https://github.com/StressLevelZero/MarrowSDK/blob/main/Docs/BuildPallet.md) for the source format.

The converter reads the packed pallet's catalog and bundle files in place, then copies only the chosen scene bundle and selected dependencies into DGM's plugin data directory. BONELAB's official [pallet packing guide](https://github.com/StressLevelZero/MarrowSDK/blob/main/Docs/BuildPallet.md) documents the packed PC output and local MODS folder.

The converter defaults to `CanonPark`, nine par-3 holes, and 60 meters per hole. Use `-BaseCourse`, `-HoleCount`, `-SceneBundlePath`, and `-DependencyBundlePaths` when required. Choose a unique ID; the converter refuses to overwrite existing output. Its generated PNG is a labeled selector card, not a rendered map preview. Pass `-PluginDirectory` on every run so imported data goes to the intended game install.

The tool copies only selected scene/dependency bundles. Review the source pallet's distribution terms before sharing any converted bundle.

## Generic Unity scene bundle

~~~powershell
.\Tools\ConvertUnitySceneBundle.ps1 `
  -SceneBundlePath 'C:\Port\MyLevel.bundle' `
  -ScenePath 'Assets/Scenes/MyLevel.unity' `
  -Id 'my-level' `
  -CourseName 'My Level DGC' `
  -DependencyBundlePaths @('C:\Port\MonoScripts.bundle','C:\Port\Shaders.bundle') `
  -PluginDirectory 'C:\Games\Disc Golf Masters\BepInEx\plugins\CustomCourseLoader'
~~~

The bundle and dependencies must be built for a platform and Unity runtime that the installed DGM player can load. The importer checks a UnityFS header and records the source version when it can read it. It cannot rebuild or upgrade assets, restore missing shaders, repair mod scripts, infer scene paths, or convert game-specific tee/basket formats.

Some older Unity bundles can load in a newer player, but source shaders, lighting, scripts and collisions can still differ. A successful conversion only packages the files; it does not prove that a map will render or play correctly.

Unity's [AssetBundle documentation](https://docs.unity.com/en-us/engine/6000.3/manual/assets-and-media/assets-managing-runtime/assetbundles-section/asset-bundles-intro) describes TypeTree-based backward compatibility and notes that significant feature changes can still require a rebuild. It does not support forward compatibility (a newer bundle loaded by an older player). Check the game's Unity version and test each map in DGM before sharing.

## Convert a GlideLine Studio course

GlideLine Studio saves a course as one JSON document, commonly named `<course>.dgcourse.json`. The adapter turns that into a `courseOffsets` layout, then the layout converter writes the course JSON and selector card.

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

`-CatalogPath` is the generated `CourseEditor/catalog.js` inside the plugin folder; it supplies the base course's per-hole distances and tee/pin variants. If you have no catalog, pass one base distance per hole with `-BaseLengths`. With no `-BaseCourse` or `-BaseLayout`, the adapter takes the built-in layout with the same hole count whose per-hole distances sit closest to the ported course — that choice decides which ground each hole plays on, because each ported hole writes `basketAnchor: "tee"` and its basket lands on its own tee-to-basket vector from the base tee. Name a course and layout when you want a particular ground or want to avoid a base course whose hazards fall in your fairways.

`-LayoutFile <plan>` ports a hole plan (`Tools/CourseLayouts.cjs`, schema version 2) rather than the document's own layout list: the plan says how many holes the course plays, which Studio hole each game hole plays, and each hole's tee, pin, par and game pad. `-PlanLayout <id>` chooses which layout of the plan to port. The **Course Studio Manager** window writes that plan from its own hole table and passes it here, or to `Tools/ImportStudioCourse.ps1` when the map is built.

The ported holes play on the base course's terrain and scenery: GlideLine's own ground shape, trees, structures, paths, mandos and drop zones are not carried over, and elevation only affects par. Out-of-bounds areas and lines become OB polygons for the holes they serve, on top of the base course's own OB, so check the played fairways in game. Review the layout in Course Studio, export, restart the game, and play every hole before sharing the course.

### The visual route: a Unity scene for the GlideLine ground

When the GlideLine ground and its trees should be the played world instead of the base course's, build the ground as a real Unity scene and port it as an imported map:

1. Build the scene with the editor version the installed player ships (AssetBundles have no forward compatibility): a `Terrain` with the document's height grid (plan feet to metres, document y to Unity z), the ground again as an explicit decimated non-convex `MeshCollider` over the same surface, and the terrain on the Default layer; foliage as ordinary mesh renderers placed at the document's tree positions and heights. Place the terrain transform at the origin: Unity grows the terrain surface from the transform in +X/+Z, so placing it at half the map offsets the visible ground by half the map from the trees, holes and the mesh collider - a top-down probe render of a mis-placed terrain shows the surface in one quadrant while the trees hang over empty space. Give the ground object its own half-size offset, because its mesh vertices are authored centred on the local origin and must not inherit the terrain's transform.
2. Package the bundle with `Tools/ConvertUnitySceneBundle.ps1` and its internal `.unity` path (check the path in the editor with `GetAllScenePaths()`; a streamed scene bundle reports no asset names at runtime).
3. Convert the layout with `-CoordinateSpace unityWorld -ScenePath <Assets/Scenes/....unity> -BundlePath <Maps/<id>/scene.bundle>` and `-BaseCourse`: hole tees and baskets become world positions sampled from the terrain grid, and the layout carries `mapScene` and `mapWorldBounds`.

On an imported map the loader turns the tee pad itself towards the hole's basket and grounds the player at the tee with that facing, at apply time and again on hole refresh: the base course's tee rotation is not carried onto imported maps, so a player left on the pad's base rotation would start aimed away from the fairway.
4. Unity 6.3 refuses to build a `TerrainCollider` from a bundle-loaded scene (`TerrainCollider: MeshCollider is not supported on terrain at the moment`), which leaves the ground without physics and the disc falling through; the scene must carry its own `MeshCollider` ground. The disc's collision matrix ignores the game's Terrain layer, so ground starts on the Default layer: the disc collides with it, the loader's first-contact remap moves the collider onto the Terrain layer, and the game grounds from that event as it does on other imported maps. Adding the game's `SurfaceMapper` component from code does not work: its native Awake dereferences serialized state a bare component lacks (NullReferenceException) and it never registers a heightfield.

Validate a converted course against its GlideLine document with `Tools/VerifyGlideLineHoles.cjs <courseDocument.json> <installedCourse.json> [trees.json] [--log <bepInExLog>]`: it recomputes every hole's tee, basket, height and length from the document (bilinear over the plan grid the way Studio's terrainGrid does) and compares them against the package and, with `--log`, against the loader's own per-hole placement lines from a game load. `Tools/RenderGlideLineTopDown.cjs <courseDocument.json> <out.bmp>` draws the document top-down - terrain shading, trees, every tee and basket - as the reference picture for checking placement by eye.

The scene builder and the data extractor live in `Tools/UnitySceneBuild/`: `node Tools/UnitySceneBuild/gen-unity-data.cjs <course-document.json> <unity-project>/Assets/Data` writes `terrain.json` and `trees.json` in metres, plus the visual-route inputs below; copy `ThunderHollowBuilder.cs` into the project's `Assets/Editor/` and run `ThunderHollowBuilder.Run` in batch mode with the editor version the player ships.

### The visual route: matching the Studio look

The scene can carry the Studio course's own look instead of procedural stand-ins (`plans/visual-quality-port.md`). `gen-unity-data.cjs` additionally writes `ground.json` (the area polygons with Studio's own colours and fill alphas, path/road ribbons at Studio widths, and the document's painted ground squares), `scenery.json` (structure footprints with wall/roof colours and heights, amenity marks), `background.jpg` (the document's embedded site photo, decoded), and Studio-tinted tree colours: each tree's map colour lifted the way Studio lifts it (`foliageTint`, seeded over the item id), so crowns read like Studio's instead of the raw dark map colour. `ThunderHollowBuilder.cs` then:

- bakes the site photo, area fills, path/road ribbons, painted squares and a computed hillshade into one `TerrainLayer` albedo covering the whole map, on the same grid the heightmap uses, so paint lands on the texels the trees and holes sit on;
- places the document's structures as skirted wall + roof meshes and the amenity marks as small props at Studio's prop sizes, visual only with no colliders, because the document implies none and scenery must never intersect a verified hole line;
- wraps the map in a photographed sky dome (Studio's midday puresky picture, extended below its horizon with a haze band) under a strong warm sun, with the procedural skybox kept behind it as a fallback; this removes the pale-void look at the map edges.

Placement, colliders and the ground mesh are untouched by any of it: the visual route changes looks only, and `Tools/VerifyGlideLineHoles.cjs` must keep passing unchanged.

Licence position: GlideLine Studio is AGPL-3.0 and its public-asset notices travel with any copied asset. Assets pulled from the Studio repo (and the course document's own site photo) into a Unity project are derivative work for local play-testing only; the visual port's decision D1 keeps Studio-derived assets out of release archives until the person signs off. The Unity project and its bundle stay under the ignored `_sandbox`, so nothing derived enters the source tree, the converter fixtures or a package.

Procedural foliage from a standalone editor is a placeholder, not the source game's trees; verify trees, ground contact and every hole in game before sharing.

## Porting course layout data

1. Export or record each source hole's par, nominal length, shot limit, tee, basket, yaw, and OB geometry.
2. Determine whether the coordinates are relative to a source tee, local scene origin, or global scene origin. Convert explicitly to DGM local `teeOffset`/`basketOffset` or imported `mapTeePosition`/`mapBasketPosition` values.
3. Convert distance and rotation units. DGM uses meters and degrees; Unity scene coordinates are X/Y/Z meters.
4. Map the source game's basket/tee variants to DGM variants where a meaningful equivalent exists. Use `Default` otherwise.
5. Validate the generated JSON with `ValidateCoursePackage.ps1` and open it in Course Studio.
6. Test all holes in an offline DGM round, including OB, shot limits, tees, baskets, and tee cards.

There is no universal native course format across golf games. The interchange converter is the common target; a separate adapter is required for each game that exposes a documented or otherwise legally usable export format. Provide the next target game and a sample export to scope a native adapter.

If you are implementing an adapter, follow [the converter adapter guide](CONVERTER_ADAPTERS.md) for the coordinate contract, shared package writer, fixture rules, and release documentation updates.

Where a source game has holes the game replays in its own order, record that mapping as a hole plan
(`Tools/CourseLayouts.cjs`, and its `pos,hole,pad,pin,par` CSV) rather than as course JSON fields: the
plan is import metadata, and the course JSON the loader reads keeps only holes, pads, pins and pars.

## Rights and attribution

Only port maps and assets you created or are authorized to use. A local conversion does not grant the right to redistribute the source game's scene bundles, textures, music, scripts, or logos. Public release packages from this project omit imported map bundles and generated game assets. Review the source game's modding and redistribution terms before sharing a converted course.

BONELAB's official Marrow SDK docs describe PC/Quest pallet packing and recommend distributing packed content through its supported channels: [Build a pallet](https://github.com/StressLevelZero/MarrowSDK/blob/main/Docs/BuildPallet.md), [Pallets and crates](https://github.com/StressLevelZero/MarrowSDK/blob/main/Docs/PalletsAndCrates.md).

## BONELAB map source references

These Discord-ready links are retained as source references for sharing and course-porting notes. Only the URLs and titles are recorded here; original maps, extracted bundles, and converted map assets are not committed to Git or included in release packages. The references do not grant permission to redistribute the source content. Check each page and the author's terms before sharing converted assets.

- [TeenyTiny Isle](https://mod.io/g/bonelab/m/teenytiny-isle#description)
- [RP_SouthSide (V4)](https://mod.io/g/bonelab/m/rp-southside#description)
- [Gm_HoodCorner (V2)](https://mod.io/g/bonelab/m/gm-hoodcorner-v2#description)
- [7/11 | SANDBOX](https://mod.io/g/bonelab/m/711-alpha#description)
- [gm-milsim-forest](https://mod.io/g/bonelab/m/gm-milsim-forest#description)
- [Tree Land](https://mod.io/g/bonelab/m/tree-land#description)
- [The Simpsons Pack](https://mod.io/g/bonelab/m/the-simpsons-pack#description)
