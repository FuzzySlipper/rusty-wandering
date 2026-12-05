import * as THREE from 'three';
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js';
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js';
import { BLOCK_METRES, type BlockLayer, type KitEntry, type TownBlock } from '../townBlocks';
import { createBlockContents } from './TownBlockContents';

const BACKGROUND = 0x1a211c;
const FIELD_OF_VIEW = 40;
/** How far the camera stands off, in block widths, so the whole block and a pier over the water stay in view. */
const CAMERA_REACH = 1.95;

export interface TownBlockSceneHandle {
  show: (block: TownBlock) => Promise<void>;
  setLayers: (layers: Record<BlockLayer, boolean>) => void;
  dispose: () => void;
}

/** One renderer kept across blocks, so flicking from block to block only swaps the scene's contents. */
export function mountTownBlocks(container: HTMLElement, kit: Record<string, KitEntry>): TownBlockSceneHandle {
  const width = container.clientWidth || 800;
  const height = container.clientHeight || 520;
  const renderer = new THREE.WebGLRenderer({ antialias: true, preserveDrawingBuffer: true });
  renderer.setPixelRatio(window.devicePixelRatio);
  renderer.setSize(width, height);
  renderer.outputColorSpace = THREE.SRGBColorSpace;
  container.replaceChildren(renderer.domElement);

  const scene = new THREE.Scene();
  scene.background = new THREE.Color(BACKGROUND);
  scene.add(new THREE.HemisphereLight(0xf2eee5, 0x39443c, 1.5));
  const sun = new THREE.DirectionalLight(0xffffff, 2);
  sun.position.set(-20, 40, 30);
  scene.add(sun);
  const camera = new THREE.PerspectiveCamera(FIELD_OF_VIEW, width / height, 0.1, 1000);
  const controls = new OrbitControls(camera, renderer.domElement);

  const loader = new GLTFLoader();
  const meshes = new Map<string, Promise<THREE.Object3D>>();
  const contents = createBlockContents(kit, url => {
    if (!meshes.has(url)) meshes.set(url, loader.loadAsync(url).then(gltf => gltf.scene));
    return meshes.get(url)!;
  });
  for (const group of Object.values(contents.layers)) scene.add(group);

  let framed = '';
  const show = (block: TownBlock) => {
    const [wide, deep] = block.size ?? [1, 1];
    if (framed !== `${wide}x${deep}`) {
      framed = `${wide}x${deep}`;
      const centre = new THREE.Vector3((wide * BLOCK_METRES) / 2, 0, (deep * BLOCK_METRES) / 2);
      const reach = Math.max(wide, deep) * BLOCK_METRES;
      camera.position.copy(centre).add(new THREE.Vector3(0.55, 0.85, 1.05).normalize().multiplyScalar(reach * CAMERA_REACH));
      controls.target.copy(centre);
      controls.update();
    }
    return contents.show(block);
  };

  let frame = 0;
  const loop = () => {
    frame = requestAnimationFrame(loop);
    controls.update();
    renderer.render(scene, camera);
  };
  loop();

  const resize = new ResizeObserver(() => {
    const w = container.clientWidth;
    const h = container.clientHeight;
    if (!w || !h) return;
    renderer.setSize(w, h);
    camera.aspect = w / h;
    camera.updateProjectionMatrix();
  });
  resize.observe(container);

  return {
    show,
    setLayers(visible) {
      for (const [name, group] of Object.entries(contents.layers)) group.visible = visible[name as BlockLayer];
    },
    dispose() {
      cancelAnimationFrame(frame);
      resize.disconnect();
      contents.clear();
      controls.dispose();
      renderer.dispose();
    },
  };
}
