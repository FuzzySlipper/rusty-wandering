import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import {
  addOverrideBucket,
  assignTrackToBucket,
  assignUploadedMastersToBucket,
  buildMasterUploadRelPath,
  computeCoverage,
  isSupportedAudioFile,
  mergeScannedCatalog,
  moveTrackBetweenBuckets,
  OVERWORLD_FAMILIES,
  OVERWORLD_MOODS,
  resolveMusicPlace,
  sanitizeUploadFileName,
  sourceFileFromUploadPath,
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

test('mergeScannedCatalog preserves unsaved assignments, pacing, and gainDb across Scan Masters', () => {
  const baseSaved = structuredClone(shippedCatalog);
  baseSaved.tracks['t-inn'] = { title: 'Hearthside', file: 't-inn.ogg', durationSeconds: 60, gainDb: 0, loopable: true, sourceFile: 'building/inn/hearth.wav' };
  baseSaved.tracks['t-field'] = { title: 'Meadow', file: 't-field.ogg', durationSeconds: 90, gainDb: 0, loopable: false, sourceFile: 'region/default/meadow.wav' };
  baseSaved.buckets['building:inn'].tracks = ['t-inn'];

  // Simulate user making unsaved assignment, bucket gap, default gap, and track gainDb edits before Scan Masters
  let draft = assignTrackToBucket(baseSaved, 't-field', 'region:canyon/sunny');
  draft = {
    ...draft,
    defaults: { ...draft.defaults, gapSecondsMin: 18, gapSecondsMax: 42 },
    tracks: {
      ...draft.tracks,
      't-inn': { ...draft.tracks['t-inn'], gainDb: -3.5, title: 'Hearthside (Trimmed)' },
    },
    buckets: {
      ...draft.buckets,
      'region:canyon/sunny': { ...draft.buckets['region:canyon/sunny'], mode: 'playlist', gapSecondsMin: 10, gapSecondsMax: 25 },
    },
  };

  // Simulate Scan Masters writing a new discovered master and updating an untouched track duration on disk
  const diskCatalog = structuredClone(baseSaved);
  diskCatalog.tracks['t-inn'].durationSeconds = 62.5;
  diskCatalog.tracks['t-new-master'] = { title: 'Red Canyon', file: 't-new-master.ogg', durationSeconds: 110, gainDb: 0, loopable: false, sourceFile: 'region/canyon/sunny/red-canyon.wav' };
  diskCatalog.buckets['region:canyon/sunny'].tracks = ['t-new-master'];

  const merged = mergeScannedCatalog(draft, baseSaved, diskCatalog);

  // Unsaved draft edits AND newly scanned bucket assignment both survive
  assert.deepEqual(merged.buckets['region:canyon/sunny'].tracks, ['t-field', 't-new-master']);
  assert.equal(merged.buckets['region:canyon/sunny'].gapSecondsMin, 10);
  assert.equal(merged.buckets['region:canyon/sunny'].gapSecondsMax, 25);
  assert.equal(merged.defaults.gapSecondsMin, 18);
  assert.equal(merged.defaults.gapSecondsMax, 42);
  assert.equal(merged.tracks['t-inn'].gainDb, -3.5);
  assert.equal(merged.tracks['t-inn'].title, 'Hearthside (Trimmed)');

  // Disk updates from Scan Masters are still incorporated for unedited tracks/new masters
  assert.equal(merged.tracks['t-inn'].durationSeconds, 62.5);
  assert.ok(merged.tracks['t-new-master']);
  assert.notEqual(JSON.stringify(merged), JSON.stringify(diskCatalog));
});

test('upload path builders and assignUploadedMastersToBucket map dropped files to buckets or Inbox cleanly', () => {
  assert.equal(isSupportedAudioFile('Canyon Theme (Master).WAV'), true);
  assert.equal(isSupportedAudioFile('notes.txt'), false);
  assert.equal(sanitizeUploadFileName('../Bad Path/Canyon Theme (v2)!.FLAC'), 'canyon-theme-v2.flac');

  assert.equal(buildMasterUploadRelPath(null, 'New Sketch.ogg'), 'music/masters/new-sketch.ogg');
  assert.equal(
    buildMasterUploadRelPath('region:canyon/sunny', 'Red Dust.wav'),
    'music/masters/region/canyon/sunny/red-dust.wav',
  );
  assert.equal(
    buildMasterUploadRelPath('settlement:port/night', 'Dockside.wav', 2),
    'music/masters/settlement/port/night/dockside-2.wav',
  );
  assert.equal(
    sourceFileFromUploadPath('music/masters/building/inn/hearthside.wav'),
    'building/inn/hearthside.wav',
  );

  // Dropped file onto an unsaved custom override bucket survives scan merge and assigns by sourceFile
  const baseSaved = structuredClone(shippedCatalog);
  const draft = addOverrideBucket(baseSaved, 'place:custom-shrine', {
    label: 'Custom Shrine',
    group: 'place',
    fallback: null,
    fallThrough: true,
    tracks: [],
  });
  const diskCatalog = structuredClone(baseSaved);
  diskCatalog.tracks['shrine-bell'] = {
    title: 'Shrine Bell',
    file: 'shrine-bell.ogg',
    durationSeconds: 75,
    gainDb: 0,
    loopable: false,
    sourceFile: 'place/custom-shrine/shrine-bell.wav',
  };

  const merged = mergeScannedCatalog(draft, baseSaved, diskCatalog);
  const res = assignUploadedMastersToBucket(
    merged,
    ['place/custom-shrine/shrine-bell.wav'],
    'place:custom-shrine',
  );
  assert.deepEqual(res.assignedTrackIds, ['shrine-bell']);
  assert.deepEqual(res.catalog.buckets['place:custom-shrine'].tracks, ['shrine-bell']);
});
