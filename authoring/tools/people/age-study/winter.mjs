// Run on the settled winter fittings. Preserve the head, the summer
// clothes, and the animation that belongs to each child's original rig.
import { open } from "../fit-glb.mjs";
import { execFileSync } from "node:child_process";
import { copyFileSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const tools = fileURLToPath(new URL("../", import.meta.url));
const studio = resolve(process.argv[2]);
const source = resolve(tools, "../../assets/parahuman-work/metahuman-tailoring");
const winter = join(source, "child-winter");
const output = resolve(process.argv[3]);
const selected = process.argv.slice(4);
const read = name => JSON.parse(readFileSync(join(source, name)));
const caps = read("fitted-hats/gear.json").blocks;
const scarves = read("fitted-weather/gear.json").neckwear;
const profiles = {
  "6-8": { waist: 0.755, knee: 0.36, neck: 0.81 },
  "9-12": { waist: 0.86, knee: 0.425, neck: 0.89 },
  "13-15": { waist: 1.00, knee: 0.48, neck: 0.96 },
};

function pattern(row, profile) {
  const { waist, knee, neck } = profile;
  const wrap = row.style === "hearth";
  const robe = wrap || row.style === "woolcoat";
  const skirt = row.gender === "female" ? {
    garment: robe ? "robe" : "skirt", startY: waist - 0.165 * neck,
    centreZ: 0.01, flareLength: 0.49 * neck, flareX: 0.15, flareZ: 0.24,
    hipBlend: 0.21 * neck, kneeY: knee, kneeBlend: 0.22 * neck, crossWidth: 0.11 * neck, follow: 0.94,
  } : undefined;
  const dyeParts = {
    outer: [wrap ? "poncho" : "coat"], shirt: [robe ? "boots" : "shirt"],
    legs: [skirt ? skirt.garment : "trousers"],
  };
  const outerFit = wrap ? undefined : { waist, room: 0.032 * neck, knee: skirt ? 0.017 : 0 };
  return { file: row.key + ".glb", cut: row.key, dyeParts, skirt, outerFit };
}

// Boot soles can move the separately grounded pelvis a few millimetres.
// Keep the resident's established walk on every layer to avoid opening a
// seam at the neck. The Studio bake uses one key schedule per age rig.
function matchWalk(cut, head) {
  function pelvis(model) {
    const walk = model.j.animations.find(a => a.name === "Walk");
    const channel = walk.channels.find(c =>
      c.target.path === "translation" && model.j.nodes[c.target.node].name === "pelvis");
    const { input, output } = walk.samplers[channel.sampler];
    return { times: model.get(input), positions: model.get(output) };
  }
  const source = pelvis(open(head));
  const coat = open(cut);
  const target = pelvis(coat);
  if (source.times.length !== target.times.length || !source.times.every((t, i) => t === target.times[i])) {
    console.warn("Winter walk timing differs from the head. Check this outfit in motion:", cut);
    return;
  }
  target.positions.set(source.positions);
  coat.save(cut);
}

const scratch = mkdtempSync(join(tmpdir(), "winter-fit-"));
try {
  for (const row of read("child-winter/study.json")) {
    const { id, key, band, hat, scarf, styles } = row;
    if (selected.length && !selected.includes(id)) continue;
    const profile = profiles[band];
    const fit = pattern(row, profile);
    const run = (script, ...args) => execFileSync(process.execPath, [join(tools, script), studio, ...args], { stdio: "inherit" });
    copyFileSync(join(winter, fit.file), join(scratch, fit.file));
    writeFileSync(join(scratch, "frame.json"), JSON.stringify({ collar: fit.file, fits: [fit] }));
    run("fitted.mjs", scratch, output);
    matchWalk(join(output, fit.file), resolve(tools, "../../../content/game/people/fitted", id + "-town.glb"));
    const gear = {
      winterHat: {
        id, file: fit.file, cap: hat, styles,
        spec: { ...caps[hat], cloth: row.cap, band: row.type === "watch" ? row.cap : "#4e3430" },
      },
      faces: { [id]: { scale: profile.neck } },
      neckwear: { [scarf]: { ...scarves[scarf], faces: [id] } },
      carry: {},
    };
    const config = join(scratch, "gear.json");
    writeFileSync(config, JSON.stringify(gear));
    run("gear/build.mjs", config, output, join(output, "gear"));
    console.log("Ready", key);
  }
} finally {
  rmSync(scratch, { recursive: true, force: true });
}
