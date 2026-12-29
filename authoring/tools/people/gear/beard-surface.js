// Every joined MetaHuman head has the same face tile. Measure across it
// from the centre line, and down from the crown, in thousandths of that
// tile. Both sides have independent triangles, normals and speech deltas.

export function beardSurface(rig) {
  const { doc } = rig;
  const node = doc.nodes.find((n) => n.name === "Character");
  const mesh = doc.meshes[node.mesh];
  const face = mesh.primitives[0];
  const read = (key) => rig.read(face.attributes[key]);
  const uv = read("TEXCOORD_0"),
    positions = read("POSITION"),
    normals = read("NORMAL");
  const targets = face.targets.map((t) => rig.read(t.POSITION));
  const triangles = rig.read(face.indices);

  // Index the lower half of the tile once per head. The boundary of
  // the face atlas is at U=0.5, with the body occupying the other half.
  const bins = new Map();
  const cell = (x) => Math.floor(x / 16);
  const u = (i) => 2000 * uv[2 * i] - 500;
  const v = (i) => 1000 * uv[2 * i + 1];
  for (let i = 0; i < triangles.length; i += 3) {
    const a = triangles[i],
      b = triangles[i + 1],
      c = triangles[i + 2];
    const x = u(a),
      y = v(a);
    if (Math.abs(x) > 375 || y < 300 || y > 820) continue;
    const dx = u(b) - x,
      dy = v(b) - y,
      ex = u(c) - x,
      ey = v(c) - y;
    const det = dx * ey - ex * dy;
    if (Math.abs(det) < 1e-8) continue;
    const triangle = { a, b, c, x, y, dx, dy, ex, ey, det };
    for (let row = cell(y + Math.min(0, dy, ey)); row <= cell(y + Math.max(0, dy, ey)); row++) {
      for (let col = cell(x + Math.min(0, dx, ex)); col <= cell(x + Math.max(0, dx, ex)); col++) {
        const key = row * 100 + col;
        if (!bins.has(key)) bins.set(key, []);
        bins.get(key).push(triangle);
      }
    }
  }

  function sample(across, down) {
    for (const { a, b, c, x, y, dx, dy, ex, ey, det } of bins.get(cell(down) * 100 + cell(across)) ?? []) {
      const r = ((across - x) * ey - (down - y) * ex) / det;
      const s = ((down - y) * dx - (across - x) * dy) / det;
      if (r < -1e-6 || s < -1e-6 || r + s > 1.000001) continue;
      function point(data) {
        const at = (k) => data[a * 3 + k] * (1 - r - s) + data[b * 3 + k] * r + data[c * 3 + k] * s;
        return { x: at(0), y: at(1), z: at(2) };
      }
      return { skin: point(positions), normal: point(normals), motion: targets.map(point) };
    }
    // A wrong atlas would silently put hair on the teeth or body.
    throw Error(`No skin at beard guide (${across}, ${down}) on ${node.extras.preset}`);
  }
  return { sample, targets: mesh.extras.targetNames };
}
