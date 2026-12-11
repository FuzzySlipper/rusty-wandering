import { decodeDeltaInt16Relief } from '@asset-studio/viewer-relief';
/**
 * The relief view's grounds (#11263). An influences export's rule-off elevation (`RULE.off.elevation.f32`) is not a
 * height: it is how far the continent's broad ground moves with the rule switched off (the variant's broad elevation
 * minus the game's, InfluenceExport.cs). The export keeps no absolute broad elevation, so the switched-off ground is
 * the game's ground at the same pixels moved by that difference: both sides then share the same fine detail and differ
 * by exactly the rule's change.
 */

/** The ground with a rule switched off: the game's ground plus the rule's off difference, pixel by pixel. */
export function switchedOff(ground: Float32Array, offDifference: Float32Array): Float32Array {
  if (ground.length !== offDifference.length) throw new Error(`The rule's off difference has ${offDifference.length} pixels, the ground ${ground.length}.`);
  const off = new Float32Array(ground.length);
  for (let i = 0; i < ground.length; i++) off[i] = ground[i] + offDifference[i];
  return off;
}

/** What a rule does to the ground (on − off): the off difference negated. */
export function ruleEffect(offDifference: Float32Array): Float32Array {
  const effect = new Float32Array(offDifference.length);
  for (let i = 0; i < offDifference.length; i++) effect[i] = 0 - offDifference[i];
  return effect;
}

/** A walked relief tile's off-map marker (golden-seed ReliefExport.OffMap). */
export const RELIEF_OFF_MAP = -32768;

/**
 * A walked relief tile (#11264) as heights: the exporter stores side² int16 metres, each row as differences to the sample
 * west of it (the first as is), wrapping in int16. Off-map samples keep the marker.
 */
export function decodeReliefTile(buffer: ArrayBuffer, side: number): Float32Array {
  const deltas = new Int16Array(buffer);
  if (deltas.length !== side * side) throw new Error(`A relief tile has ${deltas.length} samples, not ${side}².`);
  // The shared decoder (@asset-studio/viewer-relief, #11517) marks off-map samples NaN; the scene's shader reads the marker.
  const heights = decodeDeltaInt16Relief(deltas, side, RELIEF_OFF_MAP);
  for (let i = 0; i < heights.length; i++) if (Number.isNaN(heights[i])) heights[i] = RELIEF_OFF_MAP;
  return heights;
}

/**
 * The continent raster's height at a world point as its grid draws it (#11264 R11264-1): a vertex at each pixel's centre,
 * each clamped to the water first, and each cell split into two flat triangles along the diagonal from its south-west to
 * its north-east corner (three.js PlaneGeometry: rows run south, the triangles (a, b, d) and (b, c, d)). Not bilinear: a
 * non-planar cell's two triangles part from the bilinear surface by up to a quarter of its twist. The relief scene's seam
 * walls mirror this in GLSL (ReliefScene rasterAt).
 */
export function renderedRaster(heights: Float32Array, pixels: number, radius: number, water: number, x: number, z: number): number {
  const gx = ((x + radius) / (2 * radius)) * pixels - 0.5, gz = ((z + radius) / (2 * radius)) * pixels - 0.5;
  return renderedGrid(heights, pixels, 1, water, gx, gz);
}

/**
 * A heightfield's height as a grid over it draws it: a vertex every `every` samples (each clamped to the water), each
 * cell two flat triangles split from its south-west corner to its north-east, as both the continent's PlaneGeometry and
 * a walked tile's grid (ReliefScene walkedGeometry) are drawn. `gx`, `gz` are in samples from the north-west corner.
 */
export function renderedGrid(heights: Float32Array, side: number, every: number, water: number, gx: number, gz: number): number {
  const cells = Math.round((side - 1) / every);
  const cx = Math.min(Math.max(gx / every, 0), cells), cz = Math.min(Math.max(gz / every, 0), cells);
  const bx = Math.min(Math.floor(cx), cells - 1), bz = Math.min(Math.floor(cz), cells - 1);
  const fx = cx - bx, fz = cz - bz;
  const at = (column: number, row: number) => Math.max(heights[row * every * side + column * every], water);
  const h00 = at(bx, bz), h10 = at(bx + 1, bz), h01 = at(bx, bz + 1), h11 = at(bx + 1, bz + 1);
  return fx + fz <= 1 ? h00 + fx * (h10 - h00) + fz * (h01 - h00) : h11 + (1 - fx) * (h01 - h11) + (1 - fz) * (h10 - h11);
}

/**
 * The lowest and highest the drawn raster stands along an axis-aligned stretch of a tile's edge, `reach` metres either
 * side of (x, z) (#11264 R11264-1). The drawn raster is flat between the points where the stretch crosses a cell's edge or
 * its diagonal, so its extremes lie at those crossings or at the stretch's ends; a seam wall whose every vertex spans these
 * over the stretch out to its neighbours spans the raster everywhere between them, however the cells bend.
 */
export function rasterSpan(
  heights: Float32Array,
  pixels: number,
  radius: number,
  water: number,
  x: number,
  z: number,
  alongX: boolean,
  reach: number,
): { low: number; high: number } {
  const cell = (2 * radius) / pixels;
  const grid = (v: number) => ((v + radius) / (2 * radius)) * pixels - 0.5;
  const varying = grid(alongX ? x : z), fixed = grid(alongX ? z : x);
  const fixedFraction = fixed - Math.floor(fixed);
  const lo = varying - reach / cell, hi = varying + reach / cell;
  const points = [lo, varying, hi];
  for (let k = Math.floor(lo); k <= Math.floor(hi); k++) {
    for (const crossing of [k, k + 1 - fixedFraction]) if (crossing > lo && crossing < hi) points.push(crossing);
  }
  let low = Infinity, high = -Infinity;
  for (const g of points) {
    const offset = (g - varying) * cell;
    const h = renderedRaster(heights, pixels, radius, water, alongX ? x + offset : x, alongX ? z : z + offset);
    low = Math.min(low, h);
    high = Math.max(high, h);
  }
  return { low, high };
}
