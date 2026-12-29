// Binding an item to the same skeleton and motion tracks as the garment lets
// it take part in the ordinary fitted-figure playback, in either level of detail.
import { GlbReader, GlbWriter } from "@studio/light/gltf";
import { readFileSync, writeFileSync } from "node:fs";
import { BufferGeometry, BufferAttribute, Vector3, Matrix4 } from "three";

export const open = (path) => new GlbReader(readFileSync(path));
export function geometry(file, primitive) {
  const g = new BufferGeometry();
  for (const [name, attr, size] of [
    ["position", "POSITION", 3],
    ["normal", "NORMAL", 3],
    ["uv", "TEXCOORD_0", 2],
    ["weights", "WEIGHTS_0", 4],
    ["bones", "JOINTS_0", 4],
  ]) {
    if (primitive.attributes[attr] != null)
      g.setAttribute(name, new BufferAttribute(file.read(primitive.attributes[attr]), size));
  }
  g.setIndex(Array.from(file.read(primitive.indices)));
  return g;
}

export function asset(path, tint = [1, 1, 1]) {
  const file = open(path),
    doc = file.doc,
    primitive = doc.meshes[0].primitives[0];
  const shape = geometry(file, primitive);
  const material = structuredClone(doc.materials[primitive.material]);
  const pbr = material.pbrMetallicRoughness;
  pbr.baseColorFactor = [...tint, 1];
  const tex = doc.textures[pbr.baseColorTexture.index];
  const picture = doc.images[tex.source];
  pbr.baseColorTexture.index = 0;
  return { shape, material, picture: { bytes: file.chunk(picture.bufferView), mimeType: picture.mimeType } };
}

// Rigid pieces have a single driver. A strap can instead take weighted samples
// from the actual posed surface, including around the shoulder.
export function bind(shape, weights) {
  const n = shape.attributes.position.count;
  const bones = new Uint16Array(4 * n),
    shares = new Float32Array(4 * n);
  for (let i = 0; i < n; i++) {
    const skin = typeof weights === "number" ? [[weights, 1]] : weights(i);
    for (const [k, [bone, amount]] of skin.entries()) {
      bones[i * 4 + k] = bone;
      shares[i * 4 + k] = amount;
    }
  }
  shape.setAttribute("bones", new BufferAttribute(bones, 4));
  shape.setAttribute("weights", new BufferAttribute(shares, 4));
}

export function joint(file, name) {
  const i = file.doc.skins[0].joints.findIndex((n) => file.doc.nodes[n].name === name);
  // A missed name would bind every vertex to the root instead of the body.
  if (i < 0) throw new Error("No joint named " + name + " on the fitted rig");
  return i;
}

export function size(shape, dimensions) {
  shape.center();
  shape.computeBoundingBox();
  const current = shape.boundingBox.getSize(new Vector3());
  shape.scale(...dimensions.map((length, i) => length / current.getComponent(i)));
}

export function save(path, rig, items, swing) {
  const doc = rig.doc,
    out = new GlbWriter();
  const used = new Set(items.flatMap(({ shape }) => Array.from(shape.attributes.bones.array)));
  const skin = structuredClone(doc.skins[0]);
  const nodes = doc.nodes.map(({ name, children, translation, rotation, scale, matrix }) => ({
    name,
    children: children?.slice(),
    translation,
    rotation,
    scale,
    matrix,
  }));
  let matrices = rig.read(skin.inverseBindMatrices);
  let swinging;
  // A swinging piece follows its attachment joint. Its rest transform is the parent's, including the inverse bind.
  if (swing) {
    const driver = joint(rig, swing.parent ?? "spine_01");
    swinging = nodes.push({ name: swing.name ?? "satchel" }) - 1;
    (nodes[skin.joints[driver]].children ??= []).push(swinging);
    skin.joints.push(swinging);
    matrices = Float32Array.from([...matrices, ...matrices.slice(16 * driver, 16 * driver + 16)]);
  }
  const active = new Set([...used].map((i) => skin.joints[i]));
  const parent = new Map();
  nodes.forEach((node, i) => node.children?.forEach((c) => parent.set(c, i)));
  for (const i of active) if (parent.has(i)) active.add(parent.get(i));
  const root = doc.nodes.findIndex((n) => n.skin === 0 && n.mesh != null);
  Object.assign(nodes[root], { mesh: 0, skin: 0 });
  const animations = doc.animations
    .filter((c) => c.name === "Standing-Idle" || c.name === "Walk")
    .map((c) => {
      const samplers = [],
        channels = [];
      for (const ch of c.channels) {
        if (!active.has(ch.target.node) || ch.target.path === "weights") continue;
        const s = c.samplers[ch.sampler];
        const input = out.put(rig.read(s.input), "SCALAR", { bounds: true });
        const output = out.put(rig.read(s.output), doc.accessors[s.output].type);
        channels.push({ ...ch, sampler: samplers.length });
        samplers.push({ input, output, interpolation: s.interpolation });
      }
      if (swing && c.name === "Walk") {
        // A tail sways across the stride. A satchel only moves away from
        // the back as the right wrist passes its fastening.
        const duration = Math.max(...c.samplers.map((s) => rig.read(s.input).at(-1)));
        const local = new Matrix4().fromArray(matrices, matrices.length - 16);
        const times = [],
          translations = [];
        for (let k = 0; k <= 32; k++) {
          const phase = k / 32;
          const motion = swing.sway
            ? Math.cos(2 * Math.PI * (phase - swing.peak))
            : Math.max(0, Math.cos(((phase - swing.peak) * Math.PI) / (2 * swing.span))) ** 2;
          const axis = new Vector3(...swing.travel);
          const scale = axis.length() * motion;
          translations.push(...axis.transformDirection(local).multiplyScalar(scale).toArray());
          times.push(phase * duration);
        }
        channels.push({ sampler: samplers.length, target: { node: swinging, path: "translation" } });
        samplers.push({
          input: out.put(Float32Array.from(times), "SCALAR", { bounds: true }),
          output: out.put(Float32Array.from(translations), "VEC3"),
          interpolation: "LINEAR",
        });
      }
      return { name: c.name, channels, samplers };
    });
  const textures = [],
    images = [],
    materials = [];
  const slots = new Map();
  const primitives = items.map(({ shape, material, picture, normalMap }) => {
    if (!slots.has(material)) {
      slots.set(material, materials.length);
      const copy = structuredClone(material);
      if (picture) {
        copy.pbrMetallicRoughness.baseColorTexture.index = textures.length;
        textures.push({ source: images.length });
        images.push({ mimeType: picture.mimeType, bufferView: out.bytes(picture.bytes) });
      }
      if (normalMap) {
        copy.normalTexture.index = textures.length;
        textures.push({ source: images.length });
        images.push({ mimeType: normalMap.mimeType, bufferView: out.bytes(normalMap.bytes) });
      }
      materials.push(copy);
    }
    const a = shape.attributes,
      put = (array, type, bounds = false) => out.put(array, type, { vertex: true, bounds });
    return {
      attributes: {
        POSITION: put(a.position.array, "VEC3", true),
        NORMAL: put(a.normal.array, "VEC3"),
        ...(a.uv ? { TEXCOORD_0: put(a.uv.array, "VEC2") } : {}),
        ...(a.color ? { COLOR_0: put(a.color.array, "VEC" + a.color.itemSize) } : {}),
        // Studio reads attributes as floats. glTF joint indices must stay
        // unsigned integers, including when reusing the sculpted hair weights.
        JOINTS_0: put(Uint16Array.from(a.bones.array), "VEC4"),
        WEIGHTS_0: put(a.weights.array, "VEC4"),
      },
      indices: out.put(shape.index.array, "SCALAR", { index: true }),
      ...(shape.morphAttributes.position && {
        targets: shape.morphAttributes.position.map((delta) => ({
          POSITION: put(delta.array, "VEC3", true),
        })),
      }),
      material: slots.get(material),
    };
  });
  const inverseBindMatrices = out.put(matrices, "MAT4");
  const glb = out.finish({
    asset: { version: "2.0", generator: "Wandering Years wardrobe" },
    nodes,
    scene: doc.scene,
    scenes: doc.scenes,
    skins: [{ ...skin, inverseBindMatrices }],
    animations,
    meshes: [
      {
        name: "equipment",
        primitives,
        ...(primitives[0].targets && {
          weights: primitives[0].targets.map(() => 0),
          extras: { targetNames: items[0].shape.morphAttributes.position.map((d) => d.name) },
        }),
      },
    ],
    materials,
    textures,
    images,
  });
  writeFileSync(path, glb);
  console.log(path, glb.length);
}
