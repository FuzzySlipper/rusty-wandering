import { readFileSync, mkdirSync } from "node:fs";
import { join } from "node:path";
import { Vector3, MathUtils } from "three";
import { open, asset, bind, joint, size, save } from "./part.js";
import { harness } from "./straps.js";
const json = (path) => JSON.parse(readFileSync(path));
function headwear(rig, item, face, spec) {
  const g = item.shape,
    [x, eyes, z] = rig.doc.nodes[0].extras.eyeAnchorRest;
  if (spec.bridge != null) {
    const factor = face.width * spec.width;
    g.center();
    g.computeBoundingBox();
    const b = g.boundingBox,
      size = b.getSize(new Vector3());
    const rim = [];
    const pos = g.attributes.position;
    for (let i = 0; i < pos.count; i++) if (pos.getZ(i) > b.max.z - size.z * 0.25) rim.push(pos.getY(i));
    const mid = (Math.max(...rim) + Math.min(...rim)) * 0.5;
    g.translate(0, -mid, -b.max.z);
    g.scale(factor / size.x, factor / size.x, spec.depth / size.z);
    g.translate(x, eyes + spec.bridge, z + face.nose);
  } else {
    const [width, height, depth] = spec.size,
      scale = face.scale;
    size(g, [width * scale, height * scale, depth * scale]);
    const [pitch, yaw, roll] = spec.rotation.map(MathUtils.degToRad);
    g.rotateX(pitch).rotateY(yaw).rotateZ(roll);
    g.translate(x + spec.x, eyes + spec.rise * scale, z + spec.z * scale);
  }
  bind(g, joint(rig, "head"));
}

export function fit(people, source, outfits, dest, filter) {
  const plan = json(source),
    folder = join(people, "parahuman/overlay/wardrobe");
  const paths = new Map(json(join(folder, "index.json")).pieces.map((p) => [p.id, join(folder, p.file)]));
  const take = (id, tint) => asset(paths.get(id), tint);
  mkdirSync(dest, { recursive: true });
  for (const [id, spec] of Object.entries(plan.headwear)) {
    if (filter.length && !filter.includes(id)) continue;
    for (const who of spec.faces) {
      const rig = open(join(people, "fitted", who + "-portrait.glb"));
      const item = take(id, spec.tint);
      headwear(rig, item, plan.faces[who], spec);
      save(join(dest, who + "-" + id + ".glb"), rig, [item]);
    }
  }
  for (const [id, spec] of Object.entries(plan.carry)) {
    if (filter.length && !filter.includes(id)) continue;
    const rig = open(join(outfits, spec.cut + ".glb"));
    save(join(dest, id + ".glb"), rig, harness(rig, spec, take), spec.swing);
  }
}
