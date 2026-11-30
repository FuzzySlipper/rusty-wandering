/**
 * Grid references (#11265): positions people can say, instead of world metres.
 *
 * The continent is cut into squares, one a region tile (16,384 m), 35 a side: numbered 0-34 from the west (column) and
 * from the north (row). A square is named `column,row`, e.g. `5,2`. A place inside it adds its position across the square
 * as a decimal fraction, east then south, the number of digits giving the precision (as a military grid reference does):
 * `5,2-1,3` is a 1.6 km cell, `5,2-19,32` a 164 m cell, `5,2-192,325` a 16 m cell. A reference names the cell that holds
 * the point (digits are cut, not rounded), so a shorter reference is the cell around a longer one's.
 *
 * The game's debug tools name places the same way (src/CraftSurvive.Game/Modules/WorldGen/GridReference.cs, #11266), which
 * derives its squares from the world's size; the constants here are the default 551 km continent's, the golden seed's.
 */

/** A square's side: one region tile (MapRegions.TileSpacing). */
export const SQUARE_METRES = 16_384;
/** Squares a side: region tiles -17 to 17 cover the 551 km continent. */
export const SQUARES = 35;
/** The north-west corner of square 0,0, in world metres (x east, z south). */
export const GRID_ORIGIN = -(SQUARES / 2) * SQUARE_METRES;
/** The finest a reference goes: four digits, 1.6 m. */
export const MOST_DIGITS = 4;

export interface GridCell {
  column: number;
  row: number;
  /** Digits after the square, 0 for the square alone. */
  digits: number;
  /** The cell's position across the square in units of 10^-digits, east and south. */
  east: number;
  south: number;
}

/** How many digits a reference needs so its cell is no larger than `metres`. */
export function digitsFor(metres: number): number {
  if (!(metres > 0)) return MOST_DIGITS;
  return Math.min(MOST_DIGITS, Math.max(0, Math.ceil(Math.log10(SQUARE_METRES / metres) - 1e-9)));
}

/** The cell's side at a number of digits, in metres. */
export const cellMetres = (digits: number): number => SQUARE_METRES / 10 ** digits;

/** The cell holding a world point, at a number of digits; null off the grid. */
export function cellAt(x: number, z: number, digits: number): GridCell | null {
  const across = (x - GRID_ORIGIN) / SQUARE_METRES, down = (z - GRID_ORIGIN) / SQUARE_METRES;
  const column = Math.floor(across), row = Math.floor(down);
  if (column < 0 || row < 0 || column >= SQUARES || row >= SQUARES) return null;
  const scale = 10 ** digits;
  return { column, row, digits, east: Math.floor((across - column) * scale), south: Math.floor((down - row) * scale) };
}

/** A world point's reference, at a number of digits: `5,2` or `5,2-192,325`. */
export function gridRef(x: number, z: number, digits: number): string | null {
  const cell = cellAt(x, z, digits);
  return cell ? formatCell(cell) : null;
}

export function formatCell(cell: GridCell): string {
  const square = `${cell.column},${cell.row}`;
  if (cell.digits === 0) return square;
  const pad = (value: number) => String(value).padStart(cell.digits, '0');
  return `${square}-${pad(cell.east)},${pad(cell.south)}`;
}

const REFERENCE = /^\s*(\d{1,2})\s*,\s*(\d{1,2})\s*(?:[-/: ]\s*(\d{1,4})\s*,\s*(\d{1,4}))?\s*$/;

/** A reference read back: its cell, or why it is not one. Both halves of the inner part must have as many digits. */
export function parseGridRef(text: string): GridCell | string {
  const match = REFERENCE.exec(text);
  if (!match) return 'A reference is column,row (0-34), then optionally -east,south digits: 5,2 or 5,2-192,325.';
  const column = Number(match[1]), row = Number(match[2]);
  if (column >= SQUARES || row >= SQUARES) return `Squares run 0 to ${SQUARES - 1}.`;
  if (match[3] === undefined) return { column, row, digits: 0, east: 0, south: 0 };
  if (match[3].length !== match[4].length) return 'Both parts after the square need as many digits: 192,325 or 19,32.';
  return { column, row, digits: match[3].length, east: Number(match[3]), south: Number(match[4]) };
}

/** A cell's centre in world metres. */
export function cellCentre(cell: GridCell): { x: number; z: number } {
  const scale = 10 ** cell.digits;
  return {
    x: GRID_ORIGIN + (cell.column + (cell.east + 0.5) / scale) * SQUARE_METRES,
    z: GRID_ORIGIN + (cell.row + (cell.south + 0.5) / scale) * SQUARE_METRES,
  };
}
