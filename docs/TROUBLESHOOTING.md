# Troubleshooting

## Course Studio does not open

- Use the **Disc Golf Course Studio** desktop shortcut. It starts a local server and opens the correct address; the port is selected automatically and can change, so a previously bookmarked `127.0.0.1` address may no longer work.
- If the shortcut is missing, run `BepInEx/plugins/CustomCourseLoader/CourseEditor/Launch-Course-Editor.ps1` from the game folder. The launcher prints the local URL if it cannot open the browser.
- The one-click setup installs a private Node runtime if necessary; the launcher also accepts Node.js installed on PATH. Re-run the current setup with the game closed if the editor or its runtime is missing.
- An outdated installer may install an older loader/editor. Check the installed version in `BepInEx/LogOutput.log` and compare it with the package version you intended to install.

## Setup or a course-package installer fails

- Close Disc Golf Masters, extract the relevant ZIP completely, and run the installer from that extracted folder. Choose the folder containing `Disc Golf Masters.exe` when asked for the game folder.
- The Course Studio setup downloads BepInEx and Node.js when missing, so it needs internet access in that case. It leaves an existing BepInEx installation in place, and stops on incomplete or conflicting files.
- With TechDiscMod, install/enable TechDiscMod first, then run Course Studio setup 0.5.124 or newer. Setup reads its absolute Doorstop target and installs beside the other plugin in the external BepInEx folder. Keep `doorstop_config.ini` and `winhttp.dll`; there is no need to uninstall TechDiscMod. Use the newly created Course Studio shortcut so export targets the active loader. Re-run Course Studio setup after changing which loader starts the game.
- If a previous Course Studio installation remains under the game folder, setup preserves it and prints a warning. Import its courses and maps into the active folder shown by setup before testing. Do not remove the other mod's BepInEx host while Course Studio uses it. Its disable/uninstall controls stop both plugins.
- The low-level installer accepts `-BepInExRoot '<active BepInEx folder>'` for an external host. Prefer the setup EXE or `Setup-CourseStudio.cmd`, which detects that folder automatically. Older standalone map-package installers assume a game-local plugin folder; with an external host, import/export the map using the active Course Studio editor or copy the map package's `Payload` contents into the active plugin folder.
- For a separate map package, install Course Studio first and use that package's `Install-CourseModPackage.ps1`; a raw BONELAB ZIP is a converter input, not an installable course package. See [installation](PLAYER_GUIDE.md#2-install-a-separate-course-or-map-package) and [conversion](PORTING_GUIDE.md#convert-a-bonelab-pc-map).
- A course-package collision is refused unless `-Overwrite` is explicitly provided. Back up your course/map files first and read the error before retrying.

## Original course maps are missing

Open the DGM offline course selector once with the loader installed. The plugin exports built-in metadata and top-down previews. The editor can show schematic maps until those generated assets exist.

## Installed map is absent or says setup required

- Confirm a course JSON exists in `Courses` and its `mapScene.bundlePath` points to a `.bundle` beneath `Maps`.
- Confirm the scene and dependency files exist and match the JSON paths exactly.
- For a bundle-only map, enter the exact `.unity` asset path inside the bundle.
- Use **Installed maps → Scan maps** after installing or moving files; reopen Course Studio if the list still does not refresh.

## Course does not appear in game

- On the EA 1.8 update, older loaders can log `MissingMethodException: UnityEngine.Sprite Dgm.CourseLayout.GetCoursePreviewImage()` and show only built-in courses, even while the loading popup appears. Update to 0.5.118 or newer; re-exporting the same map alone does not fix that API mismatch.
- Read `BepInEx/LogOutput.log` for `CustomCourseLoader` validation warnings.
- Confirm the course JSON is directly inside the plugin's `Courses` folder and the ID/name/hole count are valid.
- Confirm `baseCourse` matches a course ID in the installed DGM build.
- Validate course and referenced files with `Tools/ValidateCoursePackage.ps1`.
- Restart the game after exporting course files.
- When export falls back to the folder picker, select the `BepInEx/plugins/CustomCourseLoader` folder, not the game root. Confirm the editor reports success and the JSON appears directly in `Courses`.

## Imported map fails to load

- Check that the bundle is a UnityFS AssetBundle for the correct PC platform and that `scenePath` names a scene inside it.
- Add every required dependency bundle and verify the dependency paths.
- Compare the source bundle's Unity version with the DGM player. Unity does not promise forward compatibility for AssetBundles.
- Check BepInEx logs for asset, scene, material, and missing dependency errors.
- Some source shaders, scripted components, lightmaps, colliders, and game-specific systems may not be supported. The importer copies bundles; it does not convert their internals.

## Tees/baskets or OB look wrong

- Original terrain uses local right/up/forward offsets based on the built-in tee. Check tee calibration and map width before placing markers.
- Imported maps use absolute world X/Y/Z. Check map bounds, ground height, and world positions.
- OB polygon points use the local horizontal frame from the hole tee.
- For an older imported course on a generated overview, check **OB limits** for **Align earlier OB zones to preview**, review the adjusted zones, export and restart the game. The button affects zones across all holes. Generated overviews use their recorded or inferred image bounds; manually supplied screenshots still require matching calibration. Version 0.5.117's fix has automated coverage but needs in-game verification.
- Use the per-hole reset buttons to restore original positions.

## The game crashes right after a round completes

- Reproduced 2026-12-21 on the current build: a full Thunder Hollow round completes, the game's round-complete flow runs, and a few seconds later `Disc Golf Masters.exe` dies with an access violation. BepInEx's `ErrorLog.log` holds the stack:

  ```
  Fatal error. System.AccessViolationException
     at Il2CppInterop.Runtime.IL2CPP.il2cpp_object_get_class(IntPtr)
     at Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get(IntPtr)
     at Dgm.SoloRoundManager.get_selectedCourse()
     at TechDiscInput.DrivingRangeWorld.ReadReadings(...)
     at TechDiscInput.DrivingRangeWorld.KeepField(Single)
     at TechDiscInput.DrivingRangeWorld.Tick(Single)
     at TechDiscInput.TechDiscInputPlugin+ScriptedThrow.Update()
  ```

- The faulting read is TechDiscMod's per-frame driving-range reading of `SoloRoundManager.selectedCourse` after the game has torn the round object down at round end; the interop wrapper dereferences the freed object and the access violation is not catchable. Custom Course Loader does not appear anywhere in the stack; whether a built-in course's round completes cleanly beside TechDiscInput was not tested in this pass. The fix belongs to TechDiscMod (guard or stop that read when no round is in play); see that project's repo for its own investigation.
- Two more occurrences the same day (2026-12-21, Dellwood White with the re-enabled rough-grass bundle) came in the hole-completion shape rather than round end: the hole's scorecard ran, the next hole spawned and played, and the game died on the following scripted throw. No stack was captured (each restart overwrites `ErrorLog.log` and the previous `LogOutput.log`), but the flow matches the recorded crash - it fires around the game's own hole/round teardown, not on map content: throws without a hole completion in between did not crash, and the recorded Thunder Hollow repro above crashed the same way beside Thunder Hollow's own (small, always-enabled) grass renderer, so the grass content is not implicated. If a stack is ever needed, copy `ErrorLog.log` and `LogOutput.log` out before restarting the game.
- Two older crashes with the same "after finishing" shape were Unity out-of-memory reports (2026-11-24 and 2026-12-01, both on older game builds, `ALLOC_CACHEOBJECTS` at 1.5-4.5 GB), not access violations; their dumps are under `%LOCALAPPDATA%\Temp\Spinoff Games\Disc Golf Masters\Crashes`.
- A separate loader finding from the same reproduction: a per-hole `shotLimit` never completes its hole, because the game already fills the in-progress score with the throw count when `OnThrowComplete` fires, so the loader's "score not recorded yet" guard always skips. The feature is unused while every course ships `shotLimit: 0`; fixing it needs a hole-completed signal that distinguishes in-progress from completed.

## Report a reproducible issue

Include the plugin version, DGM build, BepInEx version, course JSON, imported map source/version (if relevant), exact steps, and relevant log lines. Remove account names and unrelated personal paths from logs before posting. Do not upload game files or large map bundles unless the author and applicable licenses allow sharing them.
