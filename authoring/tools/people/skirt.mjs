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
    "pelvis",
    "thigh_l",
    "thigh_r",
    "calf_l",
    "calf_r",
  ].map((name) => bones.indexOf(name));
  if ([hips, leftThigh, rightThigh, leftCalf, rightCalf].includes(-1)) {
    console.warn("No matching skirt rig. Keeping the settled weights.");
    return;
  }

  for (const i of new Set(cloth)) {
    const p = 3 * i,
      x = pos[p],
      y = pos[p + 1],
      z = pos[p + 2] - fit.centreZ;
    const fall = fit.startY - y;
    if (fall <= 0) continue;

    // Give the ankles room to separate. Transform the painted surface normals
    // with the slope of the flare so there is no lighting ridge at the hip.
    const t = clamp(fall / fit.flareLength);
    const slope = (-6 * t * (1 - t)) / fit.flareLength;
    const sx = 1 + smooth(t) * fit.flareX,
      sz = 1 + smooth(t) * fit.flareZ;
    pos[p] = x * sx;
    pos[p + 2] = z * sz + fit.centreZ;
    const nx = normal[p] / sx,
      nz = normal[p + 2] / sz;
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
}

// A deep pleat can settle between the calves. Once the skirt has its walk
// weights, ease that fold toward the front or back as a continuous sheet.
// Keep the side folds and the waistband, and fade the extra room at the knee.
export function fitHem(mesh, cloth, { hemClearance, hemLift = 0, hemBlend = [0.3, 0.51] }) {
  const pos = mesh.POSITION;
  const ease = (from, to, v) => smooth(clamp((v - from) / (to - from)));
  const [low, high] = hemBlend;
  for (const i of new Set(cloth)) {
    const p = 3 * i;
    const x = pos[p],
      y = pos[p + 1],
      z = pos[p + 2];
    const lower = 1 - ease(low, high, y);
    if (!lower) continue;
    const centre = 1 - ease(0.098, 0.257, Math.abs(x));
    const depth = Math.sign(hemClearance) * z;
    const fold = hemClearance > 0 ? ease(-0.05, 0.04, depth) : ease(-0.184, -0.04, depth);
    // The outer folds already clear the boots. Move them less as the
    // distance increases, without reversing the order of adjacent pleats.
    const falloff = 1 / (1 + (Math.max(0, depth - 0.036) / 0.178) ** 2);
    pos[p] *= 1 + 0.058 * lower;
    pos[p + 1] += hemLift * (1 - ease(0.14, 0.35, y));
    pos[p + 2] += hemClearance * lower * centre * fold * falloff;
  }
}

// Studio's apron uses three UV islands. Recover the island from the source,
// before the light copy rearranges the atlas. The neck loop stays on the torso.
const band = { start: 0.56, end: 0.68, neck: 0.74, centre: 0.62, along: 0.08, length: 0.84 };
const at = (p, i) => p.subarray(3 * i, 3 * i + 3).join();
const ease = (t) => smooth(clamp(t));

export function fitApron(pattern, source, mesh, batches, fit, skirt) {
  const { POSITION: pos, NORMAL: normal } = mesh;
  const [, apron, shirt, legs] = batches;
  const under = new Set([...shirt, ...legs]);
  const uv = new Map();
  for (let i = 0; i < pattern.POSITION.length / 3; i++) {
    uv.set(at(pattern.POSITION, i), pattern.TEXCOORD_0.subarray(2 * i, 2 * i + 2));
  }
  const panel = [];
  const patternU = Array.from(pattern.TEXCOORD_0).filter((u, i) => i % 2 === 0 && u < 0.54);
  const centreU = (Math.max(...patternU) + Math.min(...patternU)) / 2;
  const widthU = (Math.max(...patternU) - Math.min(...patternU)) / 2;

  for (const i of new Set(apron)) {
    const original = uv.get(at(pos, i));
    if (!original) continue;
    const [u, v] = original;
    const p = 3 * i,
      y = pos[p + 1];
    if (u >= band.start - 0.001 && u <= band.end + 0.001) {
      // Wrap the waist tie over the torso, clear of the elbow and rolled sleeve.
      const t = (v - band.along) / band.length;
      const end = 1.092,
        theta = end - t * (Math.PI + 2 * end);
      const x = Math.cos(theta),
        z = Math.sin(theta);
      const depth = z < 0 ? fit.back : fit.front;
      pos[p] = fit.width * x;
      pos[p + 1] = fit.waist + (band.centre - u) * 0.25 - 0.018 * (2 * t - 1) ** 4;
      pos[p + 2] = 0.009 + depth * z;
      normal.set([x, 0, z], p);
    } else if (u >= band.neck - 0.001) {
      placeHalter(pos, i, v, shirt, fit);
    } else if (u < band.start) {
      panel.push(i);
      const along = ease((fit.waist + 0.03 - y) / 0.23);
      const across = ((u - centreU) / widthU) * fit.panelWidth;
      if (fit.spreadPanel) {
        // On the short pinafores the settling pose can double the panel
        // back on itself. Redistribute the gathers by their pattern width
        // below the bib and let the usual clearance pass follow the dress.
        // The bib narrows at v=0.33 and meets the neck loop at 0.48.
        const spread = 1 - ease((v - 0.39) / 0.085);
        const bib = ease((v - 0.3) / 0.04);
        const flat = across * (1 + 0.28 * bib);
        pos[p] += spread * (flat - pos[p]);
        const curve = Math.sqrt(Math.max(0, 1 - (flat / fit.width) ** 2));
        const depth = fit.front * curve + 0.026 + 0.024 * along;
        pos[p + 2] += spread * (depth - pos[p + 2]);
        normal[p] += spread * (flat / fit.width - normal[p]);
        normal[p + 1] *= 1 - spread;
        normal[p + 2] += spread * (curve - normal[p + 2]);
      } else {
        pos[p] += along * 0.77 * (across - pos[p]);
      }

      const h = 1 - ease((Math.abs(y - fit.waist) - 0.024) / 0.119);
      if (!h) continue;
      const max = fit.panelWidth;
      pos[p] += h * (Math.max(-max, Math.min(max, pos[p])) - pos[p]);
      const front = 0.014 + fit.front * Math.sqrt(Math.max(0, 1 - (pos[p] / fit.width) ** 2));
      const z = pos[p + 2];
      pos[p + 2] += h * (Math.max(front, Math.min(front + 0.043, z)) - z);
    }
  }

  // Use the same left/right transition for layers that move together. Over
  // trousers the unbroken apron bridges the separate advancing knees.
  fitSkirt(source, mesh, panel, null, skirt ?? fit.swing);
  const edge = fit.gather;
  for (const i of panel) {
    const p = 3 * i,
      x = pos[p],
      y = pos[p + 1],
      z = pos[p + 2];
    if (y > edge + 0.075 || (!fit.spreadPanel && z <= 0.063)) continue;
    const blend = ease((edge + 0.075 - y) / 0.155);
    let surface = 0;
    for (const k of under) {
      const q = 3 * k,
        dx = pos[q] - x,
        dy = pos[q + 1] - y;
      if (Math.abs(dx) > 0.095 || Math.abs(dy) > 0.079) continue;
      // A local envelope spans troughs between the folds of the underlayer.
      surface = Math.max(surface, pos[q + 2] - 5 * dx * dx - 10 * dy * dy);
    }
    const clearance = fit.ease + 0.018 * ease((edge - y) / 0.32);
    const bridge =
      ease((fit.kneeStart - y) / fit.kneeLength) * ease((fit.kneeWidth - Math.abs(x)) / fit.taper);
    pos[p + 2] +=
      blend *
      (Math.max(0, surface + clearance - z) +
        0.12 * (z - 0.16) -
        0.6 * Math.max(0, z - surface - clearance) * ease((edge - y) / 0.21) +
        fit.lift * bridge);
  }
}

export function updateBounds({ j }, mesh) {
  const pos = mesh.POSITION;
  const bounds = j.accessors[mesh.p.attributes.POSITION];
  for (let c = 0; c < 3; c++) {
    const axis = pos.filter((_, i) => i % 3 === c);
    bounds.min[c] = Math.min(...axis);
    bounds.max[c] = Math.max(...axis);
  }
}

function placeHalter(pos, i, v, under, fit) {
  const x = pos[3 * i],
    y = pos[3 * i + 1],
    z = pos[3 * i + 2];
  const z0 = 0.005,
    y0 = fit.waist + 0.12;
  const dy = y - y0,
    dz = z - z0;
  if (Math.abs(dy) < 1e-8) return;
  // Intersect each triangle with the plane of this slice of strap, then cast from the
  // torso out along the strap's rest direction to find the outermost cloth.
  let reach = 0;
  for (let j = 0; j < under.length; j += 3) {
    const a = 3 * under[j],
      b = 3 * under[j + 1],
      c = 3 * under[j + 2];
    if (pos[a + 1] < y0 - 0.12) continue;
    const u = pos[b] - pos[a],
      w = pos[c] - pos[a];
    const o = pos[a + 1] - y0,
      p = pos[a + 2] - z0;
    const f = (pos[b + 1] - pos[a + 1]) * dz - (pos[b + 2] - pos[a + 2]) * dy;
    const g = (pos[c + 1] - pos[a + 1]) * dz - (pos[c + 2] - pos[a + 2]) * dy;
    const dx = x - pos[a],
      h = p * dy - o * dz,
      det = u * g - w * f;
    if (Math.abs(det) < 1e-11) continue;
    const s = (dx * g - w * h) / det,
      t = (u * h - dx * f) / det;
    if (s < 0 || t < 0 || s + t > 1) continue;
    const distance = (o + s * (pos[b + 1] - pos[a + 1]) + t * (pos[c + 1] - pos[a + 1])) / dy;
    if (distance < 1.04) reach = Math.max(reach, distance);
  }
  const dist = Math.hypot(dy, dz);
  const edge = Math.min(v - band.along, 1 - band.along - v);
  const blend = Math.min(1, Math.max(0, edge / 0.094));
  // Keep both ends sewn to the bib. In the open neck the strap rests on skin,
  // where no underlying shirt triangle is present.
  const correction =
    (reach > 0.6 ? Math.min(0, Math.max(-0.054, (reach - 1) * dist + 0.002)) : -0.026) * blend;
  pos[i * 3 + 1] += (correction * dy) / dist;
  pos[i * 3 + 2] += (correction * dz) / dist;
}
