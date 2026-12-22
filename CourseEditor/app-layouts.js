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