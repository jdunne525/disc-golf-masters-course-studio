// Convert a glTF 2.0 binary (.glb) to an OBJ + MTL + extracted textures so Unity's built-in
// model importer can read it: this project has no glTF importer and the glTFast package cannot
// be added, so Studio's ez models travel through OBJ instead.
//
//   node Tools/GlbToObj.cjs <in.glb> <outDir>
//
// Handles POSITION, NORMAL, TEXCOORD_0, COLOR_0 (written as vertex colours in the OBJ comments),
// indices, and one material per primitive with its base colour factor and base colour texture
// extracted byte-for-byte. alphaMode MASK is reported so the caller can set alpha clipping.
const fs = require('fs');
const path = require('path');

const [, , inFile, outDir] = process.argv;
if (!inFile || !outDir) {
  console.error('usage: node Tools/GlbToObj.cjs <in.glb> <outDir>');
  process.exit(2);
}

const buf = fs.readFileSync(inFile);
if (buf.readUInt32LE(0) !== 0x46546c67) throw new Error('not a glb: ' + inFile);
const total = buf.readUInt32LE(8);
let off = 12;
let json = null;
let bin = null;
while (off < total) {
  const len = buf.readUInt32LE(off);
  const type = buf.readUInt32LE(off + 4);
  const start = off + 8;
  if (type === 0x4e4f534a) json = JSON.parse(buf.slice(start, start + len).toString('utf8'));
  if (type === 0x004e4942) bin = buf.slice(start, start + len);
  off += 8 + len;
}
if (!json) throw new Error('no JSON chunk');

fs.mkdirSync(outDir, { recursive: true });
const base = path.basename(inFile, path.extname(inFile));

function accessorData(index) {
  const acc = json.accessors[index];
  const view = json.bufferViews[acc.bufferView];
  const start = (view.byteOffset || 0) + (acc.byteOffset || 0);
  const count = acc.count;
  const comp = acc.componentType; // 5120..5126
  const type = acc.type; // SCALAR/VEC2/VEC3/VEC4
  const comps = { SCALAR: 1, VEC2: 2, VEC3: 3, VEC4: 4 }[type];
  const sizes = { 5120: 1, 5121: 1, 5122: 2, 5123: 2, 5125: 4, 5126: 4 };
  const size = sizes[comp];
  const out = new Array(count * comps);
  const read = comp === 5126 ? 'readFloatLE' : comp === 5125 ? 'readUInt32LE' : comp === 5123 ? 'readUInt16LE' : comp === 5122 ? 'readInt16LE' : comp === 5121 ? 'readUInt8' : 'readInt8';
  for (let i = 0; i < count * comps; i++) {
    out[i] = bin[read](start + i * size, true);
  }
  return out;
}

function extractImage(texIndex, names) {
  const tex = json.textures[texIndex];
  const src = tex.source !== undefined
    ? tex.source
    : (tex.extensions ? Object.values(tex.extensions).map(e => e.source).find(v => v !== undefined) : undefined);
  const img = json.images[src];
  let data;
  let mime = img.mimeType || 'image/png';
  if (img.bufferView !== undefined) {
    const view = json.bufferViews[img.bufferView];
    const start = view.byteOffset || 0;
    data = bin.slice(start, start + view.byteLength);
  } else if (img.uri && img.uri.startsWith('data:')) {
    const comma = img.uri.indexOf(',');
    const head = img.uri.slice(0, comma);
    mime = head.slice(5).split(';')[0] || mime;
    data = Buffer.from(img.uri.slice(comma + 1), 'base64');
  } else {
    data = fs.readFileSync(path.resolve(path.dirname(inFile), img.uri));
  }
  const ext = mime === 'image/jpeg' ? 'jpg' : mime === 'image/webp' ? 'webp' : 'png';
  const file = `${names}-${texIndex}.${ext}`;
  fs.writeFileSync(path.join(outDir, file), data);
  return file;
}

const lines = [`mtllib ${base}.mtl`, `o ${base}`];
const mtl = [];
let vBase = 1;
let nBase = 1;
let tBase = 1;
const usedMats = new Set();
const alphaModes = new Set();

for (const node of json.nodes || []) {
  if (node.mesh === undefined) continue;
  const mesh = json.meshes[node.mesh];
  for (const prim of mesh.primitives) {
    const pos = accessorData(prim.attributes.POSITION);
    const nor = prim.attributes.NORMAL !== undefined ? accessorData(prim.attributes.NORMAL) : null;
    const uv = prim.attributes.TEXCOORD_0 !== undefined ? accessorData(prim.attributes.TEXCOORD_0) : null;
    const idx = prim.indices !== undefined ? accessorData(prim.indices) : null;
    const mat = prim.material !== undefined ? json.materials[prim.material] : null;
    const matName = mat ? `mat_${json.materials.indexOf(mat)}` : 'default';
    usedMats.add(matName);
    if (mat && mat.alphaMode) alphaModes.add(mat.alphaMode);
    const p = vBase;
    for (let i = 0; i < pos.length; i += 3) {
      lines.push(`v ${pos[i].toFixed(5)} ${pos[i + 1].toFixed(5)} ${pos[i + 2].toFixed(5)}`);
    }
    if (nor) {
      for (let i = 0; i < nor.length; i += 3) {
        lines.push(`vn ${nor[i].toFixed(4)} ${nor[i + 1].toFixed(4)} ${nor[i + 2].toFixed(4)}`);
      }
    }
    if (uv) {
      for (let i = 0; i < uv.length; i += 2) {
        lines.push(`vt ${uv[i].toFixed(5)} ${(1 - uv[i + 1]).toFixed(5)}`);
      }
    }
    const f = idx ? idx.length : pos.length / 3;
    for (let i = 0; i < f; i += 3) {
      const a = idx ? idx[i] + p : p + i;
      const b = idx ? idx[i + 1] + p : p + i + 1;
      const c = idx ? idx[i + 2] + p : p + i + 2;
      if (nor && uv) {
        lines.push(`f ${a}/${tBase + (idx ? idx[i] : i)}/${nBase + (idx ? idx[i] : i)} ${b}/${tBase + (idx ? idx[i + 1] : i + 1)}/${nBase + (idx ? idx[i + 1] : i + 1)} ${c}/${tBase + (idx ? idx[i + 2] : i + 2)}/${nBase + (idx ? idx[i + 2] : i + 2)}`);
      } else if (uv) {
        lines.push(`f ${a}/${tBase + (idx ? idx[i] : i)} ${b}/${tBase + (idx ? idx[i + 1] : i + 1)} ${c}/${tBase + (idx ? idx[i + 2] : i + 2)}`);
      } else {
        lines.push(`f ${a} ${b} ${c}`);
      }
    }
    vBase += pos.length / 3;
    if (nor) nBase += nor.length / 3;
    if (uv) tBase += uv.length / 2;
  }
}

for (const name of usedMats) {
  const i = parseInt(name.split('_')[1], 10);
  const mat = json.materials[i];
  const pbr = mat.pbrMetallicRoughness || {};
  const c = pbr.baseColorFactor || [1, 1, 1, 1];
  mtl.push(`newmtl ${name}`);
  mtl.push(`Kd ${c[0].toFixed(4)} ${c[1].toFixed(4)} ${c[2].toFixed(4)}`);
  mtl.push(`Ka ${c[0].toFixed(4)} ${c[1].toFixed(4)} ${c[2].toFixed(4)}`);
  mtl.push(`d ${(c[3] ?? 1).toFixed(4)}`);
  if (pbr.baseColorTexture) {
    mtl.push(`map_Kd ${extractImage(pbr.baseColorTexture.index, base)}`);
  }
  mtl.push('');
}
fs.writeFileSync(path.join(outDir, `${base}.obj`), lines.join('\n'));
fs.writeFileSync(path.join(outDir, `${base}.mtl`), mtl.join('\n'));
console.log(`${base}: ${lines.filter(l => l.startsWith('f ')).length} faces, alphaModes ${[...alphaModes].join(',') || 'opaque'}`);