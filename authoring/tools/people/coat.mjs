import { fitSkirt } from "./skirt.mjs";
const t = (x) => Math.max(0, Math.min(1, x));
function ease(x) {
  const a = t(x);
  return a * a * (3 - 2 * a);
}
// Fit the bottom of the reduced coat to its actual underlayer. Along a radial
// line use the nearby cloth as support, bridging small wrinkles. Open fronts
// leave room for the advancing knee and the back follows both trailing legs.
export function fitOuter(src, m, batches, fit, skirt) {
  const pos = m.POSITION;
  const bones = src.j.skins[0].joints.map((i) => src.j.nodes[i].name);
  const cloth = [...new Set(batches[1])].filter(
    (i) => pos[3 * i + 1] < fit.waist && !/arm|hand|finger|clavicle/.test(bones[m.JOINTS_0[i * 4]])
  );
  const under = [...new Set(batches[3])];
  if (fit.shorten) for (const i of cloth) pos[3 * i + 1] += fit.shorten * ease((fit.waist - pos[3 * i + 1]) / 0.41);
  if (fit.tuck)
    for (const i of under) {
      const q = 3 * i;
      pos[q] *= 1 - fit.tuck * ease((1.02 - pos[q + 1]) / 0.123) * ease((pos[q + 1] - 0.55) / 0.24);
    }
  // A pelisse and skirt have the same drivers. The open coats over trousers
  // cross from left to right more quickly across the centre of the back.
  if (skirt) fitSkirt(src, m, cloth, null, { ...skirt, flareX: 0, flareZ: 0 });
  if (fit.trail)
    fitSkirt(src, m, cloth, null, {
      startY: 0.852,
      hipBlend: 0.157,
      centreZ: 0,
      flareLength: 0.5,
      flareX: 0,
      flareZ: 0,
      follow: 0.975,
      kneeY: 0.55,
      kneeBlend: 0.147,
      crossWidth: 0.087,
    });
  for (const i of cloth) {
    const p = i * 3,
      x = pos[p],
      y = pos[p + 1],
      z = pos[p + 2] - 0.01,
      r = Math.hypot(x, z);
    if (r < 0.04) continue;
    const nx = x / r,
      nz = z / r;
    let support = 0.01;
    for (const v of under) {
      const q = 3 * v,
        dy = pos[q + 1] - y;
      if (Math.abs(dy) > 0.105) continue;
      const px = pos[q],
        pz = pos[q + 2] - 0.01;
      const side = px * nz - pz * nx;
      support = Math.max(support, px * nx + pz * nz - 6 * side ** 2 - 14 * dy ** 2);
    }
    const mix = ease((fit.waist - y) / 0.128);
    const clearance = fit.room + (fit.knee ?? 0) * ease((0.82 - y) / 0.24);
    const extra = mix * (Math.max(0, support + clearance - r) + 0.009);
    pos[p] += nx * extra;
    pos[p + 2] += nz * extra;
    if (fit.shorten) pos[p + 2] += 0.05 * ease((0.94 - y) / 0.16) * ease((nz - 0.1) / 0.55);
    if (fit.tuck) pos[p] *= 1 - fit.tuck * ease((1.02 - y) / 0.123) * ease((y - 0.55) / 0.24);
    if (fit.trail && nz > 0.29) {
      const open = ease((0.86 - y) / 0.297) * ease((nz - 0.29) / 0.52);
      pos[p] += Math.sign(x) * 0.043 * open;
      pos[p + 2] += 0.032 * open;
    }
    if (fit.trail && nz < -0.45) {
      const fade = ease((0.887 - y) / 0.28) * ease((0.202 - Math.abs(x)) / 0.145);
      pos[p + 2] -= fit.trail * fade;
    }
  }
}
