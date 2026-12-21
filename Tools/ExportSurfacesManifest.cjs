// Writes the runtime surface plan a map ships beside its scene bundle: the Studio document's
// painted areas and path/road lines (the same ground.json the Unity scene builder bakes into the
// ground albedo), trimmed to what the loader's surface bridge classifies with. The loader turns
// the canvas feet into world metres with the course JSON's own mapWorldBounds.
//
// Usage: node Tools\ExportSurfacesManifest.cjs <ground.json> <surfaces-manifest.json>
const fs = require('fs');
const path = require('path');

const [, , groundPath, outPath] = process.argv;
if (!groundPath || !outPath) {
  console.error('usage: node Tools\\ExportSurfacesManifest.cjs <ground.json> <surfaces-manifest.json>');
  process.exit(1);
}

const ground = JSON.parse(fs.readFileSync(groundPath, 'utf8'));
const areas = (ground.areas || [])
  .filter((area) => Array.isArray(area.points) && area.points.length >= 3 && area.kind)
  .map((area) => ({ kind: area.kind, points: area.points.map((p) => ({ x: p.x, y: p.y })) }));
const lines = (ground.lines || [])
  .filter((line) => Array.isArray(line.points) && line.points.length >= 2 && line.kind && Number(line.widthFt) > 0)
  .map((line) => ({ kind: line.kind, widthFt: Number(line.widthFt), points: line.points.map((p) => ({ x: p.x, y: p.y })) }));

const manifest = {
  schemaVersion: 1,
  source: path.basename(groundPath),
  minXFt: ground.minXFt ?? 0,
  minYFt: ground.minYFt ?? 0,
  maxXFt: ground.maxXFt ?? 0,
  maxYFt: ground.maxYFt ?? 0,
  canvasWft: ground.canvasWft ?? (ground.maxXFt - (ground.minXFt ?? 0)),
  canvasHft: ground.canvasHft ?? (ground.maxYFt - (ground.minYFt ?? 0)),
  areas,
  lines,
};

fs.mkdirSync(path.dirname(path.resolve(outPath)), { recursive: true });
fs.writeFileSync(outPath, JSON.stringify(manifest));
console.log(`surfaces-manifest: ${areas.length} areas, ${lines.length} lines -> ${outPath}`);
