import { exportUniforms } from "./uniforms.js";
import { readFileSync, mkdirSync, existsSync } from "node:fs";
import { dirname, join } from "node:path";
import { Vector3, MathUtils } from "three";
import { open, asset, bind, joint, size, save } from "./part.js";
import { harness } from "./straps.js";
import { capelet } from "./capelet.js";
import { exportGrooming } from "./groom.js";
import { exportHats } from "./hats.js";
import { winterHat } from "./children.js";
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
    // The short fur toque uses the rolled crown of the trapper cap. Trim
    // the hanging tail before sizing, so it doesn't lower the brow line.
    if (spec.trimBelow != null) {
      const indices = g.index.array,
        keep = [];
      for (let i = 0; i < indices.length; i += 3) {
        const tri = indices.subarray(i, i + 3);
        if (tri.every((v) => g.attributes.position.getY(v) >= spec.trimBelow)) keep.push(...tri);
      }
      g.setIndex(keep);
      for (let i = 0; i < g.attributes.position.count; i++) {
        if (g.attributes.position.getY(i) < spec.trimBelow) g.attributes.position.setY(i, spec.trimBelow);
      }
    }
    size(g, [width * scale, height * scale, depth * scale]);
    const [pitch, yaw, roll] = spec.rotation.map(MathUtils.degToRad);
    g.rotateX(pitch).rotateY(yaw).rotateZ(roll);
    g.translate(x + spec.x, eyes + spec.rise * scale, z + spec.z * scale);
  }
  bind(g, joint(rig, "head"));
}

// Pin the upper fold to the neck. Let the knot and hanging ends rest
// on the chest, so speech and gaze never swing a scarf through the coat.
function neckwear(rig, item, face, spec) {
  const g = item.shape;
  const [x, eyes, z] = rig.doc.nodes[0].extras.eyeAnchorRest;
  const [pitch, yaw, roll] = spec.rotation.map(MathUtils.degToRad);
  g.rotateX(pitch).rotateY(yaw).rotateZ(roll);
  const dimensions = spec.size.map((n) => n * face.scale);
  size(g, dimensions);
  const [width, height] = dimensions;
  const top = eyes - spec.belowEyes * face.scale;
  const origin = z + spec.z * face.scale;
  g.translate(x, top - height / 2, origin);
  const pos = g.attributes.position;
  const neck = joint(rig, "neck_01"),
    chest = joint(rig, "spine_04");
  bind(g, (i) => {
    const lower = MathUtils.smoothstep(top - pos.getY(i), 0, height * 0.62);
    const sides = MathUtils.smoothstep(Math.abs(pos.getX(i) - x), width * 0.26, width * 0.48);
    const weight = (1 - lower) * (1 - sides) * 0.76;
    pos.setZ(i, pos.getZ(i) + (spec.fall ?? 0) * lower * face.scale);
    return [
      [neck, weight],
      [chest, 1 - weight],
    ];
  });
}

export async function fit(people, source, outfits, dest, filter) {
  const plan = json(source),
    folder = join(people, "parahuman/overlay/wardrobe");
  if (plan.service) return exportUniforms(plan.service, join(people, "fitted"), outfits, dest, filter);
  if (plan.blocks) return exportHats(plan, dirname(source), join(people, "fitted"), outfits, dest, filter);
  const paths = new Map(json(join(folder, "index.json")).pieces.map((p) => [p.id, join(folder, p.file)]));
  const take = (id, tint) => asset(paths.get(id), tint);
  mkdirSync(dest, { recursive: true });
  if (plan.winterHat) await winterHat(dirname(source), join(people, "fitted"), outfits, dest, plan.winterHat);
  if (plan.grooming) {
    // The game catalog owns the cuts offered on each resident, including
    // the private outfits. Keep older Studio recipes useful as source art.
    const { frames } = json(join(people, "fitted/wardrobe.json"));
    const heads = new Map(frames.flatMap(f => [...f.faces, ...f.notables]).map(f => [f.id, f]));
    const facialOnly = filter.includes("--beards");
    const ids = filter.filter(name => name !== "--beards");
    const headFile = (file) => join(existsSync(join(outfits, file)) ? outfits : join(people, "fitted"), file);
    exportGrooming(plan.grooming, dirname(source), join(outfits, "groom"), ids, heads, facialOnly, headFile);
    if (facialOnly) return;
  }
  for (const [id, spec] of Object.entries({ ...plan.headwear, ...plan.neckwear })) {
    if (filter.length && !filter.includes(id)) continue;
    for (const who of spec.faces) {
      const head = who + "-portrait.glb";
      const rig = open(join(existsSync(join(outfits, head)) ? outfits : join(people, "fitted"), head));
      const item = take(spec.source ?? id, spec.tint);
      const place = plan.neckwear?.[id] ? neckwear : headwear;
      place(rig, item, plan.faces[who], spec);
      const pieces = [item];
      if (spec.capelet) pieces.push(capelet(rig, spec.capelet));
      save(join(dest, who + "-" + id + ".glb"), rig, pieces);
    }
  }
  for (const [id, spec] of Object.entries(plan.carry)) {
    if (filter.length && !filter.includes(id)) continue;
    const rig = open(join(outfits, spec.cut + ".glb"));
    save(join(dest, id + ".glb"), rig, harness(rig, spec, take), spec.swing);
  }
}
