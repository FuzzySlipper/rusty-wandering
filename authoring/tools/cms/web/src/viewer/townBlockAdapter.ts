import type { BlockEditConstraints, BlockLayerSpec, BlockPlacement, Vec3Tuple } from '@asset-studio/viewer-block';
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
  type BlockSide,
  type KitBox,
  type KitEntry,
  type TownBlock,
  type TownInterior,
} from '../townBlocks';

/**
 * What a town block means on @asset-studio/viewer-block (#11401, #11517): its buildings, pieces and markers as placements
 * the host loads and the editor moves, and its 2 m ground tiles, edges, street sockets, slot outlines, doors and keepers as
 * overlays. The block's frame is the scene's: +X east, +Z south, +Y up, yaw about +Y (yaw 90 turns a +Z front to +X).
 */

const WATER_DROP = 0.6;
const TILE_LIFT = 0.02;
const EDGE_BAR = { thick: 0.5, tall: 0.35 };
const SOCKET_SIZE = 1.4;
const MARKER_HEIGHT = 2.4;
const SLOT_COLOUR = 0x6fe0d0;
const ROOM_COLOUR = 0x6fe0d0;
const CLEAR_COLOUR = 0xe07a5f;
const MISSING_COLOUR = 0xff00ff;
/** How far a piece may stand out over a water side: a pier's length (TownBlock.Reach). */
const PIER_REACH = 12;
/** The validator's snap (TownBlock.Snap) and yaw step (TownBlock.YawStep): the editor moves in these. */
export const SNAP_METRES = 0.5;
export const YAW_STEP = 15;

export const BLOCK_LAYERS: Array<BlockLayerSpec & { id: BlockLayer }> = [
  { id: 'pieces', label: 'Kit meshes', color: '#c9b99a' },
  { id: 'ground', label: 'Ground tiles', color: TILE_COLOURS.Y },
  { id: 'edges', label: 'Edges and street sockets', color: EDGE_COLOURS.street },
  { id: 'slots', label: 'Building footprints and doors', color: '#6fe0d0' },
  { id: 'markers', label: 'Markers and keepers', color: MARKER_COLOURS.arrival },
];

/** What the shown buildings are made of: their palette set and variant (#11468, #11488), and their upkeep (#11486). */
export interface BlockLook {
  set?: string;
  variant?: number;
  upkeep?: string;
}

/** A script that lays some of a block's pieces (garden_pieces.py, #11423): the editor leaves them as it laid them. */
export interface GeneratedPieces {
  prefixes: string[];
  by: string;
}

/** The script that lays a piece, if one does. */
export function generatedBy(piece: string, generated: readonly GeneratedPieces[] = []): string | undefined {
  return generated.find(rule => rule.prefixes.some(prefix => piece.startsWith(prefix)))?.by;
}

/** A placement's id names what it is in the block: `building:SLOT`, `piece:INDEX`, `marker:INDEX`. */
export type ElementRef = { kind: 'building'; slot: string } | { kind: 'piece'; index: number } | { kind: 'marker'; index: number };

export function elementId(ref: ElementRef): string {
  return ref.kind === 'building' ? `building:${ref.slot}` : `${ref.kind}:${ref.index}`;
}

export function elementOf(id: string): ElementRef | null {
  const [kind, rest] = [id.slice(0, id.indexOf(':')), id.slice(id.indexOf(':') + 1)];
  if (kind === 'building') return { kind, slot: rest };
  if ((kind === 'piece' || kind === 'marker') && /^\d+$/.test(rest)) return { kind, index: Number(rest) };
  return null;
}

const box = (size: Vec3Tuple, colour: number, opacity = 1) =>
  new THREE.Mesh(new THREE.BoxGeometry(...size), new THREE.MeshBasicMaterial({ color: colour, transparent: opacity < 1, opacity }));

/** A kit piece the kit lacks: a magenta box of its footprint (or a metre), so it can still be picked and moved. */
function missing(bounds: KitBox | undefined, footprint?: [number, number]) {
  return () => {
    const size: Vec3Tuple = footprint ? [footprint[0], 3, footprint[1]] : bounds ? (bounds.max.map((v, i) => Math.max(0.2, v - bounds.min[i])) as Vec3Tuple) : [1, 1, 1];
    const mesh = box(size, MISSING_COLOUR, 0.45);
    mesh.position.y = size[1] / 2;
    return mesh;
  };
}

/** A slot with nothing to fill it yet (a lot): a low box of its footprint, so it can still be picked and moved. */
function emptySlot(footprint: [number, number]) {
  return () => {
    const mesh = box([footprint[0], 0.3, footprint[1]], SLOT_COLOUR, 0.25);
    mesh.position.y = 0.15;
    return mesh;
  };
}

function markerPin(kind: string) {
  return () => {
    const colour = MARKER_COLOURS[kind] ?? '#ff00ff';
    const pin = new THREE.Group();
    const pole = new THREE.Mesh(new THREE.CylinderGeometry(0.06, 0.06, MARKER_HEIGHT), new THREE.MeshBasicMaterial({ color: colour }));
    pole.position.y = MARKER_HEIGHT / 2;
    const head = new THREE.Mesh(new THREE.ConeGeometry(0.45, 1.1, 12), new THREE.MeshBasicMaterial({ color: colour }));
    head.rotation.x = Math.PI / 2;
    head.position.set(0, MARKER_HEIGHT, 0.4);
    pin.add(pole, head);
    return pin;
  };
}

/** The kit meshes a building stands in: its wear overlay at an upkeep (#11486), and a mill's wheel and pit at its axle (#11487). */
function buildingAttachments(entry: KitEntry | undefined, upkeep?: string): BlockPlacement['attachments'] {
  const attachments: NonNullable<BlockPlacement['attachments']> = [];
  const wear = upkeep ? entry?.wear?.[upkeep] : undefined;
  if (wear) attachments.push({ url: wear });
  if (entry?.wheel) for (const url of [entry.wheel.mesh, entry.wheel.pit]) attachments.push({ url, offset: entry.wheel.axle });
  return attachments;
}

/**
 * A block's placements: each building slot filled as the look asks, each loose piece and each marker, all movable on the
 * validator's snap; and each room furnished by the first interior of its trade that fits (#11406), which follows its building.
 */
export function blockPlacements(
  block: TownBlock,
  kit: Record<string, KitEntry>,
  interiors: TownInterior[],
  look: BlockLook = {},
  generated: readonly GeneratedPieces[] = [],
): BlockPlacement[] {
  const placements: BlockPlacement[] = [];
  for (const building of block.buildings ?? []) {
    const fill = slotFill(building, kit, look.set, look.variant);
    const entry = fill ? kit[fill] : undefined;
    placements.push({
      id: elementId({ kind: 'building', slot: building.slot }),
      layer: 'pieces',
      label: `${building.slot} (${fill ?? 'no fill'})`,
      url: entry?.mesh,
      position: [building.at[0], 0, building.at[1]],
      yawDeg: building.yaw ?? 0,
      attachments: buildingAttachments(entry, look.upkeep),
      fallbackObject: entry ? undefined : fill ? missing(undefined, building.footprint) : emptySlot(building.footprint),
      userData: { kind: 'building', slot: building.slot },
    });
    const interior = slotInterior(building, { kit, interiors }, look.set, look.variant);
    if (interior && entry) {
      furnish(interior, entry, building.at, building.yaw).forEach((placed, index) =>
        placements.push({
          id: `furnish:${building.slot}:${index}`,
          layer: 'pieces',
          label: `${placed.piece} (${interior.key})`,
          url: kit[placed.piece]?.mesh,
          position: [placed.at[0], placed.y, placed.at[1]],
          yawDeg: placed.yaw,
          fallbackObject: kit[placed.piece] ? undefined : missing(undefined),
          canTranslate: false,
          readOnly: true,
          userData: { kind: 'furnishing', interior: interior.key },
        }),
      );
    }
  }
  (block.pieces ?? []).forEach((piece, index) => {
    const entry = kit[piece.piece];
    const by = generatedBy(piece.piece, generated);
    placements.push({
      id: elementId({ kind: 'piece', index }),
      layer: 'pieces',
      label: piece.piece,
      url: entry?.mesh,
      position: [piece.at[0], 0, piece.at[1]],
      yawDeg: piece.yaw ?? 0,
      fallbackObject: entry ? undefined : missing(undefined),
      readOnly: Boolean(by),
      userData: { kind: 'piece', index, generatedBy: by },
    });
  });
  (block.markers ?? []).forEach((marker, index) =>
    placements.push({
      id: elementId({ kind: 'marker', index }),
      layer: 'markers',
      label: `${marker.kind} marker`,
      position: [marker.at[0], 0, marker.at[1]],
      yawDeg: marker.yaw ?? 0,
      fallbackObject: markerPin(marker.kind),
      userData: { kind: 'marker', index },
    }),
  );
  return placements;
}

const turn = (yawDegrees: number | undefined) => THREE.MathUtils.degToRad(yawDegrees ?? 0);

/** A block's overlays by layer: the ground in 2 m tiles with its grid, the edges and street sockets, slot outlines, doors and keepers. */
export function blockOverlays(block: TownBlock, kit: Record<string, KitEntry>, look: BlockLook = {}): Array<{ layer: BlockLayer; object: THREE.Object3D }> {
  const out: Array<{ layer: BlockLayer; object: THREE.Object3D }> = [];
  const [wide, deep] = block.size ?? [1, 1];
  const width = wide * BLOCK_METRES;
  const depth = deep * BLOCK_METRES;

  // Ground: one flat quad a tile, water a little lower, with the 2 m grid over it. Each quad owns its geometry and material,
  // since the host frees every overlay it is handed.
  const ground = new THREE.Group();
  block.ground.forEach((row, r) =>
    [...row].forEach((letter, c) => {
      const water = letter === 'W';
      const quad = new THREE.Mesh(
        new THREE.PlaneGeometry(TILE_METRES, TILE_METRES).rotateX(-Math.PI / 2),
        new THREE.MeshStandardMaterial({ color: TILE_COLOURS[letter] ?? '#ff00ff', roughness: 1, transparent: water, opacity: water ? 0.75 : 1 }),
      );
      quad.position.set((c + 0.5) * TILE_METRES, water ? -WATER_DROP : TILE_LIFT, (r + 0.5) * TILE_METRES);
      ground.add(quad);
    }),
  );
  const lines: number[] = [];
  for (let x = 0; x <= width; x += TILE_METRES) lines.push(x, 0.05, 0, x, 0.05, depth);
  for (let z = 0; z <= depth; z += TILE_METRES) lines.push(0, 0.05, z, width, 0.05, z);
  const grid = new THREE.BufferGeometry();
  grid.setAttribute('position', new THREE.Float32BufferAttribute(lines, 3));
  ground.add(new THREE.LineSegments(grid, new THREE.LineBasicMaterial({ color: 0x000000, transparent: true, opacity: 0.18 })));
  out.push({ layer: 'ground', object: ground });

  // Edges: a bar along each side in its kind's colour, and a block at each street socket.
  const sides: Record<BlockSide, { from: [number, number]; to: [number, number] }> = {
    north: { from: [0, 0], to: [width, 0] },
    east: { from: [width, 0], to: [width, depth] },
    south: { from: [0, depth], to: [width, depth] },
    west: { from: [0, 0], to: [0, depth] },
  };
  for (const [side, line] of Object.entries(sides) as Array<[BlockSide, (typeof sides)[BlockSide]]>) {
    const kind = block.edges[side];
    const length = Math.hypot(line.to[0] - line.from[0], line.to[1] - line.from[1]);
    const alongX = line.from[1] === line.to[1];
    const bar = box(alongX ? [length, EDGE_BAR.tall, EDGE_BAR.thick] : [EDGE_BAR.thick, EDGE_BAR.tall, length], new THREE.Color(EDGE_COLOURS[kind] ?? '#ff00ff').getHex());
    bar.position.set((line.from[0] + line.to[0]) / 2, EDGE_BAR.tall / 2, (line.from[1] + line.to[1]) / 2);
    out.push({ layer: 'edges', object: bar });
    if (kind !== 'street') continue;
    for (let start = 0; start < length; start += BLOCK_METRES) {
      const middle = start + BLOCK_METRES / 2;
      const socket = box([SOCKET_SIZE, SOCKET_SIZE, SOCKET_SIZE], new THREE.Color(EDGE_COLOURS.street).getHex());
      socket.position.set(alongX ? middle : line.from[0], SOCKET_SIZE / 2, alongX ? line.from[1] : middle);
      out.push({ layer: 'edges', object: socket });
    }
  }

  // Building slots: the footprint an interior fills, a post on the street tile its door opens onto, and where its keeper stands.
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
    const loop = new THREE.LineLoop(outline, new THREE.LineBasicMaterial({ color: SLOT_COLOUR }));
    loop.position.set(building.at[0], 0, building.at[1]);
    loop.rotation.y = turn(building.yaw);
    out.push({ layer: 'slots', object: loop });
    const fill = kit[slotFill(building, kit, look.set, look.variant) ?? ''];
    if (fill?.entrance) {
      const [x, z] = doorTile(building, fill.entrance);
      const post = new THREE.Mesh(new THREE.CylinderGeometry(0.25, 0.25, 1.6), new THREE.MeshBasicMaterial({ color: SLOT_COLOUR }));
      post.position.set(x, 0.8, z);
      out.push({ layer: 'slots', object: post });
    }
    if (fill?.keeper) {
      const keeper = new THREE.Mesh(new THREE.CapsuleGeometry(0.25, 1.1), new THREE.MeshBasicMaterial({ color: MARKER_COLOURS.keeper }));
      const local = new THREE.Vector3(fill.keeper[0], 0.8, fill.keeper[2]).applyAxisAngle(new THREE.Vector3(0, 1, 0), turn(building.yaw));
      keeper.position.set(building.at[0] + local.x, 0.8, building.at[1] + local.z);
      out.push({ layer: 'markers', object: keeper });
    }
  }
  return out;
}

/** An interior (#11406) standing in a kit building at the origin: the building and its fittings, read-only. */
export function interiorPlacements(interior: TownInterior, building: string, kit: Record<string, KitEntry>): BlockPlacement[] {
  const entry = kit[building];
  if (!entry) return [];
  return [
    { id: `interior-building:${building}`, layer: 'pieces', label: building, url: entry.mesh, position: [0, 0, 0], readOnly: true, canTranslate: false },
    ...furnish(interior, entry, [0, 0], 0).map((placed, index) => ({
      id: `furnish:${index}`,
      layer: 'pieces',
      label: placed.piece,
      url: kit[placed.piece]?.mesh,
      position: [placed.at[0], placed.y, placed.at[1]] as Vec3Tuple,
      yawDeg: placed.yaw,
      fallbackObject: kit[placed.piece] ? undefined : missing(undefined),
      readOnly: true,
      canTranslate: false,
    })),
  ];
}

/** An interior's overlays: a floor, its building's room outlined, the places it keeps clear, and its keeper. */
export function interiorOverlays(building: string, kit: Record<string, KitEntry>): Array<{ layer: BlockLayer; object: THREE.Object3D }> {
  const entry = kit[building];
  if (!entry) return [];
  const outline = (room: KitBox, colour: number) => {
    const size = room.max.map((value, axis) => value - room.min[axis]) as Vec3Tuple;
    const edges = new THREE.LineSegments(new THREE.EdgesGeometry(new THREE.BoxGeometry(...size)), new THREE.LineBasicMaterial({ color: colour }));
    edges.position.set(...(room.min.map((value, axis) => value + size[axis] / 2) as Vec3Tuple));
    return edges;
  };
  const out: Array<{ layer: BlockLayer; object: THREE.Object3D }> = [
    { layer: 'ground', object: new THREE.Mesh(new THREE.PlaneGeometry(12, 12).rotateX(-Math.PI / 2), new THREE.MeshStandardMaterial({ color: TILE_COLOURS.S, roughness: 1 })) },
  ];
  if (entry.space) out.push({ layer: 'slots', object: outline(entry.space, ROOM_COLOUR) });
  for (const kept of entry.clear ?? []) out.push({ layer: 'markers', object: outline(kept, CLEAR_COLOUR) });
  if (entry.keeper) {
    const keeper = new THREE.Mesh(new THREE.CapsuleGeometry(0.25, 1.1), new THREE.MeshBasicMaterial({ color: MARKER_COLOURS.keeper, transparent: true, opacity: 0.6 }));
    keeper.position.set(entry.keeper[0], 0.8 + entry.keeper[1], entry.keeper[2]);
    out.push({ layer: 'markers', object: keeper });
  }
  return out;
}

/** How the editor moves a block's elements: on the validator's snap and yaw step, on the ground, inside the block or out over its water. */
export function editConstraints(block: TownBlock): BlockEditConstraints {
  const [wide, deep] = block.size ?? [1, 1];
  const reach = (side: BlockSide) => (block.edges[side] === 'water' ? PIER_REACH : 0);
  return {
    gridSnapM: SNAP_METRES,
    yawSnapDeg: YAW_STEP,
    planeOnlyXZ: true,
    bounds: { min: [-reach('west'), -10, -reach('north')], max: [wide * BLOCK_METRES + reach('east'), 10, deep * BLOCK_METRES + reach('south')] },
  };
}

/** The block with one element moved to a point and turned to a yaw: what the editor's drag, or the inspector's fields, commit. */
export function moved(block: TownBlock, id: string, at: [number, number], yaw: number): TownBlock {
  const ref = elementOf(id);
  const next = structuredClone(block);
  const element =
    ref?.kind === 'building' ? next.buildings?.find(candidate => candidate.slot === ref.slot) : ref?.kind === 'piece' ? next.pieces?.[ref.index] : ref ? next.markers?.[ref.index] : undefined;
  if (element) {
    element.at = at;
    // The files leave a yaw of 0 out.
    if (yaw) element.yaw = yaw;
    else delete element.yaw;
  }
  return next;
}

/** Where an element stands and its yaw. */
export function placementOf(block: TownBlock, id: string): { at: [number, number]; yaw: number } | null {
  const ref = elementOf(id);
  const found =
    ref?.kind === 'building' ? block.buildings?.find(candidate => candidate.slot === ref.slot) : ref?.kind === 'piece' ? block.pieces?.[ref.index] : ref ? block.markers?.[ref.index] : undefined;
  return found ? { at: [...found.at] as [number, number], yaw: found.yaw ?? 0 } : null;
}

/** The block's file as authored: without what the listing adds (its file, missing pieces, a read error). */
export function authored(block: TownBlock): Omit<TownBlock, 'file' | 'missing' | 'error'> {
  const { file: _file, missing: _missing, error: _error, ...rest } = block;
  return rest;
}
