// Pure wildlife chart raster & sampling rules (#10616): run with `pnpm run test`.
import assert from 'node:assert/strict';
import test from 'node:test';
import {
  buildKindColours,
  computeSeaDistance,
  paintWildlifePixels,
  sampleWildlifeAt,
} from '../src/wildlife/paint.ts';

function fixture() {
  // 4x4 continent: col 0 is Sea (biome 0, water 1), cols 1..3 are Grassland (6), Desert (8), IceField (1).
  const pixels = 4;
  const metresPerPixel = 10000;
  const radius = (pixels * metresPerPixel) / 2;
  const biome = new Uint8Array(pixels * pixels);
  const water = new Uint8Array(pixels * pixels);
  const elevation = new Float32Array(pixels * pixels).fill(100);
  const rock = new Float32Array(pixels * pixels).fill(0.1);
  const shade = new Float32Array(pixels * pixels).fill(1);
  for (let y = 0; y < pixels; y++) {
    biome[y * pixels + 0] = 0;
    water[y * pixels + 0] = 1;
    biome[y * pixels + 1] = 6; // Grassland: neutral only
    biome[y * pixels + 2] = 8; // Desert: neutral + hostile overlap
    biome[y * pixels + 3] = 1; // IceField: hostile only
  }
  const biomes = [
    'Sea',
    'IceField',
    'Tundra',
    'BorealForest',
    'ColdSteppe',
    'TemperateForest',
    'Grassland',
    'Shrubland',
    'Desert',
    'Rainforest',
    'Alpine',
  ].map((name, index) => ({
    index,
    name,
    colour: '#666666',
    areaKm2: 100,
    landShare: 0.1,
    status: 'empty',
    neutralKinds: [],
    hostileKinds: [],
    birdKinds: [],
    neutralDensity: 0,
    hostileDensity: 0,
    seededNeutralHerds: 0,
    seededHostileHerds: 0,
  }));
  const preview = {
    world: { seed: 19, size: radius * 2, radius, generatorVersion: 108, pixels, metresPerPixel },
    placement: { regionMetres: 1024, biomeSamplesPerSide: 4, sanctuaryMetres: 160, riverRegions: 0 },
    summary: {
      landKm2: 1200,
      neutralOnlyKm2: 400,
      hostileOnlyKm2: 400,
      overlapKm2: 400,
      emptyKm2: 0,
      totalNeutralHerds: 10,
      totalNeutralAnimals: 40,
      totalHostileHerds: 2,
      totalHostileAnimals: 4,
    },
    kinds: [
      {
        id: 'ground-sloth',
        name: 'Giant ground sloth',
        group: 'neutral',
        pressed: 'stand',
        riverBound: false,
        colour: '#8a6a48',
        habitat: { Grassland: 1.0 },
        social: { shape: 'herd', min: 3, max: 8 },
        population: { herdsPerKm2: 0.4, rangeMetres: 300, recoveryDays: 12 },
        schedule: 'day-grazer',
        seededHerds: 5,
        seededAnimals: 25,
        countryKm2: 400,
        weightedKm2: 400,
        byBiome: { Grassland: 5 },
      },
      {
        id: 'glyptodon',
        name: 'Glyptodon',
        group: 'neutral',
        pressed: 'hunker',
        riverBound: false,
        colour: '#6e6250',
        habitat: { Desert: 1.0 },
        social: { shape: 'solitary', min: 1, max: 2 },
        population: { herdsPerKm2: 0.2, rangeMetres: 200, recoveryDays: 20 },
        schedule: 'dusk-and-dawn',
        seededHerds: 5,
        seededAnimals: 15,
        countryKm2: 400,
        weightedKm2: 400,
        byBiome: { Desert: 5 },
      },
      {
        id: 'gaunt',
        name: 'Gaunt',
        group: 'hostile',
        pressed: 'hunt',
        riverBound: false,
        colour: '#8a7d6a',
        habitat: { Desert: 1.0 },
        social: { shape: 'solitary', min: 1, max: 1 },
        population: { herdsPerKm2: 0.01, rangeMetres: 200, recoveryDays: 30 },
        schedule: 'dusk-and-dawn',
        seededHerds: 1,
        seededAnimals: 1,
        countryKm2: 400,
        weightedKm2: 400,
        byBiome: { Desert: 1 },
      },
      {
        id: 'drift-runner',
        name: 'Drift-runner',
        group: 'hostile',
        pressed: 'hunt',
        riverBound: false,
        colour: '#b5b0a6',
        habitat: { IceField: 1.0 },
        social: { shape: 'band', min: 3, max: 5 },
        population: { herdsPerKm2: 0.004, rangeMetres: 400, recoveryDays: 30 },
        schedule: 'dusk-and-dawn',
        seededHerds: 1,
        seededAnimals: 3,
        countryKm2: 400,
        weightedKm2: 400,
        byBiome: { IceField: 1 },
      },
    ],
    birds: [
      {
        id: 'line-shag',
        name: 'Line shag',
        group: 'birds',
        kind: 'sky',
        habitat: { Grassland: 1.5, Desert: 1.5 },
        seasons: ['Spring', 'Summer'],
        hours: [6, 19],
        seaWithinMetres: 15000,
        flockMin: 10,
        flockMax: 14,
        countryKm2: 400,
      },
    ],
    underground: [],
    biomes,
    hostileHomes: [],
  };
  return { raster: { pixels, radius, metresPerPixel, biome, water, elevation, rock }, shade, preview };
}

test('computeSeaDistance measures exact multi-source distance from sea pixels', () => {
  const { raster } = fixture();
  const dist = computeSeaDistance(raster.water, raster.pixels, raster.metresPerPixel);
  assert.equal(dist[0], 0);
  assert.equal(dist[1], 10000);
  assert.equal(dist[2], 20000);
  assert.equal(dist[3], 30000);
});

test('chart mode distinguishes neutral-only, hostile-only, and neutral+hostile overlap', () => {
  const { raster, shade, preview } = fixture();
  const seaDist = computeSeaDistance(raster.water, raster.pixels, raster.metresPerPixel);
  const colours = buildKindColours(preview);
  const enabled = new Set(['ground-sloth', 'glyptodon', 'gaunt', 'drift-runner']);
  const rgba = paintWildlifePixels(raster, seaDist, shade, preview, { mode: 'chart', enabledIds: enabled, colours });
  const pixel = col => [rgba[col * 4], rgba[col * 4 + 1], rgba[col * 4 + 2]];

  // Col 1 (Grassland): neutral green (G highest)
  assert.ok(pixel(1)[1] > pixel(1)[0] && pixel(1)[1] > pixel(1)[2], `neutral pixel ${pixel(1)}`);
  // Col 2 (Desert): overlap magenta (R and B both high, G low)
  assert.ok(pixel(2)[0] > 180 && pixel(2)[2] > 180 && pixel(2)[1] < 130, `overlap pixel ${pixel(2)}`);
  // Col 3 (IceField): hostile red (R highest)
  assert.ok(pixel(3)[0] > 200 && pixel(3)[1] < 120 && pixel(3)[2] < 120, `hostile pixel ${pixel(3)}`);
});

test('toggling a kind off clears its range and coastal birds stop past seaWithinMetres', () => {
  const { raster, shade, preview } = fixture();
  const seaDist = computeSeaDistance(raster.water, raster.pixels, raster.metresPerPixel);
  const colours = buildKindColours(preview);

  const onlyCoastalBird = new Set(['line-shag']);
  const rgba = paintWildlifePixels(raster, seaDist, shade, preview, { mode: 'ranges', enabledIds: onlyCoastalBird, colours });
  const px = col => [rgba[col * 4], rgba[col * 4 + 1], rgba[col * 4 + 2]];

  // Col 1 is 10 km from sea (<= 15 km): painted with line-shag blue, brighter than empty land (50, 56, 52).
  assert.ok(px(1)[2] > 120, `coastal bird within range: ${px(1)}`);
  // Col 2 is 20 km from sea (> 15 km): falls back to empty land colour (50, 56, 52).
  assert.deepEqual(px(2), [50, 56, 52]);
});

test('sampleWildlifeAt reports active species, coastal filter, and neutral/hostile conflict', () => {
  const { raster, preview } = fixture();
  const seaDist = computeSeaDistance(raster.water, raster.pixels, raster.metresPerPixel);
  const colours = buildKindColours(preview);
  const all = new Set(['ground-sloth', 'glyptodon', 'gaunt', 'drift-runner', 'line-shag']);

  // Col 1 centre: x = -radius + 1.5 * 10000 = -5000
  const grass = sampleWildlifeAt(raster, seaDist, preview, -5000, 0, all, colours);
  assert.equal(grass.biomeName, 'Grassland');
  assert.equal(grass.conflict, false);
  assert.deepEqual(grass.neutral.map(n => n.id), ['ground-sloth']);
  assert.deepEqual(grass.birds.map(b => b.id), ['line-shag']);

  // Col 2 centre: x = +5000 (Desert, 20 km from sea -> line-shag excluded, glyptodon + gaunt conflict!)
  const desert = sampleWildlifeAt(raster, seaDist, preview, 5000, 0, all, colours);
  assert.equal(desert.biomeName, 'Desert');
  assert.equal(desert.conflict, true);
  assert.deepEqual(desert.neutral.map(n => n.id), ['glyptodon']);
  assert.deepEqual(desert.hostile.map(h => h.id), ['gaunt']);
  assert.deepEqual(desert.birds, []);
});
