// Offline checks for the GlideLine course-JSON generation chain (plans/glideline-any-course-import.md,
// Phase 3): gen-unity-data.cjs data files, gen-course-json.cjs loader-format output, and both
// validators over the result - against the synthetic Studio fixture, never a real player map.
// Covers: multi-layout emission, document-order hole numbering when `number` is absent,
// document-direct positions, terrain-sampled heights, and the clearTrees data-side drop.
//
//   node --test .\Tools\TestGlideLineCourseJson.cjs
"use strict";

const test = require("node:test");
const assert = require("node:assert");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { spawnSync } = require("node:child_process");
const { waterPolygons, waterLevel, distanceToPath, pointInPolygon, withWaterBeds, outlineWidthFt, offsetPolygonOutward, bedDepthFt, BED_MIN_FT, BED_MAX_FT, BED_FLOOR_FT, BED_SHELVE_FT_PER_FT, CHANNEL_SHELVE_FT_PER_FT, LIFT_FT, SHORE_FT, STREAM_MIN_WIDTH_FT } = require("./UnitySceneBuild/waterBed.cjs");

const repo = path.resolve(__dirname, "..");
const FT = 0.3048;
const fixtureDoc = path.join(repo, "Tools", "Samples", "glideline-course.example.dgcourse.json");

function run(script, args) {
    const result = spawnSync(process.execPath, [path.join(repo, "Tools", script), ...args], { encoding: "utf8" });
    return result;
}

function readFixture() { return JSON.parse(fs.readFileSync(fixtureDoc, "utf8")); }

function withTempDir(fn) {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), "dgm-glideline-json-"));
    try { return fn(dir); }
    finally { fs.rmSync(dir, { recursive: true, force: true }); }
}

function writeDoc(dir, doc, name) {
    const file = path.join(dir, name);
    fs.writeFileSync(file, JSON.stringify(doc));
    return file;
}

test("gen-unity-data emits hole numbers, basket positions and rocks", () => withTempDir((dir) => {
    const result = run("UnitySceneBuild/gen-unity-data.cjs", [fixtureDoc, dir]);
    assert.strictEqual(result.status, 0, result.stderr || result.stdout);
    const holes = JSON.parse(fs.readFileSync(path.join(dir, "holes.json"), "utf8"));
    assert.strictEqual(holes.layout.id, "layout-blue");
    assert.strictEqual(holes.holes.length, 3);
    for (const [index, hole] of holes.holes.entries()) {
        assert.strictEqual(hole.holeNumber, index + 1, "holes keep document order and numbers");
        assert.ok(hole.basket && Number.isFinite(hole.basket.x) && Number.isFinite(hole.basket.z), "every hole records its basket");
    }
    // Scene-side coordinates mirror about the grid's x centre: gen-unity-data's mirrorX is
    // (minX + maxX) - x, in feet, then to metres.
    const fixture = readFixture();
    let gxMin = Infinity, gxMax = -Infinity;
    for (const key of Object.keys(fixture.terrainHeights)) {
        const [x] = key.split(',').map(Number);
        if (x < gxMin) gxMin = x; if (x > gxMax) gxMax = x;
    }
    const first = holes.holes[0];
    assert.ok(Math.abs(first.x - (gxMin + gxMax - 100) * FT) < 0.02, `tee x ${first.x}`);
    assert.ok(Math.abs(first.z - 100 * FT) < 0.02, `tee z ${first.z}`);
    const rocks = JSON.parse(fs.readFileSync(path.join(dir, "rocks.json"), "utf8"));
    assert.ok(Array.isArray(rocks.rocks) && rocks.rocks.length === 0, "the fixture has no rock items");
    // The builder's per-course config records the sun from the document and the x mirror.
    const buildConfig = JSON.parse(fs.readFileSync(path.join(dir, "course-build.json"), "utf8"));
    assert.strictEqual(buildConfig.mirrorAxis, "x");
    // The fixture carries no style block, so the documented defaults apply.
    const fixtureStyle = readFixture().style || {};
    assert.strictEqual(buildConfig.sunAzimuthDegrees, fixtureStyle.sunAngle !== undefined ? fixtureStyle.sunAngle : 250);
    assert.strictEqual(buildConfig.sunElevationDegrees, fixtureStyle.sunHeight !== undefined ? fixtureStyle.sunHeight : 80);
}));

test("gen-unity-data honours hole numbers and document order fallback", () => withTempDir((dir) => {
    const doc = readFixture();
    // Reorder and renumber so a naive items-order pairing would put pads on the wrong holes.
    doc.holes = [
        { ...doc.holes[2], number: 3 },
        { ...doc.holes[0], number: 1 },
        { ...doc.holes[1], number: 2 },
    ];
    const file = writeDoc(dir, doc, "renumbered.dgcourse.json");
    const result = run("UnitySceneBuild/gen-unity-data.cjs", [file, dir]);
    assert.strictEqual(result.status, 0, result.stderr || result.stdout);
    const holes = JSON.parse(fs.readFileSync(path.join(dir, "holes.json"), "utf8"));
    assert.deepStrictEqual(holes.holes.map((h) => h.holeNumber), [1, 2, 3]);

    // No numbers at all: document order decides.
    const unnumbered = readFixture();
    unnumbered.holes = unnumbered.holes.map(({ number, ...rest }) => rest);
    const file2 = writeDoc(dir, unnumbered, "unnumbered.dgcourse.json");
    const result2 = run("UnitySceneBuild/gen-unity-data.cjs", [file2, dir]);
    assert.strictEqual(result2.status, 0, result2.stderr || result2.stdout);
    const holes2 = JSON.parse(fs.readFileSync(path.join(dir, "holes.json"), "utf8"));
    assert.deepStrictEqual(holes2.holes.map((h) => h.holeNumber), [1, 2, 3]);
    assert.deepStrictEqual(holes2.holes.map((h) => h.holeId), ["hole-1", "hole-2", "hole-3"]);
}));

test("gen-course-json merges a multi-layout document into one course with layout variants", () => withTempDir((dir) => {
    const gen = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings", "--out", dir, "--scene-id", "SampleMeadow"]);
    assert.strictEqual(gen.status, 0, gen.stderr || gen.stdout);
    const files = fs.readdirSync(dir).filter((f) => f.endsWith(".json") && f !== "provenance.json").sort();
    // The fixture document is named "Synthetic Hollow Three"; without --id the slugged name decides.
    // One course, not one record per layout: the loader plays the layouts as variants of it.
    assert.deepStrictEqual(files, ["synthetic-hollow-three.json"], "multi-layout documents merge into one course record");

    const doc = readFixture();
    const course = JSON.parse(fs.readFileSync(path.join(dir, "synthetic-hollow-three.json"), "utf8"));
    assert.strictEqual(course.schemaVersion, 2);
    assert.strictEqual(course.baseCourse, "MinokaSprings");
    assert.strictEqual(course.holes.length, 3);
    assert.strictEqual(course.mapScene.scenePath, "Assets/Scenes/SampleMeadow.unity");
    assert.strictEqual(course.mapScene.bundlePath, "Maps/synthetic-hollow-three-map/scene.bundle");
    assert.strictEqual(course.mapLighting.experimentalFoliageInteractions, true);
    assert.ok(course.mapWorldBounds.maxX > 0 && course.mapWorldBounds.maxZ > 0);

    // The base holes are the active layout's (blue tee, pin A); positions stay document-direct.
    for (const [index, hole] of course.holes.entries()) {
        const docHole = doc.holes.find((h) => h.id === hole.holeId || h.number === index + 1);
        const tee = doc.items.find((i) => i.type === "tee" && i.level === "blue" && i.holeId === docHole.id);
        const basket = doc.items.find((i) => i.type === "basket" && i.position === "A" && i.holeId === docHole.id);
        assert.ok(Math.abs(hole.mapTeePosition.x - tee.x * FT) < 0.011, `hole ${index + 1} tee x`);
        assert.ok(Math.abs(hole.mapTeePosition.z - tee.y * FT) < 0.011, `hole ${index + 1} tee z`);
        assert.ok(Math.abs(hole.mapBasketPosition.z - basket.y * FT) < 0.011, `hole ${index + 1} basket z`);
        assert.ok(Number.isFinite(hole.mapTeePosition.y), "heights come from the document terrain");
        assert.ok(hole.par >= 1 && hole.par <= 8 && hole.lengthMeters >= 1, "par and length stay in loader range");
    }

    // Hole 2 has a dogleg turn at (260,300); its playing distance must exceed the straight line.
    const hole2 = course.holes[1];
    const straight = Math.hypot(200 - 200, 500 - 100) * FT;
    assert.ok(hole2.lengthMeters > Math.round(straight), "dogleg distance grows the hole length");

    // Layouts: the active layout is the marked default with no overrides; Gold overrides every
    // hole it pairs, with its own tee and (pin B differs from the base pin A) its own basket.
    assert.ok(Array.isArray(course.layouts) && course.layouts.length === 2);
    const [blueEntry, goldEntry] = course.layouts;
    assert.strictEqual(blueEntry.id, "blue");
    assert.strictEqual(blueEntry.name, "Blue");
    assert.strictEqual(blueEntry.default, true);
    assert.strictEqual(blueEntry.holes, undefined, "the default layout carries no overrides; it plays the base holes");
    assert.strictEqual(goldEntry.id, "gold");
    assert.strictEqual(goldEntry.name, "Gold");
    assert.strictEqual(goldEntry.holes.length, 3);
    for (const [index, override] of goldEntry.holes.entries()) {
        const docHole = doc.holes[index];
        assert.strictEqual(override.hole, index + 1, "overrides number holes from 1 in course order");
        const tee = doc.items.find((i) => i.type === "tee" && i.level === "gold" && i.holeId === docHole.id);
        const basket = doc.items.find((i) => i.type === "basket" && i.position === "B" && i.holeId === docHole.id);
        assert.ok(Math.abs(override.mapTeePosition.x - tee.x * FT) < 0.011, `gold hole ${index + 1} tee x`);
        assert.ok(override.mapBasketPosition, `gold hole ${index + 1}: pin B differs from the base pin A, so the basket moves`);
        assert.ok(Math.abs(override.mapBasketPosition.z - basket.y * FT) < 0.011, `gold hole ${index + 1} basket z`);
        assert.ok(override.lengthMeters >= 1, "override carries the playing distance");
    }

    const provenance = JSON.parse(fs.readFileSync(path.join(dir, "provenance.json"), "utf8"));
    assert.strictEqual(provenance.sourceStudioDocument.version, 1);
    assert.strictEqual(provenance.layouts.length, 2);
    assert.strictEqual(provenance.files.length, 1);
    assert.strictEqual(provenance.files[0].baseLayoutId, "layout-blue");
    assert.deepStrictEqual(provenance.files[0].layouts.map((l) => [l.id, l.default, l.overrides]), [["blue", true, 0], ["gold", false, 3]]);

    // --split-layouts keeps the older one-record-per-layout emission for compatibility.
    const splitDir = path.join(dir, "split");
    const split = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings", "--out", splitDir, "--split-layouts"]);
    assert.strictEqual(split.status, 0, split.stderr || split.stdout);
    const splitFiles = fs.readdirSync(splitDir).filter((f) => f.endsWith(".json") && f !== "provenance.json").sort();
    assert.deepStrictEqual(splitFiles, ["synthetic-hollow-three-blue.json", "synthetic-hollow-three-gold.json"]);
}));

test("a layout file splits holes per layout and falls back where the document cannot supply a selection", () => withTempDir((dir) => {
    // The layout file is the portable record of which tee and pin each in-game hole plays:
    // hole 2 moves to pin A inside the Gold layout (its basket then equals the base's, so the
    // override carries the tee but no basket), and hole 1 asks for a pin the document does not
    // carry, so that hole keeps its base hole instead of breaking the layout.
    const layoutFile = path.join(dir, "layouts.json");
    fs.writeFileSync(layoutFile, JSON.stringify({
        schemaVersion: 1,
        courseId: "synthetic-hollow-three",
        defaultLayout: "layout-blue",
        layouts: [
            { id: "layout-blue", name: "Blue", tee: "blue", pin: "A" },
            { id: "layout-gold", name: "Gold", tee: "gold", pin: "B", holes: { "1": { "pin": "Z" }, "2": { "pin": "A" } } },
        ],
    }) + "\n");
    const gen = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings", "--out", dir, "--scene-id", "SampleMeadow", "--layout-file", layoutFile]);
    assert.strictEqual(gen.status, 0, gen.stderr || gen.stdout);
    const course = JSON.parse(fs.readFileSync(path.join(dir, "synthetic-hollow-three.json"), "utf8"));
    const doc = readFixture();
    // Layout entry ids are slugged from the layout's name, the way the merged emission names them.
    const gold = course.layouts.find((l) => l.id === "gold");
    // Hole 1's pin Z pairs with nothing: the layout keeps its base hole there, so only holes 2
    // and 3 carry overrides.
    assert.deepStrictEqual(gold.holes.map((o) => o.hole), [2, 3]);
    const hole2 = gold.holes.find((o) => o.hole === 2);
    const base2 = course.holes[1];
    const goldTee2 = doc.items.find((i) => i.type === "tee" && i.level === "gold" && i.holeId === doc.holes[1].id);
    assert.ok(Math.abs(hole2.mapTeePosition.x - goldTee2.x * FT) < 0.011, "the override moves hole 2 to the gold tee");
    assert.strictEqual(hole2.mapBasketPosition, undefined, "pin A is the base pin, so hole 2 keeps the base basket");
    assert.ok(base2.mapBasketPosition && Math.abs(base2.mapTeePosition.x - (doc.items.find((i) => i.type === "tee" && i.level === "blue" && i.holeId === doc.holes[1].id).x * FT)) < 0.011, "the base stays blue-to-A");
    const hole3 = gold.holes.find((o) => o.hole === 3);
    const goldBasket3 = doc.items.find((i) => i.type === "basket" && i.position === "B" && i.holeId === doc.holes[2].id);
    assert.ok(Math.abs(hole3.mapBasketPosition.z - goldBasket3.y * FT) < 0.011, "hole 3 still plays pin B");
}));

test("both validators pass over the generated course and its layout variants", () => withTempDir((dir) => {
    const dataDir = path.join(dir, "data");
    assert.strictEqual(run("UnitySceneBuild/gen-unity-data.cjs", [fixtureDoc, dataDir]).status, 0);
    assert.strictEqual(run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings", "--out", dir]).status, 0);
    // Without --layout the validator checks the base holes and every declared variant.
    const verifyAll = run("VerifyGlideLineHoles.cjs", [fixtureDoc, path.join(dir, "synthetic-hollow-three.json"), path.join(dataDir, "trees.json")]);
    assert.strictEqual(verifyAll.status, 0, verifyAll.stdout + verifyAll.stderr);
    assert.match(verifyAll.stdout, /gold \(Gold, tee gold, pin B\): 3 override hole\(s\) match the document/);
    assert.match(verifyAll.stdout, /VALIDATION PASSED/);
    // --layout still checks a single variant of the merged course.
    const verifyGold = run("VerifyGlideLineHoles.cjs", [fixtureDoc, path.join(dir, "synthetic-hollow-three.json"), path.join(dataDir, "trees.json"), "--layout", "Gold"]);
    assert.strictEqual(verifyGold.status, 0, verifyGold.stdout + verifyGold.stderr);
    assert.match(verifyGold.stdout, /VALIDATION PASSED/);
    const world = run("VerifyWorldMapping.cjs", [
        fixtureDoc, path.join(dataDir, "trees.json"), path.join(dataDir, "holes.json"),
        path.join(dataDir, "scenery.json"), path.join(dir, "synthetic-hollow-three.json"), "x",
    ]);
    assert.strictEqual(world.status, 0, world.stdout + world.stderr);
    assert.match(world.stdout, /VALIDATION PASSED/);
}));

test("the water check follows the draped outlines beside a staged bundle", () => withTempDir((dir) => {
    const dataDir = path.join(dir, "data");
    const outDir = path.join(dir, "courses");
    assert.strictEqual(run("UnitySceneBuild/gen-unity-data.cjs", [fixtureDoc, dataDir]).status, 0);
    assert.strictEqual(run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings", "--out", outDir]).status, 0);
    // The library layout the validator resolves the bundle against: Courses/<id>.json beside
    // Maps/<id>-map/scene.bundle.
    const courseFile = path.join(outDir, "synthetic-hollow-three.json");

    // No bundle here at all: the document draws water, but there is nothing built to check.
    const unbuilt = run("VerifyGlideLineHoles.cjs", [fixtureDoc, courseFile, path.join(dataDir, "trees.json")]);
    assert.strictEqual(unbuilt.status, 0, unbuilt.stdout + unbuilt.stderr);
    assert.match(unbuilt.stdout, /no built bundle here, so no draped outlines to check/);

    // A staged bundle, with outlines in the frame the loader places holes in.
    const mapDir = path.join(dir, "Maps", "synthetic-hollow-three-map");
    fs.mkdirSync(mapDir, { recursive: true });
    fs.writeFileSync(path.join(mapDir, "scene.bundle"), "stub bundle");
    // The manifest outlines ship in the frame the loader places holes in: the scene's metres with X
    // mirrored about the world bounds centre. Built maps carry a canvas that starts at x 0, so that
    // is the same frame the ground bake uses; the fixture's canvas starts at x 100 ft, so the test
    // writes the outlines the way the loader would read them, from the document's own water items.
    const docWaterItem = (readFixture().items || []).find((i) => i.type === "area" && (i.kind || "").toLowerCase() === "water");
    assert.ok(docWaterItem, "the fixture document draws water");
    let canvasMinX = Infinity, canvasMaxX = -Infinity;
    for (const key of Object.keys(readFixture().terrainHeights)) {
        const [x] = key.split(",").map(Number);
        if (x < canvasMinX) canvasMinX = x; if (x > canvasMaxX) canvasMaxX = x;
    }
    const spanX = canvasMaxX - canvasMinX;
    // Depth the builder reports for this surface, worked out the way the builder does: Studio's level
    // over the bed carved from this document's survey. The verifier fails a surface that is nowhere,
    // or on average, as deep as the bed a player reads as water.
    const fixture = readFixture();
    const heights = fixture.terrainHeights;
    const grid = fixture.gridSize;
    let canvasMinY = Infinity, canvasMaxY = -Infinity;
    for (const key of Object.keys(heights)) {
        const [, y] = key.split(",").map(Number);
        if (y < canvasMinY) canvasMinY = y; if (y > canvasMaxY) canvasMaxY = y;
    }
    const sampleFt = (xf, yf) => {
        const gx = Math.min(Math.max((xf - canvasMinX) / grid, 0), (canvasMaxX - canvasMinX) / grid);
        const gy = Math.min(Math.max((yf - canvasMinY) / grid, 0), (canvasMaxY - canvasMinY) / grid);
        const cellX = canvasMinX + Math.floor(gx) * grid, cellY = canvasMinY + Math.floor(gy) * grid;
        const tx = gx - Math.floor(gx), ty = gy - Math.floor(gy);
        const read = (x, y) => heights[`${x},${y}`] ?? 0;
        return read(cellX, cellY) * (1 - tx) * (1 - ty) + read(cellX + grid, cellY) * tx * (1 - ty)
            + read(cellX, cellY + grid) * (1 - tx) * ty + read(cellX + grid, cellY + grid) * tx * ty;
    };
    const fixturePoly = waterPolygons(fixture)[0];
    assert.ok(fixturePoly, "the fixture document draws a water outline");
    const fixtureLevel = waterLevel(fixturePoly.points, sampleFt);
    const fixtureEdge = [...fixturePoly.points, fixturePoly.points[0]];
    let bedMin = Infinity, bedMax = -Infinity, bedSum = 0, bedCells = 0;
    let wetMin = Infinity, wetMax = -Infinity;
    for (let x = 0; x <= canvasMaxX; x += 4) {
        for (let y = canvasMinY; y <= canvasMaxY; y += 4) {
            const level = fixtureLevel.level(x, y);
            const raw = sampleFt(x, y);
            const inside = pointInPolygon({ x, y }, fixturePoly.points);
            const onShore = !inside && distanceToPath({ x, y }, fixtureEdge) <= SHORE_FT;
            if (!inside && !onShore) continue;
            const bed = Math.min(raw, level - bedDepthFt(distanceToPath({ x, y }, fixtureEdge), inside, fixtureLevel.flows));
            const depth = level - bed;
            if (depth <= 0.02) continue;
            wetMin = Math.min(wetMin, depth); wetMax = Math.max(wetMax, depth);
            if (inside) { bedMin = Math.min(bedMin, depth); bedMax = Math.max(bedMax, depth); bedSum += depth; bedCells++; }
        }
    }
    assert.ok(bedCells > 0, "the fixture's outline has ground below the water's level");
    const surfaces = [{
        name: "Water Surface 1",
        outline: docWaterItem.points.map((p) => [(spanX - p.x) * FT, p.y * FT]),
        depthFt: [wetMin, wetMax].map((v) => Math.round(v * 100) / 100),
        outlineDepthFt: [bedMin, bedMax].map((v) => Math.round(v * 100) / 100),
        outlineDepthMeanFt: Math.round((bedSum / bedCells) * 100) / 100,
    }];
    fs.writeFileSync(path.join(mapDir, "water-manifest.json"), JSON.stringify({ surfaces }));
    const staged = run("VerifyGlideLineHoles.cjs", [fixtureDoc, courseFile, path.join(dataDir, "trees.json")]);
    assert.strictEqual(staged.status, 0, staged.stdout + staged.stderr);
    assert.match(staged.stdout, /water: 1 draped surface\(s\)/);
    assert.match(staged.stdout, /depth .*inside the outline .*mean/);

    // A surface draped but never bedded: the outline is a flat sheet, not a hazard.
    fs.writeFileSync(path.join(mapDir, "water-manifest.json"), JSON.stringify({
        surfaces: [{ name: "Water Surface 1", outline: surfaces[0].outline, depthFt: [0.02, 0.1], outlineDepthFt: [0.02, 0.1], outlineDepthMeanFt: 0.05 }],
    }));
    const shallow = run("VerifyGlideLineHoles.cjs", [fixtureDoc, courseFile, path.join(dataDir, "trees.json")]);
    assert.strictEqual(shallow.status, 1, shallow.stdout + shallow.stderr);
    assert.match(shallow.stdout, /under the 0\.5 ft bed a player reads as water/);

    // Bundle staged, outlines never written: the draped surfaces and outline OB are missing.
    fs.rmSync(path.join(mapDir, "water-manifest.json"));
    const missing = run("VerifyGlideLineHoles.cjs", [fixtureDoc, courseFile, path.join(dataDir, "trees.json")]);
    assert.strictEqual(missing.status, 1, missing.stdout + missing.stderr);
    assert.match(missing.stdout, /no water-manifest\.json sits beside the bundle/);

    // Outlines moved far from the water the document draws: the drape missed it.
    fs.writeFileSync(path.join(mapDir, "water-manifest.json"), JSON.stringify({
        surfaces: surfaces.map((s) => ({ name: s.name, outline: s.outline.map(([x, y]) => [x + 300, y + 300]), depthFt: s.depthFt, outlineDepthFt: s.outlineDepthFt, outlineDepthMeanFt: s.outlineDepthMeanFt })),
    }));
    const drifted = run("VerifyGlideLineHoles.cjs", [fixtureDoc, courseFile, path.join(dataDir, "trees.json")]);
    assert.strictEqual(drifted.status, 1, drifted.stdout + drifted.stderr);
    assert.match(drifted.stdout, /the drape missed it/);
}));

test("clearTrees drops trees inside the fairway corridor and the validators follow", () => withTempDir((dir) => {
    const doc = readFixture();
    // Hole 1 (blue tee 100,100 -> A basket 100,300, 30 ft wide, half-width 15): the five trees
    // near the tee column all sit inside the corridor; (500,700) is far away and stays.
    doc.holes[0].clearTrees = true;
    doc.holes[0].fairwayWidth = 30;
    const file = writeDoc(dir, doc, "cleartrees.dgcourse.json");
    assert.strictEqual(run("UnitySceneBuild/gen-unity-data.cjs", [file, dir]).status, 0);
    const trees = JSON.parse(fs.readFileSync(path.join(dir, "trees.json"), "utf8")).trees;
    assert.ok(!trees.some((t) => Math.abs(t.x - 99 * FT) < 0.02 && Math.abs(t.z - 280 * FT) < 0.02), "tree inside the corridor is dropped");
    assert.ok(trees.some((t) => Math.abs(t.x - 500 * FT) < 0.02), "trees outside stay");
    assert.strictEqual(trees.length, 1, `only the far tree survives, got ${trees.length}`);

    // gen-course-json and both validators agree with the filtered tree set.
    assert.strictEqual(run("UnitySceneBuild/gen-course-json.cjs", [file, "--base-course", "MinokaSprings", "--out", path.join(dir, "courses")]).status, 0);
    const verify = run("VerifyGlideLineHoles.cjs", [file, path.join(dir, "courses", "synthetic-hollow-three.json"), path.join(dir, "trees.json")]);
    assert.strictEqual(verify.status, 0, verify.stdout + verify.stderr);
    assert.match(verify.stdout, /VALIDATION PASSED/);
}));

test("gen-course-json refuses documents without a base course or with a foreign schema", () => withTempDir((dir) => {
    const missing = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--out", dir]);
    assert.strictEqual(missing.status, 2);
    assert.match(missing.stderr, /--base-course/);

    const doc = readFixture();
    doc.version = 99;
    const file = writeDoc(dir, doc, "future.dgcourse.json");
    const refused = run("UnitySceneBuild/gen-course-json.cjs", [file, "--base-course", "MinokaSprings", "--out", dir]);
    assert.strictEqual(refused.status, 1);
    assert.match(refused.stderr, /Document probe failed/);
}));

// A stream drawn as a LINE is the stroke the map author drew, not the river. The ribbon floor is what
// makes the draped surface a channel the game's depth-based water reads as water; a floor too narrow
// leaves the middle shallow enough that the surface stays translucent over the ground under it.
test("a stream line is draped as a channel, not the width of its drawn stroke", () => {
    const grid = 11;
    const doc = {
        version: 1,
        name: "Synthetic creek",
        gridSize: grid,
        terrainHeights: {},
        items: [{
            type: "line",
            kind: "stream",
            width: 6,
            points: [{ x: 44, y: 44 }, { x: 44, y: 220 }, { x: 121, y: 264 }],
        }],
    };
    for (let x = 0; x <= 330; x += grid) for (let y = 0; y <= 330; y += grid) doc.terrainHeights[`${x},${y}`] = 10;
    const at = (x, y) => doc.terrainHeights[`${Math.round(x / grid) * grid},${Math.round(y / grid) * grid}`];

    const polys = waterPolygons(doc);
    assert.strictEqual(polys.length, 1, "the stream line becomes one outline");
    const edge = [...polys[0].points, polys[0].points[0]];

    // Midway along the straight run the banks sit half the floor width either side of the line. The
    // bend's bisector pulls the edge a foot off where the run turns, so this is a floor test, not an
    // exact-width test.
    const midRun = { x: 44, y: 132 };
    assert.ok(pointInPolygon(midRun, polys[0].points), "the centreline lies inside the ribbon");
    const halfWidth = distanceToPath(midRun, edge);
    assert.ok(halfWidth >= STREAM_MIN_WIDTH_FT / 2 - 1, `ribbon half-width ${halfWidth} ft, floor ${STREAM_MIN_WIDTH_FT} ft`);

    // The bed shelves from those banks, so the middle of the channel is deep by the floor width.
    const beds = withWaterBeds(doc.terrainHeights, grid, { minX: 0, maxX: 330, minY: 0, maxY: 330 }, polys, at);
    const level = waterLevel(polys[0].points, at);
    assert.ok(level.flows, "a stream line is a flowing outline, so its bed shelves at the channel rate");
    assert.ok(LIFT_FT >= 0.7, `the sheet lies ${LIFT_FT} ft over its banks; Knoch Knolls read about six inches under where a player expects the river`);
    assert.ok(Math.abs(level.level(44, 121) - 10 - LIFT_FT) < 0.01, `level ${level.level(44, 121).toFixed(2)} ft over the surveyed bank, lift ${LIFT_FT} ft`);
    const bedHere = beds.heights["44,121"];
    const depth = level.level(44, 121) - bedHere;
    const expected = bedDepthFt(halfWidth, true, level.flows);
    assert.ok(depth >= expected - 0.01, `channel middle ${depth.toFixed(2)} ft deep under its level, expected ${expected.toFixed(2)} ft`);
    assert.ok(depth >= BED_FLOOR_FT, `a channel a player reads as water is at least ${BED_FLOOR_FT} ft deep in the middle, got ${depth.toFixed(2)} ft`);
    // At the channel rate the middle of a floor-width stream is at the bed cap: the game colours water
    // by depth, and a bottom shallower than this reads as wet ground under a translucent sheet.
    assert.ok(depth >= BED_MAX_FT - 0.01, `channel middle ${depth.toFixed(2)} ft, cap ${BED_MAX_FT} ft at ${CHANNEL_SHELVE_FT_PER_FT} ft per foot from the bank`);
    assert.ok(beds.heights["44,121"] < 10, "the surveyed ground in the channel is carved, not left level");
});

// An OSM river arrives as an AREA whose polygon is a buffered centreline, only a few feet across.
// Every cell of it is shoreline, so the bed shelves from the drawn stroke and the water stays shallow.
test("a narrow water area is widened to a channel, and a wide one is left as drawn", () => {
    const grid = 11;
    const heights = {};
    for (let x = 0; x <= 330; x += grid) for (let y = 0; y <= 330; y += grid) heights[`${x},${y}`] = 10;
    const at = (x, y) => heights[`${Math.round(x / grid) * grid},${Math.round(y / grid) * grid}`];

    // A 10 ft wide ribbon running the length of the site.
    const thin = {
        version: 1, name: "Thin river", gridSize: grid, terrainHeights: heights,
        items: [{
            type: "area", kind: "water",
            points: [{ x: 44, y: 44 }, { x: 44, y: 264 }, { x: 54, y: 264 }, { x: 54, y: 44 }],
        }],
    };
    const [thinPoly] = waterPolygons(thin);
    assert.ok(outlineWidthFt(thin.items[0].points) < STREAM_MIN_WIDTH_FT, "the drawn outline is narrower than a channel");
    assert.ok(thinPoly.widenedFt > 0, "the narrow outline is pushed outward");
    assert.ok(outlineWidthFt(thinPoly.points) >= STREAM_MIN_WIDTH_FT - 1, `widened outline ${outlineWidthFt(thinPoly.points).toFixed(1)} ft, floor ${STREAM_MIN_WIDTH_FT} ft`);

    const beds = withWaterBeds(heights, grid, { minX: 0, maxX: 330, minY: 0, maxY: 330 }, [thinPoly], at);
    const level = waterLevel(thinPoly.points, at);
    const depth = level.level(49, 132) - beds.heights["44,121"];
    assert.ok(depth >= BED_FLOOR_FT, `a widened river is at least ${BED_FLOOR_FT} ft deep in the middle, got ${depth.toFixed(2)} ft`);
    assert.ok(depth >= bedDepthFt(distanceToPath({ x: 44, y: 121 }, [...thinPoly.points, thinPoly.points[0]]), true, level.flows) - 0.01, `widened river middle ${depth.toFixed(2)} ft under its level`);

    // A lake already wider than the floor keeps its own outline, so its drawn shoreline stays put.
    const wide = {
        version: 1, name: "Wide lake", gridSize: grid, terrainHeights: heights,
        items: [{
            type: "area", kind: "water",
            points: [{ x: 44, y: 44 }, { x: 220, y: 44 }, { x: 220, y: 220 }, { x: 44, y: 220 }],
        }],
    };
    const [widePoly] = waterPolygons(wide);
    assert.strictEqual(widePoly.widenedFt, 0, "an outline already channel-wide is not widened");
    assert.deepStrictEqual(widePoly.points, wide.items[0].points, "its points are the document's");

    // The outward push moves every vertex away from the outline and never into it.
    const square = [{ x: 0, y: 0 }, { x: 100, y: 0 }, { x: 100, y: 100 }, { x: 0, y: 100 }];
    const pushed = offsetPolygonOutward(square, 5);
    const squareEdge = [...square, square[0]];
    assert.ok(pushed.every((p) => !pointInPolygon(p, square)), "no vertex lands inside the outline it came from");
    assert.ok(pushed.every((p) => distanceToPath(p, squareEdge) >= 4.9), `each vertex sits about 5 ft outside (min ${Math.min(...pushed.map((p) => distanceToPath(p, squareEdge))).toFixed(2)} ft)`);
});

// A push is half the shortfall to the width floor. Dellwood's ponds on 2026-12-25 came to
// 23.999999999999986 ft without ever reaching 24, so every push after that was a rounding sliver that
// moved nothing and the widening loop never ended - the data stage hung. A push below a hundredth of a
// foot is not worth taking, so widening stops there. The probe runs in a timed child so a loop that
// fails to stop is a failure rather than a blocked run.
test("widening stops when a push no longer moves the water outline", () => withTempDir((dir) => {
    // A round pond drawn just under the floor: the first push would be a thousandth of a foot.
    const n = 130;
    const points = [];
    for (let i = 0; i < n; i++) {
        const a = (i / n) * Math.PI * 2;
        points.push({ x: 24.0007 * Math.cos(a), y: 24.0007 * Math.sin(a) });
    }
    const drawn = outlineWidthFt(points);
    assert.ok(drawn < STREAM_MIN_WIDTH_FT, `the drawn outline is narrower than a channel (${drawn.toFixed(6)} ft)`);
    assert.ok(STREAM_MIN_WIDTH_FT - drawn < 0.01, `the outline sits within a hundredth of a foot of the floor (${drawn.toFixed(6)} ft)`);

    const doc = { version: 1, name: "Pond at the width floor", gridSize: 11, terrainHeights: {}, items: [{ type: "area", kind: "water", points }] };
    const file = writeDoc(dir, doc, "floor-water.json");
    const probe = path.join(dir, "probe.cjs");
    fs.writeFileSync(probe, [
        `const { waterPolygons, outlineWidthFt } = require(${JSON.stringify(path.join(repo, "Tools", "UnitySceneBuild", "waterBed.cjs"))});`,
        `const doc = JSON.parse(require("node:fs").readFileSync(${JSON.stringify(file)}, "utf8"));`,
        "const [poly] = waterPolygons(doc);",
        "console.log(JSON.stringify({ width: outlineWidthFt(poly.points), widenedFt: poly.widenedFt, points: poly.points.length }));",
    ].join("\n"));

    const ran = spawnSync(process.execPath, [probe], { encoding: "utf8", timeout: 10000 });
    assert.strictEqual(ran.signal, null, `the widening probe was killed (${ran.signal}); the widening loop did not stop`);
    assert.strictEqual(ran.status, 0, `the widening probe failed: ${ran.stderr}`);
    const result = JSON.parse(ran.stdout);
    assert.strictEqual(result.widenedFt, 0, `an outline already within a hundredth of a foot of the floor is not pushed (${result.widenedFt} ft widened)`);
    assert.ok(result.width >= STREAM_MIN_WIDTH_FT - 0.01, `the outline stays floor-wide (${result.width.toFixed(6)} ft)`);
    assert.strictEqual(result.points, points.length, "widening moves the outline's own vertices, it does not add points");

    // An outline well under the floor is still widened to it, so the guard is only for the sliver.
    const thin = { version: 1, name: "Thin river", gridSize: 11, terrainHeights: {}, items: [{ type: "area", kind: "water", points: [{ x: 44, y: 44 }, { x: 44, y: 264 }, { x: 54, y: 264 }, { x: 54, y: 44 }] }] };
    const [thinPoly] = waterPolygons(thin);
    assert.ok(thinPoly.widenedFt > 0, "an outline well under the floor is still pushed outward");
    assert.ok(outlineWidthFt(thinPoly.points) >= STREAM_MIN_WIDTH_FT - 1, `widened outline ${outlineWidthFt(thinPoly.points).toFixed(1)} ft, floor ${STREAM_MIN_WIDTH_FT} ft`);
}));