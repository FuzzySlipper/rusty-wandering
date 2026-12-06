/**
 * Town blocks as /api/towns/blocks serves them (#11401). The format and its rules are documented in
 * authoring/tools/towns/README.md ("Town blocks"); the product's validator (Modules/Towns/TownBlocks.cs) enforces them.
 */

export type BlockSide = 'north' | 'east' | 'south' | 'west';
export type BlockEdge = 'street' | 'open' | 'water' | 'rim';

export interface BlockBuilding {
  slot: string;
  type: string;
  at: [number, number];
  yaw?: number;
  footprint: [number, number];
  fill: string[];
  service?: string;
}

export interface BlockPiece {
  piece: string;
  at: [number, number];
  yaw?: number;
  attached?: boolean;
}

export interface BlockMarker {
  kind: string;
  at: [number, number];
  yaw?: number;
}

export interface TownBlock {
  key: string;
  role: string;
  size?: [number, number];
  edges: Record<BlockSide, BlockEdge>;
  ground: string[];
  buildings?: BlockBuilding[];
  pieces?: BlockPiece[];
  markers?: BlockMarker[];
  file: string;
  missing?: string[];
  error?: string;
}

export interface KitEntry {
  kind: string;
  mesh: string;
  bounds?: { min: [number, number, number]; max: [number, number, number] };
  entrance?: [number, number, number] | null;
  keeper?: [number, number, number] | null;
}

export interface TownBlocksDocument {
  blocks: TownBlock[];
  kit: Record<string, KitEntry>;
  blockMetres: number;
  tileMetres: number;
}

export type BlockLayer = 'pieces' | 'ground' | 'edges' | 'slots' | 'markers';

export const BLOCK_METRES = 32;
export const TILE_METRES = 2;
/** How far in front of a building's footprint its door's street tile is read (TownBlock.DoorStep). */
export const DOOR_STEP = 1;

export const TILE_NAMES: Record<string, string> = { S: 'street', L: 'lane', Y: 'yard', G: 'garden', R: 'grass', T: 'terrain', W: 'water' };
export const TILE_COLOURS: Record<string, string> = { S: '#b9a888', L: '#a08a66', Y: '#8c7a5e', G: '#5f7f3e', R: '#87a35a', T: '#6e6250', W: '#3f6f9a' };
export const EDGE_COLOURS: Record<string, string> = { street: '#e0a83a', open: '#9aa39c', water: '#4aa3e8', rim: '#d0503f' };
export const MARKER_COLOURS: Record<string, string> = { arrival: '#f2c94c', counter: '#d05ad0', lamp: '#fff27a', camera: '#ffffff', keeper: '#e07a5f' };

/** A point of a placement's own frame (x across, z toward its front) in the block's frame: TownBlock.Place. */
export function place(at: [number, number], yawDegrees: number | undefined, local: [number, number]): [number, number] {
  const yaw = ((yawDegrees ?? 0) * Math.PI) / 180;
  const cos = Math.cos(yaw);
  const sin = Math.sin(yaw);
  return [at[0] + local[0] * cos + local[1] * sin, at[1] - local[0] * sin + local[1] * cos];
}

/** The point a building's door opens onto: DOOR_STEP in front of its footprint, across at the entrance's x. */
export function doorTile(building: BlockBuilding, entrance: [number, number, number]): [number, number] {
  return place(building.at, building.yaw, [entrance[0], building.footprint[1] / 2 + DOOR_STEP]);
}

/** The corners of a building's footprint in the block's frame. */
export function footprintCorners(building: BlockBuilding): Array<[number, number]> {
  const [w, d] = building.footprint.map(value => value / 2);
  return [
    [-w, -d],
    [w, -d],
    [w, d],
    [-w, d],
  ].map(local => place(building.at, building.yaw, local as [number, number]));
}

/** The blocks grouped by role, roles in alphabetical order. */
export function byRole(blocks: TownBlock[]): Array<[string, TownBlock[]]> {
  const roles = new Map<string, TownBlock[]>();
  for (const block of blocks) {
    const role = block.role ?? 'unreadable';
    if (!roles.has(role)) roles.set(role, []);
    roles.get(role)!.push(block);
  }
  return [...roles.entries()].sort(([a], [b]) => a.localeCompare(b));
}
