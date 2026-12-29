// Split each approved dressed study on its own bind pose. Even the two
// shortest builds differ slightly around the neck and need their own collar.
import { execFileSync } from "node:child_process";
import { copyFileSync, mkdtempSync, readFileSync, writeFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { resolve, join } from "node:path";
import { fileURLToPath } from "node:url";
import { open } from "../fit-glb.mjs";

const studio = resolve(process.argv[2]);
const tools = fileURLToPath(new URL("../", import.meta.url));
const root = resolve(tools, "../../..");
const studies = join(root, "authoring/assets/parahuman-work/metahuman-tailoring");
const dest = join(root, "content/game/people/fitted");
const scratch = mkdtempSync(join(tmpdir(), "wandering-children-"));
const write = (file, object) => writeFileSync(join(scratch, file), JSON.stringify(object));
const run = (script, ...args) =>
  execFileSync(process.execPath, [join(tools, script), studio, ...args], { stdio: "inherit" });

// The two older studies used solid-colour globes. Give them the same UV
// projection as the painted study so the reducer keeps the iris material.
function paintEyes(rig, path) {
  const { j } = rig;
  const colour = JSON.parse(readFileSync(join(dest, "../looks.json"))).eyeColours.hazel;
  const png = readFileSync(join(dest, "eyes", colour.slice(1) + ".png"));
  const image = j.images.push({ mimeType: "image/png", bufferView: rig.add(png) }) - 1;
  const index = j.textures.push({ source: image }) - 1;
  const material = j.materials.push({
    name: "eyes",
    pbrMetallicRoughness: { metallicFactor: 0, roughnessFactor: 0.69, baseColorTexture: { index } },
  }) - 1;
  for (const name of ["eyeLeft_lod0_mesh", "eyeRight_lod0_mesh"]) {
    const eye = rig.mesh(name);
    const { min, max } = j.accessors[eye.p.attributes.POSITION];
    for (let i = 0; i < eye.POSITION.length / 3; i++) {
      eye.TEXCOORD_0[2 * i] = 0.07 + 0.86 * (eye.POSITION[i * 3] - min[0]) / (max[0] - min[0]);
      eye.TEXCOORD_0[2 * i + 1] = 0.07 + 0.86 * (max[1] - eye.POSITION[i * 3 + 1]) / (max[1] - min[1]);
    }
    delete eye.p.attributes.COLOR_0;
    eye.p.material = material;
  }
  rig.save(path);
}

// The original gallery has one cut per face. The extra gallery has
// additional cuts and styles for those same heads, and new paired fits.
function rows(study) {
  const source = join(studies, study);
  const data = JSON.parse(readFileSync(join(source, "study.json")));
  const items = [];
  for (const entry of data.models) {
    if (study === "child-variety") {
      items.push(entry);
      continue;
    }
    const young = study === "skull-study";
    if (!young && entry.ageBand === "6-8") continue;
    const band = young ? "6-8" : entry.ageBand;
    const id = "child-" + band + "-" + (entry.id ?? entry.identity.toLowerCase());
    const file = young ? "finished/" + entry.id + ".glb" : "models/" + entry.key + ".glb";
    items.push({ id, file, band, cut: "clothes", head: true, painted: young });
  }
  return items;
}

function colours(rig) {
  const has = type => rig.j.nodes.some(n => n.name === "garment." + type);
  if (has("apron")) return { outer: ["apron"], shirt: ["robe"], legs: ["boots"] };
  if (has("robe")) return { outer: ["boots"], shirt: ["robe"], legs: ["boots.sole"] };
  return {
    outer: has("waistcoat") ? ["waistcoat"] : ["boots"],
    shirt: ["shirt"],
    legs: ["trousers", "breeches", "skirt"],
  };
}

// Keep the bib, waist tape and skirt moving with the robe below them.
// These are the two fitted waist lines measured on the younger rigs.
function pinafore(band) {
  const small = band === "6-8";
  const waist = small ? 0.755 : 0.86;
  const skirt = {
    garment: "robe", startY: waist - 0.13, centreZ: 0.01,
    flareLength: 0.37, flareX: 0.11, flareZ: 0.19, hipBlend: 0.17,
    kneeY: small ? 0.36 : 0.425, kneeBlend: 0.17, crossWidth: 0.093, follow: 0.94,
  };
  const apron = {
    spreadPanel: true, waist, width: small ? 0.13 : 0.145, front: small ? 0.11 : 0.13,
    back: small ? 0.125 : 0.14, panelWidth: small ? 0.126 : 0.149,
    gather: waist, ease: 0.019, kneeStart: waist - 0.11,
    kneeLength: 0.19, kneeWidth: 0.142, taper: 0.12, lift: 0.027,
  };
  return { skirt, apron };
}

// The separate walking skirt is only worn on the 160 cm frame. Use
// continuous weights across its front so a long stride doesn't split the hem.
function layersFor(entry, rig) {
  if (entry.design === "pinafore") return pinafore(entry.band);
  if (!rig.j.nodes.some(n => n.name === "garment.skirt")) return {};
  return {
    skirt: {
      garment: "skirt", startY: 0.79, centreZ: 0.01,
      flareLength: 0.49, flareX: 0.22, flareZ: 0.30, hipBlend: 0.21,
      kneeY: 0.48, kneeBlend: 0.22, crossWidth: 0.11, follow: 0.94,
    },
  };
}

try {
  const only = process.argv.slice(3);
  const grooming = [];
  const frames = [];
  const output = join(scratch, "parts");
  const pieces = [];
  for (const study of ["age-study", "skull-study", "child-variety"]) {
    const fits = rows(study).filter(row => !only.length || only.includes(row.id + "-" + row.cut));
    if (!fits.length) continue;
    const source = join(studies, study);
    const files = fits.map(f => f.file);
    if (study === "child-variety")
      for (const file of files) copyFileSync(join(source, file), join(scratch, file));
    else execFileSync("unzip", ["-q", join(source, "Models.zip"), ...files, "-d", scratch]);
    for (const entry of fits) {
      const { id, file, band, head } = entry;
      const rig = open(join(scratch, file));
      if (!entry.painted) paintEyes(rig, join(scratch, file));
      const dress = rig.j.nodes.some(n => n.name === "garment.robe");
      const hair = entry.hair ?? (dress ? "braids" : "short");
      const cut = id + "-" + entry.cut;
      const layers = layersFor(entry, rig);
      write("frame.json", { collar: file, fits: [{ file, face: head ? id : null, cut, dyeParts: colours(rig), ...layers }] });
      run("fitted.mjs", scratch, output);
      grooming.push({ id, styles: { [hair]: { file } } });
      pieces.push(cut, "groom/" + id + "-" + hair);
      if (head) {
        pieces.push(id + "-town", id + "-portrait");
        frames.push({ id, band, hair, eyes: +rig.j.nodes[0].extras.eyeAnchorRest[1].toFixed(5) });
      }
    }
  }
  write("gear.json", { grooming, carry: {} });
  run("gear/build.mjs", join(scratch, "gear.json"), output, join(output, "gear"));
  for (const part of pieces)
    copyFileSync(join(output, part + ".glb"), join(dest, part + ".glb"));
  if (frames.length) run("fitted-motion.mjs", ...frames.map(f => f.id));
  for (const row of frames) console.log(JSON.stringify(row));
} finally {
  rmSync(scratch, { recursive: true, force: true });
}
