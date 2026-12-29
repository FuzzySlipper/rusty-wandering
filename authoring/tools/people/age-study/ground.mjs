// Re-centre a copy of the in-place walk on the soles fitted to this body.
// The angular tracks, beat, facial expressions and idle are untouched.
import { resolve, join } from "node:path";
import { open } from "../fit-glb.mjs";

const [studio, folder, ...models] = process.argv.slice(2);
const three = resolve(studio, "packages/parahuman/node_modules/three");
const { AnimationMixer, Quaternion, Vector3 } = await import(join(three, "build/three.module.js"));
const { GLTFLoader } = await import(join(three, "examples/jsm/loaders/GLTFLoader.js"));

// The sampler needs just the skinned sole. Leave the source GLB intact.
async function rig(path) {
  const file = open(path);
  file.j.materials = file.j.materials.map(() => ({}));
  const buffer = Uint8Array.from(file.save()).buffer;
  return new GLTFLoader().parseAsync(buffer, "");
}

async function ground(path) {
  const { scene, animations } = await rig(path);
  const actor = new AnimationMixer(scene);
  const clip = animations.find((c) => c.name === "Walk");
  actor.clipAction(clip).play();
  const pelvis = scene.getObjectByName("pelvis");
  let sole;
  scene.traverse((node) => {
    if (node.isSkinnedMesh && node.name.includes("sole")) sole = node;
  });
  const at = new Vector3();
  function offset(time) {
    actor.setTime(time);
    scene.updateMatrixWorld(true);
    let min = Infinity;
    for (let i = 0; i < sole.geometry.attributes.position.count; i++) {
      sole.getVertexPosition(i, at).applyMatrix4(sole.matrixWorld);
      min = Math.min(min, at.y);
    }
    const local = pelvis.parent.getWorldQuaternion(new Quaternion()).invert();
    return new Vector3(0, -min, 0).applyQuaternion(local);
  }

  const file = open(path);
  const walk = file.j.animations.find((a) => a.name === "Walk");
  const track = walk.channels.find(
    (c) => c.target.path === "translation" && file.j.nodes[c.target.node].name === "pelvis",
  );
  const sampler = walk.samplers[track.sampler];
  const times = file.get(sampler.input);
  const values = file.get(sampler.output);
  const data = file.j.accessors[sampler.output];
  data.min = [Infinity, Infinity, Infinity];
  data.max = [-Infinity, -Infinity, -Infinity];
  let most = 0;
  for (const [i, t] of times.entries()) {
    const d = offset(t);
    most = Math.max(most, d.length());
    at.fromArray(values, 3 * i)
      .add(d)
      .toArray(values, 3 * i);
    for (let k = 0; k < 3; k++) {
      data.min[k] = Math.min(data.min[k], values[i * 3 + k]);
      data.max[k] = Math.max(data.max[k], values[i * 3 + k]);
    }
  }
  console.log(path, times.length, "keys, largest vertical correction (mm)", Math.round(most * 1000));
  file.save(path);
}

for (const model of models) await ground(join(folder, model + ".glb"));
