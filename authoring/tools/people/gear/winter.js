import { capBand, Sheet } from "./millinery.js";

const { sin, cos, PI, abs, floor, max, min } = Math;
const turn = 2 * PI;
export const winterStyle = ({ style }) => ["watch", "fur", "raccoon"].includes(style);

// Height over the band in metres and share of the measured radius.
// Leave the fold a little full where the cap is pulled over the ears.
const crowns = {
  watch: [
    [0.009, 1],
    [0.04, 1.026],
    [0.051, 1.018],
    [0.063, 1.033],
    [0.077, 0.993],
    [0.088, 0.917],
    [0.096, 0.78],
    [0.105, 0.63],
    [0.115, 0.43],
    [0.119, 0.23],
    [0.115, 0],
  ],
  fur: [
    [0.011, 1],
    [0.056, 1.024],
    [0.075, 1.028],
    [0.085, 0.99],
    [0.09, 0.91],
    [0.096, 0.72],
    [0.099, 0.52],
    [0.102, 0.29],
    [0.106, 0],
  ],
  raccoon: [
    [0.012, 1],
    [0.051, 1.016],
    [0.065, 1.03],
    [0.079, 1],
    [0.093, 0.87],
    [0.103, 0.65],
    [0.106, 0.44],
    [0.104, 0.22],
    [0.105, 0],
  ],
};
const cuffs = {
  watch: [
    [0.006, 1],
    [0.001, 1.028],
    [0.002, 1.079],
    [0.007, 1.105],
    [0.017, 1.11],
    [0.036, 1.106],
    [0.044, 1.099],
    [0.048, 1.076],
    [0.047, 1.014],
  ],
  fur: [
    [0.006, 1],
    [-0.004, 1.05],
    [-0.007, 1.137],
    [0.001, 1.195],
    [0.017, 1.23],
    [0.041, 1.22],
    [0.06, 1.19],
    [0.069, 1.133],
    [0.071, 1.074],
    [0.065, 1.012],
  ],
  raccoon: [
    [0.009, 1],
    [-0.004, 1.064],
    [-0.003, 1.12],
    [0.006, 1.157],
    [0.037, 1.158],
    [0.048, 1.133],
    [0.056, 1.062],
    [0.055, 1.008],
  ],
};
const clothUV = [0.01, 0.01, 0.98, 0.98],
  peltUV = [0.01, 0.01, 0.98, 0.45],
  tailUV = [0.01, 0.49, 0.98, 0.5];

export function winterCap(skull, { style }) {
  const { around } = capBand(skull);
  const s = skull.size,
    wool = style === "watch",
    trapper = style === "raccoon";
  const crown = new Sheet(),
    cuff = new Sheet();
  function lathe(sheet, profile, uv, band) {
    const pile = !wool && (band || trapper);
    sheet.panel(pile ? 96 : 72, profile.length - 1, uv, (u, v) => {
      const angle = (u - 0.5) * turn;
      const [h, r] = profile[Math.round(v * (profile.length - 1))];
      const fold = sin(5 * angle + v * 2) + 0.48 * cos(9 * angle - v);
      const tufts = sin(33 * angle + v * 2) + 0.67 * sin(23 * angle - v) + 0.62 * cos(44 * angle + v * 5);
      const rumple = (pile ? 0.0024 * tufts : 0.0009 * fold) * r + (pile && band ? 0.005 * (1 - v) : 0);
      const pt = around(angle, h, rumple, r);
      // Level the very top. Let the knit fall to the back, with five
      // shallow valleys at the decreases.
      const fullness = max(0, 1 - r);
      pt[1] += (skull.eyeY + (h + 0.046) * s - pt[1]) * fullness;
      if (band) {
        pt[1] += s * (0.0026 * fold + 0.002 * sin(angle) + (pile ? 0.0019 * tufts : 0.0007 * cos(3 * angle)));
        if (style === "fur") pt[1] += 0.012 * s * sin(2 * angle + 0.8) * v;
      } else {
        pt[1] += s * r * (wool ? 0.007 * fold : pile ? 0.0027 * tufts : 0.002 * cos(6 * angle)) * v;
        pt[2] -= s * fullness * (wool ? 0.038 : 0.008);
        pt[0] += s * fullness * (wool ? 0.014 : 0);
      }
      const shade = band ? 0.87 + 0.09 * sin(PI * v) : 0.78 + 0.22 * v;
      return [...pt, shade + (pile ? 0.044 * tufts : 0.014 * fold) * r];
    });
  }
  lathe(crown, crowns[style], clothUV, false);
  lathe(cuff, cuffs[style], trapper ? peltUV : clothUV, true);
  const weights = new Map();
  if (trapper) tail(cuff, around(2.39, 0.046, 0.015), s, weights);
  const band = cuff.part("garment.hat.band");
  if (trapper) {
    // Blend into the moving tip, leaving the root sewn to the head.
    band.swingWeight = (i) => weights.get(i) ?? 0;
  }
  return [crown.part("garment.hat"), band];
}

// A slight outward bend clears both the nape and the braid. Tuck
// the root under the rolled edge. Share the pelt sheet with the cuff.
function tail(sheet, [x, y, z], s, weights) {
  sheet.panel(28, 24, tailUV, (u, v) => {
    weights.set(sheet.positions.length / 3, v * v);
    const a = u * turn;
    const tufts = cos(11 * a + 12 * v) + 0.54 * sin(8 * a - 20 * v);
    const radius = (0.026 + 0.005 * cos(PI * (v - 0.25)) + 0.0025 * tufts) * min(1, 3.2 * (1 - v)) ** 0.68;
    return [
      x + s * (0.042 * sin(2.48 * v) + radius * cos(a)),
      y + s * (-0.135 * v + (0.003 * tufts + 0.007 * sin(a)) * sin(v * PI)),
      z + s * (-0.049 * sin(v * PI * 0.8) - 0.011 * min(1, v * 5) + radius * sin(a)),
      0.93 + 0.047 * tufts,
    ];
  });
}

// Lay short broken locks in the direction of the nap. Use the panel UVs
// so the strokes follow the folds and the rings continue around the tail.
function pelt(u, v, tail, top) {
  const col = floor(u * (tail ? 76 : 228)),
    row = floor(v * (tail ? 74 : top ? 52 : 35));
  const sweep = col + 0.38 * row + 2 * sin(row * 0.25 + u * turn * 3);
  const lock = floor(sweep / 3);
  const stroke = cos(lock * 23 + floor((row + sin(lock) * 3) / 7) * 86);
  const fleck = sin(floor(sweep) * 29 + floor(row / 4) * 7);
  let tone = 1 + 0.31 * stroke + 0.19 * fleck + 0.09 * cos(9 * turn * u + row * 0.09);
  if (tail) {
    const stripe = v + 0.028 * sin(u * turn * 3 + v * 9) + 0.019 * fleck;
    tone *= stripe > 0.87 || cos(3.5 * turn * stripe) > 0.03 ? 0.47 : 1.28;
  }
  return tone;
}

function stitches(u, v, band) {
  const x = floor(u * 312),
    y = floor(v * (band ? 40 : 80));
  const rib = x % 6;
  const stitch = (y + abs(rib - 3)) % 4;
  const shade =
    (rib === 0 ? 0.68 : rib === 1 ? 0.85 : rib === 3 ? 1.16 : 1.02) *
    (stitch === 0 ? 1.11 : stitch === 3 ? 0.92 : 1);
  const diamond = abs((x % 12) - 6) + abs(floor((y - 20) / 2)) * 2;
  const contrast = band && (y === 11 || y === 29 || diamond === 4 || diamond === 5);
  return [shade, contrast];
}

export function paintWinter(spec, surfaces, maps) {
  const trapper = spec.style === "raccoon";
  for (const [i, { rgba }] of surfaces.entries()) {
    const band = i === 1;
    const map = maps.get(band ? "garment.hat.band" : "garment.hat");
    for (const at of map.at) {
      const x = ((at % map.size) + 0.5) / map.size,
        y = (floor(at / map.size) + 0.5) / map.size;
      const tail = band && trapper && y > tailUV[1];
      const [left, top, width, height] = band && trapper ? (tail ? tailUV : peltUV) : clothUV;
      const u = (x - left) / width,
        v = (y - top) / height;
      let shade, contrast;
      if (spec.style === "watch") [shade, contrast] = stitches(u, v, band);
      else if (band || trapper) shade = pelt(u, v, tail, !band);
      else shade = cos(6 * u * turn) > 0.994 ? 0.65 : 1;
      for (let k = 0; k < 3; k++) {
        const j = 4 * at + k;
        const color = contrast ? rgba[j] * 0.23 + [156, 127, 80][k] : rgba[j];
        rgba[j] = min(255, Math.round(color * shade));
      }
    }
  }
}
