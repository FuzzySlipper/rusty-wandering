// Golden reviews on Studio's store (#11516): run with `pnpm run test`.
import assert from 'node:assert/strict';
import test from 'node:test';
import { attachApiBase } from '../src/host/api.ts';
import { ScopeReviews } from '../src/host/reviews.ts';

// Studio's review store as its Go handlers keep it: an omitted contentHash keeps the stored one, and the listing
// projects a rating made against another revision as stale.
const stored = new Map();
const project = (review, liveHash) =>
  liveHash && review.contentHash && review.contentHash !== liveHash
    ? { ...review, stale: true, rating: '', previousRating: review.rating || undefined }
    : { ...review, stale: false };

globalThis.fetch = async (url, init = {}) => {
  const address = new URL(url);
  const json = body => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
  if (address.pathname.endsWith('/api/mounts')) return json({ mounts: [] });
  if (init.method === 'PUT') {
    const patch = JSON.parse(init.body);
    const key = `${patch.scope}\n${patch.assetId}`;
    const current = stored.get(key) ?? { scope: patch.scope, assetId: patch.assetId, rating: '', marked: false, note: '', contentHash: '' };
    const next = { ...current };
    for (const field of ['rating', 'marked', 'note']) if (patch[field] !== undefined) next[field] = patch[field];
    if (patch.contentHash) next.contentHash = patch.contentHash;
    stored.set(key, next);
    return json(next);
  }
  const liveHash = address.searchParams.get('liveHash') ?? '';
  return json({ reviews: [...stored.values()].map(review => project(review, liveHash)) });
};

await attachApiBase('http://studio.test/ext/world', 'http://studio.test/api');

for (const edit of [{ note: 'checked the bank' }, { marked: true }]) {
  test(`${Object.keys(edit)[0]} edit leaves a stale rating stale`, async () => {
    stored.clear();
    const first = new ScopeReviews('golden', 'export-a');
    await first.loaded;
    await first.save('E12', { rating: 'good' });

    const later = new ScopeReviews('golden', 'export-b');
    await later.loaded;
    assert.equal(later.rows.get('E12').stale, true);

    const saved = await later.save('E12', edit);
    assert.equal(saved.stale, true);
    assert.equal(saved.rating, '');
    assert.equal(saved.previousRating, 'good');

    const reloaded = new ScopeReviews('golden', 'export-b');
    await reloaded.loaded;
    assert.equal(reloaded.rows.get('E12').stale, true, 'stale after reload too');
    assert.equal(reloaded.rows.get('E12').previousRating, 'good');
  });
}

test('rating again renews it against the live export', async () => {
  stored.clear();
  const first = new ScopeReviews('golden', 'export-a');
  await first.loaded;
  await first.save('E12', { rating: 'good' });
  const later = new ScopeReviews('golden', 'export-b');
  await later.loaded;
  const saved = await later.save('E12', { rating: 'maybe' });
  assert.equal(saved.stale, false);
  assert.equal(saved.rating, 'maybe');
  const reloaded = new ScopeReviews('golden', 'export-b');
  await reloaded.loaded;
  assert.equal(reloaded.rows.get('E12').rating, 'maybe');
});
