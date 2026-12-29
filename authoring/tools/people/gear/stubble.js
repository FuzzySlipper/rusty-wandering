import { decodePng, encodePng } from "@studio/skin/png";
import { outline, smooth } from "./whiskers.js";

// The light copies repack the face tile differently at each detail level.
// Fit its scale and offset using jaw vertices retained by the reducer.
function jawMapping(source, fitted) {
  const raw = source.doc.meshes[source.doc.nodes.find((n) => n.name === "Character").mesh].primitives[0];
  const face = fitted.doc.meshes.find((m) => m.name === "face").primitives[0];
  const key = (p, i) => [p[3 * i], p[3 * i + 1], p[3 * i + 2]].join(",");
  const original = source.read(raw.attributes.POSITION),
    tile = source.read(raw.attributes.TEXCOORD_0);
  const points = new Map();
  for (let i = 0; i < original.length / 3; i++) {
    const x = tile[2 * i] * 2000 - 500,
      y = tile[2 * i + 1] * 1000;
    if (Math.abs(x) < 225 && y > 580 && y < 710) points.set(key(original, i), [x, y]);
  }
  const p = fitted.read(face.attributes.POSITION),
    uv = fitted.read(face.attributes.TEXCOORD_0);
  const pairs = [];
  for (let i = 0; i < p.length / 3; i++) {
    const point = points.get(key(p, i));
    if (!point) continue;
    const [x, y] = point,
      u = uv[2 * i],
      v = uv[2 * i + 1];
    // Ignore seams shared with other islands of the atlas.
    if (Math.abs(v - y / 1000) < 0.025 && Math.abs(u - (x + 500) / 2000) < 0.015) pairs.push([x, y, u, v]);
  }
  function axis(k) {
    const mean = (f) => pairs.reduce((s, q) => s + f(q), 0) / pairs.length;
    const x = mean((q) => q[k]),
      y = mean((q) => q[k + 2]);
    const slope = mean((q) => (q[k] - x) * (q[k + 2] - y)) / mean((q) => (q[k] - x) ** 2);
    const map = (a) => y + slope * (a - x);
    // Without matching anchors we would save an unchanged or misplaced shadow.
    if (!Number.isFinite(slope) || pairs.some((q) => Math.abs(map(q[k]) - q[k + 2]) > 0.001))
      throw Error("Stubble needs a light copy made from this same Studio head");
    return map;
  }
  const texture = fitted.doc.materials[face.material].pbrMetallicRoughness.baseColorTexture.index;
  const image = fitted.doc.images[fitted.doc.textures[texture].source];
  return { u: axis(0), v: axis(1), skin: decodePng(fitted.chunk(image.bufferView)) };
}

export function paintShadow(source, fitted, profile) {
  const { u, v, skin } = jawMapping(source, fitted);
  const { channels, width, height, data } = skin;
  const px = (x) => Math.round(u(x) * width),
    py = (y) => Math.round(v(y) * height);
  let state = profile.seed;
  function rand() {
    state = (Math.imul(state, 1664525) + 1013904223) >>> 0;
    return state / 4294967296;
  }
  const phase = rand() * 2 * Math.PI;
  const pigment = profile.tint.map((a, i) => Math.round(125 * a ** 0.45 * (i === 2 ? 1.21 : 0.93)));
  function coverage(x, y) {
    const a = Math.abs(x);
    if (a < 98 && y < 570) {
      const edge = smooth(55, 95, a);
      const top = 534 + 5 * edge + 2 * Math.cos(0.12 * x);
      return (
        0.69 *
        smooth(top - 6, top + 4, y) *
        smooth(560 + edge * 4, 549 + edge * 4, y) *
        (1 - 0.68 * edge) *
        (1 - 0.4 * smooth(14, 0, a))
      );
    }
    const [t, b] = outline("trim", a);
    const top = t + 6 + 7 * Math.cos(0.07 * x + phase) + 6 * smooth(105, 200, a);
    return (
      smooth(top - 3, top + 25, y) *
      smooth(b, b - 33, y) *
      smooth(310, 278, a) *
      (0.59 + 0.34 * smooth(195, 80, a))
    );
  }
  // A cool, broken wash leaves the original painted planes of the face visible.
  const wash = [0.18, 0.14, 0.11];
  for (let y = 375; y < 750; y += 2)
    for (let x = -305; x < 305; x += 4) {
      const depth = coverage(x, y) * (0.52 + 0.65 * rand() + 0.11 * Math.sin(x * 0.23 + phase + y * 0.15));
      if (!depth) continue;
      for (let j = py(y); j < py(y + 2); j++)
        for (let i = px(x); i < px(x + 4); i++) {
          const at = channels * (j * width + i);
          for (let k = 0; k < 3; k++) data[at + k] = Math.round(data[at + k] * (1 - depth * wash[k]));
        }
    }
  // Directional flecks at the brush scale. Both resolutions share the same roots.
  const scale = width / 2048;
  for (let y = 385; y < 743; y += 5)
    for (let x = -305; x < 305; x += 8) {
      const dx = x + 6 * rand(),
        dy = y + 3 * rand(),
        f = coverage(dx, dy);
      if (rand() >= 0.96 * f) continue;
      const opacity = Math.min(0.88, (0.45 + 0.58 * rand()) * (0.3 + 0.7 * f));
      const length = Math.ceil((4 + rand() * 6) * scale);
      const thick = Math.ceil((rand() < 0.42 ? 2 : 3) * scale);
      for (let j = 0; j < length; j++)
        for (let i = 0; i < thick; i++) {
          const tilt = Math.round(j * (dy < 570 ? 0.24 : -0.16) * Math.sign(dx));
          const at = channels * ((py(dy) + j) * width + px(dx) + i + tilt);
          for (let k = 0; k < 3; k++)
            data[at + k] = Math.round(data[at + k] * (1 - opacity) + pigment[k] * opacity);
        }
    }
  return encodePng(skin);
}
