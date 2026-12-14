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
    const chainVisited = new Set<string>();
    while (cursor) {
      if (chainVisited.has(cursor)) break;
      chainVisited.add(cursor);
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

function checkNonNegativeFinite(value: unknown, label: string, errors: string[]): number | null {
  if (typeof value !== 'number' || !Number.isFinite(value) || value < 0) {
    errors.push(`${label} must be a non-negative finite number`);
    return null;
  }
  return value;
}

function checkRangeFinite(value: unknown, min: number, max: number, label: string, errors: string[]): void {
  if (typeof value !== 'number' || !Number.isFinite(value) || value < min || value > max) {
    errors.push(`${label} must be between ${min} and ${max}`);
  }
}

export function validateMusicCatalog(catalog: MusicCatalog): string[] {
  const errors: string[] = [];
  if (catalog.version !== 1) errors.push(`Unsupported version ${catalog.version}`);
  if (!catalog.buckets['region:default/sunny']) errors.push('Missing required bucket region:default/sunny');

  const d = catalog.defaults;
  if (d.mode !== 'playlist' && d.mode !== 'loop') errors.push(`defaults.mode '${d.mode}' is invalid`);
  if (d.pick !== 'shuffle' && d.pick !== 'site-seeded') errors.push(`defaults.pick '${d.pick}' is invalid`);
  const dGapMin = checkNonNegativeFinite(d.gapSecondsMin, 'defaults.gapSecondsMin', errors);
  const dGapMax = checkNonNegativeFinite(d.gapSecondsMax, 'defaults.gapSecondsMax', errors);
  if (dGapMin !== null && dGapMax !== null && dGapMin > dGapMax) {
    errors.push('defaults.gapSecondsMin must not exceed defaults.gapSecondsMax');
  }
  checkNonNegativeFinite(d.fadeSeconds, 'defaults.fadeSeconds', errors);
  checkNonNegativeFinite(d.environmentalDwellSeconds, 'defaults.environmentalDwellSeconds', errors);
  checkNonNegativeFinite(d.discreteDwellSeconds, 'defaults.discreteDwellSeconds', errors);
  checkRangeFinite(d.duckGain, 0, 1, 'defaults.duckGain', errors);
  checkRangeFinite(d.musicVolume, 0.001, 1, 'defaults.musicVolume', errors);

  const th = catalog.thresholds;
  checkRangeFinite(th.rainPrecipitation, 0, 1, 'thresholds.rainPrecipitation', errors);
  checkRangeFinite(th.snowPrecipitation, 0, 1, 'thresholds.snowPrecipitation', errors);
  checkRangeFinite(th.specialWeatherStrength, 0, 1, 'thresholds.specialWeatherStrength', errors);
  checkRangeFinite(th.poiRadiusMetres, 1, 2000, 'thresholds.poiRadiusMetres', errors);

  for (const [biome, family] of Object.entries(catalog.regions)) {
    if (!family || !family.trim()) errors.push(`regions.${biome} must not be empty`);
  }

  for (const [id, track] of Object.entries(catalog.tracks)) {
    if (!id.trim()) errors.push('Track ID must not be empty');
    if (!track.title || !track.title.trim()) errors.push(`tracks.${id}.title must not be empty`);
    if (!track.file || !track.file.trim() || track.file.includes('/') || track.file.includes('\\') || track.file.includes('..')) {
      errors.push(`tracks.${id}.file '${track.file}' must be a container filename without paths`);
    }
    if (typeof track.durationSeconds !== 'number' || !Number.isFinite(track.durationSeconds) || track.durationSeconds <= 0) {
      errors.push(`tracks.${id}.durationSeconds must be positive`);
    }
    if (track.gainDb !== undefined) {
      checkRangeFinite(track.gainDb, -60, 24, `tracks.${id}.gainDb`, errors);
    }
  }

  for (const [id, bucket] of Object.entries(catalog.buckets)) {
    if (!bucket.label || !bucket.label.trim()) errors.push(`buckets.${id}.label must not be empty`);
    if (bucket.mode !== undefined && bucket.mode !== null && bucket.mode !== 'playlist' && bucket.mode !== 'loop') {
      errors.push(`buckets.${id}.mode '${bucket.mode}' is invalid`);
    }
    if (bucket.pick !== undefined && bucket.pick !== null && bucket.pick !== 'shuffle' && bucket.pick !== 'site-seeded') {
      errors.push(`buckets.${id}.pick '${bucket.pick}' is invalid`);
    }
    for (const trackId of bucket.tracks) {
      if (!catalog.tracks[trackId]) errors.push(`Bucket '${id}' references missing track '${trackId}'`);
    }
    if (bucket.gapSecondsMin !== undefined && bucket.gapSecondsMin !== null) {
      checkNonNegativeFinite(bucket.gapSecondsMin, `buckets.${id}.gapSecondsMin`, errors);
    }
    if (bucket.gapSecondsMax !== undefined && bucket.gapSecondsMax !== null) {
      checkNonNegativeFinite(bucket.gapSecondsMax, `buckets.${id}.gapSecondsMax`, errors);
    }
    const gMin = bucket.gapSecondsMin ?? d.gapSecondsMin;
    const gMax = bucket.gapSecondsMax ?? d.gapSecondsMax;
    if (Number.isFinite(gMin) && Number.isFinite(gMax) && gMin > gMax) {
      errors.push(`Bucket '${id}' has gapSecondsMin > gapSecondsMax`);
    }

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

export const SUPPORTED_AUDIO_EXTENSIONS = ['.wav', '.flac', '.ogg', '.opus', '.mp3'] as const;

export function isSupportedAudioFile(fileName: string): boolean {
  const clean = fileName.trim().toLowerCase();
  const dot = clean.lastIndexOf('.');
  if (dot < 0) return false;
  const ext = clean.slice(dot);
  return (SUPPORTED_AUDIO_EXTENSIONS as readonly string[]).includes(ext);
}

export function sanitizeUploadFileName(rawName: string): string {
  const base = rawName.split(/[\\/]/).pop() ?? 'track.wav';
  const dot = base.lastIndexOf('.');
  const rawStem = dot > 0 ? base.slice(0, dot) : base;
  const rawExt = dot > 0 ? base.slice(dot).toLowerCase() : '.wav';
  const safeExt = (SUPPORTED_AUDIO_EXTENSIONS as readonly string[]).includes(rawExt) ? rawExt : '.wav';
  const safeStem = rawStem
    .toLowerCase()
    .replace(/[^a-z0-9._-]+/g, '-')
    .replace(/^[._-]+|[._-]+$/g, '') || 'track';
  return `${safeStem}${safeExt}`;
}

export function buildMasterUploadRelPath(
  targetBucketId: string | null,
  fileName: string,
  collisionIndex = 1,
): string {
  const cleanFile = sanitizeUploadFileName(fileName);
  const dot = cleanFile.lastIndexOf('.');
  const stem = dot > 0 ? cleanFile.slice(0, dot) : cleanFile;
  const ext = dot > 0 ? cleanFile.slice(dot) : '';
  const finalName = collisionIndex > 1 ? `${stem}-${collisionIndex}${ext}` : cleanFile;
  if (!targetBucketId) {
    return `music/masters/${finalName}`;
  }
  const segments = targetBucketId
    .split(/[:/]/)
    .map(seg => seg.trim().toLowerCase().replace(/[^a-z0-9_-]+/g, '-').replace(/^-+|-+$/g, ''))
    .filter(Boolean);
  if (segments.length === 0) {
    return `music/masters/${finalName}`;
  }
  return `music/masters/${segments.join('/')}/${finalName}`;
}

export function sourceFileFromUploadPath(relPath: string): string {
  return relPath.replace(/^\/+/, '').replace(/^music\/masters\//, '');
}

export function assignUploadedMastersToBucket(
  catalog: MusicCatalog,
  uploadedSourceFiles: readonly string[],
  targetBucketId: string,
): { catalog: MusicCatalog; assignedTrackIds: string[] } {
  if (!catalog.buckets[targetBucketId] || uploadedSourceFiles.length === 0) {
    return { catalog, assignedTrackIds: [] };
  }
  const want = new Set(uploadedSourceFiles);
  let next = catalog;
  const assignedTrackIds: string[] = [];
  for (const [trackId, track] of Object.entries(catalog.tracks)) {
    if (track.sourceFile && want.has(track.sourceFile)) {
      next = assignTrackToBucket(next, trackId, targetBucketId);
      assignedTrackIds.push(trackId);
    }
  }
  return { catalog: next, assignedTrackIds };
}

export function formatDuration(seconds: number): string {
  const total = Math.max(0, Math.round(seconds));
  const m = Math.floor(total / 60);
  const s = total % 60;
  return `${m}:${String(s).padStart(2, '0')}`;
}

const DEFAULT_MERGE_FIELDS: ReadonlyArray<keyof MusicDefaults> = [
  'mode',
  'gapSecondsMin',
  'gapSecondsMax',
  'pick',
  'fadeSeconds',
  'environmentalDwellSeconds',
  'discreteDwellSeconds',
  'duckGain',
  'musicVolume',
];

const THRESHOLD_MERGE_FIELDS: ReadonlyArray<keyof MusicThresholds> = [
  'rainPrecipitation',
  'snowPrecipitation',
  'specialWeatherStrength',
  'poiRadiusMetres',
];

const TRACK_MERGE_FIELDS: ReadonlyArray<keyof MusicTrack> = [
  'title',
  'file',
  'durationSeconds',
  'gainDb',
  'loopable',
  'sourceFile',
];

const BUCKET_SCALAR_FIELDS: ReadonlyArray<keyof Omit<MusicBucket, 'tracks'>> = [
  'label',
  'group',
  'fallback',
  'fallThrough',
  'mode',
  'gapSecondsMin',
  'gapSecondsMax',
  'pick',
];

function jsonEqual(a: unknown, b: unknown): boolean {
  return JSON.stringify(a) === JSON.stringify(b);
}

function mergeObjectFields<T extends object>(
  draftObj: T,
  baseObj: T,
  diskObj: T,
  fields: ReadonlyArray<keyof T>,
  section: string,
  conflicts: string[],
): T {
  const out = structuredClone(diskObj);
  for (const field of fields) {
    const dVal = draftObj[field];
    const bVal = baseObj[field];
    const kVal = diskObj[field];
    if (jsonEqual(dVal, bVal)) continue;
    if (!jsonEqual(kVal, bVal) && !jsonEqual(kVal, dVal)) {
      conflicts.push(`${section}.${String(field)}`);
    }
    (out as Record<string, unknown>)[String(field)] = structuredClone(dVal);
  }
  return out;
}

/**
 * Field-level 3-way merge of unsaved browser edits (`draft` relative to `baseSaved`)
 * with on-disk catalog state (`diskCatalog`), reporting true field conflicts when both changed
 * the same property to different values.
 */
export function mergeCatalogDraft(
  draft: MusicCatalog,
  baseSaved: MusicCatalog,
  diskCatalog: MusicCatalog,
): { catalog: MusicCatalog; conflicts: string[]; diskChanged: boolean } {
  const diskChanged = !jsonEqual(baseSaved, diskCatalog);
  if (!diskChanged) {
    return { catalog: structuredClone(draft), conflicts: [], diskChanged: false };
  }

  const conflicts: string[] = [];
  const defaults = mergeObjectFields(draft.defaults, baseSaved.defaults, diskCatalog.defaults, DEFAULT_MERGE_FIELDS, 'defaults', conflicts);
  const thresholds = mergeObjectFields(
    draft.thresholds,
    baseSaved.thresholds,
    diskCatalog.thresholds,
    THRESHOLD_MERGE_FIELDS,
    'thresholds',
    conflicts,
  );

  const regions: Record<string, string> = structuredClone(diskCatalog.regions);
  const regionKeys = new Set([...Object.keys(draft.regions), ...Object.keys(baseSaved.regions), ...Object.keys(diskCatalog.regions)]);
  for (const key of regionKeys) {
    const dVal = draft.regions[key];
    const bVal = baseSaved.regions[key];
    const kVal = diskCatalog.regions[key];
    if (dVal === bVal) continue;
    if (kVal !== bVal && kVal !== dVal) {
      conflicts.push(`regions.${key}`);
    }
    if (dVal === undefined) delete regions[key];
    else regions[key] = dVal;
  }

  const mergedTracks: Record<string, MusicTrack> = structuredClone(diskCatalog.tracks);
  for (const id of Object.keys(baseSaved.tracks)) {
    if (!(id in draft.tracks) && id in mergedTracks) {
      if (jsonEqual(mergedTracks[id], baseSaved.tracks[id])) {
        delete mergedTracks[id];
      } else {
        conflicts.push(`tracks.${id}`);
      }
    }
  }
  for (const [id, draftTrack] of Object.entries(draft.tracks)) {
    const baseTrack = baseSaved.tracks[id];
    const diskTrack = diskCatalog.tracks[id];
    if (!baseTrack) {
      if (diskTrack && !jsonEqual(diskTrack, draftTrack)) {
        conflicts.push(`tracks.${id}`);
      }
      mergedTracks[id] = structuredClone(draftTrack);
      continue;
    }
    if (!jsonEqual(draftTrack, baseTrack)) {
      if (!diskTrack) {
        conflicts.push(`tracks.${id}`);
        mergedTracks[id] = structuredClone(draftTrack);
      } else {
        mergedTracks[id] = mergeObjectFields(draftTrack, baseTrack, diskTrack, TRACK_MERGE_FIELDS, `tracks.${id}`, conflicts);
      }
    }
  }

  const mergedBuckets: Record<string, MusicBucket> = structuredClone(diskCatalog.buckets);
  for (const id of Object.keys(baseSaved.buckets)) {
    if (!(id in draft.buckets) && id in mergedBuckets) {
      if (jsonEqual(mergedBuckets[id], baseSaved.buckets[id])) {
        delete mergedBuckets[id];
      } else {
        conflicts.push(`buckets.${id}`);
      }
    }
  }
  for (const [id, draftBucket] of Object.entries(draft.buckets)) {
    const baseBucket = baseSaved.buckets[id];
    const diskBucket = diskCatalog.buckets[id];
    if (!baseBucket) {
      if (diskBucket && !jsonEqual(diskBucket, draftBucket)) {
        conflicts.push(`buckets.${id}`);
      }
      mergedBuckets[id] = structuredClone(draftBucket);
      continue;
    }
    if (!jsonEqual(draftBucket, baseBucket)) {
      if (!diskBucket) {
        conflicts.push(`buckets.${id}`);
        mergedBuckets[id] = structuredClone(draftBucket);
        continue;
      }
      const scalarMerged = mergeObjectFields(
        draftBucket,
        baseBucket,
        diskBucket,
        BUCKET_SCALAR_FIELDS,
        `buckets.${id}`,
        conflicts,
      );
      let mergedTracksList: string[];
      if (jsonEqual(diskBucket.tracks, baseBucket.tracks)) {
        mergedTracksList = [...draftBucket.tracks];
      } else if (jsonEqual(draftBucket.tracks, baseBucket.tracks)) {
        mergedTracksList = [...diskBucket.tracks];
      } else {
        const removedOnDisk = new Set(baseBucket.tracks.filter(t => !diskBucket.tracks.includes(t)));
        mergedTracksList = draftBucket.tracks.filter(t => !removedOnDisk.has(t));
        for (const t of diskBucket.tracks) {
          if (!baseBucket.tracks.includes(t) && !mergedTracksList.includes(t)) {
            mergedTracksList.push(t);
          }
        }
      }
      mergedBuckets[id] = {
        ...scalarMerged,
        tracks: mergedTracksList,
      };
    }
  }

  return {
    catalog: {
      version: diskCatalog.version,
      defaults,
      thresholds,
      regions,
      tracks: mergedTracks,
      buckets: mergedBuckets,
    },
    conflicts,
    diskChanged: true,
  };
}

/**
 * Three-way merges refreshed disk catalog state (`diskCatalog`, e.g. after Scan Masters)
 * with unsaved browser draft edits (`draft` relative to `baseSaved`) so pending bucket
 * assignments, pacing settings, and track trims survive alongside newly scanned tracks.
 */
export function mergeScannedCatalog(
  draft: MusicCatalog,
  baseSaved: MusicCatalog,
  diskCatalog: MusicCatalog,
): MusicCatalog {
  return mergeCatalogDraft(draft, baseSaved, diskCatalog).catalog;
}

/**
 * Prepares an atomic catalog save against `latestDisk`. Even when field conflicts pause the
 * first attempt, `draftCatalog` merges all non-conflicting external disk changes with the author's
 * edits so confirming Save Catalog a second time never drops unrelated tracks or settings.
 */
export function prepareCatalogSave(
  draft: MusicCatalog,
  baseSaved: MusicCatalog,
  latestDisk: MusicCatalog,
): {
  status: 'ready' | 'conflict';
  draftCatalog: MusicCatalog;
  savedCatalog: MusicCatalog;
  conflicts: string[];
  diskChanged: boolean;
} {
  const { catalog: merged, conflicts, diskChanged } = mergeCatalogDraft(draft, baseSaved, latestDisk);
  return {
    status: conflicts.length > 0 ? 'conflict' : 'ready',
    draftCatalog: merged,
    savedCatalog: structuredClone(latestDisk),
    conflicts,
    diskChanged,
  };
}
