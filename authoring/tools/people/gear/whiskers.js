// A painted foundation follows the skin, with locks combed over it.
// Layout is in face-tile units. Lift and fall are measured in metres.
import { BufferAttribute, BufferGeometry, Vector3 } from "three";
import { bind, joint } from "./part.js";

const clamp = (x) => Math.max(0, Math.min(1, x));
export function smooth(a, b, x) {
  const t = clamp((x - a) / (b - a));
  return t * t * (3 - 2 * t);
}
function curve(points, x) {
  for (let i = 1; i < points.length; i++) {
    const [a, start] = points[i - 1],
      [b, end] = points[i];
    if (x <= b) return start + (end - start) * clamp((x - a) / (b - a));
  }
  return points.at(-1)[1];
}

// Top edge on the lower lip, corners, cheeks and temples. The return
// edge follows the underside of the jaw back to the front of the ear.
const cheek = [
  [0, 638],
  [16, 640],
  [36, 654],
  [51, 655],
  [72, 641],
  [90, 609],
  [100, 577],
  [119, 576],
  [148, 580],
  [193, 566],
  [228, 531],
  [252, 483],
  [269, 421],
  [279, 374],
  [295, 358],
  [306, 385],
  [314, 458],
];
const jaw = [
  [0, 742],
  [68, 745],
  [154, 737],
  [210, 720],
  [254, 693],
  [288, 662],
  [309, 620],
  [314, 530],
];
const curtain = [
  [0, 665],
  [66, 662],
  [125, 637],
  [195, 595],
  [222, 568],
  [253, 474],
  [274, 393],
];
const sideburn = [
  [202, 604],
  [214, 580],
  [230, 549],
  [244, 511],
  [258, 459],
  [274, 393],
  [287, 363],
];
const chops = [
  [106, 620],
  [117, 604],
  [153, 583],
  [194, 555],
  [226, 517],
  [256, 448],
  [280, 370],
];
const point = [
  [0, 636],
  [18, 641],
  [38, 648],
  [59, 653],
  [78, 658],
  [92, 663],
  [110, 671],
];

export function outline(style, x) {
  let top = curve(cheek, x),
    bottom = curve(jaw, x);
  if (style === "whiskers") {
    top = Math.max(top, curve(sideburn, x));
    bottom = Math.min(
      bottom,
      curve(
        [
          [202, 607],
          [211, 624],
          [229, 633],
          [264, 608],
          [298, 563],
          [314, 514],
        ],
        x
      )
    );
  } else if (style === "mutton-chops") {
    top = x < 278 ? curve(chops, x) : top;
    bottom = Math.min(
      bottom,
      curve(
        [
          [106, 622],
          [122, 650],
          [171, 680],
          [230, 694],
          [300, 666],
        ],
        x
      )
    );
  } else if (style === "chin-curtain") {
    top = Math.max(top, curve(curtain, x));
  } else if (style === "van-dyke") {
    top = curve(point, x);
    bottom = curve(
      [
        [0, 733],
        [48, 721],
        [76, 701],
        [93, 689],
        [110, 674],
      ],
      x
    );
  }
  return [top, bottom];
}

export function whiskers(rig, profile, style, brush, face) {
  // A misspelled cut would otherwise produce an ordinary beard with the
  // wrong name, silently replacing a distinct style in the wardrobe.
  if (
    ![
      "trim",
      "full",
      "whiskers",
      "moustache",
      "van-dyke",
      "swept",
      "mutton-chops",
      "chin-curtain",
      "long",
      "bushy",
      "stubble",
    ].includes(style)
  )
    throw Error("Unknown beard style: " + style);
  let state = profile.seed;
  function rand() {
    state = (Math.imul(state, 1664525) + 1013904223) >>> 0;
    return state / 4294967296;
  }
  const long = style === "long",
    grown = long || style === "bushy";
  const full = style === "full" || grown,
    pointed = style === "van-dyke";
  const broad = style === "mutton-chops",
    narrow = style === "whiskers";
  const curtain = style === "chin-curtain",
    swept = style === "swept";
  const single = style === "moustache" || swept;
  const start = narrow ? 202 : broad ? 106 : 0;
  const end = pointed ? 110 : 314;
  const positions = [],
    normals = [],
    colors = [],
    uv = [],
    indices = [];
  const deltas = face.targets.map(() => []);
  const phase = rand() * 6.28;
  const wave = (x, y) => Math.sin(x * 0.13 + y * 0.043 + phase) * 0.62 + Math.cos(x * 0.38 - y * 0.06) * 0.38;
  function moustache(x, t) {
    // The seam and the under-nose crease have stable UVs. The vertical
    // distance between them varies, and a deep lip can bulge in front of
    // the philtrum. Drape the hairs in 3D between the two landmarks.
    const a = Math.abs(x),
      edge = smooth(55, 111, a);
    const corner = smooth(16, 95, a),
      cleft = 1 - smooth(0, 17, a);
    const lip = face.sample(x, 575);
    const root = face.sample(x, 525 + corner * 12);
    const hem = lip.skin.y + 0.0041 + 0.0008 * cleft - 0.0055 * corner;
    const thickness = Math.min(0.014, (root.skin.y - hem) * 0.89) * (1 - 0.54 * edge - 0.33 * cleft);
    const ceiling = hem + thickness;
    const height = ceiling - t * thickness;
    // Follow the surface down to the vermilion edge, then hang the last
    // few millimetres in front of the lip instead of curving into it.
    let first = 523,
      last = 562;
    for (let i = 0; i < 6; i++) {
      const mid = (first + last) / 2;
      if (face.sample(x, mid).skin.y > height) first = mid;
      else last = mid;
    }
    const y = (first + last) / 2;
    const data = face.sample(x, y);
    const p = new Vector3().copy(data.skin);
    const n = new Vector3().copy(data.normal).normalize();
    n.y = 0.22 - 0.4 * t;
    n.normalize();
    const rim = face.sample(x, 554);
    const slope = Math.max(0, rim.skin.z - p.z);
    const fan = (single || pointed ? 0.0068 : 0.0053) * (1 - 0.55 * edge - 0.29 * cleft);
    const lift = 0.00075 + fan * Math.sin(t * 2.42);
    p.y = height + (swept ? 0.007 : single ? -0.0015 : -0.004) * edge * edge;
    p.z += slope * smooth(0, 0.78, t) + lift;
    p.x += Math.sign(x) * ((swept ? 0.009 : 0.001) * edge + 0.001 * t);
    return { motion: data.motion, normal: n, p, y, lipY: lip.skin.y };
  }
  function foundation(x, t, lip) {
    if (lip) return moustache(x, t);
    const a = Math.abs(x),
      sign = Math.sign(x);

    const [top, bottom] = outline(style, a);
    const lead = style === "trim" ? 10 * smooth(106, 145, a) * (1 - smooth(200, 261, a)) : 0;
    const edge = 2.9 * wave(x, top) + lead;
    const y = top + (bottom - top) * t + edge * (1 - t) * smooth(5, 32, bottom - top);
    const crown = smooth(388, 551, y);
    const rim =
      smooth(0, 27, y - top) *
      smooth(0, 32, bottom - y) *
      smooth(end, end - 28, a) *
      (start ? smooth(start, start + 20, a) : 1);
    const centre = 1 - smooth(27, 204, a);
    const low = smooth(548, 700, y);
    const bulk = full ? 0.014 : pointed ? 0.012 : broad ? 0.013 : curtain ? 0.01 : 0.005;
    const length = full
      ? 0.011 + 0.01 * centre
      : pointed
        ? 0.031 * (1 - a / end)
        : broad
          ? 0.015
          : curtain
            ? 0.013
            : 0.004;
    const lift = 0.00025 + rim * (0.0016 + bulk * crown * (0.35 + 0.65 * low));
    const fall = rim * length * low * low;
    const sweep = (broad ? -0.004 : -0.002) * sign * rim * low;
    const data = face.sample(x, y);
    const n = new Vector3().copy(data.normal).normalize();
    // The longer hair hangs with gravity instead of turning in under the chin.
    n.y *= 0.72;
    n.normalize();
    const p = new Vector3().copy(data.skin).addScaledVector(n, lift);
    p.x += sweep;
    p.y -= fall;
    if (grown) {
      // Grow from the existing chin, leaving the cheeks and lip line seated.
      // The second contour gathers to a point or spreads round the jaw.
      const mantle = rim * smooth(582, 686, y) * (1 - smooth(205, 302, a));
      const front = 1 - smooth(35, 235, a);
      const flow = wave(x, y * 0.33);
      const tail = long ? 0.025 + 0.035 * front : 0.032 - 0.016 * front;
      p.y -= mantle * (tail + 0.004 * flow);
      p.x += mantle * (long ? -0.09 * p.x : 0.011 * sign * (1 - centre));
      p.z += mantle * (0.006 + 0.01 * front + 0.003 * flow);
      n.y *= 1 - mantle * 0.85;
      n.normalize();
    }
    return { motion: data.motion, normal: n, p, y };
  }

  // Leave headroom for the warm highlights in the vertex paint.
  const range = 2;
  function vertex(at, p, n, u, v, light, silver) {
    positions.push(...p.toArray());
    normals.push(...n.toArray());
    uv.push(u, v);
    const value = Math.min(light / range, 1);
    colors.push(value, value * (silver ? 1 : 0.98), value * (silver ? 1 : 0.94));
    at.motion.forEach((delta, i) => deltas[i].push(delta.x, delta.y, delta.z));
  }

  function quad(a, b, c, d) {
    indices.push(a, c, b, b, c, d);
  }
  // A continuous layer of brushed colour prevents gaps at town distance.
  // The overlapping tapered locks give the grain depth at portrait distance.
  function sheet(left, right, lip) {
    const cols = Math.ceil((right - left) / (lip ? 5 : 8));
    const rows = lip ? 5 : grown ? 19 : 13;
    for (let j = 0; j <= rows; j++) {
      for (let i = 0; i <= cols; i++) {
        const x = left + ((right - left) * i) / cols,
          t = j / rows;
        const at = foundation(x, t, lip);
        const base = positions.length / 3;
        const light = 0.6 + 0.09 * wave(x, at.y) + 0.11 * profile.silver;
        vertex(at, at.p, at.normal, 0.5 + x / 310, lip ? t * 0.31 : at.y / 380, light, false);
        if (i < cols && j < rows) quad(base, base + 1, base + cols + 1, base + cols + 2);
      }
    }
  }

  function lock(x, t, lip) {
    const at = foundation(x, t, lip),
      { p, normal: n, y } = at;
    const a = Math.abs(x),
      side = Math.sign(x),
      fringe = rand() < 0.28;
    const chin = 1 - smooth(0, 140, a),
      bottom = smooth(590, 710, y);
    const flow = wave(x, y);
    const width = (lip ? 0.0024 : grown ? 0.0051 : 0.0039) * (fringe ? 0.36 : 1) * (0.72 + rand() * 0.54);
    const bulk = full || pointed || broad || curtain;
    const length =
      (lip
        ? 0.0038 + 0.005 * smooth(0, 65, a)
        : (bulk ? 0.022 : 0.012) +
          (full || pointed ? 0.007 * bottom * chin : 0) +
          (grown ? (long ? 0.022 : 0.009) * bottom : 0)) *
      (0.63 + 0.53 * rand()) *
      (0.88 + flow * 0.21);
    const move = lip
      ? new Vector3(
          side * (0.74 + smooth(0, 48, a) * 1.24),
          -1 + smooth(56, 108, a) * (swept ? 1.9 : 0.23),
          -0.2
        )
      : new Vector3(-side * (broad ? 0.44 : 0.28) * (1 - chin) + 0.19 * flow, -1, 0.16 + 0.16 * flow);
    if (grown && !lip) {
      move.x += side * bottom * (long ? -0.12 : 0.08) * (1 - chin);
      move.z -= 0.11 * bottom;
    }
    move.normalize();
    const across = n.clone().cross(move).normalize();
    const offset = 0.001 + rand() * (lip ? 0.00235 : 0.0038);
    const silver = rand() < profile.silver;
    const sheen = profile.sheen ? 1.18 : 1;
    const tone = (0.96 + rand() * 0.33 + 0.2 * flow) * (silver ? 1.41 : 1) * (fringe ? 1.34 * sheen : 1);
    const u = rand(),
      v = rand() * 0.28,
      base = positions.length / 3;
    for (const h of [0, 0.47, 1]) {
      const height = -0.00025 + offset * Math.sin(h * 2.5) * (grown && !lip ? 1.8 : 1);
      const c = p
        .clone()
        .addScaledVector(n, height)
        .addScaledVector(move, h * length);
      if (!lip && t < 0.13) c.addScaledVector(move, -(1 - h) * 0.004 * clamp((a - 96) / 28));
      if (lip && a < 15) c.x += side * 0.0014 * (1 - h) * (1 - a / 15);
      c.addScaledVector(across, 0.08 * flow * length * Math.sin(h * Math.PI));
      const size = width * (h === 1 ? 0.08 : h === 0 ? 0.42 : 1);
      for (const sign of [-1, 1]) {
        const end = c.clone().addScaledVector(across, sign * size);
        // Leave a fine margin along the mouth opening. Tips at the
        // corners can hang lower, clear of the red of the lip.
        if (lip) end.y += smooth(75, 48, a) * Math.max(0, at.lipY + 0.001 - end.y);
        const dir = n
          .clone()
          .addScaledVector(across, sign * 0.24)
          .normalize();
        vertex(
          at,
          end,
          dir,
          u + sign * 0.01,
          v + h * 0.45,
          tone * (h === 0 ? 0.48 : h === 1 ? 0.77 : 1),
          silver
        );
      }
    }
    quad(base, base + 1, base + 2, base + 3);
    quad(base + 2, base + 3, base + 4, base + 5);
  }
  function stubble() {
    // Individual short bristles, with gaps on the cheeks and a slightly
    // heavier growth under the jaw. Leave the skin visible between them.
    for (let x = -301; x < 301; x += 6) {
      const a = Math.abs(x);
      const [top, base] = outline("trim", a);
      function fleck(y, lip) {
        const at = face.sample(x + 5 * rand(), y);
        const n = new Vector3().copy(at.normal).normalize();
        const p = new Vector3().copy(at.skin).addScaledVector(n, 0.0006);
        const v = new Vector3((lip ? 0.65 : -0.25) * Math.sign(x) + 0.45 * (rand() - 0.5), -1, 0);
        v.addScaledVector(n, 0.55 - n.dot(v)).normalize();
        const cross = n
          .clone()
          .cross(v)
          .normalize()
          .multiplyScalar(0.00046 + 0.00044 * rand());
        const tip = p.clone().addScaledVector(v, (lip ? 0.0016 : 0.0022) * (0.7 + 0.8 * rand()));
        const i = positions.length / 3,
          u = rand(),
          tone = 0.7 + 0.6 * rand();
        vertex(at, p.clone().sub(cross), n, u, 0, tone, false);
        vertex(at, p.clone().add(cross), n, u + 0.01, 0, tone, false);
        vertex(at, tip, n, u, 0.1, tone, false);
        indices.push(i, i + 2, i + 1);
      }
      for (let y = top + 7; y < base - 9; y += 7) {
        const falloff = smooth(top, top + 27, y) * smooth(base, base - 24, y);
        const density = 0.58 + 0.2 * wave(x, y) + 0.23 * smooth(155, 20, a);
        if (rand() < density * falloff) fleck(y + 6 * rand(), false);
      }
      if (a < 92) for (let y = 534; y < 552; y += 6) fleck(y + 6 * rand(), true);
    }
  }
  if (style === "stubble") {
    stubble();
  } else {
    for (const sign of [-1, 1]) {
      if (!single) {
        sheet(sign < 0 ? -end : start, sign < 0 ? -start : end, false);
        for (let u = start + 2; u < end; u += 6.7) {
          const [top, base] = outline(style, u);
          const count = Math.ceil((base - top) / 17);
          for (let i = 0; i < count; i++) lock(sign * (u + rand() * 4 - 2), (i + rand()) / count, false);
        }
      }
      if (!narrow && !broad && !curtain) {
        sheet(sign < 0 ? -111 : 0, sign < 0 ? 0 : 111, true);
        for (let u = 1; u < 111; u += 3.1)
          for (let i = 0; i < 3; i++) lock(sign * (u + rand() * 2 - 1), (i + rand()) / 3, true);
      }
    }
  }
  const shape = new BufferGeometry();
  const attr = (array, size = 3) => new BufferAttribute(Float32Array.from(array), size);
  shape.setAttribute("position", attr(positions));
  shape.setAttribute("normal", attr(normals));
  shape.setAttribute("uv", attr(uv, 2));
  shape.setAttribute("color", attr(colors));
  shape.setIndex(indices);
  shape.morphAttributes.position = deltas.map((data, i) => {
    const a = attr(data);
    a.name = face.targets[i];
    return a;
  });
  if (grown) {
    // A heavy kerchief supports the ends, while an open shirt lets them
    // hang free. The kit sets the amount of lift independently of speech.
    const lip = face.sample(0, 575).skin;
    const chin = face.sample(0, 665).skin;
    const lift = new Float32Array(positions.length);
    for (let i = 0; i < positions.length; i += 3) {
      const drop = lip.y - positions[i + 1];
      const bend = smooth(0.023, 0.112, drop);
      lift[i + 1] = bend * 0.013;
      lift[i + 2] = bend * (0.174 - chin.z - 0.013 * smooth(0.12, 0.18, drop));
    }
    const drape = new BufferAttribute(lift, 3);
    drape.name = "beard_drape";
    shape.morphAttributes.position.push(drape);
  }
  bind(shape, joint(rig, "head"));
  return {
    shape,
    picture: { bytes: brush, mimeType: "image/png" },
    material: {
      name: style,
      doubleSided: true,
      pbrMetallicRoughness: {
        baseColorFactor: [...profile.tint.map((c) => c * range), 1],
        roughnessFactor: 0.92,
        metallicFactor: 0,
        baseColorTexture: { index: 0 },
      },
    },
  };
}
