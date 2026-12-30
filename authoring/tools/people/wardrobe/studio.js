// Offline, asset-only turntable in a Playwright page. No game host is needed.
import * as T from "three";
import { GLTFLoader } from "/examples/jsm/loaders/GLTFLoader.js";

const renderer = new T.WebGLRenderer({ antialias: true, alpha: true, preserveDrawingBuffer: true });
renderer.setClearColor(0, 0);
const loader = new GLTFLoader();
const irises = new Map();
window.installIrises = (images) => Promise.all(images.map(async ([key, url]) => {
  const paint = await new T.TextureLoader().loadAsync(url);
  paint.flipY = false;
  paint.colorSpace = T.SRGBColorSpace;
  irises.set(key, paint);
}));
const scene = new T.Scene();
const clay = new T.MeshStandardMaterial({ color: 0xc7b99e, roughness: 1, side: T.DoubleSide });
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
    if (mesh.morphTargetInfluences) {
      for (const [name, i] of Object.entries(mesh.morphTargetDictionary))
        mesh.morphTargetInfluences[i] = +(name === view.build || name === view.hairFit);
    }
    const material = mesh.material.name;
    if (view.iris && material === "eyes") mesh.material.map = irises.get(view.iris);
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
    if (view.eyes) {
      // Use the same deltas on the beard and the face. Frame by eye
      // height to keep the jaw still on screen when a hat is toggled.
      if (mesh.morphTargetInfluences) {
        const weights = {
          blink_L: +(view.pose === "blink"),
          blink_R: +(view.pose === "blink"),
          mouth_open: view.pose === "open" ? 0.4 : 0,
          mouth_oh: view.pose === "round" ? 0.23 : 0,
          beard_drape: view.beardDrape ?? 0,
        };
        for (const [name, i] of Object.entries(mesh.morphTargetDictionary))
          mesh.morphTargetInfluences[i] = weights[name] ?? mesh.morphTargetInfluences[i];
      }
      continue;
    }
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
  if (!view.eyes && box.isEmpty()) return null;
  const center = box.getCenter(new T.Vector3());
  const size = box.getSize(new T.Vector3());
  // Body studies share a ground line and a single metres-to-pixels ratio.
  const half = view.heightM ? view.heightM / 2 : view.eyes
    ? (view.radius ?? 0.203)
    : Math.max(size.y + Math.abs(tilt) * size.z, (size.x * height) / width) * 0.535;
  if (view.eyes) center.set(0, view.eyes - (half > 0.27 ? 0 : 0.039), 0);
  if (view.heightM) center.y = box.min.y + half - 0.025;
  camera.top = half;
  camera.bottom = -half;
  camera.right = (half * width) / height;
  camera.left = -camera.right;
  camera.position.copy(center).add(new T.Vector3(0, tilt * 6, 6));
  camera.lookAt(center);
  camera.updateProjectionMatrix();
  renderer.setSize(width, height, false);
  scene.overrideMaterial = view.clay ? clay : null;
  renderer.render(scene, camera);
  return renderer.domElement.toDataURL("image/webp", 0.93).split(",")[1];
}

let townIdle;
window.installClips = async (bytes) => {
  townIdle = (await load(bytes)).animations.find((a) => a.name === "idle");
};
const mounted = new Map();
// Consecutive views usually reuse both textures. Reset each independently
// when changing the outfit or toggling the painted shaving shadow.
function paintSlot() {
  let file, map;
  return async (next, image) => {
    if (file === next) return map;
    map?.dispose();
    file = next;
    map = image && (await new T.TextureLoader().loadAsync(image));
    if (map) {
      map.flipY = false;
      map.colorSpace = T.SRGBColorSpace;
    }
    return map;
  };
}
const clothPaint = paintSlot(), facePaint = paintSlot();
async function assemble({ file, bytes }, rest) {
  if (mounted.has(file)) return mounted.get(file);
  const { scene: figure, animations } = await load(bytes);
  const idle = animations.find((a) => a.name === "Standing-Idle") ?? townIdle;
  if (!rest) {
    const player = new T.AnimationMixer(figure);
    player.clipAction(idle).play();
    player.setTime(0.15);
  }
  figure.updateMatrixWorld(true);
  const resources = new Set(),
    parts = [];
  figure.traverse((o) => {
    if (o.isSkinnedMesh) o.skeleton.update();
    if (!o.isMesh) return;
    o.frustumCulled = false;
    parts.push({ mesh: o, map: o.material.map, color: o.material.color.clone() });
    resources.add(o.geometry);
    resources.add(o.material);
    if (o.skeleton) resources.add(o.skeleton);
    for (const x of Object.values(o.material)) if (x?.isTexture) resources.add(x);
  });
  const entry = { figure, parts, resources };
  mounted.set(file, entry);
  return entry;
}
window.photograph = async (request) => {
  const { sources, views, dye, skin } = request;
  for (const [file, piece] of mounted) {
    if (sources.some((s) => s.file === file)) continue;
    for (const resource of piece.resources) {
      resource.dispose();
      if (resource.isTexture) resource.image?.close?.();
    }
    mounted.delete(file);
  }
  const atlas = await clothPaint(request.fabric, request.atlas);
  const complexion = await facePaint(request.facePaint, request.complexion);
  const group = new T.Group(),
    meshes = [],
    pictures = {};
  for (const source of sources) {
    const { figure, parts } = await assemble(source, views[0]?.rest);
    group.add(figure);
    for (const { mesh, color, map } of parts) {
      const mat = mesh.material;
      const tint = mat.name === "skin" ? skin : dye?.[mat.name];
      if (source === sources[0] && mat.name === "figure" && complexion) mat.map = complexion;
      else mat.map = dye?.[mat.name] && atlas ? atlas : map;
      mat.color.copy(color);
      if (tint) mat.color.multiply(new T.Color(...tint));
      meshes.push(mesh);
    }
  }
  scene.add(group);
  for (const view of views) pictures[view.id] = picture(group, meshes, view);
  group.removeFromParent();
  group.clear();
  return pictures;
};
