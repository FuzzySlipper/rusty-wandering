import { useEffect, useMemo, useState } from 'preact/hooks';
import { apiRequest } from '@asset-studio/plugin-kit';
import { peopleUrl } from '../router';
import { Empty, FactList, PageHeading } from '../host/ui';
import { go } from '../host/kit';

interface PersonRow {
  id: string;
  slot: string;
  name: string;
  gender: string;
  ageBand: string;
  role: string;
  schedule: string;
  shading: string;
  tradition: string;
  wealth: string;
  home: string;
  work: string | null;
  lookProfile: string;
  palette: string;
  accentColour: string;
  traits: string[];
}

interface HouseholdRow {
  id: string;
  home: string;
  container: string;
  kind: string;
  surname: string;
  shading: string;
  tradition: string;
  members: number;
}

interface SettlementCensus {
  key: string;
  name: string;
  kind: string;
  x: number;
  z: number;
  valley: string;
  valleyShading?: string;
  geography?: string[];
  wealth: string;
  fortune: string;
  planSource: string;
  peopleCount: number;
  householdCount: number;
  workpostCount: number;
  filledWorkposts: number;
  roles: Record<string, number>;
  shadings: Record<string, number>;
  traditions: Record<string, number>;
  households: HouseholdRow[];
  people: PersonRow[];
}

interface RoleSummary {
  id: string;
  name: string;
  schedule: string;
  placed: boolean;
  count: number;
}

interface PeoplePreviewData {
  world: { seed?: number; generatorVersion?: number; radius?: number };
  totals: { settlements: number; people: number; households: number; workposts: number; filledWorkposts: number };
  kinds: Record<string, { settlements: number; people: number; households: number }>;
  roles: Record<string, number>;
  shadings: Record<string, number>;
  traditions: Record<string, number>;
  roleDefs: RoleSummary[];
  settlements: SettlementCensus[];
  trunks: number[][];
}

const KINDS = ['Port', 'Town', 'Hold', 'Village', 'Hamlet', 'TradingPost', 'Farmstead'];
const SHADING_COLOURS: Record<string, string> = {
  english: '#7fb7e6',
  french: '#e6d27f',
  spanish: '#e68a8a',
};
const DOT_RADIUS: Record<string, number> = { Port: 7, Town: 5.5, Hold: 5, Village: 4, Hamlet: 3, TradingPost: 3, Farmstead: 2 };
const MAP_PADDING = 0.04;
const ALL = '';

/**
 * Deterministic human resident census across the golden seed (#11637): built by the product's own `TownPopulation.Resolve`
 * over `content/game/people/*.json` and `TownCulture`. Click any settlement on the map or table to inspect its households,
 * roles, shadings, traditions and decoupled `rusty-parahuman` look profiles.
 */
export function PeoplePage({ settlementKey }: { settlementKey?: string }) {
  const [preview, setPreview] = useState<PeoplePreviewData | null>(null);
  const [error, setError] = useState('');
  const [kindFilter, setKindFilter] = useState(ALL);
  const [roleFilter, setRoleFilter] = useState(ALL);
  const [shadingFilter, setShadingFilter] = useState(ALL);
  const [search, setSearch] = useState('');

  useEffect(() => {
    apiRequest<PeoplePreviewData>('/api/people/preview')
      .then(setPreview)
      .catch((reason: Error) => setError(reason.message));
  }, []);

  const filteredSettlements = useMemo(() => {
    if (!preview) return [];
    const needle = search.trim().toLowerCase();
    return preview.settlements.filter(s => {
      if (kindFilter && s.kind !== kindFilter) return false;
      if (roleFilter && !(s.roles[roleFilter] > 0)) return false;
      if (shadingFilter && !(s.shadings[shadingFilter] > 0)) return false;
      if (needle && !s.name.toLowerCase().includes(needle) && !s.key.toLowerCase().includes(needle)) return false;
      return true;
    });
  }, [preview, kindFilter, roleFilter, shadingFilter, search]);

  if (error) return <Empty>{error}</Empty>;
  if (!preview) return <p class="muted">Resolving golden-seed people census…</p>;

  const selected = settlementKey
    ? preview.settlements.find(s => s.key === settlementKey)
    : preview.settlements.find(s => s.kind === 'Port') ?? preview.settlements[0];

  const xs = preview.settlements.map(s => s.x).concat(preview.trunks.flatMap(t => t.filter((_, k) => k % 2 === 0)));
  const zs = preview.settlements.map(s => s.z).concat(preview.trunks.flatMap(t => t.filter((_, k) => k % 2 === 1)));
  const [minX, maxX, minZ, maxZ] = [Math.min(...xs), Math.max(...xs), Math.min(...zs), Math.max(...zs)];
  const pad = Math.max(maxX - minX, maxZ - minZ) * MAP_PADDING;
  const box = `${minX - pad} ${minZ - pad} ${maxX - minX + 2 * pad} ${maxZ - minZ + 2 * pad}`;
  const unit = (maxX - minX + 2 * pad) / 900;

  const dominantShading = (s: SettlementCensus): string => {
    const entries = Object.entries(s.shadings).sort((a, b) => b[1] - a[1]);
    return entries[0]?.[0] ?? 'english';
  };

  const share = (n: number, of: number) => (of ? `${Math.round((100 * n) / of)}%` : '–');

  return (
    <>
      <PageHeading
        title="People census"
        intro={
          <>
            Deterministic human population resolved across the golden seed (seed {preview.world.seed ?? '?'}, generator{' '}
            {preview.world.generatorVersion ?? '?'}) by the game&apos;s own <code>TownPopulation.Resolve</code> over{' '}
            <code>content/game/people/*.json</code> and <code>TownCulture</code>. Edit the composable buckets in Studio&apos;s
            People data entries; healthy residents on schedule take 0 save bytes.
          </>
        }
      />

      <FactList
        facts={{
          Settlements: preview.totals.settlements,
          Residents: preview.totals.people.toLocaleString(),
          Households: preview.totals.households.toLocaleString(),
          'Workposts filled': `${preview.totals.filledWorkposts} / ${preview.totals.workposts}`,
          ...Object.fromEntries(
            Object.entries(preview.shadings).map(([sh, count]) => [
              `Shading: ${sh}`,
              `${count.toLocaleString()} (${share(count, preview.totals.people)})`,
            ]),
          ),
        }}
      />

      <div class="filters">
        <label>
          Kind
          <select value={kindFilter} onChange={e => setKindFilter((e.currentTarget as HTMLSelectElement).value)}>
            <option value={ALL}>All</option>
            {KINDS.filter(k => preview.kinds[k]).map(k => (
              <option value={k}>{k}</option>
            ))}
          </select>
        </label>
        <label>
          Role
          <select value={roleFilter} onChange={e => setRoleFilter((e.currentTarget as HTMLSelectElement).value)}>
            <option value={ALL}>All</option>
            {preview.roleDefs.map(r => (
              <option value={r.id}>
                {r.id} ({r.count})
              </option>
            ))}
          </select>
        </label>
        <label>
          Shading
          <select value={shadingFilter} onChange={e => setShadingFilter((e.currentTarget as HTMLSelectElement).value)}>
            <option value={ALL}>All</option>
            {Object.keys(preview.shadings).map(sh => (
              <option value={sh}>{sh}</option>
            ))}
          </select>
        </label>
        <label>
          Search
          <input
            type="search"
            value={search}
            placeholder="Settlement name…"
            onInput={e => setSearch((e.currentTarget as HTMLInputElement).value)}
          />
        </label>
      </div>

      <section class="panel">
        <svg viewBox={box} style="width:100%;max-height:420px;background:#161a1e;border-radius:6px;display:block">
          {preview.trunks.map(pts => (
            <polyline
              fill="none"
              stroke="#3b5f82"
              stroke-width={unit * 2}
              stroke-opacity="0.7"
              points={Array.from({ length: Math.floor(pts.length / 2) }, (_, k) => `${pts[2 * k]},${pts[2 * k + 1]}`).join(' ')}
            />
          ))}
          {filteredSettlements.map(s => {
            const isSelected = selected?.key === s.key;
            const r = (DOT_RADIUS[s.kind] ?? 3) * unit;
            const fill = SHADING_COLOURS[dominantShading(s)] ?? '#cccccc';
            return (
              <circle
                cx={s.x}
                cy={s.z}
                r={isSelected ? r * 1.5 : r}
                fill={fill}
                stroke={isSelected ? '#ffffff' : '#111111'}
                stroke-width={isSelected ? unit * 2 : unit * 0.8}
                style="cursor:pointer"
                onClick={() => go(peopleUrl(s.key))}
              >
                <title>
                  {s.name} ({s.kind}) — {s.peopleCount} people, {s.householdCount} households
                </title>
              </circle>
            );
          })}
        </svg>
      </section>

      <section class="panel">
        <h3>By settlement kind</h3>
        <table>
          <thead>
            <tr>
              <th>Kind</th>
              <th>Settlements</th>
              <th>Households</th>
              <th>People</th>
              <th>Avg / settlement</th>
            </tr>
          </thead>
          <tbody>
            {KINDS.filter(k => preview.kinds[k]).map(k => {
              const row = preview.kinds[k];
              return (
                <tr>
                  <td>{k}</td>
                  <td>{row.settlements}</td>
                  <td>{row.households}</td>
                  <td>{row.people}</td>
                  <td>{row.settlements ? (row.people / row.settlements).toFixed(1) : '–'}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </section>

      <section class="panel">
        <h3>Roles across the peninsula</h3>
        <table>
          <thead>
            <tr>
              <th>Role</th>
              <th>Name</th>
              <th>Schedule</th>
              <th>Placed</th>
              <th>Count</th>
              <th>Share</th>
            </tr>
          </thead>
          <tbody>
            {preview.roleDefs.map(r => (
              <tr>
                <td>
                  <code>{r.id}</code>
                </td>
                <td>{r.name}</td>
                <td>
                  <code>{r.schedule}</code>
                </td>
                <td>{r.placed ? 'yes' : 'reserved (#11642)'}</td>
                <td>{r.count}</td>
                <td>{share(r.count, preview.totals.people)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </section>

      {selected && (
        <section class="panel">
          <h3>
            {selected.name} ({selected.kind}) — {selected.peopleCount} people in {selected.householdCount} households
          </h3>
          <FactList
            facts={{
              Key: selected.key,
              Valley: selected.valley,
              'Valley shading': selected.valleyShading ?? 'english',
              'Valley geography': (selected.geography ?? []).join(', ') || 'any',
              'Wealth / Fortune': `${selected.wealth} / ${selected.fortune}`,
              Plan: selected.planSource,
              Workposts: `${selected.filledWorkposts} / ${selected.workpostCount}`,
              Shadings:
                Object.entries(selected.shadings)
                  .map(([k, v]) => `${k}:${v}`)
                  .join(', ') || 'none',
            }}
          />
          {selected.people.length === 0 ? (
            <p class="muted">No laid town blocks for this settlement yet.</p>
          ) : (
            <table>
              <thead>
                <tr>
                  <th>ID</th>
                  <th>Name</th>
                  <th>Role</th>
                  <th>Schedule</th>
                  <th>Shading / Tradition</th>
                  <th>Home</th>
                  <th>Work</th>
                  <th>Look / Palette</th>
                </tr>
              </thead>
              <tbody>
                {selected.people.map(p => (
                  <tr>
                    <td>
                      <code>{p.id.slice(0, 8)}</code>
                    </td>
                    <td>
                      {p.name} <span class="muted">({p.gender[0]}/{p.ageBand})</span>
                    </td>
                    <td>
                      <code>{p.role}</code>
                    </td>
                    <td>
                      <code>{p.schedule}</code>
                    </td>
                    <td>
                      {p.shading} · <span class="muted">{p.tradition}</span>
                    </td>
                    <td>
                      <code>{p.home}</code>
                    </td>
                    <td>{p.work ? <code>{p.work}</code> : <span class="muted">–</span>}</td>
                    <td>
                      <span
                        style={`display:inline-block;width:10px;height:10px;border-radius:2px;margin-right:6px;background:${p.accentColour};vertical-align:middle`}
                      />
                      <code>{p.lookProfile}</code> <span class="muted">({p.palette})</span>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </section>
      )}

      <section class="panel">
        <h3>Settlements ({filteredSettlements.length})</h3>
        <table>
          <thead>
            <tr>
              <th>Settlement</th>
              <th>Kind</th>
              <th>Wealth</th>
              <th>Fortune</th>
              <th>Households</th>
              <th>People</th>
              <th>Workposts</th>
              <th>Top roles</th>
            </tr>
          </thead>
          <tbody>
            {filteredSettlements.map(s => (
              <tr
                style={selected?.key === s.key ? 'font-weight:bold;cursor:pointer' : 'cursor:pointer'}
                onClick={() => go(peopleUrl(s.key))}
              >
                <td>{s.name}</td>
                <td>{s.kind}</td>
                <td>{s.wealth}</td>
                <td>{s.fortune}</td>
                <td>{s.householdCount}</td>
                <td>{s.peopleCount}</td>
                <td>
                  {s.filledWorkposts}/{s.workpostCount}
                </td>
                <td class="muted">
                  {Object.entries(s.roles)
                    .slice(0, 3)
                    .map(([r, c]) => `${r}:${c}`)
                    .join(', ') || '–'}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </section>
    </>
  );
}
