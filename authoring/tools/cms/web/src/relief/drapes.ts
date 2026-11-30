import { hexRgb } from '../atlas/layers';

/** The colours the relief view drapes over the ground (#11263): one RGBA texel per raster pixel, north-west first. */

export interface Drape {
  rgba: Uint8ClampedArray;
  pixels: number;
}

/** A change of this many metres or more takes the full colour; smaller ones fade toward grey (square-root scaled). */
export const CHANGE_FULL_METRES = 1500;
export const RAISED_COLOUR = '#eb6e3c';
export const LOWERED_COLOUR = '#4696f0';
/** The grey an unchanged pixel takes in a change drape. */
export const UNCHANGED = 70;
const FOOTPRINT_COLOUR: [number, number, number] = [255, 150, 40];
const MISSING: [number, number, number] = [40, 40, 40];
/** The export's water layer: 0 land, 1 sea, 2 lake, 3 river (manifest world.water). */
const WATER_LAKE = 2;
const WATER_RIVER = 3;

function fill(pixels: number, colour: (i: number) => [number, number, number]): Drape {
  const rgba = new Uint8ClampedArray(pixels * pixels * 4);
  for (let i = 0; i < pixels * pixels; i++) {
    const [r, g, b] = colour(i);
    rgba[i * 4] = r;
    rgba[i * 4 + 1] = g;
    rgba[i * 4 + 2] = b;
    rgba[i * 4 + 3] = 255;
  }
  return { rgba, pixels };
}

/** The pixel of a raster of `from` pixels a side that covers pixel i of one of `to` pixels a side. */
function resample(i: number, to: number, from: number): number {
  if (to === from) return i;
  const row = Math.floor(((Math.floor(i / to) + 0.5) * from) / to);
  const column = Math.floor((((i % to) + 0.5) * from) / to);
  return row * from + column;
}

export function biomeDrape(biome: Uint8Array, water: Uint8Array | null, colours: string[], waterColours: { lake: string; river: string }): Drape {
  const pixels = Math.round(Math.sqrt(biome.length));
  const palette = colours.map(hexRgb);
  const lake = hexRgb(waterColours.lake), river = hexRgb(waterColours.river);
  const waterPixels = water ? Math.round(Math.sqrt(water.length)) : 0;
  return fill(pixels, i => {
    const w = water ? water[resample(i, pixels, waterPixels)] : 0;
    if (w === WATER_LAKE) return lake;
    if (w === WATER_RIVER) return river;
    return palette[biome[i]] ?? MISSING;
  });
}

export function rockDrape(rock: Uint8Array, colours: string[]): Drape {
  const pixels = Math.round(Math.sqrt(rock.length));
  const palette = colours.map(hexRgb);
  return fill(pixels, i => palette[rock[i]] ?? MISSING);
}

/** Where a rule acts: its weight in orange over the biomes in grey. */
export function footprintDrape(weight: Uint8Array, biome: Uint8Array, colours: string[]): Drape {
  const pixels = Math.round(Math.sqrt(weight.length));
  const biomePixels = Math.round(Math.sqrt(biome.length));
  const palette = colours.map(hexRgb);
  return fill(pixels, i => {
    const [r, g, b] = palette[biome[resample(i, pixels, biomePixels)]] ?? MISSING;
    const grey = (r + g + b) / 3, w = weight[i] / 255;
    return [grey + (FOOTPRINT_COLOUR[0] - grey) * w, grey + (FOOTPRINT_COLOUR[1] - grey) * w, grey + (FOOTPRINT_COLOUR[2] - grey) * w];
  });
}

/** How much higher `after` stands than `before`: raised warm, lowered blue, unchanged grey. */
export function changeDrape(after: Float32Array, before: Float32Array): Drape {
  const change = new Float32Array(after.length);
  for (let i = 0; i < after.length; i++) change[i] = after[i] - before[i];
  return changeDrapeOf(change);
}

/** A change in metres per pixel: raised warm, lowered blue, unchanged grey. */
export function changeDrapeOf(changes: Float32Array): Drape {
  const pixels = Math.round(Math.sqrt(changes.length));
  const raised = hexRgb(RAISED_COLOUR), lowered = hexRgb(LOWERED_COLOUR);
  return fill(pixels, i => {
    const change = changes[i];
    const t = Math.min(1, Math.sqrt(Math.abs(change) / CHANGE_FULL_METRES));
    const to = change > 0 ? raised : lowered;
    return [UNCHANGED + (to[0] - UNCHANGED) * t, UNCHANGED + (to[1] - UNCHANGED) * t, UNCHANGED + (to[2] - UNCHANGED) * t];
  });
}
