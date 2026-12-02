import { readFile, writeFile, mkdir, copyFile } from "node:fs/promises";
import { join } from "node:path";

const [tag, output] = process.argv.slice(2);
if (!/^foundry-v\d+\.\d+\.\d+$/.test(tag ?? "") || !output)
    throw new Error("Usage: node release/build-foundry.mjs foundry-vX.Y.Z <output>");

const manifest = JSON.parse(await readFile("foundry-module/module.json", "utf8"));
if (tag !== `foundry-v${manifest.version}`)
    throw new Error("The release tag must match the version in foundry-module/module.json.");

const base = "https://github.com/Tommo999/rules-desk";
manifest.url = base;
manifest.manifest = "https://raw.githubusercontent.com/Tommo999/rules-desk/foundry-manifest/module.json";
manifest.download = `${base}/releases/download/${tag}/rules-desk-${manifest.version}.zip`;
await mkdir(output, { recursive: true });
const files = ["rules-desk.mjs", "bridge.mjs", "rules-desk.css", "window.hbs"];
await Promise.all(files.map(file => copyFile(join("foundry-module", file), join(output, file))));
await copyFile("LICENSE", join(output, "LICENSE"));
await writeFile(join(output, "module.json"), JSON.stringify(manifest, null, 2) + "\n");
