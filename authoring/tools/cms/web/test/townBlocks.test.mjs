// The town block view's contents (#11401): run with `pnpm run test`.
import assert from 'node:assert/strict';
import test from 'node:test';
import * as THREE from 'three';
import { createBlockContents } from '../src/viewer/TownBlockContents.ts';
import { fillDesigns, paletteSets, slotFill, variantCount, wealthSets } from '../src/townBlocks.ts';

const ground = Array(16).fill('S'.repeat(16));
const edges = { north: 'street', east: 'street', south: 'street', west: 'street' };
const block = (key, piece) => ({ key, role: 'test', ground, edges, pieces: [{ piece, at: [8, 8] }], file: `${key}.json` });
const kit = { anvil: { kind: 'dressing', mesh: '/anvil.glb' }, bench: { kind: 'dressing', mesh: '/bench.glb' } };

// Kit meshes that load only when the test says so: a cold cache, under the test's control.
function delayedMeshes() {
  const pending = new Map();
  const source = url => {
    if (!pending.has(url)) {
      let resolve;
      const promise = new Promise(done => (resolve = done));
      pending.set(url, { promise, resolve: () => resolve(Object.assign(new THREE.Group(), { name: url })) });
    }
    return pending.get(url).promise;
  };
  return { source, load: url => pending.get(url).resolve() };
}

const pieces = contents => contents.layers.pieces.children.map(child => child.userData.piece);
const overlays = contents => contents.layers.ground.children.length + contents.layers.edges.children.length;

test('a block whose meshes load after a later block was shown leaves the later block whole (R11401-2)', async () => {
  const meshes = delayedMeshes();
  const contents = createBlockContents(kit, meshes.source);
  const a = contents.show(block('a', 'anvil'));
  const b = contents.show(block('b', 'bench'));
  meshes.load('/bench.glb');
  await b;
  meshes.load('/anvil.glb');
  await a;
  assert.deepEqual(pieces(contents), ['bench']);
  assert.ok(overlays(contents) > 0, "the later block's overlays stay");
});

test('flicking A, B and back to A ends on A alone, whichever loads first', async () => {
  const meshes = delayedMeshes();
  const contents = createBlockContents(kit, meshes.source);
  const first = contents.show(block('a', 'anvil'));
  const second = contents.show(block('b', 'bench'));
  const third = contents.show(block('a', 'anvil'));
  meshes.load('/anvil.glb');
  await Promise.all([first, third]);
  meshes.load('/bench.glb');
  await second;
  // The first show of A is obsolete although its key is the shown one: only the latest show adds its mesh.
  assert.deepEqual(pieces(contents), ['anvil']);
  assert.ok(overlays(contents) > 0);
});

test('a block shown on its own gets its overlays at once and its meshes once they load', async () => {
  const meshes = delayedMeshes();
  const contents = createBlockContents(kit, meshes.source);
  const shown = contents.show(block('a', 'anvil'));
  assert.equal(contents.layers.ground.children.length, 16 * 16 + 1, 'a quad a tile and the grid');
  assert.deepEqual(pieces(contents), []);
  meshes.load('/anvil.glb');
  await shown;
  assert.deepEqual(pieces(contents), ['anvil']);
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
