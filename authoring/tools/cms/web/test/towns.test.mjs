// The Towns page's frame helpers (#11404): run with `pnpm run test`.
import assert from 'node:assert/strict';
import test from 'node:test';
import * as THREE from 'three';
import { cellAt, pieceAt, steps, tileAt, toFrame, toWorld } from '../src/towns.ts';

const close = (actual, expected, label) => assert.ok(Math.abs(actual - expected) < 1e-6, `${label}: ${actual} is not ${expected}`);

// A town facing north-east-ish, two columns by two rows, landward edge 52 m behind the seat (TownGround: Waterfront 12 m).
const angle = 0.6;
const town = {
  x: 1000,
  z: -500,
  facing: [Math.cos(angle), Math.sin(angle)],
  grid: { columns: 2, rows: 2, landward: -52, waterfront: 12, acrossMin: -32, blockMetres: 32 },
  cells: [
    { column: 0, row: 0, level: 4, ground: Array(16).fill('S'.repeat(16)) },
    { column: 0, row: 1, level: 5, ground: Array(16).fill('L'.repeat(16)) },
    { column: 1, row: 0, level: 4, ground: ['Y'.repeat(15) + 'G', ...Array(15).fill('Y'.repeat(16))] },
    { column: 1, row: 1, level: 5, ground: Array(16).fill('R'.repeat(16)) },
  ],
};

test('a frame point goes to the world and back (TownGround.World and Local)', () => {
  for (const [along, across] of [
    [0, 0],
    [12, -32],
    [-52, 31.5],
    [3.25, -7.75],
  ]) {
    const world = toWorld(town, along, across);
    const back = toFrame(town, world.x, world.z);
    close(back.along, along, 'along');
    close(back.across, across, 'across');
  }
  // +along is the facing.
  const ahead = toWorld(town, 1, 0);
  close(ahead.x - town.x, Math.cos(angle), 'facing x');
  close(ahead.z - town.z, Math.sin(angle), 'facing z');
});

test('a tile is read from its cell, rows across and tiles from land to water', () => {
  assert.equal(cellAt(town, -52, -32)?.column, 0);
  assert.equal(cellAt(town, -20, 0)?.row, 1);
  assert.equal(cellAt(town, 12, 0), undefined, 'the waterfront is off the grid');
  assert.equal(cellAt(town, 0, -33), undefined);
  assert.equal(tileAt(town, -51, -31), 'S');
  assert.equal(tileAt(town, -51, 1), 'L');
  // The last tile toward the water in the first row of the waterfront block is the garden.
  assert.equal(tileAt(town, 11, -31), 'G');
  assert.equal(tileAt(town, 11, -29), 'Y');
});

test('steps pair the neighbouring blocks at different levels', () => {
  const found = steps(town);
  assert.equal(found.length, 2);
  assert.ok(found.every(step => step.a.row === 0 && step.b.row === 1 && step.rise === 1));
});

test('a piece corner is turned as three.js turns it', () => {
  const quaternion = new THREE.Quaternion().setFromAxisAngle(new THREE.Vector3(0, 1, 0), 1.1);
  const piece = { at: [10, 3, -4], turn: [quaternion.x, quaternion.y, quaternion.z, quaternion.w] };
  const expected = new THREE.Vector3(2.5, 0, -1.5).applyQuaternion(quaternion);
  const [x, z] = pieceAt(piece, [2.5, -1.5]);
  close(x, 10 + expected.x, 'x');
  close(z, -4 + expected.z, 'z');
});
