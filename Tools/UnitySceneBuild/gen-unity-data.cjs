// Generates Unity-ready data from the GlideLine "Thunder Hollow" course document:
//   Assets/Data/terrain.json  - 257x257 heightmap (metres), size, height range
//   Assets/Data/trees.json    - tree list (metres, colours, type, rotation)
// Coordinate mapping: GlideLine x (east, ft) -> Unity x (m); GlideLine y (south, ft) -> Unity z (m).
const fs = require('fs');
const path = require('path');

// Usage: node gen-unity-data.cjs [courseDocument.json] [outputDirectory]
const DOC = process.argv[2] || 'G:/work/git/DiscGolfMasters_CourseStudio/maps/thunder-hollow.dgcourse (1).json';
const OUT = process.argv[3] || 'G:/work/git/DiscGolfMasters_CourseStudio/_sandbox/thunder-unity/Assets/Data';
const FT = 0.3048;

const doc = JSON.parse(fs.readFileSync(DOC, 'utf8'));
const grid = doc.gridSize; // 13 ft
const canvasW = doc.canvas.width;   // 2002 ft
const canvasH = doc.canvas.height;  // 1794 ft
const heights = doc.terrainHeights || {};

// Collect grid extents
let xs = [], ys = [];
for (const k of Object.keys(heights)) {
  const [x, y] = k.split(',').map(Number);
  xs.push(x); ys.push(y);
}
const minX = Math.min(...xs), maxX = Math.max(...xs);
const minY = Math.min(...ys), maxY = Math.max(...ys);
console.log(`grid x ${minX}..${maxX} (${xs.length} cols), y ${minY}..${maxY} (${ys.length} rows), spacing ${grid}`);

function sampleFt(xf, yf) {
  // bilinear over the 13 ft grid; clamp at edges; missing corner -> nearest available
  const gx = Math.min(Math.max((xf - minX) / grid, 0), (maxX - minX) / grid);
  const gy = Math.min(Math.max((yf - minY) / grid, 0), (maxY - minY) / grid);
  const x0 = minX + Math.floor(gx) * grid;
  const y0 = minY + Math.floor(gy) * grid;
  const fx = Math.min(1, gx * grid / grid - Math.floor(gx)); // fractional in cells
  const tx = gx - Math.floor(gx);
  const ty = gy - Math.floor(gy);
  const cell = (x, y) => {
    const v = heights[`${x},${y}`];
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

// ---- Terrain heightmap: 257x257 texels ----
const N = 257;
const raw = new Float64Array(N * N);
let hMin = Infinity, hMax = -Infinity;
for (let j = 0; j < N; j++) {
  const yf = minY + (j / (N - 1)) * (maxY - minY);
  for (let i = 0; i < N; i++) {
    const xf = minX + (i / (N - 1)) * (maxX - minX);
    const h = sampleFt(xf, yf);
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
console.log(`terrain.json: ${N}x${N}, ${(terrain.widthMeters)} x ${terrain.lengthMeters} m, heights ${terrain.minHeightMeters}..${terrain.maxHeightMeters} m`);

// ---- Trees ----
function parseColor(hex) {
  const m = /^#?([0-9a-f]{6})$/i.exec(hex || '');
  if (!m) return { r: 0.29, g: 0.48, b: 0.23 };
  const n = parseInt(m[1], 16);
  return { r: ((n >> 16) & 255) / 255, g: ((n >> 8) & 255) / 255, b: (n & 255) / 255 };
}
const trees = [];
const typeCounts = {};
for (const item of (doc.items || [])) {
  if (item.type !== 'tree') continue;
  const type = String(item.treeType || 'deciduous').toLowerCase();
  typeCounts[type] = (typeCounts[type] || 0) + 1;
  trees.push({
    x: Math.round(item.x * FT * 100) / 100,
    z: Math.round(item.y * FT * 100) / 100,
    height: Math.round((item.height || 30) * FT * 100) / 100,
    radius: Math.round((item.radius || 10) * FT * 100) / 100,
    color: item.color || '#4a7a3a',
    type,
    rotY: Math.round((item.rotation || 0) * 10) / 10,
  });
}
fs.writeFileSync(path.join(OUT, 'trees.json'), JSON.stringify({ trees }));
console.log(`trees.json: ${trees.length} trees, types ${JSON.stringify(typeCounts)}`);

// sanity: tee/basket heights for the world layout (informational)
const holes = doc.holes || [];
console.log(`holes: ${holes.length}`);