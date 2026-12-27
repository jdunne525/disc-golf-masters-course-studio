# Plan: Course Studio Manager — a desktop app to install, update and manage courses without the web UI

Written 2026-12-24 against plugin **0.5.118** candidate, commit `3c08125` (`X3.(main).182`). Companions:
`docs/GLIDELINE_IMPORT_PROCESS.md` (the six-stage chain stage by stage), `docs/COURSE_LAYOUT_WORKFLOW.md`
(the layout file that survives a re-import), `plans/glideline-any-course-import.md` (the player/creator
split and the map-file format), `docs/PLAYER_GUIDE.md` (where content lives today).

This plan is the **window** in front of all of that. Today a player opens the web Course Studio and a
creator runs PowerShell; neither is a program a person can click. The goal is one desktop app that a
person who has never modded a game can use: install a course ZIP, see what is installed, remove it,
and — for GlideLine people — import the document their Studio saved, pick the holes and layouts, and
update it when the document changes.

## What it is

**Course Studio Manager** — one WinForms window, three tabs, no browser, no command line. It ships and
installs **with** Course Studio, the same way the mod loader's manager installs with a mod, so it is never
a thing a person has to find or install separately: if Course Studio is on the machine, the manager is too.

- **Courses** — every course in the library, what kind it is, whether it is playable, and the four
  buttons: **Validate**, **Remove**, **Open folder**, **Export as map file (ZIP)**. Plus one button
  that opens the web editor for the finer work.
- **Maps** — every map bundle installed in the library, the same list the web editor's Map Explorer
  shows: the bundle a course plays, and a bundle that is installed but has no course naming it yet.
- **GlideLine** — the document a GlideLine Studio export produced (`.dgcourse.json`), and the map-file
  ZIP someone built from one.
- **BONELAB** — a packed pallet (`.zip` or folder), scene dropdown, install. Deliberately minimal.

It is a **front end, not a second implementation**. Every action runs the script in `Tools/` that the
command line already runs, streaming that script's output into the window's log pane, so there is one
behaviour per action and the window cannot quietly disagree with the repo. This mirrors
`../DiscGolfMasters_TechDiscMod/src/TechDiscModGui` (Install button runs `tools\*.ps1`) and
`../DiscGolfMasters_ModLoader/loader/ModManager` (the manager runs the loader's verbs and reads nothing
of the mods).

**Non-goals.** Hole-by-hole tee dragging, basket nudging, OB drawing, card art, lighting switches, the
map canvas — all stay in the web editor. A sharing site or catalog. Editing a Studio document. Anything
that touches the running game process: the app never talks to Unity or IL2CPP, it only writes files.

## The ways a course arrives, and what each needs

| Path | Needs | What lands in the library |
| --- | --- | --- |
| **Map-file ZIP** (the Import page, and the Courses tab) | nothing but Course Studio installed | course JSON + card + `Maps/<id>-map/scene.bundle` |
| **GlideLine layout-only port** | nothing but Course Studio installed | course JSON + card; holes play on a game course's own ground |
| **GlideLine full map build** | Unity 6000.3.27f1, a GlideLine Studio checkout, Node | course JSON + card + built scene bundle + tree/water manifests |
| **BONELAB pallet** | nothing but Course Studio installed | course JSON + card + scene bundle + its dependency bundles |

The ZIP path is the one that already works with no dependencies — the map file is the course package
`Tools/New-CourseModPackage.ps1` writes and `Tools/Install-CourseModPackage.ps1` installs, and the ZIP
carries its own installer inside. The web UI's **Install map file…** button (`package-import.js`,
`/api/install-package`) mirrors those same rules. This app gets the same rules by running the script,
not by re-implementing them.

## The window

Laid out in code, one font, no designer file, no `.resx` — the same house rule as the TechDisc panel and the
loader manager. Roughly **960×720**, resizable, per-monitor DPI, one scrollable page per tab, and a log pane
pinned at the bottom of every tab with a **Cancel** that kills the child process rather than pretending to
finish. Nothing runs while the window is doing nothing: every button starts a script, and the page is inert
while that script is talking.

**Hierarchy.** Four levels, in this order: **state** (the header) → **destination** (Courses) → **means**
(Import) → **details** (the step you are on) → **log**. The library is the destination and the first tab, so
someone who only wants to check what is installed never passes through an import page. Import is one page with
two sources rather than two pages, because there are two kinds of course and one workflow: pick what you are
installing, then the same numbered steps. Creator detail lives inside the step it belongs to, not on a page of
its own.

**Header, above the tabs, always visible.**

```
Course Studio Manager
Courses:   C:\Games\DiscGolfMasters_Courses          from course-library.txt
Plugin:    C:\Games\DiscGolfMasters_TechDiscMod\BepInEx\plugins\CustomCourseLoader   from loader-root.txt
Game:      not running                                   Unity: not found   Node: v22.22.1   Studio: not found
Catalog:   written by the game — 8 courses

[Courses] [Import]        Open Course Studio (web)     Refresh      Units: [feet ▾]
```

The header says plainly where content is and how it was found, because the library pointer is the thing a
person most often gets wrong (`docs/PLAYER_GUIDE.md#where-your-custom-courses-and-maps-live`). The tool line
is what decides which import options are open, so it sits at the top rather than being discovered mid-import.
Status is written as words — `not running`, `found`, `missing` — with colour only as a second cue.

**Courses tab** — the list, and the place a normal player spends their time.

```
Installed in C:\Games\DiscGolfMasters_Courses — 6 courses
[Install map file…]                                     Find: [__________]   Show: [All | Needs setup | Missing]

Knoch Knolls          GLIDELINE  18 holes · 2 layouts   plays fine
   [Validate] [Open folder] [Export as map file] [Remove]
The Canyons at Dellwood  GLIDELINE  18 holes · 6 layouts  needs setup: 3 holes have no tee/basket
   [Validate] [Open folder] [Export as map file] [Remove]
Tree Land             BONELAB    9 holes               plays fine
   [Validate] [Open folder]                        [Remove]
Winter Round          18 holes · 3 layouts           plays fine
   [Validate] [Open folder] [Export as map file] [Remove]
```

One row per course: name, holes and layout counts, a badge for **GLIDELINE** or **BONELAB** only, and one
status line that answers in plain words (`plays fine`, `needs setup: …`, `missing: Maps/…/scene.bundle`,
`schemaVersion 3 — the loader rejects this`). Buttons sit under each row rather than in a right-hand column,
so a long name does not push them off screen. **Export as map file** is absent on BONELAB rows, with the
reason on the row. A course with no badge — authored in Course Studio, or the shipped sample — keeps Validate,
Open folder and Remove, and no import actions. A row that is missing files keeps its buttons — Validate names
what is missing — rather than disappearing.

**Maps tab** — the installed bundles, named from the library the loader reads, not from the plugin folder.

The Courses and Maps pages scroll. Rows sit in `RowScrollPanel`, which sizes itself to its own content so a
library longer than the page reaches a vertical scroll bar instead of cutting the rows off, aims the mouse wheel
at the page under the cursor (Windows sends the wheel message to the focused control, and a page of rows has
none), and takes the arrow, PageUp/PageDown, Home and End keys for the tab that is open without needing focus.
A notch moves 40 px, a key step 24 px, Page half the page; Home and End stop at the first and last row.

```
Installed in C:\Games\DiscGolfMasters_Courses\Maps — 3 map bundles shown of 3
A bundle with no course yet is installed content: the Import page turns a document or a pallet into a course that names it.

Thunder Hollow        map file   plays fine
   [Open folder]
   Maps/thunder-hollow-map/scene.bundle, 70.9 MB; 1 dependency bundle; scene Assets/Scenes/ThunderHollow.unity; 18 holes on the map
   played by Thunder Hollow (thunder-hollow)
Loose Isle            bundle only   installed scene bundle - no course plays it yet
   [Open folder]
   Maps/loose-isle-map/scene.unity3d, 41.2 MB; no scene path
```

The library is the folder the loader's `course-library.txt` pointer names beside the plugin dll — the same
one line `Runtime/ContentRoots.cs`, `CourseEditor/server.js` and `Install-CourseModPackage.ps1` read — so the
window lists the courses and maps the game and the web editor list, and the plugin folder is not mistaken for
the library. A bundle a course names is that course's map, and a bundle in a `dependencies` folder belongs to
the map that asks for it rather than being listed as a map. A bundle no course names is shown on its own, with
the folder's name as its name, because it is installed content a person can see; it becomes playable when a
course names its `.unity` scene, which the Import page writes.

**Import tab** — the source choice at the top, then numbered steps, always in the same order.
```
Import        ( ) GlideLine course file      ( ) BONELAB pallet
```

With a GlideLine file picked:

```
1  File       C:\Downloads\knoch-knolls.dgcourse.json   [Browse…]   (drop a .json or a course .zip here)

2  What it is   Knoch Knolls — 18 holes, tee pads white/blue/red, pins A/B, 6 layouts (White A is the
                default), 160 trees, 3 water outlines, site photo present

3  Course      Base course [Minoka Springs ▾]   Name [Knoch Knolls____]   Id [knoch-knolls____]
               How it plays  ( ) Build the GlideLine map   ( ) Play on a game course

4  Holes       Holes [9 ▾]  [Front 9] [Back 9] [All 18] [Reset to 1-to-1]  [Export CSV] [Import CSV]
   Layouts    White A ▸  Red A  Red B      [Add layout]  [Make layouts from the document]
   #       hole #        Tee pad     Pin    Par
   1       1 · 486 ft    White ▾     A ▾    3 ▾
   2       2 · 397 ft    White ▾     A ▾    3 ▾
   ...

5  Card        [top-down preview of the holes you picked]

6  Install     [Import]   — or —   [Update this course…]   when the same course is already installed
```

Step 4 is shown filled in and expanded, not hidden behind a summary — the values come from the document, and
most people change nothing. Layouts sit on the main path beside the hole table, because a course with tee
colours and pins is the thing a GlideLine person expects to set. A `.zip` picked in step 1 skips steps 3-5 and
goes straight to Install, since a finished map file already carries its own course JSON and layouts.

Step 4 describes **the document being imported**. The variants of a course that is already installed are edited
on their own **Layouts** tab instead — pick the course, pick the variant, change that variant's holes, and
save; the Import page says so on its own step. Keeping the two apart means a layout edit never looks like an
import, and a course can be retuned without a Studio document.

The **hole #** column is the hole the game hole gets its tee, basket and distance from, numbered the way the
game numbers holes; Studio's labels like `6a` never appear. Par
starts at what the document says, or at GlideLine's own rule for that tee and distance where the document
gives none, and any row can be changed. When Unity or the Studio checkout is missing, **Build the GlideLine
map** is disabled and the **What you need** box opens under the choices, with the links that click and the
hand-off command in the log pane.

**The same page, with a BONELAB pallet picked** — three steps, then Install.

```
1  Pallet      C:\Downloads\teenytiny-isle.zip   (or a folder)   [Browse…]

2  What it is   Scene TeenyTinyIsle ▾   Bundle matched: .../Level/teenytinyisle.bundle
               Dependencies: monoscripts.bundle, unitybuiltinshaders.bundle

3  Course      Name [Teeny Tiny Isle____]   Id [teeny-tiny-isle____]   Base course [Canon Park ▾]   Holes [9 ▾]

4  Install     [Install]   [Open Course Studio (web)]

   A BONELAB pallet carries the scene only. Holes, tees, baskets, par and out-of-bounds come from the base
   course, so finish the course in Course Studio — the button above opens it.
```

There is no holes or layouts step for a pallet, because there is nothing in a pallet to read: the hole table
would be invented, so it is not offered. If a scene matches more than one bundle, step 2's exact-bundle
dropdown opens instead of guessing, and a pallet with no disc golf scene says so rather than listing empty
scenes.

**Log pane** — one pane, both tabs, appended as the child process writes, auto-scrolled, with the stage lines
the scripts already print (`[3/6] assets ok …`). Long runs keep the pane and disable the page's buttons; Cancel
kills the process and says what was already written. Errors repeat the script's own words, not a paraphrase.

**Small rules** — one primary button per page, bold, and Enter triggers it; secondary buttons quiet; tooltips
on each dropdown explaining the choice in one line; a run never touches a file the header did not name; every
write refuses while the game is running, and the header's `Game:` line is where that answer comes from.

## Reading state (`LibraryState.cs`)

Nothing is cached in settings; everything shown is read from files, so a setting cannot go stale against
what is really installed — the rule `PanelSettings.cs` in the TechDisc panel follows. Two settings live in
`settings.json` beside the exe, the same shape the TechDisc panel uses:

- **Units** — `feet` or `meters`, **feet is the default** — every distance the window shows, in the hole
  dropdown, the Courses list and the card preview caption. It is display only: the course JSON stores metres
  (`holes[].lengthMeters`), layout files store metres, and the converters work in metres, so changing units
  never rewrites a course. Feet are shown as whole feet (`486 ft`), metres with one decimal (`148.1 m`).
  GlideLine's own par rule is a feet rule (250 / 375 / 500 ft in `ConvertGlideLineCourse.ps1`), so the default
  unit matches the way par is decided. Log lines from the `Tools/` scripts are printed as the script wrote
  them; only distances the window formats itself follow the setting.
- **Folder** — the content root the person chose, when nothing was found.

- **Plugin folder** — `loader-root.txt` beside the app/package, then `doorstop_config.ini`
  (`asssemblerPath`/`pluginsDirectory`) for an external host such as TechDiscMod, then the game folder's
  own `BepInEx/plugins/CustomCourseLoader`. The same three steps `installer/CourseStudioEditor.cmd` and
  `Tools/Resolve-LoaderRoot.ps1` already take.
- **Content root** — `course-library.txt` beside the dll: one absolute line, else the plugin folder. The
  app implements this rule itself (a ~15-line reader) because `Runtime/ContentRoots.cs` is a plugin file
  that pulls in BepInEx; it states that it mirrors it, and the self test asserts both agree on the same
  fixture.
- **Installed courses** — enumerate `Courses/*.json`, validate each with the **loader's own**
  `Domain/CourseDefinition.cs` compiled into the exe (it is pure `System.Text.Json`, no Unity — the same
  trick TechDiscModGui uses for `TechDiscTokenStore.cs`). That means "what the game would reject" is
  exactly what the app reports, in the loader's own words. Join each course to its `mapScene` bundle
  (UnityFS magic header + size, not contents), its card PNG, its hole and layout counts, and its
  tee/basket positions authored or missing — the same health questions `CourseEditor/map-catalog.js`
  asks, and the same answer wording: *ready*, *needs setup*, *missing files*.
- **Import ledger** — `<library>/import-ledger.json`, owned by the app. One record per install: course id,
  kind (`glideline-map-file`, `glideline-port`, `glideline-built`, `bonelab-pallet`, `zip`, `sample`), the
  source document's name and Studio version, the package's manifest version and `assetPermissionReference`,
  the pallet's mod page if one was recorded, the date, and the backup folder an update made. This is how
  **Re-import from JSON** knows which document a course came from, how **Update** knows what version is
  installed, and how attribution survives. It is app metadata, **not** a course JSON schema change, so
  `docs/COURSE_FORMAT.md` and the loader stay untouched.
- **Base-course catalog** — the base-course dropdown needs the game's original courses and their per-hole
  lengths (`ConvertGlideLineCourse.ps1` scores base holes by distance). That data is
  `CourseEditor/catalog.js`, written by the loader only after the game has run once, and the manager reads
  **that file and nothing else** — the game's own export is the authority, and there is no committed copy of
  it in the repo. So the manager carries the same requirement the setup already states: **open Disc Golf
  Masters once, choose a course in the selector**, and the catalog appears. Until then the dropdown is
  disabled and says exactly that — `Course catalog not written yet — open Disc Golf Masters and pick a course
  in the selector` — rather than offering a list it cannot fill or a guess it invented. Nothing new is
  committed, so `.gitignore` and the release audit gain no catalog rule.

## Tab: Courses

A list, one row per course: name, holes, layouts, and one badge — **GLIDELINE** or **BONELAB**. Those are
the only two kinds of course this app knows, because they are the only two things it can import. A course
that came from neither — an original-course layout authored in Course Studio, the sample `Courses/SampleMeadowNine.json`
the installer ships — carries **no badge**; it is still listed, validated and removable, it just has no
import actions. The badge comes from the ledger record, and from the map-file manifest's
`sourceStudioDocument` when a course arrived as a ZIP someone else built.

Each row also has a status line — `plays fine`, `needs setup: 3 holes have no tee/basket`,
`missing: Maps/…/scene.bundle`, `schemaVersion 3 — the loader rejects this` — and these buttons:

- **Validate** — runs `Tools/ValidateCoursePackage.ps1` and shows its errors and warnings in the log pane.
  The app shows the loader's answer, not its own opinion.
- **Remove** — deletes the course JSON, its card, and its map folder, following `map-catalog.js`'s
  deletion rules (only files inside the content root, no reparse points, images still referenced by
  another course are kept, empty map folders pruned). Confirmation names the course and the files.
  Refuses while the game is running.
- **Open folder** — Explorer at the course's files.
- **Export as map file (ZIP)** — `Tools/New-CourseModPackage.ps1`. A small dialog asks for author and the
  **redistribution permission reference**; for a course with an imported map the reference is required,
  because the package installer refuses an imported-map package without one (`assetPermissionReference`),
  and that reference is an author's record, not a legal determination by this repo. Multi-layout courses
  travel as one ZIP (`mapFileFormat 1`) with the document's name in `sourceStudioDocument`.
  **Not offered for BONELAB courses**: their bundle is someone else's packed pallet content, so the button
  is disabled on those rows with the reason on the line, and the mod page stays in the ledger.
- **Open Course Studio (web)** — header button. Runs the installed plugin's
  `CourseEditor/Launch-Course-Editor.ps1` (portable Node beside the plugin, else system Node; reserves an
  ephemeral loopback port; opens the browser). The app itself never serves anything.

## Import: the GlideLine steps

The whole point of the app for GlideLine people, and the section that must be simplest.

**Step 1 — File.** Browse, or drop the `.dgcourse.json` onto the page. Drop a `.zip` and the page treats it as
a map file instead, so the two GlideLine inputs are one source choice and clearly labelled.

**Step 2 — What it is.** Read the document and say what is in it before anything is written: course name, hole
count, tee levels present (`white`, `blue`, `red`, …), pin labels present (`A`, `B`), layouts the document
carries and which is active, canvas size and grid spacing, tree count, structures, water outlines, whether
an embedded site photo exists. If the file is not a Studio document, say so and point at the tab's ZIP
button.

**Step 3 — Course.** A dropdown of base courses from the catalog, a name and an id, with a line explaining what a
base course is: the runtime layout and ground the holes are placed over. This is the question a new person
cannot answer, so it is asked plainly, with a default (the catalog's first course, recorded per import). When
`catalog.js` has not been written yet, the dropdown is disabled with the one-line instruction, and the ZIP
import stays available — a map file names its own base course.

**Step 3, continued — How it plays.** Two choices, one line each, with **Build the GlideLine map** preselected
when its tools are present — someone picking a `.dgcourse` usually wants Studio's map:

- **Build the GlideLine map** — the full chain (`Tools/ImportStudioCourse.ps1`): Studio assets, the headless
  tree export, the Unity scene build, the course JSON, both validators.
- **Play on a game course** — holes laid onto the chosen base course's ground, no extra tools. The
  `ConvertGlideLineCourse.ps1` → `ConvertCourseLayoutJson.ps1` path. Says what is not carried: Studio's ground
  shape, trees, structures, paths, mandos; elevation only affects par.

**Step 3, continued — when the tools for the map build are not there.** The build choice stays visible but
disabled, and a **What you need** panel appears, with links that click:

| Missing | What the panel says | Link |
| --- | --- | --- |
| Unity editor | "Unity **6000.3.27f1**, installed through Unity Hub, is what the scene builder runs under." | <https://unity.com/download> · <https://unity.com/releases/editor/archive> |
| Node.js | "Node 20+ runs the generators." | <https://nodejs.org/en/download> |
| GlideLine checkout | "A checkout of the Studio repo, with `npm install` run in it — its own tree code grows the course's trees." | <https://github.com/Sulphuric6297/GlideLine> |
| Tree export harness | "`npm install` plus Playwright in that checkout." | the repo's install page |
| Studio itself | "Export your course from GlideLine Studio first — File → Export, save the `.dgcourse.json`." | <https://demo.glidelinestudio.com> |

The log pane also prints the exact hand-off command, the way `Tools/Setup-CourseStudioCreator.ps1` does, so a
person with the tools on another machine can carry the file over. Nothing downloads anything; links are links.
The layout-only port and the ZIP import stay available either way.

**Step 4 — Holes and layouts.** Today a document's holes become the course's holes in the document's order, and a
layout only changes the tee colour and pin. The hole table is the new part: you set how many holes the course
has, then for each one which hole it comes from, which tee pad colour on that hole, and which pin letter.
Everything the table says is a **hole number as the game numbers it** — Studio's own labels (`6a`, `6b`) never
appear. The holes a document carries are numbered in the order the game plays them, the same renumbering
`gen-course-json.cjs` and both validators already use, so one number means one thing across the window, the
course JSON and the selector.

```
Holes: 9

#    hole #        Tee pad   Pin   Par
1    1  · 486 ft   White     A     3
2    2  · 397 ft   White     A     3
...
9    9  · 578 ft   White     B     4
```

Each row is four dropdowns: **which hole it comes from**, **tee pad colour on it**, **pin letter on it**,
and **par**. The **hole #** dropdown names holes by the number the game gives them and shows that hole's
distance in the unit the header has selected, so a person can see what they are picking. Par defaults to what
the document says, and where the document gives no
par it is the value the converter computes for that tee and distance — `ConvertGlideLineCourse.ps1` already
applies GlideLine's own PDGA rule, so climb and doglegs carry par — and the person can change any row. Par is
1 to 8, which is what the loader and `ValidateCoursePackage.ps1` accept. Buttons above the table: **Front 9**,
**Back 9**, **All 18**, **Reset to 1-to-1**. Layouts: add a layout with a name, and each layout keeps its own
table; **Make layouts from the document** fills one layout per tee colour × pin letter the document actually
carries, so a three-colour course becomes six layouts without anyone typing them. The table writes only
differences, and trimming the hole count drops rows past the new last hole — the same rules the web editor's
Hole & tee table already follows (`CourseEditor/app-layouts.js`).

The layout file keeps the document's own hole reference inside (`source`), so the converters can find the tee,
basket, height and dogleg behind the number; the window never shows that field.

The colours map to the game's variant names (`Default`, `Blue`, `Red`, `Yellow`, `Black`) the loader
accepts. A document tee level the game has no pad for — `green`, `purple` — is **named in the row and asked
for**: the table shows the document's own level and makes the person choose the pad that hole plays, rather
than guessing a nearest colour. A course caps at 18 holes, which is the game's limit, and the table says so
rather than truncating silently.

**Step 4, continued — CSV.** The CSV is the repo's hole-plan format, not this window's: the web editor's Hole
& tee table, the manager, and `Tools/CourseLayouts.cjs` all read and write the same file. One header line,
then one row per hole:

```
pos,hole,pad,pin,par
1,1,blue,A,3
2,2,blue,A,4
8,12,red,B,3
```

- **`pos`** is the position in the round, **`hole`** the hole it comes from; a blank or equal value means
  1-to-1.
- **`pad`** is the tee pad the hole plays, in the game's variant names — `default`, `blue`, `red`, `yellow`,
  `black` — with `white` read as `default` and `gold` as `yellow` so older files still load. The document's
  own level (`green`, `purple`) stays inside the layout file, which is what knows the document.
- **`pin`** is `A`–`E`; **`par`** is 1–8, and a blank par means "leave it to the document or base course".
- Blank lines and `#` comment lines are ignored, a row may be partial (`pos,pad` is valid), and a row that
cannot be used is reported rather than guessed.
- A file for several layouts carries a leading `layout` column:
  `layout,pos,hole,pad,pin,par`. The web editor's older three-column `hole,tee,pin` form still reads, filling
  `pos` and `hole` with the same number and leaving par and pad-source to the document.

`Tools/CourseLayouts.cjs` gains `csv-out` and `csv-in`, so the JSON layout file is the machine record and this
CSV is its human-editable face — the same data, two shapes, and a person can move a course's hole plan between
the editor, the manager and the command line without translating anything.

**Step 5 — Card.** The selector card is drawn from the document: `Tools/RenderGlideLineTopDown.cjs` renders
the plan top-down — terrain shading, ground colours, trees, and every played hole's tee and basket in the
layout's colours — and the manager writes it as `<id>-card.png`, converting the renderer's BMP with
`System.Drawing` beside the exe; Node gains no PNG writer. The preview is the first thing a person sees in the selector; once a
round loads, the loader captures its own wider card over it (`Runtime/CourseSceneCardCapture.cs`), so a
hand-made card can still replace it.

**Step 6 — Install.** One button. Runs the chosen path with the stage progress the script already prints
(`[3/6] assets ok …`), validates with `ValidateCoursePackage.ps1`, installs into the library, writes the
ledger record, refreshes the Courses tab. The result line names what was written and what the game will
now show.

**Step 6, continued — Update and re-import.** When the picked document's course is already installed (by id, or by the
ledger's record for that document), the button reads **Update** and asks one question, always backing up
first to `<library>/backups/<course>-<date>-pre-update/`:

- **Keep your current layouts** — exports the installed course's layout file from the document the course
  was built from (`CourseLayouts.cjs export --document <old> --course <installed>`), applies it to the new
  document, then reports which holes fall back because the new document cannot supply that selection.
  Positions still come from the new document, so moved tees and new items flow in and the setup survives —
  the workflow `docs/COURSE_LAYOUT_WORKFLOW.md` describes, driven from the window instead of four commands.
- **Use the document's layouts** — the document's own layouts, and the person's table is discarded.

Either way the install refuses to overwrite without that explicit confirmation, and a failed validation
restores the JSON and card files it replaced. The dialog also offers **Keep the same id** versus a new id,
so an update can be tried without touching the installed course.

## Import: the BONELAB steps

Kept small, and honest about what it can do.

Pick a pallet source: a `.zip` or a folder. The tab reads `catalog_*.json` and `*.pallet.json`, lists the
scenes the catalog names in a dropdown, and shows the scene bundle it matched and the dependency bundles
(`monoscripts`, `unitybuiltinshaders`). If a scene matches more than one bundle, the dropdown of exact
bundle paths opens rather than guessing. Then: course name, id, base course, hole count. **Install** runs
`Tools/ConvertBonelabPallet.ps1` into the library. One line says what a pallet gives and does not give:
the scene's geometry, and **no tee, basket, par, OB or distance data** — the holes come from the base
course, and the layout is finished in Course Studio or by hand. Links to the Marrow SDK docs
([Build a pallet](https://github.com/StressLevelZero/MarrowSDK/blob/main/Docs/BuildPallet.md),
[Levels](https://github.com/StressLevelZero/MarrowSDK/blob/main/Docs/Levels.md)) and a note that a pallet
is someone else's work: the mod page URL is recorded in the ledger, and redistributing its bundle needs the
author's permission — which is why the Courses tab does not offer a ZIP export for these courses.

A **Open Course Studio (web)** button sits on this tab, not only in the header, because a pallet import
is exactly the case where the work is unfinished: the scene arrives and the holes do not. The button runs
the same installed launcher the header button uses, and the tab's note says what to do once the browser is
open — set the tees, baskets, par and OB for the holes the pallet never carried.

No second BONELAB path: no pallet re-import, no scene editing. Update, remove and validate come from the
Courses tab, which is format-neutral; export is not, because a pallet bundle is not ours to package.

## Rules this app must keep (from `AGENTS.md`)

- Writes only inside the plugin data folder, the course library, the library's `backups/`, and its own
  staging directories; cleans only its own staging.
- Refuses while `Disc Golf Masters` is running — the package installer already does this; the app checks
  before starting anything and says why.
- Refuses reparse-point/linked roots and paths that escape the chosen folder, exactly as the installer and
  pallet converter already do.
- Refuses overwrites without an explicit confirm; preserves and restores JSON/card files when validation
  fails.
- Never touches the game's own files, BepInEx core, `doorstop_config.ini`, `Courses/` or `CourseEditor/`
  content it did not write, `catalog.js`, or `assets/maps` previews.
- **No autostart support anywhere.** `autostart.txt` stays a contributor tool that launches the game onto an
  installed course; the manager neither reads it, writes it, nor offers a button for it.
- Never packages a person's maps, previews, logs, pallet contents, or game assets — the release audit's
  asset-boundary rule applies to the app's own files too.
- A problem in an imported course is fixed in the import tool, not in the installed course JSON.
- No direct Unity/IL2CPP calls; the app never loads a bundle, only reads its header.

## The converter work the window needs

The **hole mapping** is the one real change behind the window. Today the document's hole order *is* the
course's hole order, and a layout only overrides tee/pin per hole; "hole 3 plays document hole 7" does not
exist anywhere in the code.

1. **`Tools/CourseLayouts.cjs` schemaVersion 2.** The layout file gains the mapping, so the one file already
   used for re-imports also records which hole each game hole comes from:
   `holes: { "1": { "source": 7, "tee": "white", "pin": "B", "par": 4 } }`, where `source` is the document
   hole and `par` is an optional override. Layout-wide `tee`/`pin` stay as the uniform selection.
   `export --course` recovers `source` too, by
   matching the installed course's tee and basket positions back onto the document's tee and basket items
   and reading the hole they belong to — the same matching it already does for tee colour and pin. Version 1
   files keep reading, with `source` defaulting to the in-game hole number.
2. **`Tools/UnitySceneBuild/gen-course-json.cjs`, reading the v2 file through its existing
   `--layout-file`.** Build `holes[]` from the rows: each hole's tee, basket, height, dogleg length, par and
   OB come from its source document hole, and layouts come from the rows. A row naming a document hole the
   document cannot pair at that tee/pin fails loudly. With no `source` anywhere, behaviour is exactly today's,
   so Thunder Hollow and Dellwood are unaffected.
3. **`Tools/ConvertGlideLineCourse.ps1` gains `-LayoutFile`** for the layout-only path, re-expressing each
   played hole in its own tee frame, and scoring base holes against the rows rather than document order.
4. **`Tools/ImportStudioCourse.ps1` passes that file to `gen-unity-data.cjs` as well**, because `holes.json`
   drives the builder's fairway grass and tee furniture — the built scene should carry furniture for the
   holes actually played, not for the document's full list.
5. **`Tools/VerifyGlideLineHoles.cjs`** validates the played hole set and order against the document;
   `VerifyWorldMapping` stays as the chirality check. Both keep failing when a tee or basket does not match
   its source hole.
6. **`Tools/RenderGlideLineTopDown.cjs` keeps writing BMP**, and the manager converts it to PNG with
   `System.Drawing` when it writes `<id>-card.png`. Node gains no PNG writer.
7. **The CSV format becomes the repo's hole-plan format.** `CourseEditor/app-layouts.js` exports and reads
   `pos,hole,pad,pin,par` instead of today's `hole,tee,pin`, `Tools/CourseLayouts.cjs` gains `csv-out` and
   `csv-in`, and `Tools/TestCourseLayoutTable.cjs` covers the new columns, the legacy read, the layout column,
   blank par and partial rows. Both tools write the same file from then on.
8. **Docs**: `COURSE_LAYOUT_WORKFLOW.md` (the mapping, the CSV format, and that the window drives it),
   `GLIDELINE_IMPORT_PROCESS.md` (stages 1b/2/3 take the v2 layout file), `PORTING_GUIDE.md`,
   `Tools/README.md`, `PLAYER_GUIDE.md` (the window is now the player's entry point), `ARCHITECTURE.md` (a
   row for it), `MOD_LOADER.md` and `patches/README.md` (the control panel change), `RELEASE_CHECKLIST.md`,
   `CHANGELOG.md`.

The web editor keeps its Hole & tee table as it is — the columns, the dropdowns, the write-only-differences
rule — but its CSV becomes the same file the manager writes. Editing a hole plan in the browser and exporting
it from the manager produce one format, and a file written by either reads in both.

## Packaging

Decision taken: the app travels **in the main release archive** and is installed by `Setup-CourseStudio.ps1`
alongside the plugin and the editor, and it **replaces the desktop shortcut**. The web editor stays
installed and untouched; opening it becomes a button inside the app and on both import tabs.

- `Tools/CourseStudioManager/CourseStudioManager.csproj` — `net8.0-windows`, `UseWindowsForms`, WinExe,
  code-laid-out; compiles `Domain/CourseDefinition.cs` in; built by a new `Tools/build-manager.ps1` using the
  project-local CLI (`.tools\dotnet\dotnet.exe`) per `docs/AI_PROJECT_GUIDE.md`. Name: **Course Studio
  Manager**, `CourseStudioManager.exe`.
- Archive: exe + its runtime dll at the archive root beside `Setup-CourseStudio.cmd`, plus
  `Source/CustomCourseLoader/Tools/CourseStudioManager/*` for the sources the recursive `Tools` copy already
  collects. **Gotcha:** the archive audit forbids `.manifest` files, so the app's `app.manifest` must stay
  out of the package (embedded into the exe, excluded from the copy) — the same exclusion style as
  `Tools/AimClampPolicyChecks` today.
- Installer payload (`Tools/build-installer.ps1`, `installer/course-studio.iss`): the exe and dll, the
  scripts the app runs — `Tools/Install-CourseModPackage.ps1`, `Tools/New-CourseModPackage.ps1`,
  `Tools/ConvertBonelabPallet.ps1`, `ConvertGlideLineCourse.ps1`, `ConvertCourseLayoutJson.ps1`,
  `ValidateCoursePackage.ps1`, `CourseLayouts.cjs`, `Modules/CoursePackage.psm1`, `FileHashShim.ps1`,
  `Resolve-LoaderRoot.ps1` — listed explicitly, not collected wholesale. The creator chain files (Unity
  builder, tree export harness, Studio asset vendoring) stay out of the player payload until a creator
  artifact exists; the app tells the person those live in the source tree.
- Shortcut: **Course Studio.lnk** pointing at `CourseStudioManager.exe`, replacing today's **Disc Golf
  Course Studio.lnk**. `CourseStudioEditor.cmd` stays (the app's web buttons run it, and the loader registry
  still names a mod's control panel), and the loader's registry `controlPanel` for Course Studio points at
  `CourseStudioManager.exe` so the mod manager opens this window.
- `.gitignore`: add the built manager exe under `installer/`; `**/bin/` and `**/obj/` already cover the
  project. Run `Tools/TestGitIgnore.ps1`.
- `Tools/TestReleasePackage.ps1`: the required-file list gains the exe/dll and the app's docs; the
  third-party notices need no new entry (WinForms comes from the .NET runtime the loader already needs),
  but the notice text should say the manager is part of the package.

## Checks

Reported separately, as the repo requires — compiled, package-validated, tested in game.

- **Self test** (`SelfTest.cs`, no game, no network, temp folders only): plugin/library resolution incl. the
  no-pointer fallback; ledger read/write; catalog overlay; document probe on a synthetic fixture; the hole
  table's parse, auto-layout fill, CSV round trip, cap at 18, unknown source hole, unknown tee colour/pin,
  feet/meters formatting round trip, the catalog-absent message, ZIP
  manifest rules and ID collision; id/name validation; backup naming; the dependency-panel text; overwrite
  refusal.
- **CLI modes** (`--status`, `--selftest`, `--install-zip <path>`, `--import-doc <path>`, `--help`) so a
  script or a person at a prompt gets the same answers as the window.
- **Existing suites** to keep passing, and extend: `Tools/TestCourseConverters.ps1` (the hole mapping on both
  coordinate spaces), `Tools/TestCoursePackageValidation.ps1`, `Tools/TestCoursePackageImport.cjs`,
  `Tools/TestCourseLayoutTable.cjs`, `Tools/TestGlideLineCourseJson.cjs`,
  `Tools/TestCourseStudioInstaller.ps1` (new shortcut, new payload files, update preservation),
  `Tools/TestBuildInstall.ps1 -ReferenceGameRoot <game root>`, `Tools/TestLoaderIntegration.ps1`
  (control panel is `CourseStudioManager.exe`), `Tools/TestGitIgnore.ps1`, `Tools/TestReleasePackage.ps1` or
  `New-ReleasePackage.ps1 -Draft`. `node --check` for new `.cjs`, PowerShell parse before packaging. `Tools/TestCourseLayoutTable.cjs` moves to
the universal CSV columns, and `Tools/TestCoursePackageImport.cjs` and `Tools/TestMapCatalog.cjs` stay green
unchanged.
- **In-game acceptance**, one consolidated pass after the manager settles, with a person at the keyboard
  (keyboard throw automation is blocked): install a map-file ZIP; install a layout-only port; import a
  document with a 9-hole table and two layouts; update a course and check the layouts survived; remove a
  course; open the web editor from the button. Close the game as soon as the data is collected — the
  standing rule in `PITHAGORAS_TASKS.md`.

## Phases

1. **Spike.** Compile `Domain/CourseDefinition.cs` into a stub exe; resolve plugin folder + library +
   installed courses; install one ZIP through the extracted package script into a disposable fake library.
   Confirms the front end works before any UI exists.
2. **Skeleton.** `Program.cs` (CLI modes), `MainForm.cs` (tabs, header, log pane, cancel), `LibraryState.cs`,
   settings ini. Window shows real state with no writes. It is installed with Course Studio, so there is no
   "the manager is missing" state to handle — only a plugin folder or library pointer that moved.
3. **Courses tab.** Validate, Remove, Open folder, Export ZIP, Open web editor. Ledger written on install.
4. **ZIP import.** Both entry points (the Import page and the Courses tab), staging rules, provenance from the
   manifest, collision and overwrite refusal.
5. **The hole mapping** (the converter change, before the window binds to it): `CourseLayouts.cjs` v2,
   `gen-course-json.cjs` reading it, `ConvertGlideLineCourse.ps1 -LayoutFile`, the data stage and both
   validators, tests, docs.
6. **Import page, GlideLine source.** Steps 1-6: probe, course group, hole table + layouts + CSV, the two play
   modes, the dependency panel with links, the top-down card preview, install progress, Update/re-import dialog
   with backup.
7. **Import page, BONELAB source.** Steps 1-4: pallet read, scene dropdown, bundle and dependency match,
   identity, install, and its own **Open Course Studio (web)** button.
8. **Packaging.** Build script, payload list, shortcut, loader control panel, `.gitignore`, release audit.
9. **Docs and acceptance.** Player guide, architecture row, release checklist, one consolidated in-game pass.

## Decisions taken in this plan

- **Two tabs: Courses and Import.** The library is the destination and comes first; Import is one page with a
  source choice, because there are two kinds of course and one workflow, not two workflows.
- **Numbered steps** inside Import — 1 File, 2 What it is, 3 Course, 4 Holes and layouts, 5 Card, 6 Install —
  so the page reads as a procedure, and a person can see which step they are on.
- **Front end over `Tools/` scripts**, never a re-implementation: one behaviour per action.
- **The hole mapping is import metadata**, not a loader schema change — `docs/COURSE_FORMAT.md`, the loader
  and the package format stay as they are. A remapped hole set is expressed as the generated `holes[]` list;
  per-layout tee/pin/positions use the override fields the loader already supports.
- **Ledger beside the courses**, not fields inside course JSON, so provenance, update history and
  attribution are app-owned and reversible.
- **Committed catalog dropped**: the base-course list comes from the game's own `catalog.js`, so the manager
  needs one game launch, exactly as today's setup already asks. No generated game metadata is committed.
- **Update asks each time**, backup always first, overwrite only through that confirmation.
- **Dependencies stay visible**, disabled with links and the hand-off command, rather than hidden — a
  person should learn what to install, not find the button missing.
- **ZIP install runs the package's own installer**, so a ZIP made by any Course Studio version is installed
  by that ZIP's rules.

## Decisions the person settled

- **Name**: *Course Studio Manager*, `CourseStudioManager.exe`, shortcut **Course Studio.lnk**, installed
  with Course Studio so it is never a missing thing.
- **Layout file extended, not replaced**: `CourseLayouts.cjs` goes to schemaVersion 2 and carries the hole
  mapping alongside the re-import record; v1 files still read.
- **Unmapped tee pads**: a document level with no game equivalent (`green`, `purple`) is named in the row and
  the person picks the pad; never auto-mapped to a nearest colour.
- **Per-layout hole mapping allowed**: Blue can play the document's holes 1-9 while Red plays 10-18, through
  the loader's existing per-layout position/par/length overrides.
- **GlideLine default mode**: build the Studio map when its tools are present.
- **No ZIP export for BONELAB** courses.
- **Card image**: the top-down preview rendered from the document, converted from the renderer's BMP to PNG
  inside the manager with `System.Drawing`. Node gains no PNG writer.
- **No autostart**: the manager never reads, writes or offers `autostart.txt`.
- **One CSV format for the whole repo** — `pos,hole,pad,pin,par` (with an optional leading `layout` column),
  read and written by the manager, the web editor's Hole & tee table and `CourseLayouts.cjs`. The web editor's
  CSV changes with it; older three-column files still read everywhere.
- **Units**: feet by default, with a header setting for feet or metres. Files stay metres; the setting is
  display only.
- **The hole table is shown expanded and filled in**, not hidden behind a summary; values come from the
  document and most people change nothing.
- **Layouts stay on the main path** beside the hole table; only the Unity build detail and the hand-off
  command are tucked into step 3.
- **Courses that came from neither importer are listed with no badge** — Validate, Open folder and Remove, no
  import actions. The shipped sample and a layout authored in Course Studio are real courses, not a category.
- **Web UI button on both import tabs**, since BONELAB imports land with unfinished holes and GlideLine
  people finish layouts there.

## Defaults still needing the person's call

1. **Backups**: `<library>/backups/<course>-<date>-pre-<reason>/`, newest first in the app. Default: keep
   five, prune only when the person asks.
2. **BONELAB update flow.** Default: re-run the pallet conversion with the same id under the same
   confirm-and-backup rule; no separate path.
3. **Creator artifact.** The full-map chain's heavy dependencies stay out of the player archive; whether a
   separate creator installer is built now or later is open, and the manager's hand-off text works either way.

## Risks

- **The hole mapping touches the generator, the data stage and the validators at once.** Letting a row name
  a different document hole changes `gen-course-json.cjs`, `gen-unity-data.cjs` and both validators together.
  Thunder Hollow and Dellwood must rebuild unchanged with a v1 layout file, and both validators must keep
  passing; that is the regression gate for Phase 5. If a per-layout remapping proves flaky in game, the
  fallback is remapping at the course level only.
- **Naming.** The window says **hole table** for what it shows and **layout file** for what is on disk, so
  one name does not mean two things; hole numbers are always the game's, and the document's own reference
  stays inside the file.
- **Re-import recovery depends on position matching.** If a course was edited by hand, matching tee/basket
  positions back onto document items can land on the wrong hole; the `check` output already names every
  fallback, and the app must show it rather than trust it.
- **The app is now the player's first entry**, so its dependency and library messages carry the whole
  first-run experience. It also carries today's launch requirement: `catalog.js`, the base-course list, only
  exists after the game has been opened and a course picked, so a fresh install cannot import a GlideLine
  layout-only port until that happens — the dropdown has to say so plainly rather than sit empty.
- **Shipping an exe in the archive** means the release audit grows, and the `.manifest` and
  `.gitignore` rules need care before packaging.
- **Game-running refusal** is the app's most common friction: the person will want to install while the
  game is open, and the app must say *close the game* instead of half-writing files.
