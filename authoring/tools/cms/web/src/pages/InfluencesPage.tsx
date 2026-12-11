import { useEffect, useMemo, useRef, useState } from 'preact/hooks';
import { apiRequest } from '@asset-studio/plugin-kit';
import { influencesUrl } from '../router';
import { Empty, FactList, PageHeading } from '../host/ui';
import { hexRgb } from '../atlas/layers';
import { useSessionState } from '../host/kit';

/** A rule from the influences export (authoring/tools/golden-seed InfluenceExport, #11227). */
interface InfluenceRule {
  id: string;
  group: string;
  name: string;
  about: string;
  settings: Array<[string, string]>;
  layers: { weight?: string };
  footprintKm2?: number;
  weightedKm2?: number;
  kindKm2?: Record<string, number>;
  off?: {
    layers?: { elevation: string; moisture: string; temperature: string; biome: string };
    changedKm2?: number;
    changedInsideKm2?: number | null;
    meanChangeMetres?: number;
    mostRaisedMetres?: number;
    mostLoweredMetres?: number;
    biomeChangedKm2?: number;
    meanMoistureChange?: number;
    error?: string;
    seconds?: number;
  };
}

interface InfluenceManifest {
  world: {
    seed: number;
    size: number;
    radius: number;
    generatorVersion: number;
    fingerprint: string;
    design: string | null;
    proposal?: boolean;
    waterLevel: number;
    biomes: string[];
    biomeColours: string[];
    rockKinds: Array<{ name: string; colour: string; typicalHardness: number; bedMetres: number; bedContrast: number; soluble: boolean }>;
  };
  pixels: number;
  metresPerPixel: number;
  base: Record<'elevation' | 'moisture' | 'temperature' | 'hardness' | 'solubility' | 'biome' | 'water' | 'rock', string> & { canyonCountry?: string };
  canyons?: { file?: string; sources?: CanyonSourceSummary[] };
  /** The ancient tower peaks' crowns (#11255): where #11254's tower interiors stand, in world metres. */
  ancientTowers?: AncientTowerCrown[];
  changedMetres: number;
  rules: InfluenceRule[];
  exportedAt: string;
  source: { commit: string | null };
  seconds: number;
}

interface InfluenceOverview {
  available: boolean;
  command: string;
  export?: string;
  exports?: string[];
  manifest?: InfluenceManifest;
  mediaBase?: string;
  drift?: { commitsSince: number | null; generatorCommitsSince: number | null; dirtyNow: boolean } | null;
}

interface Base {
  elevation: Float32Array;
  moisture: Float32Array;
  temperature: Float32Array;
  hardness: Float32Array;
  solubility: Float32Array;
  biome: Uint8Array;
  water: Uint8Array;
  rock: Uint8Array;
  country: Uint8Array | null;
  shade: Float32Array;
}

/** A canyon source (natural, ruin) with its setting and what it places on the golden seed. */
interface CanyonSourceSummary {
  source: string;
  name: string;
  built: boolean;
  strength: number;
  about: string;
  placed: number;
  side: number;
  lengthKm: number;
  deepestMetres: number;
  census: Array<{ region: string; canyons: number; lengthKm: number; deepestMetres: number; meanDepthMetres: number }>;
  /** The ruin source's buried cities (#11248): each centre, radius, depth and burial cover in world metres. */
  cities?: BuriedCity[];
}

/** An ancient tower peak's crown (#11255): the summit over a buried ancient tower. */
interface AncientTowerCrown {
  index: number;
  name: string;
  x: number;
  z: number;
  elevation: number;
  baseRadiusMetres: number;
}

/** A buried Ancient city a ruin canyon network belongs to (#11248). */
interface BuriedCity {
  id: number;
  x: number;
  z: number;
  radiusMetres: number;
  depthMetres: number;
  coverMetres: number;
  loweredMetres: number;
  pinned: boolean;
  region: string;
  /** Landmarks by kind inside the city and in the ring about it, per 100 km² (the game's world only). */
  landmarks?: { inside?: Record<string, { count: number; per100km2: number }>; ring?: Record<string, { count: number; per100km2: number }> };
}

/** A canyon a source places: its centreline as [x, z, depth] points in world metres. */
interface CanyonLine {
  source: string;
  reach: number;
  side: boolean;
  region: string;
  lengthMetres: number;
  deepestMetres: number;
  meanDepthMetres: number;
  rock: string;
  points: Array<[number, number, number]>;
}

/** One rule's loaded layers: where it acts, and the world with it switched off (as differences to the world as it is). */
interface RuleLayers {
  weight?: Uint8Array;
  dElevation?: Float32Array;
  dMoisture?: Float32Array;
  biomeOff?: Uint8Array;
}

type BaseView = 'relief' | 'rock' | 'hardness' | 'solubility' | 'moisture' | 'biome' | 'country';
type RuleView = 'weight' | 'height' | 'moisture' | 'biome';
const BASE_VIEWS: Array<[BaseView, string]> = [
  ['relief', 'Relief'],
  ['rock', 'Rock kinds'],
  ['hardness', 'Rock hardness'],
  ['solubility', 'Limestone (solubility)'],
  ['moisture', 'Moisture'],
  ['biome', 'Biomes'],
  ['country', 'Canyon country'],
];
/** The canyon rule's conditions, as the export's bits (CanyonCondition). */
const CONDITIONS: Array<[number, string]> = [
  [1, 'layered rock'],
  [2, 'dry'],
  [4, 'high'],
  [8, 'in canyon country'],
];
const ALL_CONDITIONS = 15;
const RULE_VIEWS: Array<[RuleView, string, string]> = [
  ['weight', 'Where it acts', 'Its weight at each place, 0 to 1, over the relief.'],
  ['height', 'Height it makes', 'How much higher (red) or lower (blue) the ground stands with the rule than without it.'],
  ['moisture', 'Moisture it makes', 'How much wetter (teal) or drier (brown) the ground is with the rule than without it.'],
  ['biome', 'Biome without it', 'The biomes the world would have without the rule; where they differ from today the place is outlined bright.'],
];
const SEA = 1;
const LAKE = 2;
const RIVER = 3;
/** A trace lists a rule where it weighs at least this, or changes the ground or moisture this much. */
const TRACE_WEIGHT = 0.02;
const TRACE_METRES = 1;
const TRACE_MOISTURE = 0.01;

async function fetchBytes(url: string): Promise<ArrayBuffer> {
  const response = await fetch(url);
  if (!response.ok) throw new Error(`${url}: ${response.status}`);
  return response.arrayBuffer();
}

function hillshade(elevation: Float32Array, pixels: number, metresPerPixel: number): Float32Array {
  const shade = new Float32Array(elevation.length);
  const exaggeration = 6;
  for (let z = 0; z < pixels; z++)
    for (let x = 0; x < pixels; x++) {
      const i = z * pixels + x;
      const e = elevation[z * pixels + Math.min(pixels - 1, x + 1)] - elevation[z * pixels + Math.max(0, x - 1)];
      const s = elevation[Math.min(pixels - 1, z + 1) * pixels + x] - elevation[Math.max(0, z - 1) * pixels + x];
      const nx = (-e * exaggeration) / (2 * metresPerPixel);
      const nz = (-s * exaggeration) / (2 * metresPerPixel);
      const length = Math.hypot(nx, 1, nz);
      // Light from the north-west.
      shade[i] = Math.max(0, (nx * -0.6 + 1 * 0.7 + nz * -0.6) / length / 1.06);
    }
  return shade;
}

function diverging(t: number, low: [number, number, number], high: [number, number, number]): [number, number, number] {
  const mid: [number, number, number] = [236, 232, 224];
  const u = Math.max(-1, Math.min(1, t));
  const to = u < 0 ? low : high;
  const a = Math.abs(u);
  return [mid[0] + (to[0] - mid[0]) * a, mid[1] + (to[1] - mid[1]) * a, mid[2] + (to[2] - mid[2]) * a];
}

function sequential(t: number, stops: Array<[number, number, number]>): [number, number, number] {
  const x = Math.max(0, Math.min(0.9999, t)) * (stops.length - 1);
  const k = Math.floor(x);
  const f = x - k;
  return [0, 1, 2].map(c => stops[k][c] + (stops[k + 1][c] - stops[k][c]) * f) as [number, number, number];
}

/** The largest magnitude of a field over land, at the 99th percentile, so one outlier doesn't wash the ramp out. */
function spread(field: Float32Array, water: Uint8Array, floor: number): number {
  const values: number[] = [];
  for (let i = 0; i < field.length; i += 3) if (water[i] !== SEA) values.push(Math.abs(field[i]));
  values.sort((a, b) => a - b);
  return Math.max(floor, values[Math.floor(values.length * 0.99)] ?? floor);
}

interface Selection {
  x0: number;
  z0: number;
  x1: number;
  z1: number;
}

export function InfluencesPage() {
  const [exportName, setExportName] = useSessionState<string>('influences:export', 'influences');
  const [overview, setOverview] = useState<InfluenceOverview | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [base, setBase] = useState<Base | null>(null);
  const [layers, setLayers] = useState<Record<string, RuleLayers>>({});
  const [loaded, setLoaded] = useState(0);
  const [ruleId, setRuleId] = useSessionState<string | null>('influences:rule', null);
  const [baseView, setBaseView] = useSessionState<BaseView>('influences:base', 'relief');
  const [ruleView, setRuleView] = useSessionState<RuleView>('influences:view', 'weight');
  const [selection, setSelection] = useState<Selection | null>(null);
  const [canyons, setCanyons] = useState<CanyonLine[]>([]);
  const [hiddenSources, setHiddenSources] = useSessionState<string[]>('influences:hidden-canyon-sources', []);
  const canvas = useRef<HTMLCanvasElement>(null);
  const drag = useRef<{ x: number; z: number } | null>(null);

  const manifest = overview?.manifest;
  const media = overview?.mediaBase ?? '';
  const rule = manifest?.rules.find(r => r.id === ruleId) ?? null;

  useEffect(() => {
    setBase(null);
    setLayers({});
    setLoaded(0);
    apiRequest<InfluenceOverview>(`/api/golden/influences?export=${encodeURIComponent(exportName)}`)
      .then(setOverview)
      .catch(e => setError(String(e)));
  }, [exportName]);

  // The world as it is.
  useEffect(() => {
    if (!manifest) return;
    const files = manifest.base;
    Promise.all([
      fetchBytes(media + files.elevation),
      fetchBytes(media + files.moisture),
      fetchBytes(media + files.temperature),
      fetchBytes(media + files.hardness),
      fetchBytes(media + files.solubility),
      fetchBytes(media + files.biome),
      fetchBytes(media + files.water),
      fetchBytes(media + files.rock),
      files.canyonCountry ? fetchBytes(media + files.canyonCountry) : Promise.resolve(null),
    ])
      .then(([elevation, moisture, temperature, hardness, solubility, biome, water, rock, country]) => {
        const e = new Float32Array(elevation);
        setBase({
          elevation: e,
          moisture: new Float32Array(moisture),
          temperature: new Float32Array(temperature),
          hardness: new Float32Array(hardness),
          solubility: new Float32Array(solubility),
          biome: new Uint8Array(biome),
          water: new Uint8Array(water),
          rock: new Uint8Array(rock as ArrayBuffer),
          country: country ? new Uint8Array(country) : null,
          shade: hillshade(e, manifest.pixels, manifest.metresPerPixel),
        });
      })
      .catch(e => setError(String(e)));
  }, [manifest, media]);

  // The canyons each source places.
  useEffect(() => {
    setCanyons([]);
    const file = manifest?.canyons?.file;
    if (!file) return;
    fetch(media + file)
      .then(response => (response.ok ? response.json() : { canyons: [] }))
      .then((data: { canyons: CanyonLine[] }) => setCanyons(data.canyons))
      .catch(e => setError(String(e)));
  }, [manifest, media]);

  // Every rule's layers, the selected one first, so a trace can read them all.
  useEffect(() => {
    if (!manifest) return;
    let cancelled = false;
    const order = [...manifest.rules].sort((a, b) => (a.id === ruleId ? -1 : b.id === ruleId ? 1 : 0));
    (async () => {
      for (const r of order) {
        if (cancelled) return;
        if (layers[r.id]) continue;
        const next: RuleLayers = {};
        if (r.layers.weight) next.weight = new Uint8Array(await fetchBytes(media + r.layers.weight));
        const off = r.off?.layers;
        if (off) {
          next.dElevation = new Float32Array(await fetchBytes(media + off.elevation));
          next.dMoisture = new Float32Array(await fetchBytes(media + off.moisture));
          next.biomeOff = new Uint8Array(await fetchBytes(media + off.biome));
        }
        if (cancelled) return;
        setLayers(current => ({ ...current, [r.id]: next }));
        setLoaded(count => count + 1);
      }
    })().catch(e => setError(String(e)));
    return () => {
      cancelled = true;
    };
  }, [manifest, media]);

  // Paint.
  useEffect(() => {
    if (!manifest || !base || !canvas.current) return;
    const { pixels } = manifest;
    const context = canvas.current.getContext('2d')!;
    const image = context.createImageData(pixels, pixels);
    const biomeColours = manifest.world.biomeColours.map(hexRgb);
    const rockColours = manifest.world.rockKinds.map(kind => hexRgb(kind.colour));
    const sea: [number, number, number] = [44, 85, 96];
    const fresh: [number, number, number] = [51, 95, 116];
    const shown = rule ? layers[rule.id] : undefined;
    const heightSpread = shown?.dElevation ? spread(shown.dElevation, base.water, 20) : 1;
    const moistureSpread = shown?.dMoisture ? spread(shown.dMoisture, base.water, 0.02) : 1;
    for (let i = 0; i < pixels * pixels; i++) {
      const shade = 0.45 + 0.75 * base.shade[i];
      let colour: [number, number, number];
      const water = base.water[i];
      if (water === SEA) colour = sea;
      else if (water === LAKE || water === RIVER) colour = fresh;
      else if (!rule) {
        switch (baseView) {
          case 'rock':
            colour = rockColours[base.rock[i]] ?? [128, 128, 128];
            break;
          case 'hardness':
            colour = sequential(base.hardness[i], [[43, 51, 44], [111, 106, 98], [216, 210, 196]]);
            break;
          case 'solubility':
            colour = sequential(base.solubility[i], [[29, 36, 32], [49, 79, 78], [73, 168, 154], [242, 207, 102], [255, 130, 92]]);
            break;
          case 'moisture':
            colour = sequential(base.moisture[i], [[201, 166, 107], [217, 213, 156], [111, 174, 122], [44, 127, 138], [29, 63, 110]]);
            break;
          case 'country': {
            const met = base.country?.[i] ?? 0;
            const count = CONDITIONS.filter(([bit]) => met & bit).length;
            colour = met === ALL_CONDITIONS ? [232, 140, 60] : sequential(count / 4, [[70, 74, 70], [120, 118, 108], [176, 164, 132], [214, 190, 140]]);
            break;
          }
          default:
            colour = biomeColours[base.biome[i]] ?? [128, 128, 128];
        }
      } else {
        const grey: [number, number, number] = [150, 148, 140];
        if (ruleView === 'weight') {
          const w = (shown?.weight?.[i] ?? 0) / 255;
          colour = [grey[0] + (255 - grey[0]) * w, grey[1] + (140 - grey[1]) * w, grey[2] + (40 - grey[2]) * w];
        } else if (ruleView === 'height' && shown?.dElevation) {
          // The rule's effect is the world with it less the world without it: the negative of the switched-off difference.
          colour = diverging(-shown.dElevation[i] / heightSpread, [59, 76, 192], [180, 4, 38]);
        } else if (ruleView === 'moisture' && shown?.dMoisture) {
          colour = diverging(-shown.dMoisture[i] / moistureSpread, [166, 116, 52], [24, 128, 138]);
        } else if (ruleView === 'biome' && shown?.biomeOff) {
          const off = shown.biomeOff[i];
          colour = biomeColours[off] ?? grey;
          if (off !== base.biome[i]) colour = [Math.min(255, colour[0] + 70), Math.min(255, colour[1] + 70), Math.min(255, colour[2] + 70)];
        } else colour = grey;
      }
      const k = i * 4;
      const lit = ruleView === 'height' || ruleView === 'moisture' ? 0.35 + 0.65 * shade : shade;
      image.data[k] = Math.min(255, colour[0] * lit);
      image.data[k + 1] = Math.min(255, colour[1] * lit);
      image.data[k + 2] = Math.min(255, colour[2] * lit);
      image.data[k + 3] = 255;
    }
    context.putImageData(image, 0, 0);
    if (canyons.length) {
      const radius = manifest.world.radius;
      const scale = pixels / (radius * 2);
      context.lineCap = 'round';
      for (const canyon of canyons) {
        if (hiddenSources.includes(canyon.source)) continue;
        for (let k = 1; k < canyon.points.length; k++) {
          const [ax, az, ad] = canyon.points[k - 1];
          const [bx, bz, bd] = canyon.points[k];
          const depth = (ad + bd) / 2;
          // Ruin canyons (#11248) in their own hues, so the two sources read apart.
          const c =
            canyon.source === 'Ruin'
              ? sequential(Math.min(1, depth / 180), [[190, 240, 255], [120, 150, 255], [150, 40, 200]])
              : sequential(Math.min(1, depth / 300), [[255, 236, 140], [255, 150, 60], [200, 30, 40]]);
          context.strokeStyle = `rgb(${c[0]}, ${c[1]}, ${c[2]})`;
          context.lineWidth = canyon.side ? 1 : 1.8;
          context.beginPath();
          context.moveTo((ax + radius) * scale, (az + radius) * scale);
          context.lineTo((bx + radius) * scale, (bz + radius) * scale);
          context.stroke();
        }
      }
      // Each buried city's reach, ringed.
      for (const source of manifest.canyons?.sources ?? []) {
        if (hiddenSources.includes(source.source)) continue;
        for (const city of source.cities ?? []) {
          context.strokeStyle = 'rgba(200, 160, 255, 0.9)';
          context.lineWidth = 1;
          context.beginPath();
          context.arc((city.x + radius) * scale, (city.z + radius) * scale, Math.max(4, city.radiusMetres * scale), 0, Math.PI * 2);
          context.stroke();
        }
      }
    }
    // The ancient tower peaks' crowns (#11255), as gold triangles numbered in design order.
    if (manifest.ancientTowers?.length) {
      const radius = manifest.world.radius;
      const scale = pixels / (radius * 2);
      for (const crown of manifest.ancientTowers) {
        const x = (crown.x + radius) * scale;
        const z = (crown.z + radius) * scale;
        context.fillStyle = '#ffc828';
        context.strokeStyle = 'rgba(40, 30, 0, 0.9)';
        context.lineWidth = 1;
        context.beginPath();
        context.moveTo(x, z - 6);
        context.lineTo(x - 5, z + 4);
        context.lineTo(x + 5, z + 4);
        context.closePath();
        context.fill();
        context.stroke();
      }
    }
    if (selection) {
      context.strokeStyle = '#ffe08a';
      context.lineWidth = 1.5;
      const w = Math.max(3, selection.x1 - selection.x0 + 1);
      const h = Math.max(3, selection.z1 - selection.z0 + 1);
      context.strokeRect(selection.x0 - (w === 3 ? 1 : 0) + 0.5, selection.z0 - (h === 3 ? 1 : 0) + 0.5, w, h);
    }
  }, [manifest, base, rule, layers, baseView, ruleView, selection, canyons, hiddenSources]);

  const pixelAt = (event: PointerEvent) => {
    const box = canvas.current!.getBoundingClientRect();
    const pixels = manifest!.pixels;
    return {
      x: Math.max(0, Math.min(pixels - 1, Math.floor(((event.clientX - box.left) / box.width) * pixels))),
      z: Math.max(0, Math.min(pixels - 1, Math.floor(((event.clientY - box.top) / box.height) * pixels))),
    };
  };

  const trace = useMemo(() => (manifest && base && selection ? traceSelection(manifest, base, layers, selection) : null), [manifest, base, layers, selection]);

  if (error) return <Empty>{error}</Empty>;
  if (!overview) return <p class="muted">Loading influences…</p>;
  if (!overview.available || !manifest)
    return (
      <>
        <PageHeading title="Terrain influences" intro="Which rules shape the golden world, at what settings, and what each one changes." />
        <Empty>
          No influences export yet. Run <code>{overview.command}</code> from the repository root (about a minute).
        </Empty>
      </>
    );

  const groups = [...new Set(manifest.rules.map(r => r.group))];
  const radius = manifest.world.radius;
  const metres = manifest.metresPerPixel;
  return (
    <>
      <PageHeading
        title="Terrain influences"
        intro={
          <>
            Every rule that decides where the golden world's terrain does what, at the settings it runs with. Pick a rule to see where it acts and what it
            changes: each rule that can be switched off was generated again without it. Click the map to trace a place, or drag to trace an area.
          </>
        }
      />
      {(overview.exports?.length ?? 0) > 1 ? (
        <p class="cave-3d-controls">
          <label>
            Export{' '}
            <select value={exportName} onChange={event => setExportName((event.currentTarget as HTMLSelectElement).value)}>
              {overview.exports!.map(name => (
                <option key={name} value={name}>
                  {name === 'influences' ? "The game's design" : `Proposal: ${name.replace(/^influences-/, '')}`}
                </option>
              ))}
            </select>
          </label>
          {manifest.world.proposal ? <span class="warning-text">A proposed design, not the game's: compare it with the game's design before it is adopted.</span> : null}
        </p>
      ) : null}
      <p class="muted">
        Seed {manifest.world.seed} at {(manifest.world.size / 1000).toFixed(0)} km, design {manifest.world.design ?? 'none'}, generator v
        {manifest.world.generatorVersion}, map {manifest.world.fingerprint}; exported {manifest.exportedAt} in {manifest.seconds} s
        {overview.drift?.generatorCommitsSince ? ` · ${overview.drift.generatorCommitsSince} generator commits since: rerun ${overview.command}` : ''}.
        {loaded < manifest.rules.length ? ` Loading rule layers ${loaded}/${manifest.rules.length}…` : ''}
      </p>
      <div class="atlas-body">
        <aside class="atlas-controls panel influence-rules">
          <button type="button" class={!rule ? 'primary' : ''} onClick={() => setRuleId(null)}>
            The world as it is
          </button>
          {groups.map(group => (
            <div key={group}>
              <h3>{group}</h3>
              {manifest.rules
                .filter(r => r.group === group)
                .map(r => (
                  <button key={r.id} type="button" class={`influence-rule${r.id === ruleId ? ' primary' : ''}`} onClick={() => setRuleId(r.id)} title={r.about}>
                    <span>{r.name}</span>
                    <small>{r.off?.layers ? `${r.off.changedKm2?.toLocaleString()} km²` : r.off?.error ? 'fixed' : r.layers.weight ? 'footprint' : 'settings'}</small>
                  </button>
                ))}
            </div>
          ))}
        </aside>
        <div class="atlas-main">
          <div class="cave-3d-controls">
            {rule ? (
              RULE_VIEWS.filter(([view]) => view === 'weight' ? !!rule.layers.weight : !!rule.off?.layers).map(([view, label, about]) => (
                <label key={view} title={about}>
                  <input type="radio" name="rule-view" checked={ruleView === view} onChange={() => setRuleView(view)} /> {label}
                </label>
              ))
            ) : (
              BASE_VIEWS.map(([view, label]) => (
                <label key={view}>
                  <input type="radio" name="base-view" checked={baseView === view} onChange={() => setBaseView(view)} /> {label}
                </label>
              ))
            )}
          </div>
          {manifest.canyons?.sources?.length ? (
            <p class="cave-3d-controls">
              Canyons (natural yellow shallow to red 300 m+; ruin pale blue to violet 180 m+, cities ringed):
              {manifest.canyons.sources.map(source => (
                <label key={source.source} title={source.about}>
                  <input
                    type="checkbox"
                    disabled={!source.placed}
                    checked={!!source.placed && !hiddenSources.includes(source.source)}
                    onChange={() =>
                      setHiddenSources(hiddenSources.includes(source.source) ? hiddenSources.filter(s => s !== source.source) : [...hiddenSources, source.source])
                    }
                  />{' '}
                  {source.name} {source.built ? `(${source.placed}, strength ${source.strength})` : '(not built)'}
                </label>
              ))}
            </p>
          ) : null}
          <div class="influence-map">
            <canvas
              ref={canvas}
              width={manifest.pixels}
              height={manifest.pixels}
              onPointerDown={event => {
                drag.current = pixelAt(event);
                (event.currentTarget as HTMLCanvasElement).setPointerCapture(event.pointerId);
              }}
              onPointerMove={event => {
                if (!drag.current || !(event.buttons & 1)) return;
                const at = pixelAt(event);
                setSelection({ x0: Math.min(drag.current.x, at.x), z0: Math.min(drag.current.z, at.z), x1: Math.max(drag.current.x, at.x), z1: Math.max(drag.current.z, at.z) });
              }}
              onPointerUp={event => {
                if (!drag.current) return;
                const at = pixelAt(event);
                setSelection({ x0: Math.min(drag.current.x, at.x), z0: Math.min(drag.current.z, at.z), x1: Math.max(drag.current.x, at.x), z1: Math.max(drag.current.z, at.z) });
                drag.current = null;
              }}
            />
          </div>
          {rule ? <RulePanel rule={rule} changedMetres={manifest.changedMetres} /> : <WorldPanel manifest={manifest} />}
          {rule?.id.startsWith('canyon:') ? (
            <CanyonCensus source={manifest.canyons?.sources?.find(source => `canyon:${source.source.toLowerCase()}` === rule.id)} />
          ) : null}
          {!rule || rule.id.startsWith('peak:') ? <AncientTowerTable crowns={manifest.ancientTowers ?? []} /> : null}
          {trace && selection ? (
            <TracePanel
              trace={trace}
              where={
                selection.x0 === selection.x1 && selection.z0 === selection.z1
                  ? `the place at ${Math.round(-radius + (selection.x0 + 0.5) * metres)}, ${Math.round(-radius + (selection.z0 + 0.5) * metres)}`
                  : `an area ${(((selection.x1 - selection.x0 + 1) * metres) / 1000).toFixed(0)} × ${(((selection.z1 - selection.z0 + 1) * metres) / 1000).toFixed(0)} km`
              }
              manifest={manifest}
              onPick={setRuleId}
            />
          ) : null}
        </div>
      </div>
    </>
  );
}

/** The ancient tower peaks' crowns (#11255), drawn on the map as gold triangles: where #11254's tower interiors stand. */
function AncientTowerTable({ crowns }: { crowns: AncientTowerCrown[] }) {
  if (!crowns.length) return null;
  return (
    <>
      <h3>Ancient tower peaks</h3>
      <p class="muted">Each crown is the summit the generator made for a tower peak (gold triangles on the map): the buried tower's exposed top.</p>
      <table>
        <thead>
          <tr>
            <th>#</th>
            <th>Tower</th>
            <th>Crown (x, z)</th>
            <th>Ground at the crown</th>
            <th>Base radius</th>
          </tr>
        </thead>
        <tbody>
          {crowns.map(crown => (
            <tr key={crown.index}>
              <td>{crown.index + 1}</td>
              <td>{crown.name}</td>
              <td>
                {crown.x}, {crown.z}
              </td>
              <td>{crown.elevation} m</td>
              <td>{(crown.baseRadiusMetres / 1000).toFixed(1)} km</td>
            </tr>
          ))}
        </tbody>
      </table>
    </>
  );
}

function WorldPanel({ manifest }: { manifest: InfluenceManifest }) {
  const rock = manifest.rules.find(r => r.id === 'rock');
  return (
    <section class="panel">
      <h2>Rock kinds</h2>
      <p class="muted">One rock model (#11227): limestone where soluble; otherwise crystalline, sandstone or shale by hardness. Each kind carries its bedding.</p>
      <table>
        <thead>
          <tr>
            <th>Kind</th>
            <th>Land</th>
            <th>Typical hardness</th>
            <th>Beds</th>
          </tr>
        </thead>
        <tbody>
          {manifest.world.rockKinds.map(kind => (
            <tr key={kind.name}>
              <td>
                <i class="swatch" style={{ background: kind.colour }} /> {kind.name}
                {kind.soluble ? ' (soluble)' : ''}
              </td>
              <td>{rock?.kindKm2?.[kind.name]?.toLocaleString() ?? '–'} km²</td>
              <td>{kind.typicalHardness}</td>
              <td>{kind.bedMetres > 0 ? `${kind.bedMetres} m, contrast ${kind.bedContrast}` : 'massive'}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}

function RulePanel({ rule, changedMetres }: { rule: InfluenceRule; changedMetres: number }) {
  const off = rule.off;
  return (
    <section class="panel">
      <div class="section-heading">
        <h2>{rule.name}</h2>
        <code>{rule.id}</code>
      </div>
      <p>{rule.about}</p>
      <table>
        <tbody>
          {rule.settings.map(([key, value]) => (
            <tr key={key}>
              <th>{key}</th>
              <td>{value}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <FactList
        facts={{
          'Footprint (weight ≥ 5%)': rule.footprintKm2 !== undefined ? `${rule.footprintKm2.toLocaleString()} km²` : undefined,
          'Weighted area': rule.weightedKm2 !== undefined ? `${rule.weightedKm2.toLocaleString()} km²` : undefined,
          'Switched off': off?.error ? `can't be: ${off.error}` : off?.layers ? 'regenerated without it' : 'not switchable; listed for its settings',
          [`Ground moved ≥ ${changedMetres} m without it`]: off?.changedKm2 !== undefined ? `${off.changedKm2.toLocaleString()} km²` : undefined,
          '… of which inside its footprint': off?.changedInsideKm2 != null ? `${off.changedInsideKm2.toLocaleString()} km²` : undefined,
          'Mean move there': off?.meanChangeMetres !== undefined ? `${off.meanChangeMetres} m` : undefined,
          'Most raised / lowered without it': off?.mostRaisedMetres !== undefined ? `+${off.mostRaisedMetres} m / ${off.mostLoweredMetres} m` : undefined,
          'Biome changed': off?.biomeChangedKm2 !== undefined ? `${off.biomeChangedKm2.toLocaleString()} km²` : undefined,
          'Mean moisture change': off?.meanMoistureChange,
        }}
      />
      {off?.changedInsideKm2 != null && off.changedKm2 && off.changedInsideKm2 < off.changedKm2 * 0.5 ? (
        <p class="muted">
          Most of the change lies outside the rule's footprint: without it erosion routes some rivers differently, and the valleys they cut move with them.
        </p>
      ) : null}
    </section>
  );
}

interface TraceRow {
  rule: InfluenceRule;
  weight: number | null;
  height: number | null;
  moisture: number | null;
  biomeOff: string | null;
}

interface Trace {
  facts: Record<string, string>;
  rows: TraceRow[];
}

function traceSelection(manifest: InfluenceManifest, base: Base, layers: Record<string, RuleLayers>, s: Selection): Trace {
  const pixels = manifest.pixels;
  const cells: number[] = [];
  for (let z = s.z0; z <= s.z1; z++) for (let x = s.x0; x <= s.x1; x++) if (base.water[z * pixels + x] !== SEA) cells.push(z * pixels + x);
  if (!cells.length) for (let z = s.z0; z <= s.z1; z++) for (let x = s.x0; x <= s.x1; x++) cells.push(z * pixels + x);
  const mean = (field: ArrayLike<number>, scale = 1) => cells.reduce((sum, i) => sum + field[i] * scale, 0) / cells.length;
  const mode = (field: Uint8Array) => {
    const counts = new Map<number, number>();
    for (const i of cells) counts.set(field[i], (counts.get(field[i]) ?? 0) + 1);
    return [...counts.entries()].sort((a, b) => b[1] - a[1])[0][0];
  };
  const kinds = manifest.world.rockKinds;
  const facts: Record<string, string> = {
    Elevation: `${mean(base.elevation).toFixed(0)} m`,
    Biome: manifest.world.biomes[mode(base.biome)],
    Rock: kinds[mode(base.rock)]?.name ?? '?',
    Hardness: mean(base.hardness).toFixed(2),
    Solubility: mean(base.solubility).toFixed(2),
    Moisture: mean(base.moisture).toFixed(2),
    Temperature: mean(base.temperature).toFixed(2),
  };
  if (base.country) {
    const met = mode(base.country);
    facts['Canyon rule'] =
      met === ALL_CONDITIONS
        ? 'every condition met'
        : `missing ${CONDITIONS.filter(([bit]) => !(met & bit))
            .map(([, name]) => name)
            .join(', ')}`;
  }
  const rows: TraceRow[] = [];
  for (const rule of manifest.rules) {
    const l = layers[rule.id];
    if (!l) continue;
    const weight = l.weight ? mean(l.weight, 1 / 255) : null;
    const height = l.dElevation ? -mean(l.dElevation) : null;
    const moisture = l.dMoisture ? -mean(l.dMoisture) : null;
    let biomeOff: string | null = null;
    if (l.biomeOff) {
      const off = mode(l.biomeOff);
      if (off !== mode(base.biome)) biomeOff = manifest.world.biomes[off];
    }
    if ((weight ?? 0) >= TRACE_WEIGHT || Math.abs(height ?? 0) >= TRACE_METRES || Math.abs(moisture ?? 0) >= TRACE_MOISTURE || biomeOff)
      rows.push({ rule, weight, height, moisture, biomeOff });
  }
  rows.sort((a, b) => Math.abs(b.height ?? 0) - Math.abs(a.height ?? 0) || (b.weight ?? 0) - (a.weight ?? 0));
  return { facts, rows };
}

function CanyonCensus({ source }: { source: CanyonSourceSummary | undefined }) {
  if (!source) return null;
  if (!source.built)
    return (
      <section class="panel">
        <h2>{source.name}</h2>
        <p class="muted">Not built: it waits on the board. It will be its own source with its own strength (now {source.strength}), seen and switched apart from the others.</p>
      </section>
    );
  return (
    <section class="panel">
      <h2>Where {source.name.toLowerCase()} go</h2>
      <p class="muted">
        {source.placed} canyon reaches ({source.side} side canyons), {source.lengthKm} km in all, the deepest {source.deepestMetres} m, at strength {source.strength}. A
        canyon follows its river across confluences, so a long one is several reaches. Its region is the design area weighing most over its middle, else its biome.
      </p>
      <table>
        <thead>
          <tr>
            <th>Region</th>
            <th>Reaches</th>
            <th>Length</th>
            <th>Deepest</th>
            <th>Mean depth</th>
          </tr>
        </thead>
        <tbody>
          {source.census.map(row => (
            <tr key={row.region}>
              <td>{row.region}</td>
              <td>{row.canyons}</td>
              <td>{row.lengthKm} km</td>
              <td>{row.deepestMetres} m</td>
              <td>{row.meanDepthMetres} m</td>
            </tr>
          ))}
        </tbody>
      </table>
      {source.cities?.length ? (
        <>
          <h3>Buried cities</h3>
          <p class="muted">
            Each stands on a river in raised, level country. Its river is lowered to its floor and leaves by a gorge; dry fissures radiate from its pit, half-filled.
            Depth is at the centre; cover is the fill over its old ground.
          </p>
          <table>
            <thead>
              <tr>
                <th>City</th>
                <th>Region</th>
                <th>Where</th>
                <th>Radius</th>
                <th>Depth</th>
                <th>Cover</th>
                <th>River lowered</th>
                <th>Ruins per 100 km² (city / ring)</th>
                <th>Dungeon entrances per 100 km² (city / ring)</th>
              </tr>
            </thead>
            <tbody>
              {source.cities.map(city => (
                <tr key={city.id}>
                  <td>
                    {city.id}
                    {city.pinned ? ' (pinned)' : ''}
                  </td>
                  <td>{city.region}</td>
                  <td>
                    {city.x}, {city.z}
                  </td>
                  <td>{city.radiusMetres} m</td>
                  <td>{city.depthMetres} m</td>
                  <td>{city.coverMetres} m</td>
                  <td>{city.loweredMetres} m</td>
                  <td>
                    {city.landmarks?.inside?.Ruin?.per100km2 ?? 0} / {city.landmarks?.ring?.Ruin?.per100km2 ?? 0}
                  </td>
                  <td>
                    {city.landmarks?.inside?.DungeonEntrance?.per100km2 ?? 0} / {city.landmarks?.ring?.DungeonEntrance?.per100km2 ?? 0}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </>
      ) : null}
    </section>
  );
}

function TracePanel({ trace, where, manifest, onPick }: { trace: Trace; where: string; manifest: InfluenceManifest; onPick: (id: string) => void }) {
  return (
    <section class="panel">
      <h2>What shaped {where}</h2>
      <FactList facts={trace.facts} />
      <table>
        <thead>
          <tr>
            <th>Rule</th>
            <th>Weight here</th>
            <th>Height it makes</th>
            <th>Moisture it makes</th>
            <th>Biome without it</th>
          </tr>
        </thead>
        <tbody>
          {trace.rows.map(row => (
            <tr key={row.rule.id}>
              <td>
                <a
                  href={influencesUrl()}
                  onClick={event => {
                    event.preventDefault();
                    onPick(row.rule.id);
                  }}
                >
                  {row.rule.name}
                </a>{' '}
                <small class="muted">{row.rule.group}</small>
              </td>
              <td>{row.weight === null ? '–' : `${Math.round(row.weight * 100)}%`}</td>
              <td>{row.height === null ? '–' : `${row.height >= 0 ? '+' : ''}${row.height.toFixed(0)} m`}</td>
              <td>{row.moisture === null ? '–' : `${row.moisture >= 0 ? '+' : ''}${row.moisture.toFixed(3)}`}</td>
              <td>{row.biomeOff ?? (row.height === null ? '–' : 'same')}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <p class="muted">
        Height and moisture are the world with the rule less the world generated without it ({manifest.changedMetres} m is counted as a change on a rule's own
        page). Rules listed only for their settings have no row unless they have a footprint here.
      </p>
    </section>
  );
}
