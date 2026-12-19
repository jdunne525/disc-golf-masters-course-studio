// Generates the loader-format course JSON (schemaVersion 2) for a GlideLine Studio course
// document - the step that was hand-assembled and most often broken (schemaVersion above all).
//
//   node Tools/UnitySceneBuild/gen-course-json.cjs <courseDocument.json> --base-course <id> [options]
//
// Options:
//   --out <dir>            output directory (default: <repo>/_sandbox/studio-courses)
//   --id <slug>            base course id; default: slug of the document name
//   --scene-id <name>      the builder's scene id; default: slug of the document name
//                          (scenePath defaults to Assets/Scenes/<scene-id>.unity)
//   --bundle-folder <id>   the shared map folder; default: <id>-map (Maps/<folder>/scene.bundle)
//   --layout <id|name>     emit only this Studio layout (repeatable); default: every layout
//   --description <text>   course description; default names the Studio document
//   --provenance <json>    extra provenance object merged into provenance.json
//
// Every Studio layout becomes one course record over the shared map folder (the plan's settled
// multi-layout design): <id>.json for a single-layout course, <id>-<layout>.json per layout when
// the document carries several. Positions stay document-direct (x = item.x ft, z = item.y ft,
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
function heightAt(xf, yf) {
    const gx = Math.min(Math.max((xf - minX) / grid, 0), (maxX - minX) / grid);
    const gy = Math.min(Math.max((yf - minY) / grid, 0), (maxY - minY) / grid);
    const cellX = minX + Math.floor(gx) * grid;
    const cellY = minY + Math.floor(gy) * grid;
    const tx = gx - Math.floor(gx);
    const ty = gy - Math.floor(gy);
    const read = (x, y) => {
        let v = heights[`${x},${y}`];
        if (v === undefined) {
            for (const [dx, dy] of [[0, 0], [grid, 0], [-grid, 0], [0, grid], [0, -grid]]) {
                v = heights[`${x + dx},${y + dy}`];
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
function buildCourse(layout) {
    const multi = selected.length > 1;
    const layoutSlug = slug(layout.name || layout.id);
    const id = multi ? `${baseId}-${layoutSlug}` : baseId;
    if (!/^[a-z0-9][a-z0-9_-]{0,47}$/.test(id)) { console.error(`layout '${layout.name}' derives an unsafe course id '${id}'`); process.exit(1); }
    const name = (multi ? `${doc.name || baseId} (${layout.name || layout.id})` : (doc.name || baseId)).slice(0, 64);

    const teeItems = (doc.items || []).filter((i) => i.type === 'tee' && (!layout.tee || !i.level || i.level === layout.tee));
    const basketItems = (doc.items || []).filter((i) => i.type === 'basket' && (!layout.pin || !i.position || i.position === layout.pin));

    const courseHoles = [];
    for (const hole of holes) {
        const tee = teeItems.find((i) => i.holeId === hole.id);
        const basket = basketItems.find((i) => i.holeId === hole.id);
        if (!tee || !basket) {
            console.warn(`layout ${layout.name || layout.id}: hole ${hole.number} has no ${layout.tee}/${layout.pin} tee/basket pair; skipped`);
            continue;
        }
        // Playing distance along the hole's own line: tee, dogleg turns, basket.
        const line = [tee, ...(Array.isArray(hole.doglegs) ? hole.doglegs : []), basket];
        let playingM = 0;
        for (let i = 0; i + 1 < line.length; i++) {
            playingM += Math.hypot(line[i + 1].x - line[i].x, line[i + 1].y - line[i].y) * FT;
        }
        const par = Number.isFinite(hole.par) && hole.par >= 1 && hole.par <= 8 ? Math.round(hole.par) : 3;
        courseHoles.push({
            par,
            lengthMeters: Math.min(Math.max(Math.round(playingM), 1), 2000),
            shotLimit: 0,
            pinVariant: 'Default',
            teeVariant: 'Default',
            teeYawDegrees: 0,
            basketYawDegrees: 0,
            teeEnabled: false,
            cardEnabled: false,
            basketEnabled: true,
            obZones: [],
            mapTeePosition: { x: round2(tee.x * FT), y: round2(heightAt(tee.x, tee.y)), z: round2(tee.y * FT) },
            mapBasketPosition: { x: round2(basket.x * FT), y: round2(heightAt(basket.x, basket.y)), z: round2(basket.y * FT) },
        });
    }
    if (courseHoles.length < 1 || courseHoles.length > 18) {
        console.error(`layout ${layout.name || layout.id}: ${courseHoles.length} paired holes; a course needs 1-18`);
        process.exit(1);
    }

    return {
        schemaVersion: 2,
        id,
        name,
        baseCourse,
        baseLayout: '',
        description: (argValue('--description')
            || `Generated from GlideLine Studio document '${doc.name || doc.id}' v${doc.version}, layout ${layout.name || layout.id} (tee ${layout.tee}, pin ${layout.pin}).`).slice(0, 500),
        courseCardImage: '',
        holes: courseHoles,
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

const outDir = path.resolve(argValue('--out') || path.join(repo, '_sandbox/studio-courses'));
fs.mkdirSync(outDir, { recursive: true });

const emitted = [];
for (const layout of selected) {
    const course = buildCourse(layout);
    const file = path.join(outDir, `${course.id}.json`);
    fs.writeFileSync(file, JSON.stringify(course, null, 2) + '\n');
    emitted.push({ courseId: course.id, name: course.name, layoutId: layout.id, file: path.basename(file), holes: course.holes.length });
    console.log(`${course.id}.json: ${course.holes.length} holes, layout ${layout.name || layout.id} (tee ${layout.tee}, pin ${layout.pin})`);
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