// A child's two haircuts share one scalp and band. Press only the cap
// versions, preserving the everyday locks and their dry-brushed maps.
import { join } from "node:path";
import { mkdirSync } from "node:fs";
import { pressUnder } from "@studio/kernel/skull";
import { open as mesh } from "../fit-glb.mjs";
import { open, save } from "./part.js";
import { measure, hat } from "./hats.js";
import { capSeat } from "./millinery.js";

export async function winterHat(folder, fitted, output, gear, plan) {
  const { id, file, cap, spec, styles } = plan;
  const skull = measure(open(join(folder, file)));
  const rig = open(join(fitted, id + "-portrait.glb"));
  save(join(gear, id + "-" + cap + ".glb"), rig, await hat(rig, skull, spec));
  const seat = capSeat(skull);
  mkdirSync(join(output, "groom"), { recursive: true });
  for (const style of styles) {
    const name = join("groom", id + "-" + style);
    const hair = mesh(join(fitted, name + ".glb"));
    const long = /braid|loose/.test(style);
    for (const part of hair.j.meshes[0].primitives) {
      const positions = hair.get(part.attributes.POSITION);
      pressUnder(skull, seat, positions, long ? 0.034 : 0.05, long ? 0.012 : 0.016);
      const bounds = hair.j.accessors[part.attributes.POSITION];
      for (let axis = 0; axis < 3; axis++) {
        const coords = positions.filter((_, i) => i % 3 === axis);
        bounds.min[axis] = Math.min(...coords);
        bounds.max[axis] = Math.max(...coords);
      }
    }
    hair.save(join(output, name + "-hat.glb"));
  }
}
