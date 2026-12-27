"use strict";

// Checks for the map-file (course package) import path — plans/glideline-any-course-import.md,
// Phase 6: the /api/install-package endpoint and the CourseEditor/package-import.js rules.
// Fixtures are synthetic; nothing here touches a real course library.
//
//   node --test .\Tools\TestCoursePackageImport.cjs
const assert = require("node:assert/strict");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");
const zlib = require("node:zlib");
const crypto = require("node:crypto");
const { Readable } = require("node:stream");
const test = require("node:test");
const vm = require("node:vm");
const { execFileSync } = require("node:child_process");

const projectRoot = path.resolve(__dirname, "..");
const editorSource = path.join(projectRoot, "CourseEditor");
const packageImport = require(path.join(editorSource, "package-import.js"));

// ---- A minimal ZIP writer for fixtures (stored and deflate entries) ----
function buildZip(files) {
  const chunks = [];
  const central = [];
  let offset = 0;
  for (const [name, content] of Object.entries(files)) {
    const nameBuffer = Buffer.from(name, "utf8");
    const deflate = content.length > 64;
    const data = deflate ? zlib.deflateRawSync(content) : Buffer.from(content);
    const crc = packageImport.crc32(content);
    const local = Buffer.alloc(30);
    local.writeUInt32LE(0x04034b50, 0);
    local.writeUInt16LE(deflate ? 8 : 0, 8);
    local.writeUInt32LE(crc, 14);
    local.writeUInt32LE(data.length, 18);
    local.writeUInt32LE(content.length, 22);
    local.writeUInt16LE(nameBuffer.length, 26);
    chunks.push(local, nameBuffer, data);
    const cd = Buffer.alloc(46);
    cd.writeUInt32LE(0x02014b50, 0);
    cd.writeUInt16LE(deflate ? 8 : 0, 10);
    cd.writeUInt32LE(crc, 16);
    cd.writeUInt32LE(data.length, 20);
    cd.writeUInt32LE(content.length, 24);
    cd.writeUInt16LE(nameBuffer.length, 28);
    cd.writeUInt32LE(offset, 42);
    central.push(Buffer.concat([cd, nameBuffer]));
    offset += local.length + nameBuffer.length + data.length;
  }
  const directory = Buffer.concat(central);
  const eocd = Buffer.alloc(22);
  eocd.writeUInt32LE(0x06054b50, 0);
  eocd.writeUInt16LE(Object.keys(files).length, 8);
  eocd.writeUInt16LE(Object.keys(files).length, 10);
  eocd.writeUInt32LE(directory.length, 12);
  eocd.writeUInt32LE(offset, 16);
  return Buffer.concat([...chunks, directory, eocd]);
}

function sha256(buffer) { return crypto.createHash("sha256").update(buffer).digest("hex"); }

function syntheticMapFile(options) {
  const options_ = Object.assign({
    courses: [{ id: "import-fixture", name: "Import Fixture", holes: 2 }],
    imported: false,
    mapFileFormat: 1,
    tamper: null,
    extraPayload: null,
  }, options || {});
  const primary = options_.courses[0];
  const payload = {};
  const manifestFiles = [];
  for (const course of options_.courses) {
    const json = Buffer.from(JSON.stringify({
      schemaVersion: 2, id: course.id, name: course.name, baseCourse: "CanonPark",
      holes: Array.from({ length: course.holes }, () => ({ par: 3, lengthMeters: 70 })),
    }));
    payload["Payload/Courses/" + course.id + ".json"] = json;
    manifestFiles.push({ path: "Courses/" + course.id + ".json", sha256: sha256(json) });
  }
  const card = Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]);
  payload["Payload/Courses/" + primary.id + "-card.png"] = card;
  manifestFiles.push({ path: "Courses/" + primary.id + "-card.png", sha256: sha256(card) });
  if (options_.imported) {
    const bundle = Buffer.from("UnityFS synthetic scene bundle");
    payload["Payload/Maps/" + primary.id + "-map/scene.bundle"] = bundle;
    manifestFiles.push({ path: "Maps/" + primary.id + "-map/scene.bundle", sha256: sha256(bundle) });
  }
  if (options_.extraPayload) {
    payload[options_.extraPayload.name] = Buffer.from(options_.extraPayload.content);
  }
  const manifest = {
    schemaVersion: 1,
    packageType: "DiscGolfMastersCourse",
    id: primary.id,
    name: primary.name,
    version: "1.0.0",
    minimumCourseStudioVersion: "0.5.0",
    importedMap: Boolean(options_.imported),
    assetPermissionReference: options_.imported ? "https://example.invalid/permission" : "",
    files: manifestFiles,
  };
  if (options_.mapFileFormat != null) manifest.mapFileFormat = options_.mapFileFormat;
  const files = { "manifest.json": Buffer.from(JSON.stringify(manifest)), ...payload };
  if (options_.tamper) files[options_.tamper.path] = Buffer.from(options_.tamper.content);
  return buildZip(files);
}

// ---- Server harness (same shape as TestCourseEditorExport.cjs) ----
function createServerHarness(editorHostRoot, dataRoot, readOnly) {
  const editorRoot = path.join(editorHostRoot, "CourseEditor");
  fs.mkdirSync(editorRoot, { recursive: true });
  fs.mkdirSync(path.join(dataRoot, "Courses"), { recursive: true });
  fs.copyFileSync(path.join(editorSource, "server.js"), path.join(editorRoot, "server.js"));
  fs.copyFileSync(path.join(editorSource, "map-catalog.js"), path.join(editorRoot, "map-catalog.js"));
  fs.copyFileSync(path.join(editorSource, "package-import.js"), path.join(editorRoot, "package-import.js"));
  let requestHandler;
  const httpStub = { createServer(handler) { requestHandler = handler; return { listen: function () { } }; } };
  const environment = { DGM_COURSE_EDITOR_PORT: "4170" };
  if (dataRoot !== editorHostRoot) environment.DGM_COURSE_EDITOR_PLUGIN_DIR = dataRoot;
  if (readOnly) environment.DGM_COURSE_EDITOR_READ_ONLY = "1";
  const serverContext = vm.createContext({
    require: function (name) {
      if (name === "node:http") return httpStub;
      if (name === "./map-catalog") return require(path.join(editorRoot, "map-catalog.js"));
      if (name === "./package-import") return require(path.join(editorRoot, "package-import.js"));
      return require(name);
    },
    __dirname: editorRoot,
    process: { env: environment, stdout: { write: function () { } }, stderr: { write: function () { } } },
    URL: URL,
  });
  vm.runInContext(fs.readFileSync(path.join(editorRoot, "server.js"), "utf8"), serverContext, { filename: "server.js" });
  return {
    async fetch(url, body) {
      const requestUrl = new URL(url, "http://127.0.0.1");
      const request = Readable.from(body ? [body] : []);
      request.method = "PUT";
      request.url = requestUrl.pathname + requestUrl.search;
      request.headers = {};
      return await new Promise(function (resolve, reject) {
        const responseChunks = [];
        const response = {
          statusCode: 200, headersSent: false,
          writeHead(status) { this.statusCode = status; this.headersSent = true; return this; },
          write(value) { responseChunks.push(Buffer.isBuffer(value) ? value : Buffer.from(String(value))); return true; },
          on() { return this; },
          end(value) {
            if (value !== undefined) responseChunks.push(Buffer.isBuffer(value) ? value : Buffer.from(String(value)));
            const text = Buffer.concat(responseChunks).toString("utf8");
            resolve({ status: this.statusCode, ok: this.statusCode >= 200 && this.statusCode < 300, text: async () => text, json: async () => JSON.parse(text) });
            return this;
          },
        };
        try { requestHandler(request, response); } catch (error) { reject(error); }
      });
    },
  };
}

function withTempRoot(fn) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "dgm-package-import-"));
  try { return fn(root); }
  finally {
    const prefix = fs.realpathSync(os.tmpdir());
    const target = fs.realpathSync(root);
    if (!target.startsWith(prefix) || !path.basename(target).startsWith("dgm-package-import-")) {
      throw new Error("Refusing to remove an unexpected fixture path: " + target);
    }
    fs.rmSync(root, { recursive: true, force: true });
  }
}

test("the ZIP reader round-trips stored and deflate entries and rejects junk", () => withTempRoot(() => {
  const big = Buffer.from("x".repeat(200));
  const zip = buildZip({ "small.txt": Buffer.from("hello"), "big.txt": big });
  const entries = packageImport.readZipEntries(zip);
  assert.equal(entries.length, 2);
  assert.equal(entries.find((e) => e.name === "big.txt").method, 8);
  assert.equal(packageImport.extractZipEntry(zip, entries.find((e) => e.name === "big.txt")).toString(), big.toString());
  assert.equal(packageImport.extractZipEntry(zip, entries.find((e) => e.name === "small.txt")).toString(), "hello");
  assert.throws(() => packageImport.readZipEntries(Buffer.from("not a zip")), /not a ZIP archive/);
}));

test("the manifest rules refuse foreign, unknown-format and unsafe packages", () => {
  assert.throws(() => packageImport.validateManifest({ schemaVersion: 2, packageType: "DiscGolfMastersCourse" }), /Unsupported course package manifest/);
  assert.throws(() => packageImport.validateManifest({ schemaVersion: 1, packageType: "Other", id: "a", version: "1.0.0", files: [] }), /Unsupported course package manifest/);
  assert.throws(() => packageImport.validateManifest({
    schemaVersion: 1, packageType: "DiscGolfMastersCourse", id: "a", name: "A", version: "1.0.0", mapFileFormat: 2,
    files: [{ path: "Courses/a.json", sha256: "0".repeat(64) }],
  }), /map file format version 2/);
  assert.throws(() => packageImport.validateManifest({
    schemaVersion: 1, packageType: "DiscGolfMastersCourse", id: "a", name: "A", version: "1.0.0",
    files: [{ path: "Courses/../evil.json", sha256: "0".repeat(64) }],
  }), /does not accept/);
  assert.throws(() => packageImport.validateManifest({
    schemaVersion: 1, packageType: "DiscGolfMastersCourse", id: "a", name: "A", version: "1.0.0", importedMap: true,
    files: [{ path: "Courses/a.json", sha256: "0".repeat(64) }],
  }), /permission reference/);
  assert.equal(packageImport.isAllowedPayloadPath("Courses/a.json"), true);
  assert.equal(packageImport.isAllowedPayloadPath("Maps/m/scene.bundle"), true);
  assert.equal(packageImport.isAllowedPayloadPath("Payload/Courses/a.json"), false);
  assert.equal(packageImport.compareVersions("0.5.9", "0.5.10"), -1);
});

test("the endpoint installs a synthetic multi-layout map file into the library", () => withTempRoot((root) => {
  const pluginRoot = path.join(root, "plugin");
  const server = createServerHarness(pluginRoot, pluginRoot, false);
  const zip = syntheticMapFile({
    imported: true,
    courses: [
      { id: "import-fixture", name: "Import Fixture (Blue)", holes: 3 },
      { id: "import-fixture-white", name: "Import Fixture (White)", holes: 2 },
    ],
  });

  const installed = server.fetch("/api/install-package", zip).then((r) => r.json());
  return installed.then(async (result) => {
    assert.equal(result.id, "import-fixture");
    assert.equal(result.courses.length, 2);
    assert.ok(fs.existsSync(path.join(pluginRoot, "Courses", "import-fixture.json")));
    assert.ok(fs.existsSync(path.join(pluginRoot, "Courses", "import-fixture-white.json")));
    assert.ok(fs.existsSync(path.join(pluginRoot, "Courses", "import-fixture-card.png")));
    assert.ok(fs.existsSync(path.join(pluginRoot, "Maps", "import-fixture-map", "scene.bundle")));

    // Re-install without confirming refuses and changes nothing; with overwrite=1 it replaces.
    const clash = await server.fetch("/api/install-package", zip);
    assert.equal(clash.status, 409);
    assert.match((await clash.json()).error, /already exist/i);
    const replaced = await server.fetch("/api/install-package?overwrite=1", zip);
    assert.equal(replaced.status, 200);
  });
}));

test("the endpoint names the problem: bad manifest, tampered file, unlisted payload, id collision", () => withTempRoot(async (root) => {
  const pluginRoot = path.join(root, "plugin");
  const server = createServerHarness(pluginRoot, pluginRoot, false);

  const notAZip = await server.fetch("/api/install-package", Buffer.from("junk"));
  assert.equal(notAZip.status, 400);
  assert.match((await notAZip.json()).error, /not a ZIP archive/);

  const futureFormat = syntheticMapFile({ mapFileFormat: 2 });
  const refused = await server.fetch("/api/install-package", futureFormat);
  assert.equal(refused.status, 409);
  assert.match((await refused.json()).error, /map file format version 2/);

  const tampered = syntheticMapFile({ tamper: { path: "Payload/Courses/import-fixture.json", content: '{"schemaVersion":2,"id":"import-fixture","name":"Changed","holes":[{"par":3,"lengthMeters":70}]}' } });
  const tamperResult = await server.fetch("/api/install-package", tampered);
  assert.equal(tamperResult.status, 400);
  assert.match((await tamperResult.json()).error, /Checksum mismatch/);

  const extra = syntheticMapFile({ extraPayload: { name: "Payload/Courses/extra.json", content: "{}" } });
  const extraResult = await server.fetch("/api/install-package", extra);
  assert.equal(extraResult.status, 400);
  assert.match((await extraResult.json()).error, /manifest does not list/);

  // A course ID already used by a different library course is refused before anything is written.
  fs.mkdirSync(path.join(pluginRoot, "Courses"), { recursive: true });
  fs.writeFileSync(path.join(pluginRoot, "Courses", "someone-else.json"), JSON.stringify({ id: "import-fixture", name: "Someone Else", holes: [{}] }));
  const collision = await server.fetch("/api/install-package", syntheticMapFile());
  assert.equal(collision.status, 409);
  assert.match((await collision.json()).error, /already used by 'someone-else.json'/);
  assert.ok(!fs.existsSync(path.join(pluginRoot, "Maps", "import-fixture-map")));
}));

test("read-only mode blocks the map-file import exactly like /api/install", () => withTempRoot(async (root) => {
  const pluginRoot = path.join(root, "plugin");
  const server = createServerHarness(pluginRoot, pluginRoot, true);
  const blocked = await server.fetch("/api/install-package", syntheticMapFile());
  assert.equal(blocked.status, 403);
  assert.match((await blocked.json()).error, /read-only/);
  assert.ok(!fs.existsSync(path.join(pluginRoot, "Courses", "import-fixture.json")));
}));

test("the library pointer folder receives map files, not the plugin folder", () => withTempRoot(async (root) => {
  const pluginRoot = path.join(root, "plugin");
  const libraryRoot = path.join(root, "library");
  fs.mkdirSync(pluginRoot, { recursive: true });
  fs.mkdirSync(libraryRoot, { recursive: true });
  fs.writeFileSync(path.join(pluginRoot, "course-library.txt"), libraryRoot + "\n");
  const server = createServerHarness(pluginRoot, libraryRoot, false);
  const result = await server.fetch("/api/install-package", syntheticMapFile());
  assert.equal(result.status, 200);
  assert.ok(fs.existsSync(path.join(libraryRoot, "Courses", "import-fixture.json")));
  assert.ok(!fs.existsSync(path.join(pluginRoot, "Courses", "import-fixture.json")));
}));

// The packaging tool is the shape a real map file arrives in, so its archive is checked against the
// importer's rules rather than only against fixtures this file writes: entry names with Windows
// separators read as one long name under Payload/, and the installer and hash shim have to travel
// inside the archive for a person to install it at all.
test("a map file written by Tools/New-CourseModPackage.ps1 reads through the importer's rules", { skip: process.platform !== "win32" ? "the packaging tool runs under Windows PowerShell" : false }, () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), "dgm-package-shape-"));
  try {
    const pluginRoot = path.join(root, "plugin");
    fs.mkdirSync(path.join(pluginRoot, "Courses"), { recursive: true });
    const coursePath = path.join(pluginRoot, "Courses", "packaged-fixture.json");
    fs.writeFileSync(coursePath, JSON.stringify({
      schemaVersion: 2, id: "packaged-fixture", name: "Packaged Fixture", baseCourse: "CanonPark",
      holes: [{ par: 3, lengthMeters: 70 }, { par: 4, lengthMeters: 120 }],
    }, null, 2));
    execFileSync("powershell.exe", [
      "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", path.join(projectRoot, "Tools", "New-CourseModPackage.ps1"),
      "-CoursePath", coursePath, "-PluginDirectory", pluginRoot,
      "-OutputPath", path.join(root, "packaged-fixture.zip"), "-Author", "Fixture Author",
    ], { encoding: "utf8" });

    const zip = fs.readFileSync(path.join(root, "packaged-fixture.zip"));
    const names = packageImport.readZipEntries(zip).map((entry) => entry.name);
    assert.ok(names.every((name) => !name.includes("\\")), `ZIP entry names must use '/': ${names.join(", ")}`);
    assert.ok(names.includes("Payload/Courses/packaged-fixture.json"), "the course JSON is not under Payload/ as the manifest lists it");
    assert.ok(names.includes("Install-CourseModPackage.ps1"), "the package must carry the installer it is installed with");
    assert.ok(names.includes("FileHashShim.ps1"), "the package must carry the hash shim, so its installer runs on PowerShell 5.1");

    const libraryRoot = path.join(root, "library");
    fs.mkdirSync(path.join(libraryRoot, "Courses"), { recursive: true });
    // The package names the version it needs, taken from Plugin.cs, so the fixture installs against that
    // version and refuses an install older than it.
    const pluginVersion = /PluginVersion\s*=\s*"([^"]+)"/.exec(fs.readFileSync(path.join(projectRoot, 'Plugin.cs'), 'utf8'))[1];
    const installed = packageImport.installMapPackage({
      zipPath: path.join(root, "packaged-fixture.zip"),
      contentRoot: libraryRoot,
      courseFiles: path.join(libraryRoot, "Courses"),
      overwrite: false,
      currentVersion: pluginVersion,
    });
    assert.equal(installed.id, "packaged-fixture");
    assert.ok(fs.existsSync(path.join(libraryRoot, "Courses", "packaged-fixture.json")));

    assert.throws(() => packageImport.installMapPackage({
      zipPath: path.join(root, "packaged-fixture.zip"),
      contentRoot: libraryRoot,
      courseFiles: path.join(libraryRoot, "Courses"),
      overwrite: false,
      currentVersion: '0.0.1',
    }), /Update Course Studio first/, 'an install older than the package asks for must be refused');
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});