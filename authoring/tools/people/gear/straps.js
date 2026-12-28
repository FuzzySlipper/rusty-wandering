import { BufferGeometry, BufferAttribute, Vector3, CatmullRomCurve3, CapsuleGeometry } from "three";
import { encodePng } from "@studio/skin/png";
import { geometry, size, bind, joint } from "./part.js";

const point = (x, y, z) => new Vector3(x, y, z);
const clamp = (t) => Math.min(1, Math.max(0, t));
function surface(name, color, metallicFactor = 0) {
  return {
    name,
    doubleSided: true,
    pbrMetallicRoughness: {
      baseColorFactor: [...color, 1],
      roughnessFactor: metallicFactor ? 0.54 : 0.91,
      metallicFactor,
    },
  };
}
const edge = surface("Bound edges", [0.042, 0.016, 0.008]);
const brass = surface("Brass slider", [0.59, 0.34, 0.117], 0.5);

// Paint along the cut edge. Short dry flecks follow the grain, a double
// row of running stitches stays inset even on the narrower satchel strap.
function leatherGrain() {
  const width = 32,
    height = 384,
    data = new Uint8Array(width * height * 4);
  let state = 1699;
  for (let v = 0; v < height; v++)
    for (let u = 0; u < width; u++) {
      state = (1664525 * state + 1013904223) >>> 0;
      const d = Math.min(u, width - 1 - u);
      const tone =
        195 + 16 * Math.sin(0.13 * v + 0.41 * u) + 17 * Math.sin(0.09 * v - 0.35 * u) + 31 * (state / 4294967296);
      const stitch = d === 3 && v % 8 < 5;
      const colour = stitch ? [255, 235, 175] : [tone * 0.96, tone * 0.88, tone * 0.8];
      data.set([...colour.map((c) => Math.min(255, c)), 255], (v * width + u) * 4);
    }
  return { bytes: encodePng({ width, height, channels: 4, data }), mimeType: "image/png" };
}
const grain = leatherGrain();

// Include the lapel and trim in the envelope. Exclude the sleeves so the strap
// cannot follow an arm instead of lying on the chest as the arm swings.
function surfaceOf(rig, layer) {
  const g = geometry(rig, rig.doc.meshes[0].primitives[layer]);
  const { position, bones, weights } = g.attributes;
  const names = rig.doc.skins[0].joints.map((n) => rig.doc.nodes[n].name);
  const coat = [];
  for (const v of new Set(g.index.array)) {
    const driver = names[bones.getX(v)];
    if (/arm|hand|finger|wrist|thumb/.test(driver)) continue;
    const p = new Vector3().fromBufferAttribute(position, v);
    const skin = [];
    for (let k = 0; k < 4; k++)
      if (weights.array[4 * v + k] > 0) skin.push([bones.array[4 * v + k], weights.array[4 * v + k]]);
    coat.push({ p, skin });
  }
  return coat;
}

function blend(skin) {
  const top = [...skin].sort((a, b) => b[1] - a[1]).slice(0, 4);
  const total = top.reduce((n, [, w]) => n + w, 0);
  return top.map(([bone, w]) => [bone, w / total]);
}

function line(coat, guides, driver, width) {
  const curve = new CatmullRomCurve3(guides.map((a) => point(a[0], a[1], a[2])));
  const normals = new CatmullRomCurve3(guides.map((a) => point(a[3], a[4], a[5])));
  const length = curve.getLength(),
    count = Math.ceil(length / 0.012);
  const samples = [];
  for (let i = 0; i <= count; i++) {
    const t = curve.getUtoTmapping(i / count);
    const p = curve.getPoint(t),
      n = normals.getPoint(t).normalize();
    n.x += Math.sign(p.x) * 0.31 * n.y ** 2;
    n.normalize();
    const side = curve.getTangent(t).cross(n).normalize();
    const end = clamp(Math.min(i, count - i) / 6);
    let support = -0.015;
    const weights = new Map();
    for (const { p: q, skin } of coat) {
      const diff = q.clone().sub(p);
      const dist = diff.lengthSq();
      if (dist > 0.016) continue;
      const z = diff.dot(n);
      if (z > 0.079) continue;
      const along = diff.dot(side);
      const penalty = dist - z * z - along * along + Math.max(0, Math.abs(along) - width / 2) ** 2;
      support = Math.max(support, z - 21 * penalty);
      if (dist < 0.008) {
        for (const [bone, k] of skin) weights.set(bone, (weights.get(bone) ?? 0) + k * (0.008 - dist) ** 3);
      }
    }
    const raw = blend(weights);
    const mix = raw.length ? end : 0;
    const influences = new Map(raw.map(([bone, k]) => [bone, k * mix]));
    influences.set(driver, (influences.get(driver) ?? 0) + 1 - mix);
    samples.push({
      p,
      n,
      side,
      offset: end * (support + 0.012 - 0.004 * Math.max(0, n.y) ** 2),
      skin: blend(influences),
    });
  }
  for (let i = 1; i < count; i++) {
    const row = samples[i];
    row.p.addScaledVector(row.n, 0.24 * samples[i - 1].offset + 0.52 * row.offset + 0.24 * samples[i + 1].offset);
  }
  return samples;
}

// A shallow solid band, with rolled edges and a brass slide on the front.
// Adjacent sections use the same cross-section for an unbroken seam.
function ribbon(path, width, leather, where) {
  const items = [];
  function strip(material, from, to, x1, x2, z1, z2) {
    const vertices = [],
      tris = [],
      uv = [];
    for (let i = from; i <= to; i++) {
      const { p, n, side } = path[i];
      for (const [x, z] of [
        [x1, z1],
        [x1, z2],
        [x2, z2],
        [x2, z1],
      ]) {
        vertices.push(...p.clone().addScaledVector(side, x).addScaledVector(n, z).toArray());
        uv.push(x === x1 ? 0 : 1, (2 * (i - from)) / (to - from));
      }
      if (i === from) continue;
      for (let k = 0; k < 4; k++) {
        const a = (i - from - 1) * 4 + k,
          b = (i - from - 1) * 4 + ((k + 1) % 4);
        tris.push(a, b, a + 4, b, b + 4, a + 4);
      }
    }
    const g = new BufferGeometry();
    g.setAttribute("position", new BufferAttribute(new Float32Array(vertices), 3));
    g.setAttribute("uv", new BufferAttribute(new Float32Array(uv), 2));
    g.setIndex(tris);
    g.computeVertexNormals();
    bind(g, (i) => path[from + (i >> 2)].skin);
    if (material === leather) material.pbrMetallicRoughness.baseColorTexture = { index: 0 };
    items.push({ shape: g, material, picture: material === leather ? grain : null });
  }
  const end = path.length - 1,
    d = width * 0.5;
  strip(leather, 0, end, -d, d, -0.003, 0.0028);
  for (const s of [-d, d]) strip(edge, 0, end, s - 0.00135, s + 0.00135, -0.0027, 0.0034);
  if (where) {
    const i = Math.round(where * end);
    for (const s of [-d - 0.002, d + 0.002]) strip(brass, i - 2, i + 2, s - 0.002, s + 0.002, 0, 0.0075);
    for (const k of [i - 2, i + 1]) strip(brass, k, k + 1, -d - 0.004, d + 0.004, 0.003, 0.008);
    strip(leather, i - 1, i + 1, -d + 0.001, d - 0.001, 0.003, 0.005);
  }
  return items;
}

function satchel(rig, spec, take, coat) {
  const hip = spec.swing ? rig.doc.skins[0].joints.length : joint(rig, "spine_01"),
    [x, y, z] = spec.centre,
    [w, h] = spec.size;
  const theta = (spec.turn * Math.PI) / 180;
  const bag = take("surveyor-satchel", spec.tint);
  size(bag.shape, spec.size);
  bag.shape.rotateY(theta).translate(x, y, z);
  bind(bag.shape, hip);
  function ring(side) {
    const q = point(side * w * 0.36, h * 0.394, -0.019).applyAxisAngle(point(0, 1, 0), theta);
    return [x + q.x, y + q.y, z + q.z, 0.52, 0, -0.85];
  }
  const f = spec.small;
  const front = f ? 0.158 : 0.147;
  const guides = [
    ring(-1),
    [f ? 0.192 : 0.192, y + h * 0.54, z + 0.076, 0.99, 0, -0.15],
    [f ? 0.221 : 0.225, f ? 1.031 : 1.085, -0.027, 1, 0, 0],
    [f ? 0.203 : 0.184, f ? 1.07 : 1.147, 0.087, 0.76, 0, 0.65],
    [0.105, f ? 1.107 : 1.178, front, 0.22, 0, 1],
    [0, f ? 1.187 : 1.267, front + 0.012, 0, 0, 1],
    [-0.092, f ? 1.267 : 1.366, f ? 0.114 : 0.115, -0.13, 0.3, 0.94],
    [-0.132, f ? 1.323 : 1.456, 0.057, 0, 0.59, 0.81],
    [-0.14, f ? 1.35 : 1.477, -0.011, 0, 1, 0],
    [-0.134, f ? 1.32 : 1.46, -0.075, 0, 0.58, -0.82],
    [-0.095, f ? 1.24 : 1.38, f ? -0.103 : -0.139, 0, 0.1, -1],
    [0, f ? 1.105 : 1.2, f ? -0.122 : -0.163, 0, 0, -1],
    ring(1),
  ];
  const leather = surface("Bridle leather", spec.leather);
  return [bag, ...ribbon(line(coat, guides, hip, spec.width), spec.width, leather, 0.435)];
}

function pack(rig, spec, take, coat) {
  const bag = take("canvas-rucksack"),
    bone = joint(rig, "spine_03");
  const { position } = bag.shape.attributes;
  // Remove the original empty shoulder loops. Leave their two sewn roots.
  const ids = bag.shape.index.array,
    keep = [];
  for (let i = 0; i < ids.length; i += 3) {
    const tri = ids.slice(i, i + 3);
    if (tri.every((k) => position.getZ(k) > -0.062)) keep.push(...tri);
  }
  bag.shape.setIndex(keep);
  size(bag.shape, [0.312, 0.424, 0.362]);
  // A travel cloak covers a compact roll lower on the back. Keep the
  // straps on the inner garment and both pairs of ends on the pack.
  const scale = spec.scale ?? 1;
  const [y, z] = spec.centre ?? [1.283, -0.199];
  bag.shape.scale(scale, scale, scale).rotateY(Math.PI).translate(0, y, z);
  bind(bag.shape, bone);
  // Back the openings under the removed loops with a dark canvas lining.
  const lining = new CapsuleGeometry(1, 1.4, 5, 18);
  size(lining, [0.26, 0.323, 0.166]);
  lining.scale(scale, scale, scale).translate(0, y - 0.048 * scale, z - 0.068 * scale);
  bind(lining, bone);
  const items = [bag, { shape: lining, material: surface("Canvas lining", [0.083, 0.052, 0.019]) }],
    leather = surface("Waxed leather", spec.leather);
  for (const side of [1, -1]) {
    const guide = [
      [0.108, 1.393, -0.232, 0, 0, -1],
      [0.134, 1.443, -0.106, 0, 0.66, -0.74],
      [0.14, 1.474, -0.019, 0, 1, 0],
      [0.148, 1.447, 0.063, 0, 0.52, 0.86],
      [0.154, 1.334, 0.115, 0.22, 0, 0.97],
      [0.171, 1.204, 0.112, 0.48, 0, 0.88],
      [0.188, 1.143, 0.076, 0.8, 0, 0.6],
      [0.224, 1.112, -0.039, 1, 0, 0],
      [0.182, 1.128, -0.161, 0.63, 0, -0.78],
      [0.122, 1.135, -0.243, 0, 0, -1],
    ];
    for (const q of [guide[0], guide.at(-1)]) {
      q[0] *= scale;
      q[1] = y + (q[1] - 1.283) * scale;
      q[2] = z + (q[2] + 0.199) * scale;
    }
    for (let q of guide) {
      q[0] *= side;
      q[3] *= side;
    }
    items.push(...ribbon(line(coat, guide, bone, spec.width), spec.width, leather, 0.47));
  }
  return items;
}

export function harness(rig, spec, take) {
  const coat = surfaceOf(rig, spec.covered ? 2 : 1);
  return spec.pack ? pack(rig, spec, take, coat) : satchel(rig, spec, take, coat);
}
