// The town block view's contents (#11401): run with `pnpm run test`.
import assert from 'node:assert/strict';
import test from 'node:test';
import * as THREE from 'three';
import { createBlockContents } from '../src/viewer/TownBlockContents.ts';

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
