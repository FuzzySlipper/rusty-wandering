import * as THREE from 'three';
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js';
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js';
import { TILE_COLOURS, type KitEntry } from '../townBlocks';
import { tileAt, toFrame, toWorld, type StoodPiece, type TownDetail } from '../towns';

const BACKGROUND = 0x1a211c;
const FIELD_OF_VIEW = 40;
const WATER_COLOUR = 0x3f6f9a;
const WATER_OPACITY = 0.72;
const ARRIVAL_COLOUR = 0xf2c94c;
const ARRIVAL_HEIGHT = 6;
/** The natural ground's colours: low and flat, then steep or high over the seat (m). */
const MEADOW = new THREE.Color('#7f9a55');
const BANK = new THREE.Color('#6e6250');
const STEEP_SLOPE = 0.9;
/** How far the camera stands from the grid's middle, in grid diagonals, and how high, as a share of that. */
const CAMERA_REACH = 1.05;
const CAMERA_RISE = 0.75;

/** A town's ground patch: heights and water surfaces (NaN where dry), side² of them, north-west first, rows running south. */
export interface TownGround {
  heights: Float32Array;
  water: Float32Array;
}

export interface TownSceneHandle {
  /** Shows a town; resolves once its kit meshes are in, unless another town was shown meanwhile. */
  show: (town: TownDetail, ground: TownGround) => Promise<void>;
  setPiecesShown: (shown: boolean) => void;
  dispose: () => void;
}

/**
 * One town on its walked ground and water (#11404), its pieces where the game stands them. One renderer is kept across towns, so
 * flicking only swaps the scene's contents; meshes that load after a later town was asked for are dropped (as the blocks page does).
 */
export function mountTown(container: HTMLElement, kit: Record<string, KitEntry>): TownSceneHandle {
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
  sun.position.set(-60, 120, 90);
  scene.add(sun);
  const camera = new THREE.PerspectiveCamera(FIELD_OF_VIEW, width / height, 0.5, 4000);
  const controls = new OrbitControls(camera, renderer.domElement);

  const loader = new GLTFLoader();
  const meshes = new Map<string, Promise<THREE.Object3D>>();
  const mesh = (url: string) => {
    if (!meshes.has(url)) meshes.set(url, loader.loadAsync(url).then(gltf => gltf.scene));
    return meshes.get(url)!;
  };

  const ground = new THREE.Group();
  const pieces = new THREE.Group();
  scene.add(ground, pieces);
  let generation = 0;

  const clear = () => {
    for (const child of [...ground.children]) {
      ground.remove(child);
      child.traverse(object => {
        if (object instanceof THREE.Mesh) {
          object.geometry.dispose();
          (object.material as THREE.Material).dispose();
        }
      });
    }
    // Kit meshes are clones sharing a cached GLB's resources.
    for (const child of [...pieces.children]) pieces.remove(child);
  };

  const show = async (town: TownDetail, patch: TownGround) => {
    const mine = ++generation;
    clear();
    // The scene's origin is the seat, at its pad height, so world coordinates hundreds of kilometres out keep their precision.
    const origin = new THREE.Vector3(town.x, town.height, town.z);
    const { x0, z0, step, side } = town.patch;

    const positions = new Float32Array(side * side * 3);
    const colours = new Float32Array(side * side * 3);
    const colour = new THREE.Color();
    for (let j = 0; j < side; j++)
      for (let i = 0; i < side; i++) {
        const k = j * side + i;
        const x = x0 + i * step;
        const z = z0 + j * step;
        const y = patch.heights[k];
        positions.set([x - origin.x, y - origin.y, z - origin.z], k * 3);
        const { along, across } = toFrame(town, x + step / 2, z + step / 2);
        const letter = tileAt(town, along, across);
        if (letter) colour.set(TILE_COLOURS[letter] ?? '#ff00ff');
        else {
          const east = patch.heights[Math.min(k + 1, j * side + side - 1)] - y;
          const south = patch.heights[Math.min(k + side, side * side - 1)] - y;
          colour.copy(MEADOW).lerp(BANK, Math.min(1, Math.hypot(east, south) / step / STEEP_SLOPE));
        }
        colours.set([colour.r, colour.g, colour.b], k * 3);
      }
    const land: number[] = [];
    const wet: number[] = [];
    for (let j = 0; j + 1 < side; j++)
      for (let i = 0; i + 1 < side; i++) {
        const a = j * side + i;
        const b = a + 1;
        const c = a + side;
        const d = c + 1;
        land.push(a, c, b, b, c, d);
        if (![a, b, c, d].some(k => Number.isNaN(patch.water[k]))) wet.push(a, c, b, b, c, d);
      }
    const terrain = new THREE.BufferGeometry();
    terrain.setAttribute('position', new THREE.BufferAttribute(positions, 3));
    terrain.setAttribute('color', new THREE.BufferAttribute(colours, 3));
    terrain.setIndex(land);
    terrain.computeVertexNormals();
    ground.add(new THREE.Mesh(terrain, new THREE.MeshStandardMaterial({ vertexColors: true, roughness: 1, flatShading: true })));

    if (wet.length) {
      const surface = new Float32Array(side * side * 3);
      for (let k = 0; k < side * side; k++) {
        const water = patch.water[k];
        surface.set([positions[k * 3], (Number.isNaN(water) ? patch.heights[k] : water) - origin.y, positions[k * 3 + 2]], k * 3);
      }
      const sheet = new THREE.BufferGeometry();
      sheet.setAttribute('position', new THREE.BufferAttribute(surface, 3));
      sheet.setIndex(wet);
      sheet.computeVertexNormals();
      ground.add(new THREE.Mesh(sheet, new THREE.MeshStandardMaterial({ color: WATER_COLOUR, transparent: true, opacity: WATER_OPACITY, roughness: 0.3 })));
    }

    // The arrival point: a pin where the traveller stands to come in.
    const arrivalY = patch.heights[Math.round((town.arrival.z - z0) / step) * side + Math.round((town.arrival.x - x0) / step)] ?? town.height;
    const pin = new THREE.Mesh(new THREE.ConeGeometry(0.8, ARRIVAL_HEIGHT, 12), new THREE.MeshBasicMaterial({ color: ARRIVAL_COLOUR }));
    pin.rotation.x = Math.PI;
    pin.position.set(town.arrival.x - origin.x, arrivalY - origin.y + ARRIVAL_HEIGHT / 2, town.arrival.z - origin.z);
    ground.add(pin);

    // Frame the grid from its land side, a little toward its arrival side, looking at its middle.
    const { landward, waterfront, acrossMin, blockMetres, columns, rows } = town.grid;
    const middle = toWorld(town, (landward + waterfront) / 2, acrossMin + (rows * blockMetres) / 2);
    const back = toWorld(town, (landward + waterfront) / 2 - 1, acrossMin + (rows * blockMetres) / 2 + (town.arrival.side === 'north' ? -0.5 : 0.5));
    const reach = Math.hypot(columns, rows) * blockMetres * CAMERA_REACH;
    const target = new THREE.Vector3(middle.x - origin.x, 0, middle.z - origin.z);
    const away = new THREE.Vector3(back.x - middle.x, 0, back.z - middle.z).normalize().multiplyScalar(reach);
    camera.position.copy(target).add(away).add(new THREE.Vector3(0, reach * CAMERA_RISE, 0));
    controls.target.copy(target);
    controls.update();

    const place = async (stood: StoodPiece): Promise<THREE.Object3D | null> => {
      const entry = kit[stood.piece];
      if (!entry) return null;
      const root = (await mesh(entry.mesh)).clone(true);
      root.position.set(stood.at[0] - origin.x, stood.at[1] - origin.y, stood.at[2] - origin.z);
      root.quaternion.set(...stood.turn);
      root.userData.piece = stood.piece;
      return root;
    };
    const roots = await Promise.all([...town.pieces, ...town.edges].map(place));
    if (mine !== generation) return;
    for (const root of roots) if (root) pieces.add(root);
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
    setPiecesShown(shown) {
      pieces.visible = shown;
    },
    dispose() {
      cancelAnimationFrame(frame);
      resize.disconnect();
      clear();
      controls.dispose();
      renderer.dispose();
    },
  };
}
