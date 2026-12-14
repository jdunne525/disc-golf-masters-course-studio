# Handover exports

Everything this checkout changed since `d4f7615`, in two shapes, so the work can be taken up without
this checkout:

* `0001-coexistence-and-shared-loader.patch` - the commits, in order, each with its message.
  `git am patches/0001-coexistence-and-shared-loader.patch`
* `course-studio-coexistence.diff` - the same change as one diff, for reading or for `git apply`.

Both leave this folder out of themselves: the exports describe source changes, and folding an export
into its own history would double the file every time it was refreshed.

To refresh them after new commits:

```
git format-patch d4f7615..HEAD --stdout -- . ':(exclude)patches' > patches/0001-coexistence-and-shared-loader.patch
git diff d4f7615 HEAD -- . ':(exclude)patches' > patches/course-studio-coexistence.diff
```

The base is `d4f7615`, the commit this checkout started from. Nothing here is pushed anywhere: these
files are the handover.

What the change is, in short: the plugin stopped intercepting the game's disc and throw lifecycle
(`ImportedMapWaterCheckPatch` on `DiscBehaviour.FixedUpdate`, the throw and ground patches on
`DiscBehaviour.Throw` and `DiscBehaviour.GroundAction`), the build compiles against the installed
game's generated interop with a gate that fails a build asking for a member that interop does not
answer, a load-time self-check logs which members this build answers, and the loader
(`vendor/mod-loader/ModLoader.ps1`, pinned by hash from the mod loader repo) owns the doorstop ini,
the shim, the plugin folder and the record of which files belong to this mod - so either mod can be
installed, switched off and uninstalled while the other keeps working. The loader's window is the
Disc Golf Masters Mod Manager (`loader\DiscGolfMastersModManager.exe` at the loader root, one Windows
shortcut), installed by whichever mod's setup ran first: it lists every mod the registry holds, installs
a mod from the copy that mod left under `<loader root>\mods\<id>`, and opens a mod's own control panel
by running the executable that mod's installer recorded - Course Studio names `CourseStudioEditor.cmd`.
