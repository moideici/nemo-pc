// Exporte les décors de fête du site (nemo-https/public/static/decor/*.js) vers src/NemoPc/Assets/decors.json.gz (compressé), lu par l'app (NemoPc.Core/Startup/DecorCatalog.cs).
// Pour chaque fête : toutes les images distinctes (SVG statique + légende) et une table « (bonnes réponses, exercices terminés) -> image », calculée avec la VRAIE règle
// fromProgress du site : le décor de l'app est identique à celui du site, sans réécrire 21 règles en C#.
// Usage : node scripts/export-decors.mjs [chemin\vers\nemo-https] (par défaut ..\nemo-https)
import { pathToFileURL } from "node:url";
import fs from "node:fs";
import path from "node:path";
import zlib from "node:zlib";

const site = path.resolve(process.argv[2] || path.join(import.meta.dirname, "..", "..", "nemo-https"));
const { SCENES } = await import(pathToFileURL(path.join(site, "public", "static", "decor", "scenes.js")).href);
const { normalizeState } = await import(pathToFileURL(path.join(site, "public", "static", "decor", "state.js")).href);

const MAX_ANSWERS = 120; // au-delà, la table est saturée (vérifié plus bas)
const MAX_EXERCISES = 12;
const out = { version: 1, scenes: {} };

for (const [id, scene] of Object.entries(SCENES)) {
  const frames = [];
  const index = new Map();
  const table = [];
  const frameFor = (answers, exercises) => {
    const state = normalizeState({ answers, exercises }, { fromProgress: scene.fromProgress, caps: scene.caps });
    const svg = scene.svg(state, { size: 120, animate: false });
    const caption = scene.caption(state);
    const key = svg + "\u0000" + caption;
    if (!index.has(key)) { index.set(key, frames.length); frames.push({ caption, svg }); }
    return index.get(key);
  };
  for (let a = 0; a <= MAX_ANSWERS; a++) {
    const row = [];
    for (let e = 0; e <= MAX_EXERCISES; e++) row.push(frameFor(a, e));
    table.push(row);
  }
  const saturated = frameFor(100000, 1000) === table[MAX_ANSWERS][MAX_EXERCISES];
  if (!saturated) console.warn(`Attention : ${id} progresse encore au-delà de ${MAX_ANSWERS} réponses / ${MAX_EXERCISES} exercices.`);
  out.scenes[id] = { name: scene.name, frames, table };
}

const target = path.join(import.meta.dirname, "..", "src", "NemoPc", "Assets", "decors.json.gz");
fs.mkdirSync(path.dirname(target), { recursive: true });
fs.writeFileSync(target, zlib.gzipSync(JSON.stringify(out), { level: 9 }));
console.log(`${Object.keys(out.scenes).length} décors, ${(fs.statSync(target).size / 1024).toFixed(0)} Ko -> ${target}`);
