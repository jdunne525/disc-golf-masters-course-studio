# Course JSON format

Course definitions are UTF-8 JSON files stored in the `Courses` folder of the player's course library, the folder named by `course-library.txt` beside the plugin dll (see the [player guide](PLAYER_GUIDE.md#where-your-custom-courses-and-maps-live)); with no library pointer they are `BepInEx/plugins/CustomCourseLoader/Courses`, as before the library existed. The loader accepts `schemaVersion` 1 and 2; Course Studio exports version 2. A course needs an ID, name, base course, and one to eighteen holes.

That path is relative to the **course library** when one is configured, and to the **active BepInEx installation** otherwise, which can live outside the game folder when shared with TechDiscMod. Setup prints the content root it resolved. Version 0.5.118 restores Solo card registration on DGM EA 1.8 without changing course JSON; optional built-in preview/catalog failures no longer stop registration. For example, the minimal course below still appears as a separate Solo card without an authored card image.

## Minimal course

~~~json
{
  "schemaVersion": 2,
  "id": "sample-meadow-nine",
  "name": "Sample Meadow Nine",
  "baseCourse": "CanonPark",
  "baseLayout": "",
  "description": "A custom example shown as a separate card under Solo play.",
  "holes": [
    {
      "par": 3,
      "lengthMeters": 75,
      "shotLimit": 0,
      "teeOffset": { "right": 0, "up": 0, "forward": 0 },
      "basketOffset": { "right": 2, "up": 0, "forward": 62 },
      "teeYawDegrees": 0,
      "basketYawDegrees": 15,
      "teeEnabled": true,
      "cardEnabled": false,
      "basketEnabled": true,
      "obZones": []
    }
  ]
}
~~~

The example has one hole for readability. A playable course file contains its full layout. For imported maps, include a `mapScene` object and use `mapTeePosition` plus `mapBasketPosition` for each hole, or omit map positions on every hole and let the loader place them automatically.

When the selector first adds custom courses, a loading screen covers the list until the entries are registered and its layout has settled, or a safety timeout expires. For example, selecting the list containing Sample Meadow Nine shows “Loading custom courses” during preparation. The loader does not show this screen when entering a course. This behavior does not change the course JSON.

For an imported-course run-up, if the player and aim rig are separated sideways, the loader temporarily moves the tee camera toward the player and backward without changing its aim rotation. It eases this movement in while the run-up button is held, maintains it through the release animation and flight-camera blend, and restores the tee camera afterward. A player confirmed the correction on one imported course; broader gameplay checks remain open. No course setting is required.

For a scenic selector image, the loader attempts to capture the current hole from a separate camera after a custom round has loaded. After a successful capture, the next course selection can use that scenery instead of the configured course-card image. Captures are cached under `BepInEx/config/CustomCourseLoader/Previews` using the course ID and a fingerprint of its JSON; editing the JSON causes a new capture attempt on the next play. The original card files are preserved and used when no rendered capture is available. Per-hole tee signs continue to use the configured card images. Selector badges use a shared custom disc-golf emblem. Capture appearance and timing depend on the loaded scene and camera and still need in-game verification.

## Top-level fields

| Field | Required | Meaning |
| --- | --- | --- |
| `schemaVersion` | yes | Supported values: `1` and `2`. |
| `id` | yes | Stable file/course key, 1–48 ASCII letters, numbers, `_` or `-`. |
| `name` | yes | Display name, 1–64 characters. |
| `baseCourse` | yes | A DGM course enum ID, for example `CanonPark`, `MapleHill`, or `NokiaDiscGolfPark`. |
| `baseLayout` | no | Optional built-in layout ID used to seed editor defaults. |
| `description` | no | Short description. |
| `courseCardImage` | no | PNG filename beside the JSON, used as selector fallback until a scenic preview is captured and as an imported tee-sign fallback. |
| `autoLayout` | no | `long` enables experimental terrain-sampled imported holes; requires `mapScene` and no explicit map positions. Each hole's `lengthMeters` is its preferred target distance, allowing each course to define its own distance profile. The loader snapshots those configured targets when it loads the course definition, so the actual tee/basket distance measured after placement does not change the profile used for a later round. Targets scale to the map's usable span; the placed tee/basket distance and par are recalculated in memory. The loader prefers grounded points with nearby and overhead clearance and rejects candidate surfaces whose collider or parent names indicate a roof, building, house, or sky. These objects remain collidable obstacles; they are not retagged as ground. If the coarse sample finds fewer than six grounded points, it retries with a denser grid (up to 5 m spacing). If normal distance/elevation targets cannot complete the layout, remaining holes may use any available grounded pair at least 8 m apart; resulting holes can be much shorter or longer than the preferred targets. Placement is skipped when there are fewer than two usable points or no pair at least 8 m apart. |
| `layoutGroundColliderExclusions` | no | Up to eight case-insensitive name fragments used by `autoLayout: long`. A candidate ground collider is skipped if its object or any parent name contains one of these values. This is useful when a large decorative terrain collider covers playable streets or a city floor. It changes hole sampling only; it does not disable collision during play. |
| `waterLandingClearanceMeters` | `4` | Imported maps only. Detected water meshes are registered with the active DGM out-of-bounds manager and checked against their mesh footprint and local triangle height. A thrown disc that is grounded within this many meters above a detected water surface is treated as a water hazard. Readable ground MeshColliders have triangles removed where they rise more than 0.25 m above the waterline, so a ridge in the river cannot stop a disc that entered the water; ground at or below the surface keeps its collision, which is the bed a submerged disc lands on - cutting it left no bottom under the water and a submerged disc fell forever. Keep this close to the surface: large values can mark a disc as wet while it is still at an elevated tee. Range: 0–25 m. Does not move visible water or change automatic tee/basket sampling. |
| `holes` | yes | 1–18 hole definitions. These are the base holes: what the default layout plays and what every layout falls back to for the holes it does not override. |
| `layouts` | no | Optional list of up to 12 selectable layout variants of this course; see [Course layouts](#course-layouts). Cannot be combined with `autoLayout`. |
| `mapScene` | no | Imported Unity scene bundle configuration. |
| `mapWorldBounds` | no | Imported map X/Z bounds set editor coordinates, constrain automatic hole sampling, and define the fallback normal-play rectangle. The play rectangle expands beyond the configured bounds by 5% of the larger span, clamped to 10–40 m; too-wide bounds can put holes in empty outskirts, while too-tight bounds can make nearby fairway throws OB. `groundY` guides default marker snapping and sampled-ground selection. Bounds do not rescale the scene. |
| `mapPreviewWorldBounds` | no | Editor-only X/Z rectangle represented by the entire map preview image. Generated overviews include aspect fitting and padding, so this can be larger than `mapWorldBounds`. It affects map image coordinates only, not the play area, tee or basket positions, or OB rules. |
| `obPreviewRepairBounds` | no | Editor-only record of the previous image mapping when existing OB zones may need an explicit one-time alignment to a corrected generated overview. It is removed after the user applies the repair; gameplay ignores it. |
| `mapLighting` | no | Optional imported-scene rendering adjustments, including map-specific camera occlusion handling. |

  The course format recognizes `CanonPark`, `MinokaSprings`, `BaldurDgc`, `MapleHill`, `ChampionsLanding`, `WinthropGold`, `NokiaDiscGolfPark`, and `Terminalen` IDs. This list describes accepted identifiers, not courses available in every game build. For a playable base scene, choose a course exported by the installed game; the Course Studio Original courses tab is generated from that build's loaded course catalog.

For example, add `"autoLayout": "long"` to an imported course with `mapScene` and holes that omit `mapTeePosition` and `mapBasketPosition`, as shown in [course-v2-auto-layout.example.json](../Tools/Samples/course-v2-auto-layout.example.json). At round setup the loader samples level ground, attempts to avoid separately named water surfaces, and ignores tall combined renderers whose materials happen to include a water shader. It rejects candidate colliders under objects named as buildings, houses, roofs, or sky, while leaving those source colliders intact as obstacles. It also filters points with nearby or overhead obstructions when at least two clear locations remain, then chooses varied hole directions around each hole's configured target length. Sparse island maps receive a finer retry. If the preferred distance/elevation windows leave holes unplanned, the loader fills them from available grounded pairs at least 8 m apart, logs that fallback, and recalculates nominal length and par in memory. After placing an imported layout, it refreshes the in-round hole information panel so its displayed par and distance reflect the resulting DGM tee and basket positions. Such fallback holes can cross water or miss the preferred targets, so a complete placement log does not prove that the map is playable. JSON values shown before the first load are estimates. These checks reduce placements inside buildings but cannot guarantee reachable fairways, safe water behavior, or suitable positions on every map; check each map in game. Exporting from Course Studio supplies explicit coordinates and replaces the automatic layout.

## Course layouts

A course can carry several selectable layouts instead of being split into separate course records. The `layouts` array lists the variants; each entry overrides per-hole fields of the base `holes` list for one layout, and every hole a layout does not override plays the base hole. This is how a red-tee layout lists only the holes whose tee it moves and fills its remaining holes with the white (base) tees.

Each entry has `id` (a 1–32 character lowercase slug of ASCII letters, digits, `_` or `-`, unique within the course), `name` (1–64 characters, shown in the game's layout list), optional `default` (`true` marks the layout the course opens on and the one personal bests and autostart resolve to when no layout is named; at most one entry may set it, and without any the first entry is the default), and `holes`: a list of per-hole overrides. A non-default layout must override at least one hole.

Each override names its `hole` (1-based position in the base `holes` list, unique within the layout) and replaces only the fields it carries: `par`, `lengthMeters`, `teeVariant`/`pinVariant` (DGM pad and basket pin variant names - `Default`, `Blue`, `Red`, `Yellow`, `Black`), `teeYawDegrees`, `basketYawDegrees`, `teeOffset`/`basketOffset` (each axis optional), and `mapTeePosition`/`mapBasketPosition` (whole positions, as for base holes). Holes the layout does not mention keep every base value. A named variant the base scene does not carry falls back to the hole's active pad or basket, as it does for a base hole's own variant; an unknown variant name is rejected by the loader and by `Tools/ValidateCoursePackage.ps1`. Merged holes stay valid: map positions keep their both-or-neither rule, and par/length stay in range.

In game the course appears as one card whose layout list offers every entry (the default first); a round on a variant plays that variant's tees, and personal bests are recorded per variant under `custom_<course-id>__<layout-id>` while the default keeps the plain `custom_<course-id>` ID existing courses already use. Autostart can name one layout with `course-id#layout-id` (or `course-id:layout-id`), where the layout part is the layout id or display name.

The example [course-v2-multi-layout.example.json](../Tools/Samples/course-v2-multi-layout.example.json) shows a three-hole course with a red and a blue layout over white base tees. Its layout overrides carry `teeVariant` and `pinVariant` whenever they differ from the base hole, so switching layouts changes the pad and pin as well as the geometry. Course Studio's GlideLine generator writes the active layout's choices on the base holes and writes differing choices on each override. A legacy version-1 layout file keeps its historical hole-order/fallback rules, but it also carries its selected pad and pin rather than leaving White/A behind. Course Studio's **Course layouts** panel creates and edits the same structure: select a layout, then move tees on the map or change pars and lengths; only the holes you move gain overrides.

## The hole plan CSV

The repo's hole-plan CSV is one file, written by three tools and read by all three: Course Studio's
**Hole & tee table**, `Tools/CourseLayouts.cjs csv-out`/`csv-in`, and the **Course Studio Manager**
window (`Tools/CourseStudioManager`). A row is one game hole:

~~~csv
pos,hole,pad,pin,par
1,,white,A,3
2,,red,B,4
3,,red,C,3
~~~

- Columns are `pos`, `hole`, `pad`, `pin`, `par`, in that order. `pos` is the hole's position in the
  round (1-18); `hole` is the GlideLine Studio hole it plays, and a blank `hole` means the Studio hole
  of the same number. The editor's table knows game holes only, so its own exports leave `hole` blank;
  a port writes the mapping it read from the document.
- Blank lines and lines starting with `#` are ignored. A row may be partial - a blank `pad`, `pin` or
  `par` keeps that field as it stands.
- `pad` accepts the game's tee variant names case-insensitively, with the friendly spellings `white`
  for `Default` and `gold` for `Yellow`. Export writes the colour words (`white`, `blue`, `red`,
  `yellow`, `black`). A Studio level the game has no pad for (`green`, `purple`) is reported, not
  rounded onto a pad.
- `pin` accepts the same variant names, and the pin letters `A`-`E` for `Default`, `Blue`, `Red`,
  `Yellow`, `Black` in that order. Export writes the letters.
- `par` is an integer 1-8. A blank leaves the hole's par alone.
- The header line says which form the rows below it are in. Rows with no header above them are read as
  the plan's columns.
- The older three-column form is still read: `hole,tee,pin`, where the hole number is also the
  position, optionally with a leading layout name (`layout,hole,tee,pin`, or a layout word before the
  first number).
- An extra leading column naming a layout is allowed on either form; rows for a layout other than the
  one being edited are reported and skipped rather than applied.
- Rows past position 18 are reported and skipped. A CSV with more holes than the course currently has
  grows the course first, so a spreadsheet can define a whole course in one pass.

Course Studio's **Hole & tee table** fills one row per hole - the game hole's tee pad, basket pin and
par - for the layout being edited, or for the base holes when no layout is selected. A row writes only
the difference from the base hole: choosing the base pad, pin or par again clears that hole's override
field. The panel's **Number of holes** sets the course's hole list (1-18), adding ordinary holes or
trimming the last ones and dropping any layout override that pointed past them.

The CSV is a hole plan, not a course package: the editor's **Export to game** and the manager's Install
still write the course JSON that the loader reads, and the Studio-hole mapping travels as import
metadata beside it, never as a loader schema field.

## Hole fields

| Field | Default | Constraints / meaning |
| --- | --- | --- |
| `par` | `3` | Integer 1–8. |
| `lengthMeters` | `60` | Nominal integer distance, 1–2000 meters. |
| `shotLimit` | `0` | Integer 0–20. Zero is unlimited. |
| `pinVariant` | `Default` | DGM basket pin variant name. |
| `teeVariant` | `Default` | DGM tee variant name. |
| `teeOffset` | zero | Local right/up/forward offsets in meters on original course terrain. |
| `basketOffset` | zero | Local right/up/forward offsets in meters on original course terrain. Read from the object named by `basketAnchor`. |
| `basketAnchor` | `basket` | `basket` measures `basketOffset` from the base hole's basket, which is what the editor's basket drag writes. `tee` measures it from the base hole's tee, so a course written by a converter can lay a foreign hole onto the base tee exactly: a built-in hole's nominal distance is not the straight tee-to-basket line, so an offset measured from the base basket against that distance lands the basket somewhere else on the ground. The tee anchor needs no knowledge of where the base basket sits. |
| `teeYawDegrees` | `0` | Additional tee yaw in degrees. |
| `basketYawDegrees` | `0` | Basket yaw in degrees. |
| `teeEnabled` | `false` | Show the tee pad artwork. The starting position and gameplay remain active when hidden. |
| `cardEnabled` | `false` | Show the hole's card beside the tee, independently of the tee pad artwork. |
| `basketEnabled` | `true` | Show/hide basket art; scoring trigger behavior remains managed by DGM. |
| `obZones` | `[]` | Up to 12 polygon zones, 3–64 points each. `right` and `forward` are meters in the hole's tee-relative horizontal frame. |
| `cardImage` | empty | Optional per-hole PNG filename beside the course JSON. |
| `mapTeePosition` | absent | Imported-map absolute Unity world position `{x,y,z}`. Supply alongside basket position. If `y` matches `mapWorldBounds.groundY` (or the scene minimum when bounds are omitted), the loader snaps the marker to nearby valid ground at that X/Z; use a different Y for an intentional elevated placement. |
| `mapBasketPosition` | absent | Imported-map absolute Unity world position `{x,y,z}`. Supply alongside tee position. If `y` matches `mapWorldBounds.groundY` (or the scene minimum when bounds are omitted), the loader snaps the marker to nearby valid ground at that X/Z; use a different Y for an intentional elevated placement. |

Offsets and positions must be finite. PNG names must be simple `.png` filenames in the course folder; paths to parent folders are rejected. OB polygons and coordinates are bounded by loader validation.

Custom solo rounds use a local personal-best file at `BepInEx/config/CustomCourseLoader.personal-bests.json`, separate from official-course progress. A result is recorded only after every hole in the custom layout has a score, and lower scores relative to par replace higher ones. Records use the stable custom layout ID derived from the course `id`; for example, a course with `id` `forest-nine` uses `custom_forest-nine`. A `layouts` variant records under `custom_forest-nine__red`, so each tee of a multi-layout course keeps its own best. Changing a layout while retaining its ID retains its existing local best. An unreadable personal-best file is preserved rather than overwritten. In-game save and display behavior requires validation for the installed game version.

## Imported scene fields

~~~json
{
  "mapScene": {
    "scenePath": "Assets/Levels/MyLevel.unity",
    "bundlePath": "Maps/my-level/scene.bundle",
    "dependencyBundlePaths": [
      "Maps/my-level/dependencies/MonoScripts.bundle"
    ]
  },
  "mapWorldBounds": {
    "minX": -100,
    "maxX": 100,
    "minZ": -100,
    "maxZ": 100,
    "groundY": 0
  },
  "waterLandingClearanceMeters": 0.25,
  "mapLighting": {
    "preserveLightmaps": true,
    "disableCameraOcclusionCulling": false,
    "supplementLighting": true,
    "forceUnlitMaterials": false,
    "localLightIntensityMultiplier": 1,
    "useBaseSkybox": true,
    "ambientIntensity": 1.2,
    "keyLightIntensity": 2.5
  }
}
~~~

In this example, the imported map uses the base-course collision-audio fallback described below; no additional audio field is needed. If `cardEnabled` is true, an imported tee shows a sign with the hole's `cardImage`, or `courseCardImage` when the hole has none; that fallback is course artwork, not a hole layout. Both tee and card artwork default off and may be enabled independently. Original offline course tee and sign artwork is also hidden while the loader is active. `scenePath` is an asset path inside the AssetBundle. Bundle paths are relative to the plugin root and may not contain `.` or `..` path segments. Every declared dependency bundle is required: if one is missing or Unity rejects it, map setup aborts and rolls back instead of loading a partial scene. All explicit map positions must be supplied for every hole or omitted for every hole. `mapWorldBounds` maps the editor canvas to Unity coordinates, constrains automatic placements, and defines the fallback in-bounds play area with a 10–40 m margin; it does not rescale the scene.

For collision setup, the loader resolves BoxCollider and MeshCollider components by instance identity when Unity exposes a contact through a base `Collider` wrapper. Readable non-static-batched render meshes may be used to improve collision alignment. Static-batched renderers keep their authored colliders because their MeshFilter can reference a combined mesh containing unrelated scene geometry. Their native per-renderer culling bounds are also kept; the shared mesh bounds do not describe an individual renderer. These imported-collision and rendering paths require in-game verification for each map; a valid JSON package does not prove that objects, water, terrain, or culling behave correctly.

For imported rounds, hiding the base terrain also disables its DGM `SurfaceMapper` through Unity's component lifecycle. A disabled Terrain or TerrainCollider alone is insufficient: DGM maintains a separate active heightfield registry and can push discs onto that hidden heightfield. The loader also clears hidden cached terrain references from discs after throws and before physics updates, and invalidates any cached model belonging to that hidden terrain. Original mapper states and surviving disc terrain references are restored during cleanup. Valid imported terrain models remain available. This is based on terrain ownership, not map names or a fixed world height, and applies to future imported scenes using the same loader path.

From 0.5.118, an imported map may ship a `surfaces-manifest.json` beside its scene bundle (written by `Tools\ExportSurfacesManifest.cjs` during import; schemaVersion 2, world metres). The loader's surface bridge adopts a suspended base `SurfaceMapper` for it, classifies ground points from the map's painted areas and path/road lines into the game's surface types, answers the game's texture-mix and surface-sample seams so the game's own `SpawnGroundEffect` prefabs play on landing, and applies the game's own `Surface` friction value per physics step while the disc is grounded on the map's ground (the game's disc ground solver stays out: its native ground-shape contract cannot be fed from a mod on this interop - see docs/SURFACE-FRICTION-BRIDGE.md). Maps without a manifest classify as grass inside their bounds; no course JSON field is involved.

From 0.5.118, an imported map built by `Tools\UnitySceneBuild/ThunderHollowBuilder.cs` also ships a `shader-variants.json` beside its scene bundle. Unity builds a bundled shader with only the variants its own assets ask for, and the game's render pipeline writes more keywords onto a material while it draws - the main-light shadow variant, soft shadows, additional lights - than any bundled material carries; a material whose combination nothing compiled is drawn with Unity's error shader, a flat magenta card. The builder pins every combination it expects with inactive anchor objects in the scene and lists them in this file: `{"course": id, "shaders": [{"shader": name, "variants": [{"keywords": [...]}]}]}`. The loader's render scan compares each imported material against the list and reports `shader variant coverage=N of M materials covered, K with no compiled variant` with the uncovered materials named; keyword names Unity duplicates for compatibility (`NORMALMAP` beside `_NORMALMAP`) select the same variant and are folded together. A map built before the file existed is skipped, not warned about, and no course JSON field is involved.

When a disc has no valid native Terrain reference, its ground-distance and grounded fields are sampled from physical surfaces in the imported scene. The nearest upward-facing support wins, including a roof or bridge above a street; water and triggers are excluded. No-support locations stay unsupported. The former upward-teleport clamps, grounded getter filters, and endpoint relocations are removed in 0.5.95; jump diagnostics do not move the disc or block completion. The included imported-island example requires no new JSON setting. The user confirmed that the city-top snap is fixed on 0.5.95. This shared fix applies to future imports; it does not establish that every future map has correct authored geometry, water, or materials. Built-in-course restoration and other map-specific behavior still need acceptance coverage.

From 0.5.103, automatic placement checks for overhead collision surfaces from below and above, including surfaces on the same combined mesh as the ground. For a completed in-bounds throw on an imported map, a nearby lie selected above the settled disc is corrected to the imported physical support immediately beneath the disc. The check leaves water, penalty lies, and unsupported discs to DGM. This behavior needs in-game acceptance; visual surfaces without matching colliders can still cause buried markers or incorrect lies.

From 0.5.104, `mapLighting.suppressedEmissionTextures` optionally names up to 32 emission textures whose materials should have emission disabled on that imported map. Names match the source `_EmissionMap` texture exactly, ignoring case. For example, the `course-layout-unityworld.example.json` sample names `ExampleBrightEmission`; authors must use actual texture names for their scene. Other materials are left alone and original emission values are restored on cleanup. The local-light multiplier also scales imported area lights in addition to point and spot lights. These controls require visual checking in game.

From 0.5.107, `mapLighting.hiddenLightFixtureTextures` optionally names up to 32 emission textures used by dedicated fixture meshes. A renderer is hidden only when every material has a matching `_EmissionMap` (case-insensitive); mixed scenery is preserved. Colliders are unaffected and renderer visibility is restored when the course unloads. The default is an empty list. Test fixture visibility and lighting in game.

Version 0.5.109 temporarily records a bounded set of run-up camera, player, aim and tee transforms for the first three run-ups on an imported map to investigate camera direction. This diagnostic does not change camera or input behavior.

From 0.5.105, `mapLighting.suppressedLightRoots` optionally names up to 32 exact scene hierarchy paths. Imported non-directional lights on those paths or their descendants have their intensity temporarily set to zero; similarly named sibling paths are unaffected. Light state is restored during cleanup. The importer also handles the source shader's `_EMISSION_ON` keyword when suppressing a matching texture. The interchange example shows the syntax; authors must supply paths from their own scene.

If a declared dependency bundle is missing or rejected, imported-map setup cannot place every configured hole, cannot find a usable tee/basket, or throws while applying scene changes, the loader restores the captured base-course and rendering state, then unloads the failed imported scene and its bundles. It does not report a partial layout as loaded or fall back to scene-bound height when a grid placement has no ground. This rollback does not make the map playable; correct bundle paths, grounded placements, collisions, and rendering still need validation.

The current runtime also recognizes rendering options such as `forceFallbackMaterials`, `ignoreSourceTint`, `repairTerrainMaterials`, `repairTerrainTextureDetails`, `hideHoloWalls`, `forceTreeMeshLods`, `useLitFoliageMaterials`, `exportFoliageDiagnostics`, `albedoBrightness`, ambient/key colors and intensities, key-light yaw/pitch, and `localLightIntensityMultiplier`. The local-light multiplier scales imported non-directional light intensities before material repair; its default is `1`, and values from `0` to `5` are supported. Original intensities are restored when the map scene is cleaned up. `disableCameraOcclusionCulling` defaults to `false`; when enabled, it disables occlusion culling on cameras found at map setup and rescans every 0.5 seconds while the map is active, disabling culling on cameras activated or created later. The original setting for each affected camera is restored during cleanup. This can avoid visibility errors when a map's baked occlusion data does not match the active camera/scene, at the cost of additional rendering work. Course Studio exposes this switch, the multiplier and terrain controls under **Map settings → Advanced lighting → Terrain & vegetation**. The lit foliage option tries DGM's URP Lit alpha-test variant; results depend on the shader variant present in game. Use terrain repairs selectively and verify them in game because they can change appearance or performance. `exportFoliageDiagnostics` writes selected source textures under `Diagnostics/Foliage/<course name>` so captures retain their source course; check asset permissions before sharing them. See `Domain/CourseDefinition.cs` for validation ranges and update this table and the JSON Schema when adding options.

From 0.5.96, ordinary rendering automatically ports the recognized source shader `Universal Render Pipeline/Lit (PBR Workflow)` to DGM's supported `Universal Render Pipeline/Lit`. Device support of the old compiled shader does not establish compatibility with the host lighting pipeline. The conversion retains shared textures, UV transforms, tint, normal/PBR maps, emission, cutout thresholds, culling, blend/depth state and render queue, and remaps compatible material keywords by name. The source-specific packed `_DetailMap` layer is omitted because it is not a native URP detail texture. Particle and other custom shader families remain excluded. Explicit `forceUnlitMaterials` or `forceFallbackMaterials` modes take precedence. If the native Lit shader is unavailable, the source material is retained and a warning is logged. Original materials are restored on cleanup; no bundle is rewritten and no new JSON option is required. This lighting candidate is compiled and tested for state transfer/rollback offline, but glare and visual appearance still require a user-run check.

The current candidate adds proper water support: imported water uses the game's own water handling for its rendering. Any imported material whose source shader is a water family, or whose name carries a water token (the same token test the water hazard detection uses), is rebound to DGM's water shader graph: when a loaded base course exposes its own water material, that material's full state — shared textures, colors, wave/depth values, keywords and render queue — is copied onto the imported material, so the custom course renders the same water as the built-in courses; when no loaded scene exposes one, a water material already loaded from the game's assets is used the same way (a course whose base has no pond standing in a scene, such as a MinokaSprings-base Dellwood, still gets the authored shallow/deep colours rather than the graph's defaults); with neither, the material switches to the game water shader (`Shader Graphs/WaterShader`, then `Shader Graphs/WaterDepthBased`) and keeps its same-named properties. Water gameplay (WaterHazard triggers, water OB areas, water landings) is unchanged and still registered by the physics support from the detected water meshes. `forceUnlitMaterials` is the schema default for imported maps and does not apply to water; only the explicit `forceFallbackMaterials` diagnostic keeps water on its fallback path. Original water materials are restored on course cleanup; no bundle is rewritten and no new JSON option is required.

When an imported material has no color texture, albedo-only rendering can reuse a texture from another material with the same name after removing a trailing duplicate suffix such as ` 1` or `.001`. The known 4×4 `DummyMS_00` placeholder is ignored during color-texture discovery so matching source materials can supply their real texture. Directly assigned usable textures take precedence; ambiguous sibling matches are ignored. This is a best-effort recovery for duplicated source materials, not a replacement for missing source assets.

`realtimeMapShadows` is an experimental opt-in for imported maps. Course Studio exposes it under **Map settings → Advanced lighting**. It switches compatible fallback materials to the game's URP lit shader, enables shadow casting and receiving on imported mesh renderers and terrain, and enables realtime shadows on an imported directional light (or the loader's fallback key light). Results depend on the map, game shadow settings and available shader variants; performance and appearance may change. Its default is `false`, preserving existing map behavior. The loader logs pipeline, camera and light shadow settings to help diagnose missing shadows; these diagnostics do not change game quality settings.

`hideImportedParticles` defaults to `false` and is also exposed under **Map settings → Advanced lighting**. When enabled, it hides imported renderers that use a particle shader, which can remove distracting effects from incompatible maps. This can also hide effects intended by the map author.

Imported-map collision audio uses the base course's terrain surface mapping as a fallback. Before DGM handles an upward-facing contact on an imported collider, the loader maps that collider to DGM's Terrain layer so unsampled ground surfaces use the terrain collision behavior. Side contacts remain on their authored layer. If audio still sounds metallic, the bounded throw diagnostics include the collider's scene and PhysicMaterial; the resulting ground sound may still differ from the imported map's original audio.

`generateTreeCanopyColliders` defaults to `false` and is temporarily unavailable while the game's foliage integration is repaired. The loader skips this option even if an existing course sets it to `true`. Earlier prototype colliders did not affect throws, and a later diagnostic call into the game's classifier caused a native crash. Do not enable or redistribute that diagnostic.

`experimentalFoliageInteractions` defaults to `true`; a course that explicitly sets it to `false` opts out. Imported-map foliage drag runs in two layers. **Detection** is precise when the map follows the scene builder's contract: each drawn tree is a `tree_*` node carrying a trunk `CapsuleCollider` with `leaves` (and, on classic builds, `mass`) renderer children, and Studio's walk-through underbrush lives under `<course>Underbrush` as `brush_leaves` renderers with no colliders. The loader indexes the drawn trees' actual leaf-card meshes once per distinct prototype into a bounding-volume hierarchy and tests the disc's travel segment against the real triangles every physics step, so a drag applies when the disc's centre crosses an actual leaf card and canopy gaps let it through at full speed; the coarse fallbacks (Unity terrain tree instances with `leaf`-named materials, the map's `trees-manifest.json` ellipsoids, and - only for maps without a manifest - a foliage-named renderer scan) cover foliage that does not follow the contract, and the precise scan replaces the coarse volumes when it finds geometry. The 2026-12-19 hole-7 report (underbrush and ground tufts dragging every throw) is why the scan stands down when a manifest exists and why the precise scan is keyed to the drawn-tree hierarchy, not to foliage-named renderers. **Reaction** is the game's own: a leaf hit is handed to a loaded game `FoliageCollider` instance's `HitLeaf`, the same call the game's foliage sweep makes on real trees, so an imported hit costs the disc what a real-tree hit costs and plays the game's own effect; if that call leaves the disc's velocity untouched on this build, the game's own leaf retention (`FoliageCollider.k_LeafVelocityKept`, read at runtime) is applied on top, and with no game instance loaded the retention is applied directly. Foliage sound stays on the game's `OnFoliageCollision`, throttled. Terrains with more than 3,000 instances are skipped. This does not create native foliage colliders, use the unsafe classifier, or animate foliage. Verified in game on Thunder Hollow (2026-12-18 build, volume fallback): the game's constants read leaf=0.97, branch=0.7; a disc crossing a crown was logged losing 10.6 m/s to 2.1 m/s over 100 physics steps, shortening an 86 m throw to 70 m. Disc slower than 2.5 m/s is left alone so a resting disc is not pinned at a volume edge. Re-verified in game on Thunder Hollow hole 7 on 2026-12-19 with the scan stood down: 1,122 manifest volumes only, a bad-aim throw through the underbrush flew 64.9 m with zero drag crossings, and a second throw crossed one real crown at a drawn tree's position and still landed 92.7 m out.

`useGameFoliageShader` attempts to render compatible imported tree leaves with DGM's foliage shader, which supports wind and disc-impact effects; source mesh attributes and textures may not be compatible. `preferBaseCourseSun` uses the active base course's sun and temporarily disables imported directional lights when a base sun can be found. Both are opt-in and exposed in Course Studio. During imported rounds, enabled lights belonging to the hidden base course are disabled except for the selected base sun when this option is enabled; their previous enabled states are restored on cleanup. Realtime-shadow mode also applies the configured ambient color and intensity during an imported round; settings and imported light states are restored on cleanup.

When `repairTerrainMaterials` is enabled and `preserveLightmaps` is false, the loader clears imported terrain lightmap indices as well as mesh renderer lightmap indices; original terrain indices are restored on cleanup. Set `preserveLightmaps` to `true` when the imported scene includes its complete baked `LightmapData` and referenced textures. In this mode the loader leaves renderer/terrain lightmap indices untouched and does not query Unity's IL2CPP `LightmapData` array, which may be unavailable in some builds. With preservation off, invalid indices are cleared individually where they can be inspected. Confirm appearance in game before treating the lighting as accepted. If the bundle has no baked maps, leaving this option `false` avoids stale indices.

With `realtimeMapShadows` enabled, the loader records one additional shadow diagnostic after a throw completes; this does not add a per-frame polling loop.

Run `Tools/ValidateCoursePackage.ps1 -CoursePath <file> -PluginDirectory <plugin-folder>` before sharing manually-authored JSON. Bundle and image paths are resolved against the loader's content root: a `course-library.txt` pointer beside the plugin dll names the library folder that holds `Courses/` and `Maps/`, and `-PackageRoot <folder>` names that root by hand for a package staged elsewhere.

For layouts coming from another game, see `Tools/Schemas/course-layout-interchange.schema.json` and `Tools/ConvertCourseLayoutJson.ps1`. The interchange format accepts coordinates already mapped to DGM local offsets or Unity world positions; native game exporters still need a game-specific mapping step.
