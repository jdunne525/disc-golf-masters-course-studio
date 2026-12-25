# The shared Disc Golf Masters mod loader

Course Studio loads through the same loader as TechDiscMod. That loader is its own repository,
`DiscGolfMasters_ModLoader` (checked out beside this one as `..\DiscGolfMasters_ModLoader`, with its
own remote when one is cut), and Course Studio ships none of it: no `doorstop_config.ini`, no
`winhttp.dll`, no `BepInEx\core`, no .NET `coreclr` runtime.

## What Course Studio does with it

`Setup-CourseStudio.ps1` and `Install-CourseStudio.ps1` ask the pinned copy of the loader library
(`vendor\mod-loader\ModLoader.ps1`) whose startup hook is in the game folder:

| the game folder's `doorstop_config.ini` | what Course Studio does |
| --- | --- |
| carries the loader's marker, or a mod marker the loader knows (`# TechDiscInput doorstop config`) | adds only `BepInEx\plugins\CustomCourseLoader\` and registers itself in `<loader root>\loader-mods.json`. It writes no loader file and no BepInEx of its own |
| carries neither marker | refuses: that ini belongs to another mod framework, and nothing is overwritten |
| absent, and no loader anywhere | brings the loader: the package it carries (`loader-package.zip`, unpacked at install time) is the loader repo's own files - `BepInEx\core\*`, the flat `dotnet\*` and the doorstop `winhttp.dll` - laid down in the folder the setup chose, and Course Studio is registered as the mod that brought the loader in. It ships no BepInEx of its own outside that package |

`vendor\mod-loader\check-loader-sync.ps1` fails the build when the pinned copy drifts from the loader
repo without being re-pinned (`tools\pin-loader.ps1` in that repo re-copies it and re-records its
hash).

## Enable, disable, uninstall

The loader switches a plugin by renaming its dll (`CustomCourseLoader.dll` <->
`CustomCourseLoader.dll.disabled`) - a folder rename fails while the game runs, and this plugin's
folder holds the person's courses and imported maps.

```powershell
powershell -File Tools\Loader.ps1 status            # both mods, their state, their files
powershell -File Tools\Loader.ps1 disable -Mod coursestudio
powershell -File Tools\Loader.ps1 enable  -Mod coursestudio
powershell -File Tools\Loader.ps1 uninstall -Mod coursestudio [-DryRun]
powershell -File Tools\Loader.ps1 adopt             # an install made before the loader repo existed
```

Uninstall removes Course Studio's own dll and editor files. `Courses\`, `Maps\`,
`CourseEditor\catalog.js`, `CourseEditor\assets\maps` and the previews are the person's data and stay
where they are; the loader and TechDiscMod are untouched. Uninstalling both mods removes the loader
last, and nothing deletes a folder by folder. The verb answers what the loader holds afterwards - the
mods still registered on it and the plugin dlls still in its folder - in a dry run as well as in the
real thing, so a `-DryRun` cannot promise a loader the real run then takes away.

## The manager window comes with whichever setup ran first

The loader's manager - `loader\DiscGolfMastersModManager.exe` at the loader root, the **Disc Golf
Masters Mod Manager** - is the loader's file, not a mod's.
Course Studio's setup carries its pinned copy (`vendor\mod-loader\DiscGolfMastersModManager.exe`) and hands it to the
loader during the install, whether this install brought the loader or went onto one TechDiscMod brought.
Nothing is installed separately: a person installs Course Studio and gets the window that lists both
mods, with one Windows shortcut named "Disc Golf Masters Mod Manager" on the Desktop and in
`Start Menu\Programs\Disc Golf Masters`. The manager is the mods' point of entry, so its Desktop copy
is not the setup's Desktop box to choose - that box is Course Studio's own Desktop shortcut, named
"Course Studio" and pointing at `CourseStudioManager.exe`.

The window reads `<loader root>\loader-mods.json`, so it offers what is actually installed rather than a
list either mod wrote into it: Install, Enable, Disable, Uninstall this mod, Take every mod out, a
mod's own control panel, Run its setup program, Adopt an install made the old way, Loader status. A mod
neither repo knows about appears in it the same way, because the window asks the registry and calls the
loader's verbs; it holds no mod's code.

Two things each install records make those buttons work after the mod is gone. The mod leaves a copy of
what it installed under the loader, in `<loader root>\mods\<mod id>`, with where each file goes: that is
what **Install** puts back, with no setup program and no repo on the machine, and a person's `Courses`
and `Maps` are never part of the copy. And the mod names its own control panel - Course Studio's is
`CourseStudioManager.exe`, the window that lists the library and imports courses, and opens the web
editor from inside it - which the manager opens by *running that file*. A Course Studio installed before
the window shipped still names `CourseStudioEditor.cmd`, and its setup keeps that panel when no manager
exe is in the package. The manager reads no mod's settings and hosts no mod's panel: a mod's tool is that
mod's program, with its own files in it.

The shortcut and the manager go with the loader, so they survive both mods' individual uninstalls and
are removed when the last mod on that loader is taken out. Course Studio's setup neither writes nor
removes that shortcut - its own Start Menu group holds the editor and a `Loader.cmd status` entry.

The shortcut and the manager go with the loader, so they survive both mods' individual uninstalls and
are removed when the last mod on that loader is taken out. Course Studio's setup neither writes nor
removes that shortcut - its own Start Menu group holds the editor and a `Loader.cmd status` entry.

## Migrating an install made before the loader repo existed

On a machine where TechDiscMod wrote the game folder's ini and Course Studio installed into its
plugin folder - which is how both got installed today - run the loader once:

```powershell
powershell -File <loader repo>\tools\loader.ps1 adopt
```

It reads the old ini's paths, registers both plugins it finds by their dll names, backs the ini up
beside itself and rewrites it with the loader's marker and both keys `enabled = true` and
`ignore_disable_switch = true`. Nothing is copied, moved or deleted, and the next launch loads both.
Running it again changes nothing.

## The build rule that came out of the coexistence failure

Both plugins loaded at once and the game's throw bookkeeping stopped: a prefix on
`DiscBehaviour.FixedUpdate` read `Rigidbody.velocity`, this build's generated interop answers only
`get_linearVelocity`, and a `MissingMethodException` for an absent member is thrown when the *calling
method* is compiled - before its own `try` block - so it left the prefix and the game's own body never
ran. Three rules now hold it shut:

1. **Compile against the installed game's `BepInEx\interop`.** `CustomCourseLoader.csproj` references
   every dll in that folder rather than a list of assemblies, and `build.ps1` refuses a root with no
   generated interop. A member Unity's own reference assemblies carry and this build did not generate
   then cannot be referenced at all, so it fails in the build instead of throwing in the game.
2. **`Tools\TestInteropCompatibility.ps1`** reads the built dll's member references and fails on any
   the installed interop does not answer. `build.ps1` runs it before the dll is installed; it is a
   release gate, not a check you may skip.
3. **Optional members are resolved at runtime.** `Runtime\UnityMember.cs`, `UnityRenderTexture` and
   `UnityFont` look a member up by name once, log it as skipped when this build answers nothing, and
   never call a member the caller was compiled against. `Plugin.Load` calls
   `Runtime\CompatibilityCheck.cs` before any patch is installed: it logs which of the members this
   plugin asks for this build answers, and it refuses to stay silent about any patch of this
   assembly that sits on the game's disc or throw lifecycle
   (`DiscBehaviour.FixedUpdate`, `Throw`, `GroundAction`, `OnCollisionEnter/Stay`).

Nothing in this plugin intercepts a disc step, a lie or a throw. Course registration, imported scene
and bundle loading, tee and basket placement, the editor and the preview paths are what Course Studio
needs, and they run beside the game's own code.
