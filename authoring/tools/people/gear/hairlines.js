// Let Studio lay whole locks on the measured head. Recession moves the
// temple roots. Loss at the crown removes locks and fades the scalp below.
import { buildScalpHair } from "@studio/kernel/scalp-hair";
import { behindRim, rimOf } from "@studio/paint/hairline";
import { ease, unit, add, dot, cross, sub } from "@studio/kernel/skull";
import { BufferAttribute, BufferGeometry } from "three";
import { bind, joint } from "./part.js";
import { pinHair } from "./pinned-hair.js";
import { curl, hairTargets } from "./loose-hair.js";

// Coordinates are measured in skull radii, with the nape at negative z.
// A positive margin means the root lies inside the remaining hair.
function margin(skull, cut, positions, i) {
  const { centre, half, eyeY, high } = skull;
  const x = (positions[i * 3] - centre[0]) / half[0];
  const y = (positions[i * 3 + 1] - eyeY) / high;
  const z = (positions[i * 3 + 2] - centre[2]) / half[2];
  const grain = 0.022 * Math.sin(26 * x + 5 * z) + 0.012 * Math.cos(43 * z - 17 * x);
  if (cut.fringe) {
    const rim = 0.64 + cut.shift - 0.24 * z - 0.35 * Math.max(z, 0) + 0.04 * Math.sin(x * 6);
    return rim - y + grain;
  }
  if (cut.crown) {
    return (
      Math.hypot(x * 0.88 + cut.shift, z + 0.26 + 0.06 * Math.sin(6 * x)) - cut.crown + grain + cut.shift
    );
  }
  return 1;
}

function thin(mesh, skull, cut) {
  const { positions, colors, indices } = mesh;
  const distance = (i) => margin(skull, cut, positions, i);
  if (mesh.name === "hair.scalp") {
    for (let i = 0; i < colors.length / 4; i++) colors[4 * i + 3] *= ease(0, 0.21, distance(i));
    return indices.filter((_, i) => {
      const j = i - (i % 3);
      return Math.max(...[j, j + 1, j + 2].map((k) => colors[4 * indices[k] + 3])) > 0;
    });
  }
  // Studio emits each lock as a connected strip, beginning at its root.
  // Keep the ends of surviving locks, including those combed across bare skin.
  const keep = [];
  for (let i = 0; i < indices.length; ) {
    const root = indices[i],
      first = i;
    let last = root;
    do {
      last = Math.max(last, indices[i], indices[i + 1], indices[i + 2]);
      i += 3;
    } while (i < indices.length && indices[i] <= last);
    const d = distance(root);
    if (d < (cut.crown ? -0.14 : -0.035)) continue;
    // Slim each ring around its centre near the rim. All the points in a
    // ring share their distance along the lock (the brush V coordinate).
    const fullness = 0.26 + 0.74 * ease(-0.12, 0.12, d);
    if (fullness < 1)
      for (let start = root; start <= last; ) {
        let end = start + 1;
        while (end <= last && mesh.uvs[end * 2 + 1] === mesh.uvs[start * 2 + 1]) end++;
        for (let k = 0; k < 3; k++) {
          let mean = 0;
          for (let j = start; j < end; j++) mean += positions[j * 3 + k] / (end - start);
          for (let j = start; j < end; j++)
            positions[j * 3 + k] = mean + (positions[j * 3 + k] - mean) * fullness;
        }
        start = end;
      }
    keep.push(...indices.subarray(first, i));
  }
  return keep;
}

// Break up the edge where the broad locks start, especially around an
// exposed crown. Comb small dry-brush strokes along the head into the cut.
function feather(skull, cut, cap, locks, seed) {
  const inside = behindRim(rimOf(cap.positions, cap.indices));
  const pos = [...locks.positions],
    normal = [...locks.normals],
    uv = [...locks.uvs],
    colors = [...locks.colors],
    indices = Array.from(locks.indices);
  const rand = () => (seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0) / 4294967296;
  for (let i = 0; i < 4400; i++) {
    const y = rand(),
      a = rand() * Math.PI * 2,
      r = Math.sqrt(1 - y * y);
    const p = skull.on([r * Math.sin(a), y, r * Math.cos(a)]);
    const d = Math.min(inside(p), margin(skull, cut, p, 0) * skull.high);
    if (d < -0.01 || d > 0.012 || rand() > ease(-0.011, 0.002, d)) continue;
    const n = skull.normal(p);
    // At the front the hairs sweep back, turning down over the ears.
    const side = Math.sign(p[0]),
      front = ease(0.16, 0.8, (p[2] - skull.centre[2]) / skull.half[2]);
    const aim = [side * (0.16 + 0.55 * rand()), -1.05 + 1.5 * front, -0.54 - 0.6 * rand()];
    const along = unit(add(aim, n, -dot(n, aim))),
      across = unit(cross(along, n));
    const length = (0.01 + 0.016 * rand()) * skull.size;
    const width = (0.0004 + 0.00093 * rand()) * skull.size;
    const base = pos.length / 3,
      u = rand(),
      v = rand() * 0.6,
      gray = 0.54 + 0.4 * rand();
    for (const h of [0, 0.44, 1]) {
      const centre = skull.on(
        unit(sub(add(p, along, h * length), skull.centre)),
        skull.size * (0.00055 + 0.004 * Math.sin(h * 2.0))
      );
      const shade = gray * (h === 0 ? 0.62 : h === 1 ? 0.8 : 1);
      for (const sign of [-1, 1]) {
        pos.push(...add(centre, across, sign * width * (h === 0.44 ? 1 : 0.2)));
        normal.push(...unit(add(n, across, sign * 0.27)));
        uv.push(u + sign * 0.008, v + h * 0.12);
        colors.push(shade, shade, shade, 1);
      }
    }
    for (const j of [base, base + 2]) indices.push(j, j + 1, j + 2, j + 1, j + 3, j + 2);
  }
  return {
    positions: Float32Array.from(pos),
    normals: Float32Array.from(normal),
    uvs: Float32Array.from(uv),
    colors: Float32Array.from(colors),
    indices,
    name: locks.name,
  };
}

export function growCut(source, skull, items, cut, seed) {
  cut = { ...cut, shift: 0.045 * Math.sin(seed) };
  const meshes = buildScalpHair(skull, { ...cut, quality: cut.fringe || cut.crown ? "high" : cut.ground ? "low" : "medium" });
  const cap = meshes.find((m) => m.name === "hair.scalp");
  return meshes.map((mesh) => {
    if (cut.dressing && mesh.name === "hair.main") mesh = pinHair(mesh, skull, cut);
    if (cut.ground && mesh.name === "hair.main") mesh = curl(mesh, skull, cut, source);
    const shape = new BufferGeometry();
    let indices = cut.crown || cut.fringe ? thin(mesh, skull, cut) : mesh.indices;
    if (mesh.name === "hair.main" && cut.recede > 0.6) {
      mesh = feather(skull, cut, cap, { ...mesh, indices }, seed);
      indices = mesh.indices;
    }
    const used = [...new Set(indices)];
    const remap = new Map(used.map((v, i) => [v, i]));
    shape.setIndex(Array.from(indices, (i) => remap.get(i)));
    for (const [name, data, width] of [
      ["position", mesh.positions, 3],
      ["normal", mesh.normals, 3],
      ["uv", mesh.uvs, 2],
      ["color", mesh.colors, 4],
    ]) {
      const buffer = new Float32Array(used.length * width);
      used.forEach((v, i) => buffer.set(data.subarray(v * width, (v + 1) * width), i * width));
      shape.setAttribute(name, new BufferAttribute(buffer, width));
    }
    bind(shape, mesh.weights ? i => mesh.weights[used[i]] : joint(source, "head"));
    if (cut.ground) hairTargets(shape, mesh, used, cut);
    const base = items.find((item) => item.name === mesh.name);
    // The baked highlight is part of the brush. Avoid a second white rim from anisotropy.
    delete base.material.extensions;
    return { ...base, shape };
  });
}
