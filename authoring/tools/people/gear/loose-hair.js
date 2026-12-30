// Long hair shares one set of roots across the wardrobe. Let Studio lay the
// same locks on each outer layer, then store the differences on the hair.
import { join } from "node:path";
import { BufferAttribute, Quaternion, Vector3 } from "three";
import { readShoulders } from "@studio/kernel/shoulders";
import { buildScalpHair, hairEnd } from "@studio/kernel/scalp-hair";
import { ease } from "@studio/kernel/skull";
import { open, geometry, joint } from "./part.js";

function surfaces(file, head) {
  const g = open(file),
    doc = g.doc,
    mesh = doc.meshes[0];
  const names = head.doc.skins[0].joints.map((n) => head.doc.nodes[n].name);
  const ids = doc.skins[0].joints.map((n) => names.indexOf(doc.nodes[n].name));
  return mesh.primitives.map((pr) => {
    const shape = geometry(g, pr);
    const bones = shape.attributes.bones.clone();
    for (let i = 0; i < bones.array.length; i++) bones.array[i] = Math.max(0, ids[bones.array[i]]);
    shape.setAttribute("skinIndex", bones);
    shape.setAttribute("skinWeight", shape.attributes.weights);
    return shape;
  });
}

// A lock is a sequence of closed rings with a shared V coordinate. The
// number of rings changes as a garment makes the route over it longer.
function locks(mesh) {
  const starts = [];
  let last = -1;
  for (let i = 0; i < mesh.indices.length; i += 3) {
    const a = mesh.indices[i],
      b = mesh.indices[i + 1],
      c = mesh.indices[i + 2];
    if (a > last) starts.push(a);
    last = Math.max(last, a, b, c);
  }
  return starts.map((start, index) => {
    const stop = starts[index + 1] ?? last + 1;
    let width = 1;
    while (mesh.uvs[2 * (start + width) + 1] === mesh.uvs[2 * start + 1]) width++;
    const centres = [],
      distances = [];
    for (let i = start; i < stop; i += width) {
      const p = new Vector3();
      for (let j = 0; j < width - 1; j++) p.add(new Vector3().fromArray(mesh.positions, 3 * (i + j)));
      p.divideScalar(width - 1);
      distances.push(centres.length ? distances.at(-1) + centres.at(-1).distanceTo(p) : 0);
      centres.push(p);
    }
    return { start, width, centres, distances };
  });
}

function sample(curve, f) {
  const k = Math.min(Math.floor(f), curve.length - 2),
    t = f - k;
  const a = curve[Math.max(k - 1, 0)],
    b = curve[k],
    c = curve[k + 1],
    d = curve[Math.min(curve.length - 1, k + 2)];
  return b
    .clone()
    .lerp(c, t * t * (3 - 2 * t))
    .addScaledVector(c.clone().sub(a), 0.5 * t * (1 - t) ** 2)
    .addScaledVector(d.clone().sub(b), -0.5 * t * t * (1 - t));
}

function place(lock, distance) {
  const s = lock.distances;
  let i = 0;
  while (i + 2 < s.length && s[i + 1] < distance) i++;
  const f = (distance - s[i]) / Math.max(0.00001, s[i + 1] - s[i]);
  return sample(lock.centres, i + Math.min(f, 1));
}

// Follow the nearest section of the blouse as the same body shapes are
// applied to the garments. Keep the scalp and the upper neck fixed.
function builds(fitted) {
  const g = open(join(fitted, "day.glb")),
    mesh = g.doc.meshes[0],
    points = [];
  for (const p of mesh.primitives) {
    const pos = g.read(p.attributes.POSITION);
    const morphs = p.targets.map((t) => g.read(t.POSITION));
    for (const i of new Set(g.read(p.indices))) {
      const v = new Vector3().fromArray(pos, 3 * i);
      if (v.y < 0.94 || Math.abs(v.x) > 0.21) continue;
      points.push({ v, changes: morphs.map((m) => new Vector3().fromArray(m, 3 * i)) });
    }
  }
  return {
    names: mesh.extras.targetNames,
    at(p) {
      const out = mesh.extras.targetNames.map(() => new Vector3());
      let total = 0;
      for (const { v, changes } of points) {
        const d = p.distanceToSquared(v);
        if (d > 0.0225) continue;
        const amount = 1 / (0.0006 + d) ** 2;
        for (let i = 0; i < out.length; i++) out[i].addScaledVector(changes[i], amount);
        total += amount;
      }
      return out.map((v) => v.divideScalar(total || 1));
    },
  };
}

export function looseFit(fitted, skull, head, cut, id, profiles) {
  const shoulder = (paths) =>
    readShoulders(
      skull,
      paths.flatMap((path) => surfaces(join(fitted, path.replace("{id}", id)), head)),
      hairEnd(skull, cut.style, cut.length)
    );
  const ground = shoulder(["day.glb"]);
  const swing = { parent: "spine_04", name: "hairTips", sway: true, peak: 0.22, travel: [cut.sway, 0, 0] };
  const headBone = joint(head, "head");
  const shape = builds(fitted);
  const lays = Object.entries(profiles).map(([name, files]) => {
    const cover = shoulder(files);
    const main = buildScalpHair(skull, { ...cut, quality: "low", headBone, ground: cover })[0];
    return { name, cover, locks: locks(main) };
  });
  return { ground, headBone, swing, shape, lays, targets: [...shape.names, ...lays.map((l) => l.name)] };
}

function clear(p, ground, margin) {
  for (let i = 0; i < 3; i++) {
    const gap = margin - ground.over(p.toArray());
    if (gap <= 0) break;
    p.addScaledVector(new Vector3().fromArray(ground.normal(p.toArray())), gap);
  }
  return p;
}

// Sweep each lock away from the eyes as a unit, keeping the wave below
// the cheek. Moving just the offending points gives the strand a kink.
function frameFace(curve, skull) {
  const s = skull.size;
  let shift = 0;
  for (const p of curve) {
    if (p.z - skull.centre[2] < 0.058 * s || Math.abs(p.y - skull.eyeY) > 0.024 * s) continue;
    const distance = 0.064 * s - Math.abs(p.x);
    if (distance > Math.abs(shift)) shift = distance * Math.sign(p.x || 1);
  }
  if (!shift) return;
  for (const p of curve) {
    const drop = (skull.eyeY - p.y) / s;
    const move = shift * ease(-0.065, -0.014, drop) * ease(0.106, 0.016, drop);
    p.x += move;
    p.z -= 0.45 * Math.abs(move);
  }
}

// Lay broad waves together and let ringlets turn around a tighter axis.
// Resample below the temples so short curls don't turn into zigzags.
export function curl(mesh, skull, cut, source) {
  const out = {
    name: mesh.name,
    indices: [],
    positions: [],
    normals: [],
    colors: [],
    uvs: [],
    weights: [],
    changes: cut.targets.map(() => []),
  };
  const base = locks(mesh),
    s = skull.size;
  const tipBone = source.doc.skins[0].joints.length;
  const chest = joint(source, "spine_04");
  for (const [index, lock] of base.entries()) {
    const { start, width, centres, distances } = lock;
    const phase = mesh.uvs[2 * start + 1] * 2.6;
    const rows = [];
    for (let i = 0; i < centres.length - 1; i++) {
      const steps = centres[i].y > skull.eyeY + 0.04 ? 1 : cut.pitch < 0.1 ? 4 : 2;
      for (let j = 0; j < steps; j++) rows.push(i + j / steps);
    }
    rows.push(centres.length - 1);
    const original = rows.map((f) => sample(centres, f));
    const bent = original.map((p) => {
      const drop = (skull.eyeY - p.y) / s,
        side = Math.sign(p.x) || 1;
      const t = (drop * 2 * Math.PI) / cut.pitch + phase + side * 0.7;
      const radius = cut.bend * s * ease(-0.054, 0.084, drop);
      const q = p.clone().add(new Vector3(side * Math.sin(t), 0, Math.cos(t)).multiplyScalar(radius));
      return drop > 0 ? clear(q, cut.ground, 0.013 * s * ease(0.035, 0.12, drop)) : q;
    });
    frameFace(bent, skull);
    const tangent = (list, i) =>
      list[Math.min(i + 1, list.length - 1)]
        .clone()
        .sub(list[Math.max(0, i - 1)])
        .normalize();
    for (const [row, f] of rows.entries()) {
      const k = Math.min(Math.floor(f), centres.length - 2),
        t = f - k;
      const distance = distances[k] * (1 - t) + distances[k + 1] * t;
      const p = original[row],
        drop = (skull.eyeY - p.y) / s;
      const shoulder = ease(0.02, 0.102, drop);
      const changes = cut.shape.at(p).map((v) => v.multiplyScalar(ease(0.064, 0.17, drop)));
      for (const lay of cut.lays) {
        const shift = place(lay.locks[index], distance).sub(p).multiplyScalar(shoulder);
        const q = bent[row].clone().add(shift);
        if (shoulder > 0) clear(q, lay.cover, 0.02 * s * ease(0.025, 0.12, drop));
        changes.push(q.sub(bent[row]));
      }
      const rot = new Quaternion().setFromUnitVectors(tangent(original, row), tangent(bent, row));
      const mid = centres[k].clone().lerp(centres[k + 1], t);
      const follow = ease(0.093, 0.077 + 0.3 * cut.length, drop) * 0.78;
      for (let j = 0; j < width; j++) {
        const i = start + width * k + j,
          id = out.positions.length / 3;
        const interpolate = (data, n, c) => data[i * n + c] * (1 - t) + data[(i + width) * n + c] * t;
        const point = (data) => new Vector3(...[0, 1, 2].map((c) => interpolate(data, 3, c)));
        const widthScale = 1 - (cut.pitch < 0.1 ? 0.19 : 0.04) * ease(0, 0.08, drop);
        out.positions.push(
          ...point(mesh.positions)
            .sub(mid)
            .multiplyScalar(widthScale)
            .applyQuaternion(rot)
            .add(bent[row])
            .toArray()
        );
        out.normals.push(...point(mesh.normals).applyQuaternion(rot).normalize().toArray());
        for (let c = 0; c < 2; c++) out.uvs.push(interpolate(mesh.uvs, 2, c));
        for (let c = 0; c < 4; c++) out.colors.push(interpolate(mesh.colors, 4, c));
        changes.forEach((delta, n) => out.changes[n].push(...delta.toArray()));
        const weights = new Map();
        for (const [v, a] of [
          [i, 1 - t],
          [i + width, t],
        ]) {
          for (let b = 8 * v; b < 8 * v + 8; b++) {
            const bone = mesh.bones.ids[b],
              w = (1 - follow) * a * mesh.bones.shares[b];
            if (w > 0) weights.set(bone, (weights.get(bone) ?? 0) + w);
          }
        }
        if (!weights.size) weights.set(chest, 1 - follow);
        if (follow > 0) weights.set(tipBone, follow);
        const top = [...weights].sort((a, b) => b[1] - a[1]).slice(0, 4);
        const sum = top.reduce((a, b) => a + b[1], 0);
        out.weights.push(top.map(([bone, w]) => [bone, w / sum]));
        if (j && row) out.indices.push(id - width - 1, id - 1, id - width, id - width, id - 1, id);
      }
    }
  }
  for (const key of ["positions", "colors", "normals", "uvs"]) out[key] = Float32Array.from(out[key]);
  return out;
}

export function hairTargets(shape, mesh, used, cut) {
  shape.morphAttributes.position = cut.targets.map((name, i) => {
    const a = new Float32Array(used.length * 3),
      delta = mesh.changes?.[i];
    if (delta) used.forEach((src, dst) => a.set(delta.slice(3 * src, 3 * src + 3), 3 * dst));
    const target = new BufferAttribute(a, 3);
    target.name = name;
    return target;
  });
}
