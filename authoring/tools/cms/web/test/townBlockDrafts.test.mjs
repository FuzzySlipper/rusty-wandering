// The town block editor's drafts across a save (#11517 R11517-1): run with `pnpm run test`.
import assert from 'node:assert/strict';
import test from 'node:test';
import { BlockDrafts } from '../src/townBlockDrafts.ts';

const ground = Array(16).fill('S'.repeat(16));
const edges = { north: 'street', east: 'street', south: 'street', west: 'street' };
const listed = markers => ({ key: 'a', role: 'test', ground, edges, markers, file: 'a.json' });
const lamp = x => ({ kind: 'lamp', at: [x, 8] });

test('an edit made while a save is in flight stays, unsaved, with its history (R11517-1)', () => {
  const drafts = new BlockDrafts();
  const stack = drafts.for(listed([]));
  stack.push({ ...stack.current, markers: [lamp(8)] });
  // Save clicked: this is what goes to the server.
  const submitted = structuredClone(stack.current);
  // The marker is moved again before the save answers.
  stack.push({ ...stack.current, markers: [lamp(12)] });
  // The save answers, and the page reloads the file as the server wrote it.
  drafts.saved(listed([lamp(8)]), submitted);
  assert.deepEqual(stack.current.markers, [lamp(12)], 'the later edit is kept');
  assert.ok(drafts.dirty('a'), 'and is still to be saved');
  assert.ok(stack.canUndo);
  stack.undo();
  assert.deepEqual(stack.current.markers, [lamp(8)], 'its history is kept too');
});

test('a draft unchanged since its save takes the file as its new baseline, with no history', () => {
  const drafts = new BlockDrafts();
  const stack = drafts.for(listed([]));
  stack.push({ ...stack.current, markers: [lamp(8)] });
  const submitted = structuredClone(stack.current);
  drafts.saved(listed([lamp(8)]), submitted);
  assert.equal(drafts.dirty('a'), false);
  assert.equal(stack.canUndo, false);
  assert.equal('file' in stack.current, false, 'the draft is the file, without what the listing adds');
});

test('undoing back to before the save while it is in flight leaves the draft unsaved against the file (R11517-2)', () => {
  const drafts = new BlockDrafts();
  const stack = drafts.for(listed([]));
  stack.push({ ...stack.current, markers: [lamp(8)] });
  const submitted = structuredClone(stack.current);
  // Ctrl+Z before the save answers: the draft is back to no lamp.
  stack.undo();
  drafts.saved(listed([lamp(8)]), submitted);
  assert.deepEqual(stack.current.markers, [], 'the undo is kept');
  assert.ok(drafts.dirty('a'), 'and differs from the file, which has the lamp, so it can be saved');
  assert.ok(stack.canRedo, 'redo still brings the lamp back');
  stack.redo();
  assert.equal(drafts.dirty('a'), false, 'which is what the file holds');
});

test('after a later edit is kept, undoing to the pre-save state is unsaved and redoing to the file is clean (R11517-2)', () => {
  const drafts = new BlockDrafts();
  const stack = drafts.for(listed([]));
  stack.push({ ...stack.current, markers: [lamp(8)] });
  const submitted = structuredClone(stack.current);
  stack.push({ ...stack.current, markers: [lamp(12)] });
  drafts.saved(listed([lamp(8)]), submitted);
  stack.undo();
  assert.deepEqual(stack.current.markers, [lamp(8)]);
  assert.equal(drafts.dirty('a'), false, 'the saved lamp is what the file holds');
  stack.undo();
  assert.deepEqual(stack.current.markers, []);
  assert.ok(drafts.dirty('a'), 'the pre-save block differs from the file');
});
