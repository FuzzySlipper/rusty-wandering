export type MusicPlayMode = 'playlist' | 'loop';
export type MusicPickStrategy = 'shuffle' | 'site-seeded';
export type MusicMood = 'sunny' | 'rain' | 'snow' | 'night';
export type MusicBucketGroup =
  | 'overworld'
  | 'event'
  | 'place'
  | 'building'
  | 'settlement'
  | 'underground'
  | 'poi'
  | 'weather'
  | 'custom';

export interface MusicDefaults {
  mode: MusicPlayMode;
  gapSecondsMin: number;
  gapSecondsMax: number;
  pick: MusicPickStrategy;
  fadeSeconds: number;
  environmentalDwellSeconds: number;
  discreteDwellSeconds: number;
  duckGain: number;
  musicVolume: number;
}

export interface MusicThresholds {
  rainPrecipitation: number;
  snowPrecipitation: number;
  specialWeatherStrength: number;
  poiRadiusMetres: number;
}

export interface MusicTrack {
  title: string;
  file: string;
  durationSeconds: number;
  gainDb: number;
  loopable: boolean;
  sourceFile?: string | null;
}

export interface MusicBucket {
  label: string;
  group: MusicBucketGroup;
  fallback: string | null;
  fallThrough?: boolean;
  mode?: MusicPlayMode | null;
  gapSecondsMin?: number | null;
  gapSecondsMax?: number | null;
  pick?: MusicPickStrategy | null;
  tracks: string[];
}

export interface MusicCatalog {
  version: number;
  defaults: MusicDefaults;
  thresholds: MusicThresholds;
  regions: Record<string, string>;
  tracks: Record<string, MusicTrack>;
  buckets: Record<string, MusicBucket>;
}

export interface MusicPlaceInput {
  onTitle?: boolean;
  eventId?: string;
  namedPlaceId?: string;
  buildingService?: string;
  undergroundKind?: string;
  poiKindId?: string;
  settlementKindId?: string;
  specialWeatherId?: string;
  biome?: string;
  inCanyon?: boolean;
  isNight?: boolean;
  fall?: 'None' | 'Rain' | 'Snow' | 'Dust' | 'Glitter';
  precipitation?: number;
}

export interface MusicResolution {
  desiredBucketId: string;
  effectiveBucketId: string | null;
  isDiscreteChange: boolean;
  candidatesTried: string[];
}

export const OVERWORLD_FAMILIES = [
  'default',
  'temperate',
  'boreal',
  'alpine',
  'arid',
  'rainforest',
  'coast',
  'canyon',
] as const;

export const OVERWORLD_MOODS: readonly MusicMood[] = ['sunny', 'rain', 'snow', 'night'];

export const BIOME_OPTIONS = [
  'TemperateForest',
  'Grassland',
  'BorealForest',
  'Tundra',
  'ColdSteppe',
  'Alpine',
  'IceField',
  'Desert',
  'Shrubland',
  'Rainforest',
  'Sea',
] as const;

export function resolveMood(catalog: MusicCatalog, place: MusicPlaceInput): MusicMood {
  if (place.isNight) return 'night';
  const precip = place.precipitation ?? 0;
  if (place.fall === 'Snow' && precip >= catalog.thresholds.snowPrecipitation) return 'snow';
  if (place.fall === 'Rain' && precip >= catalog.thresholds.rainPrecipitation) return 'rain';
  return 'sunny';
}

function isDiscreteTier(place: MusicPlaceInput): boolean {
  return Boolean(
    place.onTitle ||
      place.eventId ||
      place.namedPlaceId ||
      place.buildingService ||
      place.undergroundKind ||
      place.settlementKindId ||
      place.poiKindId,
  );
}

/**
 * Mirrors C# <c>MusicResolver.Resolve</c> for live simulation in Asset Studio's Music tab.
 */
export function resolveMusicPlace(
  catalog: MusicCatalog,
  place: MusicPlaceInput,
  hasPlayableTrack?: (bucketId: string) => boolean,
): MusicResolution {
  const hasTrack =
    hasPlayableTrack ??
    ((bucketId: string) => {
      const b = catalog.buckets[bucketId];
      return Boolean(b && b.tracks.length > 0);
    });

  const candidates: string[] = [];
  const addWithOptionalNight = (baseId: string) => {
    if (place.isNight) {
      const nightId = `${baseId}/night`;
      if (catalog.buckets[nightId]) candidates.push(nightId);
    }
    if (catalog.buckets[baseId]) candidates.push(baseId);
  };

  if (place.onTitle) {
    candidates.push('event:title');
  } else {
    if (place.eventId) addWithOptionalNight(`event:${place.eventId}`);
    if (place.namedPlaceId) addWithOptionalNight(`place:${place.namedPlaceId}`);
    if (place.buildingService) {
      addWithOptionalNight(`building:${place.buildingService}`);
      if (catalog.buckets['building:default']) candidates.push('building:default');
    }

    if (place.undergroundKind) {
      addWithOptionalNight(`underground:${place.undergroundKind}`);
      if (catalog.buckets['underground:default']) candidates.push('underground:default');
    } else {
      if (place.settlementKindId) {
        addWithOptionalNight(`settlement:${place.settlementKindId}`);
        if (catalog.buckets['settlement:default']) candidates.push('settlement:default');
      } else if (place.poiKindId) {
        addWithOptionalNight(`poi:${place.poiKindId}`);
      }

      if (!place.isNight && place.specialWeatherId && catalog.buckets[`weather:${place.specialWeatherId}`]) {
        candidates.push(`weather:${place.specialWeatherId}`);
      }

      const mood = resolveMood(catalog, place);
      const biome = place.biome || 'Grassland';
      const family = place.inCanyon ? 'canyon' : (catalog.regions[biome] ?? 'default');
      const primary = `region:${family}/${mood}`;
      if (catalog.buckets[primary]) candidates.push(primary);
      if (mood !== 'sunny') {
        const regionalSunny = `region:${family}/sunny`;
        if (catalog.buckets[regionalSunny]) candidates.push(regionalSunny);
      }
      const defaultMood = `region:default/${mood}`;
      if (catalog.buckets[defaultMood] && !candidates.includes(defaultMood)) candidates.push(defaultMood);
      if (!candidates.includes('region:default/sunny')) candidates.push('region:default/sunny');
    }
  }

  const desiredBucketId = candidates[0] ?? 'region:default/sunny';
  const isDiscreteChange = isDiscreteTier(place);
  const candidatesTried: string[] = [];
  const seen = new Set<string>();

  for (const candidate of candidates) {
    let cursor: string | null = candidate;
    let blocked = false;
    while (cursor) {
      const bucket: MusicBucket | undefined = catalog.buckets[cursor];
      if (!bucket) break;
      if (!seen.has(cursor)) {
        seen.add(cursor);
        candidatesTried.push(cursor);
      }
      if (hasTrack(cursor)) {
        return { desiredBucketId, effectiveBucketId: cursor, isDiscreteChange, candidatesTried };
      }
      if (!bucket.fallThrough && !bucket.fallback) {
        blocked = true;
        break;
      }
      cursor = bucket.fallback;
    }
    if (blocked) {
      return { desiredBucketId, effectiveBucketId: null, isDiscreteChange, candidatesTried };
    }
  }

  return { desiredBucketId, effectiveBucketId: null, isDiscreteChange, candidatesTried };
}

export function resolveFallbackPreview(catalog: MusicCatalog, bucketId: string): { via: string | null; count: number } {
  const bucket = catalog.buckets[bucketId];
  if (!bucket) return { via: null, count: 0 };
  if (bucket.tracks.length > 0) return { via: bucketId, count: bucket.tracks.length };
  let cursor = bucket.fallback;
  const visited = new Set<string>([bucketId]);
  while (cursor && !visited.has(cursor)) {
    visited.add(cursor);
    const next = catalog.buckets[cursor];
    if (!next) break;
    if (next.tracks.length > 0) return { via: cursor, count: next.tracks.length };
    cursor = next.fallback;
  }
  return { via: null, count: 0 };
}

export function validateMusicCatalog(catalog: MusicCatalog): string[] {
  const errors: string[] = [];
  if (catalog.version !== 1) errors.push(`Unsupported version ${catalog.version}`);
  if (!catalog.buckets['region:default/sunny']) errors.push('Missing required bucket region:default/sunny');
  if (catalog.defaults.gapSecondsMin > catalog.defaults.gapSecondsMax) {
    errors.push('defaults.gapSecondsMin must not exceed defaults.gapSecondsMax');
  }
  for (const [id, bucket] of Object.entries(catalog.buckets)) {
    for (const trackId of bucket.tracks) {
      if (!catalog.tracks[trackId]) errors.push(`Bucket '${id}' references missing track '${trackId}'`);
    }
    const gMin = bucket.gapSecondsMin ?? catalog.defaults.gapSecondsMin;
    const gMax = bucket.gapSecondsMax ?? catalog.defaults.gapSecondsMax;
    if (gMin > gMax) errors.push(`Bucket '${id}' has gapSecondsMin > gapSecondsMax`);

    const visited = new Set<string>([id]);
    let cursor = bucket.fallback;
    while (cursor) {
      if (!catalog.buckets[cursor]) {
        errors.push(`Bucket '${id}' fallback '${cursor}' does not exist`);
        break;
      }
      if (visited.has(cursor)) {
        errors.push(`Fallback cycle detected at '${id}' -> '${cursor}'`);
        break;
      }
      visited.add(cursor);
      cursor = catalog.buckets[cursor].fallback;
    }
  }
  return errors;
}

export function assignTrackToBucket(catalog: MusicCatalog, trackId: string, bucketId: string): MusicCatalog {
  const bucket = catalog.buckets[bucketId];
  if (!bucket || !catalog.tracks[trackId]) return catalog;
  if (bucket.tracks.includes(trackId)) return catalog;
  return {
    ...catalog,
    buckets: {
      ...catalog.buckets,
      [bucketId]: { ...bucket, tracks: [...bucket.tracks, trackId] },
    },
  };
}

export function removeTrackFromBucket(catalog: MusicCatalog, trackId: string, bucketId: string): MusicCatalog {
  const bucket = catalog.buckets[bucketId];
  if (!bucket) return catalog;
  return {
    ...catalog,
    buckets: {
      ...catalog.buckets,
      [bucketId]: { ...bucket, tracks: bucket.tracks.filter(id => id !== trackId) },
    },
  };
}

export function moveTrackBetweenBuckets(
  catalog: MusicCatalog,
  trackId: string,
  fromBucketId: string | null,
  toBucketId: string,
): MusicCatalog {
  const withTarget = assignTrackToBucket(catalog, trackId, toBucketId);
  if (!fromBucketId || fromBucketId === toBucketId) return withTarget;
  return removeTrackFromBucket(withTarget, trackId, fromBucketId);
}

export function addOverrideBucket(catalog: MusicCatalog, id: string, bucket: MusicBucket): MusicCatalog {
  const cleanId = id.trim();
  if (!cleanId || catalog.buckets[cleanId]) return catalog;
  return {
    ...catalog,
    buckets: {
      ...catalog.buckets,
      [cleanId]: bucket,
    },
  };
}

export function computeCoverage(catalog: MusicCatalog): {
  populatedBuckets: number;
  totalBuckets: number;
  trackCount: number;
  unassignedTracks: string[];
} {
  const buckets = Object.values(catalog.buckets);
  const used = new Set<string>();
  let populatedBuckets = 0;
  for (const b of buckets) {
    if (b.tracks.length > 0) populatedBuckets++;
    for (const id of b.tracks) used.add(id);
  }
  const trackIds = Object.keys(catalog.tracks);
  return {
    populatedBuckets,
    totalBuckets: buckets.length,
    trackCount: trackIds.length,
    unassignedTracks: trackIds.filter(id => !used.has(id)),
  };
}

export function formatDuration(seconds: number): string {
  const total = Math.max(0, Math.round(seconds));
  const m = Math.floor(total / 60);
  const s = total % 60;
  return `${m}:${String(s).padStart(2, '0')}`;
}
