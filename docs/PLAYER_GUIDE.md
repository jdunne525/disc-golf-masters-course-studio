# Player guide

Course Studio adds a **custom course loader** and a browser-based **course editor** to the Windows version of Disc Golf Masters for offline play. The editor and loader are installed together; imported maps are separate.

## 1. Install or update Course Studio

1. Close Disc Golf Masters.
2. Open [GitHub Releases](https://github.com/josesantosdigital/disc-golf-masters-course-studio/releases) and download the newest `DiscGolfMasters-CourseStudio-Setup-….exe` asset. Run it. The installer is unsigned.
3. Setup looks for the Steam installation. If asked, select the **game's folder**: the folder containing `Disc Golf Masters.exe`, not the `steamapps` folder. To find it in Steam, right-click Disc Golf Masters in your library, choose **Manage → Browse local files**, and copy the folder location.
4. When setup finishes, start the game and open the **offline course selector** once. This lets the loader prepare built-in course information and previews. The first launch after a fresh BepInEx installation may take longer.
5. Use the **Course Studio** shortcut on your desktop. It opens the **Course Studio Manager** window, which lists your courses and does the importing; the browser editor opens from a button inside it. **Courses** lists the courses; **Maps** lists every map bundle in the library, including one that is installed but has no course naming it yet; **Layouts** edits the tee-and-pin variants of a course already installed; **Import** is where a GlideLine document or a BONELAB pallet becomes a course. **Courses** and **Maps** scroll: the mouse wheel over the list moves it, and the arrow keys, PageUp/PageDown, Home and End scroll the list of whichever tab you are on - Home back to the first entry, End to the last - so a library with more entries than fit on the page is still reachable. The header names the library the game reads - the folder the `course-library.txt` file beside the plugin names, or the plugin folder when there is no such file - and how many courses and map bundles it holds. **Folders…** names the course library, plugin folder, Unity project, Unity editor and GlideLine checkout when nothing beside the program records them; **Enter** saves the panel. A path you type that is not a folder is never used - the header says which folder the window works on instead.

Setup installs the loader and editor, uses an existing BepInEx installation where possible, and downloads the pinned BepInEx 6 IL2CPP and Node.js from their official sources when needed; downloads are checksum-verified. Internet is needed if a dependency is missing. If it finds an incomplete BepInEx installation or conflicting files, it stops and reports the problem. Existing courses, maps, generated previews and personal-best data are preserved on update. Close the game before updating.

The release ZIP is an alternative for manual or advanced use. Extract it outside the game folder and run `Setup-CourseStudio.cmd`; this uses the same setup. The lower-level `Install-CourseStudio.ps1` requires BepInEx 6 IL2CPP to be installed already. The release does not contain the game, BepInEx, or imported map bundles. See the [supported environment](SUPPORTED_ENVIRONMENT.md) for tested versions and limits.

**Using TechDiscMod too:** either mod can be installed first, with either setup, and either one works on its own. Both load through one mod loader: whichever setup runs first brings it, and the setup that runs second finds it and adds only its own plugin - it writes no second BepInEx and no second startup file. The **Disc Golf Masters Mod Manager** shortcut (on the Desktop and in Start Menu → Programs → Disc Golf Masters) opens one window listing every mod installed on this loader: switch either mod off and back on, uninstall either one, or take every mod out so the game starts with no mods at all. Uninstalling Course Studio leaves TechDiscMod installed and loading, and the loader itself goes only with the last mod on it. Your `Courses`, `Maps`, previews and personal-best data are never deleted by an uninstall. Setup prints the active plugin folder; all `Courses` and `Maps` paths in this guide refer to the course library described below. Existing data in a previous inactive installation is preserved and must be imported/copied into the active folder. Nothing is installed separately for the loader - installing a mod is the whole install.

### Where your custom courses and maps live

Course Studio keeps player content - the course JSON and card images under `Courses`, and the imported map bundles under `Maps` - in a **course library** folder of its own, outside the game folder and outside the mod folder. Setup creates it (`C:\Games\DiscGolfMasters_Courses`, or `Documents\Disc Golf Masters Courses` when `C:\Games` is not available) and names it in a `course-library.txt` file beside the plugin dll; the game and the editor both read the courses and maps from there.

- To keep your library somewhere else, edit that one line - an absolute path - and restart the game.
- With no `course-library.txt` present, content stays in the plugin folder beside the dll, exactly as older installs behave.
- Course files found in the plugin folder (an older install, or a package installed by an older package script) are moved into the library by the next Setup run. Byte-identical duplicates are cleaned up; a conflicting file is left in place and reported. Uninstall never deletes library content.

## 2. Open the Course Studio window

The window has three tabs and needs no command line.

**Courses** lists every course in your library with where it came from (**GLIDELINE** or **BONELAB**, or
nothing for a course you made in Course Studio or the shipped sample), how many holes and layouts it
plays, its tee pads and map bundle, and whether it plays. It does not print a par line: which par a hole
plays depends on the layout the game is on, and that is the Layouts page's table. Each row has **Validate**,
**Open folder**, **Export as map file** and **Remove**; **Install map file…** at the top installs a course
ZIP someone built. A BONELAB row has no export button, because its bundle is someone else's packed pallet
content. A course whose map bundle is missing says which file is missing. **Remove** takes the course fully
out of the library - its JSON and its own cards, and its map folder when no other course uses it - with a
backup kept first, and it needs no extra step: the game reads courses from the `Data` folder, so once
the JSON is gone the course is gone. The **Maps** tab has the same **Remove course** on a missing-bundle
row, and **Remove bundle** on a bundle no course plays.

**Layouts** edits the tee-and-pin variants of a course that is already installed. Pick the course, and the
page shows the course's own base holes first; every layout the course defines is listed beside it. The hole
table shows the variant you selected, so you can change a hole's par, length, tee pad or pin for that layout
only - a field you leave alone keeps the course's base value. The length column follows the unit the header bar
picked: with **feet** a hole the file holds as 61 metres reads 200 ft, and with **meters** the metres the file
holds. The tee pad column lists pad colours (**White**, **Blue**, **Red**, **Yellow**, **Black**) and the pin
column lists basket letters (**A**-**E**), the same two columns the browser editor's Hole & tee table uses; the
course file is still written with the variant names the loader's baskets answer to. **Export CSV** writes the
hole & tee table as the CSV the editor reads back - `pos,hole,pad,pin,par`, with a leading `layout` column when
the course has several layouts - and **Import CSV** reads such a CSV onto the layouts in this page: rows naming
a layout land on that layout, rows without one land on the layout shown, and rows the course cannot use are
reported rather than guessed. That CSV carries no length, so lengths stay as they are. **Add layout** copies the variant you are looking
at to a new id, **Make this the default** picks the layout the game opens on, **Remove this layout** drops one,
and **Reload from the course file** reads the course back if you edited it elsewhere. **Holes this course
plays** holds the hole count, and **Trim to this many** drops the holes past it from the course - its hole
list and any layout override naming a hole past the number. Trimming cannot be undone except by importing
the course again, so it is a choice you make deliberately; the course JSON before it is kept in
`_layout-backups`. Nothing reaches the
course until **Save layouts to the course**: the save stages a new course JSON, the loader's own schema reads
it, and only then the course is replaced. The course JSON it replaced is kept in the library's
`_layout-backups` folder with the course id and a time stamp. A layout id already used, a tee pad the game's
baskets do not answer to, two default layouts, or a course that uses `autoLayout` are refused and the course is
left as it was. A course whose layouts move a tee or basket by its map position, yaw or offset cannot be saved
here - the page only carries par, length, tee pad and pin, and writing would drop the positions the file already
has - so **Save** stays closed on that course and the summary says to use the browser editor instead. A course
with layouts plays them in the game's hole chooser; the browser editor can do the same work with more art tools.

**Import** takes one of three things:

- **GlideLine course file** — the JSON a GlideLine Studio export produced, whatever extension Studio gave
  it (the chooser opens on `*.json`). The page is six numbered steps: the file, what it is, the course name
  and id, how it plays, the card, and install. The document's holes are installed **as they are** - hole N
  plays Studio hole N with the tee, pin, length and par the document carries - so nothing has to be set up
  here; pars, pads, pins and the hole count are edited on the Layouts page afterwards. Choose **Play on a
  game course** (needs nothing but Course Studio) or **Build the GlideLine map** (needs Unity, Node and a
  GlideLine checkout with `npm install` run in it; the page names which of the three is missing). The two
  servers the tree export needs are started by the build itself and stopped when it finishes - there is
  nothing to open a terminal for.
  The card step draws the document top-down, or takes a picture: **Import card PNG** chooses a PNG file,
  shows it, and copies it into the library as the course's card when the course is installed; the card it
  replaces is backed up first. The credit note is where the art came from - a mod page URL or a line saying
  you may use it - and it travels with the course in the import ledger.
- **BONELAB pallet** — a packed pallet ZIP or folder. Pick the scene, give the course an ID, name and
  base course, and install. A pallet carries the **scene only**: holes, tees, baskets, par and
  out-of-bounds come from the base course, so review the holes afterwards in the editor. The mod page URL
  you import from is recorded as attribution, not as permission.
- **Map file** — a Course Studio course package ZIP, the same one the **Export as map file** button
  writes. Its own installer rules apply.

Nothing is written while the game is running; the window says so and waits. Every action runs the same
script the command line runs, and its output streams into the window's log pane, with **Cancel**
killable mid-run. The log is also kept in `dgm-course-studio-manager.log` beside the other temporary files,
so a run that closed can still be read - that is the file to paste when something went wrong. Installs are
recorded in `import-ledger.json` beside the library, and anything the
window replaces is backed up in the library's `backups` folder first. The finer work — dragging tees,
drawing OB, card art, lighting — stays in the browser editor.

## 3. Install a separate course or map package

First install Course Studio as above. A Course Studio course package is a ZIP containing `Install-CourseModPackage.ps1`, `manifest.json`, `Payload` and a README. It is different from a raw BONELAB map ZIP; use the [conversion guide](PORTING_GUIDE.md#convert-a-bonelab-pc-map) for that.

1. Close the game and extract the course ZIP to its own folder.
2. In that extracted folder, open PowerShell or Windows Terminal. Run the following, replacing the example with the folder containing **your** `Disc Golf Masters.exe`:

   ~~~powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install-CourseModPackage.ps1 -GameRoot 'C:\Games\Disc Golf Masters'
   ~~~

   When Course Studio loads through a shared mod loader whose plugin folder lives outside the game folder, pass `-PluginRoot <that plugin folder>` instead of `-GameRoot`. With a course library configured (see above), the package's courses and maps are installed into the library, outside the game and mod folders; without one, into the plugin folder.

3. Read the output for errors. Start the game and choose the course in the **offline course selector**. If Course Studio was already open, select **Installed maps → Scan maps** to refresh its list.

The package installer verifies the package, paths and hashes. It refuses existing files by default; `-Overwrite` explicitly permits replacement, subject to shared-file checks. Back up your courses and maps first if replacing anything. Read the package README for its required loader version and any additional instructions. A layout-only package may require the recipient to obtain and convert the source map separately; follow its README and ensure the bundle paths match.

The manager window does the same thing without PowerShell: **Install map file…** on the Courses tab reads
the archive's header and manifest, and runs the installer that travels **inside** the ZIP, so a package built
by any Course Studio version is installed by that package's own rules. If the library already holds a
course the zip writes, the window asks to replace it and backs up the course it replaces first, instead
of failing. The header's **Play via Steam** button launches Disc Golf Masters through Steam
(`steam://run/2819400`), so after installing a zip you can start the game from the same window. Packages carry `FileHashShim.ps1` beside their installer because
Windows PowerShell 5.1 has no `Get-FileHash` of its own; a package built before that, which carries none,
gets the shim placed beside its installer by the manager and says so in its log.

To install files manually, put them in the course library's `Data` and `Maps` folders (or the plugin folder's, when no library is configured): the course JSON in `Data`, and referenced card/preview images, the GlideLine source document, and scene and dependency bundles in `Maps`, at the exact relative paths given in the JSON's `mapScene`, normally under `Maps`. Preserve all folder names; merely placing the original source ZIP in `Maps` does not convert it. Restart the game.

## 4. Open the editor and make a course

Press **Open Course Studio (web)** in the manager window, or run `CourseEditor\Launch-Course-Editor.ps1`
from the plugin folder if you installed manually. The editor starts a local server on `127.0.0.1` using an
available port and opens a browser. Use the URL opened by it: the port can change each time. The server
reads and writes your selected local game installation; it does not publish courses online. If you installed manually, run `CourseEditor\Launch-Course-Editor.ps1` from the plugin folder.

1. Choose **Original courses** to make a layout on a built-in map, or **Installed maps** to use a converted or installed map. If a map was added while the editor was open, use **Scan maps**.
2. Select **Edit course** to modify an installed layout or **New layout** to make a separate variation. Give it a distinctive course name and ID. Reusing an ID on export replaces that course's JSON and generated cards.
3. Select each hole and drag its tee and basket markers. Set their positions and height in the inspector, along with par, distance, and shot limit. A shot limit of `0` means no limit. Review every hole, particularly automatically planned holes.
4. To give one course several tee choices - red, white, blue - instead of separate course records, open **Course layouts** and choose **＋ Add layout**. Select **Edit** on a layout, then move the tees (or change pars and lengths) of the holes that layout should play differently; holes you do not touch keep the base (white) tees. Mark the layout the course should open on with **Make default**, and export. In game the course is one card whose layout list offers each layout, and each layout keeps its own personal best. See the [course format's Course layouts section](COURSE_FORMAT.md#course-layouts) for the JSON shape.
5. Open **Hole & tee table** to fill a course or a layout from a table instead of one hole at a time: set the number of holes, then choose a tee pad, a basket pin and a par for every hole. **Export CSV** saves the rows (`pos,hole,pad,pin,par`) and **Import CSV** fills them back, so a spreadsheet can hold the setup. The same file is what the manager's hole plan writes and reads; an older `hole,tee,pin` file still imports. See the [course format's hole plan CSV section](COURSE_FORMAT.md#the-hole-plan-csv).
6. To draw OB, open **OB limits**, choose **Draw OB zone**, click at least three boundary points on the map and choose **Finish zone**. In version 0.5.117, generated imported-map overviews account for the capture's world bounds. For older drawings, if **Align earlier OB zones to preview** appears, use it only if the zones should remain where you originally drew them; it adjusts zones on all holes. Review the results and export again. Custom screenshots without known world bounds may still need calibration. Test OB in game.
7. The tee and hole card can be turned on per hole in their inspector panels; they default to off. Hiding basket art retains the scoring trigger. For imported maps, **Map settings** includes bounds and optional rendering/lighting controls.
8. Select **Export to game** and look for the success message. Restart the game, open the offline course selector and select your custom card. A browser-local draft is not a substitute for exporting to the game; export or back up your course before changing browsers or clearing browser data.

**READY TO EDIT** in Installed maps means the scene path, scene bundle and listed dependencies exist; it does not establish in-game compatibility or correct hole placement. **AUTHORING CHECK** calls out settings that need review. Use **Delete map** only when you intend to remove its course and unshared map assets; back them up first. Shared assets referenced by other courses are kept. A course that plays a built-in course (no map bundle) is listed here too, with **Remove course**, and a course file that cannot be read is listed with **Remove course** as well - removing it deletes only that file, because which bundles it named is unknown. A course whose bundle was deleted by hand still shows here as missing, and **Delete map** removes its course file (and any unshared images) even when the bundle is already gone.

### If export asks for a folder

The local editor normally installs directly. If it instead opens a folder picker, choose `<game folder>\BepInEx\plugins\CustomCourseLoader`, not the game root. The editor creates `Data` and needed `Maps` paths beneath it. If it downloads individual files instead, place them as described in section 2. Check for the final success message and restart the game.

## 5. Convert a map

The included tools can package a compatible **BONELAB PC pallet ZIP or folder**, or an already-extracted compatible Unity scene bundle. Follow the [step-by-step BONELAB conversion guide](PORTING_GUIDE.md#convert-a-bonelab-pc-map). The manager's **Import** tab runs the same converter with a scene dropdown. Conversion requires PowerShell and the tools in the extracted Course Studio release ZIP or a source checkout; it is not a one-click conversion in the editor.

The converter copies selected scene/dependency bundles and creates a **starter** course. It does not extract BONELAB hole layouts or rebuild shaders, scripts, lighting or physics. Review and position the holes, tee/basket heights, bounds and OB in Course Studio, then test them in an offline round. Not every Unity map is compatible.

If you already have a compatible Unity scene bundle and know its internal `.unity` scene path, **Installed maps → Add map package…** opens a draft where you can select the scene bundle, enter its scene path and add dependency bundles under **Map settings**. Set a unique ID, preview and world bounds, review each hole, then export. This editor action does not unpack or convert a BONELAB ZIP.

## 6. Share a course

Built-in-course layouts need their JSON and referenced images; recipients need the loader and corresponding built-in course. Imported courses additionally reference map bundles. Share imported assets only when the creator and applicable terms permit it; otherwise share the source page and instructions so recipients can obtain and convert the map themselves. A source link is not the map itself.

Authors can create a versioned course ZIP with [New-CourseModPackage.ps1](../Tools/README.md#share-a-course-as-a-separate-zip). An imported-map package requires explicit asset inclusion and a recorded permission reference. The source reference is not itself proof of redistribution permission. Include the required Course Studio version, course ID, map source, and any known issues in your post.

## Disable or re-enable mods

1. Close Disc Golf Masters.
2. Download `CourseStudio-ModToggle-3.0.1.zip` from [GitHub Releases](https://github.com/josesantosdigital/disc-golf-masters-course-studio/releases) and extract it.
3. Double-click `Toggle-CleanMods.cmd`. If prompted, choose the folder containing `Disc Golf Masters.exe`. The window shows the current status: choose **Yes** to disable all BepInEx mods, **No** to restore and re-enable them, or **Cancel** to leave it unchanged. Start the game again after the success message.

The tool moves BepInEx and its recognised Doorstop loader files out of the game folder into a same-drive backup beside it. This includes all BepInEx plugins, the course loader, Aim Elevation, maps, courses and settings. Save your editor work first: disabling stops Course Studio's local editor server. On re-enable, the tool moves the files back, restores the startup hook, and reverses recorded changes from the previous 1.0.0 toggle if present. Mods independently disabled by other means remain disabled. An earlier backup named `Disc Golf Masters Mod Backup Safe` in the Steam library's `steamapps` folder is also recognised.

The tool refuses to overwrite existing files or mix an installed loader with an existing backup. Don't delete the backup or reinstall BepInEx while disabled; re-enable first. Other mod-loading systems and game modifications are not controlled. Whether the game's modification warning clears depends on its checks and other changes; this tool does not alter those checks. It has passed disposable folder tests, but a full disable/restore cycle has not yet been confirmed in-game.

## Backup and uninstall

Close the game, then back up `<game folder>\BepInEx\plugins\CustomCourseLoader\Data` and `Maps`. Custom-course personal bests are stored in `BepInEx\config\CustomCourseLoader.personal-bests.json`; back that up too if needed. To uninstall the loader/editor, remove the `BepInEx\plugins\CustomCourseLoader` folder after making backups. Remove BepInEx only if no other mod needs it.

For common problems, see [troubleshooting](TROUBLESHOOTING.md). When reporting an issue, include the loader version, steps, course/map name and relevant log lines; remove private paths before sharing logs.
