"use strict";

// Course layouts panel: one course, several selectable tee variants. A layout stores per-hole
// overrides over the base holes; holes it does not override play the base (typically white) hole.
// Selecting a layout makes the map and the hole inspector edit that variant's tee positions.

function renderLayoutPanel() {
  const list = byId("layout-list");
  if (!list || !state.draft) return;
  const layouts = Array.isArray(state.draft.layouts) ? state.draft.layouts : (state.draft.layouts = []);
  if (state.editingLayoutIndex >= layouts.length) state.editingLayoutIndex = -1;
  const editing = editingLayout();
  byId("layouts-summary").textContent = layouts.length
    ? layouts.length + (layouts.length === 1 ? " layout" : " layouts") + (editing ? " · editing " + editing.name : " · editing base holes")
    : "Single layout · base holes";
  if (!layouts.length) {
    list.innerHTML = '<div class="empty-zones">No layouts yet. The course plays its base holes; add a layout to give selected holes their own tees.</div>';
  } else {
    list.innerHTML = layouts.map(function (layout, index) {
      const overrides = Array.isArray(layout.holes) ? layout.holes.length : 0;
      return '<div class="layout-row' + (state.editingLayoutIndex === index ? " active" : "") + '">' +
        '<input class="layout-name" data-layout-name="' + index + '" value="' + escapeAttr(layout.name || layout.id) + '" maxlength="64" aria-label="Layout name">' +
        '<small>' + (layout.default ? "DEFAULT · " : "") + overrides + (overrides === 1 ? " hole" : " holes") + ' overridden</small>' +
        '<span class="layout-row-actions">' +
        (state.editingLayoutIndex === index
          ? '<button class="inspector-button" data-layout-action="stop-editing" data-index="' + index + '">Editing</button>'
          : '<button class="inspector-button" data-layout-action="edit" data-index="' + index + '">Edit</button>') +
        (layout.default ? "" : '<button class="inspector-button" data-layout-action="default" data-index="' + index + '">Make default</button>') +
        '<button class="layout-delete" data-layout-action="delete" data-index="' + index + '" title="Delete layout" aria-label="Delete ' + escapeAttr(layout.name || "layout") + '">×</button>' +
        '</span></div>';
    }).join("");
  }
  list.querySelectorAll("[data-layout-name]").forEach(function (input) {
    input.addEventListener("change", function () {
      const layout = layouts[Number(input.dataset.layoutName)];
      if (!layout) return;
      layout.name = String(input.value || "").trim().slice(0, 64) || layout.id;
      renderEditor();
    });
  });
  list.querySelectorAll("[data-layout-action]").forEach(function (button) {
    button.addEventListener("click", function () {
      const index = Number(button.dataset.index);
      if (button.dataset.layoutAction === "edit") selectEditTarget(index);
      else if (button.dataset.layoutAction === "stop-editing") selectEditTarget(-1);
      else if (button.dataset.layoutAction === "default") makeLayoutDefault(index);
      else if (button.dataset.layoutAction === "delete") deleteCourseLayout(index);
    });
  });
  const addButton = byId("add-layout");
  if (addButton && !addButton.dataset.bound) {
    addButton.dataset.bound = "1";
    addButton.addEventListener("click", addCourseLayout);
  }
  const baseButton = byId("edit-base-holes");
  if (baseButton && !baseButton.dataset.bound) {
    baseButton.dataset.bound = "1";
    baseButton.addEventListener("click", function () { selectEditTarget(-1); });
  }
}
function addCourseLayout() {
  if (!state.draft) return;
  if (!Array.isArray(state.draft.layouts)) state.draft.layouts = [];
  if (state.draft.layouts.length >= 12) { toast("A course carries at most 12 layouts."); return; }
  let index = state.draft.layouts.length + 1;
  while (state.draft.layouts.some(function (layout) { return layout.id === "layout-" + index; })) index++;
  const layout = { id: "layout-" + index, name: "Layout " + index, default: state.draft.layouts.length === 0, holes: [] };
  state.draft.layouts.push(layout);
  state.editingLayoutIndex = state.draft.layouts.length - 1;
  renderEditor();
  toast("Added '" + layout.name + "'. Drag the tee on the map to give this layout its own positions; holes you do not move keep the base holes.");
}
function selectEditTarget(index) {
  state.editingLayoutIndex = index;
  renderEditor();
  if (index >= 0) {
    const layout = editingLayout();
    toast("Editing the '" + (layout ? layout.name : "") + "' layout. Moved tees and lengths override this hole; other holes keep the base holes.");
  } else {
    toast("Editing the base holes.");
  }
}
function makeLayoutDefault(index) {
  const layouts = state.draft && state.draft.layouts;
  if (!Array.isArray(layouts) || !layouts[index]) return;
  layouts.forEach(function (layout, itemIndex) { layout.default = itemIndex === index; });
  renderEditor();
  toast("'" + layouts[index].name + "' is now the layout the game opens the course on.");
}
function deleteCourseLayout(index) {
  const layouts = state.draft && state.draft.layouts;
  if (!Array.isArray(layouts) || !layouts[index]) return;
  const removed = layouts.splice(index, 1)[0];
  if (state.editingLayoutIndex === index) state.editingLayoutIndex = -1;
  else if (state.editingLayoutIndex > index) state.editingLayoutIndex--;
  renderEditor();
  toast("Deleted the '" + removed.name + "' layout. Its overridden holes play the base holes again.");
}

// ---- Hole & tee table ----
// One row per hole: the course's hole number (a GlideLine course keeps its document's hole order),
// the tee colour, and the basket pin. The table fills the layout being edited, or the base holes
// when none is selected, and only writes a difference: choosing the base colour or pin again drops
// that hole's override field. CSV import/export moves the whole table through a text file.
const LAYOUT_TABLE_TEE = [
  ["Default", "White \u00b7 default pad"],
  ["Blue", "Blue"],
  ["Red", "Red"],
  ["Yellow", "Yellow / gold"],
  ["Black", "Black"]
];
const LAYOUT_TABLE_PIN = [
  ["Default", "A \u00b7 default basket"],
  ["Blue", "B \u00b7 blue basket"],
  ["Red", "C \u00b7 red basket"],
  ["Yellow", "D \u00b7 yellow basket"],
  ["Black", "E \u00b7 black basket"]
];

// What one hole plays in the current target: the layout's override when it names one, else the base.
function layoutTableCell(holeNumber) {
  const hole = state.draft && state.draft.holes[holeNumber - 1];
  if (!hole) return null;
  const layout = editingLayout();
  const override = layout ? layoutOverrideFor(holeNumber) : null;
  return {
    tee: (override && override.teeVariant) || hole.teeVariant || "Default",
    pin: (override && override.pinVariant) || hole.pinVariant || "Default",
    par: Number((override && override.par) || hole.par) || 3,
    overridden: !!(override && (override.teeVariant || override.pinVariant || override.par))
  };
}

// Writes one tee/pin choice as a canonical variant name. Under a layout the difference is stored on
// that layout's override, and a choice matching the base hole removes the override field - the same
// rule as moving a tee back to where the base hole starts.
function applyLayoutTableSelection(holeNumber, field, variant) {
  const hole = state.draft && state.draft.holes[holeNumber - 1];
  if (!hole) return false;
  const canonical = field === "pinVariant" ? normalizePinVariant(variant) : normalizeTeeVariant(variant);
  if (!canonical) return false;
  const layout = editingLayout();
  if (!layout) { hole[field] = canonical; return true; }
  if (canonical === (hole[field] || "Default")) {
    const override = layoutOverrideFor(holeNumber);
    if (!override) return true;
    delete override[field];
    const rest = Object.keys(override).filter(function (key) { return key !== "hole"; });
    if (!rest.length) clearLayoutOverride(holeNumber);
    return true;
  }
  ensureLayoutOverride(holeNumber)[field] = canonical;
  return true;
}

function setLayoutTableVariant(holeNumber, field, rawValue) {
  const variant = field === "tee" ? normalizeTeeVariant(rawValue) : normalizePinVariant(rawValue);
  if (!variant) { toast("That is not a tee colour or basket pin this course can play."); renderLayoutTable(); return; }
  applyLayoutTableSelection(holeNumber, field === "tee" ? "teeVariant" : "pinVariant", variant);
  renderEditor();
}

// Sets the course's hole list from the table's count control: ordinary holes are appended, and
// trimming drops layout overrides that pointed past the new last hole.
function changeCourseHoleCount(count) {
  const holes = state.draft.holes;
  const previous = holes.length;
  if (count === previous) return previous;
  if (count < previous) {
    holes.length = count;
    state.holeIndex = Math.min(state.holeIndex, count - 1);
    (Array.isArray(state.draft.layouts) ? state.draft.layouts : []).forEach(function (layout) {
      layout.holes = (Array.isArray(layout.holes) ? layout.holes : []).filter(function (override) {
        return Number(override.hole) <= count;
      });
    });
  } else {
    const baseLayout = selectedLayout();
    for (let index = previous; index < count; index++) {
      const hole = defaultHole(baseLayout && baseLayout.holes ? baseLayout.holes[index] : null, index, count, state.draft.baseCourse);
      if (isImportedMap()) {
        hole.mapTeePosition = mapNormToWorld(hole.mapAnchors.tee);
        hole.mapBasketPosition = mapNormToWorld(hole.mapAnchors.basket);
      }
      holes.push(hole);
    }
  }
  return previous;
}

function setLayoutTableHoleCount(rawValue) {
  if (!state.draft) return;
  const count = Math.round(Number(rawValue) || 0);
  if (!Number.isInteger(count) || count < 1 || count > 18) {
    toast("A course can have 1-18 holes.");
    renderEditor();
    return;
  }
  const previous = changeCourseHoleCount(count);
  renderEditor();
  if (count > previous) toast("Added " + (count - previous) + " hole(s) so the table has " + count + " rows.");
  else if (count < previous) toast("Trimmed the course to " + count + " holes; layout overrides for removed holes were dropped.");
}

function renderLayoutTable() {
  const grid = byId("layout-table-grid");
  if (!grid || !state.draft) return;
  const layout = editingLayout();
  const countControl = byId("layout-hole-count");
  if (countControl) {
    if (countControl.options.length !== 18) {
      countControl.innerHTML = Array.from({ length: 18 }, function (unused, n) {
        return '<option value="' + (n + 1) + '">' + (n + 1) + '</option>';
      }).join("");
    }
    countControl.value = String(state.draft.holes.length);
  }
  const summary = byId("layout-table-summary");
  if (summary) {
    summary.textContent = state.draft.holes.length + (state.draft.holes.length === 1 ? " hole" : " holes") +
      (layout ? " \u00b7 filling " + layout.name : " \u00b7 filling the base holes");
  }
  grid.innerHTML = '<div class="layout-table-head"><span>HOLE</span><span>TEE</span><span>PIN</span></div>' +
    state.draft.holes.map(function (hole, index) {
      const cell = layoutTableCell(index + 1);
      const options = function (list, current) {
        return list.map(function (entry) {
          return '<option value="' + escapeAttr(entry[0]) + '"' + (entry[0] === current ? " selected" : "") + '>' + escapeHtml(entry[1]) + '</option>';
        }).join("");
      };
      return '<div class="layout-table-row' + (cell.overridden ? " overridden" : "") + '">' +
        '<span class="layout-table-hole" title="Hole ' + (index + 1) + '">' + String(index + 1).padStart(2, "0") + '</span>' +
        '<select class="layout-table-select" data-table-field="tee" data-hole="' + (index + 1) + '" aria-label="Tee colour for hole ' + (index + 1) + '">' + options(LAYOUT_TABLE_TEE, cell.tee) + '</select>' +
        '<select class="layout-table-select" data-table-field="pin" data-hole="' + (index + 1) + '" aria-label="Basket pin for hole ' + (index + 1) + '">' + options(LAYOUT_TABLE_PIN, cell.pin) + '</select>' +
        '</div>';
    }).join("");
  grid.querySelectorAll("[data-table-field]").forEach(function (select) {
    select.addEventListener("change", function () {
      setLayoutTableVariant(Number(select.dataset.hole), select.dataset.tableField, select.value);
    });
  });
  if (countControl && !countControl.dataset.bound) {
    countControl.dataset.bound = "1";
    countControl.addEventListener("change", function () { setLayoutTableHoleCount(countControl.value); });
  }
  const importButton = byId("layout-table-import");
  if (importButton && !importButton.dataset.bound) {
    importButton.dataset.bound = "1";
    importButton.addEventListener("click", function () { byId("layout-table-file").click(); });
  }
  const exportButton = byId("layout-table-export");
  if (exportButton && !exportButton.dataset.bound) {
    exportButton.dataset.bound = "1";
    exportButton.addEventListener("click", exportLayoutTableCsv);
  }
  const fileInput = byId("layout-table-file");
  if (fileInput && !fileInput.dataset.bound) {
    fileInput.dataset.bound = "1";
    fileInput.addEventListener("change", function (event) {
      const file = event.target.files && event.target.files[0];
      if (file) importLayoutTableCsv(file);
      event.target.value = "";
    });
  }
}

function layoutTableCsvFileName() {
  const layout = editingLayout();
  return slug(state.draft.id) + "-" + (layout ? slug(layout.id || layout.name) : "base") + "-hole-plan.csv";
}

// The table as the repo's hole-plan CSV - the same file Tools/CourseLayouts.cjs writes and the Course
// Studio Manager reads: pos,hole,pad,pin,par. This panel knows the game hole, not the GlideLine
// document's hole, so the hole column stays blank, which means "plays the Studio hole of this number".
// The values are the ones the current target plays - the layout's choice where it overrides, the base
// hole otherwise - and par travels with the row, because the plan's par is the hole's par.
function layoutTableCsvText() {
  const lines = ["pos,hole,pad,pin,par"];
  state.draft.holes.forEach(function (hole, index) {
    const cell = layoutTableCell(index + 1);
    lines.push([index + 1, "", teeCsvWord(cell.tee), pinCsvLetter(cell.pin), cell.par].join(","));
  });
  return lines.join("\n") + "\n";
}

function exportLayoutTableCsv() {
  if (!state.draft) { toast("Choose a course first."); return; }
  const fileName = layoutTableCsvFileName();
  downloadText(layoutTableCsvText(), fileName, "text/csv");
  const layout = editingLayout();
  toast("Wrote " + fileName + " with " + state.draft.holes.length + " rows for " + (layout ? "the '" + layout.name + "' layout" : "the base holes") + ".");
}

// Reads a hole-plan CSV. The header says which form the rows below it are in:
//   layout,pos,hole,pad,pin,par  or  pos,hole,pad,pin,par   - the plan's columns, what this panel writes
//   hole,tee,pin                                            - the older three-column form, where the
//                                                           hole number is also the position
// A row with no header above it is read as the plan's columns. Blank and # lines are ignored, a row may
// be partial, and a row this panel cannot play is reported rather than guessed. The hole column names a
// GlideLine Studio hole; this panel plays game holes, so it keeps that mapping as a note, never a move.
function parseLayoutTableCsv(text) {
  const rows = [];
  const skipped = [];
  let form = "plan";
  let hasLayout = false;
  String(text || "").split(/\r?\n/).forEach(function (rawLine, lineIndex) {
    const line = rawLine.trim();
    if (!line || line.startsWith("#")) return;
    const cells = line.split(",").map(function (cell) { return cell.trim(); });
    const head = cells[0].toLowerCase();
    if (head === "layout") {
      // The layout column can sit on either form: layout,pos,hole,pad,pin,par or the older
      // layout,hole,tee,pin. The second column says which one follows.
      hasLayout = true;
      form = String(cells[1] || "").toLowerCase() === "hole" ? "legacy" : "plan";
      return;
    }
    if (head === "pos") { form = "plan"; hasLayout = false; return; }
    if (head === "hole") { form = "legacy"; hasLayout = false; return; }

    let layoutLabel = "";
    let body = cells;
    if (hasLayout) {
      if (cells.length < 2) {
        skipped.push({ line: lineIndex + 1, reason: "needs a layout name then a hole number" });
        return;
      }
      layoutLabel = cells[0];
      body = cells.slice(1);
    } else if (form === "legacy" && !/^\d+$/.test(cells[0])) {
      // A layout name before the first number, the way older exports wrote it without a header.
      if (cells.length < 4) {
        skipped.push({ line: lineIndex + 1, reason: "needs a layout name then a hole number" });
        return;
      }
      layoutLabel = cells[0];
      body = cells.slice(1);
    }
    const pos = Math.round(Number(body[0]));
    if (!Number.isInteger(pos) || pos < 1 || pos > 18) {
      skipped.push({ line: lineIndex + 1, reason: "the position must be a whole number from 1 to 18" });
      return;
    }

    let source = pos;
    let padText = "";
    let pinText = "";
    let parText = "";
    if (form === "legacy") {
      padText = body[1] || "";
      pinText = body[2] || "";
      if (body.length > 3) {
        skipped.push({ line: lineIndex + 1, reason: "too many columns for hole,tee,pin" });
        return;
      }
    } else {
      // A blank hole means this game hole plays the Studio hole of the same number.
      if (body[1]) {
        const parsedSource = Math.round(Number(body[1]));
        if (!Number.isInteger(parsedSource) || parsedSource < 1 || parsedSource > 99) {
          skipped.push({ line: lineIndex + 1, reason: "the Studio hole must be a whole number from 1 to 99" });
          return;
        }
        source = parsedSource;
      }
      padText = body[2] || "";
      pinText = body[3] || "";
      parText = body[4] || "";
      if (body.length > 5) {
        skipped.push({ line: lineIndex + 1, reason: "too many columns for pos,hole,pad,pin,par" });
        return;
      }
    }

    const tee = padText ? normalizeTeeVariant(padText) : "";
    const pin = pinText ? normalizePinVariant(pinText) : "";
    if (padText && !tee) {
      skipped.push({ line: lineIndex + 1, reason: "'" + padText + "' is not a tee pad this course can play" });
      return;
    }
    if (pinText && !pin) {
      skipped.push({ line: lineIndex + 1, reason: "'" + pinText + "' is not a basket pin" });
      return;
    }
    let par = null;
    if (parText) {
      const parsedPar = Math.round(Number(parText));
      if (!Number.isInteger(parsedPar) || parsedPar < 1 || parsedPar > 8) {
        skipped.push({ line: lineIndex + 1, reason: "par must be a whole number from 1 to 8" });
        return;
      }
      par = parsedPar;
    }
    rows.push({ hole: pos, source: source, tee: tee, pin: pin, par: par, layoutLabel: layoutLabel });
  });
  return { rows: rows, skipped: skipped };
}

// Writes one par the way the table writes a tee: under a layout it lands on that layout's override,
// and a par matching the base hole clears the override field instead of storing it.
function applyLayoutTablePar(holeNumber, parValue) {
  const hole = state.draft && state.draft.holes[holeNumber - 1];
  if (!hole) return false;
  const par = Math.max(1, Math.min(8, Math.round(Number(parValue))));
  const layout = editingLayout();
  if (!layout) { hole.par = par; return true; }
  if (par === (Number(hole.par) || 3)) {
    const override = layoutOverrideFor(holeNumber);
    if (!override) return true;
    delete override.par;
    const rest = Object.keys(override).filter(function (key) { return key !== "hole"; });
    if (!rest.length) clearLayoutOverride(holeNumber);
    return true;
  }
  ensureLayoutOverride(holeNumber).par = par;
  return true;
}

function layoutLabelMatches(label, layout) {
  if (!label) return true;
  if (!layout) return false;
  const key = slug(label);
  return key === slug(layout.id) || key === slug(layout.name) || slug(layout.name).startsWith(key) || key.startsWith(slug(layout.name));
}

function importLayoutTableCsv(file) {
  if (!state.draft) { toast("Choose a course first."); return; }
  const reader = new FileReader();
  reader.onload = function () {
    const parsed = parseLayoutTableCsv(reader.result);
    const layout = editingLayout();
    const applicable = parsed.rows.filter(function (row) {
      if (!row.layoutLabel) return true;
      if (!layout) return false;
      return layoutLabelMatches(row.layoutLabel, layout);
    });
    const foreignLayouts = parsed.rows.length - applicable.length;
    if (!applicable.length) {
      toast(parsed.rows.length
        ? "That CSV's rows name " + (layout ? "a different layout; choose the layout it fills, then import." : "layouts; choose a layout to edit, then import.")
        : "That CSV has no hole-plan rows to import.");
      return;
    }
    const highestHole = Math.max.apply(null, applicable.map(function (row) { return row.hole; }));
    const previousCount = highestHole > state.draft.holes.length ? changeCourseHoleCount(highestHole) : state.draft.holes.length;
    let filled = 0;
    let mapped = 0;
    applicable.forEach(function (row) {
      if (row.tee && applyLayoutTableSelection(row.hole, "teeVariant", row.tee)) filled++;
      if (row.pin && applyLayoutTableSelection(row.hole, "pinVariant", row.pin)) filled++;
      if (row.par && applyLayoutTablePar(row.hole, row.par)) filled++;
      if (row.source && row.source !== row.hole) mapped++;
    });
    renderEditor();
    const notes = [];
    if (highestHole > previousCount) notes.push("the course grew to " + highestHole + " holes");
    if (foreignLayouts) notes.push(foreignLayouts + " row(s) for other layouts were skipped");
    if (mapped) notes.push(mapped + " row(s) name a Studio hole, which the import maps, not this table");
    if (parsed.skipped.length) notes.push(parsed.skipped.length + " bad row(s): " + parsed.skipped[0].reason);
    toast("Imported " + file.name + ": " + filled + " choice(s) into " +
      (layout ? "the '" + layout.name + "' layout" : "the base holes") + (notes.length ? " \u00b7 " + notes.join(" \u00b7 ") : ""));
  };
  reader.onerror = function () { toast("Could not read that CSV file."); };
  reader.readAsText(file);
}