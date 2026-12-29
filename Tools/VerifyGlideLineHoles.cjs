// Validates an installed Course Studio course package against the GlideLine Studio document it was
// converted from, hole by hole. Everything expected is recomputed from the document itself (grid
// heights bilinear-sampled the way Studio's terrainGrid does), so this checks the conversion rather
// than trusting either side's stored numbers.
//
// Usage: node Tools/VerifyGlideLineHoles.cjs <courseDocument.json> <installedCourse.json> [trees.json] [--log <bepInExLog>] [--layout <id|name>] [--layout-file <file>]
// With --log, the loader's own "Placed hole N ..." lines (the transforms the game's tee pad and
// basket objects ended at in game) are compared against the document as well, so placement in the
// running game is verified hole by hole, not just the stored package numbers.
// --layout validates a non-active Studio layout (by id or name); multi-layout map files carry one
// course record per layout over the same document.
// Hole numbers fall back to document order when the document carries none (Dellwood), and trees
// inside a clearTrees hole's fairway corridor are expected to be absent, as gen-unity-data drops
// them. Heights are read over Studio's bed under the water (UnitySceneBuild/waterBed.cjs), the same
// carve the data generator and the course JSON apply. With --layout-file the hole plan says which
// holes the course plays and which Studio hole each game hole comes from, so the played hole set and
// its order are checked too. Exit code 1 on any mismatch beyond tolerance.
const fs = require('fs');
const path = require('path');
const { waterPolygons, withWaterBeds, pointInPolygon, distanceToPath, bedDepthFt, LIFT_FT, WATER_ANCHOR_FT, SHORE_FT } = require('./UnitySceneBuild/waterBed.cjs');

const FT = 0.3048;
const POS_TOL_M = 0.02;   // positions are stored rounded to centimetres
const HEIGHT_TOL_M = 0.05; // heights come from bilinear sampling on both sides
const DIST_TOL_M = 0.05;

const argv = process.argv.slice(2);
const logIdx = argv.indexOf('--log');
const logPath = logIdx >= 0 ? argv[logIdx + 1] : null;
const layoutIdx = argv.indexOf('--layout');
const layoutArg = layoutIdx >= 0 ? argv[layoutIdx + 1] : null;
const layoutFileIdx = argv.indexOf('--layout-file');
const layoutFilePath = layoutFileIdx >= 0 ? argv[layoutFileIdx + 1] : null;
const positional = argv.filter((a, i) => !a.startsWith('--')
    && !(logIdx >= 0 && i === logIdx + 1)
    && !(layoutIdx >= 0 && i === layoutIdx + 1)
    && !(layoutFileIdx >= 0 && i === layoutFileIdx + 1));
const [docPath, coursePath, treesPath] = positional;
if (!docPath || !coursePath) {
  console.error('usage: node Tools/VerifyGlideLineHoles.cjs <courseDocument.json> <installedCourse.json> [trees.json] [--log <bepInExLog>]');
  process.exit(2);
}

const doc = JSON.parse(fs.readFileSync(docPath, 'utf8'));
const course = JSON.parse(fs.readFileSync(coursePath, 'utf8'));
const installedPlan = layoutFilePath ? JSON.parse(fs.readFileSync(layoutFilePath, 'utf8')) : null;

const grid = doc.gridSize;
let heights = doc.terrainHeights || {};
let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
for (const key of Object.keys(heights)) {
  const [x, y] = key.split(',').map(Number);
  if (x < minX) minX = x; if (x > maxX) maxX = x;
  if (y < minY) minY = y; if (y > maxY) maxY = y;
}

// Studio's bed under the water (lib/waterBed), the same carve gen-unity-data and gen-course-json
// apply: a tee or basket drawn over water stands on the bed, not on the survey's guess under it.
const sampledFt = (xf, yf) => {
  const gx = Math.min(Math.max((xf - minX) / grid, 0), (maxX - minX) / grid);
  const gy = Math.min(Math.max((yf - minY) / grid, 0), (maxY - minY) / grid);
  const cellX = minX + Math.floor(gx) * grid;
  const cellY = minY + Math.floor(gy) * grid;
  const tx = gx - Math.floor(gx);
  const ty = gy - Math.floor(gy);
  const read = (x, y) => heights[`${x},${y}`] ?? 0;
  return (read(cellX, cellY) * (1 - tx) * (1 - ty) + read(cellX + grid, cellY) * tx * (1 - ty)
    + read(cellX, cellY + grid) * (1 - tx) * ty + read(cellX + grid, cellY + grid) * tx * ty);
};
const waterBedResult = withWaterBeds(heights, grid, { minX, maxX, minY, maxY }, waterPolygons(doc), sampledFt);
heights = waterBedResult.heights;
const waterBeds = waterBedResult.beds;
const bedEdges = waterBeds.map((b) => [...b.points, b.points[0]]);
// The whole map is shifted down by the datum offset (the sheet level at the water point
// nearest hole 2's tee, minus WATER_ANCHOR_FT), matching gen-unity-data. The datum
// target is WATER_DROP_FT below the anchor plane, set on the Manager's Import page and
// passed through ImportStudioCourse.ps1, so the check reads the same datum the build used.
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

// Studio's terrainGrid.heightAt: bilinear over the plan grid, clamped at the edges.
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
  return h;
}

const plannedLayout = installedPlan && installedPlan.installedCourse
  ? (installedPlan.layouts || []).find((l) => l.id === layoutArg || l.name === layoutArg) : null;
const layout = (layoutArg && (doc.layouts || []).find((l) => l.id === layoutArg || l.name === layoutArg))
  || plannedLayout
  || (doc.layouts || []).find((l) => l.id === doc.activeLayout) || (doc.layouts || [])[0];
if (!layout) { console.error('document has no layouts'); process.exit(1); }
if (layoutArg && !doc.layouts.some((l) => l.id === layoutArg || l.name === layoutArg) && !plannedLayout) {
  console.error(`document has no layout '${layoutArg}'`); process.exit(2);
}

// A merged course's layout entries carry per-hole overrides over the base holes; match each entry
// to its document layout by the slug the generator derives from the layout name.
const mergedLayouts = Array.isArray(course.layouts) && course.layouts.length ? course.layouts : null;
const slugOf = (s) => String(s || '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 40) || 'course';
const courseLayoutFor = (docLayout) => mergedLayouts && mergedLayouts.find((entry) =>
  (installedPlan && installedPlan.installedCourse
    ? entry.id === docLayout.id || String(entry.name || '') === String(docLayout.name || '')
    : entry.id === slugOf(docLayout.name || docLayout.id) || String(entry.name || '').toLowerCase() === String(docLayout.name || docLayout.id).toLowerCase()));
if (mergedLayouts && !(installedPlan && installedPlan.installedCourse) && !courseLayoutFor(layout)) {
  console.error(`the course does not carry layout '${layout.name || layout.id}'; it declares ${mergedLayouts.map((l) => l.name || l.id).join(', ')}`); process.exit(2);
}

// Hole order: the document's numbers when every hole carries one, document order otherwise. The
// fallback numbers are assigned here so every message and the in-game log check share them.
const docHoles = doc.holes || [];
const holes = (docHoles.every((h) => Number.isFinite(h.number))
  ? [...docHoles].sort((a, b) => a.number - b.number)
  : docHoles).map((h, index) => (Number.isFinite(h.number) ? h : { ...h, number: index + 1 }));
const items = doc.items || [];
// A merged course's base holes are its DEFAULT entry's document layout (the generator uses the
// document's active layout); --layout then picks which variant layout to check on top of it.
const docLayoutById = (entry) => installedPlan && installedPlan.installedCourse
  ? (installedPlan.layouts || []).find((l) => l.id === entry.id || l.name === entry.name)
  : (doc.layouts || []).find((l) =>
    slugOf(l.name || l.id) === entry.id || String(l.name || l.id).toLowerCase() === String(entry.name || '').toLowerCase());
const baseCourseEntry = mergedLayouts && (mergedLayouts.find((entry) => entry.default === true) || mergedLayouts[0]);
const baseDocLayout = mergedLayouts ? docLayoutById(baseCourseEntry) : layout;
if (mergedLayouts && !baseDocLayout) {
  console.error(`the course's default layout '${baseCourseEntry.id}' matches no document layout`); process.exit(2);
}
const teeOf = (holeId) => items.find((i) => i.type === 'tee' && i.holeId === holeId && String(i.level || '').toLowerCase() === String(baseDocLayout.tee || '').toLowerCase());
const basketOf = (holeId) => items.find((i) => i.type === 'basket' && i.holeId === holeId && String(i.position || '').toLowerCase() === String(baseDocLayout.pin || '').toLowerCase());
// A hole plan may name the tee and pin in either case; Studio writes levels lower case and pins upper.
const teeFor = (holeId, level) => items.find((i) => i.type === 'tee' && i.holeId === holeId && (!level || !i.level || String(i.level).toLowerCase() === String(level).toLowerCase()));
const basketFor = (holeId, pin) => items.find((i) => i.type === 'basket'
  && (i.holeId === holeId || (Array.isArray(i.alsoHoles) && i.alsoHoles.includes(holeId)))
  && (!pin || !i.position || String(i.position).toLowerCase() === String(pin).toLowerCase()));

// The hole plan (Tools/CourseLayouts.cjs schemaVersion 2): which Studio hole each game hole plays,
// with the tee, pin and par it plays. A version 1 file names no Studio hole, so the document's own
// order stays the course.
const holesByNumber = new Map(holes.map((h) => [h.number, h]));
const holePlan = installedPlan;
const LEVEL_TO_PAD = { white: 'Default', default: 'Default', blue: 'Blue', red: 'Red', gold: 'Yellow', yellow: 'Yellow', black: 'Black' };
const variantForPad = (pad) => LEVEL_TO_PAD[String(pad || '').toLowerCase()] || '';
const variantForPin = (pin) => ({ a: 'Default', b: 'Blue', c: 'Red', d: 'Yellow', e: 'Black' })[String(pin || '').toLowerCase()] || '';
const planSchema = holePlan ? (Number(holePlan.schemaVersion) || 1) : 1;
// Every plan carries its selected pad and pin. Version 1 keeps hole-order/fallback rules, not
// the old habit of moving geometry while leaving White/A behind.
const carryVariants = true;
const planEntries = holePlan ? (holePlan.layouts || []).map((entry) => ({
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
    par: Number.isFinite(sel.par) ? Math.round(sel.par) : null,
    pad: String(sel.pad || '').toLowerCase(),
    pinVariant: String(sel.pinVariant || '').toLowerCase(),
    length: Number.isFinite(sel.length) ? Math.round(sel.length) : null,
  })).filter((row) => Number.isInteger(row.pos) && row.pos >= 1),
})) : [];
function planEntryFor(docLayout, options = {}) {
  if (!holePlan) return null;
  if (!docLayout) return planEntries.find((e) => e.id === holePlan.defaultLayout) || planEntries[0] || null;
  if (holePlan.installedCourse) {
    return planEntries.find((e) => e.id === docLayout.id || e.name === docLayout.name) || null;
  }
  const own = planEntries.find((e) => e.id === docLayout.id)
    || planEntries.find((e) => e.name === docLayout.name)
    || planEntries.find((e) => slugOf(e.id || e.name) === slugOf(docLayout.name || docLayout.id));
  // A plan that covers only the course's default layout says nothing about the other layouts: their
  // overrides are checked against the document, not against the default layout's rows.
  if (own) return own;
  return options.allowDefault ? (planEntries.find((e) => e.id === holePlan.defaultLayout) || planEntries[0] || null) : null;
}

// The holes the course plays, in game order. With a version 2 plan that is the plan's rows - which
// may be fewer holes than the document carries, and may name any Studio hole for each - otherwise it
// is the document's holes the base layout pairs, exactly as before.
const basePlanEntry = planEntryFor(baseDocLayout, { allowDefault: true });
const mapped = planSchema >= 2 && basePlanEntry && Number.isInteger(basePlanEntry.holeCount);
const played = [];
const planProblems = [];
if (mapped) {
  for (let pos = 1; pos <= basePlanEntry.holeCount; pos++) {
    const row = basePlanEntry.rows.find((r) => r.pos === pos) || { pos, source: pos, tee: '', pin: '', par: null, pad: '', pinVariant: '', length: null };
    const hole = holesByNumber.get(row.source);
    if (!hole) { planProblems.push(`hole plan: game hole ${pos} names Studio hole ${row.source}, which the document does not carry`); continue; }
    played.push({
      pos,
      hole,
      tee: row.tee || basePlanEntry.tee || baseDocLayout.tee,
      pin: row.pin || basePlanEntry.pin || baseDocLayout.pin,
      par: row.par,
      pad: row.pad || '',
      pinVariant: row.pinVariant || '',
      length: row.length ?? null,
      named: Boolean(row.tee || row.pin),
    });
  }
}
else {
  holes.filter((h) => teeOf(h.id) && basketOf(h.id)).forEach((hole, index) => {
    played.push({ pos: index + 1, hole, tee: baseDocLayout.tee, pin: baseDocLayout.pin, par: null, named: false });
  });
}
// Holes the document carries that this course does not play, reported rather than failed: a trimmed
// round is a choice, not an error.
const unplayedHoles = holes.length - played.length;
const pairedHoles = holes.filter((h) => teeOf(h.id) && basketOf(h.id));
const unpairedHoles = holes.length - pairedHoles.length;

const installed = course.holes || [];
let failures = 0;
const note = (msg) => { console.log(`FAIL ${msg}`); failures++; };
for (const problem of planProblems) note(problem);

console.log(`document: ${doc.name} layout=${baseDocLayout.id} tee=${baseDocLayout.tee} pin=${baseDocLayout.pin} holes=${pairedHoles.length}${unpairedHoles ? ` of ${holes.length} (${unpairedHoles} without a ${baseDocLayout.tee}/${baseDocLayout.pin} pair)` : ''}${holesNumberedNote(docHoles)}`);
if (holePlan) {
  console.log(`hole plan: ${path.basename(layoutFilePath)} v${planSchema}`
    + (mapped ? ` plays ${played.length} hole(s) (${basePlanEntry.name || basePlanEntry.id})${unplayedHoles ? `, ${unplayedHoles} document hole(s) unplayed` : ''}`
        : `: no hole mapping in this version - the document's order is the course`));
}
function holesNumberedNote(list) { return list.every((h) => Number.isFinite(h.number)) ? '' : ' (holes numbered by document order)'; }
console.log(`package:  ${course.name || coursePath} holes=${installed.length} id=${course.id || '?'}`);

if (installed.length !== played.length)
  note(`hole count: ${mapped ? `the hole plan plays ${played.length}` : `the document pairs ${played.length}`}, package ${installed.length}`);

// World bounds vs the plan canvas, in metres.
if (course.mapWorldBounds) {
  const b = course.mapWorldBounds;
  const w = (maxX - minX) * FT, l = (maxY - minY) * FT;
  if (Math.abs((b.maxX ?? b.x + b.width ?? 0) - w) > 0.5 || Math.abs((b.maxZ ?? b.z + b.length ?? 0) - l) > 0.5)
    note(`world bounds ${JSON.stringify(b)} vs plan ${(maxX - minX)}x${(maxY - minY)} ft = ${w.toFixed(2)}x${l.toFixed(2)} m`);
  else console.log(`bounds ok: ${w.toFixed(2)} x ${l.toFixed(2)} m`);
}

played.forEach((entry) => {
  const hole = entry.hole;
  const got = installed[entry.pos - 1];
  if (!got) { note(`hole ${entry.pos} (Studio hole ${hole.number}): missing from package`); return; }
  const tee = teeFor(hole.id, entry.tee);
  const basket = basketFor(hole.id, entry.pin);
  if (!tee) { note(`hole ${entry.pos} (Studio hole ${hole.number}): no ${entry.tee} tee item for ${hole.id}`); return; }
  if (!basket) { note(`hole ${entry.pos} (Studio hole ${hole.number}): no ${entry.pin} basket item for ${hole.id}`); return; }
  if (entry.par !== null && got.par !== entry.par) note(`hole ${entry.pos}: par ${got.par}, the hole plan says ${entry.par}`);
  if (carryVariants) {
    const expectedTeeVariant = variantForPad(entry.pad || entry.tee);
    const expectedPinVariant = entry.pinVariant ? variantForPin(entry.pinVariant) : variantForPin(entry.pin);
    if (expectedTeeVariant && got.teeVariant !== expectedTeeVariant)
      note(`hole ${entry.pos}: tee pad ${got.teeVariant}, expected ${expectedTeeVariant}`);
    if (expectedPinVariant && got.pinVariant !== expectedPinVariant)
      note(`hole ${entry.pos}: pin ${got.pinVariant}, expected ${expectedPinVariant}`);
  }
  if (mapped && entry.length !== null && got.lengthMeters !== entry.length)
    note(`hole ${entry.pos}: length ${got.lengthMeters}, the hole plan says ${entry.length}`);

  const expTee = { x: tee.x * FT, z: tee.y * FT, y: heightAt(tee.x, tee.y) * FT };
  const expBasket = { x: basket.x * FT, z: basket.y * FT, y: heightAt(basket.x, basket.y) * FT };
  const gotTee = got.mapTeePosition, gotBasket = got.mapBasketPosition;
  if (!gotTee || !gotBasket) { note(`hole ${hole.number}: package has no map tee/basket position`); return; }

  const dTee = Math.hypot(gotTee.x - expTee.x, gotTee.z - expTee.z);
  const dBasket = Math.hypot(gotBasket.x - expBasket.x, gotBasket.z - expBasket.z);
  const hTee = Math.abs(gotTee.y - expTee.y);
  const hBasket = Math.abs(gotBasket.y - expBasket.y);
  const docDist = Math.hypot(basket.x - tee.x, basket.y - tee.y) * FT;
  const gotDist = Math.hypot(gotBasket.x - gotTee.x, gotBasket.z - gotTee.z);
  const dDist = Math.abs(docDist - gotDist);

  const bad = [];
  if (dTee > POS_TOL_M) bad.push(`tee plan offset ${dTee.toFixed(3)} m`);
  if (dBasket > POS_TOL_M) bad.push(`basket plan offset ${dBasket.toFixed(3)} m`);
  if (hTee > HEIGHT_TOL_M) bad.push(`tee height off ${hTee.toFixed(3)} m (doc ${expTee.y.toFixed(2)}, pkg ${gotTee.y.toFixed(2)})`);
  if (hBasket > HEIGHT_TOL_M) bad.push(`basket height off ${hBasket.toFixed(3)} m (doc ${expBasket.y.toFixed(2)}, pkg ${gotBasket.y.toFixed(2)})`);
  if (dDist > DIST_TOL_M) bad.push(`length off ${dDist.toFixed(3)} m (doc ${docDist.toFixed(2)}, pkg ${gotDist.toFixed(2)})`);
  if (bad.length) note(`hole ${entry.pos}${entry.pos !== hole.number ? ` (Studio hole ${hole.number})` : ''} (${hole.id}): ${bad.join('; ')}`);
  else console.log(`hole ${String(entry.pos).padStart(2)}${entry.pos !== hole.number ? ` from Studio hole ${String(hole.number).padStart(2)}` : ''} ok: tee (${expTee.x.toFixed(2)}, ${expTee.z.toFixed(2)}, h ${expTee.y.toFixed(2)}) basket (${expBasket.x.toFixed(2)}, ${expBasket.z.toFixed(2)}, h ${expBasket.y.toFixed(2)}) length ${docDist.toFixed(1)} m par ${got.par ?? '?'}`);
});

// Merged-course variants: every layout entry the course declares (--layout's pick only, when
// given) must match the document holes it overrides, and holes the document gives no pad of that
// colour must stay unoverridden so the loader plays their base (white) tee.
if (mergedLayouts) {
  const wantLayout = layoutArg
    ? ((doc.layouts || []).find((l) => l.id === layoutArg || l.name === layoutArg) || plannedLayout)
    : null;
  for (const entry of mergedLayouts) {
    if (entry === baseCourseEntry) continue;
    const docLayout = docLayoutById(entry);
    if (!docLayout) { note(`layout '${entry.id}' matches no document layout`); continue; }
    if (wantLayout && docLayout !== wantLayout) continue;
    const overrides = new Map();
    for (const o of entry.holes || []) {
      if (overrides.has(o.hole)) { note(`layout ${entry.id}: overrides hole ${o.hole} twice`); continue; }
      overrides.set(o.hole, o);
    }
    // A hole plan may give this layout its own Studio hole, tee, pin and par per game hole; without
    // one the layout's uniform tee is checked on every hole the course plays.
    const variantPlanEntry = planEntryFor(docLayout, { allowDefault: false });
    const variantRows = planSchema >= 2 && variantPlanEntry && Number.isInteger(variantPlanEntry.holeCount) ? variantPlanEntry.rows : null;
    if (variantRows && variantPlanEntry.holeCount !== played.length)
      note(`layout ${entry.id}: the hole plan plays ${variantPlanEntry.holeCount} holes, the course has ${played.length}`);
    let checked = 0;
    played.forEach((frame) => {
      const row = variantRows ? variantRows.find((r) => r.pos === frame.pos) : null;
      const teeLevel = (row && row.tee) || (variantPlanEntry && variantPlanEntry.tee) || docLayout.tee;
      const pinPos = (row && row.pin) || (variantPlanEntry && variantPlanEntry.pin) || docLayout.pin;
      const override = overrides.get(frame.pos);
      if (row && !holesByNumber.has(row.source)) {
        note(`layout ${entry.id} hole ${frame.pos}: the hole plan names Studio hole ${row.source}, which the document does not carry`);
        return;
      }
      const sourceHole = row && Number.isFinite(row.source) ? holesByNumber.get(row.source) : null;
      const hole = sourceHole || frame.hole;
      const where = `hole ${frame.pos}${frame.pos !== hole.number ? ` (Studio hole ${hole.number})` : ''}`;
      const tee = teeFor(hole.id, teeLevel);
      const basket = basketFor(hole.id, pinPos);
      if (!tee || !basket) {
        if (row && (row.tee || row.pin)) note(`layout ${entry.id} ${where}: the document has no ${teeLevel}/${pinPos} tee and basket for it`);
        else if (override) note(`layout ${entry.id} ${where}: overrides a hole the document has no ${teeLevel}/${pinPos} pair for; it must keep the base tee`);
        return;
      }
      if (!override) { note(`layout ${entry.id} ${where}: the document has a ${teeLevel} tee but the layout does not override it`); return; }
      const bad = [];
      const gotTee = override.mapTeePosition;
      if (!gotTee) bad.push('override has no mapTeePosition');
      else {
        const dTee = Math.hypot(gotTee.x - tee.x * FT, gotTee.z - tee.y * FT);
        if (dTee > POS_TOL_M) bad.push(`tee plan offset ${dTee.toFixed(3)} m`);
      }
      // The generator only overrides the basket when the pin moves, so a missing mapBasketPosition
      // must mean the document's basket sits on the base hole's basket.
      const baseBasket = installed[frame.pos - 1] && installed[frame.pos - 1].mapBasketPosition;
      const gotBasket = override.mapBasketPosition || baseBasket;
      if (!gotBasket) bad.push('override has no mapBasketPosition and the base hole has none');
      else {
        const dBasket = Math.hypot(gotBasket.x - basket.x * FT, gotBasket.z - basket.y * FT);
        if (dBasket > POS_TOL_M) bad.push(`basket plan offset ${dBasket.toFixed(3)} m`);
      }
      if (Number.isFinite(override.lengthMeters)) {
        const line = [tee, ...(Array.isArray(hole.doglegs) ? hole.doglegs : []), basket];
        let playingM = 0;
        for (let i = 0; i + 1 < line.length; i++) playingM += Math.hypot(line[i + 1].x - line[i].x, line[i + 1].y - line[i].y) * FT;
        const documentLength = Math.min(Math.max(Math.round(playingM), 1), 2000);
        const expectedLength = row && row.length !== null ? row.length : documentLength;
        if (override.lengthMeters !== expectedLength)
          bad.push(`lengthMeters ${override.lengthMeters} vs the hole plan/document ${expectedLength}`);
      }
      const baseHole = installed[frame.pos - 1] || {};
      const effectivePar = override.par ?? baseHole.par;
      if (row && row.par !== null && effectivePar !== row.par) bad.push(`par ${effectivePar} vs the hole plan's ${row.par}`);
      if (carryVariants) {
        const expectedTeeVariant = variantForPad((row && row.pad) || teeLevel);
        const expectedPinVariant = row && row.pinVariant ? variantForPin(row.pinVariant) : variantForPin(pinPos);
        const effectiveTeeVariant = override.teeVariant ?? baseHole.teeVariant;
        const effectivePinVariant = override.pinVariant ?? baseHole.pinVariant;
        if (expectedTeeVariant && effectiveTeeVariant !== expectedTeeVariant)
          bad.push(`tee pad ${effectiveTeeVariant} vs expected ${expectedTeeVariant}`);
        if (expectedPinVariant && effectivePinVariant !== expectedPinVariant)
          bad.push(`pin ${effectivePinVariant} vs expected ${expectedPinVariant}`);
      }
      if (bad.length) note(`layout ${entry.id} ${where}: ${bad.join('; ')}`);
      else checked++;
    });
    for (const holeNumber of overrides.keys())
      if (holeNumber < 1 || holeNumber > played.length)
        note(`layout ${entry.id}: override for hole ${holeNumber} outside the course's ${played.length} holes`);
    console.log(`layout ${entry.id} (${docLayout.name || docLayout.id}, tee ${docLayout.tee}, pin ${docLayout.pin}): ${checked} override hole(s) match the document`);
  }
}

// Trees, when a trees sidecar is given: same plan positions, in metres. Tree-type items inside a
// clearTrees hole's fairway corridor are expected absent - gen-unity-data drops them, so the
// document side of this comparison drops them the same way.
if (treesPath) {
  const segDist = (px, py, ax, ay, bx, by) => {
    const dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
    let t = len2 > 0 ? ((px - ax) * dx + (py - ay) * dy) / len2 : 0;
    t = Math.min(Math.max(t, 0), 1);
    return Math.hypot(px - (ax + t * dx), py - (ay + t * dy));
  };
  // The corridor follows the hole the course plays, at the tee and pin the plan picked: an unplayed
  // hole clears nothing, because the world does not carry it.
  const inClearedCorridor = (item) => played.some((entry) => {
    const hole = entry.hole;
    if (!hole.clearTrees || hole.fairway === false) return false;
    const width = Number(hole.fairwayWidth);
    if (!Number.isFinite(width) || width <= 0) return false;
    const t = teeFor(hole.id, entry.tee), b = basketFor(hole.id, entry.pin);
    if (!t || !b) return false;
    const line = [t, ...(Array.isArray(hole.doglegs) ? hole.doglegs : []), b];
    for (let i = 0; i + 1 < line.length; i++) {
      if (segDist(item.x, item.y, line[i].x, line[i].y, line[i + 1].x, line[i + 1].y) <= width / 2) return true;
    }
    return false;
  });
  const treesDoc = (doc.items || []).filter((i) => i.type === 'tree' && !inClearedCorridor(i));
  const treesJson = JSON.parse(fs.readFileSync(treesPath, 'utf8')).trees || [];
  // The sidecar carries the document's drawn trees first and the export's measured/forest
  // trees appended after them, so it is allowed to hold more trees than the document; fewer
  // would mean drawn trees went missing, which is the mismatch worth failing on.
  if (treesJson.length < treesDoc.length)
    note(`tree count: document ${treesDoc.length}, sidecar ${treesJson.length}`);
  else if (treesJson.length !== treesDoc.length)
    console.log(`tree count: document ${treesDoc.length}, sidecar ${treesJson.length} (${treesJson.length - treesDoc.length} measured/forest trees from the export appended)`);
  let worst = 0, worstAt = -1;
  const n = Math.min(treesJson.length, treesDoc.length);
  for (let i = 0; i < n; i++) {
    const d = Math.hypot(treesJson[i].x - treesDoc[i].x * FT, treesJson[i].z - treesDoc[i].y * FT);
    if (d > worst) { worst = d; worstAt = i; }
  }
  if (worst > 0.02) note(`tree ${worstAt} plan offset ${worst.toFixed(3)} m`);
  else console.log(`trees ok: ${treesDoc.length} trees, worst plan offset ${worst.toFixed(4)} m`);
}

// Water: the bundle's water-manifest.json lists the draped surfaces the loader registers, in the
// scene frame the holes are placed in - the loader mirrors hole X about the world bounds centre, and
// gen-unity-data mirrors the ground the same way, so both sides of this comparison mirror together.
// Two things are reported per hole: how far the nearest draped water sits from the tee and basket,
// and how far the nearest water the DOCUMENT draws sits from them. A hole whose document river the
// drape failed to reach is a conversion defect - it is the "the water is missing here" report - so
// that mismatch fails; a hole with no water near it in the document is the course as drawn, and is
// reported, not failed.
const WATER_NEAR_M = 60;      // how close a player would call water "near" a hole
const WATER_SLACK_M = 6;      // the drape outline sits half a ribbon width off the document line
function distToRing(pts, x, y) {
  let d = Infinity;
  for (let i = 0; i < pts.length; i++) {
    const a = pts[i], b = pts[(i + 1) % pts.length];
    const dx = b[0] - a[0], dy = b[1] - a[1];
    const len2 = dx * dx + dy * dy;
    const t = len2 > 0 ? Math.min(Math.max(((x - a[0]) * dx + (y - a[1]) * dy) / len2, 0), 1) : 0;
    d = Math.min(d, Math.hypot(x - (a[0] + t * dx), y - (a[1] + t * dy)));
  }
  return d;
}
// A drawn stream/river is an open centreline: closing it into a ring would enclose the whole bend
// it snakes around and report water "inside" a line.
function distToPath(pts, x, y) {
  let d = Infinity;
  for (let i = 0; i + 1 < pts.length; i++) {
    const a = pts[i], b = pts[i + 1];
    const dx = b[0] - a[0], dy = b[1] - a[1];
    const len2 = dx * dx + dy * dy;
    const t = len2 > 0 ? Math.min(Math.max(((x - a[0]) * dx + (y - a[1]) * dy) / len2, 0), 1) : 0;
    d = Math.min(d, Math.hypot(x - (a[0] + t * dx), y - (a[1] + t * dy)));
  }
  return d;
}
function insideRing(pts, x, y) {
  let inside = false;
  for (let i = 0, j = pts.length - 1; i < pts.length; j = i++) {
    const xi = pts[i][0], yi = pts[i][1], xj = pts[j][0], yj = pts[j][1];
    if ((yi > y) !== (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
  }
  return inside;
}
// The loader mirrors hole X about the centre of mapWorldBounds; a package without bounds (a
// generated fixture) mirrors about the plan's own width, which is what gen-unity-data does when the
// canvas starts at x 0.
const worldBounds = course.mapWorldBounds || {};
const boundsMinX = worldBounds.minX ?? 0;
const boundsMaxX = worldBounds.maxX ?? (maxX - minX) * FT;
const mirrorX = (x) => boundsMinX + boundsMaxX - x;
const docWater = [];   // closed polygons (drawn water areas)
const docWaterLines = [];   // open centrelines (drawn stream/river lines)
for (const item of items) {
  const kind = String(item.kind || '').toLowerCase();
  if (item.type === 'area' && kind === 'water' && Array.isArray(item.points) && item.points.length >= 3)
    docWater.push(item.points.map((p) => [mirrorX(p.x * FT), p.y * FT]));
  else if (item.type === 'line' && ['stream', 'river', 'water'].includes(kind) && Array.isArray(item.points) && item.points.length >= 2)
    docWaterLines.push(item.points.map((p) => [mirrorX(p.x * FT), p.y * FT]));
}

const bundlePath = course.mapScene && course.mapScene.bundlePath;
const bundleCandidates = bundlePath ? [
  path.resolve(path.dirname(coursePath), '..', bundlePath),
  path.resolve(process.cwd(), bundlePath),
] : [];
const bundleExists = bundleCandidates.some((p) => fs.existsSync(p));
const manifestCandidates = bundleCandidates.map((p) => path.join(path.dirname(p), 'water-manifest.json'));
manifestCandidates.push(path.join(path.dirname(coursePath), 'water-manifest.json'));
const manifestPath = manifestCandidates.find((p) => fs.existsSync(p));

if (docWater.length + docWaterLines.length && !manifestPath) {
  // A staged bundle must carry its outlines; a document generated but never built (the fixture
  // path, an import that skipped the Unity stage) only gets the warning.
  if (bundleExists) note(`water: the document draws ${docWater.length + docWaterLines.length} water item(s) but no water-manifest.json sits beside the bundle - the draped surfaces and outline OB were never staged`);
  else console.log(`water: the document draws ${docWater.length + docWaterLines.length} water item(s); no built bundle here, so no draped outlines to check`);
} else if (!manifestPath) {
  console.log('water: the document draws no water areas or streams, and the bundle carries no water manifest');
} else {
  const manifest = JSON.parse(fs.readFileSync(manifestPath, 'utf8'));
  const entries = manifest.surfaces || [];
  const surfaces = entries.map((s) => s.outline).filter((o) => Array.isArray(o) && o.length >= 3);
  console.log(`water: ${surfaces.length} draped surface(s) from ${manifestPath}`);
  if (!surfaces.length) note(`water: ${manifestPath} carries no usable outlines`);
  // Depth is the point of the bed: water that lies flat on the surveyed ground is an outline, not a
  // hazard. Studio shelves the bed at least 0.5 ft (6 in) under its level inside the outline, so a
  // surface that never reaches that depth, or averages under it, is a bed that was never carved.
  const SIX_INCHES_FT = 0.5;
  for (const s of surfaces.length ? entries : []) {
    if (!Array.isArray(s.outline) || s.outline.length < 3) continue;
    const depth = Array.isArray(s.depthFt) ? s.depthFt : null;
    const bed = Array.isArray(s.outlineDepthFt) ? s.outlineDepthFt : null;
    const mean = Number.isFinite(s.outlineDepthMeanFt) ? s.outlineDepthMeanFt : null;
    if (!depth && !bed) { note(`water '${s.name}': the manifest carries no depth, so the surface is a flat drape over the survey`); continue; }
    console.log(`water '${s.name}': depth ${depth ? `${depth[0].toFixed(2)}..${depth[1].toFixed(2)} ft` : '?'}${bed ? `, inside the outline ${bed[0].toFixed(2)}..${bed[1].toFixed(2)} ft${mean !== null ? `, mean ${mean.toFixed(2)} ft` : ''}` : ''}`);
    if (bed && mean !== null && mean < SIX_INCHES_FT) note(`water '${s.name}': averages ${mean.toFixed(2)} ft deep inside the outline, under the ${SIX_INCHES_FT} ft bed a player reads as water`);
    if (bed && bed[1] < SIX_INCHES_FT) note(`water '${s.name}': nowhere deeper than ${bed[1].toFixed(2)} ft inside the outline, under the ${SIX_INCHES_FT} ft bed a player reads as water`);
  }
  const nearest = (x, z) => {
    let d = Infinity;
    for (const ring of docWater) d = Math.min(d, insideRing(ring, x, z) ? 0 : distToRing(ring, x, z));
    for (const line of docWaterLines) d = Math.min(d, distToPath(line, x, z));
    return d;
  };
  const nearestDrape = (x, z) => {
    let d = Infinity;
    for (const ring of surfaces) d = Math.min(d, insideRing(ring, x, z) ? 0 : distToRing(ring, x, z));
    return d;
  };
  const fmt = (v) => v === Infinity ? 'none' : `${v.toFixed(1)} m`;
  let holesWithWater = 0;
  pairedHoles.forEach((hole, index) => {
    const got = installed[index];
    if (!got || !got.mapTeePosition || !got.mapBasketPosition) return;
    const tee = { x: mirrorX(got.mapTeePosition.x), z: got.mapTeePosition.z };
    const basket = { x: mirrorX(got.mapBasketPosition.x), z: got.mapBasketPosition.z };
    for (const [at, p] of [['tee', tee], ['basket', basket]]) {
      const drape = nearestDrape(p.x, p.z);
      const doc = nearest(p.x, p.z);
      if (doc !== Infinity && drape > doc + WATER_SLACK_M)
        note(`hole ${hole.number} ${at}: the document draws water ${fmt(doc)} away but the nearest draped surface is ${fmt(drape)} away - the drape missed it`);
    }
    const near = nearestDrape(tee.x, tee.z);
    const nearBasket = nearestDrape(basket.x, basket.z);
    if (Math.min(near, nearBasket) <= WATER_NEAR_M) {
      holesWithWater++;
      console.log(`hole ${String(hole.number).padStart(2)} water: tee ${fmt(near)}, basket ${fmt(nearBasket)} (document ${fmt(Math.min(nearest(tee.x, tee.z), nearest(basket.x, basket.z)))})`);
    }
  });
  console.log(`water reach: ${holesWithWater} of ${pairedHoles.length} hole(s) have a draped surface within ${WATER_NEAR_M} m`);
}

// In-game placement: the loader logs the transforms it left the game's tee pad and basket at.
if (logPath) {
  const text = fs.readFileSync(logPath, 'utf8').replace(/\0/g, '');
  const placed = new Map();
  const re = /Placed hole (\d+) of '([^']+)': tee=\(([-\d.]+), ([-\d.]+), ([-\d.]+)\) basket=\(([-\d.]+), ([-\d.]+), ([-\d.]+)\) length=(\d+)m par=(\d+)\./g;
  let m;
  while ((m = re.exec(text))) placed.set(Number(m[1]), { tee: [ +m[3], +m[4], +m[5] ], basket: [ +m[6], +m[7], +m[8] ], length: +m[9] });
  console.log(`in-game placement log: ${placed.size} hole(s) from ${logPath}`);
  // The loader's lines name the hole the game plays, so they are matched against the hole plan's
  // positions: a remapped course reports the Studio hole behind each game hole.
  played.forEach((entry) => {
    const got = placed.get(entry.pos);
    if (!got) { note(`hole ${entry.pos}: no in-game placement line in the log`); return; }
    const tee = teeFor(entry.hole.id, entry.tee), basket = basketFor(entry.hole.id, entry.pin);
    if (!tee || !basket) return;
    const expTee = { x: tee.x * FT, z: tee.y * FT, y: heightAt(tee.x, tee.y) * FT };
    const expBasket = { x: basket.x * FT, z: basket.y * FT, y: heightAt(basket.x, basket.y) * FT };
    const dTee = Math.hypot(got.tee[0] - expTee.x, got.tee[2] - expTee.z);
    const dBasket = Math.hypot(got.basket[0] - expBasket.x, got.basket[2] - expBasket.z);
    const hTee = Math.abs(got.tee[1] - expTee.y);
    const hBasket = Math.abs(got.basket[1] - expBasket.y);
    const bad = [];
    if (dTee > POS_TOL_M) bad.push(`tee plan offset ${dTee.toFixed(3)} m`);
    if (dBasket > POS_TOL_M) bad.push(`basket plan offset ${dBasket.toFixed(3)} m`);
    if (hTee > HEIGHT_TOL_M) bad.push(`tee height off ${hTee.toFixed(3)} m`);
    if (hBasket > HEIGHT_TOL_M) bad.push(`basket height off ${hBasket.toFixed(3)} m`);
    if (bad.length) note(`hole ${entry.pos}${entry.pos !== entry.hole.number ? ` (Studio hole ${entry.hole.number})` : ''} in game: ${bad.join('; ')}`);
    else console.log(`hole ${String(entry.pos).padStart(2)}${entry.pos !== entry.hole.number ? ` from Studio hole ${String(entry.hole.number).padStart(2)}` : ''} in game ok: tee (${got.tee.map((v) => v.toFixed(2)).join(', ')}) basket (${got.basket.map((v) => v.toFixed(2)).join(', ')})`);
  });
}

if (failures) { console.log(`VALIDATION FAILED: ${failures} hole/tree mismatch(es)`); process.exit(1); }
console.log('VALIDATION PASSED: every hole and the trees match the GlideLine document.');