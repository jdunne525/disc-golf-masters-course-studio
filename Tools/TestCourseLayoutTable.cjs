"use strict";

// Covers the Course Editor's hole & tee table: the tee/pin choices it writes as a layout override,
// the hole-count rules, and the CSV it exports and reads back. The editor scripts run in an isolated
// context with stubbed DOM plumbing, so no browser and no installed course are involved.

const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const test = require("node:test");

const editorSource = path.join(path.resolve(__dirname, ".."), "CourseEditor");

function makeEditorContext() {
  const toasts = [];
  const elements = new Map();
  function element(id) {
    if (!elements.has(id)) {
      elements.set(id, {
        id: id,
        innerHTML: "",
        value: "",
        textContent: "",
        dataset: {},
        options: [],
        files: [],
        classList: { add: function () { }, remove: function () { } },
        getContext() { return { clearRect() { }, fillRect() { }, beginPath() { }, moveTo() { }, lineTo() { }, arc() { }, stroke() { }, fill() { }, closePath() { } }; },
        addEventListener() { },
        querySelectorAll() { return []; }
      });
    }
    return elements.get(id);
  }

  const context = vm.createContext({
    window: { DGM_BUILTIN_COURSES: { courses: [] } },
    document: {
      getElementById: element,
      createElement: function () { return element("generated-" + elements.size); }
    },
    localStorage: { getItem: function () { return null; }, setItem: function () { } },
    FileReader: function () {
      return {
        readAsText: function (file) { this.result = file.text; if (this.onload) this.onload(); },
        onload: null,
        onerror: null
      };
    },
    downloadText: function (text, fileName) { context.downloads.push({ fileName: fileName, text: text }); },
    downloads: [],
    toasts: toasts,
    setTimeout: function () { return 1; },
    clearTimeout: function () { },
    renderEditor: function () { context.renderCount++; },
    renderCount: 0,
    mapNormToWorld: function () { return { x: 0, y: 0, z: 0 }; }
  });

  for (const file of ["app-core.js", "app-layouts.js"]) {
    vm.runInContext(fs.readFileSync(path.join(editorSource, file), "utf8"), context, { filename: file });
  }
  // app-core declares its own toast; wrap it so the test reads the messages the panel shows.
  vm.runInContext("originalToast = toast; toast = function (message) { toasts.push(message); originalToast(message); };", context);
  return context;
}

function run(context, source) {
  return vm.runInContext(source, context);
}

function seedCourse(context, layoutCount) {
  run(context, `
    state.draft = {
      id: "table-fixture", name: "Table Fixture", baseCourse: "CanonPark", sourceMode: "original",
      description: "Synthetic layout table fixture",
      holes: [
        { par: 3, lengthMeters: 60, teeVariant: "Default", pinVariant: "Default", teeEnabled: false, cardEnabled: false, basketEnabled: true, mapAnchors: { tee: [0, .4], basket: [0, .6] }, teeYawDegrees: 0, basketYawDegrees: 0 },
        { par: 4, lengthMeters: 120, teeVariant: "Default", pinVariant: "Default", teeEnabled: false, cardEnabled: false, basketEnabled: true, mapAnchors: { tee: [0, .4], basket: [0, .6] }, teeYawDegrees: 0, basketYawDegrees: 0 }
      ],
      layouts: null
    };
    state.editingLayoutIndex = -1;
    state.holeIndex = 0;
    ${layoutCount ? `state.draft.layouts = Array.from({ length: ${layoutCount} }, function (unused, index) { return { id: "layout-" + index, name: "Layout " + index, default: false, holes: [] }; });` : ""}
  `);
}

test("tee and pin spellings fold onto the game's variant names", function () {
  const context = makeEditorContext();
  assert.equal(run(context, 'normalizeTeeVariant("white")'), "Default");
  assert.equal(run(context, 'normalizeTeeVariant("GOLD")'), "Yellow");
  assert.equal(run(context, 'normalizeTeeVariant("black")'), "Black");
  assert.equal(run(context, 'normalizeTeeVariant("mauve")'), "");
  assert.equal(run(context, 'normalizePinVariant("b")'), "Blue");
  assert.equal(run(context, 'normalizePinVariant("Red")'), "Red");
  assert.equal(run(context, 'normalizePinVariant("F")'), "");
  assert.equal(run(context, 'pinCsvLetter("Yellow")'), "D");
  assert.equal(run(context, 'teeCsvWord("Default")'), "white");
});

test("the table writes the base holes when no layout is being edited", function () {
  const context = makeEditorContext();
  seedCourse(context);
  assert.equal(run(context, 'applyLayoutTableSelection(1, "teeVariant", "Red")'), true);
  assert.equal(run(context, 'applyLayoutTableSelection(1, "pinVariant", "Blue")'), true);
  assert.equal(run(context, 'state.draft.holes[0].teeVariant'), "Red");
  assert.equal(run(context, 'state.draft.holes[0].pinVariant'), "Blue");
  assert.equal(run(context, 'state.draft.layouts'), null, "filling base holes creates no layouts");
  assert.equal(run(context, 'layoutTableCell(2).tee'), "Default");
});

test("under a layout the table stores only the difference from the base hole", function () {
  const context = makeEditorContext();
  seedCourse(context, 1);
  run(context, 'state.editingLayoutIndex = 0');
  assert.equal(run(context, 'applyLayoutTableSelection(1, "teeVariant", "Red")'), true);
  assert.deepEqual(run(context, 'JSON.stringify(state.draft.layouts[0].holes)'),
    JSON.stringify([{ hole: 1, teeVariant: "Red" }]));

  // Choosing the base colour again drops the field; a hole with no other difference is dropped.
  assert.equal(run(context, 'applyLayoutTableSelection(1, "teeVariant", "white")'), true);
  assert.deepEqual(run(context, 'JSON.stringify(state.draft.layouts[0].holes)'), JSON.stringify([]));
  assert.equal(run(context, 'layoutTableCell(1).tee'), "Default");

  // A hole that also carries a moved tee keeps that override when only the colour is reverted.
  run(context, 'state.draft.layouts[0].holes = [{ hole: 2, lengthMeters: 90, teeVariant: "Red" }]');
  assert.equal(run(context, 'applyLayoutTableSelection(2, "teeVariant", "Red")'), true);
  assert.equal(run(context, 'applyLayoutTableSelection(2, "teeVariant", "Default")'), true);
  assert.deepEqual(run(context, 'JSON.stringify(state.draft.layouts[0].holes)'),
    JSON.stringify([{ hole: 2, lengthMeters: 90 }]));
  assert.equal(run(context, 'layoutTableCell(2).tee'), "Default");
  assert.equal(run(context, 'layoutTableCell(2).pin'), "Default");
});

test("the hole count control grows the course and trims overrides past the last hole", function () {
  const context = makeEditorContext();
  seedCourse(context, 1);
  run(context, 'state.editingLayoutIndex = 0');
  run(context, 'applyLayoutTableSelection(2, "pinVariant", "Blue")');

  assert.equal(run(context, 'changeCourseHoleCount(5)'), 2);
  assert.equal(run(context, 'state.draft.holes.length'), 5);
  assert.equal(run(context, 'state.draft.holes[4].par'), 3);
  assert.equal(run(context, 'layoutTableCell(5).tee'), "Default");

  assert.equal(run(context, 'changeCourseHoleCount(2)'), 5);
  assert.equal(run(context, 'state.draft.holes.length'), 2);
  assert.deepEqual(run(context, 'JSON.stringify(state.draft.layouts[0].holes)'),
    JSON.stringify([{ hole: 2, pinVariant: "Blue" }]));

  run(context, 'setLayoutTableHoleCount("0")');
  assert.equal(run(context, 'state.draft.holes.length'), 2, "an invalid count leaves the course alone");
  assert.match(context.toasts.at(-1), /1-18 holes/);
});

test("the CSV round-trips the table the panel shows", function () {
  const context = makeEditorContext();
  seedCourse(context, 1);
  run(context, 'state.editingLayoutIndex = 0');
  run(context, 'applyLayoutTableSelection(1, "teeVariant", "Red")');
  run(context, 'applyLayoutTableSelection(1, "pinVariant", "Yellow")');

  const csv = run(context, 'layoutTableCsvText()');
  assert.equal(csv, "hole,tee,pin\n1,red,D\n2,white,A\n");

  const parsed = run(context, 'parseLayoutTableCsv(' + JSON.stringify(csv) + ')');
  assert.equal(JSON.stringify(parsed.rows), JSON.stringify([
    { hole: 1, tee: "Red", pin: "Yellow", layoutLabel: "" },
    { hole: 2, tee: "Default", pin: "Default", layoutLabel: "" }
  ]));
  assert.equal(JSON.stringify(parsed.skipped), "[]");
});

test("CSV rows outside the table are reported instead of guessed", function () {
  const context = makeEditorContext();
  seedCourse(context);
  const csv = [
    "# a comment the importer ignores",
    "hole,tee,pin",
    "",
    "3,gold,c",
    "4,mauve,A",
    "5,white,F",
    "twenty,white,A",
    "white-a,6,blue,B"
  ].join("\n");
  const parsed = run(context, 'parseLayoutTableCsv(' + JSON.stringify(csv) + ')');
  assert.equal(JSON.stringify(parsed.rows), JSON.stringify([
    { hole: 3, tee: "Yellow", pin: "Red", layoutLabel: "" },
    { hole: 6, tee: "Blue", pin: "Blue", layoutLabel: "white-a" }
  ]));
  assert.equal(JSON.stringify(parsed.skipped.map(function (item) { return item.line; })), "[5,6,7]");
});

test("importing a CSV fills holes, grows the course, and skips other layouts", function () {
  const context = makeEditorContext();
  seedCourse(context, 2);
  run(context, 'state.editingLayoutIndex = 1');

  const file = {
    name: "table-fixture-layout-1-hole-tee.csv",
    text: "hole,tee,pin\n1,blue,A\n2,red,C\n4,gold,B\n"
  };
  run(context, 'importLayoutTableCsv(' + JSON.stringify(file) + ')');

  assert.equal(run(context, 'state.draft.holes.length'), 4, "the course grew to the CSV's last hole");
  assert.equal(run(context, 'state.draft.layouts[1].holes[0].teeVariant'), "Blue");
  assert.equal(run(context, 'state.draft.layouts[1].holes[1].teeVariant'), "Red");
  assert.equal(run(context, 'state.draft.layouts[1].holes[1].pinVariant'), "Red");
  assert.equal(run(context, 'state.draft.layouts[1].holes[2].teeVariant'), "Yellow", "the CSV's gold tee became the Yellow variant");
  assert.equal(run(context, 'state.draft.layouts[1].holes.find(function (item) { return item.hole === 4; }).pinVariant'), "Blue");
  assert.equal(run(context, 'state.draft.holes[0].teeVariant'), "Default", "the base holes stay white");
  assert.match(context.toasts.at(-1), /grew to 4 holes/);

  // Rows naming another layout are left alone rather than written into this one.
  const foreign = { name: "other.csv", text: "layout,hole,tee,pin\nlayout-0,1,black,A\nlayout-1,3,red,A\n" };
  run(context, 'importLayoutTableCsv(' + JSON.stringify(foreign) + ')');
  assert.equal(run(context, 'state.draft.layouts[0].holes.length'), 0, "the other layout keeps its own rows out");
  assert.equal(run(context, 'state.draft.layouts[1].holes.find(function (item) { return item.hole === 3; }).teeVariant'), "Red");
  assert.match(context.toasts.at(-1), /1 row\(s\) for other layouts were skipped/);

  const empty = { name: "empty.csv", text: "# nothing here\n" };
  run(context, 'importLayoutTableCsv(' + JSON.stringify(empty) + ')');
  assert.match(context.toasts.at(-1), /no hole,tee,pin rows/);
});

test("exporting the table writes a file named for the layout it fills", function () {
  const context = makeEditorContext();
  seedCourse(context, 1);
  run(context, 'state.editingLayoutIndex = 0');
  run(context, 'applyLayoutTableSelection(1, "teeVariant", "Black")');
  run(context, 'exportLayoutTableCsv()');
  assert.equal(context.downloads.length, 1);
  assert.equal(context.downloads[0].fileName, "table-fixture-layout-0-hole-tee.csv");
  assert.equal(context.downloads[0].text, "hole,tee,pin\n1,black,A\n2,white,A\n");

  context.downloads.length = 0;
  run(context, 'state.editingLayoutIndex = -1');
  run(context, 'exportLayoutTableCsv()');
  assert.equal(context.downloads[0].fileName, "table-fixture-base-hole-tee.csv");
});
