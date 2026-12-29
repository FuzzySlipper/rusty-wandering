import { createExternalBodyKernel } from "@src/kernel/external-body-kernel";
import { DEFAULT_PARAMS } from "@src/params";
import { joined } from "@study/character";
import { eyePositions } from "@study/game-rig";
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
  // lowerFace is the one project-specific control in the study.
  const { lowerFace, ...controls } = overrides;
  const params = { ...DEFAULT_PARAMS, ...controls };
  const morph = kernel.evaluateMorph(params);
  const fitted = kernel.fitSkeleton(morph, params);
  if (lowerFace) shortenLowerFace(morph.skinPositions, n, head, chin, lowerFace);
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
