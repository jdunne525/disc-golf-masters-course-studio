// Offline checks for the layout file and its CSV face (Tools/CourseLayouts.cjs), the portable record
// of which Studio hole, tee, pin, par and game tee pad each in-game hole plays. The web editor's
// Hole & tee table and the Studio import chain read the same file, so a change here is checked both
// ways: the file itself, and the course the generator builds from it.
// Synthetic fixture only - never a player's map or installed course.
//
//   node --test .\Tools\TestCourseLayouts.cjs
"use strict";

const test = require("node:test");
const assert = require("node:assert");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const { spawnSync } = require("node:child_process");

const repo = path.resolve(__dirname, "..");
const FT = 0.3048;
const fixtureDoc = path.join(repo, "Tools", "Samples", "glideline-course.example.dgcourse.json");

function run(script, args) {
    return spawnSync(process.execPath, [path.join(repo, "Tools", script), ...args], { encoding: "utf8" });
}

function readFixture() { return JSON.parse(fs.readFileSync(fixtureDoc, "utf8")); }

function withTempDir(fn) {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), "dgm-course-layouts-"));
    try { return fn(dir); }
    finally { fs.rmSync(dir, { recursive: true, force: true }); }
}

function writeJson(dir, value, name) {
    const file = path.join(dir, name);
    fs.writeFileSync(file, JSON.stringify(value));
    return file;
}

function readJson(file) { return JSON.parse(fs.readFileSync(file, "utf8")); }

test("export records the Studio hole behind each game hole and how many holes the layout plays", () => withTempDir((dir) => {
    const outFile = path.join(dir, "plan.json");
    const result = run("CourseLayouts.cjs", ["export", "--document", fixtureDoc, "--out", outFile]);
    assert.strictEqual(result.status, 0, result.stderr || result.stdout);
    const plan = readJson(outFile);
    assert.strictEqual(plan.schemaVersion, 2, "the layout file is the version that carries hole mapping");
    assert.strictEqual(plan.defaultLayout, "layout-blue", "the document's active layout is the default");
    assert.deepStrictEqual(plan.layouts.map((l) => l.id), ["layout-blue", "layout-gold"]);

    const blue = plan.layouts[0];
    assert.strictEqual(blue.tee, "blue");
    assert.strictEqual(blue.pin, "a");
    assert.strictEqual(blue.holeCount, 3, "the document pairs three holes for the blue layout");
    assert.deepStrictEqual(Object.keys(blue.holes), ["1", "2", "3"]);
    assert.strictEqual(blue.holes["3"].source, 3, "an unremapped round still records where each hole comes from");

    // The gold layout plays the gold tees and pin B, so its rows say so.
    const gold = plan.layouts[1];
    assert.strictEqual(gold.holeCount, 3);
    assert.strictEqual(gold.holes["2"].pin, "b");
}));

test("export with an installed course recovers its hole choice, pins and par overrides", () => withTempDir((dir) => {
    // A nine-hole-style trim built from a plan: game hole 1 plays Studio hole 3, game hole 2 plays
    // Studio hole 1 on the gold tee with pin B and a par of 5. Exporting with the installed course
    // must read that back off the course's own tee and basket positions, not the document's order.
    const planFile = writeJson(dir, {
        schemaVersion: 2,
        courseId: "hollow-two",
        defaultLayout: "layout-blue",
        layouts: [{
            id: "layout-blue", name: "Blue", tee: "blue", pin: "A", holeCount: 2,
            holes: {
                "1": { source: 3 },
                "2": { source: 1, tee: "gold", pin: "B", par: 5 },
            },
        }],
    }, "trim.plan.json");
    const gen = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings", "--out", dir, "--layout-file", planFile, "--id", "hollow-two"]);
    assert.strictEqual(gen.status, 0, gen.stderr || gen.stdout);
    const courseFile = path.join(dir, "hollow-two.json");
    const course = readJson(courseFile);
    assert.strictEqual(course.holes.length, 2, "the plan's hole count is the course, not the document's");
    assert.strictEqual(course.holes[0].par, 3);
    assert.strictEqual(course.holes[1].par, 5, "the plan's par override is what the course carries");
    assert.strictEqual(course.holes[1].teeVariant, "Yellow", "the gold tee plays the game's Yellow pad");
    assert.strictEqual(course.holes[1].pinVariant, "Blue", "pin B plays the game's Blue pin");
    // Game hole 1 is Studio hole 3: its basket sits where hole 3's A basket is.
    assert.ok(Math.abs(course.holes[0].mapBasketPosition.z - 600 * FT) < 0.02, `hole 1 basket z ${course.holes[0].mapBasketPosition.z}`);
    assert.ok(Math.abs(course.holes[1].mapBasketPosition.x - 130 * FT) < 0.02, `hole 2 basket x ${course.holes[1].mapBasketPosition.x}`);

    const outFile = path.join(dir, "recovered.plan.json");
    const exportResult = run("CourseLayouts.cjs", ["export", "--document", fixtureDoc, "--course", courseFile, "--out", outFile]);
    assert.strictEqual(exportResult.status, 0, exportResult.stderr || exportResult.stdout);
    const recovered = readJson(outFile);
    const blue = recovered.layouts.find((l) => l.id === "layout-blue");
    assert.strictEqual(blue.holeCount, 2, "a trimmed course exports its own hole count");
    assert.strictEqual(blue.holes["1"].source, 3, "the remapped hole is recovered from its tee and basket positions");
    assert.strictEqual(blue.holes["2"].source, 1);
    assert.strictEqual(blue.holes["2"].tee, "gold", "a tee the layout does not play uniformly is recorded per hole");
    assert.strictEqual(blue.holes["2"].pin, "b", "a pin the layout does not play uniformly is recorded per hole");
    assert.strictEqual(blue.holes["2"].par, 5, "a par the document does not say is recorded as an override");
    assert.strictEqual(recovered.courseId, "hollow-two");
}));

test("the CSV round-trips the plan, including remapped holes, pads, pins and par", () => withTempDir((dir) => {
    const planFile = writeJson(dir, {
        schemaVersion: 2,
        courseId: "hollow-two",
        defaultLayout: "layout-blue",
        layouts: [
            { id: "layout-blue", name: "Blue", tee: "blue", pin: "A", holeCount: 2,
              holes: { "1": { source: 3 }, "2": { source: 1, tee: "gold", pin: "B", par: 5 } } },
            { id: "layout-gold", name: "Gold", tee: "gold", pin: "B", holeCount: 3 },
        ],
    }, "plan.json");
    const csvFile = path.join(dir, "plan.csv");
    const out = run("CourseLayouts.cjs", ["csv-out", "--document", fixtureDoc, "--layout-file", planFile, "--out", csvFile]);
    assert.strictEqual(out.status, 0, out.stderr || out.stdout);
    const csv = fs.readFileSync(csvFile, "utf8");
    assert.ok(csv.startsWith("layout,pos,hole,pad,pin,par\n"), "a multi-layout file names the layout it fills");
    assert.ok(/^layout-blue,1,3,blue,A,$/m.test(csv), "a remapped hole carries its Studio hole number");

    const backFile = path.join(dir, "plan.readback.json");
    const inResult = run("CourseLayouts.cjs", ["csv-in", "--document", fixtureDoc, "--csv", csvFile, "--out", backFile]);
    assert.strictEqual(inResult.status, 0, inResult.stderr || inResult.stdout);
    const back = readJson(backFile);
    assert.strictEqual(back.schemaVersion, 2);
    assert.deepStrictEqual(back.layouts.map((l) => l.id), ["layout-blue", "layout-gold"]);
    const blue = back.layouts[0];
    assert.strictEqual(blue.holeCount, 2, "the plan keeps saying how many holes the course plays");
    assert.strictEqual(blue.holes["1"].source, 3);
    assert.strictEqual(blue.holes["2"].tee, "gold");
    assert.strictEqual(blue.holes["2"].pin, "b");
    assert.strictEqual(blue.holes["2"].par, 5);
    // The gold layout had no rows: it exports the holes it plays, so the CSV is the whole plan.
    assert.strictEqual(back.layouts[1].holeCount, 3);
    assert.strictEqual(back.layouts[1].holes["3"].tee, "gold", "a hole that plays its own Studio hole records no source");
}));

test("the older hole,tee,pin CSV still reads, and unusable rows are reported not guessed", () => withTempDir((dir) => {
    const legacyCsv = path.join(dir, "legacy.csv");
    fs.writeFileSync(legacyCsv, "hole,tee,pin\n1,white,A\n2,gold,B\n3,purple,C\n4,gold,Z\n5,gold,A,9\n6,gold,A,1,2\n");
    const outFile = path.join(dir, "legacy.plan.json");
    const result = run("CourseLayouts.cjs", ["csv-in", "--document", fixtureDoc, "--csv", legacyCsv, "--out", outFile]);
    assert.strictEqual(result.status, 0, result.stderr || result.stdout);
    const plan = readJson(outFile);
    const entry = plan.layouts[0];
    assert.strictEqual(entry.holes["1"].tee, "white", "the three-column form's tee is the document's level");
    assert.strictEqual(entry.holes["2"].pin, "b");
    // A level the game has no pad for is named in the row rather than rounded to a nearby colour.
    assert.strictEqual(entry.holes["3"].tee, "purple");
    assert.strictEqual(entry.holes["3"].pad, undefined, "an unpadded level is not guessed onto a game pad");
    assert.match(result.stdout, /row 5: 'Z' is not a basket pin A-E/);
    assert.match(result.stdout, /row 6: too many columns for hole,tee,pin/);
    assert.match(result.stdout, /row 7: too many columns for hole,tee,pin/);
    assert.strictEqual(entry.holes["4"], undefined, "a bad pin is not written");
    assert.strictEqual(entry.holes["5"], undefined, "an over-long row is not written");
    assert.strictEqual(entry.holes["6"], undefined, "an over-long row is not written");
}));

test("the plan columns read a remapped hole, a pad, a pin and a par, and report what they cannot use", () => withTempDir((dir) => {
    const csv = path.join(dir, "plan.csv");
    fs.writeFileSync(csv, "pos,hole,pad,pin,par\n"
        + "1,3,blue,A\n2,,gold,B,5\n3,,purple,C\n4,,green,A,4\n5,,blue,B,9\n6,,blue,B,1,2\n7,,blue\n");
    const outFile = path.join(dir, "columns.plan.json");
    const result = run("CourseLayouts.cjs", ["csv-in", "--document", fixtureDoc, "--csv", csv, "--out", outFile]);
    assert.strictEqual(result.status, 0, result.stderr || result.stdout);
    const plan = readJson(outFile);
    const entry = plan.layouts[0];
    assert.strictEqual(entry.holes["1"].source, 3, "game hole 1 plays Studio hole 3");
    assert.strictEqual(entry.holes["1"].tee, "blue");
    assert.strictEqual(entry.holes["2"].tee, "gold");
    assert.strictEqual(entry.holes["2"].pin, "b");
    assert.strictEqual(entry.holes["2"].par, 5);
    assert.strictEqual(entry.holes["2"].pad, undefined, "gold already has a game pad, so no pad is recorded");
    assert.strictEqual(entry.holes["3"].tee, "purple");
    assert.strictEqual(entry.holes["4"].tee, "green");
    assert.strictEqual(entry.holes["7"].tee, "blue", "a partial row records only the columns it names");
    assert.strictEqual(entry.holes["7"].pin, undefined, "a blank pin leaves the layout's own pin alone");
    assert.strictEqual(entry.holeCount, 7, "the plan plays as many holes as the CSV names");
    assert.strictEqual(entry.pin, "a", "a plan whose holes play different pins leaves the layout's own pin alone");
    assert.match(result.stdout, /row 6: '9' is not a par of 1-8/);
    assert.match(result.stdout, /row 7: too many columns for pos,hole,pad,pin,par/);

    // Writing that plan back out names the level with no game pad, so it survives the round trip.
    const csvOut = path.join(dir, "plan.out.csv");
    const out = run("CourseLayouts.cjs", ["csv-out", "--document", fixtureDoc, "--layout-file", outFile, "--out", csvOut]);
    assert.strictEqual(out.status, 0, out.stderr || out.stdout);
    const written = fs.readFileSync(csvOut, "utf8");
    assert.match(written, /^1,3,blue,A,$/m);
    assert.match(written, /^3,,purple,C,$/m);
    assert.match(written, /^4,,green,A,4$/m);
}));

test("check says what a plan plays, which hole it comes from, and where the document cannot supply it", () => withTempDir((dir) => {
    const planFile = writeJson(dir, {
        schemaVersion: 2,
        defaultLayout: "layout-blue",
        layouts: [{
            id: "layout-blue", name: "Blue", tee: "blue", pin: "A", holeCount: 3,
            holes: {
                "1": { source: 3 },
                "2": { source: 1, tee: "gold", pin: "B" },
                "3": { source: 2, tee: "black", pin: "A" },
                "4": { source: 9 },
            },
        }],
    }, "plan.json");
    const result = run("CourseLayouts.cjs", ["check", "--document", fixtureDoc, "--layout-file", planFile]);
    assert.strictEqual(result.status, 0, result.stderr || result.stdout);
    assert.match(result.stdout, /2 holes played as blue\/A \(the plan says 3\)/);
    assert.match(result.stdout, /2 from a different Studio hole/);
    assert.match(result.stdout, /hole 3 .* has no black\/A pair/);
    assert.match(result.stdout, /hole 4 is outside the plan's 3 holes - not played/);
}));

test("the generator plays the plan: hole count, order, pads and pins, and both validators follow", () => withTempDir((dir) => {
    const planFile = writeJson(dir, {
        schemaVersion: 2,
        courseId: "hollow-mapped",
        defaultLayout: "layout-blue",
        layouts: [{
            id: "layout-blue", name: "Blue", tee: "blue", pin: "A", holeCount: 3,
            holes: {
                "1": { source: 3, pad: "black" },
                "2": { source: 2, pin: "B", par: 4 },
                "3": { source: 1, tee: "gold", pin: "B" },
            },
        }],
    }, "plan.json");
    const gen = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings", "--out", dir, "--layout-file", planFile, "--id", "hollow-mapped"]);
    assert.strictEqual(gen.status, 0, gen.stderr || gen.stdout);
    const course = readJson(path.join(dir, "hollow-mapped.json"));
    assert.deepStrictEqual(course.holes.map((h) => h.par), [3, 4, 3], "the plan's par override lands on the right game hole");
    assert.deepStrictEqual(course.holes.map((h) => h.teeVariant), ["Black", "Blue", "Yellow"], "the pad the plan names, or the document's own level, is the pad the game plays");
    assert.deepStrictEqual(course.holes.map((h) => h.pinVariant), ["Default", "Blue", "Blue"]);
    const doc = readFixture();
    const basketZ = (n) => doc.items.find((i) => i.type === "basket" && i.position === "A" && i.holeId === `hole-${n}`).y * FT;
    assert.ok(Math.abs(course.holes[0].mapBasketPosition.z - basketZ(3)) < 0.02, "game hole 1 plays Studio hole 3's basket");
    assert.ok(Math.abs(course.holes[2].mapBasketPosition.x - 130 * FT) < 0.02, "game hole 3 plays Studio hole 1's pin B basket");

    // The hole plan travels with the course record in provenance, so a rebuild names the same file.
    const provenance = readJson(path.join(dir, "provenance.json"));
    assert.match(provenance.holePlan || "", /plan\.json$/);

    const verify = run("VerifyGlideLineHoles.cjs", [fixtureDoc, path.join(dir, "hollow-mapped.json"), "--layout-file", planFile]);
    assert.strictEqual(verify.status, 0, verify.stdout + verify.stderr);
    assert.match(verify.stdout, /hole plan: plan\.json v2 plays 3 hole\(s\)/);
    assert.match(verify.stdout, /VALIDATION PASSED/);
    assert.match(verify.stdout, /from Studio hole/);

    // The package validator checks the bundle the course points at, so the temp folder carries a
    // stub bundle exactly like the other fixture does - no real scene data here.
    const mapDir = path.join(dir, "Maps", "hollow-mapped-map");
    fs.mkdirSync(mapDir, { recursive: true });
    fs.writeFileSync(path.join(mapDir, "scene.bundle"), "UnityFS 6.0 2022.3.1f1\0synthetic-fixture");

    const packageCheck = spawnSync("powershell", ["-NoProfile", "-ExecutionPolicy", "Bypass",
        "-File", path.join(repo, "Tools", "ValidateCoursePackage.ps1"),
        "-CoursePath", path.join(dir, "hollow-mapped.json"), "-PluginDirectory", dir], { encoding: "utf8" });
    assert.strictEqual(packageCheck.status, 0, packageCheck.stdout + packageCheck.stderr);
}));

test("a plan that asks for a tee the document does not carry is refused, not quietly dropped", () => withTempDir((dir) => {
    const planFile = writeJson(dir, {
        schemaVersion: 2,
        defaultLayout: "layout-blue",
        layouts: [{
            id: "layout-blue", name: "Blue", tee: "blue", pin: "A", holeCount: 2,
            holes: { "1": { source: 2 }, "2": { source: 1, tee: "purple", pin: "A" } },
        }],
    }, "impossible.plan.json");
    const gen = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings", "--out", dir, "--layout-file", planFile, "--id", "hollow-impossible"]);
    assert.strictEqual(gen.status, 1, "a plan the document cannot supply must fail");
    assert.match(gen.stderr, /has no purple\/A tee and basket/);
    assert.ok(!fs.existsSync(path.join(dir, "hollow-impossible.json")), "a refused plan writes no course");
}));

test("a version 1 layout file keeps the behaviour every course had before", () => withTempDir((dir) => {
    // Version 1 names a tee and pin per hole but no Studio hole: the document's own hole order stays
    // the course, and an unpairable hole keeps its base tee rather than being remapped.
    const v1File = writeJson(dir, {
        schemaVersion: 1,
        defaultLayout: "layout-blue",
        layouts: [{
            id: "layout-blue", name: "Blue", tee: "blue", pin: "A",
            holes: { "2": { tee: "gold", pin: "B" } },
        }],
    }, "v1.plan.json");
    const gen = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings", "--out", dir, "--layout-file", v1File, "--id", "hollow-v1"]);
    assert.strictEqual(gen.status, 0, gen.stderr || gen.stdout);
    const course = readJson(path.join(dir, "hollow-v1.json"));
    assert.strictEqual(course.holes.length, 3, "a version 1 file does not trim the course");
    assert.deepStrictEqual(course.holes.map((h) => h.par), [3, 3, 3], "a version 1 file carries no par override, so the document's pars stand");
    assert.deepStrictEqual(course.holes.map((h) => h.teeVariant), ["Default", "Default", "Default"], "an unmapped course plays the base course's pads");

    const check = run("CourseLayouts.cjs", ["check", "--document", fixtureDoc, "--layout-file", v1File]);
    assert.strictEqual(check.status, 0, check.stderr || check.stdout);
    assert.match(check.stdout, /3 holes played as blue\/A/);
    assert.ok(!/from a different Studio hole/.test(check.stdout), "version 1 carries no mapping");
}));

test("the shipped hole-plan example reads against the document it names", () => withTempDir((dir) => {
    const outFile = path.join(dir, "example-plan.json");
    const result = run("CourseLayouts.cjs", ["csv-in", "--document", fixtureDoc,
        "--csv", path.join(repo, "Tools", "Samples", "hole-plan.example.csv"), "--out", outFile]);
    assert.strictEqual(result.status, 0, result.stderr || result.stdout);
    const plan = readJson(outFile);
    assert.strictEqual(plan.schemaVersion, 2, "the example is the version that carries hole mapping");
    assert.strictEqual(plan.layouts.length, 2, "the example's layout column fills both layouts");
    assert.strictEqual(plan.layouts[0].holes["2"].source, 3, "the example's remapped hole stays named");
    assert.strictEqual(plan.layouts[0].holes["2"].par, 4);
    assert.strictEqual(plan.layouts[1].tee, "gold");

    // Writing it back out gives the same header, so the example is the format rather than a paraphrase.
    const csvOut = path.join(dir, "example.csv");
    const back = run("CourseLayouts.cjs", ["csv-out", "--document", fixtureDoc, "--layout-file", outFile, "--out", csvOut]);
    assert.strictEqual(back.status, 0, back.stderr || back.stdout);
    assert.match(fs.readFileSync(csvOut, "utf8"), /^layout,pos,hole,pad,pin,par$/m);
}));
