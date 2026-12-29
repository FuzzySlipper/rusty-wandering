import { createExternalBodyKernel } from "@src/kernel/external-body-kernel";
import { DEFAULT_PARAMS } from "@src/params";
import { joined } from "@study/character";
import { eyePositions } from "@study/game-rig";
import { smoothDelta } from "@study/../gnm-anatomy/geometry";
import { Vector3 } from "three";

// Adapt Character Study's joined rest mesh to Parahuman's
// existing fitted-identity controls. Work in metres, including attachments.
// No renderer transforms, new weights or changes to the shared Body Library.
export function resize(body, head, points, chin, overrides) {
  const { frame, world } = body,
    { pack } = frame;
  const rest = joined(body, head, points);
  const landmarks = Object.fromEntries(
    Object.entries(pack.landmarks).map(([k, v]) => [k, v.map((x) => x * frame.scale)]),
  );
  const at = (name) => rest.bones.find((b) => b.name === name).world.slice(12, 15);
  for (const [label, name] of Object.entries({
    shoulder: "upperarm",
    elbow: "lowerarm",
    wrist: "hand",
    hip: "thigh",
    knee: "calf",
    ankle: "foot",
    toe: "ball",
  }))
    for (const side of ["l", "r"]) landmarks[label + side.toUpperCase()] = at(name + "_" + side);
  for (const [label, name] of Object.entries({
    head: "head",
    neck: "neck_01",
    pelvis: "pelvis",
    spine: "spine_02",
    chest: "spine_05",
  }))
    landmarks[label] = at(name);
  const vertex = new Vector3(),
    inv = world.clone().invert();
  const xyz = (i) => vertex.fromArray(points, i * 3).applyMatrix4(world);
  landmarks.jaw = xyz(chin).toArray();
  landmarks.noseTip = xyz(head.anatomy.nose).toArray();
  const eyes = eyePositions(body, head, points);
  const eye = (i, spec) => ({ center: eyes[i].toArray(), radius: spec.radius * frame.scale });
  // Treat the dental mesh, eyes and face control points as extra unindexed
  // samples of the same map. Only the original skin goes into the outfit.
  const n = rest.points.length / 3,
    extra = points.length / 3;
  const basePositions = new Float32Array(rest.points.length + points.length);
  basePositions.set(rest.points);
  const regions = new Uint8Array(n + extra);
  regions.set(pack.regions);
  regions.fill(1, n);
  for (let i = 0; i < extra; i++) {
    xyz(i).toArray(basePositions, 3 * (n + i));
    if (i >= head.offset && i < head.offset + head.count) regions[n + i] = pack.regions[i - head.offset];
  }
  function extend(data, weight) {
    const result = new data.constructor((n + extra) * 8);
    result.set(data);
    if (weight) for (let i = n; i < n + extra; i++) result[8 * i] = 1;
    return result;
  }
  const kernel = createExternalBodyKernel({
    ...pack,
    fittedIdentity: true,
    macroGrid: undefined,
    targets: undefined,
    basePositions,
    regions,
    skinVerts: n + extra,
    bones: rest.bones,
    landmarks,
    skinIdx8: extend(pack.skinIdx8, false),
    skinW8: extend(pack.skinW8, true),
    eyeL: eye(0, pack.eyeL),
    eyeR: eye(1, pack.eyeR),
  });
  // These two options belong to the age study, outside the adult controls.
  const { lowerFace, youngFace, ...controls } = overrides;
  const params = { ...DEFAULT_PARAMS, ...controls };
  // Reserve the neck cut before the kernel normalises the whole figure to height.
  const neckCut = youngFace ? 0.014 : 0;
  params["frame.height"] += neckCut;
  const morph = kernel.evaluateMorph(params);
  const fitted = kernel.fitSkeleton(morph, params);
  if (lowerFace) shortenLowerFace(morph.skinPositions, n, head, chin, lowerFace);
  if (youngFace) {
    shapeFeatures(morph.skinPositions, n, head, chin, youngFace);
    softenJaw(morph.skinPositions, n, head, chin, pack.skinTri);
    shortenNeck(morph, fitted, n, head, chin, neckCut);
  }
  body.surface = { points: morph.skinPositions.slice(0, n * 3), bones: fitted.bones };
  for (let i = 0; i < extra; i++)
    vertex
      .fromArray(morph.skinPositions, 3 * (n + i))
      .applyMatrix4(inv)
      .toArray(points, 3 * i);
  // The exporter reads these for correction sockets, face marking and pattern layout.
  frame.height = morph.heightM;
  frame.scale = morph.heightM / 1.7;
  pack.landmarks = Object.fromEntries(
    Object.entries(morph.landmarks).map(([k, v]) => [k, v.map((x) => x / frame.scale)]),
  );
  pack.eyeL = { ...morph.eyeL, radius: morph.eyeL.radius / frame.scale };
  pack.eyeR = { ...morph.eyeR, radius: morph.eyeR.radius / frame.scale };
}

// Small change to the eye-to-chin distance. The eye sockets and eyes
// move together. Keep most of the slope uniform over nose and mouth,
// easing into the stationary neck below the chin and crown above.
function shortenLowerFace(v, start, head, chin, fraction) {
  const [left, right] = head.anatomy.eyes.map((e) => v[3 * (start + e.joint) + 1]);
  const level = (left + right) / 2;
  const jaw = v[3 * (start + chin) + 1],
    length = level - jaw;
  const smooth = (x) => {
    const t = Math.max(0, Math.min(1, x));
    return t * t * (3 - 2 * t);
  };
  for (let i = 1; i < v.length; i += 3) {
    const h = (v[i] - jaw) / length;
    if (h <= -0.35 || h >= 2) continue;
    const keep = smooth((h + 0.35) / 0.35) * (1 - smooth((h - 1.19) / 0.81));
    const shift = 0.3 - Math.max(0, Math.min(1, h / 0.86));
    v[i] += length * fraction * shift * keep;
  }
}

const ease = (a, b, v) => {
  const s = Math.min(1, Math.max(0, (v - a) / (b - a)));
  return s * s * (3 - 2 * s);
};
const bell = (x) => Math.exp(-x * x);
function softenJaw(v, start, head, chin, triangles) {
  const centre = head.anatomy.eyes.map((e) => v[3 * (start + e.joint) + 1]);
  const level = (centre[0] + centre[1]) / 2,
    nose = v[3 * (start + head.anatomy.nose) + 2];
  const depth = level - v[3 * (start + chin) + 1];
  const smooth = v.slice(0, start * 3);
  smoothDelta(smooth, triangles, 18);
  // Keep eyelids, ears, nostrils and the mouth line. Let broader planes
  // take some of the fine structure out of the jaw and lower cheek.
  const change = new Float32Array(start * 3);
  for (let i = 0; i < 3 * head.count; i += 3) {
    const side = Math.abs(v[i]) / depth,
      h = (level - v[i + 1]) / depth;
    const mask = ease(0.08, 0.29, h) * ease(1.31, 0.98, h) * ease(0.13, 0.055, nose - v[i + 2]);
    const rim = ease(0.19, 0.34, side);
    const jaw = ease(0.73, 0.94, h);
    const amount = mask * Math.max(rim, jaw) * 0.84;
    for (let a = 0; a < 3; a++) change[i + a] = amount * (smooth[i + a] - v[i + a]);
  }
  const low = level - depth * 1.96;
  for (let i = 0; i < v.length; i += 3) {
    const j = i < start * 3 ? i : i - 3 * (start + head.offset);
    const x = v[i],
      y = v[i + 1],
      z = v[i + 2],
      h = (level - y) / depth,
      side = Math.abs(x) / depth;
    if (y < low) continue;
    if (j >= 0 && j < head.count * 3) for (let a = 0; a < 3; a++) v[i + a] += change[j + a];
    const front = ease(0.095, 0.036, nose - z);
    const pad = bell((side - 0.34) / 0.243) * bell((h - 0.285) / 0.155);
    const lip = bell((h - 0.63) / 0.094) * bell((side - 0.22) / 0.13);
    v[i + 1] += front * lip * 0.00095;
    v[i + 2] +=
      front *
      (0.0017 * pad - 0.0015 * bell(h - 0.65) * bell(side / 0.24) * ease(0, 0.25, h) * ease(1.18, 0.96, h));
  }
}

// Finish the transition below the jaw. The whole head, including its
// crown, then moves as one piece without elongating the forehead.
function shortenNeck(morph, rig, start, head, chin, cut) {
  const v = morph.skinPositions;
  const jaw = v[3 * (start + chin) + 1];
  const level = head.anatomy.eyes.reduce((s, e) => s + v[3 * (start + e.joint) + 1] / 2, 0);
  const base = jaw - (level - jaw);
  const shift = (y) => y - cut * ease(base, jaw, y);
  for (let i = 1; i < v.length; i += 3) v[i] = shift(v[i]);
  for (const b of rig.bones) b.world[13] = shift(b.world[13]);
  for (const point of Object.values(morph.landmarks)) point[1] = shift(point[1]);
  morph.eyeL.center[1] -= cut;
  morph.eyeR.center[1] -= cut;
  morph.heightM -= cut;
}

// Shape in the joined head's rest coordinates, with all attachments present.
function shapeFeatures(vertices, start, head, chin, strength) {
  const level = head.anatomy.eyes.reduce((s, e) => s + vertices[3 * (start + e.joint) + 1] / 2, 0);
  const depth = vertices[3 * (start + head.anatomy.nose) + 2];
  const length = level - vertices[3 * (start + chin) + 1];

  for (let i = 0; i < vertices.length; i += 3) {
    const x = vertices[i],
      y = vertices[i + 1],
      z = vertices[i + 2];
    const h = (level - y) / length,
      side = Math.abs(x) / length;
    if (h < -0.93 || h > 1.57) continue;
    const amount = strength * ease(0.115, 0.047, depth - z);
    const orbit = ease(-0.93, -0.24, h) * (1 - ease(0.17, 0.89, h));
    const lower = ease(0.2, 1.04, h) * (1 - ease(1, 1.57, h));
    const pad = bell((side - 0.42) / 0.32) * bell((h - 0.52) / 0.37);
    const corner = bell((side - 0.24) / 0.11) * bell((h - 0.63) / 0.105);
    const tip = bell(side / 0.16) * bell((h - 0.315) / 0.19);
    vertices[i] += amount * x * (0.018 * pad - 0.041 * lower);
    vertices[i + 1] += amount * length * (0.048 * lower - 0.034 * orbit + 0.014 * corner);
    vertices[i + 2] += amount * length * (0.013 * pad - 0.014 * tip - 0.022 * lower);
  }
}
