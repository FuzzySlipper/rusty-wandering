// Grow small overlapping tufts directly on the speaking surface. Each root
// interpolates a triangle's four facial targets, including the moving chin.
// All linear dimensions are metres in the MetaHuman bind pose.
import { BufferAttribute, BufferGeometry, Vector3 } from "three";
import { bind, joint } from "./part.js";

const up = new Vector3(0, 1, 0);
const smooth = (a, b, x) => {
  const t = Math.min(1, Math.max(0, (x - a) / (b - a)));
  return t * t * (3 - 2 * t);
};

export function whiskers(rig, profile, style, brush) {
  const { doc } = rig;
  const faceNode = doc.nodes.find((n) => n.name === "Character");
  const mesh = doc.meshes[faceNode.mesh];
  const primitive = mesh.primitives[0];
  const xyz = rig.read(primitive.attributes.POSITION);
  const normals = rig.read(primitive.attributes.NORMAL);
  const triangles = rig.read(primitive.indices);
  const speech = primitive.targets.map((t) => rig.read(t.POSITION));
  const deltas = speech.map(() => []);
  const positions = [],
    directions = [],
    uv = [],
    indices = [],
    colors = [];
  const full = style === "full",
    sides = style === "whiskers";
  const { mouthY, chinY, upperLipY, eyes, seed, tint, silver } = profile;
  // Reserve the highlights in the material factor. Scaling both terms
  // by powers of two keeps the painted product intact and COLOR_0 in [0,1].
  const range = profile.sheen ? 4 : 2;
  let state = seed;
  function rand() {
    state = (Math.imul(state, 1664525) + 1013904223) >>> 0;
    return state / 4294967296;
  }

  function tuft(p, normal, movement, lip, coverage) {
    const x = Math.abs(p.x),
      side = Math.sign(p.x);
    const corner = smooth(0.007, 0.032, x);
    const chin = 1 - smooth(0.018, 0.067, x);
    const lower = 1 - smooth(chinY, mouthY, p.y);
    const accent = rand() < 0.27;
    const width = (accent ? 0.00152 : 0.0035) * (0.65 + rand() * 0.65) * (lip ? 0.77 : 1);
    const amount = (0.73 + rand() * 0.42) * (0.55 + coverage * 0.45);
    const length =
      amount *
      (lip
        ? 0.0064 + 0.003 * corner
        : sides
          ? 0.015
          : full
            ? 0.017 + 0.019 * chin * lower
            : 0.008 + 0.005 * chin * lower);
    const thickness = (lip ? 0.0045 : full ? 0.012 : 0.006) * (0.58 + rand() * 0.49);
    const tx = lip ? side * (0.55 + 0.55 * corner) : -p.x * (sides ? 1 : 3.6);
    const travel = new Vector3(tx + (rand() - 0.5) * 0.32, -1, lip ? 0.06 : 0.16);
    const across = normal.clone().cross(travel).normalize();
    if (across.lengthSq() < 0.01) across.crossVectors(normal, up).normalize();
    const tone = (rand() < silver ? 1.85 : 0.55 + rand() * 0.7) * (accent ? 1.23 : 0.92);
    const u = rand(),
      v = rand();
    const base = positions.length / 3;
    for (const t of [0, 0.48, 1]) {
      const depth = -0.0011 + thickness * (1 - (1 - t) ** 3) + (accent ? 0.001 * t : 0);
      const centre = p
        .clone()
        .addScaledVector(normal, depth)
        .addScaledVector(travel, t * length);
      const catches = profile.sheen && accent && t > 0 ? 1.48 : 1;
      const light = Math.min(
        profile.sheen ? 2.15 : 1.7,
        tone * catches * (t === 0 ? 0.47 : t === 1 ? 0.88 : 1.03)
      );
      for (const sign of [-1, 1]) {
        const point = centre.clone().addScaledVector(across, sign * width * (t === 1 ? 0.1 : 1));
        positions.push(...point.toArray());
        directions.push(
          ...normal
            .clone()
            .addScaledVector(across, sign * 0.24)
            .normalize()
            .toArray()
        );
        uv.push(u + sign * 0.049, v + 0.56 * t);
        const value = light / range;
        colors.push(value, value, value);
        for (let k = 0; k < movement.length; k++) deltas[k].push(...movement[k].toArray());
      }
    }
    for (let i = base; i < base + 4; i += 2) indices.push(i, i + 2, i + 1, i + 2, i + 3, i + 1);
  }

  // Sample by skin area so the dense lip topology does not grow more hair
  // than the cheeks. Keep the lip opening and the lower edge of the nose clear.
  for (let i = 0; i < triangles.length; i += 3) {
    const a = triangles[i] * 3,
      b = triangles[i + 1] * 3,
      c = triangles[i + 2] * 3;
    if (xyz[a + 1] < chinY - 0.026 || xyz[a + 1] > eyes - 0.005 || xyz[a + 2] < 0) continue;
    const va = new Vector3().fromArray(xyz, a);
    const ab = new Vector3().fromArray(xyz, b).sub(va);
    const ac = new Vector3().fromArray(xyz, c).sub(va);
    const area = ab.clone().cross(ac).length() * 0.5;
    const samples = Math.floor(
      area * (Math.abs(xyz[a + 1] - mouthY - 0.008) < 0.013 && Math.abs(xyz[a]) < 0.034 ? 290000 : 88000) +
        rand()
    );
    for (let j = 0; j < samples; j++) {
      const r = Math.sqrt(rand()),
        s = rand() * r;
      const at = (data) =>
        new Vector3()
          .fromArray(data, a)
          .multiplyScalar(1 - r)
          .addScaledVector(new Vector3().fromArray(data, b), r - s)
          .addScaledVector(new Vector3().fromArray(data, c), s);
      const p = at(xyz),
        n = at(normals).normalize(),
        x = Math.abs(p.x);
      const h = p.y - mouthY;
      if (n.y > 0.6 || n.z < -0.34 || p.z < 0.019 || x > 0.078 || p.y < chinY - 0.004) continue;
      const lip =
        x < 0.032 &&
        p.z < profile.lipDepth &&
        h > 0.006 - 0.004 * smooth(0.012, 0.031, x) &&
        h < Math.min(0.015, upperLipY - mouthY + 0.006) - 0.007 * smooth(0.008, 0.034, x) &&
        p.z > 0.092 &&
        n.z > 0.55;
      if (lip && !sides) {
        tuft(p, n, speech.map(at), true, 1);
        continue;
      }
      if (style === "moustache") continue;
      const cheek = smooth(0.02, 0.069, x);
      const line = -0.016 + 0.017 * smooth(0.018, 0.036, x) + 0.017 * cheek + 0.04 * smooth(0.054, 0.071, x);
      const blend = smooth(0, 0.009, line - h + (rand() - 0.5) * 0.006);
      if (
        blend < rand() ||
        p.z < 0.062 - 0.043 * cheek ||
        (sides && x < 0.054 - 0.007 * smooth(-0.032, 0.02, h))
      )
        continue;
      tuft(p, n, speech.map(at), false, blend);
    }
  }
  const shape = new BufferGeometry();
  const attr = (array, size = 3) => new BufferAttribute(Float32Array.from(array), size);
  shape.setAttribute("position", attr(positions));
  shape.setAttribute("normal", attr(directions));
  shape.setAttribute("uv", attr(uv, 2));
  shape.setAttribute("color", attr(colors));
  shape.setIndex(indices);
  shape.morphAttributes.position = deltas.map((data, i) => {
    const a = attr(data);
    a.name = mesh.extras.targetNames[i];
    return a;
  });
  bind(shape, joint(rig, "head"));
  return {
    shape,
    picture: { bytes: brush, mimeType: "image/png" },
    material: {
      name: style,
      doubleSided: true,
      pbrMetallicRoughness: {
        baseColorFactor: [...tint.map((c) => c * range), 1],
        roughnessFactor: 0.92,
        metallicFactor: 0,
        baseColorTexture: { index: 0 },
      },
    },
  };
}
