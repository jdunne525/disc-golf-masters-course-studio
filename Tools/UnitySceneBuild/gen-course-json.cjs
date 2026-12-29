// Generates the loader-format course JSON (schemaVersion 2) for a GlideLine Studio course
// document - the step that was hand-assembled and most often broken (schemaVersion above all).
//
//   node Tools/UnitySceneBuild/gen-course-json.cjs <courseDocument.json> --base-course <id> [options]
//
// Options (--split-layouts restores the one-record-per-layout emission):
//
//   --out <dir>            output directory (default: <repo>/_sandbox/studio-courses)
//   --id <slug>            base course id; default: slug of the document name
//   --scene-id <name>      the builder's scene id; default: slug of the document name
//                          (scenePath defaults to Assets/Scenes/<scene-id>.unity)
//   --bundle-folder <id>   the shared map folder; default: <id>-map (Maps/<folder>/scene.bundle)
//   --layout <id|name>     emit only this Studio layout (repeatable); default: every layout
//   --layout-file <path>    a Tools/CourseLayouts.cjs layout file: per-hole tee/pin selections
//                           on top of each layout's uniform one, so a layout can split a hole
//                           (hole 8 white-to-B inside a white-to-A layout) and a course keeps its
//                           layout setup across a map re-import
//   --split-layouts         emit one course record per layout (<id>-<layout>.json) instead of the
//                           default single course whose `layouts` array carries the variants
//   --description <text>   course description; default names the Studio document
//   --provenance <json>    extra provenance object merged into provenance.json
//
// A multi-layout document becomes ONE course record with a `layouts` array (the loader's proper
// multi-layout support): the active layout is the base `holes` and the default variant, and every
// other layout overrides the holes whose tee or pin it moves - holes it does not override play the
// base (typically white) tees, which is how Dellwood's red and blue layouts fill their remaining
// holes. `--split-layouts` keeps the older one-record-per-layout emission for compatibility.
// Positions stay document-direct (x = item.x ft, z = item.y ft,
// y = the document's own bilinear terrain height): the loader mirrors x about mapWorldBounds at
// placement, exactly like the in-game-verified Thunder Hollow record. lengthMeters is the tee to
// basket playing distance along the hole's dogleg turns. par comes from the document when it
// carries one (1-8), else 3 - Studio's own default. Yaws stay 0: the loader keeps the base
// course layout's aim, and the verified Thunder Hollow record ships 0.
//
// Writes <out>/<course-id>.json per emitted layout plus <out>/provenance.json (the map-file
// manifest's sourceStudioDocument record; New-CourseModPackage.ps1 takes it via its
// provenance parameters, and the creator toolchain passes it along).
const fs = require('fs');
const path = require('path');
const { waterPolygons, withWaterBeds, pointInPolygon, distanceToPath, bedDepthFt, LIFT_FT, WATER_ANCHOR_FT, SHORE_FT } = require('./waterBed.cjs');

const FT = 0.3048;

const argv = process.argv.slice(2);
function argValue(name) {
    const i = argv.indexOf(name);
    return i >= 0 && i + 1 < argv.length ? argv[i + 1] : null;
}
function argAll(name) {
    const out = [];
    for (let i = 0; i < argv.length - 1; i++) if (argv[i] === name) out.push(argv[i + 1]);
    return out;
}
const positional = argv.filter((a, i) => !a.startsWith('--') && !(i > 0 && argv[i - 1].startsWith('--')));
const docPath = positional[0];
if (!docPath) {
    console.error('usage: node gen-course-json.cjs <courseDocument.json> --base-course <gameCourseId> [--out <dir>] [--id <slug>] [--scene-id <name>] [--bundle-folder <id>] [--layout <id|name>]... [--description <text>] [--provenance <json>]');
    process.exit(2);
}
const baseCourse = argValue('--base-course');
if (!baseCourse || !/^[A-Za-z][A-Za-z0-9_]*$/.test(baseCourse)) {
    console.error('--base-course is required and must name a real game course (e.g. MinokaSprings, CanonPark); the loader clones the runtime layout from it.');
    process.exit(2);
}

const doc = JSON.parse(fs.readFileSync(docPath, 'utf8'));
const repo = path.resolve(__dirname, '../..');

// ---- Document probe: refuse foreign schemas with a readable message (the plan's drift guard) ----
function requireField(condition, message) {
    if (!condition) { console.error(`Document probe failed: ${message}`); process.exit(1); }
}
requireField(doc && typeof doc === 'object', `${docPath} is not a JSON object`);
requireField(doc.version === 1, `unsupported Studio document version '${doc.version}'; this generator knows version 1`);
requireField(Array.isArray(doc.holes) && doc.holes.length > 0, 'the document carries no holes');
requireField(Array.isArray(doc.items), 'the document carries no items');
requireField(doc.canvas && Number.isFinite(doc.canvas.width) && Number.isFinite(doc.canvas.height), 'the document has no canvas size');
requireField(Number.isFinite(doc.gridSize) && doc.gridSize > 0, 'the document has no gridSize');
const heights = doc.terrainHeights || {};
requireField(Object.keys(heights).length > 0, 'the document has no terrainHeights');
const layouts = Array.isArray(doc.layouts) ? doc.layouts : [];
requireField(layouts.length > 0, 'the document has no layouts');

const slug = (s) => String(s || '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40) || 'course';
// Layout matching is a slug of the name without the 'course' fallback, so an empty name never
// claims a layout it was not given.
const slugKey = (s) => String(s || '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40);
// The document's tee levels and the game's tee pad variants; a level with no game equivalent is
// named and asked for, never rounded to a nearby colour.
const LEVEL_TO_PAD = { white: 'Default', default: 'Default', blue: 'Blue', red: 'Red', gold: 'Yellow', yellow: 'Yellow', black: 'Black' };
const variantForPad = (pad) => LEVEL_TO_PAD[String(pad || '').toLowerCase()] || '';
const variantForPin = (pin) => ({ a: 'Default', b: 'Blue', c: 'Red', d: 'Yellow', e: 'Black' })[String(pin || '').toLowerCase()] || '';
// The document's own name carries whatever its author typed ("Dellwood Disc Golf Disc Golf
// Course"), so --name overrides what the game shows without touching the document.
const courseName = argValue('--name') || doc.name || 'course';
const baseId = argValue('--id') || slug(doc.name) || slug(doc.id);
if (!/^[a-z0-9][a-z0-9_-]{0,39}$/.test(baseId)) { console.error(`derived course id '${baseId}' is not a safe slug; pass --id`); process.exit(1); }
// The scene id keeps its case: it must name the builder's actual scene asset (ThunderHollow.unity),
// so only path-unsafe characters are stripped.
const sceneId = (argValue('--scene-id') || baseId).replace(/[^A-Za-z0-9_-]/g, '');
if (!sceneId) { console.error('--scene-id derived an empty name; pass one'); process.exit(1); }
const scenePath = argValue('--scene-path') || `Assets/Scenes/${sceneId}.unity`;
const bundleFolder = argValue('--bundle-folder') || `${baseId}-map`;
const bundlePath = `Maps/${bundleFolder}/scene.bundle`;

// ---- Layout selection ----
let selected = layouts;
let installedLayoutFile = null;
let installedCourseHasLayouts = true;
const wanted = argAll('--layout');
if (wanted.length) {
    selected = wanted.map((name) => {
        const layout = layouts.find((l) => l.id === name || l.name === name);
        if (!layout) { console.error(`the document has no layout '${name}'`); process.exit(2); }
        return layout;
    });
}
if (selected.length > layouts.length) { console.error('duplicate --layout entries'); process.exit(1); }

// ---- Terrain height sampling: Studio's own grid, bilinear, the way the validators read it ----
let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
for (const key of Object.keys(heights)) {
    const [x, y] = key.split(',').map(Number);
    if (!Number.isFinite(x) || !Number.isFinite(y)) continue;
    if (x < minX) minX = x; if (x > maxX) maxX = x;
    if (y < minY) minY = y; if (y > maxY) maxY = y;
}
const grid = doc.gridSize;
// Studio's bed under the water (lib/waterBed): the height the tee and basket stand on is the bedded
// ground, not the survey's guess under water. The world bounds stay on the survey's own range - a
// pond bottom is not ground a tee stands on.
const waterBedResult = withWaterBeds(heights, grid, { minX, maxX, minY, maxY }, waterPolygons(doc), (x, y) => {
    const gx = Math.min(Math.max((x - minX) / grid, 0), (maxX - minX) / grid);
    const gy = Math.min(Math.max((y - minY) / grid, 0), (maxY - minY) / grid);
    const cellX = minX + Math.floor(gx) * grid;
    const cellY = minY + Math.floor(gy) * grid;
    const tx = gx - Math.floor(gx);
    const ty = gy - Math.floor(gy);
    const read = (px, py) => heights[`${px},${py}`] ?? 0;
    return (read(cellX, cellY) * (1 - tx) * (1 - ty) + read(cellX + grid, cellY) * tx * (1 - ty)
        + read(cellX, cellY + grid) * (1 - tx) * ty + read(cellX + grid, cellY + grid) * tx * ty);
});
const bedHeights = waterBedResult.heights;
const waterBeds = waterBedResult.beds;
const bedEdges = waterBeds.map((b) => [...b.points, b.points[0]]);
// The whole map is shifted down by the datum offset (the sheet level at the water point
// nearest hole 2's tee, minus WATER_ANCHOR_FT), matching gen-unity-data, so markers sit
// on the shifted terrain. Inside an outline the heightmap floors the bed at
// sheet - LIFT_FT - bedDepthFt, one lift lower than the bed withWaterBeds writes, so
// heightAt applies that same inside-only floor in shifted space.
// The datum target: hole 2's water sits WATER_DROP_FT below the anchor plane; the
// Manager's Import page sets it and ImportStudioCourse.ps1 passes it through, so the
// course JSON heights land on the same datum the data stage built.
const waterDropArg = process.argv.indexOf('--water-drop');
const WATER_DROP_FT = waterDropArg >= 0 && Number.isFinite(Number(process.argv[waterDropArg + 1])) ? Number(process.argv[waterDropArg + 1]) : 5;
const HIGH_REACH_TARGET_FT = WATER_ANCHOR_FT - WATER_DROP_FT;
function datumOffsetFt() {
    if (!waterBeds.length || !doc.holes || doc.holes.length < 2) return 0;
    const tee = (doc.items || []).find((i) => i.type === 'tee' && i.holeId === doc.holes[1].id && i.position === 'A')
        || (doc.items || []).find((i) => i.type === 'tee' && i.holeId === doc.holes[1].id);
    if (!tee) return 0;
    let best = null;
    for (const bed of waterBeds) for (const p of bed.points) {
        const d = Math.hypot(p.x - tee.x, p.y - tee.y);
        if (!best || d < best.d) best = { d, bed, p };
    }
    if (!best) return 0;
    const sheet = best.bed.flows ? best.bed.level(best.p.x, best.p.y) : best.bed.uniform;
    return Math.round((sheet - HIGH_REACH_TARGET_FT) * 100) / 100;
}
const datumOffset = datumOffsetFt();
function heightAt(xf, yf) {
    const gx = Math.min(Math.max((xf - minX) / grid, 0), (maxX - minX) / grid);
    const gy = Math.min(Math.max((yf - minY) / grid, 0), (maxY - minY) / grid);
    const cellX = minX + Math.floor(gx) * grid;
    const cellY = minY + Math.floor(gy) * grid;
    const tx = gx - Math.floor(gx);
    const ty = gy - Math.floor(gy);
    const read = (x, y) => {
        let v = bedHeights[`${x},${y}`];
        if (v === undefined) {
            for (const [dx, dy] of [[0, 0], [grid, 0], [-grid, 0], [0, grid], [0, -grid]]) {
                v = bedHeights[`${x + dx},${y + dy}`];
                if (v !== undefined) break;
            }
        }
        return v === undefined ? 0 : v;
    };
    const h00 = read(cellX, cellY), h10 = read(cellX + grid, cellY);
    const h01 = read(cellX, cellY + grid), h11 = read(cellX + grid, cellY + grid);
    let h = h00 * (1 - tx) * (1 - ty) + h10 * tx * (1 - ty) + h01 * (1 - tx) * ty + h11 * tx * ty - datumOffset;
    for (let k = 0; k < waterBeds.length; k++) {
        const sheet = waterBeds[k].flows ? waterBeds[k].level(xf, yf) : waterBeds[k].uniform;
        const shifted = sheet - datumOffset;
        const d = distanceToPath({ x: xf, y: yf }, bedEdges[k]);
        if (pointInPolygon({ x: xf, y: yf }, waterBeds[k].points)) {
            const floor = (shifted > HIGH_REACH_TARGET_FT + 15 ? HIGH_REACH_TARGET_FT : shifted) - LIFT_FT - bedDepthFt(d, true, waterBeds[k].flows);
            if (h > floor) h = floor;
        } else if (shifted > HIGH_REACH_TARGET_FT + 15 && d <= SHORE_FT) {
            h -= (shifted - HIGH_REACH_TARGET_FT) * (1 - d / SHORE_FT);
        }
    }
    return h * FT;
}
let hMin = Infinity, hMax = -Infinity;
for (const v of Object.values(heights)) { if (v < hMin) hMin = v; if (v > hMax) hMax = v; }

const mapWorldBounds = {
    minX: 0,
    maxX: Math.round((maxX - minX) * FT * 100) / 100,
    minZ: 0,
    maxZ: Math.round((maxY - minY) * FT * 100) / 100,
    groundY: Math.round((hMin - datumOffset) * FT * 100) / 100,
};

// ---- Hole order and pairing ----
// Document numbers when every hole carries one, document order otherwise (Dellwood), matching
// gen-unity-data and the validators. The order is recorded so the card order is reproducible.
const docHoles = doc.holes;
const holesNumbered = docHoles.every((h) => Number.isFinite(h.number));
const holes = (holesNumbered ? [...docHoles].sort((a, b) => a.number - b.number) : docHoles)
    .map((h, index) => (Number.isFinite(h.number) ? h : { ...h, number: index + 1 }));

const round2 = (v) => Math.round(v * 100) / 100;

// A layout file's per-hole selections, keyed by layout id and name then by in-game hole number.
// Version 2 adds `source` (which Studio hole a game hole comes from), `par` (an override) and `pad`
// (the game tee pad a document level with no equivalent plays), and `holeCount` (how many holes the
// course plays), so one file carries the hole mapping alongside the tee/pin setup.
const layoutFilePath = argValue('--layout-file');
const layoutFileSelections = new Map();
let layoutFileSchema = 1;
if (layoutFilePath) {
    const file = JSON.parse(fs.readFileSync(layoutFilePath, 'utf8'));
    layoutFileSchema = Number(file.schemaVersion) || 1;
    installedLayoutFile = file.installedCourse === true ? file : null;
    installedCourseHasLayouts = file.courseHasLayouts !== false;
    for (const entry of file.layouts || []) {
        const rows = new Map();
        for (const [holeNumber, sel] of Object.entries(entry.holes || {})) {
            const pos = Number(holeNumber);
            if (!Number.isInteger(pos) || pos < 1) continue;
            rows.set(pos, {
                pos,
                source: Number.isFinite(sel.source) ? Math.round(sel.source) : pos,
                tee: sel.tee || '',
                pin: sel.pin || '',
                pad: String(sel.pad || '').toLowerCase(),
                pinVariant: String(sel.pinVariant || '').toLowerCase(),
                lengthMeters: Number.isFinite(sel.length) ? Math.round(sel.length) : null,
                par: Number.isFinite(sel.par) ? Math.round(sel.par) : null,
            });
        }
        const record = {
            id: entry.id,
            name: entry.name || entry.id,
            tee: entry.tee || '',
            pin: entry.pin || '',
            holeCount: Number.isInteger(entry.holeCount) ? entry.holeCount : null,
            rows,
            installed: installedLayoutFile !== null,
        };
        // The file's ids are the human-facing course layout ids; the document's are its own, so
        // register every spelling a layout may answer to.
        for (const key of [entry.id, entry.name, slugKey(entry.id), slugKey(entry.name)]) {
            if (!key || layoutFileSelections.has(key)) continue;
            layoutFileSelections.set(key, record);
        }
    }
}
if (installedLayoutFile) {
    if (wanted.length) { console.error('--layout cannot be combined with an installed-course layout plan'); process.exit(2); }
    selected = installedLayoutFile.layouts.map((entry) => ({
        id: entry.id,
        name: entry.name || entry.id,
        tee: entry.tee || '',
        pin: entry.pin || '',
        installed: true,
    }));
    if (!selected.length) { console.error('the installed-course layout plan carries no layouts'); process.exit(1); }
}

const docByNumber = new Map(holes.map((h) => [h.number, h]));

function fileEntry(layout) {
    return layoutFileSelections.get(layout.id) || layoutFileSelections.get(layout.name)
        || layoutFileSelections.get(slugKey(layout.id)) || layoutFileSelections.get(slugKey(layout.name)) || null;
}
// The tee, pin, par, game pad and Studio hole one layout gives a game hole: the file's row for that
// position when it carries one, the layout's uniform selection otherwise.
function holeSelection(layout, pos) {
    const entry = fileEntry(layout);
    const sel = entry && pos ? entry.rows.get(pos) : null;
    return {
        tee: (sel && sel.tee) || (entry && entry.tee) || layout.tee || '',
        pin: (sel && sel.pin) || (entry && entry.pin) || layout.pin || '',
        pad: (sel && sel.pad) || '',
        pinVariant: (sel && sel.pinVariant) || '',
        lengthMeters: sel && sel.lengthMeters !== null ? sel.lengthMeters : null,
        par: sel && sel.par !== null ? sel.par : null,
        source: sel && Number.isFinite(sel.source) ? sel.source : null,
    };
}
// A version 2 entry that says how many holes this layout plays makes the course's hole list the
// file's, not the document's; a version 1 file keeps the document's hole-order/fallback rules,
// while its selected pad and pin are still written.
function mappingEntry(layout) {
    const entry = fileEntry(layout);
    return layoutFileSchema >= 2 && entry && Number.isInteger(entry.holeCount) ? entry : null;
}

// The tee/basket pairing and playing distance one selection gives a Studio hole, or null when the
// document carries no tee (or no pin basket) for it - the merged course then leaves that hole on its
// base (white) hole instead of dropping it.
function layoutPairing(layout, hole, sel) {
    // Studio writes tee levels lower case and basket pins upper case; a layout file or CSV may write
    // either spelling, so both sides are folded rather than trusting one.
    const wantLevel = String(sel.tee || '').toLowerCase();
    const wantPin = String(sel.pin || '').toLowerCase();
    const teeItems = (doc.items || []).filter((i) => i.type === 'tee' && (!wantLevel || !i.level || String(i.level).toLowerCase() === wantLevel));
    const basketItems = (doc.items || []).filter((i) => i.type === 'basket'
        && (!wantPin || !i.position || String(i.position).toLowerCase() === wantPin)
        && (i.holeId === hole.id || (Array.isArray(i.alsoHoles) && i.alsoHoles.includes(hole.id))));
    const tee = teeItems.find((i) => i.holeId === hole.id);
    const basket = basketItems.find((i) => i.holeId === hole.id
        || (Array.isArray(i.alsoHoles) && i.alsoHoles.includes(hole.id)));
    if (!tee || !basket) return null;
    // Playing distance along the hole's own line: tee, dogleg turns, basket.
    const line = [tee, ...(Array.isArray(hole.doglegs) ? hole.doglegs : []), basket];
    let playingM = 0;
    for (let i = 0; i + 1 < line.length; i++) {
        playingM += Math.hypot(line[i + 1].x - line[i].x, line[i + 1].y - line[i].y) * FT;
    }
    const docPar = Number.isFinite(hole.par) && hole.par >= 1 && hole.par <= 8 ? Math.round(hole.par) : 3;
    return {
        par: sel.par !== null ? Math.min(Math.max(sel.par, 1), 8) : docPar,
        lengthMeters: sel.lengthMeters !== null
            ? Math.min(Math.max(sel.lengthMeters, 1), 2000)
            : Math.min(Math.max(Math.round(playingM), 1), 2000),
        mapTeePosition: { x: round2(tee.x * FT), y: round2(heightAt(tee.x, tee.y)), z: round2(tee.y * FT) },
        mapBasketPosition: { x: round2(basket.x * FT), y: round2(heightAt(basket.x, basket.y)), z: round2(basket.y * FT) },
        teeVariant: variantForPad(sel.pad || sel.tee),
        pinVariant: sel.pinVariant ? variantForPin(sel.pinVariant) : variantForPin(sel.pin),
    };
}

function baseHoleFields() {
    return {
        shotLimit: 0,
        pinVariant: 'Default',
        teeVariant: 'Default',
        teeYawDegrees: 0,
        basketYawDegrees: 0,
        teeEnabled: false,
        cardEnabled: false,
        basketEnabled: true,
        obZones: [],
    };
}

// The holes a layout plays, in the order the game plays them. A version 2 layout file is the course:
// each game hole names the Studio hole it comes from, its tee, pin, par and game tee pad. Without one
// the document's hole order is the course, and holes the layout cannot pair are skipped - the
// behaviour every course had before.
function playedHoles(layout, mapped) {
    const out = [];
    if (mapped) {
        for (let pos = 1; pos <= mapped.holeCount; pos++) {
            const sel = holeSelection(layout, pos);
            const source = sel.source ?? pos;
            const hole = docByNumber.get(source);
            if (!hole) {
                console.error(`layout ${layout.name || layout.id}: game hole ${pos} names Studio hole ${source}, which the document does not carry`);
                process.exit(1);
            }
            const pairing = layoutPairing(layout, hole, sel);
            if (!pairing) {
                // A row that asks for a tee or pin the document does not carry for that hole is a
                // mistake in the plan, not a fallback: say so and build nothing.
                const row = mapped.rows.get(pos);
                if (row && (row.tee || row.pin)) {
                    console.error(`layout ${layout.name || layout.id}: game hole ${pos} (Studio hole ${source}) has no ${sel.tee}/${sel.pin} tee and basket in the document`);
                    process.exit(1);
                }
                console.warn(`layout ${layout.name || layout.id}: game hole ${pos} (Studio hole ${source}) has no ${sel.tee}/${sel.pin} tee/basket pair; skipped`);
                continue;
            }
            out.push({ pos, hole, sel, pairing });
        }
        return out;
    }
    for (const hole of holes) {
        const sel = holeSelection(layout, out.length + 1);
        const pairing = layoutPairing(layout, hole, sel);
        if (!pairing) {
            console.warn(`layout ${layout.name || layout.id}: hole ${hole.number} has no ${sel.tee}/${sel.pin} tee/basket pair; skipped`);
            continue;
        }
        out.push({ pos: out.length + 1, hole, sel, pairing });
    }
    return out;
}

function holeFields(pairing, mapped) {
    // Every plan carries the selected pad and pin. Version 1 keeps its historical hole-order and
    // fallback rules, but it must not move geometry while leaving the base White/A choices behind.
    return Object.assign(
        { par: pairing.par, lengthMeters: pairing.lengthMeters },
        baseHoleFields(),
        {
            mapTeePosition: pairing.mapTeePosition,
            mapBasketPosition: pairing.mapBasketPosition,
            teeVariant: pairing.teeVariant || 'Default',
            pinVariant: pairing.pinVariant || 'Default',
        },
    );
}

function buildCourseHoles(layout) {
    const mapped = mappingEntry(layout);
    const courseHoles = playedHoles(layout, mapped).map(({ pairing }) => holeFields(pairing, mapped));
    if (courseHoles.length < 1 || courseHoles.length > 18) {
        console.error(`layout ${layout.name || layout.id}: ${courseHoles.length} paired holes; a course needs 1-18`);
        process.exit(1);
    }
    return courseHoles;
}

const layoutEntryId = (layout) => {
    const id = layout.installed ? layout.id : slug(layout.name || layout.id);
    if (!/^[a-z0-9][a-z0-9_-]{0,31}$/.test(id)) { console.error(`layout '${layout.name}' derives an unsafe layout id '${id}'`); process.exit(1); }
    return id;
};

function courseShell(id, name, description) {
    return {
        schemaVersion: 2,
        id,
        name,
        baseCourse,
        baseLayout: '',
        description: description.slice(0, 500),
        courseCardImage: '',
        holes: [],
        mapScene: { scenePath, bundlePath, dependencyBundlePaths: [] },
        mapWorldBounds,
        mapLighting: {
            forceUnlitMaterials: false,
            useLitFoliageMaterials: true,
            realtimeMapShadows: true,
            experimentalFoliageInteractions: true,
        },
    };
}

function buildSingleLayoutCourse(layout) {
    const id = selected.length > 1 ? `${baseId}-${slug(layout.name || layout.id)}` : baseId;
    if (!/^[a-z0-9][a-z0-9_-]{0,47}$/.test(id)) { console.error(`layout '${layout.name}' derives an unsafe course id '${id}'`); process.exit(1); }
    const name = (selected.length > 1 ? `${courseName} (${layout.name || layout.id})` : courseName).slice(0, 64);
    const course = courseShell(id, name, argValue('--description')
        || `Generated from GlideLine Studio document '${doc.name || doc.id}' v${doc.version}, layout ${layout.name || layout.id} (tee ${layout.tee}, pin ${layout.pin}).`);
    course.holes = buildCourseHoles(layout);
    return course;
}

// One course, several selectable layouts: the active layout's holes are the base (and the default
// variant), each other layout overrides the holes it moves, and holes it does not override - no
// tee of its colour - keep the base (white) tee.
function mergedBaseLayout() {
    return installedLayoutFile
        ? selected.find((l) => l.id === installedLayoutFile.defaultLayout) || selected[0]
        : selected.find((l) => l.id === doc.activeLayout) || selected[0];
}

function buildMergedCourse() {
    const active = mergedBaseLayout();
    const mapped = mappingEntry(active);
    const base = playedHoles(active, mapped);
    const baseHoles = base.map(({ pairing }) => holeFields(pairing, mapped));
    if (baseHoles.length < 1 || baseHoles.length > 18) {
        console.error(`layout ${active.name || active.id}: ${baseHoles.length} paired holes; a course needs 1-18`);
        process.exit(1);
    }
    const course = courseShell(baseId, courseName.slice(0, 64), argValue('--description')
        || `Generated from GlideLine Studio document '${doc.name || doc.id}' v${doc.version}; layouts ${selected.map((l) => `${l.name || l.id} (tee ${l.tee}, pin ${l.pin})`).join(', ')}; holes without a layout tee play the ${active.name || active.id} (default) tees.`);
    course.holes = baseHoles;
    // Which game hole a Studio hole plays: the document hole behind each position the base plays.
    const baseIndexByHoleId = new Map(base.map(({ hole }, i) => [hole.id, i]));
    const layoutEntries = [];
    for (const layout of selected) {
        const isBase = layout === active;
        const entry = { id: layoutEntryId(layout), name: layout.name || layout.id };
        if (isBase) {
            entry.default = true;
            layoutEntries.push(entry);
            continue;
        }
        const variantMapped = mappingEntry(layout);
        if (variantMapped && variantMapped.holeCount !== baseHoles.length) {
            console.error(`layout ${layout.name || layout.id}: the hole plan says ${variantMapped.holeCount} holes, the course plays ${baseHoles.length}`);
            process.exit(1);
        }
        const overrides = [];
        // A hole plan gives each game hole its own Studio hole, tee, pin and par for this layout;
        // without one, the layout's uniform tee is tried on every Studio hole the base plays.
        const frames = variantMapped
            ? playedHoles(layout, variantMapped)
            : holes.filter((hole) => baseIndexByHoleId.has(hole.id)).map((hole) => ({ pos: baseIndexByHoleId.get(hole.id) + 1, hole }));
        if (variantMapped && frames.length !== baseHoles.length) {
            console.error(`layout ${layout.name || layout.id}: the plan played ${frames.length} holes, the course plays ${baseHoles.length}`);
            process.exit(1);
        }
        for (const frame of frames) {
            const sel = holeSelection(layout, frame.pos);
            const pairing = frame.pairing || layoutPairing(layout, frame.hole, sel);
            if (!pairing) {
                const row = variantMapped && variantMapped.rows.get(frame.pos);
                if (row && (row.tee || row.pin)) {
                    console.error(`layout ${layout.name || layout.id}: game hole ${frame.pos} (Studio hole ${frame.hole.number}) has no ${sel.tee}/${sel.pin} tee and basket in the document`);
                    process.exit(1);
                }
                continue; // no tee of this colour: the hole keeps its base (white) tee
            }
            const base = baseHoles[frame.pos - 1];
            const override = { hole: frame.pos, lengthMeters: pairing.lengthMeters, mapTeePosition: pairing.mapTeePosition };
            const sameBasket = Math.abs(pairing.mapBasketPosition.x - base.mapBasketPosition.x) < 0.005
                && Math.abs(pairing.mapBasketPosition.y - base.mapBasketPosition.y) < 0.005
                && Math.abs(pairing.mapBasketPosition.z - base.mapBasketPosition.z) < 0.005;
            if (!sameBasket) override.mapBasketPosition = pairing.mapBasketPosition;
            // Every layout needs these overrides: without them every variant inherits the base
            // hole's White/A pad and pin even though its geometry moved. A layout may move par as
            // well as its tee, pad and pin, including when the plan is an older version-1 file.
            if (pairing.par !== base.par) override.par = pairing.par;
            const teeVariant = pairing.teeVariant || 'Default';
            if (teeVariant !== base.teeVariant) override.teeVariant = teeVariant;
            const pinVariant = pairing.pinVariant || 'Default';
            if (pinVariant !== base.pinVariant) override.pinVariant = pinVariant;
            overrides.push(override);
        }
        if (!overrides.length) {
            console.warn(`layout ${layout.name || layout.id}: no hole pairs with a ${layout.tee}/${layout.pin} tee/basket; not emitted as a layout`);
            continue;
        }
        entry.holes = overrides;
        layoutEntries.push(entry);
    }
    if (layoutEntries.length < 2 && !installedLayoutFile) { console.error('the merged course needs at least two layouts; use --split-layouts or --layout'); process.exit(1); }
    course.layouts = layoutEntries;
    return { course, baseLayout: active };
}

const outDir = path.resolve(argValue('--out') || path.join(repo, '_sandbox/studio-courses'));
fs.mkdirSync(outDir, { recursive: true });

const emitted = [];
const split = argv.includes('--split-layouts');
if (!split && (selected.length > 1 || (installedLayoutFile && installedCourseHasLayouts))) {
    const { course, baseLayout } = buildMergedCourse();
    const file = path.join(outDir, `${course.id}.json`);
    fs.writeFileSync(file, JSON.stringify(course, null, 2) + '\n');
    emitted.push({
        courseId: course.id, name: course.name, file: path.basename(file), holes: course.holes.length,
        baseLayoutId: baseLayout.id,
        layouts: course.layouts.map((entry) => {
            const layout = selected.find((l) => layoutEntryId(l) === entry.id);
            const paired = layout === mergedBaseLayout()
                ? course.holes.length
                : (entry.holes || []).length;
            const plan = mappingEntry(layout);
            const remapped = plan ? [...plan.rows.values()].filter((sel) => sel.source !== null && sel.source !== sel.pos).length : 0;
            return { id: entry.id, name: entry.name, tee: layout.tee, pin: layout.pin, default: entry.default === true, holes: paired, overrides: (entry.holes || []).length, remapped };
        }),
    });
    console.log(`${course.id}.json: ${course.holes.length} holes, ${course.layouts.length} layouts (${course.layouts.map((l) => `${l.name}${l.default ? ' (default)' : ''}`).join(', ')})`);
}
else {
    for (const layout of selected) {
        const course = buildSingleLayoutCourse(layout);
        const file = path.join(outDir, `${course.id}.json`);
        fs.writeFileSync(file, JSON.stringify(course, null, 2) + '\n');
        emitted.push({ courseId: course.id, name: course.name, layoutId: layout.id, file: path.basename(file), holes: course.holes.length });
        console.log(`${course.id}.json: ${course.holes.length} holes, layout ${layout.name || layout.id} (tee ${layout.tee}, pin ${layout.pin})`);
    }
}

const provenance = Object.assign({
    sourceStudioDocument: { name: doc.name || doc.id, id: doc.id || '', version: doc.version, sourceFile: path.basename(docPath) },
    generatedBy: 'Tools/UnitySceneBuild/gen-course-json.cjs',
    holeOrder: holesNumbered ? 'document-number' : 'document-order',
    // The hole plan, when one was given: which Studio hole each game hole plays, so a re-import of
    // the same document lands on the same holes even when the document's own numbers differ.
    holePlan: layoutFilePath ? path.basename(layoutFilePath) : null,
    layouts: selected.map((l) => ({ id: l.id, name: l.name || '', tee: l.tee, pin: l.pin, holeCount: mappingEntry(l) ? mappingEntry(l).holeCount : null })),
    activeLayout: installedLayoutFile ? (installedLayoutFile.defaultLayout || selected[0].id) : (doc.activeLayout || ''),
    files: emitted,
}, (() => { try { return JSON.parse(argValue('--provenance') || '{}'); } catch (e) { console.error('--provenance is not valid JSON'); process.exit(2); } })());
fs.writeFileSync(path.join(outDir, 'provenance.json'), JSON.stringify(provenance, null, 2) + '\n');

console.log(`wrote ${emitted.length} course JSON file(s) + provenance.json into ${outDir}`);