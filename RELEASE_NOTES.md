# Course Studio for Disc Golf Masters — V0.5.124

Download **`DiscGolfMasters-CourseStudio-Setup-0.5.124.exe`**, run it, and the
Course Studio window, the mod loader and the Course Editor land in your game.
Then download any of the three course zips and install them from the window —
that is the whole setup.

## What's in this release

This release is the first one shipped as a setup program plus ready-made
course zips, instead of a build you have to assemble yourself.

* **Three courses, ready to install.** Knoch Knolls Park, The Canyons at
  Dellwood and Thunder Hollow each ship as a single zip. Open the Course
  Studio window, choose **Install map file…**, pick the zip, and the course
  lands in your library with its map, card image and GlideLine source
  document. Re-installing a course you already have asks you to replace it
  and keeps a backup of what it replaces.
* **Play from the same window.** A **Play via Steam** button in the header
  launches Disc Golf Masters through Steam, so after installing a zip you can
  start the game without hunting for the launcher.
* **Source documents travel with the course.** Every zip carries the
  `.dgcourse.json` document that built it, installed into the library's
  `Maps` folder beside the card and the bundle — so a course installed from
  a zip can be edited and rebuilt later without the original checkout.
* **The library has two plain folders.** Generated course files live in
  `Data`, and everything else — cards, source documents, bundles — lives in
  `Maps`. Existing libraries are migrated into this layout automatically
  when you install the new setup.

## A caveat about the physics

When a disc hits the ground on an imported course, the physics of that
contact are **not yet correct** — rolls, bounces and ground friction do not
behave the way they should. Improving the ground-contact physics is a work
in progress, and this release does not fix it. The courses play and score,
but a disc's behaviour on the ground is an approximation until that work
lands.

## Installing and uninstalling

* **Close the game before installing.** The setup and the zip installer both
  refuse to run while Disc Golf Masters is open, so nothing is overwritten
  under a running game.
* **Your courses are never touched by an update.** Installing the setup
  keeps existing courses, maps, cards and personal bests; only the plugin
  and editor files update. Uninstalling removes only what the setup added.
* **Each zip carries its own installer.** A zip installs through the
  installer inside the archive, so you do not need any other tool to use it.

The files in `dist/` are the setup program and the three course zips, each
with a `.sha256` sidecar beside it.
