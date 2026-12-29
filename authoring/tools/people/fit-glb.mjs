import { readFileSync as read, writeFileSync as write } from "node:fs";
export function open(file) {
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
      a.count * { VEC3: 3, VEC4: 4, VEC2: 2, MAT4: 16, SCALAR: 1 }[a.type]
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
export function index(g, mesh, list) {
  const old = g.j.accessors[mesh.p.indices];
  const data = new mesh.tris.constructor(list);
  const view = g.add(data);
  g.j.bufferViews[view].target = 34963;
  const accessor = { bufferView: view, componentType: old.componentType, type: "SCALAR", count: list.length };
  return g.j.accessors.push(accessor) - 1;
}
