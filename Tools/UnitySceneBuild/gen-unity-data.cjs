// Generates Unity-ready data from the GlideLine "Thunder Hollow" course document:
//   Assets/Data/terrain.json   - 257x257 heightmap (metres), size, height range
//   Assets/Data/trees.json     - tree list (metres, Studio-tinted colours, type, rotation)
//   Assets/Data/ground.json    - ground-bake inputs: plan bounds, area polygons with the colours
//                                Studio fills them with, path/road lines, and the document's
//                                painted ground squares (one texel per painted square, as Studio)
//   Assets/Data/scenery.json   - structure footprints (metres, wall/roof colours, heights) and
//                                amenity marks, for the scenery pass
//   Assets/Data/rocks.json     - rock items (metres, mirrored, Studio's stone kind and seed)
// Hole pairing reads the active layout's tee level and pin position, falls back to document order
// when holes carry no `number`, and honours each hole's `clearTrees` flag by dropping tree items
// inside its fairway corridor (data-side; the builder and the runtime manifest follow trees.json).
// With --layout-file the hole plan says which holes the world carries and which Studio hole each one
// is, so a trimmed course builds a trimmed world.
//   Assets/Data/background.jpg - the document's embedded site photo, decoded (Studio drapes it on
//                                the terrain; the Unity bake samples it as the ground albedo)
// Coordinate mapping: GlideLine x (east, ft) -> Unity x (m); GlideLine y (south, ft) -> Unity z (m).
const fs = require('fs');
const path = require('path');

// Usage: node gen-unity-data.cjs [courseDocument.json] [outputDirectory]
const DOC = process.argv[2] || 'G:/work/git/DiscGolfMasters_CourseStudio/maps/thunder-hollow.dgcourse (1).json';
const OUT = process.argv[3] || 'G:/work/git/DiscGolfMasters_CourseStudio/_sandbox/thunder-unity/Assets/Data';
const FT = 0.3048;
const { waterPolygons, withWaterBeds, pointInPolygon, distanceToPath, bedDepthFt, REACH_FT, LIFT_FT, SHORE_FT, BED_MIN_FT, WATER_ANCHOR_FT, WATER_BLEND_FT } = require('./waterBed.cjs');

const doc = JSON.parse(fs.readFileSync(DOC, 'utf8'));
const grid = doc.gridSize; // 13 ft
const canvasW = doc.canvas.width;   // 2002 ft
const canvasH = doc.canvas.height;  // 1794 ft
const heights = doc.terrainHeights || {};
const style = doc.style || {};
// Studio's water (lib/waterBed): the bed carved under each outline replaces the surveyed heights,
// which the survey cannot see under water. sampleFt reads this, so the heightmap, the ground bake,
// the tree heights and the hole heights all sit on the bed the way Studio's view does.
let survey = heights;

// Collect grid extents
let xs = [], ys = [];
for (const k of Object.keys(heights)) {
  const [x, y] = k.split(',').map(Number);
  xs.push(x); ys.push(y);
}
const minX = Math.min(...xs), maxX = Math.max(...xs);
// Studio's 3D world is the mirror image of the canvas mapping about X: placing scene content with
// the canvas chirality renders hole 1 backwards (trees on the left, basket around the left corner).
// Mirror x for all scene-side content; hole JSON positions stay document-direct for the validator.
const mirrorX = (xf) => (minX + maxX) - xf;
const minY = Math.min(...ys), maxY = Math.max(...ys);
console.log(`grid x ${minX}..${maxX} (${xs.length} cols), y ${minY}..${maxY} (${ys.length} rows), spacing ${grid}`);

function sampleFt(xf, yf) {
  // bilinear over the 13 ft grid; clamp at edges; missing corner -> nearest available
  const gx = Math.min(Math.max((xf - minX) / grid, 0), (maxX - minX) / grid);
  const gy = Math.min(Math.max((yf - minY) / grid, 0), (maxY - minY) / grid);
  const x0 = minX + Math.floor(gx) * grid;
  const y0 = minY + Math.floor(gy) * grid;
  const tx = gx - Math.floor(gx);
  const ty = gy - Math.floor(gy);
  const cell = (x, y) => {
    const v = survey[`${x},${y}`];
    if (v !== undefined) return v;
    // fall back to nearest existing cell
    for (const [dx, dy] of [[0,0],[grid,0],[-grid,0],[0,grid],[0,-grid],[grid,grid],[-grid,-grid]]) {
      const w = heights[`${x+dx},${y+dy}`];
      if (w !== undefined) return w;
    }
    return 0;
  };
  const h00 = cell(x0, y0), h10 = cell(x0 + grid, y0), h01 = cell(x0, y0 + grid), h11 = cell(x0 + grid, y0 + grid);
  return h00 * (1 - tx) * (1 - ty) + h10 * tx * (1 - ty) + h01 * (1 - tx) * ty + h11 * tx * ty;
}

// ---- Water: Studio's level and bed, before anything reads the ground ----
// The document's water areas, plus every stream/river/water line as a ribbon of a channel width.
// Levels come from the survey as it was (the banks are outside the outline); the bed then pushes the
// ground inside each outline down under that level, so the water has depth instead of lying as a skin
// on surveyed ground that the survey guessed at.
const waterBedResult = withWaterBeds(survey, grid, { minX, maxX, minY, maxY }, waterPolygons(doc), sampleFt);
const waterBeds = waterBedResult.beds;
survey = waterBedResult.heights;
console.log(`water: ${waterBeds.length} outline(s) (${waterBeds.map((b) => `${b.source} ${b.flows ? 'river' : 'still'}${b.uniform !== null ? ` level ${b.uniform.toFixed(1)} ft` : ''}, bed ${b.carved} cells`).join('; ')})`);
// Studio grows no tree in water (CourseView's "where no tree stands, whatever the survey found").
const inWaterCanvas = (xf, yf) => waterBeds.some((b) => pointInPolygon({ x: xf, y: yf }, b.points));

// ---- Terrain heightmap: 257x257 texels ----
const N = 257;
const raw = new Float64Array(N * N);
let hMin = Infinity, hMax = -Infinity;
// The bed is designed ground, so it is written at the heightmap's own resolution rather than only at
// the survey's 13 ft nodes: carving a handful of nodes leaves most of a narrow channel interpolated
// back up to the survey, and the draped sheet then sits over ground that is not below the water's
// level - the thin-strip report. Every texel inside an outline gets its shelf, floored.
//
// The texels just outside an outline are carved to lie a little under the water's level too. Dellwood
// read on 2026-12-26: the sheet was placed exactly where the map draws it, its Lit material drew fine,
// and the game's water graph drew nothing over the same mesh - the graph is depth-based, so a sheet the
// opaque ground mesh still stands over is discarded. The heightmap is ~3.8 ft per texel and Dellwood's
// channel is ~6 ft wide, so the outline alone leaves the mesh interpolated back up at the sheet's edge;
// texels within two texel steps of the outline are kept BED_MIN_FT under the level. The survey beyond
// that is left alone, so the banks rise out of the water as they do in Studio.
const bedEdges = waterBeds.map((b) => [...b.points, b.points[0]]);
const texelStepFt = Math.max((maxX - minX) / (N - 1), (maxY - minY) / (N - 1));
const shorePadFt = texelStepFt;
// The game's water shader graph paints a sheet near the plane its own water sits at (about y 0), not
// at any height: Knoch Knolls' river, which sits near y 0, reads as reflective water, while Dellwood's
// channel written at the survey's height (5.8 m at hole 2) reads as nothing over the same mesh that its
// Lit material painted, and the same channel lowered to about y 0.2 m painted again. Read in game on
// 2026-12-26. So each surface is brought down to that plane locally: the ground around an outline is
// lowered to match, fading out over WATER_BLEND_FT, and the surface's own banks and level are lowered
// by the same amount. Relative shape, the albedo bake and everything sitting on the ground follow.
// The game's water shader graph paints a sheet near the plane its own water sits at (about y 0), not at
// any height: Knoch Knolls' river, which sits near y 0, reads as reflective water, while Dellwood's
// channel written at the survey's height (5.8 m at hole 2) reads as nothing over the same mesh that its
// Lit material painted, and the same channel brought down to about y 0 painted again. Read in game on
// 2026-12-26. So each surface is brought down to that plane locally: the ground around an outline is
// lowered to match, fading out over WATER_BLEND_FT, and the surface's own banks and level are lowered
// by the same amount. Relative shape, the albedo bake and everything sitting on the ground follow.
// The sheet's level at a point, in survey feet, lift included, as the scene builder will place it.
const sheetLevelFt = (bed, xf, yf) => bed.flows ? bed.level(xf, yf) + LIFT_FT : bed.uniform;
// The nearest point of an outline, so a survey bank is lowered by what the shoreline it belongs to
// needs, not by its own distance from it: the builder works a cell's level out of the nearest bank, so
// a bank blended towards its own distance would leave the sheet a couple of feet above the plane.
const nearestOnOutlineFt = (p, edges) => {
  let best = null, bestD = Infinity;
  for (let s = 0; s + 1 < edges.length; s++) {
    const a = edges[s], b = edges[s + 1];
    const vx = b.x - a.x, vy = b.y - a.y;
    const len2 = vx * vx + vy * vy;
    const t = len2 > 0 ? Math.max(0, Math.min(1, ((p.x - a.x) * vx + (p.y - a.y) * vy) / len2)) : 0;
    const qx = a.x + t * vx, qy = a.y + t * vy;
    const d = Math.hypot(p.x - qx, p.y - qy);
    if (d < bestD) { bestD = d; best = { x: qx, y: qy }; }
  }
  return best ?? p;
};
// How far this point has to come down to reach the water plane, blended across the shoreline.
const datumDropFt = (xf, yf) => {
  let drop = 0;
  for (let k = 0; k < waterBeds.length; k++) {
    const bed = waterBeds[k];
    const d = distanceToPath({ x: xf, y: yf }, bedEdges[k]);
    const w = pointInPolygon({ x: xf, y: yf }, bed.points) ? 1 : Math.max(0, 1 - d / WATER_BLEND_FT);
    if (w <= 0) continue;
    drop = Math.max(drop, Math.max(0, sheetLevelFt(bed, xf, yf) - WATER_ANCHOR_FT) * w);
  }
  return drop;
};
for (let j = 0; j < N; j++) {
  const yf = minY + (j / (N - 1)) * (maxY - minY);
  for (let i = 0; i < N; i++) {
    const xf = mirrorX(minX + (i / (N - 1)) * (maxX - minX));
    // The whole neighbourhood comes down with the surface, so the banks stay above the sheet.
    let h = sampleFt(xf, yf) - datumDropFt(xf, yf);
    for (let k = 0; k < waterBeds.length; k++) {
      const bed = waterBeds[k];
      const d = distanceToPath({ x: xf, y: yf }, bedEdges[k]);
      const sheet = sheetLevelFt(bed, xf, yf);
      if (pointInPolygon({ x: xf, y: yf }, bed.points)) {
        const floor = sheet - datumDropFt(xf, yf) - LIFT_FT - bedDepthFt(d, true, bed.flows);
        if (h > floor) h = floor;
        continue;
      }
      if (d > shorePadFt) continue;
      const floor = sheet - datumDropFt(xf, yf) - LIFT_FT - BED_MIN_FT;
      if (h > floor) h = floor;
    }
    raw[j * N + i] = h;
    if (h < hMin) hMin = h;
    if (h > hMax) hMax = h;
  }
}
const rangeFt = Math.max(hMax - hMin, 0.001);
const heightsM = Array.from(raw, v => Math.round((v - hMin) / rangeFt * 10000) / 10000); // normalized 0..1, 4 decimals
const terrain = {
  sizeX: N, sizeZ: N,
  widthMeters: Math.round((maxX - minX) * FT * 100) / 100,
  lengthMeters: Math.round((maxY - minY) * FT * 100) / 100,
  minHeightMeters: Math.round(hMin * FT * 1000) / 1000,
  maxHeightMeters: Math.round(hMax * FT * 1000) / 1000,
  heights: heightsM,
};
fs.mkdirSync(OUT, { recursive: true });
fs.writeFileSync(path.join(OUT, 'terrain.json'), JSON.stringify(terrain));
console.log(`terrain.json: ${N}x${N}, ${terrain.widthMeters} x ${terrain.lengthMeters} m, heights ${terrain.minHeightMeters}..${terrain.maxHeightMeters} m`);

// ---- Hole pairing and fairway corridors (needed before the trees: clearTrees drops them) ----
// Hole order is the document's own number when every hole carries one, and the document order
// otherwise (Dellwood's holes carry no `number`; Studio plays them in placement order, and stage
// 1b has always fallen back to it). The pairing filters to the active layout's tee level and pin
// position; the scene-side coordinates mirror about x like every other scene input.
//
// With --layout-file the hole plan decides which holes the world carries at all: a course trimmed to
// nine holes gets nine tee pads and nine fairway corridors, each on the Studio hole the plan names,
// with the tee and pin that row plays. The document's own numbers survive - the plan maps game holes
// onto them, it does not renumber the document.
const docHoles = doc.holes || [];
const holesNumbered = docHoles.length > 0 && docHoles.every((h) => Number.isFinite(h.number));
const holesSorted = holesNumbered ? [...docHoles].sort((a, b) => a.number - b.number) : docHoles;
const holesByNumber = new Map(holesSorted.map((h, i) => [Number.isFinite(h.number) ? h.number : i + 1, h]));
const activeLayout = (doc.layouts || []).find(l => l.id === doc.activeLayout) || (doc.layouts || [])[0];
const slugKey = (s) => String(s || '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40);

const layoutFileArg = process.argv.indexOf('--layout-file');
const holePlanPath = layoutFileArg >= 0 ? process.argv[layoutFileArg + 1] : null;
function readHolePlan(file) {
    let parsed;
    try { parsed = JSON.parse(fs.readFileSync(file, 'utf8')); } catch (e) { console.error(`hole plan ${file} could not be read: ${e.message}`); process.exit(2); }
    const schema = Number(parsed.schemaVersion) || 1;
    const entries = (parsed.layouts || []).map(entry => ({
        id: entry.id,
        name: entry.name || entry.id,
        tee: entry.tee || '',
        pin: entry.pin || '',
        holeCount: Number.isInteger(entry.holeCount) ? entry.holeCount : null,
        rows: Object.entries(entry.holes || {}).map(([key, sel]) => ({
            pos: Number(key),
            source: Number.isFinite(sel.source) ? Math.round(sel.source) : Number(key),
            tee: sel.tee || '',
            pin: sel.pin || '',
        })).filter(row => Number.isInteger(row.pos) && row.pos >= 1),
    }));
    // The scene carries the layout the course opens on: the file's default, else the document's.
    const chosen = entries.find(e => e.id === parsed.defaultLayout)
        || entries.find(e => activeLayout && (e.id === activeLayout.id || e.name === activeLayout.name
            || slugKey(e.id) === slugKey(activeLayout.id) || slugKey(e.name) === slugKey(activeLayout.name)))
        || entries[0];
    return { schema, entry: chosen };
}
const holePlan = holePlanPath ? readHolePlan(holePlanPath) : null;

// The holes the world plays, in the order the game plays them: position, Studio hole, tee level and
// pin. Without a plan this is the document's holes under the active layout, exactly as before.
const played = [];
if (holePlan && holePlan.schema >= 2 && holePlan.entry && Number.isInteger(holePlan.entry.holeCount)) {
    for (let pos = 1; pos <= holePlan.entry.holeCount; pos++) {
        const row = holePlan.entry.rows.find(r => r.pos === pos) || { pos, source: pos, tee: '', pin: '' };
        const hole = holesByNumber.get(row.source);
        if (!hole) { console.error(`hole plan: game hole ${pos} names Studio hole ${row.source}, which the document does not carry`); process.exit(1); }
        played.push({ pos, hole, tee: row.tee || holePlan.entry.tee || (activeLayout && activeLayout.tee) || '', pin: row.pin || holePlan.entry.pin || (activeLayout && activeLayout.pin) || '' });
    }
    console.log(`hole plan: ${played.length} holes played from ${path.basename(holePlanPath)} (${holePlan.entry.name || holePlan.entry.id})`);
} else {
    holesSorted.forEach((hole, index) => {
        played.push({ pos: Number.isFinite(hole.number) ? hole.number : index + 1, hole, tee: (activeLayout && activeLayout.tee) || '', pin: (activeLayout && activeLayout.pin) || '' });
    });
}

function teeItemFor(hole, level) {
    const want = String(level || '').toLowerCase();
    return (doc.items || []).find(i => i.type === 'tee' && i.holeId === hole.id && (!want || !i.level || String(i.level).toLowerCase() === want));
}
function basketItemFor(hole, pin) {
    const want = String(pin || '').toLowerCase();
    return (doc.items || []).find(i => i.type === 'basket' && i.holeId === hole.id && (!want || !i.position || String(i.position).toLowerCase() === want));
}
function pointSegmentDistanceFt(px, py, ax, ay, bx, by) {
  const dx = bx - ax, dy = by - ay;
  const len2 = dx * dx + dy * dy;
  let t = len2 > 0 ? ((px - ax) * dx + (py - ay) * dy) / len2 : 0;
  t = Math.min(Math.max(t, 0), 1);
  return Math.hypot(px - (ax + t * dx), py - (ay + t * dy));
}

// The corridor a hole's clearTrees flag covers: its throw line (tee, dogleg turns, basket) in
// document feet widened by half the fairway width - the same definition the builder's grass
// override uses. null when the hole does not clear trees.
function clearCorridorFt(entry) {
  const hole = entry.hole;
  if (!hole || !hole.clearTrees || hole.fairway === false) return null;
  const width = Number(hole.fairwayWidth);
  if (!Number.isFinite(width) || width <= 0) return null;
  const t = teeItemFor(hole, entry.tee);
  const b = basketItemFor(hole, entry.pin);
  if (!t || !b) return null;
  const line = [t, ...(Array.isArray(hole.doglegs) ? hole.doglegs : []), b];
  return { line, halfWidthFt: width / 2 };
}
function insideClearCorridor(item) {
  for (const entry of played) {
    const corridor = clearCorridorFt(entry);
    if (!corridor) continue;
    for (let i = 0; i + 1 < corridor.line.length; i++) {
      const a = corridor.line[i], b = corridor.line[i + 1];
      if (pointSegmentDistanceFt(item.x, item.y, a.x, a.y, b.x, b.y) <= corridor.halfWidthFt) return true;
    }
  }
  return false;
}

// ---- Trees ----
// Studio's leaf tint (three/trees' foliageTint): the map colour lifted to a real crown's lightness,
// varied a little per tree from a seed over the item id, so the Unity canopy reads like Studio's
// crowns instead of the raw dark map colour.
function parseColor(hex) {
  const m = /^#?([0-9a-f]{6})$/i.exec(hex || '');
  if (!m) return { r: 0.29, g: 0.48, b: 0.23 };
  const n = parseInt(m[1], 16);
  return { r: ((n >> 16) & 255) / 255, g: ((n >> 8) & 255) / 255, b: (n & 255) / 255 };
}
const clamp = (v, a, b) => Math.min(Math.max(v, a), b);
function rgbToHsl({ r, g, b }) {
  const max = Math.max(r, g, b), min = Math.min(r, g, b);
  let h = 0, s = 0;
  const l = (max + min) / 2;
  if (max !== min) {
    const d = max - min;
    s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
    if (max === r) h = (g - b) / d + (g < b ? 6 : 0);
    else if (max === g) h = (b - r) / d + 2;
    else h = (r - g) / d + 4;
    h /= 6;
  }
  return { h, s, l };
}
function hslToRgb({ h, s, l }) {
  if (s === 0) return { r: l, g: l, b: l };
  const q = l < 0.5 ? l * (1 + s) : l + s - l * s;
  const p = 2 * l - q;
  const f = (t) => {
    t = ((t % 1) + 1) % 1;
    if (t < 1 / 6) return p + (q - p) * 6 * t;
    if (t < 1 / 2) return q;
    if (t < 2 / 3) return p + (q - p) * (2 / 3 - t) * 6;
    return p;
  };
  return { r: f(h + 1 / 3), g: f(h), b: f(h - 1 / 3) };
}
const toHex = ({ r, g, b }) => '#' + [r, g, b].map((v) => Math.round(clamp(v, 0, 1) * 255).toString(16).padStart(2, '0')).join('');

// Studio's 3D world palette lives in the document's style.look3d: an autumn woods mix for the
// crowns and its own rough/fairway greens for the ground. The map colours (style.*) are the
// top-down layer; look3d is what the 3D view shows, so the bake and the trees take look3d.
const LOOK3D = style.look3d || {};
const TREE_MIX = (LOOK3D.treeMix && LOOK3D.treeMix.length)
  ? LOOK3D.treeMix
  : ['#7a4b26', '#8c6a24', '#6e2f20', '#80582a', '#3f4a2b', '#93782e'];
const CONIFER_MIX = ['#3f4a2b', '#2f4a33', '#3a5a3a'];

function foliageTint(color, rand) {
  const { h, s, l } = rgbToHsl(parseColor(color));
  return hslToRgb({
    h: h + (rand() - 0.5) * 0.04,
    s: clamp(s * (0.9 + rand() * 0.25), 0.22, 0.62),
    l: clamp(l * 1.3 + 0.07 + (rand() - 0.5) * 0.08, 0.2, 0.5),
  });
}

const trees = [];
const typeCounts = {};
let clearTreesDropped = 0;
let waterTreesMarked = 0;
for (const item of (doc.items || [])) {
  if (item.type !== 'tree') continue;
  // Studio grows no tree in water: the survey puts trees where it guessed at water, and a trunk
  // standing in a carved bed pokes up through the surface. The entry stays in trees.json (the
  // builder's join to the export manifest is one-to-one and in order) and carries the flag.
  const treeInWater = inWaterCanvas(item.x, item.y);
  if (treeInWater) waterTreesMarked++;
  // clearTrees is a data-side decision (the plan's Phase 4.2): a hole that clears its trees drops
  // every tree-type item - crowns and placed bushes alike - inside its fairway corridor. The
  // document keeps them; the scene, the runtime manifest and the validators all read this file,
  // so dropping here is the one place the flag takes effect.
  if (insideClearCorridor(item)) { clearTreesDropped++; continue; }
  const type = String(item.treeType || 'deciduous').toLowerCase();
  typeCounts[type] = (typeCounts[type] || 0) + 1;
  // Studio's per-tree seed over the item id (three/trees' create3dTree)
  const seed = [...String(item.id || '')].reduce((acc, ch) => (acc * 31 + ch.charCodeAt(0)) >>> 0, 7);
  // Callers invoke rand() with no argument (foliageTint and the look3d mix pick both do), so the
  // tick advances itself; an explicit index still works for callers that pass one.
  let randTick = 0;
  const rand = (i) => {
    const k = i === undefined ? randTick++ : i;
    const x = Math.sin(seed * 0.0001 + k * 12.9898) * 43758.5453;
    return x - Math.floor(x);
  };
  trees.push({
    x: Math.round(item.x * FT * 100) / 100,
    z: Math.round(item.y * FT * 100) / 100,
    height: Math.round((item.height || 30) * FT * 100) / 100,
    radius: Math.round((item.radius || 10) * FT * 100) / 100,
    color: (() => {
      // Studio's own autumn mix, as named by the document's look3d treeMix; the tint steps are
      // Studio's foliageTint and run in the builder, so no extra blend or tint happens here.
      return (type === 'conifer' || type === 'evergreen')
        ? CONIFER_MIX[Math.floor(rand() * CONIFER_MIX.length)]
        : TREE_MIX[Math.floor(rand() * TREE_MIX.length)];
    })(),
    type,
    rotY: Math.round((item.rotation || 0) * 10) / 10,
    inWater: treeInWater,
  });
}
// The export's measured and woods-grown trees - the ones Studio grows from the survey and fills
// its true woods with, which the drawn items never carried. The builder's join is
// manifest.trees[i] <-> trees.json[i], one-to-one and in order, so these come straight off the
// same manifest the builder reads: feet to metres like everything else, appended after the drawn
// trees in both files, in the manifest's own order. Exports without src tags (version-1 style)
// contribute nothing, so an old manifest leaves trees.json exactly as it was.
// argv[4] is the manifest path only when it was given one: ImportGlideLineAssets.cjs passes
// '--course-id <id>' after the two positional args, so argv[4] can be that flag, and reading
// it as a path finds nothing and silently drops the forest.
const MANIFEST = process.argv[4] && !process.argv[4].startsWith('--')
  ? process.argv[4]
  : path.join(path.resolve(OUT), '..', '..', 'studio-tree-export', 'manifest.json');
let forestAdded = 0;
if (fs.existsSync(MANIFEST)) {
  const manifest = JSON.parse(fs.readFileSync(MANIFEST, 'utf8'));
  const shapeType = { broadleaf: 'deciduous', conifer: 'conifer', bush: 'bush' };
  for (const t of (manifest.trees || [])) {
    if (!t.src || t.src === 'drawn') continue;
    const exportInWater = inWaterCanvas(t.x, t.y);
    if (exportInWater) waterTreesMarked++;
    const proto = (manifest.protos || [])[t.p] || {};
    const type = shapeType[proto.shape] || 'deciduous';
    typeCounts[type] = (typeCounts[type] || 0) + 1;
    trees.push({
      x: Math.round(t.x * FT * 100) / 100,
      z: Math.round(t.y * FT * 100) / 100,
      height: Math.round(t.h * FT * 100) / 100,
      // The crown's own radius from the export's spread, so the colliders and any non-export
      // fallback shape match the tree that is actually drawn.
      radius: Math.round(Math.max(0.2, (t.h * (t.sx || 1)) / 2) * FT * 100) / 100,
      color: t.tint ? '#' + t.tint : '#7a4b26',
      type,
      rotY: 0,
      inWater: exportInWater,
    });
    forestAdded++;
  }
} else {
  console.log(`trees: no manifest at ${MANIFEST}; measured/woods trees not added`);
}
fs.writeFileSync(path.join(OUT, 'trees.json'), JSON.stringify({ trees }));
console.log(`trees.json: ${trees.length} trees (${forestAdded} measured/woods from the export), types ${JSON.stringify(typeCounts)}${clearTreesDropped ? `, ${clearTreesDropped} dropped by clearTrees` : ''}${waterTreesMarked ? `, ${waterTreesMarked} flagged as standing in water` : ''}`);

// ---- Ground bake inputs ----
// Area colours: Studio's per-kind defaults (constants' AREA_KINDS) with the course style's own
// colours over the kinds it names. Fill alphas are Studio's own, so the bake reads like the studio.
const AREA_DEFAULTS = {
  ob:        { color: '#ef4444', fill: 0.22 },
  hazard:    { color: '#eab308', fill: 0.2 },
  casual:    { color: '#3b82f6', fill: 0.2 },
  water:     { color: '#2b8fd6', fill: 0.55 },
  fairway:   { color: '#8fd16a', fill: 0.35 },
  green:     { color: '#b7ec8a', fill: 0.4 },
  woods:     { color: '#2f5d34', fill: 0.45 },
  rough:     { color: '#a8a35a', fill: 0.3 },
  nogo:      { color: '#7c3aed', fill: 0.22 },
  parking:   { color: '#6b7280', fill: 0.5 },
  building:  { color: '#a8a29e', fill: 0.7 },
  field:     { color: '#6aa84f', fill: 0.5 },
  sand:      { color: '#d9c48f', fill: 0.5 },
  rock:      { color: '#9a948a', fill: 0.6 },
};
// The ground keeps the map's own colours: Studio drapes the painted top-down map over the 3D
// ground (ground.ts: painted ?? photo), and the painted map is this style's palette - the same
// colours gl-reference.bmp was rendered with. look3d colours the 3D objects (trees, structures).
const STYLE_AREA = { fairway: style.fairway, rough: style.rough, ob: style.ob, hazard: style.hazard, water: style.water };
const LINE_DEFAULTS = {
  path:   { color: style.path || '#c8a06a', width: 5 },
  road:   { color: '#6b7280', width: 22 },
  stream: { color: '#2b8fd6', width: 6 },
  // walk lines have no width in Studio (a dashed map line); the bake skips them
};
// Studio draws a stream as a map LINE whose width is the width of the drawn stroke, not the width of
// the water body it stands for; lib/waterBed floors a stream ribbon at a channel width (the constant
// is there, shared with the top-down renderer). Streams are water, not paths: the scene builder
// drapes water surfaces and cuts water OB from water areas only, so every stream/water/river line is
// carried as a ribbon polygon - without this a map whose river is drawn as a line (Knoch Knolls)
// gets no water at all once the path bake stops drawing streams as walking paths.
const pt = (p) => ({ x: mirrorX(p.x), y: p.y });
const areas = [];
const lines = [];
for (const item of (doc.items || [])) {
  if (item.type === 'area' && Array.isArray(item.points) && item.points.length >= 3) {
    // Water areas are carried below, with the level and bed Studio worked out for them.
    if ((item.kind || '').toLowerCase() === 'water') continue;
    const def = AREA_DEFAULTS[item.kind] || { color: '#888888', fill: 0.3 };
    const color = STYLE_AREA[item.kind] || def.color;
    areas.push({ kind: item.kind, color, alpha: def.fill, points: item.points.map(pt) });
  } else if (item.type === 'line' && Array.isArray(item.points) && item.points.length >= 2) {
    const def = LINE_DEFAULTS[item.kind];
    if (!def) continue;
    const width = item.width ?? def.width;
    if (width <= 0) continue;
    lines.push({ kind: item.kind, color: def.color, widthFt: width, points: item.points.map(pt) });
  }
}
// Every water outline, area or ribbon, carries the level the builder drapes its surface at:
// still water one level all over, a river the lowest bank within reach lifted a little. A river also
// carries its banks, from the survey before the bed was carved, so the builder can work the level out
// again without reading the bed as if it were a bank. uniformLevelFt for a river is its lowest bank,
// used only where no bank is nearby.
const waterColor = (STYLE_AREA && STYLE_AREA.water) || AREA_DEFAULTS.water.color;
for (let wi = 0; wi < waterBeds.length; wi++) {
  const bed = waterBeds[wi];
  const edges = bedEdges[wi];
  areas.push({
    kind: 'water',
    color: waterColor,
    alpha: AREA_DEFAULTS.water.fill,
    points: bed.points.map(pt),
    flowing: bed.flows,
    // The level comes down with the ground it sits on, so the sheet rests near the plane the game's
    // water graph paints (see datumDropFt above). A river's uniform level is the fallback used where
    // no bank is nearby, so it takes the deepest drop along the outline.
    uniformLevelFt: Math.round((bed.uniform !== null ? bed.uniform : Math.min(...bed.banks.map((b) => b.h)) + LIFT_FT
      - Math.max(...bed.points.map((p) => datumDropFt(p.x, p.y)))) * 100) / 100,
    reachFt: REACH_FT,
    liftFt: LIFT_FT,
    shoreFt: SHORE_FT,
    // Studio's shore band: the wet mask runs SHORE_FT past the drawn outline and stops where the ground
    // rises out of the water. Narrowing it to 0 (tried on 2026-12-26) broke the drape into isolated 1 m
    // quads along the bank - a handful of single water tiles at Knoch Knolls, and nothing continuous at
    // Dellwood - because a 6 ft drawn stroke spans less than two grid cells. The bed is still carved
    // inside the outline only, so the band stays shallow and the banks still rise out of it.
    banks: bed.flows ? bed.banks.map((b) => {
      const shore = nearestOnOutlineFt(b, edges);
      const drop = Math.max(0, sheetLevelFt(bed, shore.x, shore.y) - WATER_ANCHOR_FT);
      return { x: Math.round(mirrorX(b.x) * 100) / 100, y: Math.round(b.y * 100) / 100, h: Math.round((b.h - drop) * 100) / 100 };
    }) : [],
  });
}
// Painted ground squares: one texel per painted square, as Studio's ground paint. The document's
// groundPaint is a map of "<grid x>,<grid y>" keys; values may be a colour or { color }.
const paint = [];
const gp = doc.groundPaint || {};
for (const [key, value] of Object.entries(gp)) {
  const [x, y] = key.split(',').map(Number);
  const color = typeof value === 'string' ? value : value && value.color;
  if (Number.isFinite(x) && Number.isFinite(y) && color) paint.push({ x: mirrorX(x), y, sizeFt: grid, color });
}
// ---- Background photo ----
let hasPhoto = false;
if (typeof doc.background === 'string' && doc.background.startsWith('data:image/jpeg;base64,')) {
  fs.writeFileSync(path.join(OUT, 'background.jpg'), Buffer.from(doc.background.slice('data:image/jpeg;base64,'.length), 'base64'));
  hasPhoto = true;
  console.log(`background.jpg: ${fs.statSync(path.join(OUT, 'background.jpg')).size} bytes`);
}

const ground = {
  minXFt: minX, minYFt: minY, maxXFt: maxX, maxYFt: maxY,
  canvasWft: canvasW, canvasHft: canvasH,
  photo: hasPhoto,
  areas, lines, paint,
};
fs.writeFileSync(path.join(OUT, 'ground.json'), JSON.stringify(ground));
console.log(`ground.json: ${areas.length} areas, ${lines.length} lines, ${paint.length} painted squares`);

// ---- Scenery ----
// Structures carry their footprint, height and Studio's wall/roof colours; amenities are marks with
// Studio's own prop sizes (three/courseModels' createAmenity, feet). Visual only: the document
// implies no colliders for them, and none are built.
const structures = [];
const amenities = [];
for (const item of (doc.items || [])) {
  if (item.type === 'structure' && Array.isArray(item.points) && item.points.length >= 3) {
    structures.push({
      kind: item.kind || 'building',
      roof: item.roof || 'flat',
      heightM: Math.round((item.height || 10) * FT * 100) / 100,
      roofColor: item.roofColor || '#57534e',
      wallColor: item.wallColor || '#d6d3d1',
      points: item.points.map((p) => ({ x: Math.round(mirrorX(p.x) * FT * 100) / 100, z: Math.round(p.y * FT * 100) / 100 })),
    });
  } else if (item.type === 'amenity') {
    amenities.push({
      kind: item.kind || 'sign',
      x: Math.round(mirrorX(item.x) * FT * 100) / 100,
      z: Math.round(item.y * FT * 100) / 100,
      rotY: Math.round(-(item.rotation || 0) * 10) / 10,
    });
  }
}
fs.writeFileSync(path.join(OUT, 'scenery.json'), JSON.stringify({ structures, amenities }));
console.log(`scenery.json: ${structures.length} structures, ${amenities.length} amenities`);

// ---- Tee furniture inputs: Studio draws a tee pad and a HOLE sign at every tee ----
// Hole order must follow the document's hole numbers when they exist (the order the course package
// and the validator use), and the document order otherwise - never the order tee items happen to
// appear in items[], which put every pad on the wrong hole.
const teeHoles = [];
played.forEach((entry) => {
  const h = entry.hole;
  const holeNumber = entry.pos;
  const t = teeItemFor(h, entry.tee);
  const b = basketItemFor(h, entry.pin);
  if (!t || !b) { console.warn(`holes.json: hole ${holeNumber} has no ${entry.tee}/${entry.pin} tee/basket pair`); return; }
  const dx = (b.x - t.x) * FT, dz = (b.y - t.y) * FT;
  const tee = {
    holeNumber,
    holeId: h.id,
    x: Math.round(mirrorX(t.x) * FT * 100) / 100,
    z: Math.round(t.y * FT * 100) / 100,
    yaw: Math.round(-Math.atan2(dx, dz) * 180 / Math.PI * 10) / 10,
    basket: {
      x: Math.round(mirrorX(b.x) * FT * 100) / 100,
      z: Math.round(b.y * FT * 100) / 100,
    },
    clearTrees: !!h.clearTrees,
  };
  // Fairway corridor: the document's throw line - tee, dogleg turns, then basket, in scene
  // metres - with its full width in feet. The builder overrides the tall grass region and the
  // underbrush along this line; trees and explicitly placed bushes stay. Same definition the
  // layout converter uses: the line widened by half the fairway width.
  const fairwayWidth = Number(h.fairwayWidth);
  if (h.fairway !== false && Number.isFinite(fairwayWidth) && fairwayWidth > 0) {
    const line = [t, ...(Array.isArray(h.doglegs) ? h.doglegs : []), b];
    tee.fairway = {
      widthFt: fairwayWidth,
      points: line.map((p) => ({ x: Math.round(mirrorX(p.x) * FT * 100) / 100, z: Math.round(p.y * FT * 100) / 100 })),
    };
  }
  teeHoles.push(tee);
});
fs.writeFileSync(path.join(OUT, 'holes.json'), JSON.stringify({
  layout: activeLayout ? { id: activeLayout.id, name: activeLayout.name, tee: activeLayout.tee, pin: activeLayout.pin } : null,
  // The plan this world was built from, when one was given: the scene carries only these holes.
  holePlan: holePlanPath ? path.basename(holePlanPath) : null,
  holes: teeHoles,
}));
console.log(`holes.json: ${teeHoles.length} tees${activeLayout ? ` (layout ${activeLayout.name || activeLayout.id})` : ''}`);

// ---- Rocks ----
// Studio's rock items (boulder/block scans) in scene metres, mirrored like every other scene
// input. The builder builds them from the Studio rock scans under Assets/Data/rocks; courses
// without rock items simply write an empty list.
const rocks = [];
for (const item of (doc.items || [])) {
  if (item.type !== 'rock') continue;
  rocks.push({
    kind: item.kind || 'boulder',
    stone: item.stone || '',
    x: Math.round(mirrorX(item.x) * FT * 100) / 100,
    z: Math.round(item.y * FT * 100) / 100,
    rotY: Math.round((item.rotation || 0) * 10) / 10,
    lengthM: Math.round((item.length || 3) * FT * 100) / 100,
    widthM: Math.round((item.width || 2.5) * FT * 100) / 100,
    heightM: Math.round((item.height || 2) * FT * 100) / 100,
    seed: Number.isFinite(item.seed) ? item.seed : 0,
  });
}
fs.writeFileSync(path.join(OUT, 'rocks.json'), JSON.stringify({ rocks }));
console.log(`rocks.json: ${rocks.length} rocks`);

// ---- course-build.json ----
// The Unity builder's per-course configuration (plans/glideline-any-course-import.md, Phase 2):
// the course id is the GameObject prefix and the owned Assets/ folder, the sun comes from the
// document's own style block, and the mirror axis is the x mirror every validator proves. Pass
// --course-id to name the build (Thunder Hollow re-imports use ThunderHollow); without it the
// slugged document name decides.
const courseIdArg = (() => { const i = process.argv.indexOf('--course-id'); return i > 0 && process.argv[i + 1] ? process.argv[i + 1] : null; })();
const courseId = courseIdArg || String(doc.name || doc.id || 'course').toLowerCase().replace(/[^a-z0-9]+/g, '').slice(0, 24) || 'Course';
const sunAngle = Number.isFinite(style.sunAngle) ? style.sunAngle
  : (Number.isFinite(LOOK3D.sunFrom) ? LOOK3D.sunFrom : 250);
const sunHeight = Number.isFinite(style.sunHeight) ? style.sunHeight : 80;
fs.writeFileSync(path.join(OUT, 'course-build.json'), JSON.stringify({
  courseId,
  sceneId: courseId,
  sunAzimuthDegrees: sunAngle,
  sunElevationDegrees: sunHeight,
  mirrorAxis: 'x',
}, null, 2) + '\n');
console.log(`course-build.json: ${courseId}, sun ${sunAngle}/${sunHeight}, mirror x`);

// sanity: tee/basket heights for the world layout (informational)
console.log(`holes: ${docHoles.length}`);