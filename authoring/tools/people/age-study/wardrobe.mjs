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

try {
  const grooming = [];
  const frames = [];
  const output = join(scratch, "parts");
  for (const study of ["age-study", "skull-study"]) {
    const source = join(studies, study);
    execFileSync("unzip", ["-q", join(source, "Models.zip"), "-d", scratch]);
    const youngest = study === "skull-study";
    for (const entry of JSON.parse(readFileSync(join(source, "study.json"))).models) {
      if (!youngest && entry.ageBand === "6-8") continue;
      const band = youngest ? "6-8" : entry.ageBand;
      const file = youngest ? "finished/" + entry.id + ".glb" : "models/" + entry.key + ".glb";
      const id = "child-" + band + "-" + (entry.id ?? entry.identity.toLowerCase());
      const rig = open(join(scratch, file));
      if (!youngest) paintEyes(rig, join(scratch, file));
      const dress = rig.j.nodes.some(n => n.name === "garment.robe");
      const hair = dress ? "braids" : "short";
      const dyeParts = dress
        ? { outer: ["boots"], shirt: ["robe"], legs: ["boots.sole"] }
        : { outer: ["boots"], shirt: ["shirt"], legs: ["trousers"] };
      const cut = id + "-clothes";
      write("frame.json", { collar: file, fits: [{ file, face: id, cut, dyeParts }] });
      run("fitted.mjs", scratch, output);
      grooming.push({ id, styles: { [hair]: { file } } });
      frames.push({ id, band, hair, eyes: +rig.j.nodes[0].extras.eyeAnchorRest[1].toFixed(5) });
    }
  }
  write("gear.json", { grooming, carry: {} });
  run("gear/build.mjs", join(scratch, "gear.json"), output, join(output, "gear"));
  for (const { id, hair } of frames) {
    for (const part of [id + "-town", id + "-portrait", id + "-clothes", "groom/" + id + "-" + hair])
      copyFileSync(join(output, part + ".glb"), join(dest, part + ".glb"));
  }
  run("fitted-motion.mjs", ...frames.map(f => f.id));
  for (const row of frames) console.log(JSON.stringify(row));
} finally {
  rmSync(scratch, { recursive: true, force: true });
}
