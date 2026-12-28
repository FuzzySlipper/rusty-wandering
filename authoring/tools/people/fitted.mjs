// Convert dressed, painted Parahuman fits on a common MetaHuman frame to separate
// skinned identity and wardrobe assets. See README.md for input and output layouts.
import { readFileSync as read, writeFileSync as write, mkdirSync as mkdir } from "node:fs";
import { execFileSync } from "node:child_process";
import { resolve, join } from "node:path";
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
  return { j, get, mesh, save, add };
}
const frame = open(join(sourceDir, plan.collar)).mesh("Character");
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
const group = (n) =>
  /^garment\.(coat|waistcoat)(\.pieces)?$/.test(n)
    ? 1
    : /^garment\.shirt(\.pieces)?$/.test(n)
      ? 2
      : n === "garment.trousers"
        ? 3
        : 0;
function index(g, mesh, list) {
  const old = g.j.accessors[mesh.p.indices];
  const data = new mesh.tris.constructor(list);
  const view = g.add(data);
  g.j.bufferViews[view].target = 34963;
  const accessor = { bufferView: view, componentType: old.componentType, type: "SCALAR", count: list.length };
  return g.j.accessors.push(accessor) - 1;
}
const decoderOpts = { decode, picture: 2048 };
const dir = outputDir;
mkdir(dir, { recursive: true });
for (const { face: id, file, cut } of plan.fits) {
  const path = join(sourceDir, file);
  for (const piece of ["clothes", "head"]) {
    if (piece === "head" ? !id : !cut) continue;
    const src = open(path),
      { j } = src;
    const classAt = new Map();
    const head = piece === "head";
    const body = src.mesh("Character");
    const keep = [];
    // Face and body occupy distinct UV tiles. Both heads use the lower collar's neckline coverage.
    const base = head ? frame : body;
    for (let i = 0; i < base.tris.length; i += 3) {
      const tri = base.tris.slice(i, i + 3);
      const isFace = tri.reduce((a, b) => a + base.TEXCOORD_0[2 * b], 0) / 3 < 0.505;
      if (head === isFace) keep.push(...tri);
    }
    body.p.indices = index(src, body, keep);
    if (!head) {
      delete body.p.targets;
      delete j.meshes[body.node.mesh].weights;
      for (const a of j.animations) a.channels = a.channels.filter((c) => c.target.path !== "weights");
    }
    for (const n of j.nodes.filter((n) => n.mesh !== undefined)) {
      const isHead = /^(hair\.|eye|teeth)/.test(n.name);
      if (n.name !== "Character" && isHead !== head) {
        delete n.mesh;
        delete n.skin;
        delete n.weights;
        continue;
      }
      const m = n.name === "Character" ? body : src.mesh(n.name);
      // The light-copy builder retains bind positions. Map them back to the coloured cloth.
      if (!head)
        for (let v = 0; v < m.POSITION.length / 3; v++) {
          const pt = key(m.POSITION, v),
            zone = group(n.name.replace(".lining", ""));
          classAt.set(pt, zone);
        }
      // Keep the inner trouser surface at the fork. Other linings may be culled as usual.
      if (n.name === "garment.trousers.lining") {
        n.name = "garment.trousers.inner";
        j.meshes[n.mesh].name = n.name;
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
      const { glb, report } = await makeLightCopy(input, {
        ...decoderOpts,
        triangles,
        picture: head && tier === "town" ? 1024 : 2048,
      });
      write(target, glb);

      console.log(target, report.triangles, report.cleaned, report.shapes, report.notes);
      if (head) continue;
      const g = open(target);
      const node = g.j.nodes.find((n) => g.j.meshes[n.mesh]?.name === "figure"),
        out = g.mesh(node.name);
      const batches = [[], [], [], []];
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
      // Material slot order is the contract with FittedFigure.
      const materials = ["details", "outer", "shirt", "legs"].map((name) => ({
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
