import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import {
  addOverrideBucket,
  assignTrackToBucket,
  computeCoverage,
  moveTrackBetweenBuckets,
  OVERWORLD_FAMILIES,
  OVERWORLD_MOODS,
  resolveMusicPlace,
  validateMusicCatalog,
} from '../src/music/musicModel';

function findRepoRoot(startDir) {
  let cur = startDir;
  while (cur !== path.dirname(cur)) {
    if (fs.existsSync(path.join(cur, 'content/game/music/catalog.json'))) return cur;
    cur = path.dirname(cur);
  }
  throw new Error('Could not locate content/game/music/catalog.json from ' + startDir);
}

const repoRoot = findRepoRoot(path.dirname(fileURLToPath(import.meta.url)));
const shippedCatalog = JSON.parse(fs.readFileSync(path.join(repoRoot, 'content/game/music/catalog.json'), 'utf8'));

test('shipped music catalog validates cleanly and declares all region families including canyon', () => {
  assert.deepEqual(validateMusicCatalog(shippedCatalog), []);
  for (const family of OVERWORLD_FAMILIES) {
    for (const mood of OVERWORLD_MOODS) {
      assert.ok(shippedCatalog.buckets[`region:${family}/${mood}`], `missing region:${family}/${mood}`);
    }
  }
});

test('music resolver enforces 6-tier precedence, canyon family, night over rain, and underground isolation', () => {
  const cat = structuredClone(shippedCatalog);
  cat.tracks['t-sunny'] = { title: 'Sunny', file: 't-sunny.ogg', durationSeconds: 90, gainDb: 0, loopable: false };
  cat.tracks['t-canyon'] = { title: 'Canyon', file: 't-canyon.ogg', durationSeconds: 90, gainDb: 0, loopable: false };
  cat.tracks['t-night'] = { title: 'Night', file: 't-night.ogg', durationSeconds: 90, gainDb: 0, loopable: false };
  cat.tracks['t-port'] = { title: 'Port', file: 't-port.ogg', durationSeconds: 90, gainDb: 0, loopable: true };
  cat.tracks['t-inn'] = { title: 'Inn', file: 't-inn.ogg', durationSeconds: 90, gainDb: 0, loopable: true };
  cat.tracks['t-sump'] = { title: 'Sump', file: 't-sump.ogg', durationSeconds: 90, gainDb: 0, loopable: false };

  let updated = assignTrackToBucket(cat, 't-sunny', 'region:default/sunny');
  updated = assignTrackToBucket(updated, 't-canyon', 'region:canyon/sunny');
  updated = assignTrackToBucket(updated, 't-night', 'region:default/night');
  updated = assignTrackToBucket(updated, 't-port', 'settlement:port');
  updated = assignTrackToBucket(updated, 't-inn', 'building:inn');
  updated = assignTrackToBucket(updated, 't-sump', 'underground:foul-sump');

  // Night overrides rain in canyon (no night+rain split) and falls back to region:default/night.
  const canyonNightRain = resolveMusicPlace(updated, {
    biome: 'Desert',
    inCanyon: true,
    isNight: true,
    fall: 'Rain',
    precipitation: 0.9,
  });
  assert.equal(canyonNightRain.effectiveBucketId, 'region:default/night');

  // Canyon daytime picks region:canyon/sunny over underlying biome.
  const canyonDay = resolveMusicPlace(updated, { biome: 'TemperateForest', inCanyon: true });
  assert.equal(canyonDay.effectiveBucketId, 'region:canyon/sunny');

  // Building beats settlement, and unpopulated building falls through to settlement.
  const inn = resolveMusicPlace(updated, { buildingService: 'inn', settlementKindId: 'port' });
  assert.equal(inn.effectiveBucketId, 'building:inn');
  const butcherInPort = resolveMusicPlace(updated, { buildingService: 'butcher', settlementKindId: 'port' });
  assert.equal(butcherInPort.effectiveBucketId, 'settlement:port');

  // Empty underground cave must isolate to silence rather than leaking sunny overworld.
  const emptyCave = resolveMusicPlace(updated, { undergroundKind: 'cave', biome: 'TemperateForest' });
  assert.equal(emptyCave.effectiveBucketId, null);

  // Populated foul sump resolves cleanly.
  const sump = resolveMusicPlace(updated, { undergroundKind: 'foul-sump' });
  assert.equal(sump.effectiveBucketId, 'underground:foul-sump');

  // Move track and coverage tracking
  const moved = moveTrackBetweenBuckets(updated, 't-port', 'settlement:port', 'settlement:town');
  assert.equal(moved.buckets['settlement:port'].tracks.length, 0);
  assert.deepEqual(moved.buckets['settlement:town'].tracks, ['t-port']);

  const withCustom = addOverrideBucket(moved, 'place:custom-shrine', {
    label: 'Custom Shrine',
    group: 'place',
    fallback: null,
    fallThrough: true,
    tracks: [],
  });
  assert.ok(withCustom.buckets['place:custom-shrine']);
  assert.equal(computeCoverage(withCustom).trackCount, 6);
});
