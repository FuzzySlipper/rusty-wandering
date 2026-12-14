import { ApiError, getMountUploadStatus, runStudioToolJob, studioRequest, studioUrl, uploadMountFile, type MountUploadStatus } from '@asset-studio/plugin-kit';
import { followStudioJob } from '../host/kit';
import { useEffect, useMemo, useRef, useState } from 'preact/hooks';
import {
  addOverrideBucket,
  assignTrackToBucket,
  assignUploadedMastersToBucket,
  BIOME_OPTIONS,
  buildMasterUploadRelPath,
  computeCoverage,
  formatDuration,
  isSupportedAudioFile,
  mergeScannedCatalog,
  moveTrackBetweenBuckets,
  OVERWORLD_FAMILIES,
  OVERWORLD_MOODS,
  prepareCatalogSave,
  removeTrackFromBucket,
  resolveFallbackPreview,
  resolveMusicPlace,
  sourceFileFromUploadPath,
  SUPPORTED_AUDIO_EXTENSIONS,
  validateMusicCatalog,
  type MusicBucket,
  type MusicBucketGroup,
  type MusicCatalog,
  type MusicMood,
  type MusicPickStrategy,
  type MusicPlaceInput,
  type MusicPlayMode,
  type MusicTrack,
} from './musicModel';

interface CatalogAssetRecord {
  id: string;
  name?: string;
  category?: string;
  kind?: string;
  path?: string;
  runtime?: Array<{ path?: string; mount?: string; mountPath?: string }>;
  authoring?: Array<{ path?: string; mount?: string; mountPath?: string }>;
}

interface DataCollectionStatus {
  id: string;
  effectiveWritable: boolean;
  readOnlyReason?: string;
  isWorktree?: boolean;
  mainReadOnlyGuard?: boolean;
}

const INBOX_DROP_ID = '__inbox__';
const AUDIO_ACCEPT = SUPPORTED_AUDIO_EXTENSIONS.join(',');

const BUCKET_GROUPS: ReadonlyArray<{ id: MusicBucketGroup; label: string }> = [
  { id: 'event', label: 'Events & Title' },
  { id: 'place', label: 'Named Places' },
  { id: 'building', label: 'Buildings & Services' },
  { id: 'settlement', label: 'Settlements' },
  { id: 'underground', label: 'Underground & Caves' },
  { id: 'poi', label: 'Surface POIs & Canyons' },
  { id: 'weather', label: 'Special Weather' },
  { id: 'custom', label: 'Custom Overrides' },
];

function trackMediaUrl(trackId: string, track: MusicTrack | undefined): string {
  if (!track) return '';
  if (track.sourceFile) {
    const clean = track.sourceFile.replace(/^\/+/, '');
    return studioUrl(`/media/authoring/music/masters/${clean}`);
  }
  return studioUrl(`/media/authoring/music/encoded/${track.file || `${trackId}.ogg`}`);
}

export function MusicPage({ initialBucket, onToast }: { initialBucket?: string; onToast: (msg: string) => void }) {
  const [catalog, setCatalog] = useState<MusicCatalog | null>(null);
  const [savedCatalog, setSavedCatalog] = useState<MusicCatalog | null>(null);
  const [discoveredAudio, setDiscoveredAudio] = useState<string[]>([]);
  const [collectionInfo, setCollectionInfo] = useState<DataCollectionStatus | null>(null);
  const [uploadStatus, setUploadStatus] = useState<MountUploadStatus | null>(null);
  const [allowMainEdit, setAllowMainEdit] = useState(false);
  const [selectedBucket, setSelectedBucket] = useState<string>(initialBucket || 'region:default/sunny');
  const [auditionTrackId, setAuditionTrackId] = useState<string | null>(null);
  const [dragPayload, setDragPayload] = useState<{ trackId: string; fromBucket: string | null } | null>(null);
  const [dropTarget, setDropTarget] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [jobLog, setJobLog] = useState<string[]>([]);
  const [runningJob, setRunningJob] = useState<string | null>(null);
  const [showGlobals, setShowGlobals] = useState(false);
  const [showAddBucket, setShowAddBucket] = useState(false);
  const [newBucketId, setNewBucketId] = useState('place:');
  const [newBucketLabel, setNewBucketLabel] = useState('');
  const [newBucketGroup, setNewBucketGroup] = useState<MusicBucketGroup>('place');
  const [newBucketFallback, setNewBucketFallback] = useState<string>('');
  const [newBucketFallThrough, setNewBucketFallThrough] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [simPlace, setSimPlace] = useState<MusicPlaceInput>({
    biome: 'TemperateForest',
    inCanyon: false,
    isNight: false,
    fall: 'None',
    precipitation: 0,
  });

  const audioRef = useRef<HTMLAudioElement | null>(null);
  const inboxFileInputRef = useRef<HTMLInputElement | null>(null);
  const bucketFileInputRef = useRef<HTMLInputElement | null>(null);
  const catalogRef = useRef<MusicCatalog | null>(null);
  const savedCatalogRef = useRef<MusicCatalog | null>(null);
  catalogRef.current = catalog;
  savedCatalogRef.current = savedCatalog;

  const editingLocked = runningJob !== null || saving || uploading;

  const editCatalog = (next: MusicCatalog) => {
    if (editingLocked) return;
    catalogRef.current = next;
    setCatalog(next);
  };

  const loadAll = async (opts?: {
    preserveDraft?: boolean;
    assignUploaded?: { targetBucketId: string; sourceFiles: string[] };
  }): Promise<{ preservedUnsaved: boolean; uploadedTrackIds: string[] }> => {
    setError(null);
    let preservedUnsaved = false;
    let uploadedTrackIds: string[] = [];
    try {
      const [packRes, colsRes, catRes, uploadRes] = await Promise.all([
        studioRequest<{ data: MusicCatalog }>('/packs?path=content/game/music/catalog.json'),
        studioRequest<{ collections?: DataCollectionStatus[] }>('/data/collections').catch(() => ({ collections: [] })),
        studioRequest<{ records?: CatalogAssetRecord[] }>('/catalog').catch(() => ({ records: [] })),
        getMountUploadStatus('authoring', { allowMainEdit }).catch(() => null),
      ]);
      const diskCatalog = structuredClone(packRes.data);
      let nextCatalog = diskCatalog;
      if (opts?.preserveDraft && catalogRef.current && savedCatalogRef.current) {
        nextCatalog = mergeScannedCatalog(catalogRef.current, savedCatalogRef.current, diskCatalog);
      }
      if (opts?.assignUploaded && opts.assignUploaded.sourceFiles.length > 0) {
        const assigned = assignUploadedMastersToBucket(
          nextCatalog,
          opts.assignUploaded.sourceFiles,
          opts.assignUploaded.targetBucketId,
        );
        nextCatalog = assigned.catalog;
        uploadedTrackIds = assigned.assignedTrackIds;
      } else if (opts?.assignUploaded === undefined) {
        uploadedTrackIds = [];
      }
      preservedUnsaved = JSON.stringify(nextCatalog) !== JSON.stringify(diskCatalog);
      catalogRef.current = nextCatalog;
      savedCatalogRef.current = structuredClone(diskCatalog);
      setCatalog(nextCatalog);
      setSavedCatalog(structuredClone(diskCatalog));

      const info = colsRes.collections?.find(c => c.id === 'music-buckets') ?? null;
      setCollectionInfo(info);
      setUploadStatus(uploadRes);

      const audioFiles: string[] = [];
      for (const rec of catRes.records ?? []) {
        const files = [...(rec.runtime ?? []), ...(rec.authoring ?? [])];
        for (const f of files) {
          if (f.path && f.path.startsWith('authoring/assets/music/masters/')) {
            audioFiles.push(f.path.replace(/^authoring\/assets\/music\/masters\//, ''));
          }
        }
      }
      audioFiles.sort((a, b) => a.localeCompare(b));
      setDiscoveredAudio([...new Set(audioFiles)]);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
    return { preservedUnsaved, uploadedTrackIds };
  };

  useEffect(() => {
    void loadAll();
  }, []);

  useEffect(() => {
    void getMountUploadStatus('authoring', { allowMainEdit }).then(setUploadStatus).catch(() => {});
  }, [allowMainEdit]);

  useEffect(() => {
    if (initialBucket && catalog?.buckets[initialBucket]) {
      setSelectedBucket(initialBucket);
    }
  }, [initialBucket, catalog]);

  const dirty = useMemo(
    () => Boolean(catalog && savedCatalog && JSON.stringify(catalog) !== JSON.stringify(savedCatalog)),
    [catalog, savedCatalog],
  );

  const validationErrors = useMemo(() => (catalog ? validateMusicCatalog(catalog) : []), [catalog]);
  const coverage = useMemo(() => (catalog ? computeCoverage(catalog) : null), [catalog]);
  const simResult = useMemo(() => (catalog ? resolveMusicPlace(catalog, simPlace) : null), [catalog, simPlace]);

  const untrackedMasters = useMemo(() => {
    if (!catalog) return discoveredAudio;
    const known = new Set(
      Object.values(catalog.tracks)
        .map(t => t.sourceFile)
        .filter((s): s is string => Boolean(s)),
    );
    return discoveredAudio.filter(rel => !known.has(rel));
  }, [catalog, discoveredAudio]);

  const auditionTrack = auditionTrackId && catalog ? catalog.tracks[auditionTrackId] : undefined;

  const playTrack = (trackId: string) => {
    setAuditionTrackId(trackId);
    queueMicrotask(() => {
      audioRef.current?.play().catch(() => {});
    });
  };

  const formatErrorMessage = (e: unknown): string => {
    if (e instanceof ApiError && e.issues.length > 0) {
      return e.issues.map(i => (i.path ? `${i.path}: ${i.message}` : i.message)).join('; ');
    }
    return e instanceof Error ? e.message : String(e);
  };

  const saveCatalog = async () => {
    if (!catalog || !savedCatalog) return;
    if (validationErrors.length > 0) {
      setError(validationErrors.join('; '));
      onToast(`Cannot save: ${validationErrors[0]}`);
      return;
    }
    setSaving(true);
    setError(null);
    const headers: Record<string, string> = allowMainEdit ? { 'X-Studio-Allow-Main-Edit': 'true' } : {};
    try {
      // Check the latest on-disk catalog first so an older open tab never overwrites tracks,
      // assignments, or settings added since this tab loaded (e.g. via CLI Scan Masters).
      const latestPack = await studioRequest<{ data: MusicCatalog }>('/packs?path=content/game/music/catalog.json');
      const latestDisk = structuredClone(latestPack.data);
      const prep = prepareCatalogSave(catalog, savedCatalog, latestDisk);
      const { draftCatalog: toSave, savedCatalog: nextSavedBaseline, conflicts, diskChanged } = prep;

      if (prep.status === 'conflict') {
        catalogRef.current = structuredClone(toSave);
        savedCatalogRef.current = structuredClone(nextSavedBaseline);
        setCatalog(structuredClone(toSave));
        setSavedCatalog(structuredClone(nextSavedBaseline));
        const msg = `Catalog changed on disk since load (conflicts: ${conflicts.join(', ')}). Non-conflicting disk changes were merged into your draft; click Save Catalog again to keep your conflicting values, or Discard to accept disk changes.`;
        setError(msg);
        onToast('Save paused: conflicting disk edits detected');
        return;
      }

      if (diskChanged) {
        const mergedErrors = validateMusicCatalog(toSave);
        if (mergedErrors.length > 0) {
          catalogRef.current = structuredClone(toSave);
          savedCatalogRef.current = structuredClone(nextSavedBaseline);
          setCatalog(structuredClone(toSave));
          setSavedCatalog(structuredClone(nextSavedBaseline));
          const summary = mergedErrors.join('; ');
          setError(`Merged external disk changes produced validation issues: ${summary}`);
          onToast(`Cannot save: ${mergedErrors[0]}`);
          return;
        }
      }

      // Validate the complete candidate catalog through DataCheck before changing the tracked file.
      const valRes = await studioRequest<{ ok: boolean; errors?: Array<{ path?: string; message: string }> }>(
        '/data/collections/music-buckets/validate',
        { method: 'POST', body: { id: '', record: toSave } },
      );
      if (!valRes.ok) {
        if (diskChanged) {
          catalogRef.current = structuredClone(toSave);
          savedCatalogRef.current = structuredClone(nextSavedBaseline);
          setCatalog(structuredClone(toSave));
          setSavedCatalog(structuredClone(nextSavedBaseline));
        }
        const problems = (valRes.errors ?? []).map(i => (i.path ? `${i.path}: ${i.message}` : i.message));
        const summary = problems.join('; ') || 'DataCheck rejected the catalog';
        setError(summary);
        onToast(`Cannot save: ${problems[0] || summary}`);
        return;
      }

      // Persist the complete merged & validated draft atomically through Asset Studio's collection settings route
      // so cross-field edits never hit intermediate DataCheck rejections or erase external additions on disk.
      await studioRequest('/data/collections/music-buckets/settings', {
        method: 'PUT',
        headers,
        body: {
          settings: {
            version: toSave.version,
            defaults: toSave.defaults,
            thresholds: toSave.thresholds,
            regions: toSave.regions,
            tracks: toSave.tracks,
            buckets: toSave.buckets,
          },
        },
      });

      catalogRef.current = structuredClone(toSave);
      savedCatalogRef.current = structuredClone(toSave);
      setCatalog(structuredClone(toSave));
      setSavedCatalog(structuredClone(toSave));
      onToast(diskChanged ? 'Saved content/game/music/catalog.json (merged external disk changes)' : 'Saved content/game/music/catalog.json');
    } catch (e) {
      const msg = formatErrorMessage(e);
      setError(msg);
      onToast(`Save failed: ${msg}`);
    } finally {
      setSaving(false);
    }
  };

  const runJob = async (toolId: 'music-scan' | 'music-pack', label: string) => {
    setRunningJob(toolId);
    setDragPayload(null);
    setDropTarget(null);
    setJobLog([`Starting ${label}...`]);
    try {
      const job = await runStudioToolJob(toolId, {}, label);
      const end = await followStudioJob(job.id, line => {
        setJobLog(prev => [...prev.slice(-40), line]);
      });
      if (end.status !== 'done') {
        throw new Error(end.error || `${label} ${end.status}`);
      }
      const { preservedUnsaved } = await loadAll({ preserveDraft: true });
      onToast(preservedUnsaved ? `${label} finished (unsaved edits preserved)` : `${label} finished`);
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e);
      setJobLog(prev => [...prev, `ERROR: ${msg}`]);
      onToast(`${label} failed: ${msg}`);
    } finally {
      setRunningJob(null);
    }
  };

  const discardChanges = () => {
    if (editingLocked || !savedCatalog) return;
    const reverted = structuredClone(savedCatalog);
    catalogRef.current = reverted;
    setCatalog(reverted);
    onToast('Discarded unsaved catalog changes');
  };

  const ingestExternalFiles = async (files: File[], targetBucketId: string | null) => {
    if (editingLocked || !catalogRef.current) return;
    const supported = files.filter(f => isSupportedAudioFile(f.name));
    const skipped = files.length - supported.length;
    if (supported.length === 0) {
      onToast(`Drop audio files (${SUPPORTED_AUDIO_EXTENSIONS.join(', ')})`);
      return;
    }

    const latestUploadStatus = await getMountUploadStatus('authoring', { allowMainEdit }).catch(() => uploadStatus);
    if (latestUploadStatus) setUploadStatus(latestUploadStatus);
    if (latestUploadStatus && !latestUploadStatus.canWrite) {
      const msg = latestUploadStatus.writeReason || 'Uploads are disabled on this checkout';
      setError(msg);
      onToast(msg);
      return;
    }

    setUploading(true);
    setDragPayload(null);
    setDropTarget(null);
    setError(null);
    const destLabel = targetBucketId ?? 'Inbox';
    setJobLog([`Uploading ${supported.length} file(s) to ${destLabel}...`]);

    try {
      const uploadedSourceFiles: string[] = [];
      for (const file of supported) {
        let uploaded = false;
        let lastErr: unknown = null;
        for (let attempt = 1; attempt <= 20; attempt++) {
          const relPath = buildMasterUploadRelPath(targetBucketId, file.name, attempt);
          try {
            const res = await uploadMountFile('authoring', relPath, file, { allowMainEdit });
            uploadedSourceFiles.push(sourceFileFromUploadPath(res.path));
            setJobLog(prev => [...prev.slice(-40), `Uploaded ${res.path} (${Math.max(1, Math.round(res.size / 1024))} KiB)`]);
            uploaded = true;
            break;
          } catch (err) {
            if (err instanceof ApiError && err.status === 409) {
              lastErr = err;
              continue;
            }
            throw err;
          }
        }
        if (!uploaded) {
          throw lastErr instanceof Error ? lastErr : new Error(`Could not allocate unique filename for ${file.name}`);
        }
      }

      if (skipped > 0) {
        setJobLog(prev => [...prev.slice(-40), `Skipped ${skipped} unsupported non-audio file(s)`]);
      }

      setJobLog(prev => [...prev.slice(-40), 'Running Scan Masters (probe + validate)...']);
      const job = await runStudioToolJob('music-scan', {}, `Upload + Scan (${destLabel})`);
      const end = await followStudioJob(job.id, line => {
        setJobLog(prev => [...prev.slice(-40), line]);
      });
      if (end.status !== 'done') {
        throw new Error(end.error || `music-scan ${end.status}`);
      }

      const { preservedUnsaved, uploadedTrackIds } = await loadAll({
        preserveDraft: true,
        assignUploaded: targetBucketId ? { targetBucketId, sourceFiles: uploadedSourceFiles } : undefined,
      });

      const firstMatchedId =
        uploadedTrackIds[0] ??
        Object.entries(catalogRef.current?.tracks ?? {}).find(([, t]) => t.sourceFile && uploadedSourceFiles.includes(t.sourceFile))?.[0];
      if (targetBucketId) {
        setSelectedBucket(targetBucketId);
      }
      if (firstMatchedId) {
        setAuditionTrackId(firstMatchedId);
      }

      const suffix = preservedUnsaved ? ' (unsaved edits preserved)' : '';
      onToast(`Uploaded ${supported.length} track(s) to ${destLabel}${suffix}`);
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e);
      setError(msg);
      setJobLog(prev => [...prev, `ERROR: ${msg}`]);
      onToast(`Upload failed: ${msg}`);
    } finally {
      setUploading(false);
    }
  };

  const handleDragOverTarget = (targetId: string, e: DragEvent) => {
    e.preventDefault();
    if (editingLocked) return;
    if (e.dataTransfer && Array.from(e.dataTransfer.types ?? []).includes('Files')) {
      e.dataTransfer.dropEffect = 'copy';
    }
    setDropTarget(targetId);
  };

  const handleDropOnBucket = (targetBucketId: string, e: DragEvent) => {
    setDropTarget(null);
    if (editingLocked || !catalog) return;
    const droppedFiles = e.dataTransfer?.files ? Array.from(e.dataTransfer.files) : [];
    if (droppedFiles.length > 0) {
      setDragPayload(null);
      void ingestExternalFiles(droppedFiles, targetBucketId);
      return;
    }
    if (!dragPayload) return;
    editCatalog(moveTrackBetweenBuckets(catalog, dragPayload.trackId, dragPayload.fromBucket, targetBucketId));
    setSelectedBucket(targetBucketId);
    setDragPayload(null);
  };

  const handleAddOverride = () => {
    if (editingLocked || !catalog) return;
    const id = newBucketId.trim();
    if (!id || catalog.buckets[id]) {
      onToast(id ? `Bucket '${id}' already exists` : 'Enter a bucket ID');
      return;
    }
    const bucket: MusicBucket = {
      label: newBucketLabel.trim() || id,
      group: newBucketGroup,
      fallback: newBucketFallback || null,
      fallThrough: newBucketFallThrough,
      tracks: [],
    };
    editCatalog(addOverrideBucket(catalog, id, bucket));
    setSelectedBucket(id);
    setShowAddBucket(false);
    setNewBucketId('place:');
    setNewBucketLabel('');
  };

  const activeBucket = catalog?.buckets[selectedBucket] ?? null;

  if (!catalog) {
    return (
      <section class="panel">
        <h2>Music Director &amp; Buckets</h2>
        {error ? <p class="globe-error">{error}</p> : <p class="muted">Loading content/game/music/catalog.json…</p>}
      </section>
    );
  }

  return (
    <div class="music-cms">
      <header class="page-heading music-toolbar">
        <div>
          <h2>Music Buckets &amp; Score</h2>
          <small class="muted">
            {coverage ? `${coverage.populatedBuckets}/${coverage.totalBuckets} buckets populated · ${coverage.trackCount} track(s)` : ''}
            {untrackedMasters.length > 0 ? ` · ${untrackedMasters.length} unscanned master(s)` : ''}
            {dirty ? ' · Unsaved changes' : ''}
          </small>
        </div>

        <div class="actions">
          {collectionInfo?.mainReadOnlyGuard || uploadStatus?.mainCheckoutGuard ? (
            <label class="toggle" title="Shared main checkout guard; enable to save or upload directly on main">
              <input type="checkbox" checked={allowMainEdit} onChange={e => setAllowMainEdit((e.target as HTMLInputElement).checked)} />
              <span>Unlock main</span>
            </label>
          ) : null}
          <button type="button" onClick={() => setShowGlobals(v => !v)}>
            {showGlobals ? 'Hide Pacing Defaults' : 'Pacing & Gaps'}
          </button>
          <button
            type="button"
            disabled={editingLocked}
            title="Scan authoring/assets/music/masters/ for new audio files (preserves unsaved edits)"
            onClick={() => void runJob('music-scan', 'Scan Masters')}
          >
            {runningJob === 'music-scan' ? 'Scanning…' : 'Scan Masters'}
          </button>
          <button type="button" disabled={editingLocked || dirty} title={dirty ? 'Save catalog before packing' : 'Encode .ogg and pack local/data/music.rpak'} onClick={() => void runJob('music-pack', 'Pack music.rpak')}>
            {runningJob === 'music-pack' ? 'Packing…' : 'Pack music.rpak'}
          </button>
          <button type="button" disabled={!dirty || editingLocked} onClick={discardChanges}>
            Discard
          </button>
          <button type="button" class="primary" disabled={!dirty || editingLocked || validationErrors.length > 0} onClick={() => void saveCatalog()}>
            {saving ? 'Saving…' : 'Save Catalog'}
          </button>
        </div>
      </header>

      {error ? <p class="globe-error">{error}</p> : null}
      {validationErrors.length > 0 ? (
        <div class="panel music-warn">
          <strong>Validation issues</strong>
          <ul>{validationErrors.map(issue => <li key={issue}>{issue}</li>)}</ul>
        </div>
      ) : null}

      {jobLog.length > 0 ? (
        <section class="panel">
          <div class="section-heading">
            <strong>Tool Job Log</strong>
            <button type="button" onClick={() => setJobLog([])}>Dismiss</button>
          </div>
          <pre class="globe-log">{jobLog.join('\n')}</pre>
        </section>
      ) : null}

      {showGlobals ? (
        <section class="panel music-globals">
          <h3>Global Pacing, Gaps &amp; Transitions</h3>
          <fieldset class="music-lock-fieldset" disabled={editingLocked}>
            <div class="music-form-grid">
              <label>
                <span>Default mode</span>
                <select
                  value={catalog.defaults.mode}
                  onChange={e => editCatalog({ ...catalog, defaults: { ...catalog.defaults, mode: (e.target as HTMLSelectElement).value as MusicPlayMode } })}
                >
                  <option value="playlist">playlist (with gaps)</option>
                  <option value="loop">loop</option>
                </select>
              </label>
              <label>
                <span>Gap min (s)</span>
                <input
                  type="number"
                  min="0"
                  step="1"
                  value={catalog.defaults.gapSecondsMin}
                  onChange={e => editCatalog({ ...catalog, defaults: { ...catalog.defaults, gapSecondsMin: Number((e.target as HTMLInputElement).value) } })}
                />
              </label>
              <label>
                <span>Gap max (s)</span>
                <input
                  type="number"
                  min="0"
                  step="1"
                  value={catalog.defaults.gapSecondsMax}
                  onChange={e => editCatalog({ ...catalog, defaults: { ...catalog.defaults, gapSecondsMax: Number((e.target as HTMLInputElement).value) } })}
                />
              </label>
              <label>
                <span>Crossfade (s)</span>
                <input
                  type="number"
                  min="0"
                  step="0.25"
                  value={catalog.defaults.fadeSeconds}
                  onChange={e => editCatalog({ ...catalog, defaults: { ...catalog.defaults, fadeSeconds: Number((e.target as HTMLInputElement).value) } })}
                />
              </label>
              <label>
                <span>Biome/Weather dwell (s)</span>
                <input
                  type="number"
                  min="0"
                  step="0.5"
                  value={catalog.defaults.environmentalDwellSeconds}
                  onChange={e => editCatalog({ ...catalog, defaults: { ...catalog.defaults, environmentalDwellSeconds: Number((e.target as HTMLInputElement).value) } })}
                />
              </label>
              <label>
                <span>Building/Cave dwell (s)</span>
                <input
                  type="number"
                  min="0"
                  step="0.1"
                  value={catalog.defaults.discreteDwellSeconds}
                  onChange={e => editCatalog({ ...catalog, defaults: { ...catalog.defaults, discreteDwellSeconds: Number((e.target as HTMLInputElement).value) } })}
                />
              </label>
              <label>
                <span>Conversation duck gain</span>
                <input
                  type="number"
                  min="0"
                  max="1"
                  step="0.05"
                  value={catalog.defaults.duckGain}
                  onChange={e => editCatalog({ ...catalog, defaults: { ...catalog.defaults, duckGain: Number((e.target as HTMLInputElement).value) } })}
                />
              </label>
              <label>
                <span>Music bus volume</span>
                <input
                  type="number"
                  min="0.05"
                  max="1"
                  step="0.05"
                  value={catalog.defaults.musicVolume}
                  onChange={e => editCatalog({ ...catalog, defaults: { ...catalog.defaults, musicVolume: Number((e.target as HTMLInputElement).value) } })}
                />
              </label>
            </div>
          </fieldset>
        </section>
      ) : null}

      <div class="music-layout">
        <div class="music-main">
          <section class="panel">
            <div class="section-heading">
              <div>
                <h3>Overworld Matrix (Region × Mood)</h3>
                <small class="muted">Night overrides rain/snow outdoors. Empty cells inherit their fallback chain.</small>
              </div>
            </div>
            <div class="music-matrix-wrap">
              <table class="music-matrix">
                <thead>
                  <tr>
                    <th>Region Family</th>
                    {OVERWORLD_MOODS.map(m => <th key={m}>{m}</th>)}
                  </tr>
                </thead>
                <tbody>
                  {OVERWORLD_FAMILIES.map(family => (
                    <tr key={family}>
                      <th>
                        <strong>{family}</strong>
                        <small class="muted">
                          {family === 'canyon'
                            ? 'canyon cuts'
                            : family === 'default'
                              ? 'global fallback'
                              : BIOME_OPTIONS.filter(b => catalog.regions[b] === family).join(', ')}
                        </small>
                      </th>
                      {OVERWORLD_MOODS.map((mood: MusicMood) => {
                        const bucketId = `region:${family}/${mood}`;
                        const bucket = catalog.buckets[bucketId];
                        const fallbackInfo = bucket ? resolveFallbackPreview(catalog, bucketId) : { via: null, count: 0 };
                        const isSelected = selectedBucket === bucketId;
                        const isOver = dropTarget === bucketId;
                        const isSimHit = simResult?.effectiveBucketId === bucketId || simResult?.desiredBucketId === bucketId;
                        return (
                          <td
                            key={bucketId}
                            class={`music-cell${isSelected ? ' is-selected' : ''}${isOver ? ' is-drop' : ''}${isSimHit ? ' is-sim' : ''}`}
                            onClick={() => setSelectedBucket(bucketId)}
                            onDragOver={e => handleDragOverTarget(bucketId, e)}
                            onDragLeave={() => setDropTarget(cur => (cur === bucketId ? null : cur))}
                            onDrop={e => { e.preventDefault(); handleDropOnBucket(bucketId, e); }}
                          >
                            {bucket && bucket.tracks.length > 0 ? (
                              <div class="music-pills">
                                {bucket.tracks.map(trackId => {
                                  const t = catalog.tracks[trackId];
                                  return (
                                    <span
                                      key={trackId}
                                      class={`music-pill${auditionTrackId === trackId ? ' is-playing' : ''}`}
                                      draggable={!editingLocked}
                                      onDragStart={() => { if (!editingLocked) setDragPayload({ trackId, fromBucket: bucketId }); }}
                                    >
                                      <button type="button" class="music-pill-play" onClick={ev => { ev.stopPropagation(); playTrack(trackId); }}>
                                        {t?.title ?? trackId}
                                      </button>
                                      <button
                                        type="button"
                                        class="music-pill-x"
                                        title="Remove from bucket"
                                        disabled={editingLocked}
                                        onClick={ev => { ev.stopPropagation(); editCatalog(removeTrackFromBucket(catalog, trackId, bucketId)); }}
                                      >
                                        ×
                                      </button>
                                    </span>
                                  );
                                })}
                              </div>
                            ) : (
                              <small class="music-inherit">
                                {fallbackInfo.via ? `↳ ${fallbackInfo.via} (${fallbackInfo.count})` : '— empty'}
                              </small>
                            )}
                          </td>
                        );
                      })}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>

          <section class="panel">
            <div class="section-heading">
              <div>
                <h3>Overrides (Locations, Buildings, Settlements, Underground, Events)</h3>
                <small class="muted">Underground buckets stop at silence rather than falling back to sunny overworld.</small>
              </div>
              <button type="button" disabled={editingLocked} onClick={() => setShowAddBucket(v => !v)}>+ Add Override Bucket</button>
            </div>

            {showAddBucket ? (
              <fieldset class="music-lock-fieldset" disabled={editingLocked}>
                <div class="music-add-bucket">
                  <input value={newBucketId} placeholder="place:my-landmark" onInput={e => setNewBucketId((e.target as HTMLInputElement).value)} />
                  <input value={newBucketLabel} placeholder="Display Label" onInput={e => setNewBucketLabel((e.target as HTMLInputElement).value)} />
                  <select value={newBucketGroup} onChange={e => setNewBucketGroup((e.target as HTMLSelectElement).value as MusicBucketGroup)}>
                    {BUCKET_GROUPS.map(g => <option key={g.id} value={g.id}>{g.label}</option>)}
                  </select>
                  <select value={newBucketFallback} onChange={e => setNewBucketFallback((e.target as HTMLSelectElement).value)}>
                    <option value="">(no fallback)</option>
                    {Object.keys(catalog.buckets).map(id => <option key={id} value={id}>{id}</option>)}
                  </select>
                  <label class="toggle">
                    <input type="checkbox" checked={newBucketFallThrough} onChange={e => setNewBucketFallThrough((e.target as HTMLInputElement).checked)} />
                    <span>Fall through to lower tier</span>
                  </label>
                  <button type="button" class="primary" onClick={handleAddOverride}>Create</button>
                </div>
              </fieldset>
            ) : null}

            <div class="music-override-groups">
              {BUCKET_GROUPS.map(group => {
                const entries = Object.entries(catalog.buckets).filter(([, b]) => b.group === group.id);
                if (entries.length === 0) return null;
                return (
                  <div key={group.id} class="music-group">
                    <h4>{group.label}</h4>
                    <div class="music-cards">
                      {entries.map(([bucketId, bucket]) => {
                        const isSelected = selectedBucket === bucketId;
                        const isOver = dropTarget === bucketId;
                        const isSimHit = simResult?.effectiveBucketId === bucketId || simResult?.desiredBucketId === bucketId;
                        return (
                          <div
                            key={bucketId}
                            class={`music-card${isSelected ? ' is-selected' : ''}${isOver ? ' is-drop' : ''}${isSimHit ? ' is-sim' : ''}`}
                            onClick={() => setSelectedBucket(bucketId)}
                            onDragOver={e => handleDragOverTarget(bucketId, e)}
                            onDragLeave={() => setDropTarget(cur => (cur === bucketId ? null : cur))}
                            onDrop={e => { e.preventDefault(); handleDropOnBucket(bucketId, e); }}
                          >
                            <div class="music-card-head">
                              <strong>{bucket.label}</strong>
                              <code>{bucketId}</code>
                            </div>
                            {bucket.tracks.length > 0 ? (
                              <div class="music-pills">
                                {bucket.tracks.map(trackId => (
                                  <span
                                    key={trackId}
                                    class={`music-pill${auditionTrackId === trackId ? ' is-playing' : ''}`}
                                    draggable={!editingLocked}
                                    onDragStart={() => { if (!editingLocked) setDragPayload({ trackId, fromBucket: bucketId }); }}
                                  >
                                    <button type="button" class="music-pill-play" onClick={ev => { ev.stopPropagation(); playTrack(trackId); }}>
                                      {catalog.tracks[trackId]?.title ?? trackId}
                                    </button>
                                    <button
                                      type="button"
                                      class="music-pill-x"
                                      disabled={editingLocked}
                                      onClick={ev => { ev.stopPropagation(); editCatalog(removeTrackFromBucket(catalog, trackId, bucketId)); }}
                                    >
                                      ×
                                    </button>
                                  </span>
                                ))}
                              </div>
                            ) : (
                              <small class="muted">
                                {bucket.fallback ? `↳ ${bucket.fallback}` : bucket.fallThrough ? '↳ lower tier' : '— silent'}
                              </small>
                            )}
                          </div>
                        );
                      })}
                    </div>
                  </div>
                );
              })}
            </div>
          </section>
        </div>

        <aside class="music-side">
          {activeBucket ? (
            <section class="panel">
              <div class="section-heading">
                <div>
                  <h3>Bucket: {activeBucket.label}</h3>
                  <code>{selectedBucket}</code>
                </div>
                <button
                  type="button"
                  disabled={editingLocked}
                  title="Upload finished audio files directly into this bucket"
                  onClick={() => bucketFileInputRef.current?.click()}
                >
                  {uploading ? 'Uploading…' : '+ Upload Audio'}
                </button>
                <input
                  ref={bucketFileInputRef}
                  type="file"
                  accept={AUDIO_ACCEPT}
                  multiple
                  class="visually-hidden"
                  onChange={e => {
                    const input = e.target as HTMLInputElement;
                    const files = input.files ? Array.from(input.files) : [];
                    input.value = '';
                    if (files.length > 0) void ingestExternalFiles(files, selectedBucket);
                  }}
                />
              </div>
              <fieldset class="music-lock-fieldset" disabled={editingLocked}>
                <div class="music-inspector">
                  <label>
                    <span>Mode</span>
                    <select
                      value={activeBucket.mode ?? ''}
                      onChange={e => {
                        const val = (e.target as HTMLSelectElement).value;
                        editCatalog({
                          ...catalog,
                          buckets: {
                            ...catalog.buckets,
                            [selectedBucket]: { ...activeBucket, mode: val ? (val as MusicPlayMode) : null },
                          },
                        });
                      }}
                    >
                      <option value="">Default ({catalog.defaults.mode})</option>
                      <option value="playlist">playlist (with gaps)</option>
                      <option value="loop">loop</option>
                    </select>
                  </label>
                  <label>
                    <span>Pick</span>
                    <select
                      value={activeBucket.pick ?? ''}
                      onChange={e => {
                        const val = (e.target as HTMLSelectElement).value;
                        editCatalog({
                          ...catalog,
                          buckets: {
                            ...catalog.buckets,
                            [selectedBucket]: { ...activeBucket, pick: val ? (val as MusicPickStrategy) : null },
                          },
                        });
                      }}
                    >
                      <option value="">Default ({catalog.defaults.pick})</option>
                      <option value="shuffle">shuffle</option>
                      <option value="site-seeded">site-seeded</option>
                    </select>
                  </label>
                  <label>
                    <span>Gap min (s)</span>
                    <input
                      type="number"
                      min="0"
                      placeholder={String(catalog.defaults.gapSecondsMin)}
                      value={activeBucket.gapSecondsMin ?? ''}
                      onChange={e => {
                        const raw = (e.target as HTMLInputElement).value;
                        editCatalog({
                          ...catalog,
                          buckets: {
                            ...catalog.buckets,
                            [selectedBucket]: { ...activeBucket, gapSecondsMin: raw === '' ? null : Number(raw) },
                          },
                        });
                      }}
                    />
                  </label>
                  <label>
                    <span>Gap max (s)</span>
                    <input
                      type="number"
                      min="0"
                      placeholder={String(catalog.defaults.gapSecondsMax)}
                      value={activeBucket.gapSecondsMax ?? ''}
                      onChange={e => {
                        const raw = (e.target as HTMLInputElement).value;
                        editCatalog({
                          ...catalog,
                          buckets: {
                            ...catalog.buckets,
                            [selectedBucket]: { ...activeBucket, gapSecondsMax: raw === '' ? null : Number(raw) },
                          },
                        });
                      }}
                    />
                  </label>
                  <label>
                    <span>Fallback bucket</span>
                    <select
                      value={activeBucket.fallback ?? ''}
                      onChange={e => {
                        const val = (e.target as HTMLSelectElement).value;
                        editCatalog({
                          ...catalog,
                          buckets: {
                            ...catalog.buckets,
                            [selectedBucket]: { ...activeBucket, fallback: val || null },
                          },
                        });
                      }}
                    >
                      <option value="">(none)</option>
                      {Object.keys(catalog.buckets)
                        .filter(id => id !== selectedBucket)
                        .map(id => <option key={id} value={id}>{id}</option>)}
                    </select>
                  </label>
                  <label class="toggle">
                    <input
                      type="checkbox"
                      checked={Boolean(activeBucket.fallThrough)}
                      onChange={e => editCatalog({
                        ...catalog,
                        buckets: {
                          ...catalog.buckets,
                          [selectedBucket]: { ...activeBucket, fallThrough: (e.target as HTMLInputElement).checked },
                        },
                      })}
                    />
                    <span>Fall through to lower tier if empty</span>
                  </label>
                </div>
              </fieldset>
            </section>
          ) : null}

          <section class="panel">
            <h3>What Plays Here?</h3>
            <div class="music-inspector">
              <label>
                <span>Biome</span>
                <select value={simPlace.biome ?? 'TemperateForest'} onChange={e => setSimPlace({ ...simPlace, biome: (e.target as HTMLSelectElement).value })}>
                  {BIOME_OPTIONS.map(b => <option key={b} value={b}>{b}</option>)}
                </select>
              </label>
              <label class="toggle">
                <input type="checkbox" checked={Boolean(simPlace.inCanyon)} onChange={e => setSimPlace({ ...simPlace, inCanyon: (e.target as HTMLInputElement).checked })} />
                <span>In Canyon</span>
              </label>
              <label class="toggle">
                <input type="checkbox" checked={Boolean(simPlace.isNight)} onChange={e => setSimPlace({ ...simPlace, isNight: (e.target as HTMLInputElement).checked })} />
                <span>Nighttime</span>
              </label>
              <label>
                <span>Weather</span>
                <select
                  value={simPlace.specialWeatherId ? `special:${simPlace.specialWeatherId}` : (simPlace.fall ?? 'None')}
                  onChange={e => {
                    const v = (e.target as HTMLSelectElement).value;
                    if (v === 'special:glass') setSimPlace({ ...simPlace, fall: 'Glitter', precipitation: 0.6, specialWeatherId: 'glass' });
                    else if (v === 'special:sand') setSimPlace({ ...simPlace, fall: 'Dust', precipitation: 0, specialWeatherId: 'sand' });
                    else if (v === 'Rain') setSimPlace({ ...simPlace, fall: 'Rain', precipitation: 0.8, specialWeatherId: undefined });
                    else if (v === 'Snow') setSimPlace({ ...simPlace, fall: 'Snow', precipitation: 0.9, specialWeatherId: undefined });
                    else setSimPlace({ ...simPlace, fall: 'None', precipitation: 0, specialWeatherId: undefined });
                  }}
                >
                  <option value="None">Clear / Sunny</option>
                  <option value="Rain">Rain</option>
                  <option value="Snow">Snow</option>
                  <option value="special:glass">Glass Storm</option>
                  <option value="special:sand">Sandstorm</option>
                </select>
              </label>
              <label>
                <span>Settlement</span>
                <select value={simPlace.settlementKindId ?? ''} onChange={e => setSimPlace({ ...simPlace, settlementKindId: (e.target as HTMLSelectElement).value || undefined })}>
                  <option value="">(outdoors)</option>
                  <option value="port">port</option>
                  <option value="town">town</option>
                  <option value="hold">hold</option>
                  <option value="village">village</option>
                  <option value="hamlet">hamlet</option>
                  <option value="trading-post">trading-post</option>
                </select>
              </label>
              <label>
                <span>Building</span>
                <select value={simPlace.buildingService ?? ''} onChange={e => setSimPlace({ ...simPlace, buildingService: (e.target as HTMLSelectElement).value || undefined })}>
                  <option value="">(none)</option>
                  <option value="inn">inn</option>
                  <option value="provisioner">provisioner</option>
                  <option value="butcher">butcher</option>
                  <option value="goods">goods</option>
                </select>
              </label>
              <label>
                <span>Underground</span>
                <select value={simPlace.undergroundKind ?? ''} onChange={e => setSimPlace({ ...simPlace, undergroundKind: (e.target as HTMLSelectElement).value || undefined })}>
                  <option value="">(surface)</option>
                  <option value="cave">cave</option>
                  <option value="foul-sump">foul-sump</option>
                  <option value="prime-ruin">prime-ruin</option>
                  <option value="sluicer">sluicer</option>
                  <option value="tower">tower</option>
                </select>
              </label>
              <label>
                <span>POI</span>
                <select value={simPlace.poiKindId ?? ''} onChange={e => setSimPlace({ ...simPlace, poiKindId: (e.target as HTMLSelectElement).value || undefined })}>
                  <option value="">(none)</option>
                  <option value="ruin-canyon">ruin-canyon</option>
                  <option value="standing-stones">standing-stones</option>
                  <option value="ruin">ruin</option>
                  <option value="spring">spring</option>
                </select>
              </label>
            </div>
            {simResult ? (
              <div class="music-sim-out">
                <div><strong>Desired:</strong> <code>{simResult.desiredBucketId}</code></div>
                <div><strong>Plays:</strong> <code>{simResult.effectiveBucketId ?? 'silence'}</code></div>
                <small class="muted">Tried: {simResult.candidatesTried.join(' → ')}</small>
              </div>
            ) : null}
          </section>

          <section
            class={`panel music-inbox-drop${dropTarget === INBOX_DROP_ID ? ' is-drop' : ''}`}
            onDragOver={e => handleDragOverTarget(INBOX_DROP_ID, e)}
            onDragLeave={e => {
              const cur = e.currentTarget as HTMLElement;
              const rel = e.relatedTarget as Node | null;
              if (!rel || !cur.contains(rel)) setDropTarget(t => (t === INBOX_DROP_ID ? null : t));
            }}
            onDrop={e => {
              e.preventDefault();
              setDropTarget(null);
              const droppedFiles = e.dataTransfer?.files ? Array.from(e.dataTransfer.files) : [];
              if (droppedFiles.length > 0) void ingestExternalFiles(droppedFiles, null);
            }}
          >
            <div class="section-heading">
              <h3>Tracks &amp; Inbox</h3>
              <button
                type="button"
                disabled={editingLocked}
                title="Upload audio files into Inbox (masters/)"
                onClick={() => inboxFileInputRef.current?.click()}
              >
                {uploading ? 'Uploading…' : '+ Upload Audio'}
              </button>
              <input
                ref={inboxFileInputRef}
                type="file"
                accept={AUDIO_ACCEPT}
                multiple
                class="visually-hidden"
                onChange={e => {
                  const input = e.target as HTMLInputElement;
                  const files = input.files ? Array.from(input.files) : [];
                  input.value = '';
                  if (files.length > 0) void ingestExternalFiles(files, null);
                }}
              />
            </div>
            <small class="muted">
              Drag finished audio files ({SUPPORTED_AUDIO_EXTENSIONS.join(', ')}) from desktop onto any bucket or here into Inbox to upload &amp; register automatically, then audition, trim <code>gainDb</code>, Save, and Pack.
            </small>
            {uploadStatus && !uploadStatus.canWrite ? (
              <p class="globe-error">{uploadStatus.writeReason}</p>
            ) : null}
            {untrackedMasters.length > 0 ? (
              <div class="music-unscanned">
                <strong>{untrackedMasters.length} unscanned file(s)</strong>
                <ul>{untrackedMasters.map(rel => <li key={rel}><code>{rel}</code></li>)}</ul>
              </div>
            ) : null}
            <div class="music-track-list">
              {Object.entries(catalog.tracks).map(([trackId, track]) => {
                const isUnassigned = coverage?.unassignedTracks.includes(trackId);
                return (
                  <div
                    key={trackId}
                    class={`music-track-row${isUnassigned ? ' is-unassigned' : ''}`}
                    draggable={!editingLocked}
                    onDragStart={() => { if (!editingLocked) setDragPayload({ trackId, fromBucket: null }); }}
                  >
                    <div class="music-track-head">
                      <button type="button" onClick={() => playTrack(trackId)}>
                        {auditionTrackId === trackId ? '▶ ' : '♪ '}{track.title}
                      </button>
                      <small class="muted">{formatDuration(track.durationSeconds)}</small>
                    </div>
                    <div class="music-track-meta">
                      <label title="Optional trim; default 0 leaves loudness untouched">
                        <span>gainDb</span>
                        <input
                          type="number"
                          min="-30"
                          max="12"
                          step="0.5"
                          disabled={editingLocked}
                          value={track.gainDb ?? 0}
                          onChange={e => editCatalog({
                            ...catalog,
                            tracks: {
                              ...catalog.tracks,
                              [trackId]: { ...track, gainDb: Number((e.target as HTMLInputElement).value) },
                            },
                          })}
                        />
                      </label>
                      {activeBucket ? (
                        <button type="button" disabled={editingLocked} onClick={() => editCatalog(assignTrackToBucket(catalog, trackId, selectedBucket))}>
                          + {selectedBucket}
                        </button>
                      ) : null}
                    </div>
                  </div>
                );
              })}
              {Object.keys(catalog.tracks).length === 0 ? <p class="muted">No tracks registered yet.</p> : null}
            </div>
          </section>
        </aside>
      </div>

      <footer class="music-audition panel">
        <strong>Audition:</strong>
        <span>{auditionTrack ? `${auditionTrack.title} (${auditionTrackId})` : 'Click any track to preview'}</span>
        <audio ref={audioRef} controls src={auditionTrackId ? trackMediaUrl(auditionTrackId, auditionTrack) : undefined} />
      </footer>
    </div>
  );
}
