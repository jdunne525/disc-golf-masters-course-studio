#!/usr/bin/env node
// Course layout file: the portable record of which Studio hole, tee and pin each in-game hole plays.
//
// A layout file is deliberately small and hand-editable:
//
//   {
//     "schemaVersion": 2,
//     "courseId": "dellwood-disc-golf-disc-golf-course",
//     "defaultLayout": "white-a",
//     "layouts": [
//       { "id": "white-a", "name": "White A", "tee": "white", "pin": "A" },
//       { "id": "white-b", "name": "White B", "tee": "white", "pin": "B",
//         "holes": { "8": { "source": 12, "tee": "white", "pin": "B", "par": 4 } } }
//     ]
//   }
//
// `tee` and `pin` are the layout-wide selection (the document's own layout fields); `holes` is an
// optional per-hole map keyed by in-game hole number (1-based, the course's hole order), and is how
// a hole is split differently inside one layout - hole 8 playing white-to-B here while the layout as
// a whole says white-to-A. Version 2 adds `source`, the Studio hole that game hole comes from, and
// `par`, an override of the par the document computes. Levels and pins are stored lower case; a
// document writes pins upper case and a person may type either, so every comparison folds them. A hole whose selected tee or pin the document
// does not carry is left to the generator's fallback (the hole keeps its base tee, or is warned and
// skipped in single-layout emission), so a layout file never needs to repeat the uniform selection.
// `pad` is the game tee pad the hole plays (`default`, `blue`, `red`, `yellow`, `black`) when the
// document's own level has no game equivalent - a `green` or `purple` pad is named in the row and the
// person picks the pad, never guessed to a nearest colour. The document's level stays in `tee`.
//
//   node Tools/CourseLayouts.cjs export  --document <doc.json> [--course <course.json>] --out <file>
//   node Tools/CourseLayouts.cjs check   --document <doc.json> --layout-file <file>
//   node Tools/CourseLayouts.cjs csv-out --document <doc.json> --layout-file <file> --out <csv>
//   node Tools/CourseLayouts.cjs csv-in  --document <doc.json> --csv <csv> --out <file> [--course-id <id>]
//
// `export` writes the layout file for a document; with --course it also recovers per-hole selections
// from an installed course by matching the course's tee/basket positions back onto the document's tee
// and basket items, which is how a course edited outside the document (Course Studio, a hand edit)
// keeps its layout setup across a map re-import, and which hole behind each game hole is recovered
// the same way. `check` reports what each layout would play, which Studio hole each game hole comes
// from, and where the document cannot supply a selection.
//
// `csv-out`/`csv-in` move the same data through the repo's hole-plan CSV, the human-editable face of
// the file. The web editor's Hole & tee table reads and writes that same CSV.
//
//   layout,pos,hole,pad,pin,par            (the layout column is dropped when the file is one layout)
//   pos,hole,pad,pin,par
//   hole,tee,pin                           (the older three-column form still reads)
//
// The header line says which form the rows below it are in; rows with no header above them are read
// as the plan's columns. `pos` is the position in the round, `hole` the Studio hole it comes from,
// numbered the way the game numbers holes; a blank or equal value means 1-to-1. `pad` is the game pad
// (`white` reads as `default`, `gold` as `yellow`), or a Studio level the game has no pad for
// (`green`, `purple`), which is named rather than rounded to a nearby colour; the document's own
// level stays inside the layout file. `pin` is A-E, `par` is 1-8 and a blank par means "leave it to
// the document or base course". Blank lines and `#` comment lines are ignored, a row may be partial,
// and a row that cannot be used is reported rather than guessed.
const fs = require('fs');
const path = require('path');

const FT = 0.3048;

// The document's tee levels and the game's tee pad variants. A level with no game equivalent is
// named, never rounded to a nearby colour.
const LEVEL_TO_PAD = { white: 'default', blue: 'blue', red: 'red', gold: 'yellow', black: 'black' };
const PAD_TO_LEVEL = { default: 'white', white: 'white', blue: 'blue', red: 'red', yellow: 'gold', gold: 'gold', black: 'black' };
// Basket pins A-E, the way the game names its pin variants (Default, Blue, Red, Yellow, Black).
const PIN_TO_VARIANT = { a: 'Default', b: 'Blue', c: 'Red', d: 'Yellow', e: 'Black' };

function argValue(flag) {
    const i = process.argv.indexOf(flag);
    return i >= 0 && i + 1 < process.argv.length ? process.argv[i + 1] : null;
}
function die(msg) { console.error(msg); process.exit(1); }
const slugKey = (s) => String(s || '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40);

function padWord(level) { return LEVEL_TO_PAD[String(level || '').toLowerCase()] || ''; }
function levelForPad(pad) { return PAD_TO_LEVEL[String(pad || '').toLowerCase()] || ''; }
function variantForPad(pad) {
    const word = String(pad || '').toLowerCase();
    return word === 'default' || word === 'white' ? 'Default'
        : word === 'blue' ? 'Blue' : word === 'red' ? 'Red'
        : word === 'yellow' || word === 'gold' ? 'Yellow'
        : word === 'black' ? 'Black' : '';
}
function variantForPin(pin) { return PIN_TO_VARIANT[String(pin || '').toLowerCase()] || ''; }

const command = process.argv[2];
const docPath = argValue('--document');
if (!command || !docPath) {
    die('usage: node Tools/CourseLayouts.cjs export|check|csv-out|csv-in --document <doc.json>'
        + ' [--course <course.json>] [--layout-file <file>] [--csv <file>] --out <file>');
}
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
const byNumber = new Map(numbered.map((h) => [h.number, h]));
const active = layouts.find((l) => l.id === doc.activeLayout) || layouts[0];

function pairingFor(layout, hole, tee, pin) {
    // Studio writes levels lower case and pins upper case; a layout file or CSV may write either, so
    // both sides are folded here rather than trusting one spelling.
    const wantLevel = String(tee || '').toLowerCase();
    const wantPin = String(pin || '').toLowerCase();
    const t = items.find((i) => i.type === 'tee' && i.holeId === hole.id && (!wantLevel || !i.level || String(i.level).toLowerCase() === wantLevel));
    const b = items.find((i) => i.type === 'basket'
        && (String(i.holeId || '') === hole.id || (Array.isArray(i.alsoHoles) && i.alsoHoles.includes(hole.id)))
        && (!wantPin || !i.position || String(i.position).toLowerCase() === wantPin));
    return t && b ? { tee: t, basket: b } : null;
}
const baseIndexByHoleId = new Map();
numbered.forEach((hole) => {
    if (pairingFor(active, hole, active.tee, active.pin)) baseIndexByHoleId.set(hole.id, baseIndexByHoleId.size + 1);
});

const teeMatches = (x, z) => items.filter((i) => i.type === 'tee' && Math.abs(i.x * FT - x) < 0.02 && Math.abs(i.y * FT - z) < 0.02);
const basketMatches = (x, z) => items.filter((i) => i.type === 'basket' && Math.abs(i.x * FT - x) < 0.02 && Math.abs(i.y * FT - z) < 0.02);
const teeAt = (x, z) => teeMatches(x, z)[0] || null;
const basketAt = (x, z) => basketMatches(x, z)[0] || null;
const padForVariant = (variant) => ({ Default: 'white', Blue: 'blue', Red: 'red', Yellow: 'yellow', Black: 'black' })[variant] || '';
const pinLetterForVariant = (variant) => Object.keys({ a: 'Default', b: 'Blue', c: 'Red', d: 'Yellow', e: 'Black' })
    .find((pin) => ({ a: 'Default', b: 'Blue', c: 'Red', d: 'Yellow', e: 'Black' })[pin] === variant) || '';
const padForLevel = (level) => {
    const variant = variantForPad(LEVEL_TO_PAD[String(level || '').toLowerCase()] || '');
    return variant ? padForVariant(variant) : '';
};
const pinLetterForPin = (pin) => {
    const variant = variantForPin(pin);
    return variant ? pinLetterForVariant(variant) : '';
};
const belongsToHole = (item, holeId) => String(item.holeId || '') === holeId
    || (Array.isArray(item.alsoHoles) && item.alsoHoles.includes(holeId));

function layoutEntry(layout) {
    // The file stores tee levels and basket pins lower case; documents write pins upper case.
    return { id: layout.id, name: layout.name || layout.id, tee: String(layout.tee || '').toLowerCase(), pin: String(layout.pin || '').toLowerCase() };
}

// ---- layout file reading (v1 files keep reading; `source` defaults to the in-game hole number) ----
function readLayoutFile(file) {
    const schemaVersion = Number(file.schemaVersion) || 1;
    return {
        schemaVersion,
        courseId: file.courseId || '',
        defaultLayout: file.defaultLayout || '',
        installedCourse: file.installedCourse === true,
        courseHasLayouts: file.courseHasLayouts !== false,
        layouts: (file.layouts || []).map((entry) => ({
            id: entry.id,
            name: entry.name || entry.id,
            tee: entry.tee || '',
            pin: entry.pin || '',
            // How many holes this layout plays. Without it the document's own paired holes are the
            // course, and `holes` reads as differences on them rather than as the whole plan.
            holeCount: Number.isInteger(entry.holeCount) ? entry.holeCount : null,
            holes: Object.entries(entry.holes || {}).map(([key, sel]) => ({
                pos: Number(key),
                source: Number.isFinite(sel.source) ? sel.source : Number(key),
                tee: sel.tee || '',
                pin: sel.pin || '',
                par: Number.isFinite(sel.par) ? sel.par : null,
                pad: sel.pad || '',
                pinVariant: sel.pinVariant || '',
                length: Number.isFinite(sel.length) ? sel.length : null,
            })).filter((row) => Number.isInteger(row.pos) && row.pos >= 1),
        })),
    };
}
// True when a layout entry says which Studio hole each game hole plays. Version 1 files never do, so
// a v1 file keeps the behaviour every course had before: the document's hole order is the course's.
function carriesMapping(entry) { return entry.schemaVersion >= 2 && entry.layouts.some((l) => l.holes.some((row) => row.source !== row.pos)); }

// ---- the rows a layout plays ----
// With a hole count the plan is the course: its positions, each naming the Studio hole it plays.
// Without one the document's holes the layout pairs are the course, and `holes` reads as the
// differences on them. Version 1 keeps the document's hole-order/fallback rules, but carries the
// selected pad and pin too rather than leaving White/A behind.
function playedRows(entry) {
    const layout = docLayoutOf(entry);
    const tee = entry.tee || layout.tee || '';
    const pin = entry.pin || layout.pin || '';
    const rowByPos = new Map(entry.holes.map((row) => [row.pos, row]));
    if (entry.holeCount) {
        const rows = [];
        for (let pos = 1; pos <= entry.holeCount; pos++) {
            const row = rowByPos.get(pos) || {};
            rows.push({
                pos,
                source: Number.isFinite(row.source) ? row.source : pos,
                tee: row.tee || tee,
                pin: row.pin || pin,
                par: row.par ?? null,
                pad: row.pad || '',
            });
        }
        return rows;
    }
    const rows = [];
    let played = 0;
    for (const hole of numbered) {
        if (!pairingFor(layout, hole, tee, pin)) continue;
        played++;
        const row = rowByPos.get(played) || {};
        rows.push({
            pos: played,
            source: Number.isFinite(row.source) ? row.source : hole.number,
            tee: row.tee || tee,
            pin: row.pin || pin,
            par: row.par ?? null,
            pad: row.pad || '',
        });
    }
    return rows;
}

// ---- CSV ----
function csvRowsFromLayoutFile(file, options = {}) {
    const multi = file.layouts.length > 1;
    const lines = [multi ? 'layout,pos,hole,pad,pin,par' : 'pos,hole,pad,pin,par'];
    for (const entry of file.layouts) {
        const label = multi ? (entry.id || slugKey(entry.name)) : '';
        // A layout with no rows still plays holes; write them so the CSV is the whole plan and a
        // person can edit it rather than see an empty table.
        const rows = playedRows(entry);
        for (const row of rows) {
            // The pad column takes the game pad, or the Studio level when the level has no pad at all,
            // so a green or purple tee survives the round trip instead of vanishing as a blank.
            const pad = row.pad || padWord(row.tee)
                || (row.tee && !LEVEL_TO_PAD[String(row.tee).toLowerCase()] ? row.tee : '');
            const parts = [row.pos, row.source !== row.pos ? row.source : '', pad,
                row.pin ? String(row.pin).toUpperCase() : '', row.par ?? ''];
            if (multi) parts.unshift(label);
            lines.push(parts.map((v) => v === undefined || v === null ? '' : String(v)).join(','));
        }
    }
    return lines.join('\n') + '\n';
}
function docLayoutOf(entry) {
    return layouts.find((l) => l.id === entry.id || l.name === entry.name
        || slugKey(l.name || l.id) === slugKey(entry.id) || slugKey(l.name || l.id) === slugKey(entry.name)) || active;
}

// Reads the repo's hole-plan CSV. The header line says which form the rows below it are in:
//   layout,pos,hole,pad,pin,par   or   pos,hole,pad,pin,par   - the plan's columns
//   hole,tee,pin                  - the older three-column form, where the hole number is also the position
// Rows with no header above them are read as the plan's columns. Blank and `#` lines are ignored, a
// row may be partial, and a row that cannot be used is reported rather than guessed.
const DOC_LEVELS = ['white', 'blue', 'red', 'gold', 'green', 'purple', 'black'];

function parseHolePlanCsv(text) {
    const rows = [];
    const skipped = [];
    let form = 'plan';
    let hasLayout = false;
    String(text || '').split(/\r?\n/).forEach((rawLine, lineIndex) => {
        const line = rawLine.trim();
        if (!line || line.startsWith('#')) return;
        const cells = line.split(',').map((cell) => cell.trim());
        const head = cells[0].toLowerCase();
        if (head === 'layout') { form = 'plan'; hasLayout = true; return; }
        if (head === 'pos') { form = 'plan'; hasLayout = false; return; }
        if (head === 'hole') { form = 'legacy'; hasLayout = false; return; }

        let layoutLabel = '';
        let body = cells;
        if (hasLayout) {
            if (cells.length < 2) {
                skipped.push({ line: lineIndex + 1, reason: 'needs a layout name then a hole number' });
                return;
            }
            layoutLabel = cells[0];
            body = cells.slice(1);
        }
        const first = Math.round(Number(body[0]));
        if (!Number.isInteger(first) || first < 1 || first > 18) {
            skipped.push({ line: lineIndex + 1, reason: 'the position must be a whole number from 1 to 18' });
            return;
        }
        const pos = first;
        let source = first;
        let padText = '';
        let pinText = '';
        let parText = '';
        if (form === 'legacy') {
            padText = body[1] || '';
            pinText = body[2] || '';
            if (body.length > 3) {
                skipped.push({ line: lineIndex + 1, reason: 'too many columns for hole,tee,pin' });
                return;
            }
        }
        else {
            // A blank hole means this game hole plays the Studio hole of the same number.
            if (body[1]) {
                const parsedSource = Math.round(Number(body[1]));
                if (!Number.isInteger(parsedSource) || parsedSource < 1 || parsedSource > 99) {
                    skipped.push({ line: lineIndex + 1, reason: 'the Studio hole must be a whole number from 1 to 99' });
                    return;
                }
                source = parsedSource;
            }
            padText = body[2] || '';
            pinText = body[3] || '';
            parText = body[4] || '';
            if (body.length > 5) {
                skipped.push({ line: lineIndex + 1, reason: 'too many columns for pos,hole,pad,pin,par' });
                return;
            }
        }
        // The pad column takes a game pad (white/default, blue, red, yellow/gold, black) or a Studio
        // level the game has no pad for (green, purple), which is named rather than rounded.
        const padWord = padText.toLowerCase();
        let pad = '';
        let teeLevel = '';
        if (padWord) {
            pad = levelForPad(padWord);
            if (!pad) {
                if (DOC_LEVELS.indexOf(padWord) >= 0) teeLevel = padWord;
                else { skipped.push({ line: lineIndex + 1, reason: `'${padText}' is not a tee pad this course can play` }); return; }
            }
        }
        const pin = pinText ? String(pinText).toLowerCase() : '';
        if (pinText && !PIN_TO_VARIANT[pin]) {
            skipped.push({ line: lineIndex + 1, reason: `'${pinText}' is not a basket pin A-E` });
            return;
        }
        let par = null;
        if (parText) {
            const parsed = Math.round(Number(parText));
            if (!Number.isInteger(parsed) || parsed < 1 || parsed > 8) {
                skipped.push({ line: lineIndex + 1, reason: `'${parText}' is not a par of 1-8` });
                return;
            }
            par = parsed;
        }
        rows.push({ line: lineIndex + 1, pos, source, pad, teeLevel, pin, par, layoutLabel });
    });
    return { rows, skipped };
}

function layoutFileFromCsv(csv, options = {}) {
    const parsed = parseHolePlanCsv(csv);
    const byLabel = new Map();
    for (const row of parsed.rows) {
        const label = row.layoutLabel ? slugKey(row.layoutLabel) : '';
        const docLayout = label
            ? layouts.find((l) => slugKey(l.id || l.name) === label || slugKey(l.name) === label)
            : (layouts.find((l) => l.id === doc.activeLayout) || layouts[0]);
        const key = label || slugKey(docLayout.id || docLayout.name) || 'default';
        if (!byLabel.has(key)) {
            byLabel.set(key, {
                id: docLayout.id || key,
                name: docLayout.name || docLayout.id || key,
                tee: String(docLayout.tee || '').toLowerCase(),
                pin: String(docLayout.pin || '').toLowerCase(),
                holes: [],
            });
        }
        const entry = byLabel.get(key);
        entry.holes.push(row);
    }
    // The layout-wide pin is the document's own unless every row of this layout names the same pin;
    // a plan whose holes play different pins does not change the layout it came from.
    for (const entry of byLabel.values()) {
        const pins = [...new Set(entry.holes.filter((row) => row.pin).map((row) => row.pin))];
        if (pins.length === 1) entry.pin = pins[0];
    }
    const entries = [...byLabel.values()].map((entry) => {
        const holesMap = {};
        for (const row of entry.holes) {
            const sel = {};
            if (row.source !== row.pos) sel.source = row.source;
            // The CSV names the pad the game plays; the document's own level is what sits behind it.
            // A level the game has no pad for (green, purple) stays in `tee`, and the pad the person
            // picked stays in `pad` - never rounded to a nearby colour.
            const sourceHole = byNumber.get(row.source);
            const wantLevel = String(row.teeLevel || levelForPad(row.pad) || '').toLowerCase();
            const docLevel = sourceHole && wantLevel
                ? String((items.find((i) => i.type === 'tee' && i.holeId === sourceHole.id
                    && String(i.level || '').toLowerCase() === wantLevel) || {}).level || '').toLowerCase()
                : '';
            const level = row.teeLevel || docLevel || levelForPad(row.pad) || String(entry.tee || '').toLowerCase();
            if (level) sel.tee = level;
            if (row.pin) sel.pin = row.pin;
            if (row.par !== null) sel.par = row.par;
            if (row.pad && !LEVEL_TO_PAD[level]) sel.pad = row.pad;
            holesMap[String(row.pos)] = sel;
        }
        const out = { id: entry.id, name: entry.name, tee: entry.tee, pin: entry.pin };
        if (Object.keys(holesMap).length) {
            out.holes = holesMap;
            // The plan says how many holes the course plays; the generator builds the course from it
            // rather than from the document's hole count.
            out.holeCount = Math.max(...Object.keys(holesMap).map(Number));
        }
        return out;
    });
    return {
        schemaVersion: 2,
        courseId: options.courseId || '',
        defaultLayout: entries.length ? entries[0].id : '',
        layouts: entries,
    };
}

if (command === 'export') {
    const coursePath = argValue('--course');
    const course = coursePath ? JSON.parse(fs.readFileSync(coursePath, 'utf8')) : null;
    const planPath = argValue('--plan');
    const savedPlan = planPath ? JSON.parse(fs.readFileSync(planPath, 'utf8')) : null;
    const courseLayouts = course && Array.isArray(course.layouts) ? course.layouts : null;
    const baseHoles = course && Array.isArray(course.holes) ? course.holes : null;
    const out = {
        // Version 2 records which Studio hole each game hole plays alongside the tee/pin setup, so
        // the one file already used for re-imports also carries the hole mapping. `holeCount` says
        // how many holes the course plays, which is what makes the file the course rather than a
        // set of differences on the document's holes.
        schemaVersion: 2,
        courseId: course ? course.id : (doc.id || ''),
        source: {
            document: path.basename(docPath),
            course: coursePath ? path.basename(coursePath) : null,
            exported: new Date().toISOString(),
        },
        defaultLayout: (courseLayouts && (courseLayouts.find((l) => l.default) || courseLayouts[0]) || active).id,
        layouts: [],
    };
    if (course) {
        // A course update is different from a document export: the installed layouts are the source
        // of truth, including custom ids and hole remaps that are not in the document. Read every
        // effective hole and every layout, and refuse instead of dropping a customization we cannot
        // map back onto the old document's tee and basket items.
        if (!Array.isArray(baseHoles) || baseHoles.length < 1) die('the installed course has no base holes to read back');
        const installedLayouts = courseLayouts && courseLayouts.length ? courseLayouts : [{
            id: active.id, name: active.name, default: true, holes: [],
        }];
        const defaultInstalled = installedLayouts.find((l) => l.default) || installedLayouts[0];
        out.defaultLayout = defaultInstalled.id;
        out.installedCourse = true;
        out.courseHasLayouts = Array.isArray(courseLayouts) && courseLayouts.length > 0;
        if (savedPlan && savedPlan.courseId && String(savedPlan.courseId) !== String(course.id)) {
            die(`the saved hole plan is for '${savedPlan.courseId}', not installed course '${course.id}'`);
        }
        const allowedOverride = new Set(['hole', 'par', 'lengthMeters', 'teeVariant', 'pinVariant',
            'mapTeePosition', 'mapBasketPosition']);
        const generatedBase = new Set(['number', 'hole', 'par', 'lengthMeters', 'teeVariant', 'pinVariant',
            'mapTeePosition', 'mapBasketPosition', 'shotLimit', 'teeYawDegrees', 'basketYawDegrees',
            'teeEnabled', 'cardEnabled', 'basketEnabled', 'obZones']);
        const baseDefaults = { shotLimit: 0, teeYawDegrees: 0, basketYawDegrees: 0, teeEnabled: false,
            cardEnabled: false, basketEnabled: true };
        for (const layout of installedLayouts) {
            const savedEntry = savedPlan ? (savedPlan.layouts || []).find((entry) =>
                entry.id === layout.id || entry.name === layout.name) : null;
            const savedLayout = savedEntry ? { id: savedEntry.id, name: savedEntry.name, tee: savedEntry.tee, pin: savedEntry.pin } : null;
            const overrides = new Map((layout.holes || []).map((hole) => [Number(hole.hole), hole]));
            const effective = baseHoles.map((hole, index) => Object.assign({}, hole, overrides.get(index + 1) || {}));
            const entry = { id: layout.id, name: layout.name || layout.id, tee: '', pin: '', holes: {}, holeCount: effective.length };
            for (const hole of effective) {
                for (const key of Object.keys(hole)) {
                    if (!generatedBase.has(key)) {
                        die(`layout ${layout.id} hole ${hole.hole || ''}: the ${key} override cannot be carried into a new map; use the document's layouts instead`);
                    }
                    if (key in baseDefaults && hole[key] !== baseDefaults[key]) {
                        die(`layout ${layout.id} hole ${hole.hole || ''}: the custom ${key} value cannot be carried into a new map; use the document's layouts instead`);
                    }
                    if (key === 'obZones' && (!Array.isArray(hole[key]) || hole[key].length > 0)) {
                        die(`layout ${layout.id} hole ${hole.hole || ''}: custom OB zones cannot be carried into a new map; use the document's layouts instead`);
                    }
                }
            }
            for (const override of layout.holes || []) {
                const unknown = Object.keys(override).find((key) => !allowedOverride.has(key));
                if (unknown) die(`layout ${layout.id} hole ${override.hole}: the ${unknown} override cannot be carried; use the document's layouts instead`);
            }
            for (let index = 0; index < effective.length; index++) {
                const played = effective[index];
                const pos = Number(played.hole) || index + 1;
                const pad = padForVariant(played.teeVariant).toLowerCase();
                const pinVariant = pinLetterForVariant(played.pinVariant).toLowerCase();
                if (!pad || !pinVariant) {
                    die(`layout ${layout.id} hole ${pos}: the course carries an unknown tee pad or pin variant; use the document's layouts instead`);
                }
                const savedRow = savedEntry && savedEntry.holes ? (savedEntry.holes[String(pos)] || {}) : {};
                const hasSavedSource = Number.isFinite(savedRow.source);
                const hasSavedHoleCount = savedEntry && Number.isInteger(savedEntry.holeCount) && pos <= savedEntry.holeCount;
                // A mapping plan names the Studio hole behind this position, so the entry's
                // own tee and pin (or the row's) pair it even when the row carries no
                // selection of its own. A row with neither a source nor a hole count
                // falls through to position matching, where the installed hole's own
                // coordinates carry it rather than a guessed pair.
                if (savedEntry && (hasSavedSource || hasSavedHoleCount)) {
                    // The map's saved plan carries the document level and basket position even when
                    // several tee levels share one coordinate. The installed course supplies the
                    // person's current pad, pin variant, par and length on top of that mapping.
                    const source = hasSavedSource ? savedRow.source : pos;
                    const sourceHole = byNumber.get(source);
                    if (!sourceHole) die(`layout ${layout.id} hole ${pos}: the saved plan names Studio hole ${source}, which the old document does not carry`);
                    const tee = savedRow.tee || savedEntry.tee || '';
                    const pin = savedRow.pin || savedEntry.pin || '';
                    const pair = pairingFor(savedLayout, sourceHole, tee, pin);
                    if (!pair) die(`layout ${layout.id} hole ${pos}: the saved plan's ${tee}/${pin} pair is absent from the old document`);
                    // An installed Default on a tee or basket the document names otherwise
                    // carries the old generator's fallback, not a person's choice: the matched
                    // item proves the pad and pin this hole plays, so read them from the item
                    // instead of leaving White/A behind on a layout that plays red tees.
                    const sel = {
                        tee: String(pair.tee.level || '').toLowerCase(),
                        pin: String(pair.basket.position || '').toLowerCase(),
                        pad: pad === 'white' ? (padForLevel(pair.tee.level) || pad) : pad,
                        pinVariant: pinVariant === 'a' ? (pinLetterForPin(pair.basket.position) || pinVariant) : pinVariant,
                    };
                    if (sourceHole.number !== pos) sel.source = sourceHole.number;
                    if (Number.isFinite(played.par)) sel.par = Math.round(played.par);
                    if (Number.isFinite(played.lengthMeters)) sel.length = Math.round(played.lengthMeters);
                    entry.holes[String(pos)] = sel;
                    if (!entry.tee) entry.tee = sel.tee;
                    if (!entry.pin) entry.pin = sel.pin;
                    continue;
                }
                if (!played.mapTeePosition || !played.mapBasketPosition) {
                    die(`layout ${layout.id} hole ${pos}: the course has no map-backed tee and basket, so its Studio hole mapping cannot be read; use the document's layouts instead`);
                }
                let tees = teeMatches(played.mapTeePosition.x, played.mapTeePosition.z);
                let baskets = basketMatches(played.mapBasketPosition.x, played.mapBasketPosition.z);
                const unfilteredTees = tees, unfilteredBaskets = baskets;
                // A v1 saved plan has no holeCount or source rows, but its uniform tee/pin still
                // disambiguates tee levels that share one coordinate. Use it before asking for a
                // newer schema-2 plan; never pick whichever item happens to appear first.
                // Only a row's own selection disambiguates; the layout's uniform tee/pin would
                // filter a fallback row to a pair the document does not hold. The uniform
                // disambiguation stays for legacy plans, which carry no holeCount or sources.
                const savedMappingForUniform = savedEntry && ((Number.isInteger(savedEntry.holeCount) && savedEntry.holeCount > 0)
                    || Object.values(savedEntry.holes || {}).some((row) => row && Number.isFinite(row.source)));
                const savedTee = savedEntry ? (savedRow.tee || (!savedMappingForUniform ? savedEntry.tee : '') || '') : '';
                const savedPin = savedEntry ? (savedRow.pin || (!savedMappingForUniform ? savedEntry.pin : '') || '') : '';
                if (savedTee) tees = tees.filter((item) => String(item.level || '').toLowerCase() === savedTee.toLowerCase());
                if (savedPin) baskets = baskets.filter((item) => String(item.position || '').toLowerCase() === savedPin.toLowerCase());
                const savedMapping = savedEntry && ((Number.isInteger(savedEntry.holeCount) && savedEntry.holeCount > 0)
                    || Object.values(savedEntry.holes || {}).some((row) => row && Number.isFinite(row.source)));
                let usedInstalledFallback = false;
                if (savedEntry && !savedMapping && (tees.length === 0 || baskets.length === 0)) {
                    // An older generator fell back to the base hole when a layout's uniform tee or
                    // pin was absent from the document. The installed course is authoritative here:
                    // read that actual fallback (and its pad/pin variant), rather than inventing a
                    // Blue/A pair or dropping the layout. A schema-2 mapping never takes this path.
                    usedInstalledFallback = true;
                    tees = unfilteredTees;
                    baskets = unfilteredBaskets;
                    const actualLevel = levelForPad(pad);
                    const actualPin = pinVariant;
                    if (actualLevel) tees = tees.filter((item) => String(item.level || '').toLowerCase() === actualLevel.toLowerCase());
                    if (actualPin) baskets = baskets.filter((item) => String(item.position || '').toLowerCase() === actualPin.toLowerCase());
                }
                if (tees.length !== 1 || baskets.length !== 1) {
                    die(`layout ${layout.id} hole ${pos}: the installed tee or basket position is ambiguous or absent from the old document; supply the map's saved hole plan with --plan`);
                }
                const teeItem = tees[0], basketItem = baskets[0];
                const sourceHole = numbered.find((hole) => hole.id === teeItem.holeId);
                if (!sourceHole || !belongsToHole(basketItem, teeItem.holeId)) {
                    die(`layout ${layout.id} hole ${pos}: the installed tee and basket do not belong to one Studio hole`);
                }
                // An installed Default on a tee or basket the document names otherwise
                // carries the old generator's fallback, not a person's choice: the matched
                // item proves the pad and pin this hole plays, so read them from the item
                // instead of leaving White/A behind on a layout that plays red tees. A hole
                // the fallback path picked by its installed variant keeps that variant.
                const documentPad = !usedInstalledFallback && pad === 'white' ? padForLevel(teeItem.level) || pad : pad;
                const documentPin = !usedInstalledFallback && pinVariant === 'a' ? pinLetterForPin(basketItem.position) || pinVariant : pinVariant;
                const sel = {
                    tee: String(teeItem.level || '').toLowerCase(),
                    pin: String(basketItem.position || '').toLowerCase(),
                    pad: documentPad,
                    pinVariant: documentPin,
                };
                if (sourceHole.number !== pos) sel.source = sourceHole.number;
                if (Number.isFinite(played.par)) sel.par = Math.round(played.par);
                if (Number.isFinite(played.lengthMeters)) sel.length = Math.round(played.lengthMeters);
                entry.holes[String(pos)] = sel;
                if (!entry.tee) entry.tee = sel.tee;
                if (!entry.pin) entry.pin = sel.pin;
            }
            out.layouts.push(entry);
        }
        const outFile = argValue('--out');
        if (!outFile) die('export needs --out <file>');
        fs.writeFileSync(outFile, JSON.stringify(out, null, 2) + '\n');
        console.log(`installed layout file written: ${outFile} (${out.layouts.length} layouts, default ${out.defaultLayout})`);
        return;
    }
    for (const layout of layouts) {
        const entry = layoutEntry(layout);
        const perHole = {};
        let playedHoleCount = 0;
        // The course's own holes, in the order the game plays them: the base `holes` for the default
        // layout, that layout's overrides for a variant. Positions come from the installed course, so
        // a trimmed 9-hole round keeps its 9 rows rather than the document's 18.
        // The holes this layout actually plays: the course's base `holes` for the default layout, and
        // the base holes merged with that variant's overrides for a variant - holes a variant does not
        // override play the base tee, so their Studio hole is the base hole's.
        const variantEntry = courseLayouts ? courseLayouts.find((c) => c.id === entry.id || c.name === entry.name) : null;
        const overrideByHole = new Map(((variantEntry && variantEntry.holes) || []).map((o) => [Number(o.hole), o]));
        const playedHoles = baseHoles
            ? baseHoles.map((hole, index) => Object.assign({}, hole, overrideByHole.get(index + 1) || {}))
            : null;
        if (playedHoles) {
            const uniform = { tee: String(entry.tee || '').toLowerCase(), pin: String(entry.pin || '').toLowerCase() };
            playedHoleCount = playedHoles.length;
            for (let index = 0; index < playedHoles.length; index++) {
                const played = playedHoles[index];
                const pos = Number(played.hole) || index + 1;
                const teeItem = played.mapTeePosition ? teeAt(played.mapTeePosition.x, played.mapTeePosition.z) : null;
                const basketItem = played.mapBasketPosition ? basketAt(played.mapBasketPosition.x, played.mapBasketPosition.z) : null;
                const sourceHole = byNumber.get((numbered.find((h) => h.id === (teeItem || basketItem || {}).holeId) || {}).number);
                if (!sourceHole) continue;
                // Only the difference from the layout-wide selection, plus the Studio hole behind the
                // number when it is not the number itself.
                const sel = {};
                if (sourceHole.number !== pos) sel.source = sourceHole.number;
                const level = teeItem ? String(teeItem.level || '') : '';
                if (level && level !== uniform.tee) sel.tee = level;
                const pin = basketItem ? String(basketItem.position || '').toLowerCase() : '';
                if (pin && pin !== uniform.pin) sel.pin = pin;
                const docPar = Number.isFinite(sourceHole.par) ? Math.round(sourceHole.par) : null;
                if (Number.isFinite(played.par) && played.par !== docPar) sel.par = Math.round(played.par);
                if (Object.keys(sel).length) perHole[String(pos)] = sel;
            }
        }
        if (!Object.keys(perHole).length) {
            // No installed course to read: the document's own pairing is the plan, and the Studio
            // hole behind each game hole goes in so a re-import lands on the same holes. The game
            // number is the position in the played set, exactly as the generator numbers it.
            let played = 0;
            for (const hole of numbered) {
                const pair = pairingFor(layout, hole, entry.tee, entry.pin);
                if (!pair) continue;
                played++;
                // Levels and pins are stored lower case; the CSV and the document may write either.
                perHole[String(played)] = {
                    source: hole.number,
                    tee: String(entry.tee || pair.tee.level || '').toLowerCase(),
                    pin: String(entry.pin || pair.basket.position || '').toLowerCase(),
                };
            }
            playedHoleCount = played;
        }
        if (Object.keys(perHole).length) entry.holes = perHole;
        entry.holeCount = playedHoleCount;
        out.layouts.push(entry);
    }
    const outFile = argValue('--out');
    if (!outFile) die('export needs --out <file>');
    fs.writeFileSync(outFile, JSON.stringify(out, null, 2) + '\n');
    console.log(`layout file written: ${outFile} (${out.layouts.length} layouts, ${out.layouts.filter((l) => l.holes).length} with per-hole selections)`);
    return;
}

if (command === 'check') {
    const layoutPath = argValue('--layout-file');
    if (!layoutPath) die('check needs --layout-file');
    const file = readLayoutFile(JSON.parse(fs.readFileSync(layoutPath, 'utf8')));
    for (const entry of file.layouts) {
        const layout = layouts.find((l) => l.id === entry.id || l.name === entry.name)
            || (file.installedCourse ? { id: entry.id, name: entry.name, tee: entry.tee, pin: entry.pin } : null);
        if (!layout) { console.log(`layout ${entry.id}: NOT IN THE DOCUMENT - ignored`); continue; }
        const tee = entry.tee || layout.tee;
        const pin = entry.pin || layout.pin;
        const rows = playedRows(entry);
        // A row past the plan's hole count is not played; say so rather than silently ignoring it.
        for (const row of entry.holes) {
            if (entry.holeCount && row.pos > entry.holeCount) {
                console.log(`layout ${entry.id}: hole ${row.pos} is outside the plan's ${entry.holeCount} holes - not played`);
            }
        }
        let played = 0, missing = 0, remapped = 0;
        for (const row of rows) {
            const hole = byNumber.get(row.source);
            if (!hole) { missing++; console.log(`layout ${entry.id}: hole ${row.pos} names Studio hole ${row.source}, which the document does not carry`); continue; }
            const holeTee = row.tee || tee;
            const holePin = row.pin || pin;
            const pair = pairingFor(layout, hole, holeTee, holePin);
            if (pair) { played++; if (row.source !== row.pos) remapped++; }
            else { missing++; console.log(`layout ${entry.id}: hole ${row.pos} (Studio hole ${row.source}) has no ${holeTee}/${holePin} pair - keeps its base tee`); }
        }
        console.log(`layout ${entry.id} (${entry.name}): ${played} holes played as ${tee}/${pin}`
            + `${entry.holeCount ? ` (the plan says ${entry.holeCount})` : ''}`
            + `${remapped ? `, ${remapped} from a different Studio hole` : ''}`
            + `${missing ? `, ${missing} without a pair` : ''}`);
    }
    return;
}

if (command === 'csv-out') {
    const layoutPath = argValue('--layout-file');
    if (!layoutPath) die('csv-out needs --layout-file');
    const file = readLayoutFile(JSON.parse(fs.readFileSync(layoutPath, 'utf8')));
    const outFile = argValue('--out');
    if (!outFile) die('csv-out needs --out <file>');
    const csv = csvRowsFromLayoutFile(file);
    fs.writeFileSync(outFile, csv);
    const rowCount = csv.split('\n').filter((line) => line && !line.startsWith('#') && !/^(layout,)?pos,/.test(line)).length;
    console.log(`hole plan written: ${outFile} (${file.layouts.length} layouts, ${rowCount} rows)`);
    return;
}

if (command === 'csv-in') {
    const csvPath = argValue('--csv');
    if (!csvPath) die('csv-in needs --csv <file>');
    const csv = fs.readFileSync(csvPath, 'utf8');
    const parsed = parseHolePlanCsv(csv);
    const file = layoutFileFromCsv(csv, { courseId: argValue('--course-id') || '' });
    const outFile = argValue('--out');
    if (!outFile) die('csv-in needs --out <file>');
    fs.writeFileSync(outFile, JSON.stringify(file, null, 2) + '\n');
    if (parsed.skipped.length) {
        for (const item of parsed.skipped) console.log(`row ${item.line}: ${item.reason}`);
    }
    console.log(`hole plan read: ${csvPath} -> ${outFile} (${file.layouts.length} layouts,`
        + ` ${file.layouts.reduce((n, entry) => n + Object.keys(entry.holes || {}).length, 0)} rows`
        + `${parsed.skipped.length ? `, ${parsed.skipped.length} row(s) reported` : ''})`);
    return;
}

die(`unknown command '${command}'; use export, check, csv-out or csv-in`);
