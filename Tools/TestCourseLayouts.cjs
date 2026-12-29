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
        }, {
            id: "layout-gold", name: "Gold", tee: "gold", pin: "B", holeCount: 2,
            holes: { "1": { source: 3 }, "2": { source: 1 } },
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
    const exportResult = run("CourseLayouts.cjs", ["export", "--document", fixtureDoc, "--course", courseFile, "--plan", planFile, "--out", outFile]);
    assert.strictEqual(exportResult.status, 0, exportResult.stderr || exportResult.stdout);
    const recovered = readJson(outFile);
    assert.deepStrictEqual(recovered.layouts.map((l) => l.id), ["blue", "gold"], "every installed layout is recovered");
    assert.strictEqual(recovered.installedCourse, true);
    const blue = recovered.layouts.find((l) => l.id === "blue");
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

test("a version 1 layout file keeps hole order and carries its selected variants", () => withTempDir((dir) => {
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
    assert.deepStrictEqual(course.holes.map((h) => h.teeVariant), ["Blue", "Yellow", "Blue"], "the selected pads are written even for a version 1 plan");
    assert.deepStrictEqual(course.holes.map((h) => h.pinVariant), ["Default", "Blue", "Default"], "the selected pins are written even for a version 1 plan");

    const check = run("CourseLayouts.cjs", ["check", "--document", fixtureDoc, "--layout-file", v1File]);
    assert.strictEqual(check.status, 0, check.stderr || check.stdout);
    assert.match(check.stdout, /3 holes played as blue\/A/);
    assert.ok(!/from a different Studio hole/.test(check.stdout), "version 1 carries no mapping");
}));

test("a v1 saved plan disambiguates layouts whose tee positions coincide", () => withTempDir((dir) => {
    const savedPlan = writeJson(dir, {
        schemaVersion: 1,
        courseId: "hollow-v1-saved",
        defaultLayout: "layout-blue",
        layouts: [{
            id: "layout-blue", name: "Blue", tee: "blue", pin: "A",
        }, {
            id: "layout-gold", name: "Gold", tee: "gold", pin: "B",
        }],
    }, "saved-v1.plan.json");
    const originalDir = path.join(dir, "original-v1");
    const gen = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings",
        "--out", originalDir, "--layout-file", savedPlan, "--id", "hollow-v1-saved"]);
    assert.strictEqual(gen.status, 0, gen.stderr || gen.stdout);
    const courseFile = path.join(originalDir, "hollow-v1-saved.json");
    const recoveredFile = path.join(dir, "recovered-v1.plan.json");
    const exported = run("CourseLayouts.cjs", ["export", "--document", fixtureDoc,
        "--course", courseFile, "--plan", savedPlan, "--out", recoveredFile]);
    assert.strictEqual(exported.status, 0, exported.stderr || exported.stdout);
    const recovered = readJson(recoveredFile);
    assert.deepStrictEqual(recovered.layouts.map((l) => l.id), ["blue", "gold"]);
    const blue = recovered.layouts.find((l) => l.id === "blue");
    const gold = recovered.layouts.find((l) => l.id === "gold");
    assert.strictEqual(blue.holes["1"].tee, "blue");
    assert.strictEqual(blue.holes["1"].pin, "a");
    assert.strictEqual(gold.holes["1"].tee, "gold");
    assert.strictEqual(gold.holes["1"].pin, "b");
    // A legacy plan's explicit document selection repairs the old White/A omission; a genuinely
    // missing pairing still uses the installed fallback in the next test.
    assert.strictEqual(blue.holes["1"].pad, "blue");
    assert.strictEqual(blue.holes["1"].pinVariant, "a");
    assert.strictEqual(gold.holes["1"].pad, "yellow");
    assert.strictEqual(gold.holes["1"].pinVariant, "b");
}));

test("a course whose variants were dropped rebuilds them from the matched tee and basket", () => withTempDir((dir) => {
    // The old generator wrote layout geometry but no tee/pin variants, so every layout
    // inherited White/A. Reading such a course back must take the pad and pin from the
    // tee and basket the positions match, not from the Default fallback the course carries.
    const planFile = writeJson(dir, {
        schemaVersion: 2,
        courseId: "dropped-variants",
        defaultLayout: "layout-blue",
        layouts: [
            { id: "layout-blue", name: "Blue", tee: "blue", pin: "A", holeCount: 3,
              holes: { "1": { source: 1, tee: "blue", pin: "A" }, "2": { source: 2, tee: "blue", pin: "A" }, "3": { source: 3, tee: "blue", pin: "A" } } },
            { id: "layout-gold", name: "Gold", tee: "gold", pin: "B", holeCount: 3,
              holes: { "1": { source: 1, tee: "gold", pin: "B" }, "2": { source: 2, tee: "gold", pin: "B" }, "3": { source: 3, tee: "gold", pin: "B" } } },
        ],
    }, "dropped.plan.json");
    const gen = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings", "--out", dir, "--layout-file", planFile, "--id", "dropped-variants"]);
    assert.strictEqual(gen.status, 0, gen.stderr || gen.stdout);
    const courseFile = path.join(dir, "dropped-variants.json");
    const course = readJson(courseFile);
    // Drop every variant the way the old generator did: base holes and overrides alike
    // fall back to Default, so a layout's tee and pin exist only in its geometry.
    for (const hole of course.holes) { hole.teeVariant = "Default"; hole.pinVariant = "Default"; }
    for (const layout of course.layouts) for (const hole of layout.holes || []) { delete hole.teeVariant; delete hole.pinVariant; }
    writeJson(dir, course, "dropped-variants.json");
    const recoveredFile = path.join(dir, "recovered.plan.json");
    const exported = run("CourseLayouts.cjs", ["export", "--document", fixtureDoc, "--course", courseFile, "--plan", planFile, "--out", recoveredFile]);
    assert.strictEqual(exported.status, 0, exported.stderr || exported.stdout);
    const recovered = readJson(recoveredFile);
    const blue = recovered.layouts.find((l) => l.id === "blue");
    const gold = recovered.layouts.find((l) => l.id === "gold");
    assert.strictEqual(blue.holes["1"].pad, "blue", "the blue tee position names the Blue pad, not the Default fallback");
    assert.strictEqual(blue.holes["1"].pinVariant, "a");
    assert.strictEqual(gold.holes["1"].pad, "yellow", "the gold tee position names the Yellow pad");
    assert.strictEqual(gold.holes["1"].pinVariant, "b", "the B basket position names the Blue pin");
    const rebuiltDir = path.join(dir, "rebuilt");
    const regen = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings", "--out", rebuiltDir, "--layout-file", recoveredFile, "--id", "dropped-variants"]);
    assert.strictEqual(regen.status, 0, regen.stderr || regen.stdout);
    const rebuilt = readJson(path.join(rebuiltDir, "dropped-variants.json"));
    assert.deepStrictEqual(rebuilt.holes.map((h) => [h.teeVariant, h.pinVariant]), [["Blue", "Default"], ["Blue", "Default"], ["Blue", "Default"]], "the default layout rebuilds its own tee and pin");
    const goldEntry = rebuilt.layouts.find((l) => l.id === "gold");
    assert.deepStrictEqual(goldEntry.holes.map((h) => [h.teeVariant, h.pinVariant]), [["Yellow", "Blue"], ["Yellow", "Blue"], ["Yellow", "Blue"]], "the gold layout rebuilds Yellow tees and Blue pins on every hole");
}));

test("a legacy saved plan reads the installed fallback instead of inventing a pair", () => withTempDir((dir) => {
    const doc = readFixture();
    doc.activeLayout = "layout-white";
    doc.layouts = [
        { id: "layout-white", name: "White", tee: "white", pin: "A" },
        { id: "layout-blue", name: "Blue", tee: "blue", pin: "A" },
    ];
    // Turn the fixture's gold tees into the white base, and remove Blue's tee on hole 3.
    // The old generator therefore falls back to the installed white/Default hole there.
    doc.items = doc.items.map((item) => {
        if (item.type === "tee" && item.level === "gold") return { ...item, level: "white" };
        if (item.type === "tee" && item.level === "blue" && item.holeId === "hole-3") return null;
        return item;
    }).filter(Boolean);
    const documentFile = writeJson(dir, doc, "legacy-fallback.dgcourse.json");
    const savedPlan = writeJson(dir, {
        schemaVersion: 1,
        courseId: "legacy-fallback",
        defaultLayout: "layout-white",
        layouts: [
            { id: "layout-white", name: "White", tee: "white", pin: "A" },
            { id: "layout-blue", name: "Blue", tee: "blue", pin: "A",
              holes: { "3": { tee: "blue", pin: "A" } } },
        ],
    }, "legacy-fallback.plan.json");
    const gen = run("UnitySceneBuild/gen-course-json.cjs", [documentFile, "--base-course", "MinokaSprings",
        "--out", dir, "--layout-file", savedPlan, "--id", "legacy-fallback"]);
    assert.strictEqual(gen.status, 0, gen.stderr || gen.stdout);
    const courseFile = path.join(dir, "legacy-fallback.json");
    const outFile = path.join(dir, "recovered-fallback.plan.json");
    const exported = run("CourseLayouts.cjs", ["export", "--document", documentFile,
        "--course", courseFile, "--plan", savedPlan, "--out", outFile]);
    assert.strictEqual(exported.status, 0, exported.stderr || exported.stdout);
    const recovered = readJson(outFile);
    assert.deepStrictEqual(recovered.layouts.map((l) => l.id), ["white", "blue"]);
    const blue = recovered.layouts.find((l) => l.id === "blue");
    assert.strictEqual(blue.holes["3"].tee, "white", "the actual installed base tee is recovered");
    assert.strictEqual(blue.holes["3"].pin, "a");
    assert.strictEqual(blue.holes["3"].pad, "white", "the legacy Default pad is not rewritten as Blue");
    assert.strictEqual(blue.holes["3"].pinVariant, "a");
}));

test("installed OB zones are refused instead of being dropped", () => withTempDir((dir) => {
    const generated = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings",
        "--out", dir, "--id", "ob-zones-course"]);
    assert.strictEqual(generated.status, 0, generated.stderr || generated.stdout);
    const courseFile = path.join(dir, "ob-zones-course.json");
    const course = readJson(courseFile);
    course.holes[0].obZones = [{}];
    writeJson(dir, course, "ob-zones-course.json");
    const outFile = path.join(dir, "ob-zones.plan.json");
    const exported = run("CourseLayouts.cjs", ["export", "--document", fixtureDoc,
        "--course", courseFile, "--out", outFile]);
    assert.notStrictEqual(exported.status, 0, "an unsupported installed OB zone must stop the export");
    assert.match(exported.stdout + exported.stderr, /OB zones/);
    assert.ok(!fs.existsSync(outFile), "the refused export writes no partial plan");
}));

test("an installed course with no layouts stays single-layout", () => withTempDir((dir) => {
    const planFile = path.join(dir, "source.plan.json");
    const plan = run("CourseLayouts.cjs", ["export", "--document", fixtureDoc, "--out", planFile]);
    assert.strictEqual(plan.status, 0, plan.stderr || plan.stdout);
    const sourcePlan = readJson(planFile);
    sourcePlan.courseId = "single-course";
    writeJson(dir, sourcePlan, "source.plan.json");
    const generated = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings",
        "--out", dir, "--id", "single-course", "--layout", "layout-blue"]);
    assert.strictEqual(generated.status, 0, generated.stderr || generated.stdout);
    const courseFile = path.join(dir, "single-course.json");
    const course = readJson(courseFile);
    course.layouts = [];
    writeJson(dir, course, "single-course.json");
    const recoveredFile = path.join(dir, "single-recovered.plan.json");
    const exported = run("CourseLayouts.cjs", ["export", "--document", fixtureDoc,
        "--course", courseFile, "--plan", planFile, "--out", recoveredFile]);
    assert.strictEqual(exported.status, 0, exported.stderr || exported.stdout);
    const recovered = readJson(recoveredFile);
    assert.strictEqual(recovered.courseHasLayouts, false, "an empty installed layout array is not a layout list");
    assert.strictEqual(recovered.layouts.length, 1);
    const rebuiltDir = path.join(dir, "rebuilt");
    const rebuilt = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings",
        "--out", rebuiltDir, "--layout-file", recoveredFile, "--id", "single-rebuilt"]);
    assert.strictEqual(rebuilt.status, 0, rebuilt.stderr || rebuilt.stdout);
    const rebuiltCourse = readJson(path.join(rebuiltDir, "single-rebuilt.json"));
    assert.ok(!Array.isArray(rebuiltCourse.layouts) || rebuiltCourse.layouts.length === 0,
        "rebuilding does not invent a layout picker for a course that had none");
}));

test("a full rebuild recovers every custom installed layout and applies newer geometry", () => withTempDir((dir) => {
    const originalPlan = writeJson(dir, {
        schemaVersion: 2,
        courseId: "hollow-custom",
        installedCourse: true,
        courseHasLayouts: true,
        defaultLayout: "custom-default",
        layouts: [{
            id: "custom-default", name: "Custom Default", tee: "blue", pin: "A", holeCount: 3,
            holes: {
                "1": { source: 3, pad: "black" },
                "2": { source: 1, tee: "gold", pin: "B", par: 5, pad: "red", pinVariant: "c", length: 77 },
                "3": { source: 2 },
            },
        }, {
            id: "custom-variant", name: "Custom Variant", tee: "gold", pin: "B", holeCount: 3,
            holes: {
                "1": { source: 3, pad: "yellow", pinVariant: "b" },
                "2": { source: 1, tee: "gold", pin: "B", par: 4, length: 88 },
                "3": { source: 2, tee: "blue", pin: "A", pad: "blue", pinVariant: "a", par: 6 },
            },
        }],
    }, "custom.plan.json");
    const originalDir = path.join(dir, "original");
    const gen = run("UnitySceneBuild/gen-course-json.cjs", [fixtureDoc, "--base-course", "MinokaSprings",
        "--out", originalDir, "--layout-file", originalPlan, "--id", "hollow-custom"]);
    assert.strictEqual(gen.status, 0, gen.stderr || gen.stdout);
    const original = readJson(path.join(originalDir, "hollow-custom.json"));
    assert.deepStrictEqual(original.layouts.map((l) => l.id), ["custom-default", "custom-variant"]);
    assert.strictEqual(original.layouts.find((l) => l.default).id, "custom-default");

    const recoveredFile = path.join(dir, "recovered-custom.plan.json");
    const exported = run("CourseLayouts.cjs", ["export", "--document", fixtureDoc,
        "--course", path.join(originalDir, "hollow-custom.json"), "--plan", originalPlan, "--out", recoveredFile]);
    assert.strictEqual(exported.status, 0, exported.stderr || exported.stdout);
    const recovered = readJson(recoveredFile);
    assert.strictEqual(recovered.installedCourse, true);
    assert.deepStrictEqual(recovered.layouts.map((l) => l.id), ["custom-default", "custom-variant"]);

    const movedDoc = readFixture();
    for (const item of movedDoc.items) {
        if (item.type === "tee" || item.type === "basket") { item.x += 10; item.y += 20; }
    }
    const movedFile = writeJson(dir, movedDoc, "moved.dgcourse.json");
    const rebuiltDir = path.join(dir, "rebuilt");
    const rebuild = run("UnitySceneBuild/gen-course-json.cjs", [movedFile, "--base-course", "MinokaSprings",
        "--out", rebuiltDir, "--layout-file", recoveredFile, "--id", "hollow-rebuilt"]);
    assert.strictEqual(rebuild.status, 0, rebuild.stderr || rebuild.stdout);
    const rebuilt = readJson(path.join(rebuiltDir, "hollow-rebuilt.json"));
    assert.deepStrictEqual(rebuilt.layouts.map((l) => l.id), ["custom-default", "custom-variant"],
        "the rebuild keeps both custom ids, not only the document's layouts");
    assert.strictEqual(rebuilt.layouts.find((l) => l.default).id, "custom-default");
    assert.deepStrictEqual(rebuilt.holes.map((h) => [h.par, h.teeVariant, h.pinVariant]),
        original.holes.map((h) => [h.par, h.teeVariant, h.pinVariant]), "the default layout keeps every hole choice");
    assert.ok(Math.abs(rebuilt.holes[0].mapTeePosition.x - (original.holes[0].mapTeePosition.x + 10 * FT)) < 0.02,
        "the newer document supplies the moved tee geometry");

    const effective = (course, id) => {
        const layout = course.layouts.find((l) => l.id === id);
        const overrides = new Map((layout.holes || []).map((hole) => [hole.hole, hole]));
        return course.holes.map((hole, index) => Object.assign({}, hole, overrides.get(index + 1) || {}));
    };
    assert.deepStrictEqual(effective(rebuilt, "custom-variant").map((h) => [h.par, h.teeVariant, h.pinVariant]),
        effective(original, "custom-variant").map((h) => [h.par, h.teeVariant, h.pinVariant]),
        "the non-default layout keeps every hole choice too");

    const rebuiltData = path.join(dir, "rebuilt-data");
    const data = run("UnitySceneBuild/gen-unity-data.cjs", [movedFile, rebuiltData, "--layout-file", recoveredFile]);
    assert.strictEqual(data.status, 0, data.stderr || data.stdout);
    const verify = run("VerifyGlideLineHoles.cjs", [movedFile, path.join(rebuiltDir, "hollow-rebuilt.json"),
        path.join(rebuiltData, "trees.json"), "--layout-file", recoveredFile]);
    assert.strictEqual(verify.status, 0, verify.stdout + verify.stderr);
    assert.match(verify.stdout, /layout custom-variant .* override hole\(s\) match the document/);
    assert.match(verify.stdout, /VALIDATION PASSED/);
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
