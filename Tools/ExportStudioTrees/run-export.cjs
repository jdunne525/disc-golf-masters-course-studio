// Drives the headless export of GlideLine Studio's own tree models (export-trees.html) into the
// Unity project the scene builder consumes, and writes the Unity-consumable output: per-proto OBJ
// meshes, the runtime textures as vertically flipped PNGs, and the manifest that ties every course
// tree to its exported proto.
//
//   node run-export.cjs [--doc <course.json>] [--unity <unity project dir>]
//                       [--glideline <studio repo dir>] [--chromium <headless shell exe>]
//
// The defaults are this machine's layout (Thunder Hollow doc, _sandbox/thunder-unity, the GlideLine
// repo next door, the installed playwright 1243 headless shell). Prerequisites, all one-time:
//   - npm install in the GlideLine repo, plus `npm install-scripts approve esbuild` and
//     `node node_modules/esbuild/install.js` (vite's esbuild binary);
//   - the vite dev server running there:  npx vite --port 5199 --strictPort
//   - this script's doc server:           node serve-doc.cjs   (port 8791)
// The export page is copied into the GlideLine root for the duration of the run and removed after.
const { chromium } = require(process.env.GLIDELINE_PLAYWRIGHT || "G:/work/git/GlideLine/node_modules/playwright");
const { execFileSync } = require("child_process");
const fs = require("fs");
const path = require("path");

function arg(name, fallback) {
  const i = process.argv.indexOf("--" + name);
  return i > 0 && process.argv[i + 1] ? process.argv[i + 1] : fallback;
}

const GLIDELINE = arg("glideline", "G:/work/git/GlideLine");
const DOC = arg("doc", "G:/work/git/DiscGolfMasters_CourseStudio/maps/thunder-hollow.dgcourse (1).json");
const UNITY = arg("unity", "G:/work/git/DiscGolfMasters_CourseStudio/_sandbox/thunder-unity");
const CHROMIUM = arg("chromium", "C:/Users/Joe/AppData/Local/ms-playwright/chromium_headless_shell-1243/chrome-headless-shell-win64/chrome-headless-shell.exe");
const PAGE_SRC = path.join(__dirname, "export-trees.html");
const PAGE_DST = path.join(GLIDELINE, "export-trees.html");
const MESH_DIR = path.join(UNITY, "studio-tree-export", "meshes");
const TEX_DIR = path.join(UNITY, "Assets", "Data", "studio-trees", "textures");
const MANIFEST = path.join(UNITY, "studio-tree-export", "manifest.json");
const CROSS_DIR = path.join(__dirname, "crosscheck");

const BATCH = 25;

async function main() {
  fs.rmSync(MESH_DIR, { recursive: true, force: true });
  fs.rmSync(TEX_DIR, { recursive: true, force: true });
  fs.rmSync(CROSS_DIR, { recursive: true, force: true });
  fs.mkdirSync(MESH_DIR, { recursive: true });
  fs.mkdirSync(TEX_DIR, { recursive: true });
  fs.mkdirSync(CROSS_DIR, { recursive: true });

  fs.copyFileSync(PAGE_SRC, PAGE_DST);
  let browser;
  const protos = [];
  const trees = [];
  try {
    browser = await chromium.launch({
      executablePath: CHROMIUM,
      args: ["--use-gl=swiftshader", "--enable-unsafe-swiftshader"],
    });
    const page = await browser.newPage();
    page.on("console", m => { if (m.type() === "error") console.error("[page]", m.text()); });
    page.on("pageerror", e => console.error("[pageerror]", String(e).split("\n").slice(0, 3).join(" | ")));
    await page.goto("http://localhost:5199/export-trees.html", { waitUntil: "domcontentloaded" });

    await page.waitForFunction(() => window.__export && (window.__export.ready || window.__export.error), { timeout: 120000 });
    const boot = await page.evaluate(() => ({ ready: window.__export.ready, error: window.__export.error, total: window.__export.total, log: window.__export.log.slice(0, 8) }));
    if (boot.error) throw new Error(boot.error);
    console.log(`ready: ${boot.total} trees; look:`, boot.log.find(l => l.startsWith("look=")));

    // Grow and collect, in batches, pulling tree records and proto meshes as we go.
    const t0 = Date.now();
    let from = 0;
    while (from < boot.total) {
      const to = Math.min(from + BATCH, boot.total);
      const r = await page.evaluate(([f, t]) => window.__exportStep(f, t), [from, to]);
      if (!r.ok) throw new Error(`step ${from}-${to}: ${r.error}`);
      trees.push(...await page.evaluate(([f, t]) => window.__exportTrees(f, t), [from, to]));
      from = to;
      const s = await page.evaluate(() => window.__exportSummary());
      console.log(`  ${s.progress}/${s.total} trees, ${s.protos} protos, ${s.textures} textures, ${s.errors} errors (${Math.round((Date.now() - t0) / 1000)}s)`);
      if (s.errors) {
        const errs = await page.evaluate(() => window.__export.errors.slice(-5));
        console.error("  errors:", errs);
      }
    }

    // Underbrush: the course's auto-grown bushes (Studio grows them at the viewport, never in the
    // drawn tree items). Plan first - it grows the underbrush's own protos into the same cache -
    // then the records join the manifest for the builder.
    const bp = await page.evaluate(() => window.__exportBrushPlan());
    if (!bp.ok) throw new Error(`brush plan: ${bp.error}`);
    console.log(`brush: ${bp.areas} areas, ${bp.records} spots, ${bp.protos} protos total`);

    // Measured + woods-grown trees: the ones Studio grows from the survey and fills its true
    // woods with, which the drawn tree items never carried. They join the manifest's trees list
    // after the drawn ones (tagged src: "lidar"/"woods"); gen-unity-data.cjs grows trees.json in
    // the same order, because the builder's join is manifest.trees[i] <-> trees.json[i].
    const fp = await page.evaluate(() => window.__exportForestPlan());
    if (!fp.ok) throw new Error(`forest plan: ${fp.error}`);
    console.log(`forest: ${fp.measured} measured standing, ${fp.woods} woods-grown, ${fp.protos} protos total`);
    trees.push(...await page.evaluate(() => window.__exportForestRecords()));

    // Proto meshes: OBJ text per part, written as collected.
    for (let i = 0; i < (await page.evaluate(() => window.__exportSummary())).protos; i++) {
      const r = await page.evaluate((idx) => window.__exportProto(idx), i);
      if (!r.ok) throw new Error(r.error);
      const barkFile = `tree_${i}_bark.obj`, leavesFile = `tree_${i}_leaves.obj`;
      fs.writeFileSync(path.join(MESH_DIR, barkFile), r.barkObj);
      fs.writeFileSync(path.join(MESH_DIR, leavesFile), r.leavesObj);
      fs.writeFileSync(path.join(MESH_DIR, `tree_${i}_bark.mtl`), "newmtl mat_0\nKd 1.0 1.0 1.0\n");
      fs.writeFileSync(path.join(MESH_DIR, `tree_${i}_leaves.mtl`), "newmtl mat_0\nKd 1.0 1.0 1.0\n");
      r.meta.barkMesh = `meshes/${barkFile}`;
      r.meta.leavesMesh = `meshes/${leavesFile}`;
      protos.push(r.meta);
    }
    console.log(`wrote ${protos.length} proto mesh pairs`);

    // Textures: metadata first, then pixels one at a time.
    const texMeta = await page.evaluate(() => window.__exportTextures());
    for (const t of texMeta) {
      const dataUrl = await page.evaluate((key) => window.__exportTextureData(key), t.key);
      if (!dataUrl) throw new Error("no pixels for texture " + t.key);
      fs.writeFileSync(path.join(TEX_DIR, t.file), Buffer.from(dataUrl.slice(dataUrl.indexOf(",") + 1), "base64"));
      console.log(`  texture ${t.file}: ${t.width}x${t.height}`);
    }

    // Cross-check: proto 0's bark through three's GLTFExporter + Tools/GlbToObj.cjs must land on
    // the same v/vn/vt/f lines this page's OBJ writer produced.
    const cc = await page.evaluate(() => window.__exportCrossCheck(0));
    if (!cc.ok) throw new Error(cc.error);
    const glbPath = path.join(CROSS_DIR, "tree_0_bark.glb");
    fs.writeFileSync(glbPath, Buffer.from(cc.base64, "base64"));
    execFileSync(process.execPath, [path.join(__dirname, "..", "GlbToObj.cjs"), glbPath, CROSS_DIR], { stdio: "inherit" });
    const body = (file) => fs.readFileSync(file, "utf8").split("\n").filter(l => /^(v|vn|vt|f) /.test(l));
    const mine = body(path.join(MESH_DIR, "tree_0_bark.obj"));
    const theirs = body(path.join(CROSS_DIR, "tree_0_bark.obj"));
    if (mine.length !== theirs.length) throw new Error(`cross-check line count: mine ${mine.length} vs glb path ${theirs.length}`);
    for (let i = 0; i < mine.length; i++) if (mine[i] !== theirs[i]) throw new Error(`cross-check differs at line ${i}:\n  mine: ${mine[i]}\n  glb: ${theirs[i]}`);
    console.log(`cross-check: OBJ writer matches the GLTFExporter+GlbToObj path on ${mine.length} lines`);

    const summary = await page.evaluate(() => window.__exportSummary());
    const brushRecords = await page.evaluate(() => window.__exportBrushRecords());
    const manifest = {
      version: 2,
      generated: new Date().toISOString(),
      source: "GlideLine Studio headless export: create3dTree with the 3D style's look, near detail, exact runtime textures; underbrush via underbrushSpots + createUnderbrush's mapping",
      unit: "feet",
      doc: DOC,
      protoCount: protos.length,
      treeCount: trees.length,
      brushCount: brushRecords.length,
      protos,
      trees,
      brush: brushRecords,
    };
    fs.writeFileSync(MANIFEST, JSON.stringify(manifest, null, 1));
    const errs = await page.evaluate(() => window.__export.errors);
    console.log(`DONE: ${protos.length} protos, ${trees.length} trees, ${brushRecords.length} brush spots, ${texMeta.length} textures, ${errs.length} errors`);
    if (errs.length) { console.error("ERRORS:", errs); process.exitCode = 1; }
    const pageLog = await page.evaluate(() => window.__export.log.slice(-30));
    fs.writeFileSync(path.join(__dirname, "export-log.txt"), pageLog.join("\n") + "\n");
  } finally {
    if (browser) await browser.close();
    fs.rmSync(PAGE_DST, { force: true });
  }
}

main().catch(e => { console.error(e); process.exit(1); });