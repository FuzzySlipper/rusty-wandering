// The cloak is a single annular sector. Fit its two open sides around
// the shoulders from the flat pattern, leaving the lower pleats free.
// Use this on the Studio panel in bind space before painting. Matching the
// original sector centre and half angle preserves the border around the hem.
export function seatCape(mesh, fit) {
  const g = mesh.geometry,
    { position: p, uv, skinIndex, skinWeight } = g.attributes;
  const n = uv.count;
  const at = (i) => uv.getX(i),
    v = (i) => (uv.getY(0) > 0.5 ? uv.getY(i) : 1 - uv.getY(i));
  let left = 1,
    right = 0,
    low = 1;
  for (let i = 0; i < n; i++) {
    left = Math.min(left, at(i));
    right = Math.max(right, at(i));
    low = Math.min(low, v(i));
  }
  const mid = (left + right) / 2,
    angle = Math.PI * (fit.long ? 0.095 : 0.115);
  const top = v(0) + (mid - at(0)) / Math.tan(angle),
    start = Math.hypot(mid - at(0), top - v(0));
  const span = top - low - start;
  const clamp = (x) => Math.min(1, Math.max(0, x));
  const ease = (x) => clamp(x) ** 2 * (3 - 2 * clamp(x));
  const mix = (a, b, t) => a + (b - a) * t;
  const joint = (name) => mesh.skeleton.bones.findIndex((b) => b.name === name);
  const spine = joint("spine_03"),
    neck = joint("spine_04"),
    hip = joint("pelvis");
  const H = fit.height,
    load = fit.load || 0;
  for (let i = 0; i < n; i++) {
    const u = at(i) - mid,
      q = top - v(i);
    const a = Math.max(-1, Math.min(1, Math.atan2(u, q) / angle)),
      b = Math.abs(a);
    const t = clamp((Math.hypot(q, u) - start) / span);
    const drop = t * fit.length;
    const shoulder = ease(drop / 0.085),
      fall = ease((drop - 0.075) / 0.31);
    const across = Math.sin(a * 1.19) / Math.sin(1.19);
    const width = mix(0.136, fit.shoulder, shoulder) + t * 0.062;
    const side = mix(0.106, fit.edge, fall);
    const y = H - drop - (0.009 + 0.046 * (1 - shoulder)) * b * b + 0.108 * t * b * b + 0.01 * Math.cos(a * 11) * t;
    const x = across * width - 0.041 * a ** 5 * (1 - fall);
    const rim = ease((b - 0.46) / 0.54);
    const back = mix(0.134, fit.back, ease(drop / 0.195)) + t * 0.058;
    const loadGap = load * ease((drop - 0.01) / 0.14) * (1 - 0.68 * ease((drop - 0.51) / 0.54));
    const z =
      -back +
      side * b * b +
      (1 - shoulder) * -0.022 * b * b -
      loadGap * (1 - 0.75 * rim) +
      0.012 * b ** 5 * (1 - ease((drop - 0.069) / 0.218)) +
      (Math.sin(a * 16 + 0.4 * Math.sin(t * 4)) * 0.032 + Math.sin(a * 28 + t * 1.8) * 0.006) * (0.18 + 0.82 * t);
    p.setXYZ(i, x, y, z);
    const anchor = ease((0.23 - drop) / 0.185);
    const follow = ease((drop - 0.24) / 0.31) * (load ? 0.33 : 0.8);
    skinIndex.setXYZW(i, neck, spine, hip, 0);
    skinWeight.setXYZW(i, anchor, 1 - anchor - follow, follow, 0);
  }
  g.computeVertexNormals();
  g.computeBoundingBox();
  g.computeBoundingSphere();
}
