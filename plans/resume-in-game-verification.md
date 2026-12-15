# Resume plan: in-game verification of the Thunder Hollow visual port

Written 2026-12-14 after the Unity services incident halted verification mid-session.
Resume only when Unity's services are back (check status.unity3d.com from a phone, or reach
`services.unity3d.com` from any network). Nothing here touches the network or the game until
the person running it says go.

## Current state (verified 2026-12-14 ~22:40)

- Repo clean; port work committed at `c461f4e` (X0.(main).65). Only untracked file is the
  hook-generated `xscm.scm`.
- Game folder `G:\Games\steam_joe\steamapps\common\Disc Golf Masters` is **shipped state**:
  the mod's `winhttp.dll` / `doorstop_config.ini` pair is deleted; the game launches vanilla.
- Loader deploy folder `C:\Games\DiscGolfMasters_TechDiscMod`: `TechDiscInput.Il2Cpp.dll`
  removed by its own uninstaller; `CustomCourseLoader` plugin and the installed Thunder Hollow
  course content (`Courses/thunder-hollow.json`, card PNG, `Maps/thunder-hollow-map/scene.bundle`)
  remain but load only if doorstop is installed again. Temporary `OfflineBootGuard.dll` deleted
  and must **not** be re-added (user forbade boot-guard plugins and network edits).
- No game process running. One WerFault dialog was killed earlier (it steals input focus).
- Scratch artifacts live in git-ignored `_sandbox`: Unity project + built bundle
  (`_sandbox/thunder-unity`), package test folder (`_sandbox/pkg-test`), probe renders
  (`side-view.png`, `tee-view.png`, `map-view.png`, `sky-view.png`), top-down reference
  (`_sandbox/gl-reference.bmp`), launch logs (`player-*.log`), helper scripts
  (`shot2.ps1`, `input2.ps1`, `list-windows.ps1`), and `SESSION-NOTES.md`.

## Attempt log 2026-12-14 ~23:00 (post-incident, before this plan)

- The person's own vanilla launch booted clean and reached gameplay (InGameUI) and back:
  Unity services are usable again on at least the vanilla path (`Player.log`, 23:00).
- A modded launch then crashed every time with `ServicesInitializationException` (Cloud Save
  uninitialized after `Boot step failed: IPlatformService`): with both plugins
  (`player-resume1/2.log`), with CustomCourseLoader only (`player-resume3.log`), and with
  doorstop + **zero plugins** (`player-resume4.log`). Vanilla wins the boot race, any BepInEx
  load loses it while Unity's auth endpoint is still degraded - so the crash is Unity-side
  timing, not a plugin and not the port work.
- Consequence: in-game verification stays blocked until a modded launch boots. Do not keep
  retrying launches while that holds; check once per day at most, and if vanilla boots but
  modded still crashes, treat it as Unity-side and wait or raise it with them.
- Side effects cleaned: two stale CourseEditor `server.js` node processes (Dec 10 and Dec 13)
  were killed to free the plugin folder; the portal's own `core/server/dist/index.js` node
  process was left alone. Mod install state restored to installed (doorstop pair +
  TechDiscInput + CustomCourseLoader with Courses/Maps/CourseEditor).

## Phase 0 - precondition (no game launch yet)

1. Unity status page green, or `services.unity3d.com` reachable from a phone - and note the
   attempt log: reachability of those hosts is not a reliable signal; the real gate is below.
2. Confirm no `Disc Golf Masters.exe` process and no `WerFault.exe` running.
3. Confirm game folder still has no `winhttp.dll` / `doorstop_config.ini` (shipped state) unless
   Phase 2 is wanted.
4. **Boot-stability gate:** one modded launch must reach the menu. If vanilla boots but the
   modded launch dies with `ServicesInitializationException`, stop and wait - that combination
   means Unity's auth endpoint is still degrading the modded boot race (see attempt log).

## Phase 1 - clean boot check (mods off)

1. Launch the game once: `Start-Process` the exe with `-logFile _sandbox/player-resume1.log`.
2. Poll `tasklist` for ~90 s; a boot that survives means services recovered.
   The crash signature to look for is `ServicesInitializationException` / `Boot step failed:
   IPlatformService` in the player log - if it appears, services are still down; stop and wait.
3. Screenshot with `_sandbox/shot2.ps1` (do **not** use `shot.ps1 -ProcessName`: it picks
   `GetProcessesByName(...)[0]`, which can be a child stub with no window).
4. Read the screenshot: main menu reached = environment restored.

## Phase 2 - decide mods on/off (person's call, not ours)

- For visuals-only verification the course loads through `CustomCourseLoader`, which needs
  doorstop installed again: `tools\mod.cmd install` in `G:\work\git\DiscGolfMasters_TechDiscMod`.
- Verify the installed content is still present afterwards: `Courses/thunder-hollow.json`,
  `Courses/thunder-hollow-card.png`, `Maps/thunder-hollow-map/scene.bundle` (~3.4 MB).
- Never re-add OfflineBootGuard or edit hosts/doorstop by hand beyond the mod's own installer.

## Phase 3 - drive to Thunder Hollow and screenshot

1. Dismiss the "game modification identified" dialog with Enter (it swallows all input while up).
2. Navigate: PLAY/SOLO -> course list -> Thunder Hollow card -> course page -> play hole 1.
   Input via `_sandbox/input2.ps1` (it AttachThreadInput-activates the window; plain
   `input.ps1` fails foreground on this box). UI driver keys: F12 dump, F9 pointer step,
   F10 press. Arrow keys need the extended flag; F7/F8/F11 never arrive.
3. Kill any WerFault that appears mid-drive (it steals the foreground).
4. Screenshot the tee view and one mid-hole view; read the PNGs and compare against
   `_sandbox/gl-reference.bmp` and the Unity probe renders: ground paint/areas, foliage tints,
   structures/amenity marks, sky dome, hillshade.
5. Confirm in `BepInEx/LogOutput.log`: course registered, card image loaded, hole placed with
   tee/basket coords. Placement must still match `Tools/VerifyGlideLineHoles.cjs` (looks only,
   never placement or collision).

## Phase 4 - settle and report

1. Re-run offline suites if anything changed: `node --check` on the tools, `Tools/VerifyGlideLineHoles.cjs`,
   `Tools/ValidateCoursePackage.ps1`, `Tools/TestCourseConverters.ps1`.
2. Leave the install in the state the person chooses (mods on or off) and say which.
3. Update `plans/visual-quality-port.md` status and report separately: compiled, package-validated,
   in-game verified.
4. Licence position (D1) still open: Studio-derived assets stay out of release archives until
   sign-off; bundle stays in ignored `_sandbox`.

## Where the runbook lives

`docs/IN-GAME-VERIFICATION-RUNBOOK.md` (committed with this plan's update) carries the launch
rule (Steam only), the auto-run config and its save-on-exit gotcha, screenshot/input script
notes, and the artefact map. Read it first when resuming.

## Standing prohibitions from 2026-12-14

- No network probes, hosts edits, or boot-guard plugins.
- No launching the game without an explicit go-ahead.
- Do not package or commit anything Studio-derived, or any generated map previews/pallets.