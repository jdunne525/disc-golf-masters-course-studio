// GlideLine Studio's water algorithm (src/lib/waterBed.ts), ported to the import chain so an
// imported course gets the water Studio draws rather than a skin laid over the surveyed ground.
//
// Studio's rule, in short:
//   * Water lies at the level of its banks nearby - the lowest bank within REACH, lifted LIFT.
//     A river keeps that level along its length; still water takes one level for the whole outline.
//   * The survey cannot see under water, so the ground inside an outline is drawn as a BED that
//     shelves down from the bank: at least BED_MIN under the level, deeper as you go inland, to
//     BED_MAX. The water surface then lies flat over that bed instead of riding the survey.
//   * A map's outline is only roughly where the water ends, so the water goes on past it, a shore
//     band SHORE wide, and stops where the ground rises out of it.
//
// Everything here works in canvas feet on the document's own height grid; the scene-side mirroring
// stays in the callers.
"use strict";

// How far round a spot its banks set its level (ft), and how far over its banks' level it lies (ft).
const REACH_FT = 90;
const LIFT_FT = 0.2;
// Studio shelves the bed 0.4 ft under the level at the bank. The bank is where a player stands, so
// the import chain floors it at 0.5 ft (6 in): water shallower than that reads as wet ground.
const BED_MIN_FT = 0.5;
const BED_SHELVE_FT_PER_FT = 0.5;
const BED_MAX_FT = 9;
// How far past the drawn outline the water keeps its level before the ground rises out of it (ft).
const SHORE_FT = 26;

const pointInPolygon = (p, pts) => {
  let inside = false;
  for (let i = 0, j = pts.length - 1; i < pts.length; j = i++) {
    const a = pts[i], b = pts[j];
    if ((a.y > p.y) !== (b.y > p.y) && p.x < ((b.x - a.x) * (p.y - a.y)) / (b.y - a.y) + a.x) inside = !inside;
  }
  return inside;
};

const distanceToPath = (p, pts) => {
  let d = Infinity;
  for (let i = 0; i + 1 < pts.length; i++) {
    const a = pts[i], b = pts[i + 1];
    const dx = b.x - a.x, dy = b.y - a.y, len2 = dx * dx + dy * dy;
    const t = len2 > 0 ? Math.min(Math.max(((p.x - a.x) * dx + (p.y - a.y) * dy) / len2, 0), 1) : 0;
    d = Math.min(d, Math.hypot(p.x - (a.x + t * dx), p.y - (a.y + t * dy)));
  }
  return d;
};

// Studio draws a stream as a map LINE whose width is the width of the drawn stroke (6 ft by default),
// not the width of the water body it stands for. Draping a ribbon of that width gives a strip a
// player reads as no water at all, so a stream ribbon is floored at a channel width. A document that
// names a wider line keeps its own width.
const STREAM_MIN_WIDTH_FT = 14;

// A document's water, as canvas-foot polygons: every water area, and every stream/river/water line
// expanded into a ribbon. Studio drapes water areas only; a map whose river is drawn as a line
// (Knoch Knolls) would otherwise get no water once the path bake stops drawing streams as paths.
const waterPolygons = (doc, minWidthFt = STREAM_MIN_WIDTH_FT) => {
  const polys = [];
  for (const item of doc.items || []) {
    const kind = (item.kind || "").toLowerCase();
    if (item.type === "area" && kind === "water" && Array.isArray(item.points) && item.points.length >= 3) {
      polys.push({ source: "area", points: item.points });
    } else if (item.type === "line" && ["stream", "river", "water"].includes(kind) && Array.isArray(item.points) && item.points.length >= 2) {
      const half = Math.max(item.width ?? 6, minWidthFt) / 2;
      const left = [], right = [];
      for (let i = 0; i < item.points.length; i++) {
        const p = item.points[i];
        const prev = item.points[Math.max(0, i - 1)];
        const next = item.points[Math.min(item.points.length - 1, i + 1)];
        let dx = next.x - prev.x, dy = next.y - prev.y;
        const len = Math.hypot(dx, dy) || 1;
        dx /= len; dy /= len;
        left.push({ x: p.x - dy * half, y: p.y + dx * half });
        right.push({ x: p.x + dy * half, y: p.y - dx * half });
      }
      right.reverse();
      polys.push({ source: "line", points: left.concat(right) });
    }
  }
  return polys;
};

// Studio's river test: long and narrow - its outline 10 times as long as a round pond of its size
// would be, and no wider across than both banks' reach. Anything else is still water.
const waterFlows = (pts) => {
  let area = 0, round = 0;
  for (let i = 0; i < pts.length; i++) {
    const p = pts[i], q = pts[(i + 1) % pts.length];
    area += p.x * q.y - q.x * p.y;
    round += Math.hypot(q.x - p.x, q.y - p.y);
  }
  area = Math.abs(area) / 2;
  return area > 0 && (round * round) / (4 * area) >= 10 && (2 * area) / round < 2 * REACH_FT;
};

// The survey along an outline, one spot every 8 ft: the banks that set the level.
const banksOf = (pts, at) => {
  const banks = [];
  for (let i = 0; i < pts.length; i++) {
    const p = pts[i], q = pts[(i + 1) % pts.length];
    const steps = Math.max(1, Math.ceil(Math.hypot(q.x - p.x, q.y - p.y) / 8));
    for (let k = 0; k < steps; k++) {
      const x = p.x + ((q.x - p.x) * k) / steps, y = p.y + ((q.y - p.y) * k) / steps;
      banks.push({ x, y, h: at(x, y) });
    }
  }
  return banks;
};

// Still water's one level (ft), or null where its banks nearby already put it at one level. The
// survey's own where six in ten of the spots inside the outline lie within 0.3 ft of their middle
// height (survey water is flattened), otherwise that of its lower banks (15 in 100 lie lower).
const stillLevel = (pts, banks, near, at) => {
  let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
  for (const p of pts) { x0 = Math.min(x0, p.x); y0 = Math.min(y0, p.y); x1 = Math.max(x1, p.x); y1 = Math.max(y1, p.y); }
  const step = Math.max(8, Math.sqrt(((x1 - x0) * (y1 - y0)) / 900));
  const inside = [];
  let lo = Infinity, hi = -Infinity;
  const seen = (x, y) => { const v = near(x, y); if (v < lo) lo = v; if (v > hi) hi = v; };
  for (const b of banks) seen(b.x, b.y);
  for (let x = x0 + step / 2; x < x1; x += step) {
    for (let y = y0 + step / 2; y < y1; y += step) {
      if (!pointInPolygon({ x, y }, pts)) continue;
      inside.push(at(x, y));
      seen(x, y);
    }
  }
  if (hi - lo <= 0.3) return null;
  const sorted = banks.map((b) => b.h).sort((a, b) => a - b);
  const lower = sorted[Math.floor((sorted.length - 1) * 0.15)];
  if (inside.length >= 12) {
    inside.sort((a, b) => a - b);
    const mid = inside[inside.length >> 1];
    // Never over its lower banks: it would stand over the ground there.
    if (inside.filter((v) => Math.abs(v - mid) <= 0.3).length >= inside.length * 0.6) return Math.min(mid, lower);
  }
  return lower;
};

/** The water's level at any spot near it, from the ground as surveyed: the banks nearby, and one
 * level for still water its banks would put at more than one. `uniform` is that one level, and null
 * for a river, which keeps the level of its banks nearby so it slopes down its length. */
const waterLevel = (pts, at) => {
  const banks = banksOf(pts, at);
  const lowest = banks.length ? Math.min(...banks.map((b) => b.h)) : 0;
  const near = (x, y) => {
    let m = Infinity;
    for (const b of banks) if (Math.abs(b.x - x) < REACH_FT && Math.abs(b.y - y) < REACH_FT && b.h < m) m = b.h;
    return (Number.isFinite(m) ? m : lowest) + LIFT_FT;
  };
  if (banks.length && !waterFlows(pts)) {
    const still = stillLevel(pts, banks, near, at);
    if (still !== null) return { flows: false, uniform: still + LIFT_FT, level: () => still + LIFT_FT, banks };
  }
  return { flows: true, uniform: null, level: near, banks };
};

/** The bed: the surveyed heights with ground inside each water outline pushed down to the water's
 * bed, shelving from the bank. Heights are the document's "<grid x>,<grid y>" record; only cells the
 * survey actually covers are carved, so a ribbon that runs past the site cannot invent ground. */
const withWaterBeds = (heights, grid, extents, polys, at) => {
  const out = { ...heights };
  const beds = [];
  for (const poly of polys) {
    const pts = poly.points;
    if (pts.length < 3) continue;
    const { flows, uniform, level, banks } = waterLevel(pts, at);
    const edge = [...pts, pts[0]];
    let carved = 0;
    let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
    for (const p of pts) { x0 = Math.min(x0, p.x); y0 = Math.min(y0, p.y); x1 = Math.max(x1, p.x); y1 = Math.max(y1, p.y); }
    for (let gx = Math.ceil(x0 / grid) * grid; gx <= x1; gx += grid) {
      for (let gy = Math.ceil(y0 / grid) * grid; gy <= y1; gy += grid) {
        if (!pointInPolygon({ x: gx, y: gy }, pts)) continue;
        const key = `${gx},${gy}`;
        if (heights[key] === undefined) continue;
        if (gx < extents.minX || gx > extents.maxX || gy < extents.minY || gy > extents.maxY) continue;
        const d = distanceToPath({ x: gx, y: gy }, edge);
        const bed = level(gx, gy) - BED_MIN_FT - Math.min(BED_MAX_FT, d * BED_SHELVE_FT_PER_FT);
        if (heights[key] > bed) { out[key] = bed; carved++; }
      }
    }
    beds.push({ source: poly.source, points: pts, flows, uniform, banks, carved });
  }
  return { heights: out, beds };
};

module.exports = {
  REACH_FT, LIFT_FT, BED_MIN_FT, BED_SHELVE_FT_PER_FT, BED_MAX_FT, SHORE_FT, STREAM_MIN_WIDTH_FT,
  pointInPolygon, distanceToPath, waterPolygons, waterFlows, waterLevel, withWaterBeds,
};
