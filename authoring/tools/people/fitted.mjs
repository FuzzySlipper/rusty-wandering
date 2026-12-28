// Convert dressed, painted Parahuman fits on a common MetaHuman frame to separate
// skinned identity and wardrobe assets. See README.md for input and output layouts.
import { readFileSync as read, writeFileSync as write, mkdirSync as mkdir } from "node:fs";
import { execFileSync } from "node:child_process";
import { resolve, join } from "node:path";
import { coveredThighs, fitSkirt, fitHem, fitApron, updateBounds } from "./skirt.mjs";
import { fitOuter } from "./coat.mjs";
const [studioDir, sourceDir, outputDir] = process.argv.slice(2).map((p) => resolve(p));
const plan = JSON.parse(read(join(sourceDir, "frame.json")));
const s = studioDir,
  p = join(s, "packages/parahuman");
const { build } = await import(join(s, "node_modules/esbuild/lib/main.js"));
const bundle = await build({
  bundle: true,
  stdin: {
    contents: "export { makeLightCopy } from './light/index';export {decodePng} from './skin/png';",
    resolveDir: p + "/src",
    loader: "ts",
  },
  format: "esm",
  platform: "node",
  write: false,
  nodePaths: [p + "/node_modules", s + "/node_modules"],
});
const { decodePng, makeLightCopy } = await import(
  "data:text/javascript;base64," + Buffer.from(bundle.outputFiles[0].contents).toString("base64")
);
function open(file) {
  const raw = Buffer.isBuffer(file) ? file : read(file),
    n = raw.readUInt32LE(12),
    j = JSON.parse(raw.subarray(20, 20 + n)),
    bin = raw.subarray(28 + n);
  const bodies = [bin];
  let off = bin.length;
  function get(i) {
    const a = j.accessors[i],
      v = j.bufferViews[a.bufferView],
      data = { 5126: Float32Array, 5123: Uint16Array, 5121: Uint8Array, 5125: Uint32Array }[a.componentType];
    return new data(
      bin.buffer,
      bin.byteOffset + (v.byteOffset || 0) + (a.byteOffset || 0),
      a.count * { VEC3: 3, VEC4: 4, VEC2: 2, MAT4: 16, SCALAR: 1 }[a.type],
    );
  }
  function save(path) {
    j.buffers[0].byteLength = off;
    const json = Buffer.from(JSON.stringify(j));
    const padding = Buffer.alloc(-json.length & 3, 32);
    const len = json.length + padding.length;
    const head = Buffer.from(new Uint32Array([0x46546c67, 2, 28 + len + off, len, 0x4e4f534a]).buffer);
    const packed = Buffer.concat([
      head,
      json,
      padding,
      Buffer.from(new Uint32Array([off, 0x004e4942]).buffer),
      ...bodies,
    ]);
    if (path) write(path, packed);
    return packed;
  }
  function add(data) {
    const raw = Buffer.from(data.buffer, data.byteOffset, data.byteLength);
    const padding = Buffer.alloc(-data.byteLength & 3);
    let v = j.bufferViews.push({ buffer: 0, byteOffset: off, byteLength: raw.length }) - 1;
    bodies.push(raw, padding);
    off += raw.length + padding.length;
    return v;
  }
  function mesh(id) {
    const node = j.nodes.find((n) => n.name === id),
      p = j.meshes[node.mesh].primitives[0];
    const attributes = Object.fromEntries(Object.entries(p.attributes).map(([k, v]) => [k, get(v)]));
    return { node, p, ...attributes, tris: get(p.indices), mat: j.materials[p.material] };
  }
  function image(index) {
    const v = j.bufferViews[j.images[index].bufferView];
    return bin.subarray(v.byteOffset ?? 0, (v.byteOffset ?? 0) + v.byteLength);
  }
  return { j, get, mesh, save, add, image };
}
const frame = open(join(sourceDir, plan.collar)).mesh("Character");
// Studio removes skin hidden by each collar before export. The reusable
// head contains only the face-tile triangles of its original collar. A wider
// neckline must supply the remaining visible triangles with the outfit.
const faceTile = (body, tri) => tri.reduce((a, b) => a + body.TEXCOORD_0[2 * b], 0) / 3 < 0.505;
const headSkin = new Set();
for (let i = 0; i < frame.tris.length; i += 3) {
  const tri = frame.tris.subarray(i, i + 3);
  if (faceTile(frame, tri)) headSkin.add(tri.join());
}
const readJPEG = (bytes) => {
  const opts = { input: bytes, maxBuffer: 32 << 20 };
  const [width, height] = execFileSync(
    "ffprobe",
    [
      "-v",
      "error",
      "-select_streams",
      "v:0",
      "-show_entries",
      "stream=width,height",
      "-of",
      "csv=p=0",
      "pipe:0",
    ],
    opts,
  )
    .toString()
    .trim()
    .split(",")
    .map(Number);
  return {
    width,
    height,
    channels: 4,
    data: new Uint8Array(
      execFileSync(
        "ffmpeg",
        [
          "-loglevel",
          "error",
          "-threads",
          "1",
          "-i",
          "pipe:0",
          "-pix_fmt",
          "rgba",
          "-f",
          "rawvideo",
          "-threads",
          "1",
          "pipe:1",
        ],
        opts,
      ),
    ),
  };
};
const decode = (bytes, mime) => (mime === "image/jpeg" ? readJPEG(bytes) : decodePng(bytes));
const key = (p, i) => p.slice(i * 3, i * 3 + 3).join(",");
const trouserShell = "garment.trousers";
const hasTrousers = (src) => src.j.nodes.some((n) => n.name === trouserShell && n.mesh !== undefined);

// A stale settle can leave a slit hidden by the lining. A reducer trimming hidden
// triangles can cut a new opening when the coat swings away from the inner leg.
function checkTrousers(positions, tris, file, remedy) {
  // Weld the two sides of UV seams by position, at 0.01 mm in metre coordinates.
  const points = new Map();
  const vertices = Array.from({ length: positions.length / 3 }, (_, i) => {
    const point = Array.from(positions.subarray(i * 3, i * 3 + 3), (x) => Math.round(x * 100000)).join(",");
    if (!points.has(point)) points.set(point, points.size);
    return points.get(point);
  });

  const edges = new Map();
  for (let i = 0; i < tris.length; i++) {
    const a = vertices[tris[i]];
    const b = vertices[tris[i % 3 === 2 ? i - 2 : i + 1]];
    if (a === b) continue;
    const id = Math.min(a, b) * points.size + Math.max(a, b);
    const edge = edges.get(id);
    if (edge) edge.count++;
    else edges.set(id, { a, b, count: 1 });
  }

  const boundary = new Map();
  function connect(a, b) {
    if (!boundary.has(a)) boundary.set(a, []);
    boundary.get(a).push(b);
  }
  for (const { a, b, count } of edges.values()) {
    if (count !== 1) continue;
    connect(a, b);
    connect(b, a);
  }

  const loops = [];
  let closed = true;
  for (const start of boundary.keys()) {
    const pending = [start];
    let length = 0;
    while (pending.length) {
      const v = pending.pop();
      const next = boundary.get(v);
      if (!next) continue;
      if (next.length !== 2) closed = false;
      boundary.delete(v);
      pending.push(...next);
      length++;
    }
    loops.push(length);
  }
  console.log(file, "outer trouser boundary lengths", loops);
  if (!closed || loops.length !== 3) {
    throw new Error(`${file}: expected a waist and two hems. ${remedy}`);
  }
}

// Check the whole batch first so a torn second outfit cannot leave a partially refreshed wardrobe.
for (const { file, cut } of plan.fits) {
  if (!cut) continue;
  const src = open(join(sourceDir, file));
  if (!hasTrousers(src)) continue;
  const { POSITION, tris } = src.mesh(trouserShell);
  checkTrousers(POSITION, tris, file, "Check the outer trouser seams and settle again before reducing.");
}

// The three dye slots are fixed at runtime. A cut can give each one a different
// garment, e.g. the whole dress takes one dye and the sash takes another.
const slots = ["details", "outer", "shirt", "legs", "skin"];
const defaultDyes = { outer: ["coat", "waistcoat"], shirt: ["shirt"], legs: ["trousers"] };
const movingCloth = [trouserShell, "garment.skirt", "garment.robe", "garment.apron"];
function index(g, mesh, list) {
  const old = g.j.accessors[mesh.p.indices];
  const data = new mesh.tris.constructor(list);
  const view = g.add(data);
  g.j.bufferViews[view].target = 34963;
  const accessor = { bufferView: view, componentType: old.componentType, type: "SCALAR", count: list.length };
  return g.j.accessors.push(accessor) - 1;
}
const decoderOpts = { decode, picture: 2048 };
// Give the same settled panels a second brush pass. Keep only its atlas. A
// different packing would put, for example, a cuff print on the trousers.
async function fabricAtlas(input, options, base, { id, maps }) {
  const src = open(input);
  for (const [name, path] of Object.entries(maps)) {
    const material = src.mesh(name).mat;
    const texture = src.j.textures[material.pbrMetallicRoughness.baseColorTexture.index];
    src.j.images[texture.source].bufferView = src.add(read(join(sourceDir, path)));
  }
  const result = await makeLightCopy(src.save(), options);
  const painted = open(Buffer.from(result.glb));
  const node = painted.j.nodes.find((n) => painted.j.meshes[n.mesh]?.name === "figure");
  const part = painted.mesh(node.name);
  if (
    part.TEXCOORD_0.length !== base.TEXCOORD_0.length ||
    !part.TEXCOORD_0.every((value, i) => value === base.TEXCOORD_0[i])
  ) {
    throw new Error(
      `The ${id} fabric no longer fits this mesh's UV layout. Check the source maps and their sizes.`,
    );
  }
  const texture = painted.j.textures[part.mat.pbrMetallicRoughness.baseColorTexture.index];
  write(join(outputDir, id + ".png"), painted.image(texture.source));
  console.log("Shared garment atlas", id);
}
const dir = outputDir;
mkdir(dir, { recursive: true });
for (const { face: id, file, cut, dyeParts = defaultDyes, skirt, apron, outerFit, fabrics = [] } of plan.fits) {
  const path = join(sourceDir, file);
  const zones = new Map();
  slots.forEach((slot, i) => {
    for (const name of dyeParts[slot] ?? []) zones.set("garment." + name, i);
  });
  for (const piece of ["clothes", "head"]) {
    if (piece === "head" ? !id : !cut) continue;
    const src = open(path),
      { j } = src;
    const classAt = new Map();
    const head = piece === "head";
    const body = src.mesh("Character");
    const keep = [];
    // Character vertex indices are shared by all the fits on this frame.
    const base = head ? frame : body;
    const hidden = !head && skirt ? coveredThighs(src, body, skirt) : null;
    for (let i = 0; i < base.tris.length; i += 3) {
      const tri = base.tris.slice(i, i + 3);
      if (hidden && tri.every(hidden)) continue;
      if (head === (faceTile(base, tri) && headSkin.has(tri.join()))) keep.push(...tri);
    }
    body.p.indices = index(src, body, keep);
    if (!head) {
      delete body.p.targets;
      delete j.meshes[body.node.mesh].weights;
      for (const a of j.animations) a.channels = a.channels.filter((c) => c.target.path !== "weights");
    }
    for (const n of j.nodes.filter((n) => n.mesh !== undefined)) {
      const isHead = /^(hair\.|eye|teeth)/.test(n.name);
      // Brows stay with the eyes. Scalp locks and facial hair can be
      // selected independently without re-baking the speaking face.
      const groom = n.name.startsWith("hair.") && n.name !== "hair.eyebrows";
      if (n.name !== "Character" && (isHead !== head || groom)) {
        delete n.mesh;
        delete n.skin;
        delete n.weights;
        continue;
      }
      const m = n.name === "Character" ? body : src.mesh(n.name);
      // The light-copy builder retains bind positions. Map them back to the coloured cloth.
      if (!head) {
        const zone = n.name === "Character" ? slots.indexOf("skin") : zones.get(n.name.replace(/\.(lining|pieces)$/, "")) ?? 0;
        for (let v = 0; v < m.POSITION.length / 3; v++) {
          classAt.set(key(m.POSITION, v), zone);
        }
      }
    }
    const input = src.save();
    for (const [tier, triangles] of head
      ? [
          ["town", 12400],
          ["portrait", 28800],
        ]
      : [["", 14800]]) {
      const target = join(dir, (head ? id + "-" + tier : cut) + ".glb");
      const options = {
        ...decoderOpts,
        triangles,
        // Moving folds can expose cloth between the reducer's sampled poses.
        keepCovered: head ? undefined : movingCloth,
        picture: head && tier === "town" ? 1024 : 2048,
      };
      const { glb, report } = await makeLightCopy(input, options);
      console.log(target, report.triangles, report.cleaned, report.shapes, report.notes);
      if (head) {
        write(target, glb);
        continue;
      }
      const g = open(Buffer.from(glb));
      const node = g.j.nodes.find((n) => g.j.meshes[n.mesh]?.name === "figure"),
        out = g.mesh(node.name);
      for (const fabric of fabrics) await fabricAtlas(input, options, out, fabric);
      const batches = slots.map(() => []);
      let mixed = 0,
        miss = 0;
      for (let i = 0; i < out.tris.length; i += 3) {
        const t = out.tris.slice(i, i + 3),
          groups = Array.from(t, (i) => classAt.get(key(out.POSITION, i)));
        if (groups.some((v) => v === undefined)) miss++;
        if (groups.some((v) => v !== groups[0])) mixed++;
        // Use the leading corner at a seam where two cloth regions share a point.
        batches[groups[0] ?? 0].push(...t);
      }
      console.log(
        "tint ranges",
        batches.map((b) => b.length / 3),
        "mixed",
        mixed,
        "unmatched",
        miss,
      );
      if (hasTrousers(src)) {
        checkTrousers(
          out.POSITION,
          batches[3],
          target,
          "Use a Studio light-copy builder with keepCovered support.",
        );
      }
      // Fit the actual triangles that will move in game. Reducing an already adjusted
      // drape can change both the folds and which triangles remain on the leg.
      if (skirt) {
        fitSkirt(
          g,
          out,
          batches[zones.get("garment." + skirt.garment)],
          batches[zones.get("garment.belt")],
          skirt,
        );
      }
      if (apron) {
        fitApron(src.mesh("garment.apron"), g, out, batches, { ...plan.apron, ...apron }, skirt);
      }
      if (outerFit) fitOuter(g, out, batches, outerFit, skirt);
      if (skirt?.hemClearance) fitHem(out, batches[zones.get("garment." + skirt.garment)], skirt);
      if (skirt || apron || outerFit) updateBounds(g, out);
      // Material slot order is the contract with FittedFigure.
      const materials = slots.map((name) => ({
        ...structuredClone(g.j.materials[0]),
        name,
      }));
      g.j.materials = materials;
      g.j.meshes[node.mesh].primitives = batches.map((t, i) => ({
        ...out.p,
        indices: index(g, out, t),
        material: i,
      }));
      g.save(target);
    }
  }
}
