import { useEffect, useState } from 'preact/hooks';
import { apiRequest, runStudioToolJob, studioRequest } from '@asset-studio/plugin-kit';
import { globeUrl } from '../router';
import { followStudioJob, go } from '../host/kit';
import { Empty, FactList, PageHeading } from '../host/ui';
import { useSessionState } from '../host/kit';

type Source = 'tracked' | 'working';

interface GlobeDesign {
  source: Source;
  name: string;
  path: string;
  modified: number;
  title?: string;
  seed?: number;
  radiusKm?: number;
  width?: number;
  error?: string;
}

interface GlobeRun {
  folder: string;
  name: string;
  seed: number;
  design: string;
  radiusKm: number;
  freedom?: number;
  width: number;
  height: number;
  created: string;
  modified: number;
  base: string;
  pictures: string[];
  hasStats: boolean;
  detail?: { Width: number; Height: number; Heights: string } | null;
  stats?: string;
}

interface GlobeOverview {
  command: string;
  limits: Record<'seed' | 'radius' | 'width' | 'random', [number, number]>;
  detailWidths: number[];
  defaults: { radius: number; width: number };
  /** Studio's tool job that runs a sketch (asset-studio.json `toolJobs`). */
  toolJob: string;
  trackedFolder: string;
  workingFolder: string;
  outputFolder: string;
  designs: GlobeDesign[];
  runs: GlobeRun[];
}

/** A sketch as the service plans it: the tool job's arguments and the folder the run writes. */
interface GlobePlan {
  tool: string;
  args: Record<string, unknown>;
  folder: string;
  command: string;
}

/** Studio's tool jobs (`/tools`), for a sketch already running when the page opens. */
interface StudioTools {
  tools: Array<{ id: string; busy: boolean; activeJobId?: string }>;
}

/** The log lines shown while a sketch runs. */
const LOG_LINES = 8;

interface RunSettings {
  design: string;
  seed: string;
  radius: string;
  width: string;
  random: string;
  peninsula: boolean;
  detail: string;
  freedom: string;
}

const WIDTHS: Array<[string, string]> = [
  ['512', '512 (about 80 km a cell)'],
  ['768', '768 (about 52 km a cell)'],
  ['1024', '1024 (about 40 km a cell)'],
  ['1536', '1536 (about 26 km a cell, slower)'],
];

/** What each picture shows, in the order the tabs offer them. */
const PICTURES: Record<string, string> = {
  'design.png': 'Design: relief with the outlines, belts, peaks, chaos, the Foul Belt, sites and crossings',
  'detail-map.png': 'The detailed globe, worn by rivers, with its names, sites and crossings',
  'detail.png': 'The detailed globe alone',
  'peninsula.png': 'The Leeward March up close, with the sketch’s prevailing wind',
  'climate.png': 'Temperature and currents; rain and winds',
  'chaos.png': 'Chaos with the wards holding, and with none',
  'relief.png': 'Relief and biomes, named',
};

const designKey = (design: Pick<GlobeDesign, 'source' | 'name'>): string => `${design.source}/${design.name}`;

const when = (iso: string | undefined, modified: number): string => new Date(iso ?? modified * 1000).toLocaleString();

/** WorldSketch (#11494, #11503): run the whole globe's planning sketch on a design and look at its pictures and stats. */
export function GlobePage({ folder }: { folder?: string }) {
  const [overview, setOverview] = useState<GlobeOverview | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [settings, setSettings] = useSessionState<RunSettings>('globe-settings', {
    design: 'tracked/wandering-globe',
    seed: '',
    radius: '',
    width: '',
    random: '',
    peninsula: true,
    detail: '',
    freedom: '',
  });
  const [run, setRun] = useState<GlobeRun | null>(null);
  const [busy, setBusy] = useState(false);
  const [editorOpen, setEditorOpen] = useSessionState('globe-editor-open', false);
  const [elapsed, setElapsed] = useState(0);
  const [runError, setRunError] = useState<string | null>(null);
  const [log, setLog] = useState<string[]>([]);
  /** How long the last sketch run here took, kept apart from the run so following its link does not lose it. */
  const [took, setTook] = useState<{ folder: string; seconds: number } | null>(null);

  const load = () =>
    apiRequest<GlobeOverview>('/api/worldsketch')
      .then(next => {
        setOverview(next);
        return next;
      })
      .catch(err => {
        setError(String(err));
        return null;
      });
  useEffect(() => void load(), []);

  // A sketch Studio is already running (started here before a reload, or elsewhere): follow it to its end.
  useEffect(() => {
    if (!overview?.toolJob || busy) return;
    studioRequest<StudioTools>('/tools')
      .then(({ tools }) => tools.find(tool => tool.id === overview.toolJob && tool.busy && tool.activeJobId))
      .then(active => active?.activeJobId && void follow(active.activeJobId, null))
      .catch(() => undefined);
  }, [overview?.toolJob]);

  const shown = folder ?? overview?.runs[0]?.folder;
  useEffect(() => {
    if (!shown) return setRun(null);
    let cancelled = false;
    apiRequest<GlobeRun>(`/api/worldsketch/runs/${encodeURIComponent(shown)}`)
      .then(next => !cancelled && setRun(next))
      .catch(err => !cancelled && setRunError(String(err)));
    return () => {
      cancelled = true;
    };
  }, [shown, overview]);

  useEffect(() => {
    if (!busy) return;
    const started = performance.now();
    setElapsed(0);
    const timer = window.setInterval(() => setElapsed(Math.round((performance.now() - started) / 1000)), 500);
    return () => window.clearInterval(timer);
  }, [busy]);

  if (error) return <Empty>{error}</Empty>;
  if (!overview) return <p class="muted">Loading the globe sketch…</p>;

  const design = overview.designs.find(d => designKey(d) === settings.design) ?? overview.designs[0];
  const update = (change: Partial<RunSettings>) => setSettings({ ...settings, ...change });

  /** Follow a running sketch's job to its end, then show its run (`folder`, else the newest). */
  async function follow(jobId: string, folder: string | null) {
    setBusy(true);
    setLog([]);
    const started = performance.now();
    try {
      const end = await followStudioJob(jobId, line => setLog(lines => [...lines.slice(1 - LOG_LINES), line]));
      if (end.status !== 'done') {
        setRunError(`The sketch ${end.status === 'canceled' ? 'was canceled' : 'failed'}${end.error ? `: ${end.error}` : '.'}${end.tail.length ? `\n${end.tail.join('\n')}` : ''}`);
        return;
      }
      const next = await load();
      const ran = folder ?? next?.runs[0]?.folder;
      if (!ran) return;
      setTook({ folder: ran, seconds: Math.round((performance.now() - started) / 100) / 10 });
      go(globeUrl(ran));
    } catch (err) {
      setRunError(err instanceof Error ? err.message : String(err));
    } finally {
      setBusy(false);
    }
  }

  /** Plan a sketch with the service, which checks it and names its folder, and run it as Studio's tool job. */
  const sketch = async (source: Source, name: string) => {
    setRunError(null);
    try {
      const body: Record<string, unknown> = { source, name, peninsula: settings.peninsula };
      if (settings.detail) body.detail = Number(settings.detail);
      if ((settings.freedom ?? '').trim()) body.freedom = Number(settings.freedom);
      for (const key of ['seed', 'radius', 'width', 'random'] as const) if (settings[key].trim()) body[key] = Number(settings[key]);
      const plan = await apiRequest<GlobePlan>('/api/worldsketch/plan', { method: 'POST', body });
      const job = await runStudioToolJob(plan.tool, plan.args, `WorldSketch ${plan.folder}`);
      await follow(job.id, plan.folder);
    } catch (err) {
      setRunError(err instanceof Error ? err.message : String(err));
    }
  };

  return (
    <>
      <PageHeading
        title="Globe sketch"
        intro={
          <>
            WorldSketch draws the whole planet at about 40 km a cell from a world design: relief, a latitude-band climate, rivers and lakes,
            biomes, and Wandering’s own layers (the Leeward March placed on the globe, the Wrack’s chaos, the Foul Belt and sea crossings); the maps’ names come from the Globe names entry.
            It is for planning: placeholder quality, and the game never reads it. Studio runs <code>{overview.command}</code> into{' '}
            <code>{overview.outputFolder}</code> as its <code>{overview.toolJob}</code> job, one sketch at a time.
          </>
        }
      />
      <div class="atlas-body">
        <aside class="atlas-controls panel globe-controls">
          <label>
            Design
            <select value={design ? designKey(design) : ''} onChange={event => update({ design: (event.currentTarget as HTMLSelectElement).value })}>
              {(['tracked', 'working'] as const).map(source => {
                const rows = overview.designs.filter(d => d.source === source);
                return rows.length ? (
                  <optgroup key={source} label={source === 'tracked' ? 'Tracked designs' : 'Working designs'}>
                    {rows.map(row => (
                      <option key={designKey(row)} value={designKey(row)}>
                        {row.name}
                        {row.error ? ' (does not read)' : ''}
                      </option>
                    ))}
                  </optgroup>
                ) : null;
              })}
            </select>
          </label>
          {design?.error ? <p class="globe-error">{design.error}</p> : null}
          <label>
            Seed
            <input type="number" min={overview.limits.seed[0]} placeholder={design?.seed !== undefined ? `the design’s, ${design.seed}` : ''} value={settings.seed} onInput={event => update({ seed: (event.currentTarget as HTMLInputElement).value })} />
          </label>
          <label>
            Planet radius (km)
            <input type="number" min={overview.limits.radius[0]} max={overview.limits.radius[1]} step={1} placeholder={design?.radiusKm !== undefined ? `the design’s, ${design.radiusKm}` : `the design’s (Earth ${overview.defaults.radius})`} value={settings.radius} onInput={event => update({ radius: (event.currentTarget as HTMLInputElement).value })} />
          </label>
          <label>
            Grid width (cells)
            <select value={settings.width} onChange={event => update({ width: (event.currentTarget as HTMLSelectElement).value })}>
              <option value="">the design’s{design?.width !== undefined ? `, ${design.width}` : ''}</option>
              {WIDTHS.map(([value, label]) => (
                <option key={value} value={value}>
                  {label}
                </option>
              ))}
            </select>
          </label>
          <label>
            Seeded continents
            <input type="number" min={overview.limits.random[0]} max={overview.limits.random[1]} placeholder="the design’s" value={settings.random} onInput={event => update({ random: (event.currentTarget as HTMLInputElement).value })} />
          </label>
          <label>
            Freedom (0 to 2)
            <input
              type="number"
              min={0}
              max={2}
              step={0.1}
              placeholder="the design’s"
              title="How far the world may stray from the design: up to 1 bends outlines and belts and roughens coasts and shallows; past 1 it smudges, drawing coasts and heights from one field so ranges throw headlands and break into massifs. Peaks, sites and the peninsula stay put."
              value={settings.freedom ?? ''}
              onInput={event => update({ freedom: (event.currentTarget as HTMLInputElement).value })}
            />
          </label>
          <label>
            Detailed globe
            <select value={settings.detail ?? ''} onChange={event => update({ detail: (event.currentTarget as HTMLSelectElement).value })}>
              <option value="">none</option>
              {(overview.detailWidths ?? []).map(width => (
                <option key={width} value={String(width)}>
                  {width} (about {Math.round((Math.PI * (Number(settings.radius) || design?.radiusKm || overview.defaults.radius)) / (width / 2))} km a cell)
                </option>
              ))}
            </select>
          </label>
          <label class="toggle">
            <input type="checkbox" checked={settings.peninsula} onChange={event => update({ peninsula: (event.currentTarget as HTMLInputElement).checked })} /> Place the Leeward March
          </label>
          <button class="primary" type="button" disabled={busy || !design || !!design.error} onClick={() => design && void sketch(design.source, design.name)}>
            {busy ? `Sketching… ${elapsed} s` : 'Sketch the globe'}
          </button>
          <small class="muted">
            A sketch takes a few seconds, a detailed globe up to a minute more; the first after a change to the tool builds it first.
          </small>
          {busy && log.length ? <pre class="report globe-log">{log.join('\n')}</pre> : null}
          {runError ? <p class="globe-error">{runError}</p> : null}
          <h3>Earlier sketches</h3>
          {overview.runs.length ? (
            <ul class="plain globe-runs">
              {overview.runs.map(row => (
                <li key={row.folder}>
                  <a href={globeUrl(row.folder)} aria-current={row.folder === shown ? 'page' : undefined}>
                    {row.folder}
                  </a>
                  <small class="muted">{when(row.created, row.modified)}</small>
                </li>
              ))}
            </ul>
          ) : (
            <Empty>None yet.</Empty>
          )}
        </aside>
        <div class="globe-main">
          {design ? <DesignEditor key={designKey(design)} design={design} overview={overview} busy={busy} open={editorOpen} onToggle={setEditorOpen} onSaved={async (saved, andRun) => {
            update({ design: designKey(saved) });
            await load();
            if (andRun) await sketch(saved.source, saved.name);
          }} /> : null}
          {run ? <RunView run={run} seconds={took?.folder === run.folder ? took.seconds : undefined} /> : <Empty>No sketch yet: pick a design and sketch it.</Empty>}
        </div>
      </div>
    </>
  );
}

function DesignEditor({ design, overview, busy, open, onToggle, onSaved }: {
  design: GlobeDesign;
  overview: GlobeOverview;
  busy: boolean;
  open: boolean;
  onToggle: (open: boolean) => void;
  onSaved: (saved: GlobeDesign, andRun: boolean) => Promise<void>;
}) {
  const [text, setText] = useState<string | null>(null);
  const [name, setName] = useState(design.source === 'working' ? design.name : `${design.name}-draft`);
  const [status, setStatus] = useState<string | null>(null);

  useEffect(() => {
    if (!open || text !== null) return;
    apiRequest<GlobeDesign & { text: string }>(`/api/worldsketch/designs/${design.source}/${encodeURIComponent(design.name)}`)
      .then(row => setText(row.text))
      .catch(err => setStatus(String(err)));
  }, [open]);

  const save = async (andRun: boolean) => {
    setStatus(null);
    try {
      const saved = await apiRequest<GlobeDesign>(`/api/worldsketch/designs/working/${encodeURIComponent(name.trim())}`, { method: 'POST', body: { text } });
      setStatus(`Saved ${saved.path}.`);
      await onSaved(saved, andRun);
    } catch (err) {
      setStatus(err instanceof Error ? err.message : String(err));
    }
  };

  return (
    <details class="panel globe-editor" open={open} onToggle={event => onToggle((event.currentTarget as HTMLDetailsElement).open)}>
      <summary>
        Edit {design.name} <small class="muted">({design.path})</small>
      </summary>
      <p class="muted">
        Points are [latitude, longitude] in degrees, widths and radii in kilometres; the fields are in <code>authoring/tools/WorldSketch/README.md</code>. The CMS
        changes nothing in git: an edit is saved as a working design in <code>{overview.workingFolder}</code>.
      </p>
      {text === null ? (
        <p class="muted">Loading the design…</p>
      ) : (
        <textarea spellcheck={false} value={text} onInput={event => setText((event.currentTarget as HTMLTextAreaElement).value)} />
      )}
      <div class="actions">
        <label>
          Save as
          <input value={name} onInput={event => setName((event.currentTarget as HTMLInputElement).value)} />
        </label>
        <button type="button" disabled={busy || text === null || !name.trim()} onClick={() => void save(false)}>
          Save
        </button>
        <button class="primary" type="button" disabled={busy || text === null || !name.trim()} onClick={() => void save(true)}>
          Save and sketch
        </button>
      </div>
      {status ? <p class="muted">{status}</p> : null}
    </details>
  );
}

function RunView({ run, seconds }: { run: GlobeRun; seconds?: number }) {
  const [picture, setPicture] = useSessionState<string>('globe-picture', 'design.png');
  const tabs = [...run.pictures, ...(run.hasStats ? ['stats'] : [])];
  const current = tabs.includes(picture) ? picture : tabs[0];
  const url = (file: string) => `${run.base}${file}?v=${run.modified}`;
  return (
    <section class="panel">
      <div class="section-heading">
        <h2>{run.folder}</h2>
        {seconds !== undefined ? <small class="muted">sketched in {seconds} s</small> : null}
      </div>
      <FactList
        facts={{
          Design: run.design,
          Seed: run.seed,
          'Radius (km)': run.radiusKm,
          ...(run.freedom !== undefined && run.freedom !== null ? { Freedom: run.freedom } : {}),
          Grid: `${run.width} × ${run.height}`,
          ...(run.detail ? { 'Detailed globe': `${run.detail.Width} × ${run.detail.Height} (heights in ${run.detail.Heights})` } : {}),
          Made: when(run.created, run.modified),
        }}
      />
      <div class="globe-tabs" role="tablist">
        {tabs.map(tab => (
          <button key={tab} type="button" aria-pressed={tab === current} onClick={() => setPicture(tab)}>
            {tab === 'stats' ? 'Stats' : tab.replace('.png', '')}
          </button>
        ))}
      </div>
      {current === 'stats' ? (
        <pre class="report">{run.stats}</pre>
      ) : current ? (
        <figure class="globe-picture">
          <a href={url(current)} target="_blank" rel="noreferrer">
            <img src={url(current)} alt={PICTURES[current] ?? current} />
          </a>
          <figcaption>{PICTURES[current] ?? current} (click for full size)</figcaption>
        </figure>
      ) : null}
      {current !== 'stats' && run.stats ? (
        <details>
          <summary>Stats</summary>
          <pre class="report">{run.stats}</pre>
        </details>
      ) : null}
    </section>
  );
}
