// Hat panels use independent UV islands on the same sheets as the Studio
// hatter. Points are metres in bind space, with +Z looking forward.
import { weldedNormals } from "@studio/cloth/geometry";
import { bandHeight, ease, lerp } from "@studio/kernel/skull";
import { hatRoom } from "@studio/kernel/hatter";

const { sin, cos, PI, abs, hypot } = Math;

export class Sheet {
  positions = [];
  uvs = [];
  indices = [];
  colors = [];

  panel(columns, rows, [x, y, width, height], at, reverse = false) {
    const start = this.positions.length / 3;
    for (let j = 0; j <= rows; j++)
      for (let i = 0; i <= columns; i++) {
        const u = i / columns,
          v = j / rows;
        const [px, py, pz, shade = 1] = at(u, v);
        this.positions.push(px, py, pz);
        this.uvs.push(x + u * width, y + v * height);
        this.colors.push(shade, shade, shade);
        if (!i || !j) continue;
        const end = start + j * (columns + 1) + i,
          a = end - columns - 2;
        if (reverse) this.indices.push(a, end, a + 1, a, end - 1, end);
        else this.indices.push(a, a + 1, end, a, end, end - 1);
      }
  }

  part(name, tint) {
    const positions = Float32Array.from(this.positions),
      indices = Uint32Array.from(this.indices);
    return {
      name,
      tint,
      positions,
      indices,
      normals: weldedNormals(positions, indices),
      uvs: Float32Array.from(this.uvs),
      colors: Float32Array.from(this.colors),
    };
  }
}

// Keep the opening over the combed hair. The rear is deeper on a bun;
// the open lower edge sits above a plait or the fall of loose hair.
function bonnetMeasures(skull, hair, raised) {
  const { size, eyeY } = skull;
  const seam = skull.centre[2] + 0.012 * size;
  const bottom = eyeY - 0.046 * size;
  const middle = eyeY + 0.016 * size;
  let top = eyeY + skull.high,
    width = skull.half[0],
    depth = skull.half[2];
  const locks = hair.filter((p) => p[1] > bottom - 0.018 * size);
  for (const [x, y, z] of locks) {
    top = Math.max(top, y);
    width = Math.max(width, abs(x));
    depth = Math.max(depth, seam - z);
  }
  top += 0.012 * size;
  width += 0.008 * size;
  depth += 0.011 * size;
  const radius = (h) => (h >= 0 ? Math.sqrt(1 - h * h) : 1 - 0.12 * h * h);
  // A knot high on the head needs extra depth near the top of the back
  // panel. Leave the face opening and the gathers at the nape alone.
  const backRadius = (h) => (raised && h > 0 ? Math.pow(1 - h ** 3, 1 / 3) : radius(h));
  // Account for diagonal locks as well as the widest lock. Spread
  // clearance around the panel instead of tracing each individual curl.
  let room = 1;
  for (const [x, y, z] of locks) {
    const local = (y - middle) / (top - middle);
    const r = hypot(x / width, Math.max(0, seam - z) / depth * (radius(local) / backRadius(local)));
    room = Math.max(room, (r + 0.032) / radius(local));
  }
  return { seam, bottom, middle, top, width: width * room, depth: depth * room, radius, backRadius };
}

export function bonnet(skull, locks, spec) {
  const { seam, bottom, middle, top, width, depth, radius, backRadius } = bonnetMeasures(skull, locks, spec.raised);
  const s = skull.size,
    sun = spec.style === "sun";
  const fabric = new Sheet(),
    ribbon = new Sheet(),
    trim = new Sheet();
  const base = Math.asin((bottom - middle) / (top - middle));
  const arc = PI / 2 - base;
  const gathers = sun ? 13 : 10;
  // The sides of the gathered back meet the shade on the same arch.
  function back(u, v, lift = 0) {
    const a = u * PI,
      phi = lerp(base, PI / 2, v),
      h = sin(phi),
      r = radius(h);
    const fullness = sin(a) ** 0.65;
    const ripple = sin(gathers * 2 * a + 0.58 * sin(5 * v)) + 0.29 * cos(2 * gathers * 2 * a - 3 * v);
    const swell =
      fullness *
      r *
      ((sun ? 0.012 : 0.004) * sin(PI * v) + (0.002 + 0.006 * ease(0.5, 0.03, v)) * (1 + ripple * 0.8)) *
      s;
    const tuck = 1 - 0.026 * Math.exp(-((v - 0.11) ** 2) / 0.002);
    const add = swell + lift * s;
    return [
      (width * r * tuck + add) * cos(a),
      middle + (top - middle) * h,
      seam - (depth * backRadius(h) * tuck + add) * sin(a),
      0.91 + 0.067 * ripple * fullness,
    ];
  }
  fabric.panel(52, 15, [0.014, 0.015, 0.972, 0.417], back);
  // The poke cups the temples. The sunbonnet fans out with a softly
  // corrugated lip. A return along the front edge gives the cloth thickness.
  function hood(u, v, lift = 0) {
    const angle = (2 * u - 1) * arc,
      h = cos(angle);
    const side = Math.sign(angle),
      r = radius(h);
    const row = 1 - abs(2 * u - 1);
    const tuck = 1 - 0.026 * Math.exp(-((row - 0.11) ** 2) / 0.002);
    const rise = ease(-0.65, 0.98, h);
    const flute = sun ? 0.0038 * sin(2 * PI * 9 * u) * v * v : 0;
    const open = lift + v * (sun ? 0.02 : 0.008) + flute;
    const bill = spec.brim * (0.21 + 0.79 * rise);
    return [
      side * (width * r * tuck + s * open * sin(abs(angle))),
      middle +
        (top - middle) * h +
        s * (open * Math.max(h, 0) - (sun ? 0.033 : 0.012) * v * v * rise + 0.009 * v * (1 - rise)),
      seam + v * bill * s,
      0.87 + 0.13 * v,
    ];
  }
  fabric.panel(30, 6, [0.015, 0.46, 0.97, 0.34], hood, true);
  ribbon.panel(30, 3, [0.015, 0.015, 0.97, 0.17], (u, v) => hood(u, 0.012 + v * 0.204, 0.002), true);
  trim.panel(30, 1, [0, 0, 1, 0.2], (u, v) => hood(u, 0.963 + 0.037 * v, 0.001), true);
  trim.panel(30, 1, [0, 0.2, 1, 0.2], (u, v) => hood(u, 1, 0.001 - 0.004 * v), true);
  trim.panel(30, 1, [0, 0.4, 1, 0.2], (u, v) => hood(u, 0.96 + 0.04 * v, -0.003));
  // Seam binding at the base of the gathers and a short pleated fall.
  ribbon.panel(52, 1, [0.015, 0.207, 0.97, 0.087], (u, v) => back(u, 0.067 + 0.058 * v, 0.0026));
  fabric.panel(
    52,
    2,
    [0.015, 0.83, 0.97, 0.15],
    (u, v) => {
      const [x, y, z] = back(u, 0);
      const wave = sin(2 * PI * gathers * u);
      const side = sin(PI * u);
      const hem = v * s * (0.009 + 0.005 * side + 0.002 * wave);
      return [x + hem * cos(PI * u), y - hem, z - hem * side, 0.79 + 0.19 * v];
    },
    true
  );
  // Bow on the left side of the band, with a pair of notched tails.
  const [bx, by, bz] = hood(0.87, 0.125, 0.002);
  bow(ribbon, s, bx, by, bz);
  return [fabric.part("garment.hat"), ribbon.part("garment.hat.band"), trim.part("binding", spec.trim)];
}

function bow(sheet, s, x, y, z) {
  for (const side of [-1, 1]) {
    const col = side === 1 ? 0.51 : 0.01;
    sheet.panel(
      7,
      3,
      [col, 0.33, 0.47, 0.24],
      (u, v) => {
        const w = (v * 2 - 1) * (0.006 + 0.012 * u);
        const b = 0.017 * sin(PI * u) ** 0.72;
        return [
          x + s * (0.008 + b + 0.003 * cos(2 * PI * v)),
          y + s * (w + u * 0.01 * side),
          z + s * side * (0.004 + 0.035 * u),
        ];
      },
      side < 0
    );
    sheet.panel(
      6,
      3,
      [col, 0.6, 0.47, 0.23],
      (u, v) => {
        const len = 0.053 + (side < 0 ? 0.008 : 0) - 0.009 * (1 - abs(2 * v - 1));
        return [
          x + s * (0.008 + 0.005 * sin(u * 5 + 4 * v) - 0.004 * u),
          y - s * u * len,
          z + s * ((v - 0.5) * 0.022 + side * 0.024 * u - 0.011 * u * u),
        ];
      },
      true
    );
  }
  sheet.panel(
    8,
    2,
    [0.02, 0.86, 0.28, 0.12],
    (u, v) => [
      x + s * (0.01 + 0.009 * cos(2 * PI * u)),
      y + s * (v - 0.5) * 0.018,
      z + s * 0.008 * sin(2 * PI * u),
    ],
    true
  );
}

// The peaked caps share the bowler's close band. Use the same dimensions
// when pressing the hair and shaping the cap.
export const capSeat = (skull) => hatRoom(skull, { style: "bowler" });

export function capBand(skull) {
  const s = skull.size,
    c = skull.centre;

  const seat = capSeat(skull);

  // Sample the brow at the sloping band, using the same room and
  // centre as the pressed hairstyle. Keep a smooth tape around it.
  const count = 48,
    ring = [];
  for (let i = 0; i < count; i++) {
    const a = (i * 2 * PI) / count;
    let r = skull.half[0];
    for (let j = 0; j < 7; j++) {
      const x = r * sin(a),
        z = r * cos(a);
      const y = bandHeight(skull, seat, c[2] + z) - c[1],
        len = hypot(x, y, z);
      r *= skull.radius([x / len, y / len, z / len]) / len;
    }
    ring.push(r + seat.room + 0.002 * s);
  }
  const around = (a, up, extra = 0, ratio = 1) => {
    const k = ((a / (PI * 2) + 2) % 1) * count,
      i = Math.floor(k);
    const r = lerp(ring[i], ring[(i + 1) % count], k - i);
    const wide = r * ratio + extra * s;
    return [wide * sin(a), bandHeight(skull, seat, c[2] + r * cos(a)) + up * s, c[2] + wide * cos(a)];
  };
  return { count, around };
}
export function cap(skull, spec) {
  const s = skull.size,
    marine = spec.style === "mariner";
  const { count, around } = capBand(skull);
  const fabric = new Sheet(),
    band = new Sheet(),
    leather = new Sheet(),
    brass = new Sheet();
  // The sailor's cap has an overhanging, folded crown. The kepi rises
  // towards the back and falls forward to a piped front seam.
  const shako = spec.style === "shako",
    flat = spec.style === "sailor-flat";
  const rows = shako
    ? [
        [0, 1],
        [0.028, 1.02],
        [0.09, 1.066],
        [0.128, 1.09],
        [0.138, 1.085],
        [0.141, 1.045],
        [0.14, 0.6],
        [0.14, 0],
      ]
    : flat
      ? [
          [0, 1],
          [0.027, 1.02],
          [0.071, 1.05],
          [0.077, 1.03],
          [0.08, 0.92],
          [0.079, 0.62],
          [0.078, 0],
        ]
      : marine
        ? [
            [0, 1],
            [0.033, 1.01],
            [0.044, 1.045],
            [0.055, 1.235],
            [0.064, 1.27],
            [0.074, 1.215],
            [0.08, 0.98],
            [0.084, 0.67],
            [0.087, 0.34],
            [0.089, 0],
          ]
        : [
            [0, 1],
            [0.03, 1.01],
            [0.052, 0.98],
            [0.09, 0.93],
            [0.099, 0.91],
            [0.103, 0.89],
            [0.104, 0.83],
            [0.103, 0.54],
            [0.104, 0.29],
            [0.105, 0],
          ];
  function crown(u, v) {
    const a = u * 2 * PI,
      [h, r] = rows[Math.round(v * (rows.length - 1))];
    const sag = shako || flat ? 0 : marine ? 0.006 * sin(a + 0.5) + 0.004 * cos(3 * a + 1) : -0.022 * cos(a);
    const top = ease(0.033, 0.082, h);
    const q = around(a, h + sag * top * r, 0, r);
    q[1] = lerp(q[1], skull.eyeY + (h + 0.046) * s, 1 - r);
    q[2] += s * top * (marine ? 0.006 : shako || flat ? 0 : 0.018);
    return q;
  }
  fabric.panel(count, rows.length - 1, [0.015, 0.015, 0.97, 0.72], crown);
  const peak = (u, v, drop = 0) => {
    if (flat) return around(u * 2 * PI, drop + 0.006 * v * v, spec.brim * v);
    const a = (u * 2 - 1) * 1.24,
      tip = Math.max(0.018, cos((u - 0.5) * PI)) ** 0.66;
    return around(a, drop - v * tip * spec.drop - 0.005 * v * v, -0.002 + (spec.brim * tip + 0.002) * v);
  };
  leather.panel(32, 5, [0, 0, 1, 0.4], peak, true);
  leather.panel(32, 5, [0, 0.4, 1, 0.4], (u, v) => peak(u, v, -0.003));
  leather.panel(32, 1, [0, 0.8, 1, 0.1], (u, v) => peak(u, 1, -0.003 * v), true);
  band.panel(count, 2, [0.015, 0.015, 0.97, 0.175], (u, v) => around(u * 2 * PI, 0.001 + 0.032 * v, 0.002));
  const piping = (height, width, proud) =>
    brass.panel(count, 1, [0, 0, 1, 0.2], (u, v) => around(u * 2 * PI, height + width * v, proud));
  piping(0.029, 0.002, 0.0028);
  if (marine) piping(0.023, 0.0015, 0.0029);
  band.panel(26, 2, [0.015, 0.25, 0.97, 0.12], (u, v) =>
    around((u * 2 - 1) * 1.39, 0.004 + 0.01 * (u * 2 - 1) ** 2 + 0.006 * v, 0.005)
  );
  for (const side of [-1, 1]) {
    const angle = side * 1.37;
    brass.panel(14, 3, [0, 0.3, 1, 0.5], (u, v) => {
      const r = 0.006 * cos((v * PI) / 2);
      return around(
        angle + r * cos(u * 2 * PI) * 10,
        0.017 + r * sin(u * 2 * PI),
        0.005 + 0.003 * sin((v * PI) / 2)
      );
    });
  }
  const details = [];
  if (shako) {
    // A cord around the leather crown, two shallow swags and the oval
    // brass plate. Both shakos use the same block as the forage cap.
    brass.panel(count, 1, [0, 0, 1, 0.2], (u, v) => around(u * 2 * PI, 0.123 + 0.007 * v, 0.002, 1.09));
    for (const lift of [0.041, 0.05])
      brass.panel(36, 1, [0, 0, 1, 0.2], (u, v) => {
        const t = u * 2 - 1;
        return around(1.45 * t, lift + 0.038 * t * t + v * 0.004, 0.006, 1.04 + 0.03 * t * t);
      });
    brass.panel(24, 5, [0, 0, 1, 1], (u, v) =>
      around(
        0.185 * cos(2 * PI * u) * (1 - v),
        0.084 + 0.023 * sin(2 * PI * u) * (1 - v),
        0.009 + 0.007 * v,
        1.065
      )
    );
    const tuft = new Sheet();
    tuft.panel(20, 10, [0, 0, 1, 1], (u, v) => {
      const a = 2 * PI * u,
        b = PI * v;
      const r = 0.021 * (1 + 0.07 * sin(9 * a + 2 * b)) * sin(b);
      return around(0.16 * cos(a) * sin(b), 0.15 - 0.029 * cos(b), 0.004 + r * sin(a), 1.06);
    });
    details.push(tuft.part("wool tuft", spec.tuft));
  }
  return [
    fabric.part("garment.hat"),
    band.part("garment.hat.band"),
    leather.part("peak", spec.peak),
    brass.part("brass", spec.trim),
    ...details,
  ];
}
