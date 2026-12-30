// Re-dye only the fitted cloth islands. The folds, worn edges and dry
// shading come from the existing Studio atlas in both levels of detail.
import { decodePng, encodePng } from "@studio/skin/png";
import { Matrix4, Vector3 } from "three";
import { joint } from "./part.js";

function pigment(hex) {
  return [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
}

export function uniformCloth(rig, spec) {
  const { doc } = rig,
    mesh = doc.meshes[0],
    attr = mesh.primitives[0].attributes;
  const mat = doc.materials[mesh.primitives[0].material];
  const tex = doc.textures[mat.pbrMetallicRoughness.baseColorTexture.index];
  const image = decodePng(rig.chunk(doc.images[tex.source].bufferView));
  const { width, height, channels, data } = image;
  const count = width * height,
    zone = new Uint8Array(count),
    stripe = new Uint8Array(count);
  const p = rig.read(attr.POSITION),
    uv = rig.read(attr.TEXCOORD_0);
  const hands = ["hand_l", "hand_r"].map((name) => {
    const bind = rig.read(doc.skins[0].inverseBindMatrices);
    return new Vector3().setFromMatrixPosition(new Matrix4().fromArray(bind, joint(rig, name) * 16).invert());
  });
  // Project cuff measurements and outer seams onto the atlas rather
  // than hardcoding a particular fitted coat's UV packing.
  const dist = new Float32Array(p.length / 3);
  const cuffs = mesh.primitives[1],
    arms = rig.read(cuffs.indices);
  let wrist = 1;
  for (const i of arms) {
    const point = new Vector3().fromArray(p, i * 3);
    dist[i] = Math.min(...hands.map((h) => point.distanceTo(h)));
    wrist = Math.min(wrist, dist[i]);
  }
  const hist = Array.from({ length: 4 }, () => new Uint32Array(256));
  const tone = (i) => Math.round(0.28 * data[i] + 0.55 * data[i + 1] + 0.17 * data[i + 2]);
  for (let k = 1; k <= 3; k++) {
    const tris = rig.read(mesh.primitives[k].indices);
    for (let t = 0; t < tris.length; t += 3) {
      const a = tris[t],
        b = tris[t + 1],
        c = tris[t + 2];
      const x = uv[2 * a] * width,
        y = uv[2 * a + 1] * height;
      const dx = uv[2 * b] * width - x,
        dy = uv[2 * b + 1] * height - y;
      const ex = uv[2 * c] * width - x,
        ey = uv[2 * c + 1] * height - y;
      const den = dx * ey - dy * ex;
      if (Math.abs(den) < 1e-7) continue;
      const left = Math.max(0, Math.floor(x + Math.min(0, dx, ex)));
      const top = Math.max(0, Math.floor(y + Math.min(0, dy, ey)));
      const right = Math.min(width, Math.ceil(x + Math.max(0, dx, ex)));
      const bottom = Math.min(height, Math.ceil(y + Math.max(0, dy, ey)));
      for (let j = top; j < bottom; j++)
        for (let i = left; i < right; i++) {
          const u = ((i + 0.5 - x) * ey - (j + 0.5 - y) * ex) / den;
          const v = ((j + 0.5 - y) * dx - (i + 0.5 - x) * dy) / den;
          if (u < 0 || v < 0 || u + v > 1) continue;
          const q = j * width + i;
          zone[q] = k;
          hist[k][tone(q * channels)]++;
          if (spec.band && k === 2) {
            const x = p[3 * a] * (1 - u - v) + p[3 * b] * u + p[3 * c] * v;
            const y = p[3 * a + 1] * (1 - u - v) + p[3 * b + 1] * u + p[3 * c + 1] * v;
            if (x > 0.206 && Math.abs(y - 1.265 - 0.64 * (x - 0.302)) < 0.047) stripe[q] = 1;
          }
          if (k === 1 && spec.trim) {
            const d = dist[a] * (1 - u - v) + dist[b] * u + dist[c] * v - wrist;
            if (d < 0.089 && spec.facing) stripe[q] = 1;
            for (let band = 0; band < spec.trim; band++) {
              const centre = 0.088 + band * 0.017;
              if (Math.abs(centre - d) < 0.005) stripe[q] = 2;
            }
          }
          if (k === 3 && spec.stripe) {
            const z = p[a * 3 + 2] * (1 - u - v) + p[b * 3 + 2] * u + p[c * 3 + 2] * v;
            const xLeg = p[a * 3] * (1 - u - v) + p[b * 3] * u + p[c * 3] * v;
            if (Math.abs(z) < 0.011 && Math.abs(xLeg) > 0.138) stripe[q] = 3;
          }
        }
    }
  }
  // Extend the cloth stain a few pixels into the gutter for filtered edges.
  for (let r = 0; r < 3; r++) {
    const old = zone.slice();
    for (let i = width; i < count - width; i++)
      if (!old[i]) zone[i] = old[i - 1] || old[i + 1] || old[i - width] || old[i + width];
  }
  const value = hist.map((h) => {
    let half = h.reduce((a, b) => a + b, 0) * 0.5;
    return Math.max(
      20,
      h.findIndex((n) => (half -= n) <= 0)
    );
  });
  const base = spec.outer ? [null, ...[spec.outer, spec.shirt, spec.legs].map(pigment)] : [];
  const facing = [
    spec.band && pigment(spec.band),
    spec.facing && pigment(spec.facing),
    pigment(spec.bib ? "#e6dcc2" : "#e9b654"),
    spec.stripe && pigment(spec.stripe),
  ];
  for (let i = 0; i < count; i++)
    if (zone[i]) {
      const k = zone[i],
        offset = i * channels;
      if (spec.band && !stripe[i]) continue;
      const colour = spec.band ? facing[0] : (facing[stripe[i]] ?? base[k]);
      const l = tone(offset);
      const shade = Math.min(1.68, Math.pow(l / value[k], 0.76));
      for (let c = 0; c < 3; c++) data[offset + c] = Math.min(255, Math.round(colour[c] * shade));
    }
  return encodePng(image);
}
