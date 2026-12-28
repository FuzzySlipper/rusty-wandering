// Offline, asset-only turntable in a Playwright page. No game host is needed.
import * as T from "three";
import { GLTFLoader } from "/examples/jsm/loaders/GLTFLoader.js";

const renderer = new T.WebGLRenderer({ antialias: true, alpha: true, preserveDrawingBuffer: true });
renderer.setClearColor(0, 0);
const loader = new GLTFLoader();
const scene = new T.Scene();
const camera = new T.OrthographicCamera(-1, 1, 1, -1, 0.01, 50);
const light = (color, amount, x, y, z) => {
  const lamp = new T.DirectionalLight(color, amount);
  lamp.position.set(x, y, z);
  scene.add(lamp);
};
light(0xffefd9, 2.15, -4, 6, 5);
light(0xffe8cb, 1.45, 4, 4, -4);
scene.add(new T.HemisphereLight(0xf6faff, 0xd8c4af, 1.65));

async function load(bytes) {
  const raw = Uint8Array.from(atob(bytes), (c) => c.charCodeAt(0));
  return loader.parseAsync(raw.buffer, "");
}

function picture(group, meshes, view) {
  const { width, height, angle, tilt, mode, slot } = view;
  group.rotation.y = angle;
  group.updateMatrixWorld(true);
  const box = new T.Box3();
  for (const mesh of meshes) {
    const material = mesh.material.name;
    const target = material.split("/")[1]?.split(":")[0];
    const zone =
      target === "cloak"
        ? "cloak"
        : ["trousers", "skirt", "jeans", "breeches", "shorts"].includes(target)
          ? "bottom"
          : "top";
    mesh.visible =
      mode === "figure" ||
      (mode === "piece" ? material === slot : material.startsWith("garment/") && zone === slot);
    if (!mesh.visible) continue;
    // A combined clothing buffer has a separate index list per material.
    const geo = mesh.geometry;
    const v = new T.Vector3();
    const vertices = geo.index
      ? new Set(geo.index.array)
      : Array.from({ length: geo.attributes.position.count }, (_, i) => i);
    for (const i of vertices) {
      mesh.getVertexPosition(i, v);
      box.expandByPoint(v.applyMatrix4(mesh.matrixWorld));
    }
  }
  if (box.isEmpty()) return null;
  const center = box.getCenter(new T.Vector3());
  const size = box.getSize(new T.Vector3());
  const half = Math.max(size.y + Math.abs(tilt) * size.z, (size.x * height) / width) * 0.535;
  camera.top = half;
  camera.bottom = -half;
  camera.right = (half * width) / height;
  camera.left = -camera.right;
  camera.position.copy(center).add(new T.Vector3(0, tilt * 6, 6));
  camera.lookAt(center);
  camera.updateProjectionMatrix();
  renderer.setSize(width, height, false);
  renderer.render(scene, camera);
  return renderer.domElement.toDataURL("image/webp", 0.93).split(",")[1];
}

let townIdle;
window.installClips = async (bytes) => {
  townIdle = (await load(bytes)).animations.find((a) => a.name === "idle");
};
window.photograph = async ({ sources, views, dye, fabric }) => {
  const group = new T.Group(),
    meshes = [],
    pictures = {},
    resources = new Set();
  try {
    const atlas = fabric && (await new T.TextureLoader().loadAsync(fabric));
    if (atlas) {
      atlas.flipY = false;
      atlas.colorSpace = T.SRGBColorSpace;
      resources.add(atlas);
    }
    for (const src of sources) {
      const { scene: figure, animations } = await load(src);
      group.add(figure);
      const idle = animations.find((a) => a.name === "Standing-Idle") ?? townIdle;
      const player = new T.AnimationMixer(figure);
      player.clipAction(idle).play();
      player.setTime(0.15);
      figure.updateMatrixWorld(true);
      figure.traverse((o) => {
        if (o.isSkinnedMesh) o.skeleton.update();
        if (!o.isMesh) return;
        const mat = o.material;
        if (dye?.[mat.name]) {
          if (atlas) {
            if (mat.map) resources.add(mat.map);
            mat.map = atlas;
          }
          mat.color.multiply(new T.Color(...dye[mat.name]));
        }
        o.frustumCulled = false;
        meshes.push(o);
        resources.add(o.geometry);
        resources.add(mat);
        if (o.skeleton) resources.add(o.skeleton);
        for (const x of Object.values(mat)) if (x?.isTexture) resources.add(x);
      });
    }
    scene.add(group);
    for (const v of views) pictures[v.id] = picture(group, meshes, v);
    return pictures;
  } finally {
    group.removeFromParent();
    for (const resource of resources) {
      resource.dispose();
      if (resource.isTexture) resource.image?.close?.();
    }
  }
};
