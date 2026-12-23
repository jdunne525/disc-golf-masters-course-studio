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
const { waterPolygons, withWaterBeds } = require('./waterBed.cjs');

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
    return (h00 * (1 - tx) * (1 - ty) + h10 * tx * (1 - ty) + h01 * (1 - tx) * ty + h11 * tx * ty) * FT;
}
let hMin = Infinity, hMax = -Infinity;
for (const v of Object.values(heights)) { if (v < hMin) hMin = v; if (v > hMax) hMax = v; }

const mapWorldBounds = {
    minX: 0,
    maxX: Math.round((maxX - minX) * FT * 100) / 100,
    minZ: 0,
    maxZ: Math.round((maxY - minY) * FT * 100) / 100,
    groundY: Math.round(hMin * FT * 100) / 100,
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
const layoutFilePath = argValue('--layout-file');
const layoutFileSelections = new Map();
if (layoutFilePath) {
    const file = JSON.parse(fs.readFileSync(layoutFilePath, 'utf8'));
    const slugKey = (s) => String(s || '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40);
    for (const entry of file.layouts || []) {
        // The file's ids are the human-facing course layout ids; the document's are its own, so
        // register every spelling a layout may answer to.
        for (const key of [entry.id, entry.name, slugKey(entry.id), slugKey(entry.name)]) {
            if (!key || layoutFileSelections.has(key)) continue;
            const perHole = new Map();
            for (const [holeNumber, sel] of Object.entries(entry.holes || {})) perHole.set(String(holeNumber), sel);
            layoutFileSelections.set(key, perHole);
        }
    }
}
function holeSelection(layout, inGameHole) {
    const perHole = layoutFileSelections.get(layout.id) || layoutFileSelections.get(layout.name);
    const sel = perHole && inGameHole ? perHole.get(String(inGameHole)) : null;
    return {
        tee: (sel && sel.tee) || layout.tee || '',
        pin: (sel && sel.pin) || layout.pin || '',
    };
}

// The tee/basket pairing and playing distance one layout gives a hole, or null when the document
// carries no tee (or no pin basket) for it - the merged course then leaves that hole on its base
// (white) hole instead of dropping it. inGameHole is the course's 1-based hole number when the
// layout file carries per-hole selections for this layout.
function layoutPairing(layout, hole, inGameHole) {
    const sel = holeSelection(layout, inGameHole);
    const teeItems = (doc.items || []).filter((i) => i.type === 'tee' && (!sel.tee || !i.level || i.level === sel.tee));
    const basketItems = (doc.items || []).filter((i) => i.type === 'basket' && (!sel.pin || !i.position || i.position === sel.pin));
    const tee = teeItems.find((i) => i.holeId === hole.id);
    const basket = basketItems.find((i) => i.holeId === hole.id);
    if (!tee || !basket) return null;
    // Playing distance along the hole's own line: tee, dogleg turns, basket.
    const line = [tee, ...(Array.isArray(hole.doglegs) ? hole.doglegs : []), basket];
    let playingM = 0;
    for (let i = 0; i + 1 < line.length; i++) {
        playingM += Math.hypot(line[i + 1].x - line[i].x, line[i + 1].y - line[i].y) * FT;
    }
    const par = Number.isFinite(hole.par) && hole.par >= 1 && hole.par <= 8 ? Math.round(hole.par) : 3;
    return {
        par,
        lengthMeters: Math.min(Math.max(Math.round(playingM), 1), 2000),
        mapTeePosition: { x: round2(tee.x * FT), y: round2(heightAt(tee.x, tee.y)), z: round2(tee.y * FT) },
        mapBasketPosition: { x: round2(basket.x * FT), y: round2(heightAt(basket.x, basket.y)), z: round2(basket.y * FT) },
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

function buildCourseHoles(layout) {
    const courseHoles = [];
    for (const hole of holes) {
        const pairing = layoutPairing(layout, hole, courseHoles.length + 1);
        if (!pairing) {
            console.warn(`layout ${layout.name || layout.id}: hole ${hole.number} has no ${layout.tee}/${layout.pin} tee/basket pair; skipped`);
            continue;
        }
        courseHoles.push(Object.assign({ par: pairing.par, lengthMeters: pairing.lengthMeters }, baseHoleFields(), {
            mapTeePosition: pairing.mapTeePosition,
            mapBasketPosition: pairing.mapBasketPosition,
        }));
    }
    if (courseHoles.length < 1 || courseHoles.length > 18) {
        console.error(`layout ${layout.name || layout.id}: ${courseHoles.length} paired holes; a course needs 1-18`);
        process.exit(1);
    }
    return courseHoles;
}

const layoutEntryId = (layout) => {
    const id = slug(layout.name || layout.id);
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
function buildMergedCourse() {
    const active = selected.find((l) => l.id === doc.activeLayout) || selected[0];
    const baseHoles = [];
    const baseIndexByHoleId = new Map();
    holes.forEach((hole) => {
        const pairing = layoutPairing(active, hole, baseHoles.length + 1);
        if (!pairing) {
            console.warn(`layout ${active.name || active.id}: hole ${hole.number} has no ${active.tee}/${active.pin} tee/basket pair; skipped`);
            return;
        }
        baseIndexByHoleId.set(hole.id, baseHoles.length);
        baseHoles.push(Object.assign({ par: pairing.par, lengthMeters: pairing.lengthMeters }, baseHoleFields(), {
            mapTeePosition: pairing.mapTeePosition,
            mapBasketPosition: pairing.mapBasketPosition,
        }));
    });
    if (baseHoles.length < 1 || baseHoles.length > 18) {
        console.error(`layout ${active.name || active.id}: ${baseHoles.length} paired holes; a course needs 1-18`);
        process.exit(1);
    }
    const course = courseShell(baseId, courseName.slice(0, 64), argValue('--description')
        || `Generated from GlideLine Studio document '${doc.name || doc.id}' v${doc.version}; layouts ${selected.map((l) => `${l.name || l.id} (tee ${l.tee}, pin ${l.pin})`).join(', ')}; holes without a layout tee play the ${active.name || active.id} (default) tees.`);
    course.holes = baseHoles;
    const layoutEntries = [];
    for (const layout of selected) {
        const isBase = layout === active;
        const entry = { id: layoutEntryId(layout), name: layout.name || layout.id };
        if (isBase) {
            entry.default = true;
            layoutEntries.push(entry);
            continue;
        }
        const overrides = [];
        for (const hole of holes) {
            const baseIndex = baseIndexByHoleId.get(hole.id);
            if (baseIndex === undefined) continue;
            const pairing = layoutPairing(layout, hole, baseIndex + 1);
            if (!pairing) continue; // no tee of this colour: the hole keeps its base (white) tee
            const base = baseHoles[baseIndex];
            const override = { hole: baseIndex + 1, lengthMeters: pairing.lengthMeters, mapTeePosition: pairing.mapTeePosition };
            const sameBasket = Math.abs(pairing.mapBasketPosition.x - base.mapBasketPosition.x) < 0.005
                && Math.abs(pairing.mapBasketPosition.y - base.mapBasketPosition.y) < 0.005
                && Math.abs(pairing.mapBasketPosition.z - base.mapBasketPosition.z) < 0.005;
            if (!sameBasket) override.mapBasketPosition = pairing.mapBasketPosition;
            overrides.push(override);
        }
        if (!overrides.length) {
            console.warn(`layout ${layout.name || layout.id}: no hole pairs with a ${layout.tee}/${layout.pin} tee/basket; not emitted as a layout`);
            continue;
        }
        entry.holes = overrides;
        layoutEntries.push(entry);
    }
    if (layoutEntries.length < 2) { console.error('the merged course needs at least two layouts; use --split-layouts or --layout'); process.exit(1); }
    course.layouts = layoutEntries;
    return { course, baseLayout: active };
}

const outDir = path.resolve(argValue('--out') || path.join(repo, '_sandbox/studio-courses'));
fs.mkdirSync(outDir, { recursive: true });

const emitted = [];
const split = argv.includes('--split-layouts');
if (!split && selected.length > 1) {
    const { course, baseLayout } = buildMergedCourse();
    const file = path.join(outDir, `${course.id}.json`);
    fs.writeFileSync(file, JSON.stringify(course, null, 2) + '\n');
    emitted.push({
        courseId: course.id, name: course.name, file: path.basename(file), holes: course.holes.length,
        baseLayoutId: baseLayout.id,
        layouts: course.layouts.map((entry) => {
            const layout = selected.find((l) => layoutEntryId(l) === entry.id);
            const paired = layout === (selected.find((l) => l.id === doc.activeLayout) || selected[0])
                ? course.holes.length
                : (entry.holes || []).length;
            return { id: entry.id, name: entry.name, tee: layout.tee, pin: layout.pin, default: entry.default === true, holes: paired, overrides: (entry.holes || []).length };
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
    layouts: selected.map((l) => ({ id: l.id, name: l.name || '', tee: l.tee, pin: l.pin })),
    activeLayout: doc.activeLayout || '',
    files: emitted,
}, (() => { try { return JSON.parse(argValue('--provenance') || '{}'); } catch (e) { console.error('--provenance is not valid JSON'); process.exit(2); } })());
fs.writeFileSync(path.join(outDir, 'provenance.json'), JSON.stringify(provenance, null, 2) + '\n');

console.log(`wrote ${emitted.length} course JSON file(s) + provenance.json into ${outDir}`);