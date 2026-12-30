// Keep the scalp, form and colour variation of each Studio cut. The dry
// brush changes the strokes in the lock maps, leaving the cutout mask alone.
import { readFileSync as read, writeFileSync as write, mkdirSync } from "node:fs";
import { join } from "node:path";
import { BufferAttribute } from "three";
import { decodePng, encodePng } from "@studio/skin/png";
import { open, geometry, save } from "./part.js";
import { beardSurface } from "./beard-surface.js";
import { whiskers } from "./whiskers.js";
import { paintShadow } from "./stubble.js";

const png = (bytes) => ({ mimeType: "image/png", bytes });

export function hair(source, brush, wrap) {
  const { doc } = source;
  const pieces = [];
  for (const node of doc.nodes) {
    if (node.mesh == null || !/^hair\.(main|scalp|tie)/.test(node.name)) continue;
    const primitive = doc.meshes[node.mesh].primitives[0];
    const shape = geometry(source, primitive);
    // Bring the tails and their ties over a deep shoulder wrap. The roots
    // stay on the head, with a continuous change of clearance at the nape.
    if (wrap) {
      const pos = shape.attributes.position;
      for (let i = 0; i < pos.count; i++) {
        const t = Math.max(0, Math.min(1, (wrap.top - pos.getY(i)) / wrap.blend));
        const a = t * t * (3 - 2 * t);
        pos.setZ(i, pos.getZ(i) + wrap.forward * a);
        pos.setY(i, pos.getY(i) + wrap.lift * a);
      }
    }
    const c = primitive.attributes.COLOR_0;
    if (c != null) {
      const values = source.read(c);
      shape.setAttribute(
        "color",
        new BufferAttribute(values, values.length / shape.attributes.position.count)
      );
    }
    const material = structuredClone(doc.materials[primitive.material]);
    const pbr = material.pbrMetallicRoughness;
    const item = { name: node.name, shape, material };
    const image = (texture) => source.chunk(doc.images[doc.textures[texture.index].source].bufferView);
    if (pbr.baseColorTexture) {
      const base = image(pbr.baseColorTexture);
      item.picture = png(base);
      if (brush) {
        const mask = decodePng(base);
        const { width, height, data } = decodePng(read(join(brush, "dry.png")));
        // The scalp mask can be smaller than the lock brush. Map it by
        // UV so the lower rows don't become transparent on the new cap.
        for (let y = 0; y < height; y++)
          for (let x = 0; x < width; x++) {
            const i = Math.floor(y * mask.height / height) * mask.width + Math.floor(x * mask.width / width);
            data[4 * (y * width + x) + 3] = mask.channels === 4 ? mask.data[4 * i + 3] : 255;
          }
        item.picture = png(encodePng({ width, height, data, channels: 4 }));
      }
      pbr.roughnessFactor = node.name === "hair.scalp" ? 0.95 : 0.68;
    }
    if (material.normalTexture) {
      item.normalMap = png(brush ? read(join(brush, "comb.png")) : image(material.normalTexture));
      material.normalTexture.scale = 0.3;
    }
    pieces.push(item);
  }
  return pieces;
}

export function exportGrooming(plan, folder, destination, filter, heads, facialOnly, headFile) {
  mkdirSync(destination, { recursive: true });
  for (const { id, styles, facial } of plan) {
    if (filter.length && !filter.includes(id)) continue;
    for (const [name, { file, brush, wrap }] of Object.entries(facialOnly ? {} : styles)) {
      const source = open(join(folder, file));
      save(
        join(destination, id + "-" + name + ".glb"),
        source,
        hair(source, brush && join(folder, brush), wrap)
      );
    }
    if (!facial) continue;
    const rig = open(join(folder, facial.file));
    const strokes = read(join(folder, facial.brush, "dry.png"));
    const surface = beardSurface(rig);
    const head = heads.get(id);
    for (const style of head?.beards ?? facial.styles) {
      if (style === "none") continue;
      if (style === "shadow") {
        for (const tier of ["town", "portrait"]) {
          const fitted = open(headFile(head[tier] ?? id + "-" + tier + ".glb"));
          write(join(destination, id + "-shadow-" + tier + ".png"), paintShadow(rig, fitted, facial));
        }
        continue;
      }
      const item = whiskers(rig, facial, style, strokes, surface);
      save(join(destination, id + "-" + style + ".glb"), rig, [item]);
    }
  }
}
