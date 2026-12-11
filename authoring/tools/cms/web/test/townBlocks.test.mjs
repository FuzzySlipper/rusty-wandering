// The town block view's contents (#11401) on @asset-studio/viewer-block (#11517): run with `pnpm run test`.
import assert from 'node:assert/strict';
import test from 'node:test';
import { authored, blockOverlays, blockPlacements, editConstraints, elementOf, generatedBy, moved, placementOf } from '../src/viewer/townBlockAdapter.ts';
import { fillDesigns, paletteSets, slotFill, variantCount, wealthSets } from '../src/townBlocks.ts';

const ground = Array(16).fill('S'.repeat(16));
const edges = { north: 'street', east: 'street', south: 'street', west: 'street' };
const block = (key, piece) => ({ key, role: 'test', ground, edges, pieces: [{ piece, at: [8, 8] }], file: `${key}.json` });
const kit = { anvil: { kind: 'dressing', mesh: '/anvil.glb' }, bench: { kind: 'dressing', mesh: '/bench.glb' } };

test('a block becomes movable placements and its ground, edges and slots overlays (#11517)', () => {
  const made = { ...kit, inn: { kind: 'building', mesh: '/inn.glb', entrance: [0, 0, 5], keeper: [0, 0, 1], wear: { worn: '/inn-worn.glb' } } };
  const shown = {
    ...block('a', 'anvil'),
    buildings: [{ slot: 'inn', type: 'service', at: [16, 10], yaw: 90, footprint: [9, 9], fill: ['inn'] }],
    markers: [{ kind: 'counter', at: [4, 4], yaw: 180 }],
  };
  const placements = blockPlacements(shown, made, [], { upkeep: 'worn' });
  assert.deepEqual(placements.map(p => p.id), ['building:inn', 'piece:0', 'marker:0']);
  const inn = placements[0];
  assert.deepEqual([inn.url, inn.position, inn.yawDeg], ['/inn.glb', [16, 0, 10], 90]);
  assert.deepEqual(inn.attachments, [{ url: '/inn-worn.glb' }], 'a worn building stands under its wear overlay');
  assert.equal(placements[2].fallbackObject().children.length, 2, 'a marker is a pin');
  const overlays = blockOverlays(shown, made);
  assert.equal(overlays.filter(o => o.layer === 'ground')[0].object.children.length, 16 * 16 + 1, 'a quad a tile and the grid');
  assert.equal(overlays.filter(o => o.layer === 'edges').length, 4 + 4, 'a bar a side and a socket a street side');
  assert.equal(overlays.filter(o => o.layer === 'slots').length, 2, "the slot's outline and its door post");
});

test("pieces a script lays are read-only, and a kit piece the kit lacks still shows (#11423)", () => {
  const shown = { ...block('a', 'garden-beans'), pieces: [{ piece: 'garden-beans', at: [8, 8] }, { piece: 'nowhere', at: [4, 4] }] };
  const generated = [{ prefixes: ['garden-', 'wattle-fence'], by: 'authoring/tools/towns/garden_pieces.py' }];
  const [garden, lost] = blockPlacements(shown, kit, [], {}, generated);
  assert.equal(garden.readOnly, true);
  assert.equal(garden.userData.generatedBy, 'authoring/tools/towns/garden_pieces.py');
  assert.equal(lost.readOnly, false);
  assert.ok(lost.fallbackObject(), 'a magenta stand-in to pick and move');
  assert.equal(generatedBy('wattle-fence-long', generated), 'authoring/tools/towns/garden_pieces.py');
  assert.equal(generatedBy('barrel', generated), undefined);
});

test("the editor moves on the validator's snap, inside the block or out over its water (#11517)", () => {
  const quay = { ...block('q', 'anvil'), edges: { ...edges, south: 'water' } };
  const limits = editConstraints(quay);
  assert.equal(limits.gridSnapM, 0.5);
  assert.equal(limits.yawSnapDeg, 15);
  assert.ok(limits.planeOnlyXZ);
  assert.deepEqual(limits.bounds, { min: [-0, -10, -0], max: [32, 10, 32 + 12] });
  const next = moved(quay, 'piece:0', [9.5, 3], 45);
  assert.deepEqual(next.pieces[0], { piece: 'anvil', at: [9.5, 3], yaw: 45 });
  assert.deepEqual(quay.pieces[0].at, [8, 8], 'the block it was moved from is unchanged');
  assert.deepEqual(placementOf(next, 'piece:0'), { at: [9.5, 3], yaw: 45 });
  assert.equal('yaw' in moved(next, 'piece:0', [9.5, 3], 0).pieces[0], false, 'a yaw of 0 is left out, as the files do');
  assert.deepEqual(elementOf('building:inn-a'), { kind: 'building', slot: 'inn-a' });
  assert.equal(elementOf('furnish:inn:0'), null, "a room's fitting is not the block's to move");
  assert.equal('file' in authored(quay), false, 'the saved block is the file, without what the listing adds');
});

test('a slot steps through its building variants within a set, else shows the first (#11488)', () => {
  const made = {
    'cottage-grey': { kind: 'building', mesh: '/a.glb', design: 'cottage', set: 'grey', variant: 1 },
    'cottage-grey-2': { kind: 'building', mesh: '/a2.glb', design: 'cottage', set: 'grey', variant: 2 },
    'cottage-grey-3': { kind: 'building', mesh: '/a3.glb', design: 'cottage', set: 'grey', variant: 3 },
    'inn-grey': { kind: 'building', mesh: '/i.glb', design: 'inn', set: 'grey', variant: 1 },
  };
  const slot = { slot: 'a', type: 'house', at: [8, 8], footprint: [9, 9], fill: ['cottage-grey', 'cottage-grey-2', 'cottage-grey-3'] };
  const inn = { slot: 'b', type: 'service', at: [20, 8], footprint: [9, 9], fill: ['inn-grey'] };
  assert.equal(slotFill(slot, made, 'grey', 3), 'cottage-grey-3');
  assert.equal(slotFill(slot, made, 'grey'), 'cottage-grey');
  assert.equal(slotFill(inn, made, 'grey', 2), 'inn-grey');
  assert.equal(variantCount(made), 3);
  assert.deepEqual(fillDesigns(slot, made), ['cottage in grey (3 variants each)']);
});

test('a slot shows its building in the palette set asked for, else its first fill (#11468)', () => {
  const made = {
    'cottage-grey': { kind: 'building', mesh: '/a.glb', design: 'cottage', set: 'grey' },
    'cottage-thatch': { kind: 'building', mesh: '/b.glb', design: 'cottage', set: 'thatch' },
    'house-grey': { kind: 'building', mesh: '/c.glb', design: 'house', set: 'grey' },
  };
  const slot = { slot: 'a', type: 'house', at: [8, 8], footprint: [9, 9], fill: ['cottage-grey', 'cottage-thatch', 'house-grey'] };
  assert.equal(slotFill(slot, made, 'thatch'), 'cottage-thatch');
  assert.equal(slotFill(slot, made, 'stone'), 'cottage-grey');
  assert.equal(slotFill(slot, made), 'cottage-grey');
  assert.deepEqual(paletteSets(made), ['grey', 'thatch']);
  assert.deepEqual(fillDesigns(slot, made), ['cottage in grey, thatch', 'house in grey']);
});

test('a wealth narrows the palette sets to those built for it (#11486)', () => {
  const kit = {
    'cottage-grey': { kind: 'building', mesh: 'a.glb', set: 'grey', wealth: ['rich'] },
    'cottage-thatch': { kind: 'building', mesh: 'b.glb', set: 'thatch', wealth: ['modest'] },
    'cottage-field': { kind: 'building', mesh: 'c.glb', set: 'field', wealth: ['modest', 'comfortable'] },
    barrel: { kind: 'dressing', mesh: 'd.glb' },
  };
  assert.deepEqual(wealthSets(kit), ['field', 'grey', 'thatch']);
  assert.deepEqual(wealthSets(kit, 'modest'), ['field', 'thatch']);
  assert.deepEqual(wealthSets(kit, 'comfortable'), ['field']);
  assert.deepEqual(wealthSets(kit, 'rich'), ['grey']);
});
