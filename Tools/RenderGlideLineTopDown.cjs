// Renders the GlideLine document top-down as a BMP so a human (or a screenshot comparison) can check
// hole placement against the plan: terrain shaded by height, trees as dots, every hole's tee and
// basket marked in the active layout's colours. This is the reference picture for validating the
// ported course hole by hole.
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
const grid = doc.gridSize;
const heights = doc.terrainHeights || {};
let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity;
for (const key of Object.keys(heights)) {
  const [x, y] = key.split(',').map(Number);
  if (x < minX) minX = x; if (x > maxX) maxX = x;
  if (y < minY) minY = y; if (y > maxY) maxY = y;
}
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