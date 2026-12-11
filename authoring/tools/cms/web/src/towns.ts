/**
 * The towns as the game lays them (#11404), as golden-seed towns writes them into the export's towns/ folder and
 * /api/golden/towns serves them. A town's frame has +along toward its water and +across the way its plan's rows run
 * (Modules/WorldGen/TownGround.cs); world x runs east, z south.
 */

export interface TownSummary {
  key: string;
  slug: string;
  name: string;
  kind: string;
  x: number;
  z: number;
  columns: number;
  rows: number;
  fit: string;
  largestStep: number;
  rimClearance: number | null;
  overWater: number;
  offPad: number;
  problems: number;
}

export interface RejectedSite {
  name: string;
  kind: string;
  x: number;
  z: number;
  why: string;
}

export interface TownsIndex {
  generatorVersion: number;
  seed: number;
  size: number;
  towns: TownSummary[];
  rejected: RejectedSite[];
  command: string;
}

export interface TownCell {
  column: number;
  row: number;
  block: string;
  variant: string;
  turn: number;
  flip: boolean;
  role: string;
  level: number;
  /** Rows across the town (the block's z), each a letter a 2 m tile from land to water (its x). */
  ground: string[];
  /** The blocks the cell may swap to (#11407), each with the town's pieces it takes away (by index) and the ones it stands. */
  swaps?: CellSwap[];
}

export interface CellSwap {
  variant: string;
  block: string;
  role: string;
  removed: number[];
  added: StoodPiece[];
}

export interface StoodPiece {
  piece: string;
  kind: string;
  service: string | null;
  pier: boolean;
  /** World metres: x east, y up, z south. */
  at: [number, number, number];
  /** The piece's turn, a quaternion x, y, z, w. */
  turn: [number, number, number, number];
}

export interface CensusPiece {
  piece: string;
  x: number;
  z: number;
  depth?: number;
  outside?: number;
}

export interface TownDetail {
  key: string;
  slug: string;
  name: string;
  kind: string;
  reason: string;
  x: number;
  z: number;
  height: number;
  facing: [number, number];
  measured: boolean;
  palette: string;
  drawn: number;
  arrival: { x: number; z: number; side: string; column: number; row: number };
  grid: {
    columns: number;
    rows: number;
    nominal: [number, number];
    fit: string;
    landward: number;
    waterfront: number;
    acrossMin: number;
    blockMetres: number;
    largestStep: number;
  };
  plan: { source: string; describe: string };
  services: Record<string, string>;
  keepers: Record<string, string>;
  cells: TownCell[];
  pieces: StoodPiece[];
  edges: StoodPiece[];
  census: {
    /** Each row's water edge past the waterfront (m): + a dry strip beyond the quay, - water on the grid, null none within reach. */
    shore: Array<number | null>;
    rimClearance: number | null;
    overWater: CensusPiece[];
    offPad: CensusPiece[];
    problems: string[];
  };
  patch: { x0: number; z0: number; step: number; side: number; groundUrl: string; waterUrl: string };
}

export const TOWN_TILE_METRES = 2;

/** A world point in a town's frame: along toward its water, across its rows (the inverse of TownGround.World). */
export function toFrame(town: Pick<TownDetail, 'x' | 'z' | 'facing'>, x: number, z: number): { along: number; across: number } {
  const [fx, fz] = town.facing;
  const dx = x - town.x;
  const dz = z - town.z;
  return { along: dx * fx + dz * fz, across: -dx * fz + dz * fx };
}

/** A point of a town's frame in the world (TownGround.World). */
export function toWorld(town: Pick<TownDetail, 'x' | 'z' | 'facing'>, along: number, across: number): { x: number; z: number } {
  const [fx, fz] = town.facing;
  return { x: town.x + along * fx - across * fz, z: town.z + along * fz + across * fx };
}

/** A point of a piece's own frame (x, z on the ground) turned by its quaternion and set at its origin, in world x, z. */
export function pieceAt(piece: Pick<StoodPiece, 'at' | 'turn'>, local: [number, number]): [number, number] {
  const [qx, qy, qz, qw] = piece.turn;
  const [vx, vz] = local;
  // v' = v + 2w (q x v) + 2 q x (q x v), with v = (vx, 0, vz).
  const cx = qy * vz;
  const cy = qz * vx - qx * vz;
  const cz = -qy * vx;
  const tx = 2 * cx;
  const ty = 2 * cy;
  const tz = 2 * cz;
  const x = vx + qw * tx + (qy * tz - qz * ty);
  const z = vz + qw * tz + (qx * ty - qy * tx);
  return [piece.at[0] + x, piece.at[2] + z];
}

/** The cell a frame point falls in, if on the grid. */
export function cellAt(town: TownDetail, along: number, across: number): TownCell | undefined {
  const { landward, acrossMin, blockMetres, columns, rows } = town.grid;
  const column = Math.floor((along - landward) / blockMetres);
  const row = Math.floor((across - acrossMin) / blockMetres);
  if (column < 0 || row < 0 || column >= columns || row >= rows) return undefined;
  return town.cells.find(cell => cell.column === column && cell.row === row);
}

/** The ground letter of the 2 m tile under a frame point, if on the grid. */
export function tileAt(town: TownDetail, along: number, across: number): string | undefined {
  const cell = cellAt(town, along, across);
  if (!cell) return undefined;
  const { landward, acrossMin, blockMetres } = town.grid;
  const x = Math.floor((along - landward - cell.column * blockMetres) / TOWN_TILE_METRES);
  const z = Math.floor((across - acrossMin - cell.row * blockMetres) / TOWN_TILE_METRES);
  return cell.ground[z]?.[x];
}

/** Pairs of neighbouring cells at different levels: the steps a retaining edge stands on. */
export function steps(town: TownDetail): Array<{ a: TownCell; b: TownCell; rise: number }> {
  const at = new Map(town.cells.map(cell => [`${cell.column},${cell.row}`, cell]));
  const found: Array<{ a: TownCell; b: TownCell; rise: number }> = [];
  for (const cell of town.cells)
    for (const [dc, dr] of [
      [1, 0],
      [0, 1],
    ]) {
      const other = at.get(`${cell.column + dc},${cell.row + dr}`);
      if (other && other.level !== cell.level) found.push({ a: cell, b: other, rise: Math.abs(other.level - cell.level) });
    }
  return found;
}

/** Whether a town needs a look: anything over water or off its pad, a problem, a shrunk grid. */
export function flagged(town: TownSummary): boolean {
  return town.overWater > 0 || town.offPad > 0 || town.problems > 0 || town.fit !== 'Level';
}

/** A cell's key in a choice of swaps: "column,row". */
export const cellKey = (cell: { column: number; row: number }) => `${cell.column},${cell.row}`;

/**
 * The town with some of its cells swapped (#11407): each chosen cell shows the block it swaps to, its pieces taken away and the
 * swap's stood; the ground tiles are the same, as a swap keeps them. With no swap chosen, the town as the rules laid it.
 */
export function swappedTown(town: TownDetail, chosen: Record<string, number>): TownDetail {
  const removed = new Set<number>();
  const added: StoodPiece[] = [];
  let any = false;
  const cells = town.cells.map(cell => {
    const pick = chosen[cellKey(cell)];
    const swap = pick === undefined ? undefined : cell.swaps?.[pick];
    if (!swap) return cell;
    any = true;
    swap.removed.forEach(index => removed.add(index));
    added.push(...swap.added);
    return { ...cell, variant: swap.variant, block: swap.block, role: swap.role };
  });
  if (!any) return town;
  return { ...town, cells, pieces: [...town.pieces.filter((_, index) => !removed.has(index)), ...added] };
}
