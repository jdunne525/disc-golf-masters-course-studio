# Updating a map that already has Course Studio layout configuration

A GlideLine Studio document can change between versions the way a course is configured: new tee
pads, moved baskets, edited layouts. Re-importing the newer document must not throw the course's
layout setup away. This is the workflow that keeps it, and the layout file that makes it possible.

## The layout file

`Tools/CourseLayouts.cjs` reads and writes a small, hand-editable JSON file that records which
Studio tee and which pin each in-game hole plays:

```json
{
  "schemaVersion": 1,
  "courseId": "dellwood-disc-golf-disc-golf-course",
  "defaultLayout": "white-a",
  "layouts": [
    { "id": "layout-tee-white", "name": "White A", "tee": "white", "pin": "A" },
    { "id": "layout-tee-red", "name": "Red A", "tee": "red", "pin": "A",
      "holes": { "8": { "tee": "white", "pin": "B" } } }
  ]
}
```

- `tee` and `pin` are the layout-wide selection — the document's own layout fields.
- `holes` is optional: a map from **in-game hole number** (1-based, the course's hole order) to a
  `tee` and/or `pin` override for that hole inside this layout. This is how one layout splits a
  hole differently from its own uniform selection — hole 8 playing white-to-B here while the
  layout as a whole says red-to-A.
- An ordinary layout hole whose selected tee or pin the document does not carry keeps its base
  (default layout) tee and basket. An explicit per-hole row that names a missing tee or pin is
  refused by the generator instead of being silently discarded. `check` reports both cases.
- The file never carries positions. Positions come from the document at import time, so a layout
  file stays valid when the map's geometry moves. Schema 2 can additionally carry the game's `pad`
  and `pinVariant`, a per-hole `length`, and the source/hole-count mapping; these are choices, not
  Unity positions.

`export` writes **schemaVersion 2** from then on: each hole entry also carries `source`, the Studio
hole that game hole plays, and each layout carries `holeCount`, the number of holes the plan plays.
With `--course` it writes every installed layout, including custom ids and per-hole pad/pin/length
choices. Pass the map's saved plan with `--plan <hole-plan.json>` when tee levels share a position;
a schema-1 saved plan still supplies its uniform tee/pin even though it has no `holeCount` or source
rows. That is the mapping an update needs when the newer document renumbers its holes, and it is
import metadata — the course JSON the loader reads keeps no mapping field. A version 1 file keeps its
historical hole-order and fallback rules, but it also writes the selected pad and pin. When recovery
has an explicit legacy tee/pin, it repairs an old White/A omission from that document selection; if
the selected pairing is absent, it recovers the installed course's actual fallback instead of guessing.

## The CSV face of the same plan

The same plan has a spreadsheet form, `pos,hole,pad,pin,par` (with an optional leading layout
column), which is what a person edits and what the two front ends write:

```
node Tools/CourseLayouts.cjs csv-out --document <doc> --layout-file <file> --out <csv>
node Tools/CourseLayouts.cjs csv-in  --document <doc> --csv <csv> --out <file> [--course-id <id>]
```

`CourseEditor/app-layouts.js` — the web editor's **Hole & tee table** — exports and imports that file,
and the **Course Studio Manager** window (`Tools/CourseStudioManager`) writes it as its hole-plan and
reads it back on an Update. The older `hole,tee,pin` form still reads in all three; see
[COURSE_FORMAT.md](COURSE_FORMAT.md#the-hole-plan-csv) for the columns and `Tools/Samples/hole-plan.example.csv`
for a worked example. A remapped row (`pos 2` playing Studio hole `3`) carries its `hole` column; the
web editor leaves that column blank, because its table speaks game holes only.

Commands:

```
node Tools/CourseLayouts.cjs export --document <old doc> [--course <installed json>] --out <file>
node Tools/CourseLayouts.cjs check  --document <new doc> --layout-file <file>
node Tools/CourseLayouts.cjs csv-out --document <doc> --layout-file <file> --out <csv>
node Tools/CourseLayouts.cjs csv-in  --document <doc> --csv <csv> --out <file>
```

`export` writes the document's layouts; with `--course` it also recovers per-hole overrides from an
installed course by matching the course's tee and basket positions back onto the document's tee and
basket items, which is how a course edited outside the document (Course Studio, a hand edit) keeps
its setup across a re-import. `check` reports, per layout, how many holes pair and which ones fall
back.

## The update workflow

1. **Back up the installed course.** Copy `Courses/<id>.json` and the whole
   `Maps/<id>-map/` folder into the library's `backups/` folder, dated:
   `C:\Games\DiscGolfMasters_Courses\backups\<course>-<date>-pre-<reason>\`. The re-import overwrites
   both, and the backup is the only way back.
2. **Export the layout file** from the document the installed course was built from, with the
   installed course JSON alongside it:
   `node Tools/CourseLayouts.cjs export --document "<old doc>" --course "<backup json>" --out layouts.json`
   Add `--plan "<saved hole-plan.json>"` when the map folder has one; this disambiguates duplicate
   tee positions and preserves custom layout ids and remaps. Review the recovered `pad`, `pinVariant`,
   `par` and `length` values rather than assuming the document's names are the installed choices.
   A schema-1 plan's explicit tee/pin is repaired into the correct pad/pin override; a schema-2 plan
   retains the installed course's actual choices, including genuine customizations.
3. **Re-import the newer document**, passing the layout file:
   `pwsh Tools/ImportStudioCourse.ps1 -DocumentPath "<new doc>" -BaseCourse <game course> -CourseId <id> -LayoutFile layouts.json`
   The document remains the source of geometry, trees and its own layouts; the layout file only
   pins the tee/pin selection per hole, so new tee pads and moved items flow in while the layout
   setup stays. A plan marked `installedCourse` is for a full built-map update; a layout-only port
   refuses it rather than pretending to preserve an installed map's layouts. Unsupported installed
   hole customizations, including non-empty OB zones, stop the update rather than being dropped.
4. **Check** the result against the new document:
   `node Tools/CourseLayouts.cjs check --document "<new doc>" --layout-file layouts.json`
   Every "keeps its base tee" line is a hole the new document cannot supply that layout's selection
   for — confirm each is intended, not a lost tee pad.
5. **Validate and install** as usual (`ValidateCoursePackage.ps1`, then copy the bundle and JSON
   into the library), and confirm in game that the course registers the same layouts.

The **Course Studio Manager** window drives this same workflow: the Import page runs the port or the
built map with the plan the person edited, and **Update…** on an installed course runs steps 1-4 above
itself — back up, read every installed layout back with `export --document … --course …` using the
document the ledger recorded (and its saved plan when available), then re-import — reporting every
hole the new document cannot supply. Without a ledger record, the manager also looks for the saved
plan beside the bundle named by the installed course's `mapScene`. The Import page's **Include every layout in the document**
choice is checked by default; uncheck it to install only the active layout. **Keep your current
layouts** preserves the installed course's actual variants and customizations. A schema-1 saved plan
with an explicit tee/pin is repaired from the newer document instead of retaining the old White/A
omission; a genuinely missing pairing still uses and reports the installed fallback. **Use the
document's layouts** remains the explicit choice when you intentionally want to discard installed
customizations. It runs the scripts in `Tools/`; it implements none of them.

### Repairing an old White/A course

Older generators could move a layout's geometry while omitting its pad/pin override, leaving every
hole on White/A. A schema-1 saved plan with an explicit layout tee/pin is now repaired during export:
the pad and pin variant come from that document selection, so Blue A, Red A and the B-pin layouts no
longer inherit White/A. If the selected pairing is absent from the old document, recovery keeps the
installed course's actual fallback and reports it rather than inventing a pair. Schema-2 plans retain
actual pad/pin choices, including deliberate customizations; choose **Use the document's layouts**
only when you intentionally want to replace them. Never round a document's green or purple tee level
onto a nearby game pad; name the level and choose the pad explicitly.

## How many holes a course can have

The game's holes are positional: a course carries a fixed hole list, numbered 1..N in document
order, and every layout plays that same list. Studio's pin letters (`A`, `B`, and labels like
`6a`, `6b`) are **not** hole numbers — they are basket positions within one hole, and the converter
resolves them per layout at import time. Consequences the workflow is built around:

- A course keeps its document's hole count. Dellwood's document carries 18 holes and 27 pin
  positions (nine holes have a second, B, basket); the course is 18 holes, and the B layouts play
  the nine holes that have a B basket while the other nine keep their base (A) basket.
- A hole split across layouts — "hole 8 white-to-B, hole 8 red-to-A" — needs no splitting at all:
  each layout's uniform tee/pin selection already expresses it, and where one layout needs a hole
  to differ from its own uniform selection, the layout file's `holes` override does it.
- The game does not support a different hole count per layout, and none is forced: a layout that
  "does not use" a hole keeps the base hole there. A genuinely larger course (more holes than the
  document's list) means editing the document in Studio — splitting holes there — and then this
  workflow carries the new hole list through untouched, renumbered 1..N in document order.
- Hole labels the Studio document invents (`6a`, `6b`, …) never reach the game: holes are renumbered
  by document order (or by the document's own `number` field when every hole carries one), which is
  what the card order and the validators already assume.