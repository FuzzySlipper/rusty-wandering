// Pin up the free lengths of Studio's gathered cut. All paths are in the
// wearer's head frame, so the exposed style and both bonnet blocks agree.
import { add, sub, scale, cross, unit, ease } from "@studio/kernel/skull";

const tau = 2 * Math.PI;
const at = (p, i) => Array.from(p.subarray(3 * i, 3 * i + 3));
const length = (p) => Math.hypot(...p);
function rotate([x, y, z], a) {
  return [x, y * Math.cos(a) - z * Math.sin(a), z * Math.cos(a) + y * Math.sin(a)];
}

// Studio emits the pulled locks first, then a separate coil of three
// strands. Keep each root and redirect the gathered ends over the skull.
function gather(mesh, skull, rise) {
  const strips = [];
  let last = -1;
  for (let i = 0; i < mesh.indices.length; i += 3) {
    const a = mesh.indices[i],
      b = mesh.indices[i + 1],
      c = mesh.indices[i + 2];
    if (a > last) strips.push({ v: a, i });
    last = Math.max(a, b, c, last);
  }
  const tail = strips.length - 3;
  const end = strips[tail];
  const positions = Array.from(mesh.positions.subarray(0, 3 * end.v));
  const normals = Array.from(mesh.normals.subarray(0, 3 * end.v));
  for (let j = 0; j < tail && rise; j++) {
    const start = strips[j].v,
      stop = strips[j + 1].v;
    const v = (i) => mesh.uvs[2 * i + 1];
    for (let i = start; i < stop; i++) {
      const f = (v(i) - v(start)) / (v(stop - 1) - v(start));
      const p = at(mesh.positions, i);
      const dir = unit(sub(p, skull.centre));
      const angle = rise * ease(0.05, 1, f) * ease(0.3, -0.7, dir[2]);

      const u = rotate(dir, angle);
      // Keep the part swept clear of the eye on the long side.
      const brow = ease(0.46, 0.83, u[2]) * ease(0.53, 0.24, u[1]);
      u[1] += 0.29 * brow;
      u[0] += 0.11 * Math.sign(u[0]) * brow;
      const direction = unit(u);
      const q = add(skull.centre, direction, skull.cover(direction) + skull.over(p));
      const n = rotate(at(mesh.normals, i), angle);
      for (let k = 0; k < 3; k++) {
        positions[3 * i + k] = q[k];
        normals[3 * i + k] = n[k];
      }
    }
  }
  return {
    positions,
    normals,
    indices: Array.from(mesh.indices.subarray(0, end.i)),
    colors: Array.from(mesh.colors.subarray(0, 4 * end.v)),
    uvs: Array.from(mesh.uvs.subarray(0, 2 * end.v)),
  };
}

function frame(points, i, up) {
  const direction = unit(sub(points[Math.min(i + 1, points.length - 1)], points[Math.max(0, i - 1)]));
  const side = unit(cross(direction, up));
  return [side, cross(side, direction)];
}

// Elliptical locks with the dry-brush grain running along their length.
function lock(mesh, path, up, width, depth, tone) {
  const sides = 6,
    origin = mesh.positions.length / 3;
  let v = tone;
  for (let i = 0; i < path.length; i++) {
    if (i) v += length(sub(path[i], path[i - 1])) * 5;
    const [across, out] = frame(path, i, up[i]);
    const taper = 0.54 + 0.46 * ease(0, 4, Math.min(i, path.length - 1 - i));
    for (let k = 0; k <= sides; k++) {
      const a = (tau * k) / sides,
        x = Math.cos(a),
        y = Math.sin(a);
      mesh.positions.push(...add(add(path[i], across, width * taper * x), out, depth * taper * y));
      mesh.normals.push(...unit(add(scale(across, (x * depth) / width), out, y + 0.34)));
      const c = tone * (0.79 + 0.21 * y);
      mesh.colors.push(c, c, c, 1);
      mesh.uvs.push(3 * tone + 0.07 * x, v);
      if (i && k) {
        const b = origin + i * (sides + 1) + k;
        mesh.indices.push(b - sides - 2, b - 1, b - sides - 1, b - sides - 1, b - 1, b);
      }
    }
  }
}
const sample = (n, fn) => Array.from({ length: n + 1 }, (_, i) => fn(i / n));

// Carry three strands through one another in the plane of the braid.
// Their second oscillation puts alternate crossings above and below.
function plait(mesh, points, up, width, turns) {
  const axes = points.map((p, i) => frame(points, i, up[i]));
  for (let j = 0; j < 3; j++) {
    const path = points.map((p, i) => {
      const [side, out] = axes[i],
        a = tau * ((turns * i) / (points.length - 1) + j / 3);
      return add(add(p, side, 0.29 * width * Math.sin(a)), out, 0.13 * width * Math.sin(2 * a));
    });
    lock(mesh, path, up, 0.286 * width, 0.184 * width, 0.72 + 0.1 * j);
  }
}

export function pinHair(mesh, skull, cut) {
  const style = cut.dressing;
  const rise = { coil: 1.27, roll: 0.06, crown: 0.1, knot: 0.43, loops: 0.2 }[style];
  const sheet = gather(mesh, skull, rise);
  const s = skull.size;
  const root = skull.on(rotate(unit([0, -0.45, -1]), rise), 0.01 * s);
  const out = skull.normal(root),
    right = [1, 0, 0],
    up = unit(cross(right, out));
  const local = (x, y, z) => add(add(add(root, right, s * x), up, s * y), out, s * z);
  const on = (p, h) => skull.on(unit(p), h * s);
  const normal = (p) => skull.normal(p);
  if (style === "coil" || style === "knot") {
    const woven = style === "knot";
    const spiral = (t) => {
      const a = tau * (woven ? 1.65 : 2.35) * t + 0.4;
      const r = 0.045 - 0.041 * t;
      return local(r * Math.cos(a), r * Math.sin(a), 0.002 + 0.033 * Math.sin(t * 1.94));
    };
    // The coiled length sits on a compact winding around the gathering point.
    for (let j = 0; j < 5; j++) {
      const path = sample(36, (t) => {
        const a = tau * t + j;
        const r = 0.025 + 0.006 * Math.cos(j * 2);
        return local(r * Math.cos(a), r * Math.sin(a), 0.005 + 0.005 * j);
      });
      lock(
        sheet,
        path,
        path.map(() => out),
        0.01 * s,
        0.007 * s,
        0.61 + 0.045 * j
      );
    }
    const path = sample(108, spiral);
    if (woven)
      plait(
        sheet,
        path,
        path.map(() => out),
        0.034 * s,
        6
      );
    else
      for (let i = 0; i < 5; i++) {
        const curl = path.map((p, k) => {
          const a = tau * ((k / 108) * 3.25 + i / 5);
          const [side] = frame(path, k, out);
          return add(add(p, side, 0.008 * s * Math.cos(a)), out, 0.007 * s * Math.sin(a));
        });
        lock(
          sheet,
          curl,
          curl.map(() => out),
          0.007 * s,
          0.006 * s,
          0.69 + 0.06 * i
        );
      }
  }
  if (style === "roll") {
    // A broad folded roll with the ends buried at the nape.
    for (let j = 0; j < 12; j++) {
      const path = sample(24, (t) => {
        const x = (2 * t - 1) * 0.069;
        const a = tau * (j / 12 + 0.56 * t);
        const r = 0.025 * Math.sin(Math.PI * t) ** 0.55;
        return local(
          x,
          r * Math.cos(a) + 0.013 * (x / 0.069) ** 2,
          r * Math.sin(a) + 0.028 - 0.044 * (x / 0.069) ** 2
        );
      });
      lock(
        sheet,
        path,
        path.map(() => out),
        0.011 * s,
        0.006 * s,
        0.68 + 0.06 * (j % 5)
      );
    }
  }
  if (style === "crown") {
    const ribbon = sample(156, (t) => {
      const a = tau * t;
      return on([Math.sin(a), 0.26 - 0.69 * Math.cos(a), -0.85 * Math.cos(a)], 0.024);
    });
    plait(sheet, ribbon, ribbon.map(normal), 0.04 * s, 7);
  }
  if (style === "loops") {
    for (const side of [-1, 1]) {
      const loop = sample(84, (t) => {
        const a = tau * t;
        const u = unit([
          side * (0.65 + 0.35 * Math.sin(a)),
          -0.36 + 0.64 * Math.cos(a),
          -1 + 0.31 * Math.sin(a),
        ]);
        const p = skull.on(u, s * (0.018 + 0.019 * Math.sin(a / 2)));
        return add(p, up, (-0.037 * s * (1 - Math.cos(a))) / 2);
      });
      plait(sheet, loop, loop.map(normal), 0.032 * s, 4);
    }
  }
  return {
    ...mesh,
    ...sheet,
    positions: Float32Array.from(sheet.positions),
    normals: Float32Array.from(sheet.normals),
    uvs: Float32Array.from(sheet.uvs),
    colors: Float32Array.from(sheet.colors),
    indices: Uint32Array.from(sheet.indices),
  };
}
