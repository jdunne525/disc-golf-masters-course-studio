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
- A hole whose selected tee or pin the document does not carry is not an error: the hole keeps its
  base (default layout) tee and basket. `check` prints exactly where that fallback happens.
- The file never carries positions. Positions come from the document at import time, so a layout
  file stays valid when the map's geometry moves.

Commands:

```
node Tools/CourseLayouts.cjs export --document <old doc> [--course <installed json>] --out <file>
node Tools/CourseLayouts.cjs check  --document <new doc> --layout-file <file>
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
3. **Re-import the newer document**, passing the layout file:
   `pwsh Tools/ImportStudioCourse.ps1 -DocumentPath "<new doc>" -BaseCourse <game course> -CourseId <id> -LayoutFile layouts.json`
   The document remains the source of geometry, trees and its own layouts; the layout file only
   pins the tee/pin selection per hole, so new tee pads and moved items flow in while the layout
   setup stays.
4. **Check** the result against the new document:
   `node Tools/CourseLayouts.cjs check --document "<new doc>" --layout-file layouts.json`
   Every "keeps its base tee" line is a hole the new document cannot supply that layout's selection
   for — confirm each is intended, not a lost tee pad.
5. **Validate and install** as usual (`ValidateCoursePackage.ps1`, then copy the bundle and JSON
   into the library), and confirm in game that the course registers the same layouts.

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