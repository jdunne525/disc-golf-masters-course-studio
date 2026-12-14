Course Studio, as installed
===========================

This folder holds Course Studio and the mod loader it installs onto. Nothing here needs a command
line: the game loads the mod by itself, and the manager window switches and removes mods.

What is in this folder
----------------------
  BepInEx\plugins\CustomCourseLoader\   the plugin, its Course Editor, and your Courses\ and Maps\
  CourseEditor\ is served by the shortcut "Disc Golf Course Studio" - the editor you design with
  Courses\ and Maps\                       your own content, never deleted by an uninstall
  CourseStudioEditor.cmd                the shortcut's target: it opens the editor the game loads
  loader\                the mod loader's library, its command line and its manager DiscGolfMastersModManager.exe
  loader-package\        the loader's own files (BepInEx core, the .NET runtime, the doorstop shim),
                         unpacked from loader-package.zip when this install brought the loader
  vendor\mod-loader\     the copy of the loader's files this setup installed from
  Tools\Loader.cmd       the same answers in a command window, if you want them: status, mods,
                         enable, disable, uninstall, gui, adopt, audit
  game-root.txt, loader-root.txt   the two folders this install wired: the game, and the loader that
                         loads this plugin. The manager reads them; so does an uninstall
  Setup-CourseStudio.ps1             what Setup ran, and what you can run again to repair an install

The window that manages the mods
--------------------------------
"Disc Golf Masters Mod Manager" - Start Menu\Programs\Disc Golf Masters, and the Desktop if you ticked
that box - is the mod loader's manager. It lists every mod installed on this loader, whichever mod
installed first: this one, the Tech Disc mod, any other mod built for the same loader. Each mod has
its own switch, its own version and its own Uninstall button, so switching one off costs only that
mod and uninstalling one leaves the other installed and loading.

The manager is installed with whichever mod you installed first and is removed only when the last mod
on this loader is uninstalled. Until then it stays where it is, and the shortcut is left alone: it
opens the same window whatever you installed.

It also installs, and opens. Each mod leaves a copy of what it installed under the loader, so the
manager's Install button puts a mod back with no setup program and no files of the mod left on the
machine - uninstalling Course Studio does not mean downloading it again. And each mod has a button
for its own control panel: the manager runs that mod's own program, Course Studio's editor included,
and never reads its settings, so a mod's panel is that mod's own tool.

Its command-line equivalent is Tools\Loader.cmd gui, and Tools\Loader.cmd status says the same thing
in text.

Turning Course Studio off, and taking it out
--------------------------------------------
  Switch it off          the manager's switch for Course Studio. The plugin file is renamed aside and
                         the game starts as if Course Studio were not installed; your courses and maps
                         stay in place. Switch it back on from the same window.
  Uninstall Course Studio its Add/Remove Programs entry, or the manager's Uninstall for it. Either
                         takes out this folder's files and Course Studio's plugin. If another mod
                         loads through this loader, the loader and that mod stay exactly as they are.
                         If nothing else loads through it, the loader goes too and the game folder is
                         back to what Steam installed: only winhttp.dll and doorstop_config.ini were
                         ever written there, and both are the loader's.
Your Courses\ and Maps\ are never deleted by either. An uninstall that finds them says so and leaves
them standing.

Two mods on one loader
----------------------
Install either mod first; both orders work. The second install finds the loader the first brought,
copies only its own plugin, and adds its own line to the loader's record in loader\loader-mods.json.
That record is what the manager reads, and what the Tech Disc mod's panel reads: one list, one
switch per mod.

Mods are written by different people, and a mod that changes the same part of the game as another can
still fight with it - that is the mod authors' work, not the loader's. If a throw never finishes while
both mods are on, switch one off in the manager and try again: the loader changes nothing else.

Repairing an install
--------------------
Close the game, then run Setup-CourseStudio.ps1 again from this folder - it installs over what is
there and changes nothing that is already right. Tools\Loader.cmd status says what the loader holds,
which mods are switched on, and what an uninstall would remove.
