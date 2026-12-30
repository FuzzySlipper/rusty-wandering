// Dress the settled garment, retaining the same rig and all its body
// shapes. The cut takes the dye, the removable kit carries the insignia.
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { BufferAttribute, BufferGeometry, Color } from "three";
import { open, save, bind } from "./part.js";
import { uniformCloth } from "./uniform-paint.js";

const tau = 2 * Math.PI;
const brass = "#daa94f",
  seam = "#392b22",
  gold = "#e4b655",
  chalk = "#eee0bd";
const lerp = (a, b, t) => a + (b - a) * t;

// Find the outside of the dressed torso without catching the sleeves.
// The small search disc bridges the gap between open coat fronts.
function tailor(rig) {
  const doc = rig.doc,
    mesh = doc.meshes[0];
  const base = mesh.primitives[0],
    a = base.attributes;
  const p = rig.read(a.POSITION),
    bones = rig.read(a.JOINTS_0),
    weights = rig.read(a.WEIGHTS_0);
  const keys = mesh.extras.targetNames,
    shifts = base.targets.map((t) => rig.read(t.POSITION));
  const names = doc.skins[0].joints.map((i) => doc.nodes[i].name);
  const cloth = [];
  for (const i of new Set(mesh.primitives.slice(0, 4).flatMap((s) => Array.from(rig.read(s.indices))))) {
    const x = p[3 * i],
      y = p[3 * i + 1],
      z = p[3 * i + 2];
    if (y < 0.81 || Math.abs(x) > 0.245 || /arm|hand|wrist|finger|thumb/.test(names[bones[i * 4]])) continue;
    cloth.push({ x, y, z, i });
  }
  function face(x, y, side = 1) {
    let peak = -0.1;
    for (const v of cloth) {
      const d = (v.x - x) ** 2 + (v.y - y) ** 2;
      if (d < 0.012) peak = Math.max(peak, side * v.z - 15 * d);
    }
    return side * (peak + 0.008);
  }
  // Trace the waist all the way around the dressed torso. A circle
  // alone goes through the fronts of the coat at either side.
  function radius(a, y) {
    const dx = Math.sin(a),
      dz = Math.cos(a);
    let r = 0.13;
    for (const v of cloth) {
      if (Math.abs(v.y - y) > 0.09 || Math.abs(v.x) > 0.215) continue;
      r = Math.max(r, v.x * dx + v.z * dz - 7 * (v.x * dz - v.z * dx) ** 2 - 12 * (v.y - y) ** 2);
    }
    return r + 0.016;
  }
  function shoulder(x) {
    let high = 1.4;
    // A narrower sample here keeps the standing collar from lifting
    // the outer end of a board clear of the shoulder.
    for (const v of cloth) high = Math.max(high, v.y - 55 * (v.x - x) ** 2 - 24 * (v.z - 0.01) ** 2);
    return high + 0.006;
  }
  function transfer(pos) {
    const at = [],
      skin = [];
    for (let j = 0; j < pos.length; j += 3) {
      const x = pos[j],
        y = pos[j + 1],
        z = pos[j + 2];
      const near = [];
      let total = 0;
      for (const v of cloth) {
        const d = (v.x - x) ** 2 + (v.y - y) ** 2 + (v.z - z) ** 2;
        if (d > 0.024) continue;
        const w = 1 / (0.0018 + d) ** 2;
        near.push([v.i, w]);
        total += w;
      }
      const mix = new Map(),
        delta = shifts.map(() => [0, 0, 0]);
      for (const [i, w] of near) {
        const f = w / total;
        for (let n = 0; n < 4; n++) {
          const k = 4 * i + n,
            b = bones[k];
          if (weights[k]) mix.set(b, (mix.get(b) ?? 0) + weights[k] * f);
        }
        shifts.forEach((d, k) => {
          for (let c = 0; c < 3; c++) delta[k][c] += d[3 * i + c] * f;
        });
      }
      const top = [...mix].sort((a, b) => b[1] - a[1]).slice(0, 4);
      const sum = top.reduce((n, [, w]) => n + w, 0);
      skin.push(top.map(([b, w]) => [b, w / sum]));
      at.push(delta);
    }
    return {
      skin,
      targets: keys.map((key, k) => {
        const attr = new BufferAttribute(Float32Array.from(at.flatMap((d) => d[k])), 3);
        attr.name = key;
        return attr;
      }),
    };
  }
  return { face, radius, shoulder, transfer };
}

function fittings(rig, spec) {
  const { face, radius, shoulder, transfer } = tailor(rig);
  const pos = [],
    indices = [],
    colors = [];
  // Per-panel light and broken highlights match the texel-painted wool.
  function panel(cols, rows, colour, point) {
    const rgb = new Color(colour).toArray();
    const offset = pos.length / 3;
    for (let j = 0; j <= rows; j++)
      for (let i = 0; i <= cols; i++) {
        const [x, y, z, v = 1] = point(i / cols, j / rows);
        const grain = 0.97 + 0.065 * Math.sin(43 * i + 81 * j);
        pos.push(x, y, z);
        colors.push(...rgb.map((c) => c * v * grain));
        if (i && j) {
          const a = offset + (j - 1) * (cols + 1) + i - 1;
          indices.push(a, a + 1, a + cols + 1, a + 1, a + cols + 2, a + cols + 1);
        }
      }
  }
  function stud(x, y, z, r, colour = brass) {
    panel(10, 3, colour, (u, v) => {
      const a = u * tau,
        b = v * Math.PI * 0.5;
      return [
        x + r * Math.cos(a) * Math.cos(b),
        y + r * Math.sin(a) * Math.cos(b),
        z + 0.008 * Math.sin(b),
        0.8 + 0.22 * Math.sin(a),
      ];
    });
  }
  const chest = (x, y, extra = 0, side = 1) => [x, y, face(x, y, side) + side * extra];
  function patch(side, width, height, colour, curve, extra) {
    panel(width, height, colour, (u, v) => {
      const [x, y, shade = 1] = curve(u, v);
      return [...chest(x, y, extra, side), shade];
    });
  }
  function stock(colour) {
    panel(42, 5, colour, (u, v) => {
      const a = tau * u;
      return [
        (0.117 - v * 0.017) * Math.sin(a),
        1.44 + 0.067 * v + 0.006 * Math.cos(a),
        -0.001 + (0.124 - 0.021 * v) * Math.cos(a),
        0.71 + 0.2 * v,
      ];
    });
  }
  // The coat's buttoned overlap closes up to the stock. The standing
  // facings and button rows are separate from the diagonal webbing.
  if (spec.buttons) {
    stock(spec.facing);
    const edge = (y) =>
      0.103 + 0.033 * Math.exp(-(((y - 1.338) / 0.12) ** 2)) - 0.017 * Math.max(0, (y - 1.4) / 0.08);
    const yAt = (v) => lerp(0.935, 1.48, v);
    const front = (x, y) =>
      Math.max(face(x, y), 0.096 + 0.056 * Math.min(1, (1.5 - y) * 3.4) - 1.9 * x * x) +
      0.011 +
      0.003 * Math.sin(61 * y + 24 * x);
    panel(32, 46, spec.outer, (u, v) => {
      const y = yAt(v),
        x = (2 * u - 1) * edge(y);
      return [x, y, front(x, y), 0.78 + 0.13 * Math.sin(40 * y + 13 * x) + 0.06 * Math.sin(100 * x + 56 * y)];
    });
    const opening = spec.double ? 0.074 : 0;
    panel(2, 47, spec.facing, (u, v) => {
      const y = yAt(v),
        x = opening + 0.006 * (u - 0.5);
      return [x, y, front(x, y) + 0.003];
    });
    for (const sign of [-1, 1]) {
      panel(10, 9, spec.facing, (u, v) => {
        const x = sign * (0.008 + u * 0.094),
          y = 1.458 + 0.051 * v - 0.015 * u;
        return [x, y, 0.126 - 0.017 * v - 2.5 * x * x, 0.86 + 0.14 * v];
      });
      if (spec.trim)
        panel(10, 1, gold, (u, v) => {
          const x = sign * (0.008 + u * 0.094);
          return [x, 1.506 + 0.004 * v - 0.015 * u, 0.112 - 2.5 * x * x];
        });
      if (sign < 0 && !spec.double) continue;
      for (let k = 0; k < spec.buttons; k++) {
        const y = 1.416 - k * 0.06,
          x = sign * (spec.double ? 0.06 : 0.01);
        stud(x, y, front(x, y) + 0.004, 0.01);
      }
    }
    if (spec.boards)
      for (const sign of [-1, 1]) {
        const board = (u, v) => {
          const x = 0.101 + u * 0.112;
          return [sign * x, shoulder(sign * x) - 0.014 * v * v + 0.004, 0.008 + v * 0.051];
        };
        for (const [colour, inset, h] of [
          [brass, 0, 0],
          [spec.boards, 0.12, 0.004],
        ])
          panel(15, 8, colour, (u, v) => {
            const [x, y, z] = board(u * (1 - inset * 0.5), (2 * v - 1) * (1 - inset));
            return [x, y + h, z, 0.82 + 0.17 * Math.sin(34 * u)];
          });
        // Turn both long edges under into the coat, including when
        // the shoulders roll away from the neck in the portrait pose.
        for (const edge of [-1, 1]) {
          panel(15, 3, spec.boards, (u, v) => {
            const [x, y, z] = board(u, edge);
            return [x, y - 0.036 * v, z - edge * 0.022 * v, 0.83 - 0.3 * v];
          });
        }
        for (let j = 0; j < 13; j++) {
          if (!spec.fringe && j > 0) break;
          const [x, y, z] = board(0.95, (2 * j) / 12 - 1);
          panel(3, 5, spec.fringe ? gold : spec.boards, (u, v) => [
            x + sign * (0.014 * v + 0.003 * Math.sin(u * Math.PI)),
            y - (spec.fringe ? 0.064 : 0.021) * v,
            z + (spec.fringe ? 0.009 : 0.108) * u,
            0.72 + 0.23 * Math.sin(u * Math.PI),
          ]);
        }
      }
  }
  const waist = spec.band ? 1.102 : 1.058;
  // Soft grain and raised top and bottom edges distinguish belts from
  // sashes. Lay hardware on the same radii as the belt.
  function beltAt(a, y, lift = 0) {
    const r = Math.max(radius(a, waist), spec.buttons ? 0.204 : 0.178) + lift;
    return [r * Math.sin(a), y, r * Math.cos(a)];
  }
  if (spec.belts || spec.sash) {
    const width = spec.sash ? 0.075 : 0.055;
    const belt = spec.sash ?? spec.leather;
    panel(72, 9, belt, (u, v) => {
      const a = tau * u,
        y = waist + width * (v - 0.5) + 0.004 * Math.sin(2 * a);
      const roll = Math.sin(v * Math.PI);
      return [...beltAt(a, y, 0.002 * roll), 0.72 + 0.26 * roll + 0.09 * Math.sin(v * 20 + Math.cos(3 * a))];
    });
    if (spec.belts) {
      for (const [w, h, offset, material] of [
        [0.087, 0.065, 0.005, brass],
        [0.072, 0.048, 0.007, seam],
      ]) {
        panel(8, 3, material, (u, v) => [
          ...beltAt(((u - 0.5) * w) / 0.206, waist + (v - 0.5) * h, offset),
          0.74 + 0.25 * v,
        ]);
      }
      stud(...beltAt(0, waist, 0.01), 0.014);
    }
  }
  if (spec.belts) {
    const wide = spec.buttons ? 0.047 : 0.038;
    for (const sign of spec.belts === "cross" ? [-1, 1] : [1]) {
      // Ease the strap onto the belt and use the same endpoints for
      // the chest, shoulder and back so it stays sewn through the walk.
      const row = (u, v, s) => {
        const x = sign * (lerp(-0.143, 0.139, v) + wide * (u - 0.5));
        const y = lerp(waist + 0.012, 1.398, v) - 0.58 * wide * (u - 0.5) * Math.sin(v * Math.PI);
        const z = s * face(x, y, s);
        const lift = s === 1 && spec.buttons ? Math.max(0, 0.17 - 1.8 * x * x - z) : 0;
        const edge = (Math.abs(u - 0.5) > 0.42 ? 0.57 : 0.93) + 0.06 * Math.sin(u * 18);
        const depth = z + lift + 0.009 + (sign < 0 ? 0.009 * Math.sin(v * Math.PI) : 0);
        const r = Math.max(radius(Math.asin(x / 0.204), waist), spec.buttons ? 0.204 : 0.178);
        return [x, y, s * lerp(Math.sqrt(Math.max(0, r * r - x * x)), depth, Math.min(1, v * 6)), edge];
      };
      for (const s of [1, -1]) panel(8, 34, spec.leather, (u, v) => row(u, v, s));
      const [px, py, pz] = row(0.5, 0.74, 1);
      stud(px, py, pz + 0.001, 0.0145);
      panel(8, 20, spec.leather, (u, v) => {
        const [x, y, front, shade] = row(u, 1, 1);
        const back = row(u, 1, -1)[2];
        return [
          x,
          y + (shoulder(x) - y) * Math.sin(v * Math.PI),
          lerp(front, back, 0.5 - 0.5 * Math.cos(Math.PI * v)),
          shade,
        ];
      });
    }
    // Flap, clasp and narrow binding on a curved leather cartridge box.
    function pouch(u, v, lift) {
      const a = -0.79 + (u - 0.5) * 0.69;
      return beltAt(a, waist - 0.046 + (v - 0.5) * 0.12, lift);
    }
    for (const edge of [0, 1]) {
      panel(4, 6, seam, (u, v) => pouch(edge, v, 0.055 * u));
      panel(12, 4, seam, (u, v) => pouch(u, edge, 0.055 * v));
    }
    panel(14, 10, seam, (u, v) => [...pouch(u, v, 0.055), 0.66 + v * 0.25]);
    panel(14, 6, "#533a29", (u, v) => [
      ...pouch(u, 0.42 + v * 0.58 + 0.13 * (2 * u - 1) ** 2 * (1 - v), 0.059),
      0.64 + 0.38 * v,
    ]);
    panel(3, 6, "#7a5334", (u, v) => pouch(0.415 + 0.17 * u, 0.24 + 0.39 * v, 0.061));
    stud(...pouch(0.5, 0.39, 0.066), 0.01);
  }
  if (spec.tie) {
    if (spec.bib) {
      for (const side of [1, -1]) {
        const y0 = side > 0 ? 1.247 : 1.277;
        const bib = (u, v, extra = 0) => {
          const x = (2 * u - 1) * (0.144 + 0.025 * v);
          const y = lerp(y0 + (side > 0 ? 0.155 * Math.abs(2 * u - 1) : 0), 1.46, v);
          return [x, y, face(x, y, side) + side * (0.015 + extra)];
        };
        panel(28, 18, spec.bib, bib);
        for (const inset of [0.029, 0.074, 0.116]) {
          if (side > 0) panel(28, 1, chalk, (u, v) => bib(u, inset + v * 0.021, 0.003));
          else {
            panel(23, 1, chalk, (u, v) => bib(inset + (1 - 2 * inset) * u, inset + v * 0.022, 0.003));
            for (const margin of [inset, 1 - inset])
              panel(1, 20, chalk, (u, v) => bib(margin + 0.014 * (u - 0.5), inset + (1 - inset) * v, 0.003));
          }
        }
      }
    }
    for (const sign of [-1, 1]) {
      patch(
        1,
        9,
        24,
        spec.tie,
        (u, v) => [
          sign * (0.011 + 0.089 * v + 0.052 * (u - 0.5)),
          1.324 + 0.119 * v + 0.025 * u,
          0.76 + 0.25 * Math.sin(12 * u + 0.6 * v),
        ],
        0.024
      );
      patch(
        1,
        6,
        17,
        spec.tie,
        (u, v) => [
          sign * (0.006 + 0.032 * v + 0.027 * (u - 0.5)),
          1.339 - 0.127 * v + 0.014 * u,
          0.7 + 0.22 * Math.sin(10 * u),
        ],
        0.032
      );
    }
    stud(0, 1.342, face(0, 1.342) + 0.04, 0.027, spec.tie);
  }
  const shape = new BufferGeometry();
  shape.setAttribute("position", new BufferAttribute(Float32Array.from(pos), 3));
  shape.setAttribute("color", new BufferAttribute(Float32Array.from(colors), 3));
  shape.setIndex(indices);
  shape.computeVertexNormals();
  const { skin, targets } = transfer(pos);
  bind(shape, (i) => skin[i]);
  shape.morphAttributes.position = targets;
  return {
    shape,
    material: {
      name: "Service equipment",
      doubleSided: true,
      pbrMetallicRoughness: { baseColorFactor: [1, 1, 1, 1], roughnessFactor: 0.86, metallicFactor: 0 },
    },
  };
}

export function exportUniforms(plan, fitted, outfits, destination, filter) {
  mkdirSync(destination, { recursive: true });
  for (const [id, spec] of Object.entries(plan)) {
    if (filter.length && !filter.includes(id)) continue;
    const rig = open(join(fitted, spec.base + ".glb"));
    if (spec.outer || spec.band) writeFileSync(join(outfits, id + ".png"), uniformCloth(rig, spec));
    save(join(destination, id + "-kit.glb"), rig, [fittings(rig, spec)]);
  }
}
