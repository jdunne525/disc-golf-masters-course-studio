# In-game verification runbook (Disc Golf Masters + CourseStudio loader)

Written 2026-12-14 after the post-incident boot failures were resolved. Read this before any
launch, drive or screenshot of an imported course.

## Launch: always through Steam, never the exe directly

- `powershell -Command "Start-Process 'steam://run/2819400'"` is the launch that boots.
- Launching `Disc Golf Masters.exe` directly from a shell (Start-Process with or without
  `-logFile`) dies at boot with
  `Unity.Services.Core.ServicesInitializationException: The Cloud Save service has not been
  initialized` after `[ServiceBootloader] Boot step failed: IPlatformService`. This happened on
  every direct launch (vanilla included? no - vanilla was only ever launched from Steam or the
  desktop) and is a launch-context problem, not a mod problem: it reproduced with **zero**
  plugins loaded and with doorstop present.
- Evidence chain: five direct-exe launches crashed (both plugins, one plugin, zero plugins);
  three Steam launches booted (2026-12-14 13:26 by another session, 23:2x and 23:3x with
  Thunder Hollow loaded). The Unity-services outage of that evening was real but separate; the
  boot crash followed the launch path, not the mods.
- If a launch dies, check `BepInEx/LogOutput.log` and the player log for
  `Boot step failed` / `ServicesInitializationException` before blaming any plugin.

## Driving to a course without a keyboard owner

- `TechDiscInput`'s auto-run presses the game's own menu buttons from inside the process
  (no injected keys, no pointer), so it works with the desktop locked or absent. Config lives in
  `C:\Games\DiscGolfMasters_TechDiscMod\BepInEx\config\com.techdisc.input.cfg`:
  - `MeasurementAutoRun = true` turns it on;
  - `AutoRunCourseCard = <course name>` picks the card by its label text (case-insensitive);
  - `AutoRunCardIndex = -1` means match the text instead of the list position.
- The config is read **once at plugin load**: edit it, then restart the game (via Steam) for the
  change to take effect.
- Route it drives: launch dialog -> SOLO -> course card -> layout -> PLAY -> tee. It logs every
  button and press (`auto-run: pressed [n/20] ...`), and the loader logs
  `Placed hole i of '<course>'` with tee/basket coordinates once the round loads.

## Screenshots and input

- Screenshots: `_sandbox/shot2.ps1 -Out <path>` (title-exact PrintWindow capture). Do not use the
  skill's `shot.ps1 -ProcessName`: it picks `GetProcessesByName(...)[0]`, which can be a child
  stub with no window.
- Keys/clicks: `_sandbox/input2.ps1 -ProcessName "Disc Golf Masters" -Combo <key>`; it
  AttachThreadInput-activates the window first (plain activation loses the foreground here).
  UI driver keys: **F12** dump (`button[i] path @(x,y) WxH` lines in `LogOutput.log`),
  **F9** pointer step, **F10** press. Arrow keys need the extended flag; F7/F8/F11 never arrive.
- A `WerFault.exe` crash dialog steals the foreground; kill it before driving.

## Where things live

- Installed course: `plugins/CustomCourseLoader/Courses/thunder-hollow.json` + card PNG +
  `plugins/CustomCourseLoader/Maps/thunder-hollow-map/scene.bundle` under
  `C:\Games\DiscGolfMasters_TechDiscMod`.
- Source of the bundle: `_sandbox/thunder-unity` (Unity project, git-ignored) built by
  `Tools/UnitySceneBuild/ThunderHollowBuilder.cs`; packaged by `Tools/ConvertUnitySceneBundle.ps1`.
- Offline verification that must keep passing: `Tools/VerifyGlideLineHoles.cjs` (placement,
  colliders, ground mesh - looks only, never placement), `Tools/ValidateCoursePackage.ps1`.
- Visual targets: `_sandbox/gl-reference.bmp` (Studio top-down), `_sandbox/thunder-unity/
  {side,tee,map,sky}-view.png` (Unity probe renders), `_sandbox/thunder-background.jpg` (site
  photo), `_sandbox/thunder-unity/Assets/Data/sky-midday.jpg` (Studio sky photo).
- Session notes: `_sandbox/SESSION-NOTES.md`; resume plan: `plans/resume-in-game-verification.md`.
## If the game self-updates and the mod stops loading

Steam can apply a game update between sessions (watch `GameAssembly.dll`'s timestamp). BepInEx then
declares the interop assemblies outdated, runs Cpp2IL, and fails on newer metadata
(`Unsupported metadata version found! We support 23-106, got 108`), ending with
`Unable to execute IL2CPP chainloader, no plugins will be loaded`. The game still launches vanilla and
shows its own "Game modification detected" dialog, which is the game's file check, not injection.

Recovery, in order of preference:

1. Roll the game back to the previous build in Steam (beta/beta-rollback tab) so the pinned interop
   matches again.
2. Install a BepInEx/Cpp2IL build that supports the new metadata version. This needs a network
   download and must be authorized explicitly before use.
3. To keep compiling in the meantime, restore interop DLLs into `<loader root>\BepInEx\interop\`
   (a pre-update backup exists at `C:\Games\DiscGolfMasters_TechDiscMod$d`); `dotnet build` guards on
   `Assembly-CSharp.dll` being present there. Do not fake `assembly-hash.txt`: old interop against a
   new GameAssembly risks native-offset crashes.

Symptom checklist: empty or stale `BepInEx/LogOutput.log`, zero "Spawned player" lines, vanilla menu.

## Metadata 108: no public interop tool as of 2026-12-16

The 2026-12-16 game update moved the game to IL2CPP metadata version 108. Every parser available on
this machine caps at 106: BepInEx be.793 (bundled Cpp2IL), the Feb 2026 set at
`C:\Games\DiscGolfMasters_TechDiscMod$d` (Cpp2IL 2022.1.0-pre.21), Il2CppDumper v6.7.46 (Jul 2024),
and Il2CppInterop v1.6.0 (Dec 2026, whose CLI only consumes Il2CppDumper output). Consequence: no mod
can load on the updated build until a parser supporting 108 ships or the game is rolled back. The
course bundle, course JSON and loader DLL are intact and run on the previous build.

Decision taken 2026-12-16: do not fake `assembly-hash.txt` (old interop against a new GameAssembly
risks native-offset crashes), do not chase Steam beta rollback through UI automation (unreliable and
abandons the updated build), and do not download further parsers without the person's authorization.
The loader core was upgraded in place to the Feb 2026 set with the old core kept at
`BepInEx/core-backup-2025-11`; interop DLLs were restored from `$d` so builds compile.

## Working stack on the 2026-12-16 game (metadata 108), verified 2026-12-16

The game self-updated to IL2CPP metadata 108; the December-5 interop set no longer matches it.
The working replacement is installed in `C:\Games\DiscGolfMasters_TechDiscMod\BepInEx`:

- `BepInEx\core`: BepInEx built from `master` (Unity.IL2CPP output), Il2CppInterop 1.6.0
  (Generator/Common/StructGenerator/Runtime/HarmonySupport), source-built Cpp2IL `development`
  (LibCpp2IL + Cpp2IL.Core), AsmResolver 6.0.1, AssetRipper.CIL 1.3.2, Iced 1.21.0,
  TerraFX.Interop.Windows (net6.0). Restore point: `BepInEx\core-backup-2025-11`.
- `BepInEx\interop`: 158 files / 155 DLLs regenerated for metadata 108.
- `BepInEx\config\BepInEx.cfg`: `UnityLogListening = false` is REQUIRED, or the chainloader
  never completes (`SetupUnityLogging` blocks on the new Unity logging bridge).
- The plugin loads with "33 applied, 1 skipped" patches; `CourseSelectionViewAwakePatch` is the
  skip (the regenerated stub has no `CourseSelectionViewController.Awake`).
- TechDiscInput still cannot load on this build: Il2CppInterop refuses to register delegate
  types ("Base class Il2CppSystem.Object is value type"). Its loss removes the F9/F10/F12
  UI driver; the game must be driven by keyboard instead.

### Keyboard-only route to a Thunder Hollow round (mouse injection is dead on this build)

1. Create `autostart-thunder.txt` in the plugin dir. The gate swaps the requested `CourseLayout`
   on the game's own `SoloModeViewController.StartPlayingNewRound`, so no card focus is trusted;
   delete the file for normal play.
2. Launch the game; press Enter to open the play page. The custom card list injects beside the
   vanilla cards.
3. Press Enter again. The swap makes whichever layout the game asks for resolve to Thunder Hollow;
   the gate then starts the round directly once the solo controller binds.
4. Poll `BepInEx/LogOutput.log` for "Spawned player on hole 1 tee".

The "Game modification detected" modal re-appears in some sessions and swallows every Enter on the
play pages. When the spawn line does not appear, repeat the pattern `space`, `tab`, `enter` (space
dismisses the modal, tab moves focus off its OK button, enter activates the page) until the log
shows the spawn. Never count Tab presses to reach a card; the swap removes that dependency.

### Build quirks this stack introduces (all handled in code)

- `BuildPipeline.BuildAssetBundles` reports success from `File.Exists`, so a stale bundle left by
  a failed build passes the check: delete `build/scene` before every Unity rebuild. Adding a second
  asset name to the streamed scene bundle produces no output; keep the asset list to the scene only.
- `Scene.isLoaded` reads false for loaded scenes; every gate on it was replaced by our own
  bookkeeping or `Scene.IsValid()`.
- `SceneManager.SetActiveScene` on the imported scene is refused; apply continues without it.
- `DelegateSupport.ConvertDelegate<UnityAction<...>>` throws; scene change events are skipped and
  the bundle scene is loaded synchronously instead of asynchronously.
- `AddComponent` of our own MonoBehaviour components fails (same native value-type refusal), so
  the loading driver and overlay stay unavailable; loading runs synchronously.
- The leaf shader must be written against URP includes (`Core.hlsl`, `UniversalForward` +
  `ShadowCaster` LightMode tags); legacy `UnityCG.cginc` passes are rejected as "not supported on
  this GPU". `StudioTreeKit.LeafShader` regenerates the shader source, so edit the embedded
  `ShaderSource`, not the generated `.shader` file.
