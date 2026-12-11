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

export interface KitBox {
  min: [number, number, number];
  max: [number, number, number];
}

export interface KitEntry {
  kind: string;
  mesh: string;
  bounds?: KitBox;
  entrance?: [number, number, number] | null;
  keeper?: [number, number, number] | null;
  /** A market stall (#11406): its entrance is where the customer stands at its counter. */
  counter?: boolean;
  /** The room an interior block fills, and the places in it an interior leaves empty. */
  space?: KitBox | null;
  clear?: KitBox[] | null;
  /** A building made from parameters (#11468): its design, its palette set and the settlement types it is built for. */
  design?: string;
  set?: string;
  /** Its variant within the design and set (#11488); 1, the design as written, when absent. */
  variant?: number;
  settlements?: string[];
  /** The wealth its palette set is built for (#11486): modest, comfortable, rich. */
  wealth?: string[] | null;
  /** Its wear overlays by upkeep level (#11486), each a mesh standing over the building in its own frame. */
  wear?: Record<string, string>;
  /** A mill's wheel and its pit (#11487), each a mesh about the axle, which stands here in the building's frame as the kit built it. */
  wheel?: { mesh: string; pit: string; axle: [number, number, number] } | null;
}

/** A building's upkeep levels (#11486): kept is the building as built; the others lay its wear overlay over it. */
export const UPKEEP = ['kept', 'worn', 'neglected'] as const;

/** The wealth levels the kit's buildings are built for (#11486), poorest first. */
export const WEALTH = ['modest', 'comfortable', 'rich'] as const;

/** An interior block (#11406): a trade's fittings, from the middle of a room's back wall (x across, z out from the wall). */
export interface TownInterior {
  key: string;
  trade: string;
  space: [number, number, number];
  pieces: Array<{ piece: string; at: [number, number]; yaw?: number }>;
  file: string;
  missing?: string[];
  error?: string;
}

/** A kit piece placed in 3D: on the block's frame, at a height, turned by a yaw. */
export interface Placement {
  piece: string;
  at: [number, number];
  y: number;
  yaw: number;
}

export interface TownBlocksDocument {
  blocks: TownBlock[];
  interiors: TownInterior[];
  kit: Record<string, KitEntry>;
  blockMetres: number;
  tileMetres: number;
  /** The scripts that lay some blocks' pieces (#11423): the editor leaves those pieces as laid. */
  generated?: Array<{ prefixes: string[]; by: string }>;
  /** Where a save lands (#11517): a worktree's checkout, or the shared main one, which the editor unlocks first. */
  editing?: { worktree: boolean };
}

/** The ground letters, and the marker kinds a block places. */
export const TILE_LETTERS = ['S', 'L', 'Y', 'G', 'R', 'T', 'W'];
export const MARKER_KINDS = ['arrival', 'counter', 'lamp', 'camera'] as const;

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

/** Whether an interior fits a building's room (TownInterior.Fits). */
export function fits(interior: TownInterior, building: KitEntry | undefined): boolean {
  const room = building?.space;
  if (!room || interior.error) return false;
  return interior.space.every((size, axis) => size <= room.max[axis] - room.min[axis] + 0.01);
}

/**
 * An interior's fittings standing in a building placed at a point and yaw (TownSite.Furnished): each moved from the room's frame
 * into the building's (from the middle of its room's back wall, on its floor), then turned and moved as the building stands.
 */
export function furnish(interior: TownInterior, building: KitEntry, at: [number, number], yaw: number | undefined): Placement[] {
  const room = building.space;
  if (!room) return [];
  const middle = (room.min[0] + room.max[0]) / 2;
  return interior.pieces.map(piece => ({
    piece: piece.piece,
    at: place(at, yaw, [middle + piece.at[0], room.min[2] + piece.at[1]]),
    y: room.min[1],
    yaw: (yaw ?? 0) + (piece.yaw ?? 0),
  }));
}

/** The kit building a slot shows: its fill in the palette set asked for, else its first fill. */
export function slotFill(building: BlockBuilding, kit: Record<string, KitEntry>, set?: string, variant = 1): string | undefined {
  const inSet = set ? building.fill.filter(fill => kit[fill]?.set === set) : [];
  return inSet.find(fill => (kit[fill]?.variant ?? 1) === variant) ?? inSet[0] ?? building.fill[0];
}

/** The most variants any kit building is made in (#11488): the CMS steps a set's buildings through 1 to this. */
export function variantCount(kit: Record<string, KitEntry>): number {
  return Math.max(1, ...Object.values(kit).map(entry => entry.variant ?? 1));
}

/** The palette sets the kit's buildings are made in (#11468), by name. */
export function paletteSets(kit: Record<string, KitEntry>): string[] {
  return [...new Set(Object.values(kit).flatMap(entry => (entry.set ? [entry.set] : [])))].sort();
}

/** The palette sets built for a wealth (#11486), every set when none is asked for. */
export function wealthSets(kit: Record<string, KitEntry>, wealth?: string): string[] {
  return paletteSets(kit).filter(set => !wealth || Object.values(kit).some(entry => entry.set === set && entry.wealth?.includes(wealth)));
}

/** A slot's fills as their designs, each with the palette sets it is made in: "cottage in grey-slate, tarred-thatch". */
export function fillDesigns(building: BlockBuilding, kit: Record<string, KitEntry>): string[] {
  const designs = new Map<string, string[]>();
  for (const fill of building.fill) {
    const entry = kit[fill];
    const design = entry?.design ?? fill;
    if (!designs.has(design)) designs.set(design, []);
    if (entry?.set && !designs.get(design)!.includes(entry.set)) designs.get(design)!.push(entry.set);
  }
  const variants = (design: string) => Math.max(1, ...building.fill.map(fill => (kit[fill]?.design === design ? (kit[fill]?.variant ?? 1) : 1)));
  return [...designs.entries()].map(([design, sets]) => {
    const count = variants(design);
    return (sets.length ? `${design} in ${sets.join(', ')}` : design) + (count > 1 ? ` (${count} variants each)` : '');
  });
}

/** The interior a block's building slot shows in the CMS: the first of its trade, by key, that fits the kit building it shows. */
export function slotInterior(building: BlockBuilding, doc: Pick<TownBlocksDocument, 'kit' | 'interiors'>, set?: string, variant?: number): TownInterior | undefined {
  const fill = doc.kit[slotFill(building, doc.kit, set, variant) ?? ''];
  if (!building.service || !fill?.space) return undefined;
  return [...doc.interiors].sort((a, b) => a.key.localeCompare(b.key)).find(interior => interior.trade === building.service && fits(interior, fill));
}
