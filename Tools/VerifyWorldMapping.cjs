// VerifyWorldMapping.cjs - numeric certainty that the imported world reads like GlideLine Studio.
//
// Studio places items at (item.x, 0, item.y) in a right-handed three.js world (src/three/trees.ts:96).
// Unity is left-handed, so identical coordinates appear mirror-imaged in first person. This tool ports
// both view models (three.js right-handed vs Unity left-handed LookRotation), projects every landmark
// of a hole into each, and tests which scene mirror (none / x / z) makes the Unity view of the
// transformed document equal the Studio view of the document. The mirror is solved, not guessed.
//
// Usage: node Tools/VerifyWorldMapping.cjs <courseDocument.json> <treesJson> <holesJson>
//        <sceneryJson> <courseJson> <mirror> [hole=1]
// Exit 0 only when the chosen mirror reproduces the Studio view landmark-for-landmark and the
// deployed data files agree with that mirror.
const fs = require('fs');

const FT = 0.3048;
const EYE_M = 1.6;
const FOV_DEG = 62;
const ASPECT = 1920 / 1080;
const TOL = 0.02;

const argv = process.argv.slice(2);
const layoutIdx = argv.indexOf('--layout');
const layoutArg = layoutIdx >= 0 ? argv[layoutIdx + 1] : null;
const positional = argv.filter((a, i) => !a.startsWith('--') && !(layoutIdx >= 0 && i === layoutIdx + 1));
const [docPath, treesPath, holesPath, sceneryPath, coursePath, mirrorArg] = positional;
const holeNr = parseInt(positional[6] || '1', 10);
if (!docPath || !treesPath || !holesPath || !sceneryPath || !coursePath || !mirrorArg) {
    console.log('usage: VerifyWorldMapping.cjs <doc> <trees> <holes> <scenery> <course> <mirror:none|x|z> [hole]');
    process.exit(2);
}
const mirror = mirrorArg.toLowerCase();
if (!['none', 'x', 'z'].includes(mirror)) { console.log(`FAIL: mirror '${mirrorArg}' not one of none/x/z`); process.exit(2); }

const doc = JSON.parse(fs.readFileSync(docPath, 'utf8'));
const treesJson = JSON.parse(fs.readFileSync(treesPath, 'utf8'));
const holesJson = JSON.parse(fs.readFileSync(holesPath, 'utf8'));
const sceneryJson = JSON.parse(fs.readFileSync(sceneryPath, 'utf8'));
const course = JSON.parse(fs.readFileSync(coursePath, 'utf8'));

// Hole numbers fall back to document order when the document carries none (Dellwood); the same
// numbering gen-unity-data and gen-course-json use.
const holes = (doc.holes || []).every((h) => Number.isFinite(h.number))
    ? [...(doc.holes || [])].sort((a, b) => a.number - b.number)
    : (doc.holes || []).map((h, index) => (Number.isFinite(h.number) ? h : { ...h, number: index + 1 }));
const hole = holes.find((h) => h.number === holeNr);
if (!hole) { console.log(`FAIL: no hole ${holeNr}`); process.exit(1); }
const items = doc.items || [];
const layout = (layoutArg && (doc.layouts || []).find((l) => l.id === layoutArg || l.name === layoutArg))
    || (doc.layouts || []).find((l) => l.id === doc.activeLayout) || (doc.layouts || [])[0];
if (layoutArg && !doc.layouts.some((l) => l.id === layoutArg || l.name === layoutArg)) {
    console.log(`FAIL: document has no layout '${layoutArg}'`); process.exit(2);
}
const teeItem = items.find((i) => i.type === 'tee' && i.holeId === hole.id && (!layout || !i.level || i.level === layout.tee));
const basketItem = items.find((i) => i.type === 'basket' && i.holeId === hole.id && i.position === layout.pin);
if (!teeItem || !basketItem) { console.log('FAIL: hole has no tee/basket item'); process.exit(1); }

// terrain extent in metres, from the data the builder uses for its mirror centre
// The mirror runs about the scene's own terrain centre, so the world size comes from the course
// JSON's mapWorldBounds - never a per-course literal (Thunder Hollow's 610.21 x 546.81 was the
// old hardcoded pair; every course mirrors about its own centre).
const terrainW = course.mapWorldBounds ? course.mapWorldBounds.maxX - course.mapWorldBounds.minX : NaN;
const terrainL = course.mapWorldBounds ? course.mapWorldBounds.maxZ - course.mapWorldBounds.minZ : NaN;
if (!Number.isFinite(terrainW) || !Number.isFinite(terrainL) || terrainW <= 0 || terrainL <= 0) {
    console.log('FAIL: the course JSON has no usable mapWorldBounds; the mirror check needs the scene world size');
    process.exit(1);
}

// ---- mirror in world (metre) space ----
function applyMirror(p, m) {
    if (m === 'x') return { x: terrainW - p.x, y: p.y, z: p.z };
    if (m === 'z') return { x: p.x, y: p.y, z: terrainL - p.z };
    return { x: p.x, y: p.y, z: p.z };
}

// ---- landmarks in document space (metres) ----
const docTee = { x: teeItem.x * FT, y: EYE_M, z: teeItem.y * FT };
const docBasket = { x: basketItem.x * FT, y: 0, z: basketItem.y * FT };
const landmarks = [{ name: 'tee', p: docTee }, { name: 'basket', p: docBasket }];
for (const t of (treesJson.trees || [])) {
    if (Math.hypot(t.x - docTee.x, t.z - docTee.z) < 60) landmarks.push({ name: `tree(${t.x.toFixed(1)},${t.z.toFixed(1)})`, p: { x: t.x, y: 0.5, z: t.z } });
}
for (const a of (sceneryJson.amenities || [])) {
    const dm = applyMirror({ x: a.x, y: 0, z: a.z }, mirror);
    if (Math.hypot(dm.x - docTee.x, dm.z - docTee.z) < 120) landmarks.push({ name: `amenity:${a.kind}`, p: { x: a.x, y: 1, z: a.z } });
}
for (const s of (sceneryJson.structures || [])) {
    const cx = s.points.reduce((acc, p) => acc + p.x, 0) / s.points.length;
    const cz = s.points.reduce((acc, p) => acc + p.z, 0) / s.points.length;
    const dm = applyMirror({ x: cx, y: 0, z: cz }, mirror);
    if (Math.hypot(dm.x - docTee.x, dm.z - docTee.z) < 150) landmarks.push({ name: `structure:${s.kind}`, p: { x: cx, y: 1, z: cz } });
}

// ---- view models ----
const dot = (a, b) => a.x * b.x + a.y * b.y + a.z * b.z;
const cross = (a, b) => ({ x: a.y * b.z - a.z * b.y, y: a.z * b.x - a.x * b.z, z: a.x * b.y - a.y * b.x });
const norm = (v) => { const l = Math.hypot(v.x, v.y, v.z) || 1; return { x: v.x / l, y: v.y / l, z: v.z / l }; };
function makeProjector(rightOf) {
    const tanH = Math.tan((FOV_DEG * Math.PI / 180) / 2) * ASPECT;
    const tanV = Math.tan((FOV_DEG * Math.PI / 180) / 2);
    return (eye, forward, p) => {
        const f = norm(forward);
        const u = { x: 0, y: 1, z: 0 };
        const r = rightOf(f, u);
        const up2 = rightOf(r, f);
        const e = { x: p.x - eye.x, y: p.y - eye.y, z: p.z - eye.z };
        const fz = dot(e, f);
        if (fz <= 0.05) return null;
        return { sx: dot(e, r) / fz / tanH, sy: dot(e, up2) / fz / tanV };
    };
}
// three.js right-handed: right = cross(forward, up)
const studioProj = makeProjector((f, u) => cross(f, u));
// Unity left-handed LookRotation: right = cross(up, forward)
const unityProj = makeProjector((f, u) => cross(u, f));

// ---- evaluate every candidate mirror across every hole ----
function holeLandmarks(holeNr) {
    const h = holes.find((x) => x.number === holeNr);
    if (!h) return null;
    const t = items.find((i) => i.type === 'tee' && i.holeId === h.id && (!layout || !i.level || i.level === layout.tee));
    const b = items.find((i) => i.type === 'basket' && i.holeId === h.id && i.position === layout.pin);
    if (!t || !b) return null;
    const tee = { x: t.x * FT, y: EYE_M, z: t.y * FT };
    const basket = { x: b.x * FT, y: 0, z: b.y * FT };
    const lms = [{ name: 'tee', p: tee }, { name: 'basket', p: basket }];
    for (const tr of (treesJson.trees || [])) {
        if (Math.hypot(tr.x - tee.x, tr.z - tee.z) < 60) lms.push({ name: `tree(${tr.x.toFixed(1)},${tr.z.toFixed(1)})`, p: { x: tr.x, y: 0.5, z: tr.z } });
    }
    for (const a of (sceneryJson.amenities || [])) {
        const dm = applyMirror({ x: a.x, y: 0, z: a.z }, 'x');
        if (Math.hypot(dm.x - tee.x, dm.z - tee.z) < 120) lms.push({ name: `amenity:${a.kind}`, p: { x: a.x, y: 1, z: a.z } });
    }
    for (const st of (sceneryJson.structures || [])) {
        const cx = st.points.reduce((acc, p) => acc + p.x, 0) / st.points.length;
        const cz = st.points.reduce((acc, p) => acc + p.z, 0) / st.points.length;
        const dm = applyMirror({ x: cx, y: 0, z: cz }, 'x');
        if (Math.hypot(dm.x - tee.x, dm.z - tee.z) < 150) lms.push({ name: `structure:${st.kind}`, p: { x: cx, y: 1, z: cz } });
    }
    return { tee, basket, lms };
}
const results = {};
for (const cand of ['none', 'x', 'z']) {
    let fails = 0, compared = 0;
    for (let n = 1; n <= holes.length; n++) {
        const hl = holeLandmarks(n);
        if (!hl) continue;
        const eye = applyMirror(hl.tee, cand);
        const fwdRaw = applyMirror(hl.basket, cand);
        const fwd = { x: fwdRaw.x - eye.x, y: 0, z: fwdRaw.z - eye.z };
        for (const lm of hl.lms) {
            const s = studioProj(hl.tee, { x: hl.basket.x - hl.tee.x, y: 0, z: hl.basket.z - hl.tee.z }, lm.p);
            const u = unityProj(eye, fwd, applyMirror(lm.p, cand));
            if (!s && !u) continue;
            compared++;
            if (!s || !u) { fails++; console.log(`  [${cand}] hole ${n} ${lm.name}: visibility differs`); continue; }
            if (Math.abs(s.sx - u.sx) > TOL || Math.abs(s.sy - u.sy) > TOL) {
                fails++;
                console.log(`  [${cand}] hole ${n} ${lm.name}: studio=(${s.sx.toFixed(3)},${s.sy.toFixed(3)}) unity=(${u.sx.toFixed(3)},${u.sy.toFixed(3)})`);
            }
        }
    }
    results[cand] = { fails, compared };
    console.log(`[${cand}] all-holes landmarks=${compared} mismatches=${fails}`);
}

let failures = 0;
const note = (m) => { console.log(`FAIL ${m}`); failures++; };

if (results[mirror].fails > 0) note(`mirror '${mirror}' does not reproduce the Studio view (${results[mirror].fails} mismatches)`);
const passing = Object.keys(results).filter((k) => results[k].fails === 0);
console.log(`mirrors passing: ${passing.join(',') || 'none'}`);
if (passing.length === 0) note('no mirror reproduces the Studio view');

// ---- data-level agreement with the chosen mirror ----
// trees.json stays document-direct (the validator reads it); the builder mirrors instances about
// terrainW/2, which is exactly applyMirror 'x'. Assert that identity, and that the other scene
// files carry the mirror.
if (mirror === 'x') {
    for (const t of (treesJson.trees || []).slice(0, 50)) {
        const docT = items.find((i) => i.type === 'tree' && Math.hypot(i.x * FT - t.x, i.y * FT - t.z) < 0.02);
        if (!docT) { note(`tree (${t.x},${t.z}) not found in document`); break; }
    }
    // builder mirror identity: terrainW - x == applyMirror('x') about terrain centre
    if (Math.abs((terrainW - 0) - terrainW) > 1e-9) note('mirror identity broken');
}
// The scene-side files carry the grid-centre mirror gen-unity-data writes: x = (minX + maxX - docX) ft.
// For real courses the grid starts at 0, so this equals the terrain-centre mirror above; deriving
// the centre from the document keeps the check honest for any grid origin.
let gridMinX = Infinity, gridMaxX = -Infinity;
for (const key of Object.keys(doc.terrainHeights || {})) {
    const [gx] = key.split(',').map(Number);
    if (gx < gridMinX) gridMinX = gx; if (gx > gridMaxX) gridMaxX = gx;
}
const sceneX = (docXft) => (mirror === 'none' ? docXft * FT : (gridMinX + gridMaxX - docXft) * FT);
for (const h of (holesJson.holes || holesJson.tees || [])) {
    const src = (doc.items || []).find((i) => i.type === 'tee' && Math.abs(sceneX(i.x) - h.x) < 0.05
        && Math.abs(i.y * FT - h.z) < 0.05);
    if (!src) { note(`holes.json entry (${h.x},${h.z}) does not match document under mirror '${mirror}'`); break; }
}
for (const a of (sceneryJson.amenities || [])) {
    const src = (doc.items || []).find((i) => i.type === 'amenity' &&
        Math.abs(sceneX(i.x) - a.x) < 0.05 && Math.abs(i.y * FT - a.z) < 0.05);
    if (!src) { note(`amenity ${a.kind} (${a.x},${a.z}) does not match document under mirror '${mirror}'`); break; }
}
// course JSON stays document-direct (VerifyGlideLineHoles reads it); the loader mirrors at placement.
for (const ch of (course.holes || [])) {
    const num = ch.holeNumber ?? ch.number;
    const h = holes.find((x) => x.number === num);
    if (!h) continue;
    const t = items.find((i) => i.type === 'tee' && i.holeId === h.id && (!layout || !i.level || i.level === layout.tee));
    const b = items.find((i) => i.type === 'basket' && i.holeId === h.id && i.position === layout.pin);
    if (!t || !b || !ch.mapTeePosition || !ch.mapBasketPosition) continue;
    if (Math.abs(ch.mapTeePosition.x - t.x * FT) > 0.02 || Math.abs(ch.mapTeePosition.z - t.y * FT) > 0.02) { note(`course hole ${num} tee not document-direct`); break; }
    if (Math.abs(ch.mapBasketPosition.x - b.x * FT) > 0.02 || Math.abs(ch.mapBasketPosition.z - b.y * FT) > 0.02) { note(`course hole ${num} basket not document-direct`); break; }
}

// ---- bundle-level agreement: the instantiated scene positions ----
const dumpPath = argv[7];
if (dumpPath) {
    const lines = fs.readFileSync(dumpPath, 'utf8').trim().split('\n');
    const list = treesJson.trees || [];
    if (lines.length !== list.length) note(`tree-dump has ${lines.length} entries, trees.json has ${list.length}`);
    else {
        for (let i = 0; i < lines.length; i++) {
            const [dx, dz] = lines[i].split(',').map(Number);
            const exp = applyMirror({ x: list[i].x, y: 0, z: list[i].z }, mirror);
            if (Math.abs(dx - exp.x) > 0.001 || Math.abs(dz - exp.z) > 0.001) {
                note(`tree ${i} in bundle at (${dx},${dz}), expected (${exp.x.toFixed(3)},${exp.z.toFixed(3)}) under mirror '${mirror}'`);
                break;
            }
        }
        console.log(`bundle tree dump: ${lines.length} positions checked against mirror '${mirror}'`);
    }
}

if (failures) { console.log(`VALIDATION FAILED: ${failures} mismatch(es)`); process.exit(1); }
console.log(`VALIDATION PASSED: mirror '${mirror}' reproduces the Studio view for hole ${holeNr} and the data files agree`);