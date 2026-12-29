// The light copy combines the two globes and a few static details on one
// atlas. Give the globes one material slot so the face and its speech deltas
// can be shared by residents with different eyes.
import { open, index } from "./fit-glb.mjs";
import { readFileSync, writeFileSync, mkdirSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

export function fitEyes(input, defaultPaint) {
  const file = open(input),
    { j } = file;
  const mesh = file.mesh("Character"),
    p = mesh.POSITION,
    uv = mesh.TEXCOORD_0;
  const line = mesh.node.extras.eyeAnchorRest[1];
  const eyes = [],
    rest = [],
    sides = [new Set(), new Set()];
  // Evaluate vertices in the bind pose. The rigid brow strips on some
  // presets use a single atlas swatch. They stay with the old material.
  for (let k = 0; k < mesh.tris.length; k += 3) {
    const tri = mesh.tris.subarray(k, k + 3);
    const globe =
      tri.every((i) => Math.abs(p[i * 3 + 1] - line) < 0.018) &&
      tri.some((i) => uv[2 * i] !== uv[2 * tri[0]] || uv[2 * i + 1] !== uv[2 * tri[0] + 1]);
    if (!globe) {
      rest.push(...tri);
      continue;
    }
    eyes.push(...tri);
    for (const i of tri) sides[Number(p[i * 3] > 0)].add(i);
  }
  // A missing eye here would leave one iris painted in the skin atlas.
  if (sides.some((side) => !side.size)) throw Error("Cannot isolate both fitted eyes");
  for (const side of sides) {
    const span = (axis) => {
      const values = Array.from(side, (i) => p[3 * i + axis]);
      return [Math.min(...values), Math.max(...values)];
    };
    const [left, right] = span(0),
      [bottom, top] = span(1);
    const width = right - left,
      height = top - bottom;
    for (const i of side) {
      uv[2 * i] = (p[3 * i] - left) / width;
      uv[2 * i + 1] = (top - p[3 * i + 1]) / height;
    }
  }
  const image = j.images.push({ mimeType: "image/png", bufferView: file.add(defaultPaint) }) - 1;
  const texture = j.textures.push({ source: image }) - 1;
  const material =
    j.materials.push({
      name: "eyes",
      doubleSided: true,
      pbrMetallicRoughness: {
        metallicFactor: 0,
        roughnessFactor: 0.69,
        baseColorTexture: { index: texture },
      },
    }) - 1;
  const eyePart = { ...mesh.p, material, indices: index(file, mesh, eyes) };
  const primitives = j.meshes[mesh.node.mesh].primitives;
  if (rest.length) {
    mesh.p.indices = index(file, mesh, rest);
    primitives.push(eyePart);
  } else primitives[0] = eyePart;
  return file.save();
}

// A matched pair uses the same small frontal projection. A dark outer
// ring, warm inner flecks and a single glint survive the portrait scale.
function paint(hex, encodePng) {
  const size = 80,
    data = new Uint8Array(size * size * 4);
  const pigment = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
  for (let y = 0; y < size; y++)
    for (let x = 0; x < size; x++) {
      const u = (x + 0.5) / size - 0.5,
        v = (y + 0.5) / size - 0.512;
      const r = Math.hypot(u, v),
        a = Math.atan2(v, u);
      const fleck = Math.sin(Math.floor(a * 7) * 97 + Math.floor(r * 25) * 2);
      let rgb = [203, 193, 176].map((c) => c * (0.91 + 0.18 * v - 0.31 * r));
      if (r < 0.222) {
        const d = r > 0.188 ? 0.44 : 0.9 + 0.13 * fleck + 0.85 * v;
        rgb = pigment.map((c, i) => c * d + (r < 0.133 ? [10, 3, -6][i] : 0));
      }
      if (r < 0.103) rgb = [26, 21, 22];
      if (Math.hypot(u + 0.058, v + 0.067) < 0.028) rgb = [241, 230, 207];
      data.set([...rgb.map(Math.round), 255], 4 * (y * size + x));
    }
  return encodePng({ width: size, height: size, channels: 4, data });
}

export function eyePaint(out, encodePng) {
  const { eyeColours } = JSON.parse(
    readFileSync(fileURLToPath(new URL("../../../content/game/people/looks.json", import.meta.url)))
  );
  mkdirSync(join(out, "eyes"), { recursive: true });
  for (const hex of Object.values(eyeColours))
    writeFileSync(join(out, "eyes", hex.slice(1) + ".png"), paint(hex, encodePng));
  return paint(eyeColours.hazel, encodePng);
}
