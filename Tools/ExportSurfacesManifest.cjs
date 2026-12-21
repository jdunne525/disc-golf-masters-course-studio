// Writes the runtime surface plan a map ships beside its scene bundle: the painted areas and
// path/road lines of the generated ground.json, which the loader's surface bridge classifies
// ground contacts with (Runtime/ImportedSurfaceSupport.cs).
//
// The input is the scene-side ground.json gen-unity-data.cjs writes into the Unity project's
// Assets/Data (canvas feet, x already mirrored like every scene-side input). This exporter
// converts everything to world metres here, so the loader reads coordinates directly and the
// canvas chirality cannot leak into classification:
//   world x = (ground.json x - minXFt) * 0.3048   (mirrored feet -> metres, x spans 0..width)
//   world z = (ground.json y - minYFt) * 0.3048   (canvas y grows with world z)
// These are the same world coordinates the trees, holes and the ground mesh use.
//
// Usage: node Tools\ExportSurfacesManifest.cjs <ground.json> <surfaces-manifest.json>
const fs = require('fs');
const path = require('path');

const FT = 0.3048;
const argv = process.argv.slice(2);
const positional = argv.filter((a, i) => !a.startsWith('--') && !(i > 0 && argv[i - 1].startsWith('--')));
const [groundPath, outPath] = positional;
if (!groundPath || !outPath) {
  console.error('usage: node Tools\\ExportSurfacesManifest.cjs <ground.json> <surfaces-manifest.json>');
  process.exit(1);
}

const ground = JSON.parse(fs.readFileSync(groundPath, 'utf8'));
if (!Number.isFinite(ground.minXFt) || !Number.isFinite(ground.minYFt) ||
    !Number.isFinite(ground.maxXFt) || !Number.isFinite(ground.maxYFt) ||
    ground.maxXFt <= ground.minXFt || ground.maxYFt <= ground.minYFt) {
  console.error(`${groundPath} carries no usable canvas bounds (minXFt/minYFt/maxXFt/maxYFt); this exporter reads the scene-side ground.json gen-unity-data.cjs writes`);
  process.exit(1);
}

// Scene-side canvas feet -> world metres. ground.json points are already x-mirrored, so this
// linear map is the scene's own.
const toWorld = (p) => ({
  x: Math.round((p.x - ground.minXFt) * FT * 1000) / 1000,
  z: Math.round((p.y - ground.minYFt) * FT * 1000) / 1000,
});

const areas = (ground.areas || [])
  .filter((area) => Array.isArray(area.points) && area.points.length >= 3 && area.kind)
  .map((area) => ({ kind: area.kind, points: area.points.map(toWorld) }));
const lines = (ground.lines || [])
  .filter((line) => Array.isArray(line.points) && line.points.length >= 2 && line.kind && Number(line.widthFt) > 0)
  .map((line) => ({ kind: line.kind, widthMeters: Math.round(Number(line.widthFt) * FT * 1000) / 1000, points: line.points.map(toWorld) }));

const manifest = {
  schemaVersion: 2,
  source: path.basename(groundPath),
  // World-space extent of the map in metres, for a reader that wants it without the canvas.
  worldWidthMeters: Math.round((ground.maxXFt - ground.minXFt) * FT * 100) / 100,
  worldLengthMeters: Math.round((ground.maxYFt - ground.minYFt) * FT * 100) / 100,
  areas,
  lines,
};

fs.mkdirSync(path.dirname(path.resolve(outPath)), { recursive: true });
fs.writeFileSync(outPath, JSON.stringify(manifest));
console.log(`surfaces-manifest: ${areas.length} areas, ${lines.length} lines -> ${outPath}`);