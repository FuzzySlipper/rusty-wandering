import { useEffect, useMemo, useRef, useState } from 'preact/hooks';
import { apiRequest, serverUrl } from '@asset-studio/plugin-kit';
import { mountAtlasCanvas, type AtlasCamera, type AtlasCanvasHandle } from '@asset-studio/viewer-atlas';
import { atlasUrl, reliefUrl, wildlifeUrl } from '../router';
import { go, useSessionState } from '../host/kit';
import { digitsFor, gridRef } from '../atlas/gridRef';
import { loadContinent, type ContinentRaster } from '../atlas/layers';
import { Empty, FactList, PageHeading } from '../host/ui';
import type { GoldenCaveRow, GoldenOverview, GoldenPlaces, GoldenReach } from '../types';
import {
  buildKindColours,
  computeReliefShade,
  computeSeaDistance,
  paintWildlifeCanvas,
  sampleWildlifeAt,
  type BiomeWildlifeRow,
  type BirdKindEntry,
  type SeededHerd,
  type WildlifeKindEntry,
  type WildlifeMapMode,
  type WildlifePreview,
} from '../wildlife/paint';

interface Camera {
  x: number;
  z: number;
  metresPerPixel: number;
}

interface OverlayToggles {
  hostileHomes: boolean;
  neutralHerds: boolean;
  canyons: boolean;
  rivers: boolean;
  towns: boolean;
  caves: boolean;
}

type SelectedSpot =
  | { kind: 'herd'; herd: SeededHerd }
  | { kind: 'point'; x: number; z: number };

const DEFAULT_OVERLAYS: OverlayToggles = {
  hostileHomes: true,
  neutralHerds: true,
  canyons: true,
  rivers: true,
  towns: true,
  caves: false,
};

const VIEW_MODES: Array<{ id: WildlifeMapMode; label: string; about: string }> = [
  { id: 'ranges', label: 'Ranges (by species)', about: 'Blended habitat footprint of every toggled species and group over muted relief.' },
  { id: 'chart', label: 'Neutral vs Hostile chart', about: 'Green = neutral only, red = hostile only, magenta = neutral + hostile overlap, dark = empty.' },
  { id: 'density', label: 'Expected density (herds/km²)', about: 'Log-scaled expected herds per km² summed over the toggled wildlife kinds.' },
  { id: 'richness', label: 'Species richness', about: 'How many toggled wildlife and bird kinds spawn at each spot.' },
];

const BACKGROUND = '#101412';
const MIN_METRES_PER_PIXEL = 1;
const ZOOM_STEP = 1.2;
const NEUTRAL_HERD_ZOOM_LIMIT = 80;
const RIVER_MIN_FLOW = 5;
const PICK_PIXELS = 10;

const toAtlas = (camera: Camera): AtlasCamera => ({ cx: camera.x, cy: camera.z, zoom: 1 / camera.metresPerPixel });
const fromAtlas = (camera: AtlasCamera): Camera => ({ x: camera.cx, z: camera.cy, metresPerPixel: 1 / camera.zoom });

function pct(part: number, total: number): string {
  return total > 0 ? `${((100 * part) / total).toFixed(1)}%` : '0%';
}

function habitatSummary(habitat: Record<string, number>): string {
  return Object.entries(habitat)
    .sort((a, b) => b[1] - a[1])
    .map(([b, w]) => (w === 1 ? b : `${b} ×${w}`))
    .join(', ');
}

function statusChipClass(status: BiomeWildlifeRow['status']): string {
  switch (status) {
    case 'neutral':
      return 'chip approved';
    case 'hostile':
      return 'chip failed';
    case 'overlap':
      return 'chip wildlife-overlap';
    default:
      return 'chip';
  }
}

/**
 * Interactive golden-seed Wildlife chart (#10616): shows where neutral wildlife, hostile wildlife, and birds spawn
 * across the continent with group and per-species toggles, neutral/hostile overlap diagnostics, rocky canyons,
 * river corridors, town sanctuaries, and exact seeded herd locations and roam ranges.
 */
export function WildlifePage({ initialKind }: { initialKind?: string }) {
  const [overview, setOverview] = useState<GoldenOverview | null>(null);
  const [preview, setPreview] = useState<WildlifePreview | null>(null);
  const [raster, setRaster] = useState<ContinentRaster | null>(null);
  const [places, setPlaces] = useState<GoldenPlaces | null>(null);
  const [rivers, setRivers] = useState<GoldenReach[] | null>(null);
  const [canyons, setCanyons] = useState<Array<{ source: string; reach: number; points: number[] }> | null>(null);
  const [caves, setCaves] = useState<GoldenCaveRow[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  const [mode, setMode] = useSessionState<WildlifeMapMode>('wildlife:mode', 'ranges');
  const [storedOverlays, setStoredOverlays] = useSessionState<OverlayToggles>('wildlife:overlays', DEFAULT_OVERLAYS);
  const overlays: OverlayToggles = { ...DEFAULT_OVERLAYS, ...storedOverlays };
  const [enabledList, setEnabledList] = useState<string[] | null>(null);
  const [highlightBiome, setHighlightBiome] = useState<number | null>(null);
  const [camera, setCamera] = useState<Camera | null>(null);
  const [hover, setHover] = useState<{ x: number; z: number } | null>(null);
  const [selected, setSelected] = useState<SelectedSpot | null>(null);
  const [viewportHerds, setViewportHerds] = useState<{ herds: SeededHerd[]; truncated: boolean } | null>(null);
  const [herdsLoading, setHerdsLoading] = useState(false);

  const wrapRef = useRef<HTMLDivElement>(null);
  const atlasRef = useRef<AtlasCanvasHandle | null>(null);
  const cameraRef = useRef<Camera | null>(null);
  const sizeRef = useRef({ width: 800, height: 600 });

  // Load golden-seed overview, continent raster, places, and exact C# wildlife preview in parallel.
  useEffect(() => {
    let cancelled = false;
    Promise.all([apiRequest<GoldenOverview>('/api/golden'), apiRequest<WildlifePreview>('/api/wildlife/preview')])
      .then(async ([found, wildlifeData]) => {
        if (cancelled) return;
        setOverview(found);
        setPreview(wildlifeData);
        const allOverworld = wildlifeData.kinds.map(k => k.id);
        const allBirdIds = wildlifeData.birds.map(b => b.id);
        if (initialKind && (allOverworld.includes(initialKind) || allBirdIds.includes(initialKind))) {
          setEnabledList([initialKind]);
        } else {
          setEnabledList(allOverworld);
        }
        if (!found.available || !found.manifest) return;
        const radius = found.manifest.world.radius;
        const initialCam: Camera = { x: 0, z: 0, metresPerPixel: (radius * 2) / Math.max(600, window.innerHeight - 220) };
        cameraRef.current = initialCam;
        setCamera(initialCam);
        const [continent, named] = await Promise.all([
          loadContinent(found.manifest, found.mediaBase ?? serverUrl('/media/golden/')),
          apiRequest<GoldenPlaces>('/api/golden/places'),
        ]);
        if (cancelled) return;
        setRaster(continent);
        setPlaces(named);
      })
      .catch(err => {
        if (!cancelled) setError(err instanceof Error ? err.message : String(err));
      });
    return () => {
      cancelled = true;
    };
  }, []);

  // Apply deep-linked kind if route changes.
  useEffect(() => {
    if (!preview || !initialKind) return;
    const valid = preview.kinds.some(k => k.id === initialKind) || preview.birds.some(b => b.id === initialKind);
    if (valid) setEnabledList([initialKind]);
  }, [initialKind, preview]);

  // Lazy-load optional vector overlays (rivers, canyons, caves) only when toggled on.
  useEffect(() => {
    if (!overview?.available || !overlays.rivers || rivers !== null) return;
    apiRequest<{ reaches: GoldenReach[] }>(`/api/golden/drainage?minFlow=${RIVER_MIN_FLOW}`)
      .then(data => setRivers(data.reaches))
      .catch(() => setRivers([]));
  }, [overview, overlays.rivers, rivers]);

  useEffect(() => {
    if (!overview?.available || !overlays.canyons || canyons !== null) return;
    apiRequest<{ reaches: Array<{ source: string; reach: number; points: number[] }> }>('/api/golden/canyons')
      .then(data => setCanyons(data.reaches))
      .catch(() => setCanyons([]));
  }, [overview, overlays.canyons, canyons]);

  useEffect(() => {
    if (!overview?.available || !overlays.caves || caves !== null) return;
    apiRequest<{ caves: GoldenCaveRow[] }>('/api/golden/caves')
      .then(data => setCaves(data.caves))
      .catch(() => setCaves([]));
  }, [overview, overlays.caves, caves]);

  // Precompute hillshade and sea distance once per loaded continent raster.
  const shade = useMemo(
    () => (raster ? computeReliefShade(raster.elevation, raster.pixels, raster.metresPerPixel) : null),
    [raster],
  );
  const seaDist = useMemo(
    () => (raster ? computeSeaDistance(raster.water, raster.pixels, raster.metresPerPixel) : null),
    [raster],
  );
  const colours = useMemo(() => (preview ? buildKindColours(preview) : {}), [preview]);
  const enabledSet = useMemo(() => new Set(enabledList ?? []), [enabledList]);

  const neutralKinds = useMemo(() => (preview ? preview.kinds.filter(k => k.group === 'neutral') : []), [preview]);
  const hostileKinds = useMemo(() => (preview ? preview.kinds.filter(k => k.group === 'hostile') : []), [preview]);
  const birdKinds = useMemo(() => preview?.birds ?? [], [preview]);
  const kindLookup = useMemo(() => {
    const map = new Map<string, WildlifeKindEntry>();
    for (const k of preview?.kinds ?? []) map.set(k.id, k);
    return map;
  }, [preview]);

  // Paint the 1024x1024 wildlife raster whenever toggles, mode, or highlighted biome change (<25 ms).
  const wildlifeCanvas = useMemo(() => {
    if (!raster || !shade || !seaDist || !preview) return null;
    return paintWildlifeCanvas(raster, seaDist, shade, preview, {
      mode,
      enabledIds: enabledSet,
      colours,
      highlightBiome,
    });
  }, [raster, shade, seaDist, preview, mode, enabledSet, colours, highlightBiome]);

  // Debounced zoomed-in exact seeded herd fetch when viewing closely (<= 80 m/px).
  useEffect(() => {
    if (!overview?.available || !camera || !overlays.neutralHerds || camera.metresPerPixel > NEUTRAL_HERD_ZOOM_LIMIT) {
      setViewportHerds(null);
      setHerdsLoading(false);
      return;
    }
    let cancelled = false;
    setHerdsLoading(true);
    const timer = window.setTimeout(() => {
      const halfW = (sizeRef.current.width * camera.metresPerPixel) / 2 + 1024;
      const halfH = (sizeRef.current.height * camera.metresPerPixel) / 2 + 1024;
      const minX = Math.round(camera.x - halfW);
      const maxX = Math.round(camera.x + halfW);
      const minZ = Math.round(camera.z - halfH);
      const maxZ = Math.round(camera.z + halfH);
      apiRequest<{ herds: SeededHerd[]; truncated: boolean }>(`/api/wildlife/herds?minX=${minX}&minZ=${minZ}&maxX=${maxX}&maxZ=${maxZ}`)
        .then(data => {
          if (!cancelled) {
            setViewportHerds(data);
            setHerdsLoading(false);
          }
        })
        .catch(() => {
          if (!cancelled) setHerdsLoading(false);
        });
    }, 180);
    return () => {
      cancelled = true;
      window.clearTimeout(timer);
    };
  }, [overview, camera?.x, camera?.z, camera?.metresPerPixel, overlays.neutralHerds]);

  const toScreen = (x: number, z: number, c = cameraRef.current!) => ({
    sx: (x - c.x) / c.metresPerPixel + sizeRef.current.width / 2,
    sy: (z - c.z) / c.metresPerPixel + sizeRef.current.height / 2,
  });

  /** Draws vector overlays (canyons, rivers, towns/sanctuaries, caves, hostile homes & zoomed-in herds). */
  function drawOverlay(ctx: CanvasRenderingContext2D) {
    const c = cameraRef.current;
    if (!c || !preview) return;
    const { width, height } = sizeRef.current;
    ctx.lineCap = 'round';
    ctx.lineJoin = 'round';

    const drawPolyline = (points: number[], stride: number) => {
      ctx.beginPath();
      for (let i = 0; i < points.length; i += stride) {
        const p = toScreen(points[i], points[i + 1], c);
        if (i === 0) ctx.moveTo(p.sx, p.sy);
        else ctx.lineTo(p.sx, p.sy);
      }
      ctx.stroke();
    };

    // 1. Walked rivers (for giant-beaver corridors & orientation).
    if (overlays.rivers && rivers) {
      ctx.strokeStyle = 'rgba(120, 200, 232, 0.45)';
      for (const reach of rivers) {
        ctx.lineWidth = reach.navigability >= 2 ? 1.8 : 1;
        drawPolyline(reach.points, 2);
      }
    }

    // 2. Rocky canyons (natural orange-amber, ruin cyan-violet — no MapBiome of their own, #10616).
    if (overlays.canyons && canyons) {
      for (const canyon of canyons) {
        ctx.strokeStyle = canyon.source === 'Ruin' ? 'rgba(182, 160, 255, 0.78)' : 'rgba(255, 176, 86, 0.82)';
        ctx.lineWidth = canyon.source === 'Natural' ? 2.6 : 2;
        drawPolyline(canyon.points, 3);
      }
    }

    // 3. Cave mouths (optional underground wildlife context).
    if (overlays.caves && caves) {
      ctx.fillStyle = 'rgba(255, 138, 92, 0.45)';
      for (const cave of caves) {
        const p = toScreen(cave.x, cave.z, c);
        if (p.sx < -2 || p.sy < -2 || p.sx > width + 2 || p.sy > height + 2) continue;
        ctx.fillRect(p.sx - 0.8, p.sy - 0.8, 1.6, 1.6);
      }
    }

    // 4. Towns and 160 m sanctuaries.
    if (overlays.towns && places) {
      const sanctuaryPx = preview.placement.sanctuaryMetres / c.metresPerPixel;
      ctx.font = '600 11px system-ui, sans-serif';
      ctx.textBaseline = 'middle';
      for (const town of places.towns) {
        const p = toScreen(town.x, town.z, c);
        if (p.sx < -40 || p.sy < -40 || p.sx > width + 40 || p.sy > height + 40) continue;
        if (sanctuaryPx >= 3) {
          ctx.beginPath();
          ctx.arc(p.sx, p.sy, sanctuaryPx, 0, Math.PI * 2);
          ctx.fillStyle = 'rgba(255, 255, 255, 0.14)';
          ctx.fill();
          ctx.strokeStyle = 'rgba(255, 240, 200, 0.75)';
          ctx.lineWidth = 1.2;
          ctx.stroke();
        }
        ctx.beginPath();
        ctx.arc(p.sx, p.sy, 4, 0, Math.PI * 2);
        ctx.fillStyle = '#ffd166';
        ctx.fill();
        ctx.strokeStyle = '#141917';
        ctx.lineWidth = 1.2;
        ctx.stroke();
        ctx.fillStyle = '#fff5dc';
        ctx.fillText(town.name, p.sx + 7, p.sy);
      }
    }

    // 5. Zoomed-in exact seeded neutral herds and their roam range circles.
    if (overlays.neutralHerds && viewportHerds && c.metresPerPixel <= NEUTRAL_HERD_ZOOM_LIMIT) {
      for (const herd of viewportHerds.herds) {
        if (herd.group === 'hostile') continue;
        if (!enabledSet.has(herd.kindId)) continue;
        const p = toScreen(herd.x, herd.z, c);
        if (p.sx < -60 || p.sy < -60 || p.sx > width + 60 || p.sy > height + 60) continue;
        const col = colours[herd.kindId] ?? '#7ad67e';
        const rangePx = herd.rangeMetres / c.metresPerPixel;
        if (rangePx >= 3) {
          ctx.beginPath();
          ctx.arc(p.sx, p.sy, rangePx, 0, Math.PI * 2);
          ctx.fillStyle = `${col}1c`;
          ctx.fill();
          ctx.strokeStyle = `${col}99`;
          ctx.lineWidth = 1;
          ctx.stroke();
        }
        ctx.beginPath();
        ctx.arc(p.sx, p.sy, 3.2, 0, Math.PI * 2);
        ctx.fillStyle = col;
        ctx.fill();
        ctx.strokeStyle = '#111614';
        ctx.lineWidth = 1;
        ctx.stroke();
      }
    }

    // 6. Seeded hostile homes (all 795 continent-wide!) and their roam ranges.
    if (overlays.hostileHomes) {
      for (const herd of preview.hostileHomes) {
        if (!enabledSet.has(herd.kindId)) continue;
        const p = toScreen(herd.x, herd.z, c);
        if (p.sx < -60 || p.sy < -60 || p.sx > width + 60 || p.sy > height + 60) continue;
        const col = colours[herd.kindId] ?? '#ff595e';
        const rangePx = herd.rangeMetres / c.metresPerPixel;
        if (rangePx >= 2.5) {
          ctx.beginPath();
          ctx.arc(p.sx, p.sy, rangePx, 0, Math.PI * 2);
          ctx.fillStyle = `${col}26`;
          ctx.fill();
          ctx.strokeStyle = `${col}cc`;
          ctx.lineWidth = 1.2;
          ctx.stroke();
        }
        // Crisp diamond marker for hostile hunters so they stand apart from round neutral herds.
        const r = c.metresPerPixel > 250 ? 3.2 : 4.6;
        ctx.beginPath();
        ctx.moveTo(p.sx, p.sy - r);
        ctx.lineTo(p.sx + r, p.sy);
        ctx.lineTo(p.sx, p.sy + r);
        ctx.lineTo(p.sx - r, p.sy);
        ctx.closePath();
        ctx.fillStyle = col;
        ctx.fill();
        ctx.strokeStyle = '#151011';
        ctx.lineWidth = 1.1;
        ctx.stroke();
      }
    }

    // 7. Highlight selected herd or clicked spot.
    if (selected) {
      const sx = selected.kind === 'herd' ? selected.herd.x : selected.x;
      const sz = selected.kind === 'herd' ? selected.herd.z : selected.z;
      const p = toScreen(sx, sz, c);
      if (selected.kind === 'herd' && selected.herd.rangeMetres > 0) {
        ctx.beginPath();
        ctx.arc(p.sx, p.sy, Math.max(8, selected.herd.rangeMetres / c.metresPerPixel), 0, Math.PI * 2);
        ctx.strokeStyle = '#ffffff';
        ctx.lineWidth = 2;
        ctx.setLineDash([5, 4]);
        ctx.stroke();
        ctx.setLineDash([]);
      }
      ctx.beginPath();
      ctx.arc(p.sx, p.sy, 8, 0, Math.PI * 2);
      ctx.strokeStyle = '#ffffff';
      ctx.lineWidth = 2;
      ctx.stroke();
    }
  }

  function pickAt(sx: number, sy: number, wx: number, wz: number): SelectedSpot {
    const c = cameraRef.current;
    if (c && preview) {
      const candidates: SeededHerd[] = [];
      if (overlays.hostileHomes) {
        for (const h of preview.hostileHomes) if (enabledSet.has(h.kindId)) candidates.push(h);
      }
      if (overlays.neutralHerds && viewportHerds && c.metresPerPixel <= NEUTRAL_HERD_ZOOM_LIMIT) {
        for (const h of viewportHerds.herds) {
          if (h.group !== 'hostile' && enabledSet.has(h.kindId)) candidates.push(h);
        }
      }
      let best: SeededHerd | null = null;
      let bestDist = PICK_PIXELS;
      for (const h of candidates) {
        const p = toScreen(h.x, h.z, c);
        const d = Math.hypot(p.sx - sx, p.sy - sy);
        if (d < bestDist) {
          best = h;
          bestDist = d;
        }
      }
      if (best) return { kind: 'herd', herd: best };
    }
    return { kind: 'point', x: wx, z: wz };
  }

  const latestRef = useRef({ drawOverlay, pickAt });
  latestRef.current = { drawOverlay, pickAt };

  const worldRadius = overview?.manifest?.world.radius;

  // Mount @asset-studio/viewer-atlas canvas once the golden seed's world radius is known.
  useEffect(() => {
    const el = wrapRef.current;
    if (!el || !worldRadius || !cameraRef.current) return;
    const bounds = { minX: -worldRadius, maxX: worldRadius, minY: -worldRadius, maxY: worldRadius };
    const shortest = Math.max(1, Math.min(el.clientWidth || 800, el.clientHeight || 600));
    const handle = mountAtlasCanvas(el, {
      bounds,
      initialCamera: toAtlas(cameraRef.current),
      minZoom: shortest / (worldRadius * 2.4),
      maxZoom: 1 / MIN_METRES_PER_PIXEL,
      wheelFactor: ZOOM_STEP,
      background: BACKGROUND,
      onCameraChange: next => {
        const cam = fromAtlas(next);
        cameraRef.current = cam;
        setCamera(cam);
      },
      onPick: (_hit, wx, wy) => {
        const { width, height, camera: at } = handle.getViewport();
        const sx = (wx - at.cx) * at.zoom + width / 2;
        const sy = (wy - at.cy) * at.zoom + height / 2;
        setSelected(latestRef.current.pickAt(sx, sy, wx, wy));
      },
      onHover: (_hit, wx, wy) => setHover({ x: wx, z: wy }),
    });
    const removeOverlay = handle.addOverlay('wildlife', 0, ({ ctx, viewport }) => {
      sizeRef.current = { width: viewport.width, height: viewport.height };
      cameraRef.current = fromAtlas(viewport.camera);
      latestRef.current.drawOverlay(ctx);
    });
    const onLeave = () => setHover(null);
    handle.canvas.addEventListener('pointerleave', onLeave);
    atlasRef.current = handle;
    return () => {
      handle.canvas.removeEventListener('pointerleave', onLeave);
      removeOverlay();
      handle.dispose();
      atlasRef.current = null;
    };
  }, [worldRadius]);

  // Attach/update the painted 1024x1024 wildlife raster layer.
  useEffect(() => {
    const handle = atlasRef.current;
    if (!handle || !worldRadius || !wildlifeCanvas) return;
    handle.setRasterLayer({
      id: 'wildlife-base',
      source: wildlifeCanvas,
      bounds: { minX: -worldRadius, maxX: worldRadius, minY: -worldRadius, maxY: worldRadius },
      visible: true,
      smoothing: false,
      zIndex: 0,
    });
  }, [worldRadius, wildlifeCanvas]);

  // Redraw vector overlay whenever toggles, selections, or data change.
  useEffect(() => atlasRef.current?.redraw());

  if (error) return <Empty>{error}</Empty>;
  if (!overview || !preview) return <p class="muted">Seeding wildlife across the golden seed…</p>;
  if (!overview.available || !overview.manifest) {
    return (
      <section class="panel">
        <PageHeading title="Wildlife chart" />
        <Empty>
          There is no golden-seed export yet. Run <code>{overview.command}</code> from the repository root first.
        </Empty>
      </section>
    );
  }

  const toggleId = (id: string) => {
    setEnabledList(current => {
      const base = current ?? [];
      return base.includes(id) ? base.filter(x => x !== id) : [...base, id];
    });
  };

  const toggleGroup = (ids: string[]) => {
    setEnabledList(current => {
      const set = new Set(current ?? []);
      const allOn = ids.every(id => set.has(id));
      if (allOn) ids.forEach(id => set.delete(id));
      else ids.forEach(id => set.add(id));
      return [...set];
    });
  };

  const soloIds = (ids: string[], nextMode?: WildlifeMapMode) => {
    setEnabledList(ids);
    if (nextMode) setMode(nextMode);
    if (ids.length === 1) go(wildlifeUrl(ids[0]));
  };

  const setOverlay = <K extends keyof OverlayToggles>(key: K, value: OverlayToggles[K]) =>
    setStoredOverlays({ ...overlays, [key]: value });

  const neutralIds = neutralKinds.map(k => k.id);
  const hostileIds = hostileKinds.map(k => k.id);
  const birdIds = birdKinds.map(b => b.id);
  const allIds = [...neutralIds, ...hostileIds, ...birdIds];

  const groupChecked = (ids: string[]) => ids.length > 0 && ids.every(id => enabledSet.has(id));
  const groupPartial = (ids: string[]) => ids.some(id => enabledSet.has(id)) && !ids.every(id => enabledSet.has(id));

  const hoverSample =
    hover && raster && seaDist ? sampleWildlifeAt(raster, seaDist, preview, hover.x, hover.z, enabledSet, colours) : null;
  const selectedSample =
    selected && raster && seaDist
      ? sampleWildlifeAt(
          raster,
          seaDist,
          preview,
          selected.kind === 'herd' ? selected.herd.x : selected.x,
          selected.kind === 'herd' ? selected.herd.z : selected.z,
          enabledSet,
          colours,
        )
      : null;

  const { summary } = preview;
  const undergroundByCategory = (cat: string) => preview.underground.filter(u => u.category === cat);

  return (
    <div class="atlas wildlife-page">
      <header class="atlas-heading">
        <div>
          <h1>Wildlife chart</h1>
          <p class="muted">
            Golden seed {preview.world.seed} ({(preview.world.size / 1000).toFixed(0)} km, generator v{preview.world.generatorVersion}) seeded by the
            product&apos;s own <code>WildlifeSeeding</code> ({preview.placement.regionMetres} m regions, {preview.placement.sanctuaryMetres} m town
            sanctuaries) from <code>content/game/wildlife/kinds.json</code> and <code>content/game/birds/birds.json</code>. Edit species in Studio&apos;s{' '}
            <strong>Wildlife kinds</strong> and <strong>Bird kinds</strong> sidebar collections; this map updates on reload.
          </p>
        </div>
        <div class="wildlife-kpis">
          <div class="wildlife-kpi">
            <span>Neutral-only land</span>
            <strong>{pct(summary.neutralOnlyKm2, summary.landKm2)}</strong>
            <small>{Math.round(summary.neutralOnlyKm2).toLocaleString()} km²</small>
          </div>
          <div class="wildlife-kpi">
            <span>Hostile-only land</span>
            <strong>{pct(summary.hostileOnlyKm2, summary.landKm2)}</strong>
            <small>{Math.round(summary.hostileOnlyKm2).toLocaleString()} km²</small>
          </div>
          <div class="wildlife-kpi wildlife-kpi-warn">
            <span>Neutral + Hostile overlap</span>
            <strong>{pct(summary.overlapKm2, summary.landKm2)}</strong>
            <small>{Math.round(summary.overlapKm2).toLocaleString()} km²</small>
          </div>
          <div class="wildlife-kpi">
            <span>Seeded neutral</span>
            <strong>{summary.totalNeutralHerds.toLocaleString()} herds</strong>
            <small>{summary.totalNeutralAnimals.toLocaleString()} animals</small>
          </div>
          <div class="wildlife-kpi">
            <span>Seeded hostile</span>
            <strong>{summary.totalHostileHerds.toLocaleString()} homes</strong>
            <small>{summary.totalHostileAnimals.toLocaleString()} animals</small>
          </div>
        </div>
      </header>

      <div class="atlas-body">
        <aside class="atlas-controls panel wildlife-controls">
          <label>
            Map layer
            <select value={mode} onChange={e => setMode((e.currentTarget as HTMLSelectElement).value as WildlifeMapMode)}>
              {VIEW_MODES.map(m => (
                <option key={m.id} value={m.id}>
                  {m.label}
                </option>
              ))}
            </select>
          </label>
          <small class="muted">{VIEW_MODES.find(m => m.id === mode)?.about}</small>

          {mode === 'chart' ? (
            <ul class="legend">
              <li>
                <i style={{ background: '#58c272' }} /> Neutral only
              </li>
              <li>
                <i style={{ background: '#ee584e' }} /> Hostile only
              </li>
              <li>
                <i style={{ background: '#e05ce8' }} /> Overlap
              </li>
              <li>
                <i style={{ background: '#323834' }} /> Empty
              </li>
            </ul>
          ) : null}

          <div class="wildlife-presets">
            <button type="button" onClick={() => soloIds([...neutralIds, ...hostileIds], 'ranges')}>
              All ground
            </button>
            <button type="button" onClick={() => soloIds(neutralIds, 'ranges')}>
              Neutral
            </button>
            <button type="button" onClick={() => soloIds(hostileIds, 'ranges')}>
              Hostile
            </button>
            <button type="button" onClick={() => soloIds([...neutralIds, ...hostileIds], 'chart')}>
              N vs H
            </button>
            <button type="button" onClick={() => soloIds(birdIds, 'ranges')}>
              Birds
            </button>
            <button type="button" onClick={() => soloIds(allIds, 'ranges')}>
              All
            </button>
            <button type="button" onClick={() => setEnabledList([])}>
              None
            </button>
          </div>

          <details open class="wildlife-group">
            <summary>
              <label class="toggle" onClick={e => e.stopPropagation()}>
                <input
                  type="checkbox"
                  checked={groupChecked(hostileIds)}
                  ref={el => {
                    if (el) el.indeterminate = groupPartial(hostileIds);
                  }}
                  onChange={() => toggleGroup(hostileIds)}
                />
                <strong>Overworld Hostile ({hostileKinds.length})</strong>
              </label>
              <button
                type="button"
                class="wildlife-mini"
                onClick={e => {
                  e.preventDefault();
                  e.stopPropagation();
                  soloIds(hostileIds);
                }}
              >
                only
              </button>
            </summary>
            <div class="wildlife-species-list">
              {hostileKinds.map(k => (
                <div key={k.id} class="wildlife-species-row">
                  <label class="toggle">
                    <input type="checkbox" checked={enabledSet.has(k.id)} onChange={() => toggleId(k.id)} />
                    <i style={{ background: colours[k.id] }} />
                    <span>{k.name}</span>
                  </label>
                  <small class="muted">
                    {k.seededHerds} · {k.population.rangeMetres} m
                  </small>
                  <button type="button" class="wildlife-mini" onClick={() => soloIds([k.id], 'ranges')}>
                    solo
                  </button>
                </div>
              ))}
            </div>
          </details>

          <details open class="wildlife-group">
            <summary>
              <label class="toggle" onClick={e => e.stopPropagation()}>
                <input
                  type="checkbox"
                  checked={groupChecked(neutralIds)}
                  ref={el => {
                    if (el) el.indeterminate = groupPartial(neutralIds);
                  }}
                  onChange={() => toggleGroup(neutralIds)}
                />
                <strong>Overworld Neutral ({neutralKinds.length})</strong>
              </label>
              <button
                type="button"
                class="wildlife-mini"
                onClick={e => {
                  e.preventDefault();
                  e.stopPropagation();
                  soloIds(neutralIds);
                }}
              >
                only
              </button>
            </summary>
            <div class="wildlife-species-list">
              {neutralKinds.map(k => (
                <div key={k.id} class="wildlife-species-row">
                  <label class="toggle">
                    <input type="checkbox" checked={enabledSet.has(k.id)} onChange={() => toggleId(k.id)} />
                    <i style={{ background: colours[k.id] }} />
                    <span>
                      {k.name}
                      {k.riverBound ? ' ~' : ''}
                    </span>
                  </label>
                  <small class="muted">
                    {k.seededHerds.toLocaleString()} · {k.population.rangeMetres} m
                  </small>
                  <button type="button" class="wildlife-mini" onClick={() => soloIds([k.id], 'ranges')}>
                    solo
                  </button>
                </div>
              ))}
            </div>
          </details>

          <details class="wildlife-group">
            <summary>
              <label class="toggle" onClick={e => e.stopPropagation()}>
                <input
                  type="checkbox"
                  checked={groupChecked(birdIds)}
                  ref={el => {
                    if (el) el.indeterminate = groupPartial(birdIds);
                  }}
                  onChange={() => toggleGroup(birdIds)}
                />
                <strong>Birds ({birdKinds.length})</strong>
              </label>
              <button
                type="button"
                class="wildlife-mini"
                onClick={e => {
                  e.preventDefault();
                  e.stopPropagation();
                  soloIds(birdIds);
                }}
              >
                only
              </button>
            </summary>
            <div class="wildlife-species-list">
              {birdKinds.map((b: BirdKindEntry) => (
                <div key={b.id} class="wildlife-species-row">
                  <label class="toggle">
                    <input type="checkbox" checked={enabledSet.has(b.id)} onChange={() => toggleId(b.id)} />
                    <i style={{ background: colours[b.id] }} />
                    <span>{b.name}</span>
                  </label>
                  <small class="muted">{b.seaWithinMetres ? `≤${b.seaWithinMetres / 1000} km coast` : b.kind}</small>
                  <button type="button" class="wildlife-mini" onClick={() => soloIds([b.id], 'ranges')}>
                    solo
                  </button>
                </div>
              ))}
            </div>
          </details>

          <h3>Map overlays</h3>
          <label class="toggle">
            <input type="checkbox" checked={overlays.hostileHomes} onChange={e => setOverlay('hostileHomes', (e.currentTarget as HTMLInputElement).checked)} />
            <span>Hostile homes &amp; ranges ({preview.hostileHomes.length})</span>
          </label>
          <label class="toggle">
            <input type="checkbox" checked={overlays.neutralHerds} onChange={e => setOverlay('neutralHerds', (e.currentTarget as HTMLInputElement).checked)} />
            <span>
              Seeded neutral herds (zoom ≤{NEUTRAL_HERD_ZOOM_LIMIT} m/px)
              {herdsLoading ? ' …' : viewportHerds ? ` (${viewportHerds.herds.filter(h => h.group !== 'hostile').length})` : ''}
            </span>
          </label>
          <label class="toggle">
            <input type="checkbox" checked={overlays.canyons} onChange={e => setOverlay('canyons', (e.currentTarget as HTMLInputElement).checked)} />
            <i style={{ background: '#ffb056' }} />
            <span>Rocky canyons ({canyons ? canyons.length : '…'})</span>
          </label>
          <label class="toggle">
            <input type="checkbox" checked={overlays.rivers} onChange={e => setOverlay('rivers', (e.currentTarget as HTMLInputElement).checked)} />
            <i style={{ background: '#78c8e8' }} />
            <span>Walked rivers (≥{RIVER_MIN_FLOW} m³/s)</span>
          </label>
          <label class="toggle">
            <input type="checkbox" checked={overlays.towns} onChange={e => setOverlay('towns', (e.currentTarget as HTMLInputElement).checked)} />
            <i style={{ background: '#ffd166' }} />
            <span>Towns &amp; sanctuaries ({places?.towns.length ?? '…'})</span>
          </label>
          <label class="toggle">
            <input type="checkbox" checked={overlays.caves} onChange={e => setOverlay('caves', (e.currentTarget as HTMLInputElement).checked)} />
            <i style={{ background: '#ff8a5c' }} />
            <span>Cave mouths (underground wildlife)</span>
          </label>
          {highlightBiome !== null ? (
            <button type="button" onClick={() => setHighlightBiome(null)}>
              Clear biome highlight ({preview.biomes[highlightBiome]?.name})
            </button>
          ) : null}
        </aside>

        <main class="atlas-main">
          <div class="atlas-canvas" ref={wrapRef} />
          <div class="atlas-readout">
            {hover && hoverSample && camera ? (
              <>
                <span>
                  <code>{gridRef(hover.x, hover.z, digitsFor(camera.metresPerPixel * 20))}</code> ({Math.round(hover.x)}, {Math.round(hover.z)})
                </span>
                <span>
                  <strong>{hoverSample.biomeName}</strong> · {Math.round(hoverSample.elevation)} m · rock {Math.round(hoverSample.rock * 100)}% · sea{' '}
                  {Number.isFinite(hoverSample.seaDistanceKm) ? `${hoverSample.seaDistanceKm.toFixed(0)} km` : '–'}
                </span>
                {hoverSample.conflict ? <span class="chip wildlife-overlap">Neutral + Hostile overlap</span> : null}
                {hoverSample.hostile.length > 0 ? (
                  <span>
                    Hostile: <strong>{hoverSample.hostile.map(h => h.name).join(', ')}</strong>
                  </span>
                ) : null}
                {hoverSample.neutral.length > 0 ? (
                  <span>
                    Neutral ({hoverSample.neutral.length}): {hoverSample.neutral.slice(0, 5).map(n => n.name).join(', ')}
                    {hoverSample.neutral.length > 5 ? ` +${hoverSample.neutral.length - 5}` : ''}
                  </span>
                ) : null}
                {hoverSample.birds.length > 0 ? <span>Birds: {hoverSample.birds.map(b => b.name).join(', ')}</span> : null}
              </>
            ) : (
              <span class="muted">
                Scroll to zoom, drag to pan, click any point or seeded herd to inspect. Zoom inside {NEUTRAL_HERD_ZOOM_LIMIT} m/px to see exact seeded
                neutral herds and roam circles.
                {camera ? ` (${camera.metresPerPixel.toFixed(1)} m/px)` : ''}
              </span>
            )}
          </div>

          {selected ? (
            <section class="panel atlas-inspector">
              {selected.kind === 'herd' ? (
                <>
                  <div class="section-heading">
                    <h2>
                      {kindLookup.get(selected.herd.kindId)?.name ?? selected.herd.kindId}{' '}
                      <span class={selected.herd.group === 'hostile' || kindLookup.get(selected.herd.kindId)?.group === 'hostile' ? 'chip failed' : 'chip approved'}>
                        {kindLookup.get(selected.herd.kindId)?.group ?? selected.herd.group}
                      </span>
                    </h2>
                    <div class="actions">
                      <a class="button" href={atlasUrl()}>
                        Open Atlas
                      </a>
                      <a class="button" href={reliefUrl({ x: selected.herd.x, z: selected.herd.z, km: 8 })}>
                        3D Relief here
                      </a>
                      <button type="button" onClick={() => setSelected(null)}>
                        Close
                      </button>
                    </div>
                  </div>
                  <FactList
                    facts={{
                      Key: selected.herd.key,
                      Biome: selected.herd.biome,
                      'Founding size': `${selected.herd.founding} animals`,
                      'Roam range': `${selected.herd.rangeMetres} m radius`,
                      Position: `${Math.round(selected.herd.x)}, ${Math.round(selected.herd.z)}`,
                    }}
                  />
                </>
              ) : selectedSample ? (
                <>
                  <div class="section-heading">
                    <h2>
                      {selectedSample.biomeName} at ({Math.round(selected.x)}, {Math.round(selected.z)})
                    </h2>
                    <div class="actions">
                      <a class="button" href={reliefUrl({ x: selected.x, z: selected.z, km: 12 })}>
                        3D Relief here
                      </a>
                      <button type="button" onClick={() => setSelected(null)}>
                        Close
                      </button>
                    </div>
                  </div>
                  <FactList
                    facts={{
                      Elevation: `${Math.round(selectedSample.elevation)} m`,
                      'Exposed rock': `${Math.round(selectedSample.rock * 100)}%`,
                      'Distance to sea': Number.isFinite(selectedSample.seaDistanceKm) ? `${selectedSample.seaDistanceKm.toFixed(1)} km` : '–',
                      'Active neutral': selectedSample.neutral.length ? selectedSample.neutral.map(n => `${n.name} (${n.herdsPerKm2}/km²)`).join(', ') : 'none',
                      'Active hostile': selectedSample.hostile.length ? selectedSample.hostile.map(h => `${h.name} (${h.herdsPerKm2}/km²)`).join(', ') : 'none',
                      'Active birds': selectedSample.birds.length ? selectedSample.birds.map(b => b.name).join(', ') : 'none',
                    }}
                  />
                </>
              ) : null}
            </section>
          ) : null}
        </main>
      </div>

      <section class="panel table-wrap">
        <h2>Continent countries (by MapBiome)</h2>
        <p class="muted">Click a biome row to spotlight that country on the map. Overlap marks countries where both neutral and hostile kinds currently seed.</p>
        <table>
          <thead>
            <tr>
              <th>Country</th>
              <th>Status</th>
              <th>Area (km²)</th>
              <th>% Land</th>
              <th>Neutral density</th>
              <th>Seeded neutral</th>
              <th>Hostile density</th>
              <th>Seeded hostile</th>
              <th>Neutral kinds</th>
              <th>Hostile kinds</th>
            </tr>
          </thead>
          <tbody>
            {preview.biomes
              .filter(b => b.name !== 'Sea')
              .sort((a, b) => b.areaKm2 - a.areaKm2)
              .map(b => (
                <tr
                  key={b.name}
                  class={highlightBiome === b.index ? 'selected' : ''}
                  style={{ cursor: 'pointer' }}
                  onClick={() => setHighlightBiome(current => (current === b.index ? null : b.index))}
                >
                  <td>
                    <span class="culture-swatch" style={{ background: b.colour }} />
                    <strong>{b.name}</strong>
                  </td>
                  <td>
                    <span class={statusChipClass(b.status)}>{b.status}</span>
                  </td>
                  <td>{Math.round(b.areaKm2).toLocaleString()}</td>
                  <td>{(b.landShare * 100).toFixed(1)}%</td>
                  <td>{b.neutralDensity > 0 ? `${b.neutralDensity.toFixed(2)} /km²` : '–'}</td>
                  <td>{b.seededNeutralHerds.toLocaleString()}</td>
                  <td>{b.hostileDensity > 0 ? `${b.hostileDensity.toFixed(3)} /km²` : '–'}</td>
                  <td>{b.seededHostileHerds.toLocaleString()}</td>
                  <td>{b.neutralKinds.join(', ') || '–'}</td>
                  <td>{b.hostileKinds.join(', ') || '–'}</td>
                </tr>
              ))}
          </tbody>
        </table>
      </section>

      <section class="panel table-wrap">
        <h2>Overworld species &amp; ranges</h2>
        <p class="muted">Click any species to solo its range on the map. Giant beaver (~) seeds only along walked river banks.</p>
        <table>
          <thead>
            <tr>
              <th>Species</th>
              <th>Group</th>
              <th>Habitats</th>
              <th>Herds / km²</th>
              <th>Roam range</th>
              <th>Group size</th>
              <th>Country km²</th>
              <th>Seeded herds</th>
              <th>Seeded animals</th>
            </tr>
          </thead>
          <tbody>
            {preview.kinds.map(k => (
              <tr
                key={k.id}
                class={enabledList?.length === 1 && enabledList[0] === k.id ? 'selected' : ''}
                style={{ cursor: 'pointer' }}
                onClick={() => soloIds([k.id], 'ranges')}
              >
                <td>
                  <span class="culture-swatch" style={{ background: colours[k.id] }} />
                  <strong>{k.name}</strong>
                  {k.riverBound ? ' ~' : ''}
                  <code>{k.id}</code>
                </td>
                <td>
                  <span class={k.group === 'hostile' ? 'chip failed' : 'chip approved'}>{k.group}</span>
                </td>
                <td>{habitatSummary(k.habitat)}</td>
                <td>{k.population.herdsPerKm2}</td>
                <td>{k.population.rangeMetres} m</td>
                <td>
                  {k.social.min === k.social.max ? k.social.min : `${k.social.min}–${k.social.max}`} ({k.social.shape})
                </td>
                <td>{Math.round(k.countryKm2).toLocaleString()}</td>
                <td>{k.seededHerds.toLocaleString()}</td>
                <td>{k.seededAnimals.toLocaleString()}</td>
              </tr>
            ))}
            {preview.birds.map(b => (
              <tr
                key={b.id}
                class={enabledList?.length === 1 && enabledList[0] === b.id ? 'selected' : ''}
                style={{ cursor: 'pointer' }}
                onClick={() => soloIds([b.id], 'ranges')}
              >
                <td>
                  <span class="culture-swatch" style={{ background: colours[b.id] }} />
                  <strong>{b.name}</strong>
                  <code>{b.id}</code>
                </td>
                <td>
                  <span class="chip">bird ({b.kind})</span>
                </td>
                <td>
                  {habitatSummary(b.habitat)}
                  {b.seaWithinMetres ? ` (≤${b.seaWithinMetres / 1000} km from sea)` : ''}
                </td>
                <td>–</td>
                <td>–</td>
                <td>
                  {b.flockMin}–{b.flockMax}
                </td>
                <td>{Math.round(b.countryKm2).toLocaleString()}</td>
                <td>–</td>
                <td>–</td>
              </tr>
            ))}
          </tbody>
        </table>
      </section>

      <section class="panel">
        <details>
          <summary>
            <strong>Underground &amp; special wildlife ({preview.underground.length} kinds)</strong> — caves, foul-sumps and ruins
          </summary>
          <p class="muted" style={{ margin: '8px 0' }}>
            These species live in caves (toggle <em>Cave mouths</em> above), foul-sumps, or ruins rather than overworld regions.
          </p>
          <div class="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Category</th>
                  <th>Species</th>
                  <th>Lives / Role</th>
                  <th>Group size</th>
                </tr>
              </thead>
              <tbody>
                {(['cave-hostile', 'cave-ambient', 'fog', 'ruin', 'other'] as const).flatMap(cat =>
                  undergroundByCategory(cat).map(u => (
                    <tr key={`${cat}:${u.id}`}>
                      <td>
                        <span class="chip">{cat}</span>
                      </td>
                      <td>
                        <span class="culture-swatch" style={{ background: u.colour }} />
                        <strong>{u.name}</strong> <code>{u.id}</code>
                      </td>
                      <td>{u.lives}</td>
                      <td>{u.groupMin === u.groupMax ? u.groupMin : `${u.groupMin}–${u.groupMax}`}</td>
                    </tr>
                  )),
                )}
              </tbody>
            </table>
          </div>
        </details>
      </section>
    </div>
  );
}
