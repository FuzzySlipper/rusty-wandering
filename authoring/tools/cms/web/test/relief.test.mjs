// The relief view's grounds and change drapes (#11263): run with `pnpm run test`.
import assert from 'node:assert/strict';
import test from 'node:test';
import { RELIEF_OFF_MAP, decodeReliefTile, rasterSpan, renderedGrid, renderedRaster, ruleEffect, switchedOff } from '../src/relief/grounds.ts';
import { GRID_ORIGIN, SQUARE_METRES, cellAt, cellCentre, cellMetres, digitsFor, formatCell, gridRef, parseGridRef } from '../src/atlas/gridRef.ts';
import { RAISED_COLOUR, LOWERED_COLOUR, UNCHANGED, changeDrapeOf } from '../src/relief/drapes.ts';

// Four pixels: an unchanged highland, a lowered range, a raised basin and an unchanged shore.
const ground = new Float32Array([1000, 4200, 300, 2]);
const offDifference = new Float32Array([0, -1500, 40, 0]);

test('a switched-off rule moves the ground by its off difference, and leaves unchanged ground where it stands', () => {
  const off = switchedOff(ground, offDifference);
  assert.deepEqual([...off], [1000, 2700, 340, 2]);
});

test("a rule's effect is on minus off: the off difference negated", () => {
  const effect = ruleEffect(offDifference);
  const off = switchedOff(ground, offDifference);
  assert.deepEqual([...effect], [...ground].map((on, i) => on - off[i]));
  assert.deepEqual([...effect], [0, 1500, -40, 0]);
});

test('an unchanged pixel drapes grey; a range the rule raised drapes in the raised colour', () => {
  const drape = changeDrapeOf(ruleEffect(offDifference));
  const pixel = i => [...drape.rgba.slice(i * 4, i * 4 + 3)];
  const hex = c => [1, 3, 5].map(k => parseInt(c.slice(k, k + 2), 16));
  assert.deepEqual(pixel(0), [UNCHANGED, UNCHANGED, UNCHANGED]);
  assert.deepEqual(pixel(1), hex(RAISED_COLOUR));
  // A 40 m lowering is partway from grey to the lowered colour, and not grey.
  const lowered = hex(LOWERED_COLOUR);
  assert.notDeepEqual(pixel(2), [UNCHANGED, UNCHANGED, UNCHANGED]);
  assert.ok(pixel(2).every((v, k) => (v - UNCHANGED) * (lowered[k] - UNCHANGED) >= 0 && Math.abs(v - UNCHANGED) <= Math.abs(lowered[k] - UNCHANGED)));
});

test('a difference raster of another size is refused', () => {
  assert.throws(() => switchedOff(ground, new Float32Array(9)));
});

test('a walked relief tile decodes its rows of differences, wrapping in int16, and keeps off-map samples', () => {
  // The exporter's own check case (ReliefExport.CheckEncoding): steep steps, the int16 extremes and off-map samples.
  const heights = [-32768, -32768, 1200, 1180, 32767, -300, -32768, 4, 0, 0, 0, 0, 5200, -12, 32767, -32768];
  const deltas = new Int16Array(16);
  for (let row = 0; row < 4; row++) {
    let previous = 0;
    for (let column = 0; column < 4; column++) {
      const value = heights[row * 4 + column];
      deltas[row * 4 + column] = value - previous;
      previous = value;
    }
  }
  assert.deepEqual([...decodeReliefTile(deltas.buffer, 4)], heights);
  assert.equal(RELIEF_OFF_MAP, -32768);
  assert.throws(() => decodeReliefTile(new Int16Array(9).buffer, 4));
});

// A 2x2 raster over a 2000 m world: one cell, whose corners are its pixels' centres at -500 and +500 m.
const RADIUS = 1000;

test("the raster is read as its grid draws it: two flat triangles a cell, not a bilinear surface", () => {
  // A twisted cell: only the south-east corner is raised. Bilinear would put 25 m at the centre, 56.25 m at three quarters.
  const twisted = new Float32Array([0, 0, 0, 100]);
  assert.equal(renderedRaster(twisted, 2, RADIUS, -1e9, 0, 0), 0);
  assert.equal(renderedRaster(twisted, 2, RADIUS, -1e9, 250, 250), 50);
  // The corners are clamped to the water before the triangles are drawn.
  const sunk = new Float32Array([-100, -100, -100, 100]);
  assert.equal(renderedRaster(sunk, 2, RADIUS, 2, -500, -500), 2);
  assert.equal(renderedRaster(sunk, 2, RADIUS, 2, 250, 250), 51);
});

test('a seam wall spanning the raster over each stretch to its neighbours covers both surfaces everywhere between its vertices', () => {
  // A rough raster of 16 pixels and a tile edge running south at x = 130 m, its wall vertices every 160 m.
  let seed = 7;
  const random = () => ((seed = (seed * 1103515245 + 12345) % 2147483648) / 2147483648);
  const pixels = 16, radius = 4000, water = 2, x = 130, step = 160;
  const raster = Float32Array.from({ length: pixels * pixels }, () => random() * 900 - 100);
  const zs = Array.from({ length: 41 }, (_, k) => -3200 + k * step);
  const walked = zs.map(() => random() * 900);
  const tops = [], bottoms = [];
  zs.forEach((z, k) => {
    const span = rasterSpan(raster, pixels, radius, water, x, z, false, step);
    tops.push(Math.max(walked[k], span.high));
    bottoms.push(Math.min(walked[k], span.low));
  });
  let worstGap = 0;
  for (let k = 0; k + 1 < zs.length; k++) {
    for (let t = 0; t <= 1; t += 1 / 64) {
      const z = zs[k] + t * step;
      const top = tops[k] + t * (tops[k + 1] - tops[k]), bottom = bottoms[k] + t * (bottoms[k + 1] - bottoms[k]);
      const ground = renderedRaster(raster, pixels, radius, water, x, z), edge = walked[k] + t * (walked[k + 1] - walked[k]);
      worstGap = Math.max(worstGap, Math.max(ground, edge) - top, bottom - Math.min(ground, edge));
    }
  }
  assert.ok(worstGap <= 1e-3, `the wall leaves a ${worstGap} m gap`);
});

// Grid references (#11265).
test('a grid reference names the square and, digit by digit, the cell inside it that holds the point', () => {
  // The north-west corner of square 0,0 is (-286720, -286720); square 5,2 begins 5 and 2 squares east and south of it.
  const x = GRID_ORIGIN + 5 * SQUARE_METRES + 0.1925 * SQUARE_METRES, z = GRID_ORIGIN + 2 * SQUARE_METRES + 0.3251 * SQUARE_METRES;
  assert.equal(gridRef(x, z, 0), '5,2');
  assert.equal(gridRef(x, z, 1), '5,2-1,3');
  assert.equal(gridRef(x, z, 2), '5,2-19,32');
  assert.equal(gridRef(x, z, 3), '5,2-192,325');
  assert.equal(gridRef(GRID_ORIGIN + 1, GRID_ORIGIN + 70000, 3), '0,4-000,272');
  // The world's origin is the middle of square 17,17; off the grid there is no reference.
  assert.equal(gridRef(0, 0, 1), '17,17-5,5');
  assert.equal(gridRef(GRID_ORIGIN - 1, 0, 1), null);
});

test('a reference reads back to its cell, whose centre gives the same reference at any precision up to its own', () => {
  const cell = parseGridRef(' 5,2 - 192,325 ');
  assert.deepEqual(cell, { column: 5, row: 2, digits: 3, east: 192, south: 325 });
  const { x, z } = cellCentre(cell);
  for (let digits = 0; digits <= 3; digits++) assert.equal(gridRef(x, z, digits), formatCell({ ...cellAt(x, z, digits) }));
  assert.equal(gridRef(x, z, 3), '5,2-192,325');
  assert.deepEqual(parseGridRef('17,17'), { column: 17, row: 17, digits: 0, east: 0, south: 0 });
  assert.equal(typeof parseGridRef('35,2'), 'string');
  assert.equal(typeof parseGridRef('5,2-19,325'), 'string');
  assert.equal(typeof parseGridRef('x marks the spot'), 'string');
});

test("a reference's digits follow the size of cell wanted", () => {
  assert.equal(digitsFor(20_000), 0);
  assert.equal(digitsFor(16_384), 0);
  assert.equal(digitsFor(2_000), 1);
  assert.equal(digitsFor(164), 2);
  assert.equal(digitsFor(17), 3);
  assert.equal(digitsFor(1), 4);
  assert.equal(cellMetres(2), 163.84);
});

test("a pick reads a walked tile's ground as its grid draws it at its level: two flat triangles a cell, over the grid's own vertices", () => {
  // One cell with only its south-east corner raised: drawn, its centre is 0, where a bilinear read says 100.
  const quad = new Float32Array([0, 0, 0, 400]);
  assert.equal(renderedGrid(quad, 2, 1, -1e9, 0.5, 0.5), 0);
  assert.equal(renderedGrid(quad, 2, 1, -1e9, 0.75, 0.75), 200);
  // A 5-sample side drawn with a vertex every 2 samples: the middle sample's own height is not on the drawn surface.
  const side = 5;
  const heights = new Float32Array(side * side);
  heights[1 * side + 1] = 900; // a spike between the coarse grid's vertices
  heights[2 * side + 2] = 80;
  // Every sample drawn, the spike stands; a vertex every 2 samples, it falls between the vertices and is not drawn.
  assert.equal(renderedGrid(heights, side, 1, -1e9, 1, 1), 900);
  assert.equal(renderedGrid(heights, side, 2, -1e9, 1, 1), 0);
  // In the coarse cell's south-east triangle the surface leans from the 80 m vertex at (2,2) toward the 0 m ones.
  assert.equal(renderedGrid(heights, side, 2, -1e9, 1.5, 1.5), 40);
  // Vertices below the water are drawn at the water.
  assert.equal(renderedGrid(new Float32Array([-50, -50, -50, -50]), 2, 1, 2, 0.3, 0.6), 2);
});
