import { hexRgb, type ContinentRaster } from '../atlas/layers';

export type WildlifeGroup = 'neutral' | 'hostile' | 'birds';
export type WildlifeMapMode = 'ranges' | 'chart' | 'density' | 'richness';

export interface WildlifeKindEntry {
  id: string;
  name: string;
  group: 'neutral' | 'hostile';
  pressed: string;
  riverBound: boolean;
  colour: string;
  habitat: Record<string, number>;
  social: { shape: string; min: number; max: number };
  population: { herdsPerKm2: number; rangeMetres: number; recoveryDays: number };
  schedule: string;
  seededHerds: number;
  seededAnimals: number;
  countryKm2: number;
  weightedKm2: number;
  byBiome: Record<string, number>;
}

export interface BirdKindEntry {
  id: string;
  name: string;
  group: 'birds';
  kind: 'sky' | 'ground';
  habitat: Record<string, number>;
  seasons: string[];
  hours: [number, number];
  seaWithinMetres: number | null;
  flockMin: number;
  flockMax: number;
  countryKm2: number;
}

export interface UndergroundKindEntry {
  id: string;
  name: string;
  category: 'cave-hostile' | 'cave-ambient' | 'fog' | 'ruin' | 'other';
  lives: string;
  groupMin: number;
  groupMax: number;
  colour: string;
}

export interface BiomeWildlifeRow {
  index: number;
  name: string;
  colour: string;
  areaKm2: number;
  landShare: number;
  status: 'sea' | 'neutral' | 'hostile' | 'overlap' | 'empty';
  neutralKinds: string[];
  hostileKinds: string[];
  birdKinds: string[];
  neutralDensity: number;
  hostileDensity: number;
  seededNeutralHerds: number;
  seededHostileHerds: number;
}

export interface SeededHerd {
  key: string;
  kindId: string;
  group?: 'neutral' | 'hostile';
  x: number;
  z: number;
  founding: number;
  rangeMetres: number;
  biome: string;
}

export interface WildlifePreview {
  world: {
    seed: number;
    size: number;
    radius: number;
    generatorVersion: number;
    pixels: number;
    metresPerPixel: number;
  };
  placement: {
    regionMetres: number;
    biomeSamplesPerSide: number;
    sanctuaryMetres: number;
    riverRegions: number;
  };
  summary: {
    landKm2: number;
    neutralOnlyKm2: number;
    hostileOnlyKm2: number;
    overlapKm2: number;
    emptyKm2: number;
    totalNeutralHerds: number;
    totalNeutralAnimals: number;
    totalHostileHerds: number;
    totalHostileAnimals: number;
  };
  kinds: WildlifeKindEntry[];
  birds: BirdKindEntry[];
  underground: UndergroundKindEntry[];
  biomes: BiomeWildlifeRow[];
  hostileHomes: SeededHerd[];
}

export interface WildlifeSample {
  biomeIndex: number;
  biomeName: string;
  elevation: number;
  rock: number;
  water: number;
  seaDistanceKm: number;
  neutral: Array<{ id: string; name: string; weight: number; herdsPerKm2: number; rangeMetres: number; riverBound: boolean; colour: string }>;
  hostile: Array<{ id: string; name: string; weight: number; herdsPerKm2: number; rangeMetres: number; colour: string }>;
  birds: Array<{ id: string; name: string; kind: 'sky' | 'ground'; weight: number; colour: string }>;
  conflict: boolean;
}

/** High-contrast map palette for species toggles so overlapping ranges read clearly on dark hillshade. */
const NEUTRAL_PALETTE = [
  '#7ad67e',
  '#b5e066',
  '#56c9a8',
  '#f0cf65',
  '#52b8e0',
  '#a4d9a6',
  '#e0a960',
  '#7ee6cc',
  '#c8d95b',
  '#68a8f0',
  '#d4b672',
  '#8be09e',
  '#94c2e6',
];
const HOSTILE_PALETTE = ['#ff595e', '#ff924c', '#ff4da6', '#ffbe3d'];
const BIRD_PALETTE = ['#66d9ff', '#b594ff', '#ffd166', '#80f5d4'];

/** Stable map colour per kind id: distinct within each group so at-a-glance ranges never collapse into brown mud. */
export function buildKindColours(preview: WildlifePreview): Record<string, string> {
  const map: Record<string, string> = {};
  let ni = 0;
  let hi = 0;
  for (const kind of preview.kinds) {
    if (kind.group === 'hostile') map[kind.id] = HOSTILE_PALETTE[hi++ % HOSTILE_PALETTE.length];
    else map[kind.id] = NEUTRAL_PALETTE[ni++ % NEUTRAL_PALETTE.length];
  }
  preview.birds.forEach((bird, i) => {
    map[bird.id] = BIRD_PALETTE[i % BIRD_PALETTE.length];
  });
  return map;
}

const LIGHT = normalise([-1, 1.4, -1]);
const RELIEF_EXAGGERATION = 6;
const SHADE_FLOOR = 0.45;
const SHADE_RANGE = 0.72;

function normalise(v: number[]): number[] {
  const len = Math.hypot(...v);
  return v.map(x => x / len);
}

/** Precomputes north-west hillshade (0.45..1.17) once per continent load so toggle repaints stay under 25 ms. */
export function computeReliefShade(elevation: Float32Array, pixels: number, metresPerPixel: number): Float32Array {
  const shade = new Float32Array(pixels * pixels);
  const at = (x: number, y: number) => elevation[Math.min(pixels - 1, Math.max(0, y)) * pixels + Math.min(pixels - 1, Math.max(0, x))];
  const denom = 2 * metresPerPixel;
  for (let y = 0; y < pixels; y++) {
    for (let x = 0; x < pixels; x++) {
      const dx = ((at(x + 1, y) - at(x - 1, y)) * RELIEF_EXAGGERATION) / denom;
      const dz = ((at(x, y + 1) - at(x, y - 1)) * RELIEF_EXAGGERATION) / denom;
      const invLen = 1 / Math.hypot(-dx, 1, -dz);
      const lit = (-dx * LIGHT[0] + LIGHT[1] - dz * LIGHT[2]) * invLen;
      shade[y * pixels + x] = SHADE_FLOOR + SHADE_RANGE * Math.max(0, lit);
    }
  }
  return shade;
}

/** Multi-source 4-connected BFS distance from sea pixels (water === 1), in metres. */
export function computeSeaDistance(water: Uint8Array, pixels: number, metresPerPixel: number): Float32Array {
  const total = pixels * pixels;
  const steps = new Int32Array(total);
  steps.fill(-1);
  const queue = new Int32Array(total);
  let head = 0;
  let tail = 0;
  for (let i = 0; i < total; i++) {
    if (water[i] === 1) {
      steps[i] = 0;
      queue[tail++] = i;
    }
  }
  while (head < tail) {
    const cur = queue[head++];
    const cx = cur % pixels;
    const cy = (cur - cx) / pixels;
    const next = steps[cur] + 1;
    if (cx > 0 && steps[cur - 1] < 0) {
      steps[cur - 1] = next;
      queue[tail++] = cur - 1;
    }
    if (cx + 1 < pixels && steps[cur + 1] < 0) {
      steps[cur + 1] = next;
      queue[tail++] = cur + 1;
    }
    if (cy > 0 && steps[cur - pixels] < 0) {
      steps[cur - pixels] = next;
      queue[tail++] = cur - pixels;
    }
    if (cy + 1 < pixels && steps[cur + pixels] < 0) {
      steps[cur + pixels] = next;
      queue[tail++] = cur + pixels;
    }
  }
  const metres = new Float32Array(total);
  for (let i = 0; i < total; i++) metres[i] = steps[i] < 0 ? Infinity : steps[i] * metresPerPixel;
  return metres;
}

function mixRgb(a: [number, number, number], b: [number, number, number], t: number): [number, number, number] {
  const u = Math.max(0, Math.min(1, t));
  return [a[0] + (b[0] - a[0]) * u, a[1] + (b[1] - a[1]) * u, a[2] + (b[2] - a[2]) * u];
}

function makeRamp(stops: string[]): (t: number) => [number, number, number] {
  const colours = stops.map(hexRgb);
  return t => {
    const x = Math.max(0, Math.min(0.9999, t)) * (colours.length - 1);
    const i = Math.floor(x);
    return mixRgb(colours[i], colours[i + 1], x - i);
  };
}

const DENSITY_RAMP = makeRamp(['#253028', '#3c7a57', '#94c958', '#f2cf5b', '#ff7b47']);
const RICHNESS_RAMP = makeRamp(['#282f2b', '#3b8ea5', '#5ec47c', '#e6c85c', '#ff785a']);

const SEA_RGB: [number, number, number] = [24, 41, 50];
const FRESH_WATER_RGB: [number, number, number] = [44, 86, 104];
const EMPTY_LAND_RGB: [number, number, number] = [50, 56, 52];
const CHART_NEUTRAL_RGB: [number, number, number] = [88, 194, 114];
const CHART_HOSTILE_RGB: [number, number, number] = [238, 88, 78];
const CHART_OVERLAP_RGB: [number, number, number] = [224, 92, 232];
const CHART_BIRDS_RGB: [number, number, number] = [94, 200, 240];

export interface PaintOptions {
  mode: WildlifeMapMode;
  enabledIds: ReadonlySet<string>;
  colours: Record<string, string>;
  highlightBiome?: number | null;
}

/**
 * Paints the 1024x1024 RGBA wildlife layer over the golden seed's hillshade.
 * Pure pixel buffer so unit tests can verify every mode without a browser canvas.
 */
export function paintWildlifePixels(
  raster: Pick<ContinentRaster, 'pixels' | 'biome' | 'water'>,
  seaDist: Float32Array,
  shade: Float32Array,
  preview: WildlifePreview,
  options: PaintOptions,
): Uint8ClampedArray {
  const { pixels, biome, water } = raster;
  const total = pixels * pixels;
  const out = new Uint8ClampedArray(total * 4);
  const { mode, enabledIds, colours, highlightBiome } = options;

  const biomeNames = preview.biomes.map(b => b.name);
  const biomeCount = Math.max(12, biomeNames.length);

  // Split enabled entries into biome-only (precomputed per biome) and coastal (sea-distance-gated).
  const activeKinds = preview.kinds.filter(k => enabledIds.has(k.id));
  const activeBirds = preview.birds.filter(b => enabledIds.has(b.id));
  const inlandBirds = activeBirds.filter(b => b.seaWithinMetres === null);
  const coastalBirds = activeBirds
    .filter((b): b is BirdKindEntry & { seaWithinMetres: number } => b.seaWithinMetres !== null)
    .map(b => ({
      bird: b,
      rgb: hexRgb(colours[b.id] ?? '#66d9ff'),
      weights: biomeNames.map(name => b.habitat[name] ?? 0),
    }));

  // Per-biome precomputation for all non-coastal species.
  const baseR = new Float32Array(biomeCount);
  const baseG = new Float32Array(biomeCount);
  const baseB = new Float32Array(biomeCount);
  const baseW = new Float32Array(biomeCount);
  const baseMaxW = new Float32Array(biomeCount);
  const baseDensity = new Float32Array(biomeCount);
  const baseCount = new Int32Array(biomeCount);
  const baseHasNeutral = new Uint8Array(biomeCount);
  const baseHasHostile = new Uint8Array(biomeCount);
  const baseHasBird = new Uint8Array(biomeCount);

  for (let bi = 0; bi < biomeNames.length; bi++) {
    const bName = biomeNames[bi];
    if (bName === 'Sea') continue;
    for (const k of activeKinds) {
      const w = k.habitat[bName] ?? 0;
      if (w <= 0) continue;
      const rgb = hexRgb(colours[k.id] ?? '#7ad67e');
      baseR[bi] += rgb[0] * w;
      baseG[bi] += rgb[1] * w;
      baseB[bi] += rgb[2] * w;
      baseW[bi] += w;
      if (w > baseMaxW[bi]) baseMaxW[bi] = w;
      baseDensity[bi] += k.population.herdsPerKm2 * w;
      baseCount[bi]++;
      if (k.group === 'hostile') baseHasHostile[bi] = 1;
      else baseHasNeutral[bi] = 1;
    }
    for (const b of inlandBirds) {
      const w = b.habitat[bName] ?? 0;
      if (w <= 0) continue;
      const rgb = hexRgb(colours[b.id] ?? '#66d9ff');
      baseR[bi] += rgb[0] * w;
      baseG[bi] += rgb[1] * w;
      baseB[bi] += rgb[2] * w;
      baseW[bi] += w;
      if (w > baseMaxW[bi]) baseMaxW[bi] = w;
      baseCount[bi]++;
      baseHasBird[bi] = 1;
    }
  }

  let maxDensity = 0;
  for (let bi = 0; bi < biomeNames.length; bi++) {
    if (baseDensity[bi] > maxDensity) maxDensity = baseDensity[bi];
  }
  const logMax = Math.log1p(Math.max(0.02, maxDensity) * 40);

  for (let i = 0; i < total; i++) {
    const wFlag = water[i];
    const bi = biome[i];
    const o = i * 4;
    if (wFlag === 1 || bi === 0) {
      out[o] = SEA_RGB[0];
      out[o + 1] = SEA_RGB[1];
      out[o + 2] = SEA_RGB[2];
      out[o + 3] = 255;
      continue;
    }
    if (wFlag === 2 || wFlag === 3) {
      out[o] = FRESH_WATER_RGB[0];
      out[o + 1] = FRESH_WATER_RGB[1];
      out[o + 2] = FRESH_WATER_RGB[2];
      out[o + 3] = 255;
      continue;
    }

    let rSum = baseR[bi];
    let gSum = baseG[bi];
    let bSum = baseB[bi];
    let wSum = baseW[bi];
    let maxW = baseMaxW[bi];
    let count = baseCount[bi];
    let hasBird = baseHasBird[bi] === 1;
    const hasNeutral = baseHasNeutral[bi] === 1;
    const hasHostile = baseHasHostile[bi] === 1;

    if (coastalBirds.length > 0) {
      const dist = seaDist[i];
      for (let c = 0; c < coastalBirds.length; c++) {
        const entry = coastalBirds[c];
        if (dist > entry.bird.seaWithinMetres) continue;
        const w = entry.weights[bi] ?? 0;
        if (w <= 0) continue;
        // Fade gently with distance from sea, matching BirdSea thinning.
        const coastalFactor = Math.max(0.25, 1 - dist / (entry.bird.seaWithinMetres * 1.25));
        const effW = Math.min(1, w) * coastalFactor;
        rSum += entry.rgb[0] * effW;
        gSum += entry.rgb[1] * effW;
        bSum += entry.rgb[2] * effW;
        wSum += effW;
        if (effW > maxW) maxW = effW;
        count++;
        hasBird = true;
      }
    }

    let rgb: [number, number, number];
    if (mode === 'chart') {
      if (hasNeutral && hasHostile) rgb = CHART_OVERLAP_RGB;
      else if (hasHostile) rgb = CHART_HOSTILE_RGB;
      else if (hasNeutral) rgb = CHART_NEUTRAL_RGB;
      else if (hasBird) rgb = CHART_BIRDS_RGB;
      else rgb = EMPTY_LAND_RGB;
    } else if (mode === 'density') {
      const d = baseDensity[bi];
      rgb = d > 0 ? DENSITY_RAMP(Math.log1p(d * 40) / logMax) : EMPTY_LAND_RGB;
    } else if (mode === 'richness') {
      rgb = count > 0 ? RICHNESS_RAMP(Math.min(1, count / 7)) : EMPTY_LAND_RGB;
    } else {
      // 'ranges' mode: tinted by the weighted blend of active species, faded smoothly into neutral hillshade.
      if (wSum > 0) {
        const blended: [number, number, number] = [rSum / wSum, gSum / wSum, bSum / wSum];
        const strength = 0.42 + 0.52 * Math.min(1, maxW);
        rgb = mixRgb(EMPTY_LAND_RGB, blended, strength);
      } else {
        rgb = EMPTY_LAND_RGB;
      }
    }

    let light = shade[i];
    if (highlightBiome !== null && highlightBiome !== undefined && bi !== highlightBiome) {
      light *= 0.36;
    }

    out[o] = Math.min(255, Math.round(rgb[0] * light));
    out[o + 1] = Math.min(255, Math.round(rgb[1] * light));
    out[o + 2] = Math.min(255, Math.round(rgb[2] * light));
    out[o + 3] = 255;
  }

  return out;
}

/** Paints the wildlife layer onto a new HTMLCanvasElement for viewer-atlas. */
export function paintWildlifeCanvas(
  raster: ContinentRaster,
  seaDist: Float32Array,
  shade: Float32Array,
  preview: WildlifePreview,
  options: PaintOptions,
): HTMLCanvasElement {
  const canvas = document.createElement('canvas');
  canvas.width = raster.pixels;
  canvas.height = raster.pixels;
  const ctx = canvas.getContext('2d')!;
  const rgba = paintWildlifePixels(raster, seaDist, shade, preview, options);
  const image = ctx.createImageData(raster.pixels, raster.pixels);
  image.data.set(rgba);
  ctx.putImageData(image, 0, 0);
  return canvas;
}

/** Samples exact biome, terrain, and active species spawning at a world point (x, z). */
export function sampleWildlifeAt(
  raster: Pick<ContinentRaster, 'pixels' | 'radius' | 'metresPerPixel' | 'biome' | 'water' | 'elevation' | 'rock'>,
  seaDist: Float32Array,
  preview: WildlifePreview,
  x: number,
  z: number,
  enabledIds: ReadonlySet<string>,
  colours: Record<string, string>,
): WildlifeSample | null {
  const px = Math.floor((x + raster.radius) / raster.metresPerPixel);
  const py = Math.floor((z + raster.radius) / raster.metresPerPixel);
  if (px < 0 || py < 0 || px >= raster.pixels || py >= raster.pixels) return null;
  const i = py * raster.pixels + px;
  const biomeIndex = raster.biome[i];
  const biomeName = preview.biomes[biomeIndex]?.name ?? `Biome ${biomeIndex}`;
  const waterFlag = raster.water[i];
  const distM = seaDist[i];

  const neutral: WildlifeSample['neutral'] = [];
  const hostile: WildlifeSample['hostile'] = [];
  const birds: WildlifeSample['birds'] = [];

  if (waterFlag !== 1 && biomeIndex !== 0) {
    for (const k of preview.kinds) {
      if (!enabledIds.has(k.id)) continue;
      const w = k.habitat[biomeName] ?? 0;
      if (w <= 0) continue;
      const entry = {
        id: k.id,
        name: k.name,
        weight: w,
        herdsPerKm2: Number((k.population.herdsPerKm2 * w).toFixed(4)),
        rangeMetres: k.population.rangeMetres,
        colour: colours[k.id] ?? '#7ad67e',
      };
      if (k.group === 'hostile') hostile.push(entry);
      else neutral.push({ ...entry, riverBound: k.riverBound });
    }
    for (const b of preview.birds) {
      if (!enabledIds.has(b.id)) continue;
      const w = b.habitat[biomeName] ?? 0;
      if (w <= 0) continue;
      if (b.seaWithinMetres !== null && distM > b.seaWithinMetres) continue;
      birds.push({ id: b.id, name: b.name, kind: b.kind, weight: w, colour: colours[b.id] ?? '#66d9ff' });
    }
  }

  neutral.sort((a, b) => b.herdsPerKm2 - a.herdsPerKm2);
  hostile.sort((a, b) => b.herdsPerKm2 - a.herdsPerKm2);

  return {
    biomeIndex,
    biomeName,
    elevation: raster.elevation[i],
    rock: raster.rock[i],
    water: waterFlag,
    seaDistanceKm: Number.isFinite(distM) ? distM / 1000 : Infinity,
    neutral,
    hostile,
    birds,
    conflict: neutral.length > 0 && hostile.length > 0,
  };
}
