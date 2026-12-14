import { useEffect, useMemo, useState } from 'preact/hooks';
import { apiRequest } from '@asset-studio/plugin-kit';
import { cultureUrl } from '../router';
import { Empty, FactList, PageHeading } from '../host/ui';
import { go } from '../host/kit';

interface Tradition {
  id: string;
  name: string;
  scope: 'lee-wide' | 'regional';
  kind: string;
  status: string;
  austere: boolean;
  affinities?: string[];
  byKind: Record<string, number>;
  valleys: number;
}

interface Valley {
  key: string;
  settlements: number;
  x: number;
  z: number;
  shading?: string;
  geography?: string[];
  varieties: string[];
}

interface Settlement {
  key: string;
  name: string;
  kind: string;
  x: number;
  z: number;
  valley: string;
  slots: number;
  leeWide: number;
  draws: Record<string, number>;
}

interface Preview {
  trunkCatchmentKm2: number;
  varietiesPerValley: number;
  traditions: Tradition[];
  kinds: Record<string, { slots: number; leeWide: number }>;
  valleys: Valley[];
  settlements: Settlement[];
  trunks: number[][];
  world: { seed?: number; generatorVersion?: number };
}

/** The settlement kinds, biggest first, as the preview's columns. */
const KINDS = ['Port', 'Town', 'Hold', 'Village', 'Hamlet', 'TradingPost', 'Farmstead'];
/** A regional tradition's colour on the map, by its place among the regional ones. */
const PALETTE = ['#e4b282', '#7fb7e6', '#9ad18b', '#e68a8a', '#c7a2e6', '#e6d27f', '#7fd6cf', '#e6a3c8', '#b8c47a', '#f0a65e', '#8fa3e6', '#d1b38b'];
const MAP_PADDING = 0.04;
const DOT_RADIUS: Record<string, number> = { Port: 7, Town: 5.5, Hold: 5, Village: 4, Hamlet: 3, TradingPost: 3, Farmstead: 2 };
const ALL = '';

/**
 * Where the culture catalog's traditions fall on the golden seed (#11565): each settlement in its valley, coloured by the
 * valley's main regional tradition, with the draws the product's rules (TownCulture) make for a typical spread of its
 * buildings. The catalog is edited in Studio's Culture data entry; this page reads the service's preview of it.
 */
export function CulturePage({ tradition }: { tradition?: string }) {
  const [preview, setPreview] = useState<Preview | null>(null);
  const [error, setError] = useState('');
  const [scope, setScope] = useState(ALL);
  const [kind, setKind] = useState(ALL);
  const [status, setStatus] = useState(ALL);
  const [picked, setPicked] = useState<string | null>(null);

  useEffect(() => {
    apiRequest<Preview>('/api/culture/preview')
      .then(setPreview)
      .catch((reason: Error) => setError(reason.message));
  }, []);

  const shown = useMemo(
    () => (preview?.traditions ?? []).filter(t => (!scope || t.scope === scope) && (!kind || t.kind === kind) && (!status || t.status === status)),
    [preview, scope, kind, status],
  );
  const colour = useMemo(() => {
    const regional = (preview?.traditions ?? []).filter(t => t.scope === 'regional');
    return new Map(regional.map((t, k) => [t.id, PALETTE[k % PALETTE.length]]));
  }, [preview]);

  if (error) return <Empty>{error}</Empty>;
  if (!preview) return <p class="muted">Placing the traditions…</p>;

  const valleys = new Map(preview.valleys.map(v => [v.key, v]));
  const selected = tradition ? preview.traditions.find(t => t.id === tradition) : undefined;
  const settlement = picked ? preview.settlements.find(s => s.key === picked) : undefined;
  const xs = preview.settlements.map(s => s.x).concat(preview.trunks.flatMap(t => t.filter((_, k) => k % 2 === 0)));
  const zs = preview.settlements.map(s => s.z).concat(preview.trunks.flatMap(t => t.filter((_, k) => k % 2 === 1)));
  const [minX, maxX, minZ, maxZ] = [Math.min(...xs), Math.max(...xs), Math.min(...zs), Math.max(...zs)];
  const pad = Math.max(maxX - minX, maxZ - minZ) * MAP_PADDING;
  const box = `${minX - pad} ${minZ - pad} ${maxX - minX + 2 * pad} ${maxZ - minZ + 2 * pad}`;
  const unit = (maxX - minX + 2 * pad) / 900;
  const options = (values: string[]) => [...new Set(values)].sort().map(value => <option value={value}>{value}</option>);
  const share = (n: number, of: number) => (of ? `${Math.round((100 * n) / of)} %` : '–');

  return (
    <>
      <PageHeading
        title="Culture map"
        intro={
          <>
            Where the Culture catalog's traditions fall on the golden seed (seed {preview.world.seed ?? '?'}, generator {preview.world.generatorVersion ?? '?'}), by
            the game's own rules (<code>TownCulture</code>): each settlement belongs to its valley, where its water meets a trunk river (over{' '}
            {preview.trunkCatchmentKm2.toLocaleString()} km², drawn blue), and each valley is given {preview.varietiesPerValley} regional traditions. Ports and river
            towns draw mostly Lee-wide traditions in neighbourhoods; villages and hamlets mostly their valley's; institutional buildings only austere ones. The counts
            are draws for a typical spread of each settlement's buildings. Edit the traditions in the Culture data entry.
          </>
        }
      />
      <div class="filters">
        <label>
          Scope
          <select value={scope} onChange={e => setScope((e.currentTarget as HTMLSelectElement).value)}>
            <option value={ALL}>All</option>
            {options(preview.traditions.map(t => t.scope))}
          </select>
        </label>
        <label>
          Kind
          <select value={kind} onChange={e => setKind((e.currentTarget as HTMLSelectElement).value)}>
            <option value={ALL}>All</option>
            {options(preview.traditions.map(t => t.kind))}
          </select>
        </label>
        <label>
          Status
          <select value={status} onChange={e => setStatus((e.currentTarget as HTMLSelectElement).value)}>
            <option value={ALL}>All</option>
            {options(preview.traditions.map(t => t.status))}
          </select>
        </label>
        <output>
          {shown.length} of {preview.traditions.length} traditions
        </output>
      </div>
      <div class="culture-layout">
        <section class="panel culture-map">
          <svg viewBox={box} role="img" aria-label="Settlements coloured by their valley's main regional tradition">
            {preview.trunks.map(points => (
              <polyline
                points={points.reduce((text, value, k) => text + (k % 2 ? `,${value} ` : `${value}`), '')}
                fill="none"
                stroke="#4f7fa8"
                stroke-width={unit * 1.5}
              />
            ))}
            {preview.settlements.map(s => {
              const main = valleys.get(s.valley)?.varieties[0] ?? '';
              const drawn = selected ? (s.draws[selected.id] ?? 0) : 0;
              const dim = selected && !drawn;
              const r = (DOT_RADIUS[s.kind] ?? 3) * unit * (selected && drawn ? 1 + Math.min(drawn, 20) / 10 : 1);
              return (
                <circle
                  key={s.key}
                  cx={s.x}
                  cy={s.z}
                  r={r}
                  fill={colour.get(main) ?? '#999'}
                  fill-opacity={dim ? 0.15 : 0.9}
                  stroke={s.key === picked ? '#fff' : '#1b211c'}
                  stroke-width={unit * (s.key === picked ? 2 : 0.8)}
                  onClick={() => setPicked(s.key)}
                >
                  <title>{`${s.name} (${s.kind}): ${share(s.leeWide, s.slots)} Lee-wide`}</title>
                </circle>
              );
            })}
          </svg>
          <p class="muted">
            {preview.valleys.length} valleys, {preview.settlements.length} settlements. Pick a tradition to see where it is drawn (larger where it is drawn more), or a
            settlement to see its draws.
          </p>
        </section>
        <section class="panel culture-side">
          {settlement ? (
            <>
              <h2>{settlement.name}</h2>
              <FactList
                facts={{
                  Kind: settlement.kind,
                  Valley: settlement.valley,
                  'Valley shading': valleys.get(settlement.valley)?.shading ?? 'english',
                  'Valley geography': (valleys.get(settlement.valley)?.geography ?? []).join(', ') || 'any',
                  'Valley traditions': (valleys.get(settlement.valley)?.varieties ?? []).map(id => preview.traditions.find(t => t.id === id)?.name ?? id).join(', '),
                  'Lee-wide draws': share(settlement.leeWide, settlement.slots),
                }}
              />
              <ul class="plain">
                {Object.entries(settlement.draws).map(([id, n]) => (
                  <li key={id}>
                    {n} × <a href={cultureUrl(id)}>{preview.traditions.find(t => t.id === id)?.name ?? id}</a>
                  </li>
                ))}
              </ul>
            </>
          ) : (
            <Empty>Pick a settlement on the map.</Empty>
          )}
        </section>
      </div>
      <section class="panel table-wrap">
        <table>
          <thead>
            <tr>
              <th>Tradition</th>
              <th>Scope</th>
              <th>Kind</th>
              <th>Affinities</th>
              <th>Status</th>
              <th>Valleys</th>
              {KINDS.filter(k => preview.kinds[k]).map(k => (
                <th key={k}>{k}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {shown.map(t => (
              <tr key={t.id} class={t.id === tradition ? 'selected' : ''}>
                <td>
                  {t.scope === 'regional' ? <span class="culture-swatch" style={{ background: colour.get(t.id) }} /> : null}
                  <a href={cultureUrl(t.id === tradition ? undefined : t.id)} onClick={e => (e.preventDefault(), go(cultureUrl(t.id === tradition ? undefined : t.id)))}>
                    {t.name}
                  </a>
                  {t.austere ? ' (austere)' : ''}
                </td>
                <td>{t.scope}</td>
                <td>{t.kind}</td>
                <td>{t.affinities && t.affinities.length > 0 ? t.affinities.join(', ') : '–'}</td>
                <td>{t.status}</td>
                <td>{t.scope === 'regional' ? t.valleys : '–'}</td>
                {KINDS.filter(k => preview.kinds[k]).map(k => (
                  <td key={k}>{share(t.byKind[k] ?? 0, preview.kinds[k].slots)}</td>
                ))}
              </tr>
            ))}
            <tr>
              <td colSpan={6}>
                <strong>Lee-wide share of all draws</strong>
              </td>
              {KINDS.filter(k => preview.kinds[k]).map(k => (
                <td key={k}>
                  <strong>{share(preview.kinds[k].leeWide, preview.kinds[k].slots)}</strong>
                </td>
              ))}
            </tr>
          </tbody>
        </table>
      </section>
    </>
  );
}
