// Validates an installed Course Studio course package against the GlideLine Studio document it was
// converted from, hole by hole. Everything expected is recomputed from the document itself (grid
// heights bilinear-sampled the way Studio's terrainGrid does), so this checks the conversion rather
// than trusting either side's stored numbers.
//
// Usage: node Tools/VerifyGlideLineHoles.cjs <courseDocument.json> <installedCourse.json> [trees.json] [--log <bepInExLog>]
// With --log, the loader's own "Placed hole N ..." lines (the transforms the game's tee pad and
// basket objects ended at in game) are compared against the document as well, so placement in the
// running game is verified hole by hole, not just the stored package numbers.
// Exit code 1 on any mismatch beyond tolerance.
const fs = require('fs');

const FT = 0.3048;
const POS_TOL_M = 0.02;   // positions are stored rounded to centimetres
const HEIGHT_TOL_M = 0.05; // heights come from bilinear sampling on both sides
const DIST_TOL_M = 0.05;

const argv = process.argv.slice(2);
const logIdx = argv.indexOf('--log');
const logPath = logIdx >= 0 ? argv[logIdx + 1] : null;
const positional = argv.filter((a, i) => !a.startsWith('--') && !(logIdx >= 0 && i === logIdx + 1));
const [docPath, coursePath, treesPath] = positional;
if (!docPath || !coursePath) {
  console.error('usage: node Tools/VerifyGlideLineHoles.cjs <courseDocument.json> <installedCourse.json> [trees.json] [--log <bepInExLog>]');
  process.exit(2);
}

const doc = JSON.parse(fs.readFileSync(docPath, 'utf8'));
const course = JSON.parse(fs.readFileSync(coursePath, 'utf8'));

const grid = doc.gridSize;
const heights = doc.terrainHeights || {};
let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
for (const key of Object.keys(heights)) {
  const [x, y] = key.split(',').map(Number);
  if (x < minX) minX = x; if (x > maxX) maxX = x;
  if (y < minY) minY = y; if (y > maxY) maxY = y;
}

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
  return h00 * (1 - tx) * (1 - ty) + h10 * tx * (1 - ty) + h01 * (1 - tx) * ty + h11 * tx * ty;
}

const layout = doc.layouts.find((l) => l.id === doc.activeLayout) || doc.layouts[0];
if (!layout) { console.error('document has no layouts'); process.exit(1); }

const holes = [...(doc.holes || [])].sort((a, b) => a.number - b.number);
const items = doc.items || [];
const teeOf = (holeId) => items.find((i) => i.type === 'tee' && i.holeId === holeId && i.level === layout.tee);
const basketOf = (holeId) => items.find((i) => i.type === 'basket' && i.holeId === holeId && i.position === layout.pin);

const installed = course.holes || [];
let failures = 0;
const note = (msg) => { console.log(`FAIL ${msg}`); failures++; };

console.log(`document: ${doc.name} layout=${layout.id} tee=${layout.tee} pin=${layout.pin} holes=${holes.length}`);
console.log(`package:  ${course.name || coursePath} holes=${installed.length} id=${course.id || '?'}`);

if (installed.length !== holes.length)
  note(`hole count: document ${holes.length}, package ${installed.length}`);

// World bounds vs the plan canvas, in metres.
if (course.mapWorldBounds) {
  const b = course.mapWorldBounds;
  const w = (maxX - minX) * FT, l = (maxY - minY) * FT;
  if (Math.abs((b.maxX ?? b.x + b.width ?? 0) - w) > 0.5 || Math.abs((b.maxZ ?? b.z + b.length ?? 0) - l) > 0.5)
    note(`world bounds ${JSON.stringify(b)} vs plan ${(maxX - minX)}x${(maxY - minY)} ft = ${w.toFixed(2)}x${l.toFixed(2)} m`);
  else console.log(`bounds ok: ${w.toFixed(2)} x ${l.toFixed(2)} m`);
}

holes.forEach((hole, index) => {
  const got = installed[index];
  if (!got) { note(`hole ${hole.number}: missing from package`); return; }
  const tee = teeOf(hole.id);
  const basket = basketOf(hole.id);
  if (!tee) { note(`hole ${hole.number}: no ${layout.tee} tee item for ${hole.id}`); return; }
  if (!basket) { note(`hole ${hole.number}: no ${layout.pin} basket item for ${hole.id}`); return; }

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
  if (bad.length) note(`hole ${hole.number} (${hole.id}): ${bad.join('; ')}`);
  else console.log(`hole ${String(hole.number).padStart(2)} ok: tee (${expTee.x.toFixed(2)}, ${expTee.z.toFixed(2)}, h ${expTee.y.toFixed(2)}) basket (${expBasket.x.toFixed(2)}, ${expBasket.z.toFixed(2)}, h ${expBasket.y.toFixed(2)}) length ${docDist.toFixed(1)} m par ${got.par ?? '?'}`);
});

// Trees, when a trees sidecar is given: same plan positions, in metres.
if (treesPath) {
  const treesDoc = (doc.items || []).filter((i) => i.type === 'tree');
  const treesJson = JSON.parse(fs.readFileSync(treesPath, 'utf8')).trees || [];
  if (treesJson.length !== treesDoc.length)
    note(`tree count: document ${treesDoc.length}, sidecar ${treesJson.length}`);
  let worst = 0, worstAt = -1;
  const n = Math.min(treesJson.length, treesDoc.length);
  for (let i = 0; i < n; i++) {
    const d = Math.hypot(treesJson[i].x - treesDoc[i].x * FT, treesJson[i].z - treesDoc[i].y * FT);
    if (d > worst) { worst = d; worstAt = i; }
  }
  if (worst > 0.02) note(`tree ${worstAt} plan offset ${worst.toFixed(3)} m`);
  else console.log(`trees ok: ${treesDoc.length} trees, worst plan offset ${worst.toFixed(4)} m`);
}

// In-game placement: the loader logs the transforms it left the game's tee pad and basket at.
if (logPath) {
  const text = fs.readFileSync(logPath, 'utf8').replace(/\0/g, '');
  const placed = new Map();
  const re = /Placed hole (\d+) of '([^']+)': tee=\(([-\d.]+), ([-\d.]+), ([-\d.]+)\) basket=\(([-\d.]+), ([-\d.]+), ([-\d.]+)\) length=(\d+)m par=(\d+)\./g;
  let m;
  while ((m = re.exec(text))) placed.set(Number(m[1]), { tee: [ +m[3], +m[4], +m[5] ], basket: [ +m[6], +m[7], +m[8] ], length: +m[9] });
  console.log(`in-game placement log: ${placed.size} hole(s) from ${logPath}`);
  holes.forEach((hole) => {
    const got = placed.get(hole.number);
    if (!got) { note(`hole ${hole.number}: no in-game placement line in the log`); return; }
    const tee = teeOf(hole.id), basket = basketOf(hole.id);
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
    if (bad.length) note(`hole ${hole.number} in game: ${bad.join('; ')}`);
    else console.log(`hole ${String(hole.number).padStart(2)} in game ok: tee (${got.tee.map((v) => v.toFixed(2)).join(', ')}) basket (${got.basket.map((v) => v.toFixed(2)).join(', ')})`);
  });
}

if (failures) { console.log(`VALIDATION FAILED: ${failures} hole/tree mismatch(es)`); process.exit(1); }
console.log('VALIDATION PASSED: every hole and the trees match the GlideLine document.');