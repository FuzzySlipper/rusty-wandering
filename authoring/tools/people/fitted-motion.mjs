// Retarget the existing townsfolk knockdown and hit reactions to the exact
// bind pose shared by each frame's skin, clothes, grooming and carried gear.
import { writeFileSync } from "node:fs";
import { join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { open } from "./fit-glb.mjs";

const { Vector3, Quaternion, Object3D } = await import(resolve(process.argv[2],
  "packages/parahuman/node_modules/three/build/three.module.js"));
const people = fileURLToPath(new URL("../../../content/game/people/", import.meta.url));
const source = open(join(people, "parahuman/townsfolk.clips.glb"));
const world = (node) => node.getWorldQuaternion(new Quaternion());
const position = (node) => node.getWorldPosition(new Vector3());

function skeleton(file) {
  const nodes = file.j.nodes.map((spec) => {
    const bone = new Object3D();
    bone.name = spec.name;
    if (spec.translation) bone.position.fromArray(spec.translation);
    if (spec.rotation) bone.quaternion.fromArray(spec.rotation);
    return bone;
  });
  file.j.nodes.forEach((spec, i) => spec.children?.forEach((child) => nodes[i].add(nodes[child])));
  return nodes;
}

function retarget(cut, name) {
  const target = open(join(people, "fitted", cut + ".glb"));
  const src = skeleton(source), dst = skeleton(target);
  const joint = (key) => dst.find((n) => n.name === key);
  const mix = (key) => src.find((n) => n.name === "mixamorig:" + key);
  const pelvis = joint("pelvis");
  const scale = position(pelvis).y / position(mix("Hips")).y;
  const tracks = [];
  // Accumulate rotation in world space to handle the extra spine joint.
  // Rotate each relaxed arm segment into the source T stance before
  // applying the movement. No animated translations below the hips.
  function pair(key, origin, end, tip) {
    const node = joint(key), from = mix(origin);
    const correction = new Quaternion();
    if (end) {
      const axis = position(joint(end)).sub(position(node)).normalize();
      const to = position(mix(tip)).sub(position(from)).normalize();
      correction.setFromUnitVectors(axis, to);
    }
    tracks.push({ node, from, offset: world(from).invert().multiply(correction).multiply(world(node)) });
  }
  pair("pelvis", "Hips");
  pair("spine_01", "Spine");
  pair("spine_03", "Spine1");
  pair("spine_04", "Spine2");
  pair("neck_01", "Neck");
  pair("head", "Head");
  for (const [side, prefix] of [["_l", "Left"], ["_r", "Right"]]) {
    pair("clavicle" + side, prefix + "Shoulder");
    pair("upperarm" + side, prefix + "Arm", "lowerarm" + side, prefix + "ForeArm");
    pair("lowerarm" + side, prefix + "ForeArm", "hand" + side, prefix + "Hand");
    pair("hand" + side, prefix + "Hand");
    pair("thigh" + side, prefix + "UpLeg", "calf" + side, prefix + "Leg");
    pair("calf" + side, prefix + "Leg", "foot" + side, prefix + "Foot");
    pair("foot" + side, prefix + "Foot");
    pair("ball" + side, prefix + "ToeBase");
  }

  const skin = target.j.skins[0];
  const nodes = target.j.nodes.slice(0, Math.max(...skin.joints) + 1);
  nodes[0] = { name: "Motion", children: [skin.joints[0]] };
  const doc = { asset: { version: "2.0" }, scene: 0, scenes: [{ nodes: [0] }], nodes,
    skins: [{ joints: skin.joints, inverseBindMatrices: 0 }], accessors: [], bufferViews: [], animations: [] };
  const chunks = [];
  let size = 0;
  function add(array, type, count, bounds = {}) {
    const data = Buffer.from(array.buffer, array.byteOffset, array.byteLength);
    chunks.push(data);
    const bufferView = doc.bufferViews.push({ buffer: 0, byteOffset: size, byteLength: data.length }) - 1;
    size += data.length;
    return doc.accessors.push({ componentType: 5126, bufferView, type, count, ...bounds }) - 1;
  }
  add(target.get(skin.inverseBindMatrices), "MAT4", skin.joints.length);
  for (const clip of source.j.animations.filter((a) => ["fall", "flinch"].includes(a.name))) {
    // Source bakes can repeat the final key at exactly the same instant.
    const raw = source.get(clip.samplers[0].input);
    const times = raw.at(-1) === raw.at(-2) ? raw.slice(0, -1) : raw;
    const input = add(times, "SCALAR", times.length, { min: [0], max: [times.at(-1)] });
    const samples = clip.channels.map((c) => ({
      node: src[c.target.node], rotation: c.target.path === "rotation", values: source.get(clip.samplers[c.sampler].output),
    }));
    const channels = [], samplers = [];
    function channel(node, path, type, length) {
      const data = new Float32Array(times.length * length);
      const output = add(data, type, times.length);
      const sampler = samplers.push({ input, output }) - 1;
      channels.push({ sampler, target: { node: dst.indexOf(node), path } });
      return data;
    }
    const rotations = tracks.map(({ node }) => channel(node, "rotation", "VEC4", 4));
    const heights = channel(pelvis, "translation", "VEC3", 3);
    for (let i = 0; i < times.length; ++i) {
      for (const { node, rotation, values } of samples) {
        if (rotation) node.quaternion.fromArray(values, i * 4);
        else node.position.fromArray(values, i * 3);
      }
      tracks.forEach(({ node, from, offset }, j) => {
        node.quaternion.copy(world(node.parent).invert().multiply(world(from)).multiply(offset).normalize());
        node.quaternion.toArray(rotations[j], i * 4);
      });
      const hip = position(mix("Hips")).multiplyScalar(scale);
      // Feet stay planted at first. Once the back bears the weight, leave
      // room for the pelvis and the coat between the joint and the floor.
      // The 2.4 s UAL fall ends at about 6 cm after retargeting. The
      // fitted pelvis needs another 5 cm at rest, fading out by mid-fall.
      hip.y += 0.05 * Math.max(0, Math.min(1, (0.45 - hip.y) / 0.39));
      pelvis.parent.worldToLocal(hip).toArray(heights, i * 3);
    }
    doc.animations.push({ name: clip.name, samplers, channels });
  }
  doc.buffers = [{ byteLength: size }];
  const json = Buffer.from(JSON.stringify(doc));
  const header = Buffer.concat([json, Buffer.alloc(-json.length & 3, 32)]);
  const words = (...values) => Buffer.from(new Uint32Array(values).buffer);
  writeFileSync(join(people, "fitted", name + ".clips.glb"), Buffer.concat([
    words(0x46546c67, 2, 28 + header.length + size, header.length, 0x4e4f534a), header, words(size, 0x004e4942), ...chunks,
  ]));
}
const children = process.argv.slice(3);
if (children.length) {
  for (const frame of children) retarget(frame + "-clothes", frame);
} else {
  retarget("flannel", "m_med_nrw");
  retarget("day", "f_med_nrw");
}
