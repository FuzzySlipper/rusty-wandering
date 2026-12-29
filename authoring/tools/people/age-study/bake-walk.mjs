// Bake a Motion Builder walk against the dressed rig. Keep the other clips,
// skin and expression channels in the original game export.
import { execFileSync } from "node:child_process";
import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import { open } from "../fit-glb.mjs";

const [studio, spec, folder, ...ids] = process.argv.slice(2);
const scratch = mkdtempSync(join(tmpdir(), "age-motion-"));
try {
  for (const id of ids) {
    const source = resolve(folder, id + ".glb");
    const pack = join(scratch, id + ".glb");
    execFileSync(resolve(studio, "bin/studio"), [
      "motion", "bake", resolve(spec), "--rig", "mpfb-123", "--reference-rig", source,
      "--skeleton-only", "--out", pack, "--no-diagnostics", "--json",
    ], { cwd: studio, stdio: "inherit" });
    const model = open(source);
    const clips = open(pack);
    const doc = model.j;
    const walk = clips.j.animations.find((a) => a.name === "Walk");
    const index = doc.animations.findIndex((a) => a.name === "Walk");
    // A different clip name would leave the earlier walk in the comparison.
    if (!walk || index < 0) throw Error("Expected Walk on the motion and dressed model for " + id);

    const nodes = new Map(doc.nodes.map((n, i) => [n.name, i]));
    for (const { target } of walk.channels) {
      const name = clips.j.nodes[target.node].name;
      // A skeleton-only pack omits meshes. Reusing its node numbers would
      // put transforms on different joints in the dressed file.
      if (!nodes.has(name)) throw Error(id + " is missing the animated joint " + name);
      target.node = nodes.get(name);
    }
    const added = new Map();
    function append(key) {
      if (!added.has(key)) {
        const accessor = clips.j.accessors[key];
        const bufferView = model.add(clips.get(key));
        added.set(key, doc.accessors.push({ ...accessor, byteOffset: 0, bufferView }) - 1);
      }
      return added.get(key);
    }
    for (const sampler of walk.samplers) {
      sampler.input = append(sampler.input);
      sampler.output = append(sampler.output);
    }
    doc.animations[index] = walk;
    model.save(resolve(folder, "new-" + id + ".glb"));
  }
} finally {
  rmSync(scratch, { recursive: true });
}
