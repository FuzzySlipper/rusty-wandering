import * as THREE from 'three';
import {
  BLOCK_METRES,
  EDGE_COLOURS,
  MARKER_COLOURS,
  TILE_COLOURS,
  TILE_METRES,
  doorTile,
  furnish,
  slotFill,
  slotInterior,
  type BlockLayer,
  type KitBox,
  type KitEntry,
  type Placement,
  type TownBlock,
  type TownInterior,
} from '../townBlocks';

const WATER_DROP = 0.6;
const TILE_LIFT = 0.02;
const EDGE_BAR = { thick: 0.5, tall: 0.35 };
const SOCKET_SIZE = 1.4;
const MARKER_HEIGHT = 2.4;
const SLOT_COLOUR = 0x6fe0d0;
const ROOM_COLOUR = 0x6fe0d0;
const CLEAR_COLOUR = 0xe07a5f;

/** The block's frame is the scene's: +X east, +Z south, +Y up, yaw about +Y (yaw 90 turns a +Z front to +X). */
const turn = (yawDegrees: number | undefined) => THREE.MathUtils.degToRad(yawDegrees ?? 0);

/** Loads a kit mesh once; each placement takes its own clone. */
export type MeshSource = (url: string) => Promise<THREE.Object3D>;

export interface BlockContents {
  layers: Record<BlockLayer, THREE.Group>;
  /** Shows a block: its overlays at once, its kit meshes once they load, unless another block was shown meanwhile. */
  /** Shows a block, each slot filled by its building in the palette set named, else its first fill (#11468). */
  show: (block: TownBlock, set?: string, variant?: number, upkeep?: string) => Promise<void>;
  /** Shows an interior (#11406) standing in a building at the origin: its room and the places it keeps clear outlined. */
  showInterior: (interior: TownInterior, building: string) => Promise<void>;
  clear: () => void;
}

/**
 * What a town block's 3D view holds, apart from its renderer (#11401): a group a layer, refilled for each block shown. Every show
 * takes a generation; meshes that load after a later show began are dropped, never added, and an obsolete show never touches the
 * layers again, so flicking quickly through blocks on a cold cache always ends on the block last asked for (R11401-2).
 */
export function createBlockContents(kit: Record<string, KitEntry>, mesh: MeshSource, interiors: TownInterior[] = []): BlockContents {
  const layers: Record<BlockLayer, THREE.Group> = {
    pieces: new THREE.Group(),
    ground: new THREE.Group(),
    edges: new THREE.Group(),
    slots: new THREE.Group(),
    markers: new THREE.Group(),
  };
  let generation = 0;

  const clear = () => {
    for (const group of Object.values(layers)) {
      for (const child of [...group.children]) {
        group.remove(child);
        // Kit meshes are clones sharing a cached GLB's resources: only this view's own overlay geometry is freed.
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

  const load = async (piece: string, at: [number, number], yaw: number | undefined, y = 0, upkeep?: string): Promise<THREE.Object3D | null> => {
    const entry = kit[piece];
    if (!entry) return null;
    const root = (await mesh(entry.mesh)).clone(true);
    // A worn or neglected building stands under its wear overlay (#11486), in its own frame.
    const wear = upkeep ? entry.wear?.[upkeep] : undefined;
    if (wear) root.add((await mesh(wear)).clone(true));
    // A mill's wheel and pit (#11487) stand about its axle, at the water the kit builds for: a town lifts them to its own.
    if (entry.wheel) {
      for (const part of [entry.wheel.mesh, entry.wheel.pit]) {
        const placed = (await mesh(part)).clone(true);
        placed.position.set(...entry.wheel.axle);
        root.add(placed);
      }
    }
    root.position.set(at[0], y, at[1]);
    root.rotation.y = turn(yaw);
    root.userData.piece = piece;
    return root;
  };

  const show = async (block: TownBlock, set?: string, variant?: number, upkeep?: string) => {
    const mine = ++generation;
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
      const loop = owned(new THREE.LineLoop(outline, new THREE.LineBasicMaterial({ color: SLOT_COLOUR })));
      loop.position.set(building.at[0], 0, building.at[1]);
      loop.rotation.y = turn(building.yaw);
      layers.slots.add(loop);
      const fill = kit[slotFill(building, kit, set, variant) ?? ''];
      if (fill?.entrance) {
        const [x, z] = doorTile(building, fill.entrance);
        const post = owned(new THREE.Mesh(new THREE.CylinderGeometry(0.25, 0.25, 1.6), new THREE.MeshBasicMaterial({ color: SLOT_COLOUR })));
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
      const colour = MARKER_COLOURS[marker.kind] ?? '#ff00ff';
      const pin = owned(new THREE.Group());
      const pole = new THREE.Mesh(new THREE.CylinderGeometry(0.06, 0.06, MARKER_HEIGHT), new THREE.MeshBasicMaterial({ color: colour }));
      pole.position.y = MARKER_HEIGHT / 2;
      const head = new THREE.Mesh(new THREE.ConeGeometry(0.45, 1.1, 12), new THREE.MeshBasicMaterial({ color: colour }));
      head.rotation.x = Math.PI / 2;
      head.position.set(0, MARKER_HEIGHT, 0.4);
      pin.add(pole, head);
      pin.position.set(marker.at[0], 0, marker.at[1]);
      pin.rotation.y = turn(marker.yaw);
      layers.markers.add(pin);
    }

    // A building with a room shows the first interior of its trade that fits it, as a town's second draw would (#11406).
    const furnished: Placement[] = (block.buildings ?? []).flatMap(building => {
      const interior = slotInterior(building, { kit, interiors }, set, variant);
      return interior ? furnish(interior, kit[slotFill(building, kit, set, variant)!], building.at, building.yaw) : [];
    });
    const roots = await Promise.all([
      ...(block.buildings ?? []).filter(building => building.fill.length).map(building => load(slotFill(building, kit, set, variant)!, building.at, building.yaw, 0, upkeep)),
      ...(block.pieces ?? []).map(piece => load(piece.piece, piece.at, piece.yaw)),
      ...furnished.map(placed => load(placed.piece, placed.at, placed.yaw, placed.y)),
    ]);
    // A later show owns the layers now: this one's meshes are dropped, and nothing of the later block is touched.
    if (mine !== generation) return;
    for (const root of roots) if (root) layers.pieces.add(root);
  };

  const outline = (box: KitBox, colour: number) => {
    const size = box.max.map((value, axis) => value - box.min[axis]) as [number, number, number];
    const edges = owned(new THREE.LineSegments(new THREE.EdgesGeometry(new THREE.BoxGeometry(...size)), new THREE.LineBasicMaterial({ color: colour })));
    edges.position.set(...(box.min.map((value, axis) => value + size[axis] / 2) as [number, number, number]));
    return edges;
  };

  const showInterior = async (interior: TownInterior, building: string) => {
    const mine = ++generation;
    clear();
    const entry = kit[building];
    if (!entry) return;
    const floor = owned(new THREE.Mesh(new THREE.PlaneGeometry(12, 12).rotateX(-Math.PI / 2), new THREE.MeshStandardMaterial({ color: TILE_COLOURS.S, roughness: 1 })));
    layers.ground.add(floor);
    if (entry.space) layers.slots.add(outline(entry.space, ROOM_COLOUR));
    for (const kept of entry.clear ?? []) layers.markers.add(outline(kept, CLEAR_COLOUR));
    if (entry.keeper) {
      const keeper = owned(new THREE.Mesh(new THREE.CapsuleGeometry(0.25, 1.1), new THREE.MeshBasicMaterial({ color: MARKER_COLOURS.keeper, transparent: true, opacity: 0.6 })));
      keeper.position.set(entry.keeper[0], 0.8 + entry.keeper[1], entry.keeper[2]);
      layers.markers.add(keeper);
    }
    const roots = await Promise.all([load(building, [0, 0], 0), ...furnish(interior, entry, [0, 0], 0).map(placed => load(placed.piece, placed.at, placed.yaw, placed.y))]);
    if (mine !== generation) return;
    for (const root of roots) if (root) layers.pieces.add(root);
  };

  return { layers, show, showInterior, clear };
}
