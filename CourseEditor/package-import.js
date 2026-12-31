"use strict";

// Map-file (course package) import for the Course Studio server — the player path of
// plans/glideline-any-course-import.md. A map file is a course package ZIP made by
// Tools/New-CourseModPackage.ps1: manifest.json + Payload/ with the loader-format course JSONs,
// card images and the map's scene bundles. The rules here mirror Tools/Install-CourseModPackage.ps1:
// manifest and format-version validation, the Courses/Maps path allowlist, per-file SHA-256
// checks, ID-collision refusal, and overwrite refusal unless the caller confirmed. Only this
// module's own staging directories are ever removed.
//
// No npm dependencies: the ZIP is read with the central directory and node:zlib, and hashes with
// node:crypto, so the editor keeps its no-build-tool workflow.

const fs = require("node:fs");
const path = require("node:path");
const os = require("node:os");
const zlib = require("node:zlib");
const crypto = require("node:crypto");

const MAX_ZIP_BYTES = 512 * 1024 * 1024;
const MAX_ENTRIES = 4096;
const MAX_UNCOMPRESSED_BYTES = 1024 * 1024 * 1024;
const MAP_FILE_FORMAT = 1;

class PackageImportError extends Error {
  constructor(message, statusCode) {
    super(message);
    this.statusCode = statusCode || 400;
  }
}

// ---- CRC-32 (zip) ----
const CRC_TABLE = (() => {
  const table = new Int32Array(256);
  for (let n = 0; n < 256; n++) {
    let c = n;
    for (let k = 0; k < 8; k++) c = (c & 1) ? (0xEDB88320 ^ (c >>> 1)) : (c >>> 1);
    table[n] = c;
  }
  return table;
})();

function crc32(buffer) {
  let crc = -1;
  for (let i = 0; i < buffer.length; i++) crc = (crc >>> 8) ^ CRC_TABLE[(crc ^ buffer[i]) & 0xFF];
  return (crc ^ -1) >>> 0;
}

// ---- ZIP reading (central directory; stored and deflate entries) ----
function readZipEntries(buffer) {
  if (buffer.length > MAX_ZIP_BYTES) throw new PackageImportError("The map file is too large.", 413);
  const signature = Buffer.from([0x50, 0x4b, 0x05, 0x06]);
  let eocd = -1;
  const earliest = Math.max(0, buffer.length - (22 + 65535));
  for (let i = buffer.length - 22; i >= earliest; i--) {
    if (buffer[i] === signature[0] && buffer[i + 1] === signature[1] && buffer[i + 2] === signature[2] && buffer[i + 3] === signature[3]) { eocd = i; break; }
  }
  if (eocd < 0) throw new PackageImportError("That file is not a ZIP archive.");
  const entryCount = buffer.readUInt16LE(eocd + 10);
  const cdSize = buffer.readUInt32LE(eocd + 12);
  const cdOffset = buffer.readUInt32LE(eocd + 16);
  if (cdOffset === 0xFFFFFFFF || entryCount === 0xFFFF) throw new PackageImportError("ZIP64 map files are not supported; re-export the map file.", 415);
  if (entryCount > MAX_ENTRIES) throw new PackageImportError("The map file has too many entries.", 413);
  const entries = [];
  let offset = cdOffset;
  for (let n = 0; n < entryCount; n++) {
    if (offset + 46 > buffer.length || buffer.readUInt32LE(offset) !== 0x02014b50) {
      throw new PackageImportError("The map file's ZIP directory is damaged.");
    }
    const flags = buffer.readUInt16LE(offset + 8);
    const method = buffer.readUInt16LE(offset + 10);
    const crc = buffer.readUInt32LE(offset + 16);
    const compressedSize = buffer.readUInt32LE(offset + 20);
    const uncompressedSize = buffer.readUInt32LE(offset + 24);
    const nameLength = buffer.readUInt16LE(offset + 28);
    const extraLength = buffer.readUInt16LE(offset + 30);
    const commentLength = buffer.readUInt16LE(offset + 32);
    const localOffset = buffer.readUInt32LE(offset + 42);
    const name = buffer.toString("utf8", offset + 46, offset + 46 + nameLength);
    entries.push({ name, flags, method, crc, compressedSize, uncompressedSize, localOffset });
    offset += 46 + nameLength + extraLength + commentLength;
  }
  if (offset - cdOffset > cdSize + 64) throw new PackageImportError("The map file's ZIP directory is damaged.");
  return entries;
}

function extractZipEntry(buffer, entry) {
  if (entry.localOffset + 30 > buffer.length || buffer.readUInt32LE(entry.localOffset) !== 0x04034b50) {
    throw new PackageImportError(`The map file entry '${entry.name}' is damaged.`);
  }
  const nameLength = buffer.readUInt16LE(entry.localOffset + 26);
  const extraLength = buffer.readUInt16LE(entry.localOffset + 28);
  const dataStart = entry.localOffset + 30 + nameLength + extraLength;
  const data = buffer.subarray(dataStart, dataStart + entry.compressedSize);
  if (data.length !== entry.compressedSize) throw new PackageImportError(`The map file entry '${entry.name}' is truncated.`);
  let content;
  if (entry.method === 0) content = Buffer.from(data);
  else if (entry.method === 8) {
    try { content = zlib.inflateRawSync(data); }
    catch (error) { throw new PackageImportError(`The map file entry '${entry.name}' could not be decompressed.`); }
  } else {
    throw new PackageImportError(`The map file entry '${entry.name}' uses an unsupported ZIP compression method.`, 415);
  }
  if (content.length !== entry.uncompressedSize) throw new PackageImportError(`The map file entry '${entry.name}' has the wrong size.`);
  if (crc32(content) !== entry.crc) throw new PackageImportError(`The map file entry '${entry.name}' failed its checksum.`);
  return content;
}

// ---- Manifest rules (mirror Tools/Install-CourseModPackage.ps1) ----
function isAllowedPayloadPath(value) {
  if (typeof value !== "string" || !value || value.includes("\\") || value.startsWith("/") || path.isAbsolute(value)) return false;
  const segments = value.split("/");
  if (segments.some((part) => !part || part === "." || part === "..")) return false;
  const extension = path.extname(value).toLowerCase();
  if (segments[0] === "Data" && segments.length === 2 && extension === ".json") return true;
  if (segments[0] === "Maps" && segments.length >= 2 && (extension === ".bundle" || extension === ".unity3d" || extension === ".assetbundle" || extension === ".png" || extension === ".json")) return true;
  return false;
}

function validateManifest(manifest) {
  if (!manifest || typeof manifest !== "object") throw new PackageImportError("The map file has no readable manifest.json.");
  if (manifest.schemaVersion !== 1 || manifest.packageType !== "DiscGolfMastersCourse") {
    throw new PackageImportError("Unsupported course package manifest; this file was not made by Course Studio's packaging tool.");
  }
  if (manifest.mapFileFormat != null && Number(manifest.mapFileFormat) !== MAP_FILE_FORMAT) {
    throw new PackageImportError(`Unsupported map file format version ${manifest.mapFileFormat}; this Course Studio reads map file format ${MAP_FILE_FORMAT}.`, 409);
  }
  if (typeof manifest.id !== "string" || !/^[A-Za-z0-9_-]{1,48}$/.test(manifest.id)) throw new PackageImportError("The map file's package ID is invalid.");
  if (typeof manifest.version !== "string" || !/^\d+\.\d+\.\d+$/.test(manifest.version)) throw new PackageImportError("The map file's package version is invalid.");
  if (manifest.importedMap && !(typeof manifest.assetPermissionReference === "string" && manifest.assetPermissionReference.trim())) {
    throw new PackageImportError("This imported map package records no redistribution permission reference; installation was refused.");
  }
  if (!Array.isArray(manifest.files) || manifest.files.length < 1) throw new PackageImportError("The map file contains no payload files.");
  const seen = new Set();
  for (const item of manifest.files) {
    if (!item || !isAllowedPayloadPath(item.path)) {
      throw new PackageImportError(`The map file lists a path the loader does not accept: ${item && item.path}`);
    }
    if (typeof item.sha256 !== "string" || !/^[A-Fa-f0-9]{64}$/.test(item.sha256)) {
      throw new PackageImportError(`Invalid checksum for ${item.path} in the map file.`);
    }
    const key = item.path.toLowerCase();
    if (seen.has(key)) throw new PackageImportError(`Duplicate case-insensitive package path: ${item.path}`);
    seen.add(key);
  }
  const courseJsons = manifest.files.map((item) => item.path).filter((p) => p.toLowerCase().startsWith("courses/") && p.toLowerCase().endsWith(".json"));
  if (courseJsons.length < 1) throw new PackageImportError("The map file contains no course JSON.");
  if (manifest.mapFileFormat == null && courseJsons.length !== 1) {
    throw new PackageImportError("This multi-course map file does not declare mapFileFormat; re-export it with current Course Studio tooling.", 409);
  }
  if (!courseJsons.some((p) => path.basename(p, path.extname(p)).toLowerCase() === manifest.id.toLowerCase())) {
    throw new PackageImportError("The map file's package ID does not name one of its course JSON files.");
  }
  const bundleCount = manifest.files.filter((item) => item.path.toLowerCase().startsWith("maps/")).length;
  if (Boolean(manifest.importedMap) !== (bundleCount > 0)) {
    throw new PackageImportError("The map file's imported-map flag does not match its bundle files.");
  }
  return manifest;
}

function compareVersions(left, right) {
  const a = String(left).split(".").map((part) => parseInt(part, 10) || 0);
  const b = String(right).split(".").map((part) => parseInt(part, 10) || 0);
  for (let i = 0; i < 3; i++) {
    const diff = (a[i] || 0) - (b[i] || 0);
    if (diff) return diff;
  }
  return 0;
}

function safeTarget(contentRoot, relative) {
  const destination = path.resolve(contentRoot, relative);
  if (destination === contentRoot || !destination.startsWith(contentRoot + path.sep)) {
    throw new PackageImportError(`Install path escapes the content folder: ${relative}`, 403);
  }
  return destination;
}

// Install one map file into the course library. `zipPath` is a file the caller already staged;
// `overwrite` replaces existing files (the UI confirms first); `currentVersion` gates on
// manifest.minimumCourseStudioVersion when the server knows its own version.
function installMapPackage(options) {
  const { zipPath, contentRoot, courseFiles, overwrite, currentVersion } = options;
  const stat = fs.statSync(zipPath);
  if (stat.size > MAX_ZIP_BYTES) throw new PackageImportError("The map file is too large.", 413);
  const zip = fs.readFileSync(zipPath);

  const entries = readZipEntries(zip);
  const manifestEntry = entries.find((entry) => entry.name === "manifest.json");
  if (!manifestEntry) throw new PackageImportError("The map file has no manifest.json at its root.");
  let manifest;
  try { manifest = JSON.parse(extractZipEntry(zip, manifestEntry).toString("utf8")); }
  catch (error) {
    if (error instanceof PackageImportError) throw error;
    throw new PackageImportError("The map file's manifest.json is not valid JSON.");
  }
  validateManifest(manifest);
  if (currentVersion && manifest.minimumCourseStudioVersion &&
      compareVersions(manifest.minimumCourseStudioVersion, currentVersion) > 0) {
    throw new PackageImportError(`This map file needs Course Studio ${manifest.minimumCourseStudioVersion} or newer; this install is ${currentVersion}. Update Course Studio first.`, 409);
  }

  // Extract and hash-verify every payload file before anything touches the library.
  const payloadEntries = new Map();
  let totalUncompressed = 0;
  for (const entry of entries) {
    if (!entry.name.startsWith("Payload/") || entry.name.endsWith("/")) continue;
    const relative = entry.name.slice("Payload/".length);
    if (!isAllowedPayloadPath(relative)) {
      throw new PackageImportError(`The map file carries a file the loader does not accept: ${entry.name}`);
    }
    totalUncompressed += entry.uncompressedSize;
    if (totalUncompressed > MAX_UNCOMPRESSED_BYTES) throw new PackageImportError("The map file expands beyond the supported size.", 413);
    payloadEntries.set(relative.toLowerCase(), { relative, entry });
  }
  const verified = [];
  for (const item of manifest.files) {
    const found = payloadEntries.get(item.path.toLowerCase());
    if (!found) throw new PackageImportError(`The map file's manifest lists ${item.path}, but the archive does not carry it.`);
    const content = extractZipEntry(zip, found.entry);
    const hash = crypto.createHash("sha256").update(content).digest("hex");
    if (hash.toLowerCase() !== item.sha256.toLowerCase()) {
      throw new PackageImportError(`Checksum mismatch for ${item.path}; the map file is damaged or was altered.`);
    }
    verified.push({ relative: item.path, content });
  }
  if (payloadEntries.size > verified.length) {
    const listed = new Set(manifest.files.map((item) => item.path.toLowerCase()));
    const extra = [...payloadEntries.values()].find((found) => !listed.has(found.relative.toLowerCase()));
    throw new PackageImportError(`The map file carries ${extra.relative}, which its manifest does not list.`);
  }

  // Course records: parse each and enforce the ID rules against the library.
  const courses = [];
  const packageIds = new Set();
  for (const file of verified) {
    if (!file.relative.toLowerCase().endsWith(".json")) continue;
    let course;
    try { course = JSON.parse(file.content.toString("utf8")); }
    catch (error) { throw new PackageImportError(`The map file's ${file.relative} is not valid JSON.`); }
    if (!course || typeof course.id !== "string" || path.basename(file.relative, ".json").toLowerCase() !== course.id.toLowerCase()) {
      throw new PackageImportError(`The course ID in ${file.relative} does not match its file name.`);
    }
    if (!Array.isArray(course.holes) || course.holes.length < 1 || course.holes.length > 18) {
      throw new PackageImportError(`The course '${course.id}' in the map file does not have between 1 and 18 holes.`);
    }
    packageIds.add(course.id.toLowerCase());
    courses.push(course);
  }

  let existingCourseIds = new Map();
  try {
    for (const name of fs.readdirSync(courseFiles)) {
      if (!name.toLowerCase().endsWith(".json")) continue;
      let existing;
      try { existing = JSON.parse(fs.readFileSync(path.join(courseFiles, name), "utf8")); }
      catch (error) { continue; }
      if (existing && typeof existing.id === "string" && packageIds.has(existing.id.toLowerCase())) {
        existingCourseIds.set(existing.id.toLowerCase(), name);
      }
    }
  } catch (error) { /* a missing Courses folder is a fresh library */ }
  // An existing library course with the same ID is only allowed when this package replaces that
  // very file (same name); a different file keeping the ID is the installer's collision refusal.
  const packageCourseNames = new Set(verified
    .filter((file) => file.relative.toLowerCase().endsWith(".json"))
    .map((file) => path.basename(file.relative).toLowerCase()));
  for (const [id, fileName] of existingCourseIds) {
    if (!packageCourseNames.has(fileName.toLowerCase())) {
      throw new PackageImportError(`Course ID '${id}' is already used by '${fileName}'. Rename one course before installing.`, 409);
    }
  }

  // Overwrite refusal: any existing target without an explicit confirm stops the whole install.
  const targets = verified.map((file) => ({ relative: file.relative, content: file.content, target: safeTarget(contentRoot, file.relative) }));
  if (!overwrite) {
    const clashes = targets.filter((file) => fs.existsSync(file.target)).map((file) => file.relative);
    if (clashes.length) {
      throw new PackageImportError(`These files already exist and nothing was installed: ${clashes.join(", ")}. Confirm the replacement to overwrite them.`, 409);
    }
  }

  // Install: create directories, then copy, rolling back anything newly created on failure.
  const created = [];
  try {
    for (const file of targets) {
      fs.mkdirSync(path.dirname(file.target), { recursive: true });
      if (!fs.existsSync(file.target)) created.push(file.target);
      fs.writeFileSync(file.target, file.content);
    }
  } catch (error) {
    for (const target of created.reverse()) {
      try { if (fs.existsSync(target)) fs.unlinkSync(target); } catch (cleanupError) { /* leave what we cannot remove */ }
    }
    if (error instanceof PackageImportError) throw error;
    throw new PackageImportError(`Could not write the map file into the course library: ${error.message}`, 500);
  }

  return {
    id: manifest.id,
    name: manifest.name || manifest.id,
    version: manifest.version,
    minimumCourseStudioVersion: manifest.minimumCourseStudioVersion || "",
    mapFileFormat: manifest.mapFileFormat == null ? 0 : Number(manifest.mapFileFormat),
    importedMap: Boolean(manifest.importedMap),
    sourceStudioDocument: manifest.sourceStudioDocument || "",
    courses: courses.map((course) => ({ id: course.id, name: course.name, holes: course.holes.length })),
    installed: targets.map((file) => file.relative),
  };
}

module.exports = {
  MAX_ZIP_BYTES,
  MAP_FILE_FORMAT,
  PackageImportError,
  crc32,
  readZipEntries,
  extractZipEntry,
  isAllowedPayloadPath,
  validateManifest,
  compareVersions,
  installMapPackage,
};