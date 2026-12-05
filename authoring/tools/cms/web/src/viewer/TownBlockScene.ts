import * as THREE from 'three';
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js';
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js';
import type { Group } from 'three';
import {
  BLOCK_METRES,
  EDGE_COLOURS,
  MARKER_COLOURS,
  TILE_COLOURS,
  TILE_METRES,
  doorTile,
  type BlockLayer,
  type KitEntry,
  type TownBlock,
} from '../townBlocks';

const BACKGROUND = 0x1a211c;
const FIELD_OF_VIEW = 40;
const TILE_LIFT = 0.02;
const WATER_DROP = 0.6;
const EDGE_BAR = { thick: 0.5, tall: 0.35 };
const SOCKET_SIZE = 1.4;
const MARKER_HEIGHT = 2.4;
/** How far the camera stands off, in block widths, so the whole block and a pier over the water stay in view. */
const CAMERA_REACH = 1.95;

/** The block's frame is the scene's: +X east, +Z south, +Y up, yaw about +Y (yaw 90 turns a +Z front to +X). */
const turn = (yawDegrees: number | undefined) => THREE.MathUtils.degToRad(yawDegrees ?? 0);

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
  const meshes = new Map<string, Promise<Group>>();
  const mesh = (url: string) => {
    if (!meshes.has(url)) meshes.set(url, loader.loadAsync(url).then(gltf => gltf.scene));
    return meshes.get(url)!;
  };

  const layers: Record<BlockLayer, THREE.Group> = {
    pieces: new THREE.Group(),
    ground: new THREE.Group(),
    edges: new THREE.Group(),
    slots: new THREE.Group(),
    markers: new THREE.Group(),
  };
  for (const group of Object.values(layers)) scene.add(group);
  let shown = '';
  let framed = '';

  const clear = () => {
    for (const group of Object.values(layers)) {
      for (const child of [...group.children]) {
        group.remove(child);
        // Kit meshes are shared clones of cached GLBs: only this scene's own overlay geometry is freed.
        if (child.userData.owned)
          child.traverse(object => {
            if (object instanceof THREE.Mesh || object instanceof THREE.Line) {
              object.geometry.dispose();
              (object.material as THREE.Material).dispose();
            }
          });
      }
    }
  };

  const owned = <T extends THREE.Object3D>(object: T): T => {
    object.userData.owned = true;
    return object;
  };

  const place = async (piece: string, at: [number, number], yaw: number | undefined, group: THREE.Group) => {
    const entry = kit[piece];
    if (!entry) return;
    const root = (await mesh(entry.mesh)).clone(true);
    root.position.set(at[0], 0, at[1]);
    root.rotation.y = turn(yaw);
    group.add(root);
  };

  const show = async (block: TownBlock) => {
    shown = block.key;
    clear();
    const [wide, deep] = block.size ?? [1, 1];
    const width = wide * BLOCK_METRES;
    const depth = deep * BLOCK_METRES;

    // Ground: one flat quad a tile, water a little lower, with the 2 m grid over it.
    const tile = new THREE.PlaneGeometry(TILE_METRES, TILE_METRES).rotateX(-Math.PI / 2);
    const materials = new Map<string, THREE.Material>();
    block.ground.forEach((row, r) =>
      [...row].forEach((letter, c) => {
        if (!materials.has(letter))
          materials.set(letter, new THREE.MeshStandardMaterial({ color: TILE_COLOURS[letter] ?? '#ff00ff', roughness: 1, transparent: letter === 'W', opacity: letter === 'W' ? 0.75 : 1 }));
        // Quads share one geometry and a material a letter; disposing a shared one twice is harmless.
        const quad = owned(new THREE.Mesh(tile, materials.get(letter)!));
        quad.position.set((c + 0.5) * TILE_METRES, letter === 'W' ? -WATER_DROP : TILE_LIFT, (r + 0.5) * TILE_METRES);
        layers.ground.add(quad);
      }),
    );
    const lines: number[] = [];
    for (let x = 0; x <= width; x += TILE_METRES) lines.push(x, 0.05, 0, x, 0.05, depth);
    for (let z = 0; z <= depth; z += TILE_METRES) lines.push(0, 0.05, z, width, 0.05, z);
    const grid = new THREE.BufferGeometry();
    grid.setAttribute('position', new THREE.Float32BufferAttribute(lines, 3));
    layers.ground.add(owned(new THREE.LineSegments(grid, new THREE.LineBasicMaterial({ color: 0x000000, transparent: true, opacity: 0.18 }))));

    // Edges: a bar along each side in its kind's colour, and a block at each street socket.
    const sides: Record<string, { from: [number, number]; to: [number, number] }> = {
      north: { from: [0, 0], to: [width, 0] },
      east: { from: [width, 0], to: [width, depth] },
      south: { from: [0, depth], to: [width, depth] },
      west: { from: [0, 0], to: [0, depth] },
    };
    for (const [side, line] of Object.entries(sides)) {
      const kind = block.edges[side as keyof TownBlock['edges']];
      const length = Math.hypot(line.to[0] - line.from[0], line.to[1] - line.from[1]);
      const alongX = line.from[1] === line.to[1];
      const bar = owned(
        new THREE.Mesh(
          new THREE.BoxGeometry(alongX ? length : EDGE_BAR.thick, EDGE_BAR.tall, alongX ? EDGE_BAR.thick : length),
          new THREE.MeshBasicMaterial({ color: EDGE_COLOURS[kind] ?? '#ff00ff' }),
        ),
      );
      bar.position.set((line.from[0] + line.to[0]) / 2, EDGE_BAR.tall / 2, (line.from[1] + line.to[1]) / 2);
      layers.edges.add(bar);
      if (kind !== 'street') continue;
      for (let start = 0; start < length; start += BLOCK_METRES) {
        const middle = start + BLOCK_METRES / 2;
        const socket = owned(new THREE.Mesh(new THREE.BoxGeometry(SOCKET_SIZE, SOCKET_SIZE, SOCKET_SIZE), new THREE.MeshBasicMaterial({ color: EDGE_COLOURS.street })));
        socket.position.set(alongX ? middle : line.from[0], SOCKET_SIZE / 2, alongX ? line.from[1] : middle);
        layers.edges.add(socket);
      }
    }

    // Building slots: the footprint an interior fills, and a post on the street tile its door opens onto.
    for (const building of block.buildings ?? []) {
      const [across, deepness] = building.footprint;
      const outline = new THREE.BufferGeometry().setFromPoints(
        [
          [-across / 2, -deepness / 2],
          [across / 2, -deepness / 2],
          [across / 2, deepness / 2],
          [-across / 2, deepness / 2],
        ].map(([x, z]) => new THREE.Vector3(x, 0.08, z)),
      );
      const loop = owned(new THREE.LineLoop(outline, new THREE.LineBasicMaterial({ color: 0x6fe0d0 })));
      loop.position.set(building.at[0], 0, building.at[1]);
      loop.rotation.y = turn(building.yaw);
      layers.slots.add(loop);
      const fill = kit[building.fill[0]];
      if (fill?.entrance) {
        const [x, z] = doorTile(building, fill.entrance);
        const post = owned(new THREE.Mesh(new THREE.CylinderGeometry(0.25, 0.25, 1.6), new THREE.MeshBasicMaterial({ color: 0x6fe0d0 })));
        post.position.set(x, 0.8, z);
        layers.slots.add(post);
      }
      if (fill?.keeper) {
        const keeper = owned(new THREE.Mesh(new THREE.CapsuleGeometry(0.25, 1.1), new THREE.MeshBasicMaterial({ color: MARKER_COLOURS.keeper })));
        const local = new THREE.Vector3(fill.keeper[0], 0.8, fill.keeper[2]).applyAxisAngle(new THREE.Vector3(0, 1, 0), turn(building.yaw));
        keeper.position.set(building.at[0] + local.x, 0.8, building.at[1] + local.z);
        layers.markers.add(keeper);
      }
    }

    // Markers: a cone pointing the marker's yaw (from +Z), coloured by kind.
    for (const marker of block.markers ?? []) {
      const pin = owned(new THREE.Group());
      const pole = new THREE.Mesh(new THREE.CylinderGeometry(0.06, 0.06, MARKER_HEIGHT), new THREE.MeshBasicMaterial({ color: MARKER_COLOURS[marker.kind] ?? '#ff00ff' }));
      pole.position.y = MARKER_HEIGHT / 2;
      const head = new THREE.Mesh(new THREE.ConeGeometry(0.45, 1.1, 12), new THREE.MeshBasicMaterial({ color: MARKER_COLOURS[marker.kind] ?? '#ff00ff' }));
      head.rotation.x = Math.PI / 2;
      head.position.set(0, MARKER_HEIGHT, 0.4);
      pin.add(pole, head);
      pin.position.set(marker.at[0], 0, marker.at[1]);
      pin.rotation.y = turn(marker.yaw);
      layers.markers.add(pin);
    }

    if (framed !== `${wide}x${deep}`) {
      framed = `${wide}x${deep}`;
      const centre = new THREE.Vector3(width / 2, 0, depth / 2);
      const reach = Math.max(width, depth);
      camera.position.copy(centre).add(new THREE.Vector3(0.55, 0.85, 1.05).normalize().multiplyScalar(reach * CAMERA_REACH));
      controls.target.copy(centre);
      controls.update();
    }

    const key = block.key;
    await Promise.all([
      ...(block.buildings ?? []).filter(building => building.fill.length).map(building => place(building.fill[0], building.at, building.yaw, layers.pieces)),
      ...(block.pieces ?? []).map(piece => place(piece.piece, piece.at, piece.yaw, layers.pieces)),
    ]);
    // A block shown after this one began loading keeps the scene: drop what arrived late.
    if (shown !== key) clear();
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
      for (const [name, group] of Object.entries(layers)) group.visible = visible[name as BlockLayer];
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
