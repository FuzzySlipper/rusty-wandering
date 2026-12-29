import {
  readFileSync as read,
  writeFileSync as write,
  openSync,
  closeSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  renameSync,
  rmSync,
} from "node:fs";
import { join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { execFileSync } from "node:child_process";
import { parseArgs } from "node:util";
import { readCatalog, catalog, sheets, csv } from "./catalog.mjs";
import { selectSamples, exportSamples, displayWraps } from "./samples.mjs";
import { render, shots, printCatalog, portraitShots, studyShots, eyeShots, bodyShots, notableShots } from "./render.mjs";

const string = { type: "string" };
const { values: args } = parseArgs({
  options: {
    render: { type: "boolean" },
    fitted: { type: "boolean" },
    bodies: string,
    print: { type: "boolean" },
    out: string,
    samples: string,
    cli: string,
    three: string,
    driver: string,
    chrome: string,
  },
});
const here = fileURLToPath(new URL(".", import.meta.url));
const root = resolve(here, "../../../..");
const people = join(root, "content/game/people"),
  pack = join(people, "parahuman");
const assets = join(root, "authoring/assets");
const out = resolve(args.out ?? join(assets, "parahuman-work/wardrobe-index"));
const photos = join(out, "photos");
mkdirSync(out, { recursive: true });
mkdirSync(join(root, ".runtime"), { recursive: true });
const scratch = mkdtempSync(join(root, ".runtime/wardrobe-"));
try {
  const source = readCatalog(people, join(assets, "characters"), join(here, "plan.json"));
  const recipeFile = args.samples ?? join(scratch, "samples.json");
  if (!args.samples) {
    console.log("Sampling the resident recipes…");
    execFileSync("dotnet", ["run", "--project", "tests/People", "-c", "Release", "--", "wardrobe", recipeFile], {
      cwd: root,
      stdio: "inherit",
    });
  }
  const records = JSON.parse(read(recipeFile));
  const model = catalog(source, records);
  if (args.bodies) {
    const masters = join(scratch, "masters");
    execFileSync("python3", [join(here, "../publish_bodies.py"), args.bodies, "--masters", masters], {
      cwd: root, stdio: "inherit",
    });
    const fitted = join(people, "fitted");
    await render([...bodyShots(model.bodies, source.frames, fitted, masters), ...notableShots(model.notables, fitted)], pack, photos, args);
  }
  if (args.fitted && !args.render && args.three) {
    console.log("Rendering fitted outfits…");
    await render(shots([], pack, scratch, [], []), pack, photos, args);
  }
  if ((args.render || args.fitted) && !args.three)
    console.warn("Pass --three with a Three.js package directory to refresh photographs. Using existing images.");
  if (args.render && args.three) {
    const picks = selectSamples(records, source.archetypes);
    const wraps = displayWraps(source.textures, picks);
    const mesh = join(scratch, "meshes");
    exportSamples(picks, [...source.studies, ...wraps], args.cli ?? "parahuman", pack, mesh);
    await render(
      shots(
        picks,
        pack,
        mesh,
        source.studies.map((r) => r.id),
        wraps
      ),
      pack,
      photos,
      args
    );
  }

  // Keep the page portable. A fresh checkout can still browse the index and
  // source swatches before the rendered views have been restored from storage.
  const data = (path, mime) => "data:image/" + mime + ";base64," + read(path).toString("base64");
  const pictures = {};
  const ids = new Set(
    [
      ...model.outfits.map((o) => o.photo && o.photo + "-back"),
      ...model.cuts.flatMap((c) => c.examples.map((e) => e.photo)),
      ...[...model.gear, ...model.cloth].flatMap((p) => [p.photo, p.sample]),
      ...model.studies.map((s) => s.photo),
      ...model.bodies.flatMap((b) => Object.values(b.views)),
      ...notableShots(model.notables, "").flatMap((job) => job.views.map((v) => v.id)),
      ...studyShots(model.faces, "").flatMap((job) => job.views.map((v) => v.id)),
      ...eyeShots(model.faces, "", model.eyeColours).flatMap((job) => job.views.map((v) => v.id)),
      ...portraitShots(model.faces, "").flatMap((job) => job.views.map((v) => v.id)),
      ...model.fits.flatMap((f) => f.looks.flatMap((l) => [l.photo, l.photo + "-back"])),
    ].filter(Boolean)
  );
  for (const id of ids) {
    const file = join(photos, id + ".webp");
    if (existsSync(file)) pictures[id] = file;
  }
  const missing = ids.size - Object.keys(pictures).length;
  model.previews = Object.keys(pictures);
  if (missing)
    model.warnings.push(missing + " previews missing. Restore authoring assets or rebuild with --render.");
  for (const piece of model.cloth) {
    const path = join(pack, "overlay/garments", piece.file);
    if (existsSync(path)) pictures["map-" + piece.id] = path;
    else model.warnings.push("No garment image for " + piece.id);
  }
  for (const warning of model.warnings) console.warn(warning);
  for (const [name, rows] of Object.entries(sheets(model))) write(join(out, name + ".csv"), csv(rows));
  const inline = (key) => read(join(here, key), "utf8");
  const template = inline("wardrobe.html")
    .replace("/* STYLE */", () => inline("style.css") + "\n" + inline("print.css"))
    .replace("/* VIEW */", () => ["faces.js", "view.js", "paper.js"].map(inline).join("\n"));
  function writePage(file, src) {
    // A single string containing every angle of every resident grows past
    // Node's string limit. Keep each script small in the browser too.
    const [before, after] = template.split("/* CATALOG */");
    const encode = (value) => JSON.stringify(value).replaceAll("<", "\\u003c");
    const entries = Object.entries(pictures);
    const batch = 64;
    const fd = openSync(file, "w");
    try {
      write(fd, before + "const photos = {}, db = " + encode(model) + ";");
      for (let i = 0; i < entries.length; i += batch) {
        const images = entries.slice(i, i + batch).map(([id, path]) => [id, src(path)]);
        write(fd, "</script><script>Object.assign(photos," + encode(Object.fromEntries(images)) + ");");
      }
      write(fd, after);
    } finally {
      closeSync(fd);
    }
  }
  // The reference sheets need only a few images. Loading all embedded portrait
  // rotations here can time out Chromium before the Hub gets its new catalog.
  if (args.print) {
    console.log("Updating the reference sheets…");
    const proof = join(scratch, "print.html");
    writePage(proof, (path) => pathToFileURL(path).href);
    await printCatalog(proof, out, args);
  }
  const portable = join(out, ".Wardrobe-" + process.pid + ".html");
  try {
    writePage(portable, (path) => data(path, path.endsWith(".webp") ? "webp" : "png"));
    renameSync(portable, join(out, "Wardrobe.html"));
  } finally {
    rmSync(portable, { force: true });
  }
  // Publish the Hub's index last, once its pictures and downloads are ready.
  const next = join(out, ".Catalog-" + process.pid + ".json");
  write(next, JSON.stringify(model, null, 2) + "\n");
  renameSync(next, join(out, "Catalog.json"));
  console.log("Built", join(out, "Wardrobe.html"));
  console.log(
    model.outfits.length,
    "ensembles,",
    model.cuts.length,
    "cuts,",
    model.cloth.length,
    "garment textures,",
    model.gear.length,
    "wearables,",
    model.studies.length,
    "studies,",
    ids.size - missing,
    "rendered views."
  );
} finally {
  rmSync(scratch, { recursive: true, force: true });
}
