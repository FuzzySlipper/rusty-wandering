// The relief view's grounds and change drapes (#11263): run with `pnpm run test`.
import assert from 'node:assert/strict';
import test from 'node:test';
import { ruleEffect, switchedOff } from '../src/relief/grounds.ts';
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
