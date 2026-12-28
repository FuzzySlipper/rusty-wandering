// A settled skirt is one sheet across both legs. Transfer its lower folds to
// the walking rig gradually, keeping the original bodice, sleeves and waistband.
const clamp = (t) => Math.min(1, Math.max(0, t));
const smooth = (t) => t * t * (3 - 2 * t);

// An ankle-length skirt encloses the thighs even when it hangs too far from the
// skin for proximity culling. Keep the knee and lower leg visible under the hem.
export function coveredThighs({ j }, body, fit) {
  const inside = j.skins[body.node.skin].joints.map((i) => /^(pelvis$|thigh_)/.test(j.nodes[i].name));
  return (i) => body.POSITION[3 * i + 1] > fit.kneeY && inside[body.JOINTS_0[4 * i]];
}

export function fitSkirt(source, mesh, cloth, belt, fit) {
  const { j } = source;
  const { POSITION: pos, NORMAL: normal, WEIGHTS_0: weights, JOINTS_0: joints } = mesh;
  const bones = j.skins[mesh.node.skin].joints.map((i) => j.nodes[i].name);
  const [hips, leftThigh, rightThigh, leftCalf, rightCalf] = [
    "pelvis", "thigh_l", "thigh_r", "calf_l", "calf_r",
  ].map((name) => bones.indexOf(name));
  if ([hips, leftThigh, rightThigh, leftCalf, rightCalf].includes(-1)) {
    console.warn("No matching skirt rig. Keeping the settled weights.");
    return;
  }

  for (const i of new Set(cloth)) {
    const p = 3 * i, x = pos[p], y = pos[p + 1], z = pos[p + 2] - fit.centreZ;
    const fall = fit.startY - y;
    if (fall <= 0) continue;

    // Give the ankles room to separate. Transform the painted surface normals
    // with the slope of the flare so there is no lighting ridge at the hip.
    const t = clamp(fall / fit.flareLength);
    const slope = -6 * t * (1 - t) / fit.flareLength;
    const sx = 1 + smooth(t) * fit.flareX, sz = 1 + smooth(t) * fit.flareZ;
    pos[p] = x * sx;
    pos[p + 2] = z * sz + fit.centreZ;
    const nx = normal[p] / sx, nz = normal[p + 2] / sz;
    const ny = normal[p + 1] - slope * (nx * x * fit.flareX + nz * z * fit.flareZ);
    const length = Math.hypot(nx, ny, nz) || 1;
    normal.set([nx / length, ny / length, nz / length], p);

    // Work in bind space so duplicate points at UV seams get the same blend.
    const blend = smooth(clamp(fall / fit.hipBlend));
    const left = smooth(clamp(0.5 + x / (2 * fit.crossWidth)));
    const calf = smooth(clamp((fit.kneeY - y) / fit.kneeBlend));
    const leg = blend * fit.follow;
    const shares = new Map();
    const add = (joint, share) => shares.set(joint, (shares.get(joint) ?? 0) + share);
    for (let k = 4 * i; k < 4 * i + 4; k++) add(joints[k], weights[k] * (1 - blend));
    add(hips, blend - leg);
    add(leftThigh, left * leg * (1 - calf));
    add(rightThigh, (1 - left) * leg * (1 - calf));
    add(leftCalf, left * leg * calf);
    add(rightCalf, (1 - left) * leg * calf);
    const four = [...shares].sort((a, b) => b[1] - a[1] || a[0] - b[0]).slice(0, 4);
    const total = four.reduce((sum, e) => sum + e[1], 0);
    four.forEach(([bone, weight], k) => {
      joints[4 * i + k] = bone;
      weights[4 * i + k] = weight / total;
    });
  }

  if (fit.beltEase && belt) {
    for (const i of new Set(belt)) {
      pos[3 * i] *= 1 + fit.beltEase;
      pos[3 * i + 2] += (pos[3 * i + 2] - fit.centreZ) * fit.beltEase;
    }
  }
  const bounds = j.accessors[mesh.p.attributes.POSITION];
  for (let c = 0; c < 3; c++) {
    const axis = pos.filter((_, i) => i % 3 === c);
    bounds.min[c] = Math.min(...axis);
    bounds.max[c] = Math.max(...axis);
  }
}
