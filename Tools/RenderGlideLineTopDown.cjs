// Renders the GlideLine document top-down as a BMP so a human (or a screenshot comparison) can check
// hole placement against the plan: terrain shaded by height, the ground's own colours over it (area
// fills in Studio's colours and alphas, path/road ribbons, painted squares, hillshade), trees as
// dots, every hole's tee and basket marked in the active layout's colours. This is the reference
// picture for validating the ported course hole by hole, and for comparing the Unity ground bake
// (Tools/UnitySceneBuild) against the document before spending a game cycle.
//
// Usage: node Tools/RenderGlideLineTopDown.cjs <courseDocument.json> <out.bmp> [scale]
const fs = require('fs');

const [docPath, outPath, scaleArg] = process.argv.slice(2);
if (!docPath || !outPath) {
  console.error('usage: node Tools/RenderGlideLineTopDown.cjs <courseDocument.json> <out.bmp> [pixelsPerFoot]');
  process.exit(2);
}
const ppf = Number(scaleArg || 0.3); // 0.3 px/ft -> ~600x538 for a 2002x1794 ft plan

const doc = JSON.parse(fs.readFileSync(docPath, 'utf8'));
const grid = Number(doc.gridSize || 20);
const heights = doc.terrainHeights || {};
let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
for (const key of Object.keys(heights)) {
  const [x, y] = key.split(',').map(Number);
  if (x < minX) minX = x; if (x > maxX) maxX = x;
  if (y < minY) minY = y; if (y > maxY) maxY = y;
}

// A document with no painted terrain still has holes to place. Take the bounds of the tees, baskets,
// trees and painted areas, padded, so the preview draws the layout instead of dividing by Infinity.
if (!Number.isFinite(minX)) {
  const pad = 40;
  const seen = (x, y) => {
    if (!Number.isFinite(x) || !Number.isFinite(y)) return;
    if (x < minX) minX = x - pad; if (x > maxX) maxX = x + pad;
    if (y < minY) minY = y - pad; if (y > maxY) maxY = y + pad;
  };
  for (const item of doc.items || []) {
    if (Number.isFinite(item.x)) seen(item.x, item.y);
    for (const point of item.points || []) seen(point.x, point.y);
  }
  if (!Number.isFinite(minX)) {
    console.error(`nothing to draw: ${docPath} has no terrain heights and no placed items`);
    process.exit(2);
  }
}

// With no terrain to shade, the ground is one flat colour rather than a NaN ramp.
const flatTerrain = Object.keys(heights).length === 0;
function heightAt(xf, yf) {
  const gx = Math.min(Math.max((xf - minX) / grid, 0), (maxX - minX) / grid);
  const gy = Math.min(Math.max((yf - minY) / grid, 0), (maxY - minY) / grid);
  const cx = minX + Math.floor(gx) * grid, cy = minY + Math.floor(gy) * grid;
  const tx = gx - Math.floor(gx), ty = gy - Math.floor(gy);
  const read = (x, y) => {
    let v = heights[`${x},${y}`];
    if (v === undefined) for (const [dx, dy] of [[0, 0], [grid, 0], [-grid, 0], [0, grid]]) { v = heights[`${x + dx},${y + dy}`]; if (v !== undefined) break; }
    return v === undefined ? 0 : v;
  };
  return read(cx, cy) * (1 - tx) * (1 - ty) + read(cx + grid, cy) * tx * (1 - ty) + read(cx, cy + grid) * (1 - tx) * ty + read(cx + grid, cy + grid) * tx * ty;
}

const wPx = Math.round((maxX - minX) * ppf) + 1;
const hPx = Math.round((maxY - minY) * ppf) + 1;
const px = Buffer.alloc(wPx * hPx * 3);

// Plan feet -> pixel: x right, y down (Studio's canvas orientation).
const toPx = (xf, yf) => [Math.round((xf - minX) * ppf), Math.round((yf - minY) * ppf)];

// Terrain shading: low = dark green, high = pale grey-green.
let hMin = Infinity, hMax = -Infinity;
for (const v of Object.values(heights)) { if (v < hMin) hMin = v; if (v > hMax) hMax = v; }
if (flatTerrain) { hMin = 0; hMax = 0; }
const range = Math.max(hMax - hMin, 1e-6);
for (let py = 0; py < hPx; py++) {
  for (let pxx = 0; pxx < wPx; pxx++) {
    const xf = minX + pxx / ppf, yf = minY + py / ppf;
    const t = (heightAt(xf, yf) - hMin) / range;
    const o = (py * wPx + pxx) * 3;
    px[o] = Math.round(40 + t * 120);          // B
    px[o + 1] = Math.round(70 + t * 110);      // G
    px[o + 2] = Math.round(50 + t * 120);      // R
  }
}

// ---- ground colours, the same inputs and colours the Unity bake uses ----
const AREA_DEFAULTS = {
  ob: { color: '#ef4444', fill: 0.22 }, hazard: { color: '#eab308', fill: 0.2 },
  casual: { color: '#3b82f6', fill: 0.2 }, water: { color: '#2b8fd6', fill: 0.55 },
  fairway: { color: '#8fd16a', fill: 0.35 }, green: { color: '#b7ec8a', fill: 0.4 },
  woods: { color: '#2f5d34', fill: 0.45 }, rough: { color: '#a8a35a', fill: 0.3 },
  nogo: { color: '#7c3aed', fill: 0.22 }, parking: { color: '#6b7280', fill: 0.5 },
  building: { color: '#a8a29e', fill: 0.7 }, field: { color: '#6aa84f', fill: 0.5 },
  sand: { color: '#d9c48f', fill: 0.5 }, rock: { color: '#9a948a', fill: 0.6 },
};
const style = doc.style || {};
const STYLE_AREA = { fairway: style.fairway, rough: style.rough, ob: style.ob, hazard: style.hazard, water: style.water };
const LINE_DEFAULTS = { path: { color: style.path || '#c8a06a', width: 5 }, road: { color: '#6b7280', width: 22 }, stream: { color: '#2b8fd6', width: 6 } };
const areaOrder = (k) => ({ rough: 0, woods: 1, nogo: 2, parking: 3, water: 4, green: 5, fairway: 6, ob: 7, hazard: 8 }[k] ?? 9);
const parseHex = (hex) => { const n = parseInt(String(hex).replace('#', ''), 16); return [(n >> 16) & 255, (n >> 8) & 255, n & 255]; };
function blend(x, y, rgb, alpha) {
  if (x < 0 || y < 0 || x >= wPx || y >= hPx) return;
  const o = (y * wPx + x) * 3;
  // The pixel buffer is bottom-up BGR (dot() writes it that way), so an RGB colour from the
  // document's palette must be swapped here. Written in order, water #2b8fd6 painted orange - the
  // reference map showed every stream and water area as dirt, which is how "the stream looks like a
  // walking path" survived a review of the picture.
  for (let c = 0; c < 3; c++) px[o + c] = Math.round(px[o + c] * (1 - alpha) + rgb[2 - c] * alpha);
}
function fillPolygon(points, rgb, alpha) {
  let rowMin = Infinity, rowMax = -Infinity;
  for (const [xf, yf] of points) {
    const [, py] = toPx(xf, yf);
    rowMin = Math.min(rowMin, py); rowMax = Math.max(rowMax, py);
  }
  rowMin = Math.max(0, rowMin); rowMax = Math.min(hPx - 1, rowMax);
  for (let py = rowMin; py <= rowMax; py++) {
    const yf = minY + py / ppf;
    const xs = [];
    for (let k = 0; k < points.length; k++) {
      const a = points[k], b = points[(k + 1) % points.length];
      if ((a[1] <= yf && b[1] > yf) || (b[1] <= yf && a[1] > yf)) xs.push(a[0] + (yf - a[1]) / (b[1] - a[1]) * (b[0] - a[0]));
    }
    if (xs.length < 2) continue;
    xs.sort((p, q) => p - q);
    for (let s = 0; s + 1 < xs.length; s += 2) {
      const x0 = Math.max(0, Math.floor(toPx(xs[s], 0)[0]));
      const x1 = Math.min(wPx - 1, Math.ceil(toPx(xs[s + 1], 0)[0]));
      for (let x = x0; x <= x1; x++) blend(x, py, rgb, alpha);
    }
  }
}
function stampSegment(a, b, rgb, rPx) {
  const [ax, ay] = toPx(a[0], a[1]), [bx, by] = toPx(b[0], b[1]);
  const steps = Math.max(1, Math.ceil(Math.hypot(bx - ax, by - ay) / Math.max(rPx * 0.5, 0.5)));
  const ri = Math.ceil(rPx);
  for (let s = 0; s <= steps; s++) {
    const t = s / steps;
    const cx = Math.round(ax + (bx - ax) * t), cy = Math.round(ay + (by - ay) * t);
    for (let dy = -ri; dy <= ri; dy++)
      for (let dx = -ri; dx <= ri; dx++) {
        if (dx * dx + dy * dy > rPx * rPx) continue;
        blend(cx + dx, cy + dy, rgb, 0.85);
      }
  }
}
{
  const areas = [];
  for (const item of doc.items || []) {
    if (item.type === 'area' && Array.isArray(item.points) && item.points.length >= 3) {
      const def = AREA_DEFAULTS[item.kind] || { color: '#888888', fill: 0.3 };
      areas.push({ kind: item.kind, color: STYLE_AREA[item.kind] || def.color, alpha: def.fill, points: item.points.map((p) => [p.x, p.y]) });
    }
  }
  areas.sort((a, b) => areaOrder(a.kind) - areaOrder(b.kind));
  for (const area of areas) fillPolygon(area.points, parseHex(area.color), area.alpha);
  for (const item of doc.items || []) {
    if (item.type !== 'line' || !Array.isArray(item.points)) continue;
    const def = LINE_DEFAULTS[item.kind];
    if (!def) continue;
    const width = item.width ?? def.width;
    if (width <= 0) continue;
    const rgb = parseHex(def.color);
    const rPx = Math.max(width * 0.5 * ppf, 0.5);
    for (let k = 0; k + 1 < item.points.length; k++) stampSegment([item.points[k].x, item.points[k].y], [item.points[k + 1].x, item.points[k + 1].y], rgb, rPx);
  }
  const gp = doc.groundPaint || {};
  for (const [key, value] of Object.entries(gp)) {
    const [x, y] = key.split(',').map(Number);
    const color = typeof value === 'string' ? value : value && value.color;
    if (!Number.isFinite(x) || !Number.isFinite(y) || !color) continue;
    const rgb = parseHex(color);
    const [x0, y0] = toPx(x, y);
    const [x1, y1] = toPx(x + doc.gridSize, y + doc.gridSize);
    for (let py = Math.min(y0, y1); py <= Math.max(y0, y1); py++)
      for (let pxx = Math.min(x0, x1); pxx <= Math.max(x0, x1); pxx++) blend(pxx, py, rgb, 1);
  }
}

function dot(xf, yf, r, g, b, size) {
  const [cx, cy] = toPx(xf, yf);
  for (let dy = -size; dy <= size; dy++)
    for (let dx = -size; dx <= size; dx++) {
      const x = cx + dx, y = cy + dy;
      if (x < 0 || y < 0 || x >= wPx || y >= hPx) continue;
      const o = (y * wPx + x) * 3;
      px[o] = b; px[o + 1] = g; px[o + 2] = r;
    }
}

for (const item of doc.items || []) {
  if (item.type === 'tree') dot(item.x, item.y, 30, 90, 40, 1);
}

const layout = doc.layouts.find((l) => l.id === doc.activeLayout) || doc.layouts[0];
const holes = [...(doc.holes || [])].sort((a, b) => a.number - b.number);
holes.forEach((hole, i) => {
  const tee = (doc.items || []).find((it) => it.type === 'tee' && it.holeId === hole.id && it.level === layout.tee);
  const basket = (doc.items || []).find((it) => it.type === 'basket' && it.holeId === hole.id && it.position === layout.pin);
  if (!tee || !basket) { console.error(`hole ${hole.number}: missing tee or basket item`); return; }
  dot(tee.x, tee.y, 60, 140, 255, 2);   // blue tee
  dot(basket.x, basket.y, 255, 60, 60, 2); // red basket
  console.log(`hole ${String(hole.number).padStart(2)}: tee ft (${tee.x.toFixed(1)}, ${tee.y.toFixed(1)}) -> px ${toPx(tee.x, tee.y).join(',')}; basket ft (${basket.x.toFixed(1)}, ${basket.y.toFixed(1)}) -> px ${toPx(basket.x, basket.y).join(',')}`);
});

// 24-bit BMP: BITMAPFILEHEADER + BITMAPINFOHEADER + bottom-up BGR rows, padded to 4 bytes.
const rowBytes = wPx * 3;
const pad = (4 - (rowBytes % 4)) % 4;
const pixelBytes = (rowBytes + pad) * hPx;
const header = Buffer.alloc(14 + 40);
header.write('BM', 0, 'ascii');
header.writeUInt32LE(14 + 40 + pixelBytes, 2);
header.writeUInt32LE(0, 6);
header.writeUInt32LE(14 + 40, 10);
header.writeUInt32LE(40, 14);
header.writeInt32LE(wPx, 18);
header.writeInt32LE(hPx, 22);
header.writeUInt16LE(1, 26);
header.writeUInt16LE(24, 28);
header.writeUInt32LE(pixelBytes, 34);
const body = Buffer.alloc(pixelBytes);
for (let py = 0; py < hPx; py++) {
  const src = (hPx - 1 - py) * rowBytes;
  const dst = py * (rowBytes + pad);
  px.copy(body, dst, src, src + rowBytes);
}
fs.writeFileSync(outPath, Buffer.concat([header, body]));
console.log(`wrote ${outPath} (${wPx}x${hPx}, ${holes.length} holes, layout ${layout.id})`);