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
//
// Studio lifts its sheet 0.2 ft over the banks it reads. The import chain went through 0.7 ft
// (Knoch Knolls hole 3, 2026-12-23, asked for about six inches higher) and 1.5 ft (Dellwood hole 2,
// later that month, the sheet lay under the ground beside the channel, so it sat at the lip of the
// bank). Read in game on 2026-12-29/30 the tile's appearance was right but the sheet sat about
// 3 ft too high over the banks, so the lift is now -1.5 ft: the sheet lies 1.5 ft under the
// lowest bank within reach and the banks rise out of the water. The bed floor is sheet - lift -
// bedDepth, so the bed does not move when the lift changes; only the sheet does. The lift costs
// nothing on high ground: water is still asked for only where the ground lies below the level.
const REACH_FT = 90;
const LIFT_FT = -1.5;
// An outline whose banks are flat (their heights barely vary within reach) gets a higher
// lift, 0.7 ft, instead of -1.5 ft. On steep banks the lowest bank within reach is a distant
// low point, so -1.5 ft keeps the sheet below every local bank and the banks rise out of it;
// on flat floodplain banks the lowest bank is the local bank, so -1.5 ft also puts the sheet
// under the floodplain ground beside the channel and only the carved ribbon shows (Knoch Knolls
// read as 1-2 m wide after the -1.5 ft change). 0.7 ft was the lift read in game on Knoch Knolls
// hole 3, and on flat banks it is only 0.7 ft over the local bank, so it does not float over it.
// Steep outlines keep -1.5 ft exactly, so a rebuild of Dellwood (bank IQR 8-20 ft) keeps the
// same water level; its stream ribbon still follows its drawn `widths`, like every stream.
const FLAT_BANK_LIFT_FT = 0.7;
const FLAT_BANK_IQR_FT = 3;
// How far past the drawn outline the banks are read from (ft). The survey flattens a water body - it
// cannot see under it - so sampling the outline itself reads the channel's flattened bottom, not a
// bank, and every spot within reach of that lowest point inherits it. On The Canyons at Dellwood the
// stream's level came out a few feet under the ground beside it at hole 2 and up to 17 ft under its
// own survey further along, so the sheet lay buried and the bed was carved into a trench. A bank is
// land, so it is read past the edge; the shore band still decides where the water stops.
const OUTER_BANK_FT = 14;
// Studio shelves the bed 0.4 ft under the level at the bank. The bank is where a player stands, so
// the import chain floors it at 0.5 ft (6 in): water shallower than that reads as wet ground.
const BED_MIN_FT = 0.5;
const BED_SHELVE_FT_PER_FT = 0.5;
// A river shelves steeper than still water: its banks are the banks of a channel, and the bottom is
// the middle of the stream. At Studio's 0.5 ft per foot a 24 ft creek bottoms about 6.5 ft under its
// level, which the game's depth-based water still reads as a shallow sheet; a foot per foot puts the
// middle of a channel at the bed cap, so the stream has real depth under a disc floating in it.
const CHANNEL_SHELVE_FT_PER_FT = 1.0;
const BED_MAX_FT = 9;
// A floor on how deep the water is inside its own outline. The shelf only measures distance from the
// drawn edge, and the ground the game walks on is a heightmap whose nodes are ~13 ft apart, so a
// narrow river's bed is a chain of carved nodes with surveyed ground interpolated between them: much
// of the ribbon stayed within a foot of the water's level, and the game colours water by depth, so
// the sheet read as wet ground rather than water a disc sits in. Inside an outline the bed is
// designed, not surveyed, so it is floored here; the shore band outside keeps the shelf, so banks
// still rise out of the water the way Studio lays them.
const BED_FLOOR_FT = 3;
// How far past the drawn outline the water keeps its level before the ground rises out of it (ft).
const SHORE_FT = 26;
// RETIRED global-plane constants (kept exported so older callers and tests still resolve them):
// the game's water shader graph paints a sheet near y 0 and discards one written high above it,
// which forced every imported sheet onto one datum plane and distorted high reaches (Dellwood's
// channel at 5.8 m at hole 2 read as nothing on the game shader). Water is now a local tile:
// each sheet sits at its own banks' level, at any elevation, on the builder's tile material, and
// the loader keeps that material instead of rebinding it to the game shader. No generator reads
// these constants any more; the datum shift and the high-reach cap that used them are gone.
const WATER_ANCHOR_FT = 1.0;
const WATER_BLEND_FT = 80;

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

// Studio draws a stream as a map LINE whose width is the drawn stroke (6 ft by default, times
// each point's `widths` factor when the banks were dragged out), and the water keeps the outline
// the map drew at those widths. Widening a thin drawn stream to a nominal channel width
// was tried on 2026-12-25 (a 24 ft floor), and it is the wrong rule: the drawn shoreline is where the
// course's water ends, so a widened sheet lays water over ground the map shows as bank, and a player
// standing at the map's river edge sees water where the map says land. Depth comes from the bed floor
// (BED_FLOOR_FT) instead: a narrow channel is carved deep enough that the game's depth-based water
// still reads it as water, without the sheet ever leaving the drawn outline.

// An OSM river or lake import can come in as an AREA that is only a few feet across - a buffered
// centreline, not the water body. It is kept as drawn, and the bed floor gives it depth; the level is
// read past the outline (OUTER_BANK_FT), so the sheet sits at the bank's lip either way.
const outlineWidthFt = (pts) => {
  let area = 0, round = 0;
  for (let i = 0; i < pts.length; i++) {
    const p = pts[i], q = pts[(i + 1) % pts.length];
    area += p.x * q.y - q.x * p.y;
    round += Math.hypot(q.x - p.x, q.y - p.y);
  }
  area = Math.abs(area) / 2;
  return round > 0 ? (2 * area) / round : 0;
};

// Push a simple outline outward by ft along the bisector of its edges. The orientation of the signed
// area says which side is outside; a thin ribbon thickens evenly on both sides this way.
const offsetPolygonOutward = (pts, ft) => {
  let signed = 0;
  for (let i = 0; i < pts.length; i++) {
    const p = pts[i], q = pts[(i + 1) % pts.length];
    signed += p.x * q.y - q.x * p.y;
  }
  const ccw = signed > 0;
  const out = [];
  for (let i = 0; i < pts.length; i++) {
    const prev = pts[(i + pts.length - 1) % pts.length];
    const here = pts[i];
    const next = pts[(i + 1) % pts.length];
    const normal = (ax, ay, bx, by) => {
      const dx = bx - ax, dy = by - ay;
      const len = Math.hypot(dx, dy) || 1;
      return ccw ? [dy / len, -dx / len] : [-dy / len, dx / len];
    };
    const nIn = normal(prev.x, prev.y, here.x, here.y);
    const nOut = normal(here.x, here.y, next.x, next.y);
    let bx = nIn[0] + nOut[0], by = nIn[1] + nOut[1];
    const blen = Math.hypot(bx, by);
    if (blen < 1e-6) { out.push({ x: here.x + nIn[0] * ft, y: here.y + nIn[1] * ft }); continue; }
    bx /= blen; by /= blen;
    // A mitre: the bisector only reaches the offset distance when it is squared with either edge.
    const reach = Math.max(0.35, bx * nIn[0] + by * nIn[1]);
    out.push({ x: here.x + bx * ft / reach, y: here.y + by * ft / reach });
  }
  return out;
};

// A document's water, as canvas-foot polygons: every water area, and every stream/river/water line
// expanded into a ribbon. Studio drapes water areas only; a map whose river is drawn as a line
// (Knoch Knolls) would otherwise get no water once the path bake stops drawing streams as paths.
const waterPolygons = (doc) => {
  const polys = [];
  for (const item of doc.items || []) {
    const kind = (item.kind || "").toLowerCase();
    if (item.type === "area" && kind === "water" && Array.isArray(item.points) && item.points.length >= 3) {
      // The area's own outline, exactly as drawn: the sheet's edge is the map's shoreline.
      polys.push({ source: "area", points: item.points });
    } else if (item.type === "line" && ["stream", "river", "water"].includes(kind) && Array.isArray(item.points) && item.points.length >= 2) {
      // A drawn stream becomes a ribbon of the width the map drew for it: the base width
      // (item.width, default 6 ft for a stream) times each point's `widths` factor, exactly
      // Studio's widthFactors/widthAlong - dragging a bank handle out makes the creek wider
      // there. `widths` are factors, not feet: a value of 1 is the base width, and they only
      // apply to streams, one per point; anything else keeps the base width everywhere.
      const baseWidth = item.width ?? 6;
      const halfAt = (i) => {
        const factor = kind === "stream" && Array.isArray(item.widths) && item.widths.length === item.points.length
          && Number.isFinite(item.widths[i]) ? item.widths[i] : 1;
        return (baseWidth * factor) / 2;
      };
      const left = [], right = [];
      for (let i = 0; i < item.points.length; i++) {
        const p = item.points[i];
        const prev = item.points[Math.max(0, i - 1)];
        const next = item.points[Math.min(item.points.length - 1, i + 1)];
        let dx = next.x - prev.x, dy = next.y - prev.y;
        const len = Math.hypot(dx, dy) || 1;
        dx /= len; dy /= len;
        const half = halfAt(i);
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
 * for a river, which keeps the level of its banks nearby so it slopes down its length. The banks are
 * read `OUTER_BANK_FT` past the drawn outline, because the survey inside an outline is the flattened
 * water body rather than the land holding it up. */
// The lift for one outline: the flat-bank lift only where banks barely vary (interquartile
// range of bank heights within FLAT_BANK_IQR_FT); every other outline keeps LIFT_FT, so
// steep-bank water (Dellwood, Thunder Hollow) rebuilds at the same level.
const outlineLiftFt = (pts, banks) => {
  if (!banks || banks.length < 4) return LIFT_FT;
  const hs = banks.map((b) => b.h).sort((a, b) => a - b);
  const iqr = hs[Math.floor(hs.length * 0.75)] - hs[Math.floor(hs.length * 0.25)];
  return iqr <= FLAT_BANK_IQR_FT ? FLAT_BANK_LIFT_FT : LIFT_FT;
};

const waterLevel = (pts, at) => {
  const bankLine = offsetPolygonOutward(pts, OUTER_BANK_FT);
  const banks = banksOf(bankLine, at);
  const lift = outlineLiftFt(pts, banks);
  const lowest = banks.length ? Math.min(...banks.map((b) => b.h)) : 0;
  const near = (x, y) => {
    let m = Infinity;
    for (const b of banks) if (Math.abs(b.x - x) < REACH_FT && Math.abs(b.y - y) < REACH_FT && b.h < m) m = b.h;
    return (Number.isFinite(m) ? m : lowest) + lift;
  };
  if (banks.length && !waterFlows(pts)) {
    const still = stillLevel(pts, banks, near, at);
    if (still !== null) return { flows: false, uniform: still + lift, level: () => still + lift, banks, lift };
  }
  return { flows: true, uniform: null, level: near, banks, lift };
};

/** How deep the bed sits under the water's level at a spot `d` feet from the outline. Inside the
 * outline the shelf is floored (see BED_FLOOR_FT); on the shore band outside it keeps Studio's
 * shelving, so banks rise out of the water. A flowing outline (`flows`) shelves at the channel rate,
 * so a river's middle gets depth a disc can sit in; still water keeps Studio's shelf. */
const bedDepthFt = (d, inside, flows = false) => {
  const rate = flows ? CHANNEL_SHELVE_FT_PER_FT : BED_SHELVE_FT_PER_FT;
  const shelf = BED_MIN_FT + Math.min(BED_MAX_FT, d * rate);
  return inside ? Math.max(shelf, BED_FLOOR_FT) : shelf;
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
    const { flows, uniform, level, banks, lift } = waterLevel(pts, at);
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
        const bed = level(gx, gy) - bedDepthFt(d, true, flows);
        if (heights[key] > bed) { out[key] = bed; carved++; }
      }
    }
    beds.push({ source: poly.source, points: pts, flows, uniform, level, banks, lift, carved });
  }
  return { heights: out, beds };
};

module.exports = {
  REACH_FT, LIFT_FT, FLAT_BANK_LIFT_FT, FLAT_BANK_IQR_FT, OUTER_BANK_FT, BED_MIN_FT, BED_SHELVE_FT_PER_FT, CHANNEL_SHELVE_FT_PER_FT, BED_MAX_FT, BED_FLOOR_FT, SHORE_FT,
  WATER_ANCHOR_FT, WATER_BLEND_FT,
  pointInPolygon, distanceToPath, outlineWidthFt, offsetPolygonOutward, bedDepthFt,
  waterPolygons, waterFlows, waterLevel, outlineLiftFt, withWaterBeds,
};
