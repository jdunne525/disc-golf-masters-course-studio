// Import GlideLine Studio's assets into the Unity scene project, as-is, then regenerate the
// scene data from the course document.
//
//   node Tools/ImportGlideLineAssets.cjs [studioRoot] [unityAssetsDir] [courseDocument] [--store <storeRoot>]
//
// Defaults: G:/work/git/GlideLine, <repo>/_sandbox/thunder-unity/Assets, and the Thunder Hollow
// document. With --store (or DGM_STUDIO_ASSET_STORE), the vendored Studio asset store from
// Tools/VendorStudioAssets.ps1 is used when it carries a manifest for the checkout's Studio
// version and every file it would copy verifies against the manifest's hashes; the checkout
// remains the refresh source and the fallback. Studio-derived files stay under git-ignored paths;
// nothing here commits original assets. Every file copied is one Studio publishes in its public/
// tree, byte for byte: the ground colour and normal scan sheets, the building siding/roofing
// scans, the sign graphics, the sky plates, the chainlink fence texture, the rock scans, the
// backdrop plates and the ez grass and flower models. The ground and tree colours come from the
// document's own style and look3d blocks via gen-unity-data.cjs, which is the importer's document
// half.
const fs = require('fs');
const path = require('path');
const { spawnSync } = require('child_process');

const repo = path.resolve(__dirname, '..');
const argv = process.argv.slice(2);
const storeIdx = argv.indexOf('--store');
const layoutIdx = argv.indexOf('--layout-file');
const layoutFile = layoutIdx >= 0 ? argv[layoutIdx + 1] : null;
const waterDropIdx = argv.indexOf('--water-drop');
const waterDrop = waterDropIdx >= 0 ? argv[waterDropIdx + 1] : null;
const positional = argv.filter((a, i) => !a.startsWith('--')
    && !(storeIdx >= 0 && i === storeIdx + 1)
    && !(layoutIdx >= 0 && i === layoutIdx + 1));
const storeRoot = path.resolve((storeIdx >= 0 && argv[storeIdx + 1]) || process.env.DGM_STUDIO_ASSET_STORE || path.join(repo, '_sandbox/studio-assets'));
const studio = path.resolve(positional[0] || 'G:/work/git/GlideLine');
const assets = path.resolve(positional[1] || path.join(repo, '_sandbox/thunder-unity/Assets'));
const doc = positional[2] || path.join(repo, 'maps/thunder-hollow.dgcourse (1).json');
// Optional 4th positional: the course id gen-unity-data records in course-build.json (the
// builder's GameObject prefix and owned Assets/ folder); Thunder Hollow re-imports pass ThunderHollow.
const courseId = positional[3] || null;
const crypto = require('crypto');

// public/ subfolder or file -> destination name under Assets/Data. Null keeps Studio's own name.
const FILES = [
    ['ground/color.jpg', 'ground-color.jpg'],
    ['ground/normal.jpg', 'ground-normal.jpg'],
    ['ground/color-rock.jpg', 'ground-color-rock.jpg'],
    ['ground/normal-rock.jpg', 'ground-normal-rock.jpg'],
    ['buildings/board.jpg', 'bld-board.jpg'],
    ['buildings/brick.jpg', 'bld-brick.jpg'],
    ['buildings/clay.jpg', 'bld-clay.jpg'],
    ['buildings/lap.jpg', 'bld-lap.jpg'],
    ['buildings/metal.jpg', 'bld-metal.jpg'],
    ['buildings/roofmetal.jpg', 'bld-roofmetal.jpg'],
    ['buildings/shakes.jpg', 'bld-shakes.jpg'],
    ['buildings/shingles.jpg', 'bld-shingles.jpg'],
    ['buildings/slate.jpg', 'bld-slate.jpg'],
    ['buildings/stone.jpg', 'bld-stone.jpg'],
    ['buildings/stucco.jpg', 'bld-stucco.jpg'],
    ['signs/classic.jpg', 'sign-classic.jpg'],
    ['signs/fieldguide.jpg', 'sign-fieldguide.jpg'],
    ['signs/openview.jpg', 'sign-openview.jpg'],
    ['signs/trailhead.jpg', 'sign-trailhead.jpg'],
    ['sky/midday-2k.jpg', 'sky-midday.jpg'],
    ['backdrop/forest.jpg', 'backdrop-forest.jpg'],
    ['backdrop/forest-soft.jpg', 'backdrop-forest-soft.jpg'],
    ['parts/fence/chainlink.png', 'fence-chainlink.png'],
];

// The vendored asset store (Tools/VendorStudioAssets.ps1): when it carries a manifest for this
// checkout's Studio version and every source file verifies, copy from the store instead of the
// checkout. A manifest mismatch or a missing version falls back to the checkout with a note.
let assetSourceRoot = studio;
try {
    const studioVersion = String(JSON.parse(fs.readFileSync(path.join(studio, 'package.json'), 'utf8')).version || '');
    const storeVersionRoot = path.join(storeRoot, studioVersion);
    const storeManifestPath = path.join(storeVersionRoot, 'manifest.json');
    if (studioVersion && fs.existsSync(storeManifestPath)) {
        const storeManifest = JSON.parse(fs.readFileSync(storeManifestPath, 'utf8'));
        const hashes = new Map((storeManifest.files || []).map((f) => [f.path, f.sha256]));
        const needed = FILES.map(([src]) => 'public/' + src)
            .concat(fs.existsSync(path.join(studio, 'public/rocks')) ? fs.readdirSync(path.join(studio, 'public/rocks')).map((f) => 'public/rocks/' + f) : [])
            .concat(fs.existsSync(path.join(studio, 'public/ez')) ? fs.readdirSync(path.join(studio, 'public/ez')).map((f) => 'public/ez/' + f) : []);
        const unverified = needed.filter((p) => {
            const expected = hashes.get(p);
            if (!expected) return fs.existsSync(path.join(studio, 'public', p.slice('public/'.length)));
            const actual = crypto.createHash('sha256').update(fs.readFileSync(path.join(storeVersionRoot, p.split('/').join(path.sep)))).digest('hex');
            return actual.toLowerCase() !== String(expected).toLowerCase();
        });
        if (unverified.length) {
            console.log(`asset store ${studioVersion}: ${unverified.length} file(s) missing or altered; using the checkout instead.`);
        } else {
            assetSourceRoot = storeVersionRoot;
            console.log(`asset store: using vendored Studio ${studioVersion} from ${storeVersionRoot}`);
        }
    }
} catch (error) {
    // No readable store or package version: the checkout is the source, as before.
}

let copied = 0;
let missing = 0;
for (const [src, dst] of FILES) {
    const from = path.join(assetSourceRoot, 'public', src);
    if (!fs.existsSync(from)) {
        missing++;
        console.log(`missing: public/${src}`);
        continue;
    }
    fs.mkdirSync(path.join(assets, 'Data'), { recursive: true });
    fs.copyFileSync(from, path.join(assets, 'Data', dst));
    copied++;
}

// Whole folders that stay named as Studio names them: rocks, and the ez models.
for (const [folder, dst] of [['rocks', 'Data/rocks'], ['ez', 'Data/ez']]) {
    const from = path.join(assetSourceRoot, 'public', folder);
    if (!fs.existsSync(from)) continue;
    const to = path.join(assets, dst);
    fs.mkdirSync(to, { recursive: true });
    for (const f of fs.readdirSync(from)) {
        if (!/\.(jpg|png|glb|txt)$/i.test(f)) continue;
        fs.copyFileSync(path.join(from, f), path.join(to, f));
        copied++;
    }
}

const genArgs = [path.join(repo, 'Tools/UnitySceneBuild/gen-unity-data.cjs'), doc, path.join(assets, 'Data')];
if (courseId) genArgs.push('--course-id', courseId);
// The hole plan decides which holes the world carries: a trimmed course builds the pads, tee signs,
// fairway corridors and clearTrees lines of the holes it plays, not the document's whole set.
if (layoutFile) genArgs.push('--layout-file', layoutFile);
// The water datum drop the Manager's Import page sets, so the data stage lands the water
// at the plane the person chose rather than the default 5 ft below the anchor.
if (waterDrop) genArgs.push('--water-drop', waterDrop);
const gen = spawnSync(process.execPath, genArgs, { stdio: 'inherit' });
if (gen.status !== 0) process.exit(gen.status || 1);
console.log(`import: ${copied} Studio files copied, ${missing} missing; data regenerated into ${path.join(assets, 'Data')}`);