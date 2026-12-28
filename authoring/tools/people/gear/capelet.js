import { BufferAttribute, BufferGeometry, MathUtils } from "three";
import { encodePng } from "@studio/skin/png";
import { bind, joint } from "./part.js";

// The shoulder piece is open at the throat. Draft the neckline, shoulder
// ridge and hem on separate ellipses. The rear edge reaches over a travel
// pack or stops above a postrider's roll.
export function capelet(rig, spec) {
  const { height, width, fall, back, load = 0, color, braid } = spec;
  const top = height;
  const around = 72,
    rows = 16,
    stride = around + 1;
  const vertices = [],
    uv = [],
    tri = [];
  const step = MathUtils.smoothstep;
  for (let i = 0; i <= rows; i++) {
    const t = i / rows;
    const radial = Math.sin(Math.PI * 0.5 * t);
    for (let j = 0; j <= around; j++) {
      const u = j / around;
      const angle = (2 * u - 1) * (Math.PI - 0.055 - 0.255 * t * t);
      const c = Math.cos(angle),
        s = Math.sin(angle);
      const rear = step(c, -0.25, 0.7);
      const rib = 0.008 * Math.cos(12 * angle + 0.5 * t) + 0.004 * Math.cos(17 * angle - 0.7 * t);
      const radius = 0.82 * radial + 0.18 * t + t * rib * 4;
      const x = (0.088 + (width - 0.088) * radius) * s;
      const z =
        -0.012 -
        c * (0.109 + (0.113 - 0.01 * rear) * radius + rib * t + load * step(t, 0, 0.68) * step(c, -0.08, 0.51));
      const drop = fall * (1 - rear) + back * rear;
      const front = step(-c, 0, 1);
      const lift = (0.035 + 0.023 * Math.abs(s)) * (1 - t * t) * (1 - front);
      const y =
        top -
        0.025 * (1 - rear) -
        0.079 * front * (1 - t) ** 1.45 -
        drop * (0.28 * t + 0.72 * t * t) +
        lift +
        t * rib;
      vertices.push(x, y, z);
      uv.push(u, t);
      if (i > 0 && j > 0) {
        const k = i * stride + j;
        tri.push(k - stride - 1, k - 1, k, k - stride - 1, k, k - stride);
      }
    }
  }
  const g = new BufferGeometry();
  g.setAttribute("position", new BufferAttribute(Float32Array.from(vertices), 3));
  g.setAttribute("uv", new BufferAttribute(Float32Array.from(uv), 2));
  g.setIndex(tri);
  g.computeVertexNormals();
  const upper = joint(rig, "spine_04"),
    lower = joint(rig, "spine_03");
  bind(g, (k) => {
    const a = step(Math.floor(k / stride) / rows, 0.15, 1);
    return [
      [upper, 1 - a],
      [lower, a],
    ];
  });
  // Broken dabs run down each fold. A double line and a row of short
  // stitches carry the same dye around the front edges and hem.
  const w = 512,
    h = 128,
    pixels = new Uint8Array(4 * w * h);
  let seed = 8191;
  for (let j = 0; j < h; j++)
    for (let i = 0; i < w; i++) {
      seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
      const d = Math.min(i, w - 1 - i, (h - 1 - j) / 3);
      const stitch = (d > 1.9 && d < 3.2 && (i + Math.floor(j / 3)) % 6 < 4) || (d >= 6 && d < 7);
      const light =
        0.83 +
        0.09 * Math.cos((24 * Math.PI * i) / w + (0.8 * j) / h) +
        0.1 * Math.sin(i * 0.45 + j * 0.047) +
        0.16 * (seed / 4294967296);
      const hue = stitch ? braid : color;
      const factor = light * (d < 1.7 || (d >= 4 && d < 6) ? 0.57 : 1) * (1 - 0.22 * step(j / h, 0.84, 1));
      const offset = 4 * (j * w + i);
      for (let k = 0; k < 3; k++) pixels[offset + k] = Math.min(255, Math.round(hue[k] * factor));
      pixels[offset + 3] = 255;
    }
  const material = {
    name: "Shoulder cape",
    doubleSided: true,
    pbrMetallicRoughness: { metallicFactor: 0, roughnessFactor: 0.94, baseColorTexture: { index: 0 } },
  };
  return {
    shape: g,
    material,
    picture: { mimeType: "image/png", bytes: encodePng({ width: w, height: h, channels: 4, data: pixels }) },
  };
}
