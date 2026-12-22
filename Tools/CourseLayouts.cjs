#!/usr/bin/env node
// Course layout file: the portable record of which Studio tee and pin each in-game hole plays.
//
// A layout file is deliberately small and hand-editable:
//
//   {
//     "schemaVersion": 1,
//     "courseId": "dellwood-disc-golf-disc-golf-course",
//     "defaultLayout": "white-a",
//     "layouts": [
//       { "id": "white-a", "name": "White A", "tee": "white", "pin": "A" },
//       { "id": "white-b", "name": "White B", "tee": "white", "pin": "B",
//         "holes": { "8": { "pin": "B" } } }
//     ]
//   }
//
// `tee` and `pin` are the layout-wide selection (the document's own layout fields); `holes` is an
// optional per-hole override map keyed by in-game hole number (1-based, the course's hole order),
// and is how a hole is split differently inside one layout - hole 8 playing white-to-B here while
// the layout as a whole says white-to-A. A hole whose selected tee or pin the document does not
// carry is left to the generator's fallback (the hole keeps its base tee, or is warned and skipped
// in single-layout emission), so a layout file never needs to repeat the uniform selection.
//
//   node Tools/CourseLayouts.cjs export --document <doc.json> [--course <course.json>] --out <file>
//   node Tools/CourseLayouts.cjs check  --document <doc.json> --layout-file <file>
//
// `export` writes the layout file for a document; with --course it also recovers per-hole
// overrides from an installed course by matching the course's tee/basket positions back onto the
// document's tee and basket items, which is how a course edited outside the document (Course
// Studio, a hand edit) keeps its layout setup across a map re-import. `check` reports what each
// layout would play and where the document cannot supply a selection.
const fs = require('fs');
const path = require('path');

const FT = 0.3048;

function argValue(flag) {
    const i = process.argv.indexOf(flag);
    return i >= 0 && i + 1 < process.argv.length ? process.argv[i + 1] : null;
}
function die(msg) { console.error(msg); process.exit(1); }

const command = process.argv[2];
const docPath = argValue('--document');
if (!command || !docPath) die('usage: node Tools/CourseLayouts.cjs export|check --document <doc.json> [--course <course.json>] [--layout-file <file>] --out <file>');
const doc = JSON.parse(fs.readFileSync(docPath, 'utf8'));
const holes = Array.isArray(doc.holes) ? doc.holes : die('the document has no holes');
const layouts = Array.isArray(doc.layouts) ? doc.layouts : die('the document has no layouts');
const items = Array.isArray(doc.items) ? doc.items : [];

// The in-game hole order and the base layout's base-hole index map, exactly the way
// gen-course-json.cjs numbers holes: document numbers when every hole carries one, document order
// otherwise. Holes the base layout cannot pair are skipped, so the index is not the hole number.
const docHoles = holes.every((h) => Number.isFinite(h.number))
    ? [...holes].sort((a, b) => a.number - b.number)
    : holes;
const numbered = docHoles.map((h, i) => (Number.isFinite(h.number) ? h : { ...h, number: i + 1 }));
const active = layouts.find((l) => l.id === doc.activeLayout) || layouts[0];
function pairingFor(layout, hole, tee, pin) {
    const t = items.find((i) => i.type === 'tee' && i.holeId === hole.id && (!tee || !i.level || i.level === tee));
    const b = items.find((i) => i.type === 'basket' && i.holeId === hole.id && (!pin || !i.position || i.position === pin));
    return t && b ? { tee: t, basket: b } : null;
}
const baseIndexByHoleId = new Map();
numbered.forEach((hole) => {
    if (pairingFor(active, hole, active.tee, active.pin)) baseIndexByHoleId.set(hole.id, baseIndexByHoleId.size + 1);
});

const teeAt = (x, z) => items.find((i) => i.type === 'tee' && Math.abs(i.x * FT - x) < 0.02 && Math.abs(i.y * FT - z) < 0.02);
const basketAt = (x, z) => items.find((i) => i.type === 'basket' && Math.abs(i.x * FT - x) < 0.02 && Math.abs(i.y * FT - z) < 0.02);

function layoutEntry(layout) {
    const entry = { id: layout.id, name: layout.name || layout.id, tee: layout.tee || '', pin: layout.pin || '' };
    return entry;
}

if (command === 'export') {
    const coursePath = argValue('--course');
    const course = coursePath ? JSON.parse(fs.readFileSync(coursePath, 'utf8')) : null;
    const courseLayouts = course && Array.isArray(course.layouts) ? course.layouts : null;
    const out = {
        schemaVersion: 1,
        courseId: course ? course.id : (doc.id || ''),
        source: {
            document: path.basename(docPath),
            course: coursePath ? path.basename(coursePath) : null,
            exported: new Date().toISOString(),
        },
        defaultLayout: (courseLayouts && (courseLayouts.find((l) => l.default) || courseLayouts[0]) || active).id,
        layouts: [],
    };
    for (const layout of layouts) {
        const entry = layoutEntry(layout);
        if (courseLayouts) {
            const cl = courseLayouts.find((c) => c.id === entry.id || c.name === entry.name);
            if (cl && Array.isArray(cl.holes)) {
                const perHole = {};
                for (const override of cl.holes) {
                    const holeId = [...baseIndexByHoleId.entries()].find(([, idx]) => idx === override.hole)?.[0];
                    if (!holeId) continue;
                    const hole = numbered.find((h) => h.id === holeId);
                    const tee = override.mapTeePosition ? teeAt(override.mapTeePosition.x, override.mapTeePosition.z) : null;
                    const pin = override.mapBasketPosition
                        ? (basketAt(override.mapBasketPosition.x, override.mapBasketPosition.z) || {}).position
                        : undefined;
                    const uniform = { tee: entry.tee, pin: entry.pin };
                    const next = { ...uniform };
                    if (tee && tee.level !== uniform.tee) next.tee = tee.level;
                    if (pin !== undefined && pin !== uniform.pin) next.pin = pin;
                    if (next.tee !== uniform.tee || next.pin !== uniform.pin) perHole[String(override.hole)] = next;
                }
                if (Object.keys(perHole).length) entry.holes = perHole;
            }
        }
        out.layouts.push(entry);
    }
    const outFile = argValue('--out');
    if (!outFile) die('export needs --out <file>');
    fs.writeFileSync(outFile, JSON.stringify(out, null, 2) + '\n');
    console.log(`layout file written: ${outFile} (${out.layouts.length} layouts, ${out.layouts.filter((l) => l.holes).length} with per-hole overrides)`);
    return;
}

if (command === 'check') {
    const layoutPath = argValue('--layout-file');
    if (!layoutPath) die('check needs --layout-file');
    const file = JSON.parse(fs.readFileSync(layoutPath, 'utf8'));
    for (const entry of file.layouts || []) {
        const layout = layouts.find((l) => l.id === entry.id || l.name === entry.name);
        if (!layout) { console.log(`layout ${entry.id}: NOT IN THE DOCUMENT - ignored`); continue; }
        const tee = entry.tee || layout.tee;
        const pin = entry.pin || layout.pin;
        let played = 0, missing = 0;
        numbered.forEach((hole, i) => {
            const override = entry.holes && entry.holes[String(i + 1)];
            const holeTee = (override && override.tee) || tee;
            const holePin = (override && override.pin) || pin;
            const pair = pairingFor(layout, hole, holeTee, holePin);
            if (pair) played++;
            else { missing++; console.log(`layout ${entry.id}: hole ${hole.number} has no ${holeTee}/${holePin} pair - keeps its base tee`); }
        });
        console.log(`layout ${entry.id} (${entry.name}): ${played} holes paired as ${tee}/${pin}${missing ? `, ${missing} without` : ''}`);
    }
    return;
}

die(`unknown command '${command}'; use export or check`);