import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import os from 'node:os';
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
  mergeCatalogDraft,
  mergeScannedCatalog,
  moveTrackBetweenBuckets,
  OVERWORLD_FAMILIES,
  OVERWORLD_MOODS,
  prepareCatalogSave,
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

test('fallback cycles terminate immediately in resolveMusicPlace while validateMusicCatalog catches them (R11719-5)', () => {
  const cyclic = structuredClone(shippedCatalog);
  cyclic.buckets['region:default/sunny'].fallback = 'region:temperate/sunny';
  const errors = validateMusicCatalog(cyclic);
  assert.ok(errors.some(e => e.includes('Fallback cycle detected')));

  const resolved = resolveMusicPlace(cyclic, { biome: 'TemperateForest' });
  assert.equal(resolved.desiredBucketId, 'region:temperate/sunny');
  assert.equal(resolved.effectiveBucketId, null);
  assert.ok(resolved.candidatesTried.includes('region:temperate/sunny'));
});

test('empty Port Lee override falls through cleanly to inn and night settlement cues (R11719-6)', () => {
  const cat = structuredClone(shippedCatalog);
  cat.tracks['t-inn'] = { title: 'Inn', file: 't-inn.ogg', durationSeconds: 60, gainDb: 0, loopable: true };
  cat.tracks['t-port'] = { title: 'Port', file: 't-port.ogg', durationSeconds: 60, gainDb: 0, loopable: false };
  cat.tracks['t-port-night'] = { title: 'Port Night', file: 't-port-night.ogg', durationSeconds: 60, gainDb: 0, loopable: false };
  cat.buckets['settlement:port/night'] = {
    label: 'Port · Night',
    group: 'settlement',
    fallback: 'settlement:port',
    fallThrough: true,
    tracks: ['t-port-night'],
  };
  let populated = assignTrackToBucket(cat, 't-inn', 'building:inn');
  populated = assignTrackToBucket(populated, 't-port', 'settlement:port');

  assert.equal(
    resolveMusicPlace(populated, { namedPlaceId: 'port-lee', buildingService: 'inn', settlementKindId: 'port' }).effectiveBucketId,
    'building:inn',
  );
  assert.equal(
    resolveMusicPlace(populated, { namedPlaceId: 'port-lee', settlementKindId: 'port', isNight: true }).effectiveBucketId,
    'settlement:port/night',
  );
  assert.equal(
    resolveMusicPlace(populated, { namedPlaceId: 'port-lee', settlementKindId: 'port' }).effectiveBucketId,
    'settlement:port',
  );
});

test('validateMusicCatalog rejects negative/out-of-range pacing and track values matching MusicCatalog.Parse (R11719-7)', () => {
  const badFade = structuredClone(shippedCatalog);
  badFade.defaults.fadeSeconds = -1;
  assert.ok(validateMusicCatalog(badFade).some(e => e.includes('defaults.fadeSeconds')));

  const badGap = structuredClone(shippedCatalog);
  badGap.defaults.gapSecondsMin = -5;
  assert.ok(validateMusicCatalog(badGap).some(e => e.includes('defaults.gapSecondsMin')));

  const badVol = structuredClone(shippedCatalog);
  badVol.defaults.musicVolume = 0;
  assert.ok(validateMusicCatalog(badVol).some(e => e.includes('defaults.musicVolume')));

  const badDuck = structuredClone(shippedCatalog);
  badDuck.defaults.duckGain = 1.5;
  assert.ok(validateMusicCatalog(badDuck).some(e => e.includes('defaults.duckGain')));

  const badTrack = structuredClone(shippedCatalog);
  badTrack.tracks['t-bad'] = { title: 'Bad', file: '../bad.ogg', durationSeconds: 0, gainDb: -90, loopable: false };
  const trackErrors = validateMusicCatalog(badTrack);
  assert.ok(trackErrors.some(e => e.includes('file')));
  assert.ok(trackErrors.some(e => e.includes('durationSeconds')));
  assert.ok(trackErrors.some(e => e.includes('gainDb')));
});

test('Scan Masters only infers bucket membership for newly discovered tracks (R11719-8)', () => {
  const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'music-scan-test-'));
  try {
    const mastersDir = path.join(tmp, 'authoring/assets/music/masters/region/canyon/sunny');
    const catalogPath = path.join(tmp, 'content/game/music/catalog.json');
    fs.mkdirSync(mastersDir, { recursive: true });
    fs.mkdirSync(path.dirname(catalogPath), { recursive: true });
    fs.writeFileSync(catalogPath, JSON.stringify(shippedCatalog, null, 2));

    const wavPath = path.join(mastersDir, 'move-me.wav');
    execFileSync('ffmpeg', ['-y', '-f', 'lavfi', '-i', 'sine=frequency=220:duration=0.5', '-ar', '44100', '-ac', '1', wavPath], { stdio: 'ignore' });

    const tool = path.join(repoRoot, 'authoring/tools/music/music-tool.mjs');
    execFileSync(process.execPath, [tool, 'scan', '--root', tmp, '--no-validate'], { stdio: 'pipe' });

    const afterFirstScan = JSON.parse(fs.readFileSync(catalogPath, 'utf8'));
    assert.deepEqual(afterFirstScan.buckets['region:canyon/sunny'].tracks, ['move-me']);

    // Move track from region:canyon/sunny -> building:inn and save
    const moved = moveTrackBetweenBuckets(afterFirstScan, 'move-me', 'region:canyon/sunny', 'building:inn');
    fs.writeFileSync(catalogPath, JSON.stringify(moved, null, 2));

    // Re-running Scan Masters must NOT re-add 'move-me' back into region:canyon/sunny
    execFileSync(process.execPath, [tool, 'scan', '--root', tmp, '--no-validate'], { stdio: 'pipe' });
    const afterSecondScan = JSON.parse(fs.readFileSync(catalogPath, 'utf8'));
    assert.deepEqual(afterSecondScan.buckets['region:canyon/sunny'].tracks, []);
    assert.deepEqual(afterSecondScan.buckets['building:inn'].tracks, ['move-me']);
  } finally {
    fs.rmSync(tmp, { recursive: true, force: true });
  }
});

test('mergeCatalogDraft preserves CLI Scan Masters additions when saving an older CMS tab and flags true field conflicts (R11719-12)', () => {
  const baseSaved = structuredClone(shippedCatalog);

  // Older open tab changes only Crossfade (fadeSeconds: 1.5)
  const staleDraft = structuredClone(baseSaved);
  staleDraft.defaults.fadeSeconds = 1.5;

  // Meanwhile CLI Scan Masters adds a canyon track + assignment and another user updates gapSecondsMax
  const diskCatalog = structuredClone(baseSaved);
  diskCatalog.defaults.gapSecondsMax = 24;
  diskCatalog.tracks['canyon-wind'] = {
    title: 'Canyon Wind',
    file: 'canyon-wind.ogg',
    durationSeconds: 95,
    gainDb: 0,
    loopable: false,
    sourceFile: 'region/canyon/sunny/canyon-wind.wav',
  };
  diskCatalog.buckets['region:canyon/sunny'].tracks = ['canyon-wind'];

  const merged = mergeCatalogDraft(staleDraft, baseSaved, diskCatalog);
  assert.equal(merged.diskChanged, true);
  assert.deepEqual(merged.conflicts, []);
  assert.equal(merged.catalog.defaults.fadeSeconds, 1.5);
  assert.equal(merged.catalog.defaults.gapSecondsMax, 24);
  assert.ok(merged.catalog.tracks['canyon-wind']);
  assert.deepEqual(merged.catalog.buckets['region:canyon/sunny'].tracks, ['canyon-wind']);

  // Conflicting edit on the same field (both draft and disk changed fadeSeconds differently) is flagged cleanly,
  // and confirming Save Catalog a second time preserves all non-conflicting disk additions alongside the confirmed value (R11719-13).
  const conflictingDisk = structuredClone(diskCatalog);
  conflictingDisk.defaults.fadeSeconds = 4.0;
  const step1 = prepareCatalogSave(staleDraft, baseSaved, conflictingDisk);
  assert.equal(step1.status, 'conflict');
  assert.equal(step1.diskChanged, true);
  assert.deepEqual(step1.conflicts, ['defaults.fadeSeconds']);
  assert.equal(step1.draftCatalog.defaults.fadeSeconds, 1.5);
  assert.equal(step1.draftCatalog.defaults.gapSecondsMax, 24);
  assert.ok(step1.draftCatalog.tracks['canyon-wind']);
  assert.deepEqual(step1.draftCatalog.buckets['region:canyon/sunny'].tracks, ['canyon-wind']);

  // Second Save attempt after conflict confirmation must remain valid and retain canyon-wind & gapSecondsMax
  const step2 = prepareCatalogSave(step1.draftCatalog, step1.savedCatalog, conflictingDisk);
  assert.equal(step2.status, 'ready');
  assert.deepEqual(step2.conflicts, []);
  assert.deepEqual(validateMusicCatalog(step2.draftCatalog), []);
  assert.equal(step2.draftCatalog.defaults.fadeSeconds, 1.5);
  assert.equal(step2.draftCatalog.defaults.gapSecondsMax, 24);
  assert.ok(step2.draftCatalog.tracks['canyon-wind']);
  assert.deepEqual(step2.draftCatalog.buckets['region:canyon/sunny'].tracks, ['canyon-wind']);
});
