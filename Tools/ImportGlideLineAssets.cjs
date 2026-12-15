// Import GlideLine Studio's assets into the Unity scene project, as-is, then regenerate the
// scene data from the course document.
//
//   node Tools/ImportGlideLineAssets.cjs [studioRoot] [unityAssetsDir] [courseDocument]
//
// Defaults: G:/work/git/GlideLine, <repo>/_sandbox/thunder-unity/Assets, and the Thunder Hollow
// document. Studio-derived files stay under git-ignored paths; nothing here commits original
// assets. Every file copied is one Studio publishes in its public/ tree, byte for byte: the ground
// colour and normal scan sheets, the building siding/roofing scans, the sign graphics, the sky
// plates, the chainlink fence texture, the rock scans, the backdrop plates and the ez grass and
// flower models. The ground and tree colours come from the document's own style and look3d blocks
// via gen-unity-data.cjs, which is the importer's document half.
const fs = require('fs');
const path = require('path');
const { spawnSync } = require('child_process');

const repo = path.resolve(__dirname, '..');
const studio = path.resolve(process.argv[2] || 'G:/work/git/GlideLine');
const assets = path.resolve(process.argv[3] || path.join(repo, '_sandbox/thunder-unity/Assets'));
const doc = process.argv[4] || path.join(repo, 'maps/thunder-hollow.dgcourse (1).json');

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
    ['sky/midday.jpg', 'sky-midday.jpg'],
    ['backdrop/forest.jpg', 'backdrop-forest.jpg'],
    ['backdrop/forest-soft.jpg', 'backdrop-forest-soft.jpg'],
    ['parts/fence/chainlink.png', 'fence-chainlink.png'],
];

let copied = 0;
let missing = 0;
for (const [src, dst] of FILES) {
    const from = path.join(studio, 'public', src);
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
    const from = path.join(studio, 'public', folder);
    if (!fs.existsSync(from)) continue;
    const to = path.join(assets, dst);
    fs.mkdirSync(to, { recursive: true });
    for (const f of fs.readdirSync(from)) {
        if (!/\.(jpg|png|glb|txt)$/i.test(f)) continue;
        fs.copyFileSync(path.join(from, f), path.join(to, f));
        copied++;
    }
}

const gen = spawnSync(process.execPath, [path.join(repo, 'Tools/UnitySceneBuild/gen-unity-data.cjs'), doc, path.join(assets, 'Data')], { stdio: 'inherit' });
if (gen.status !== 0) process.exit(gen.status || 1);
console.log(`import: ${copied} Studio files copied, ${missing} missing; data regenerated into ${path.join(assets, 'Data')}`);