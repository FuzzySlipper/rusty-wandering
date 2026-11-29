import { useEffect, useState } from 'preact/hooks';
import { apiRequest } from '../api';
import { towersUrl } from '../router';
import { Breadcrumb, Empty, FactList, PageHeading } from '../components/ui';

interface TowerTier {
  index: number;
  originY: number;
  role: 'crown' | 'storeys' | 'lobby' | 'ground';
  state: 'skeletal' | 'intact' | 'breached' | 'collapsed' | 'choked';
  life: string;
  floorsStanding: number;
  fill: number;
  breachFace: string | null;
}

interface TowerLink {
  upper: number;
  kind: 'stair' | 'shaft' | 'drop';
  shaft: number;
  u: number;
  v: number;
}

interface Tower {
  id: string;
  index: number;
  name: string;
  crown: [number, number, number];
  origin: [number, number];
  summitY: number;
  landY: number;
  groundFloorY: number;
  buriedMetres: number;
  descentMetres: number;
  baseRadiusMetres: number;
  tiers: TowerTier[];
  links: TowerLink[];
  cache: { x: number; y: number; z: number; rarity: string };
  gate: { x: number; y: number; z: number; face: string; targetSystem: string | null; targetBox: number; target: [number, number, number] | null; targetDistance: number };
  walk: { passes: boolean; groundReached: boolean; tiersReached: number; stairs: number; shafts: number; drops: number; climbsBack: boolean };
  naturalBoxesInColumn: number;
  section: { start: number; step: number; heading: [number, number]; ground: number[] };
}

interface TowersDocument {
  seed: number;
  tierMetres: number;
  columnMetres: number;
  storeyMetres: number;
  storeysPerTier: number;
  towers: Tower[];
}

const STATE_COLOURS: Record<TowerTier['state'], string> = {
  skeletal: '#d8c9a3',
  intact: '#8fb3a6',
  breached: '#c49a5a',
  collapsed: '#b5534a',
  choked: '#7a5a3a',
};

const STATE_NOTES: Record<TowerTier['state'], string> = {
  skeletal: 'the exposed crown, open to the sky',
  intact: 'floors and stair stand',
  breached: 'an outer wall failed: earth spilled across its lower floors; the stair stands',
  collapsed: 'floors fell: no stair, the way down is a shaft or the drop onto the fallen floors',
  choked: 'earth filled the stair core: the way down is a shaft',
};

function useTowers(): { doc: TowersDocument | null; error: string | null } {
  const [doc, setDoc] = useState<TowersDocument | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    apiRequest<TowersDocument>('/api/golden/towers').then(setDoc).catch(err => setError(String(err)));
  }, []);
  return { doc, error };
}

const count = (tower: Tower, state: TowerTier['state']) => tower.tiers.filter(t => t.state === state).length;
const km = (metres: number) => `${(metres / 1000).toFixed(1)} km`;

/** The buried ancient towers' interiors (#11254): every tower's plan from golden-seed towers. */
export function TowersPage() {
  const { doc, error } = useTowers();
  if (error) return <Empty>No towers export yet ({error}). Run <code>dotnet run --project authoring/tools/golden-seed -c Release -- towers</code>.</Empty>;
  if (!doc) return <p class="muted">Loading towers…</p>;
  return (
    <>
      <PageHeading
        title="Buried ancient towers"
        intro={
          <>
            Each tower's interior as planned (#11254): a column of {doc.columnMetres} m cave boxes, one tier of {doc.storeysPerTier} storeys each{' '}
            {doc.tierMetres} m tall, from the crown on the summit down to a ground floor 15–30 m below the land about the mountain. The gate on
            the ground floor faces the nearest natural cave box at its height. Written by <code>golden-seed towers</code> (seed {doc.seed}).
          </>
        }
      />
      <section class="panel">
        <table>
          <thead>
            <tr>
              <th>Tower</th>
              <th>Summit</th>
              <th>Ground floor</th>
              <th>Descent</th>
              <th>Tiers</th>
              <th>Breached / collapsed / choked</th>
              <th>Cheapest way down</th>
              <th>Gate to</th>
              <th>Walk</th>
            </tr>
          </thead>
          <tbody>
            {doc.towers.map(tower => (
              <tr key={tower.id}>
                <td>
                  <a href={towersUrl(tower.index)}>
                    {tower.index} · {tower.name}
                  </a>
                </td>
                <td>{tower.summitY.toFixed(0)} m</td>
                <td>
                  {tower.groundFloorY.toFixed(0)} m ({tower.buriedMetres.toFixed(0)} m under)
                </td>
                <td>{km(tower.descentMetres)}</td>
                <td>{tower.tiers.length}</td>
                <td>
                  {count(tower, 'breached')} / {count(tower, 'collapsed')} / {count(tower, 'choked')}
                </td>
                <td>
                  {tower.walk.stairs} stair, {tower.walk.shafts} shaft, {tower.walk.drops} drop
                </td>
                <td>{tower.gate.targetSystem ? `${tower.gate.targetSystem} at ${km(tower.gate.targetDistance)}` : 'nothing'}</td>
                <td>{tower.walk.passes ? 'passes' : 'FAILS'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </section>
    </>
  );
}

export function TowerPage({ index }: { index: number }) {
  const { doc, error } = useTowers();
  if (error) return <Empty>{error}</Empty>;
  if (!doc) return <p class="muted">Loading tower…</p>;
  const tower = doc.towers.find(t => t.index === index);
  if (!tower) return <Empty>No tower {index}.</Empty>;
  return (
    <>
      <Breadcrumb href={towersUrl()} label="Buried ancient towers" />
      <PageHeading title={`${tower.index} · ${tower.name}`} />
      <section class="panel">
        <FactList
          facts={{
            Crown: `${tower.crown[0]}, ${tower.crown[1]} (map ${tower.crown[2]} m)`,
            Summit: `${tower.summitY.toFixed(0)} m`,
            'Land about the mountain': `${tower.landY.toFixed(0)} m (median at ${km(tower.baseRadiusMetres)} out)`,
            'Ground floor': `${tower.groundFloorY.toFixed(0)} m, ${tower.buriedMetres.toFixed(0)} m under the land`,
            Descent: `${tower.descentMetres.toFixed(0)} m in ${tower.tiers.length} tiers (${tower.tiers.length * doc.storeysPerTier} storeys)`,
            'Cheapest way down': `${tower.walk.stairs} stair, ${tower.walk.shafts} shaft, ${tower.walk.drops} drop`,
            'Climbs back up': tower.walk.climbsBack ? 'yes, by stairs and shafts' : 'no: the way back is the gate',
            Cache: `sealed Ancient container, ${tower.cache.rarity} rarity, on the ground floor`,
            Gate: tower.gate.targetSystem
              ? `${tower.gate.face} face, to ${tower.gate.targetSystem} box ${tower.gate.targetBox}, ${km(tower.gate.targetDistance)} away`
              : `${tower.gate.face} face, to nothing within reach`,
            'Natural boxes in the column': tower.naturalBoxesInColumn,
            Walk: tower.walk.passes ? 'passes' : 'FAILS',
          }}
        />
      </section>
      <section class="panel">
        <h3>The mountain in section, along the gate's heading</h3>
        <p class="muted">
          The vertical is exaggerated (the factor is under the section). The continent's ground (brown), the land about the mountain (dashed), the tower's column from ground floor to crown, and the
          gate's way out to its target box (gold).
        </p>
        <Section tower={tower} />
      </section>
      <section class="panel">
        <h3>The tiers, ground floor at the foot</h3>
        <p class="muted">
          One row a tier. Left of the stack: the stair (white) where it runs on into the tier below, the drop (red) where a failed stair well
          falls onto fallen floors; right: the two lift shafts (blue) where each is open down.
        </p>
        <Legend />
        <Stack tower={tower} doc={doc} />
      </section>
    </>
  );
}

function Legend() {
  return (
    <ul class="plain">
      {(Object.keys(STATE_COLOURS) as TowerTier['state'][]).map(state => (
        <li key={state}>
          <span style={{ display: 'inline-block', width: '1em', height: '1em', background: STATE_COLOURS[state], marginRight: '0.4em', verticalAlign: 'middle' }} />
          <strong>{state}</strong>: {STATE_NOTES[state]}
        </li>
      ))}
    </ul>
  );
}

function Section({ tower }: { tower: Tower }) {
  const width = 1100,
    height = 420,
    pad = 30;
  const { start, step, ground } = tower.section;
  const end = start + step * (ground.length - 1);
  const low = Math.min(tower.groundFloorY, ...ground) - 100;
  const high = Math.max(tower.summitY, ...ground) + 200;
  // Equal scale both ways would flatten the section to a sliver: the vertical is exaggerated, and said so.
  const sx = (s: number) => pad + ((s - start) / (end - start)) * (width - 2 * pad);
  const sy = (y: number) => height - pad - ((y - low) / (high - low)) * (height - 2 * pad);
  const exaggeration = ((height - 2 * pad) / (high - low)) / ((width - 2 * pad) / (end - start));
  const path = ground.map((y, k) => `${k === 0 ? 'M' : 'L'}${sx(start + k * step).toFixed(1)},${sy(y).toFixed(1)}`).join(' ');
  const columnHalf = Math.max(1.5, (sx(48) - sx(-48)) / 2);
  const target = tower.gate.targetSystem ? tower.gate.targetDistance : null;
  return (
    <svg viewBox={`0 0 ${width} ${height}`} style={{ width: '100%', background: '#11161a' }}>
      <path d={`${path} L${sx(end)},${height - pad} L${sx(start)},${height - pad} Z`} fill="#5b4a37" stroke="#a7865c" />
      <line x1={pad} x2={width - pad} y1={sy(tower.landY)} y2={sy(tower.landY)} stroke="#cfc6b0" stroke-dasharray="6 4" />
      <rect x={sx(0) - columnHalf} y={sy(tower.summitY)} width={columnHalf * 2} height={sy(tower.groundFloorY) - sy(tower.summitY)} fill="#8fb3a6" />
      <circle cx={sx(0)} cy={sy(tower.groundFloorY)} r={4} fill="#f2d16b" />
      {target !== null ? (
        <>
          <line x1={sx(0)} x2={sx(target)} y1={sy(tower.groundFloorY)} y2={sy(tower.gate.target![1])} stroke="#f2d16b" stroke-width={2} stroke-dasharray="8 5" />
          <rect x={sx(target) - 4} y={sy(tower.gate.target![1]) - 4} width={8} height={8} fill="#f2d16b" />
          <text x={sx(target)} y={sy(tower.gate.target![1]) + 18} fill="#f2d16b" font-size="12" text-anchor="middle">
            {tower.gate.targetSystem} · {km(target)}
          </text>
        </>
      ) : null}
      <text x={sx(0) + 8} y={sy(tower.summitY) - 6} fill="#e6e6e6" font-size="12">
        crown {tower.summitY.toFixed(0)} m
      </text>
      <text x={sx(0) + 8} y={sy(tower.groundFloorY) - 8} fill="#f2d16b" font-size="12">
        ground floor {tower.groundFloorY.toFixed(0)} m · cache · gate
      </text>
      <text x={pad} y={height - 8} fill="#9aa" font-size="11">
        {km(start)} … {km(end)} along the gate's heading; vertical ×{exaggeration.toFixed(1)}
      </text>
    </svg>
  );
}

function Stack({ tower, doc }: { tower: Tower; doc: TowersDocument }) {
  const row = 11,
    left = 150,
    stackWidth = 220,
    width = 620;
  const height = tower.tiers.length * row + 20;
  const y = (index: number) => 10 + (tower.tiers.length - 1 - index) * row;
  const linksAt = (upper: number) => tower.links.filter(l => l.upper === upper);
  return (
    <svg viewBox={`0 0 ${width} ${height}`} style={{ width: '100%', maxWidth: `${width}px`, background: '#11161a' }}>
      {tower.tiers.map(tier => (
        <g key={tier.index}>
          <rect x={left} y={y(tier.index)} width={stackWidth} height={row - 1} fill={STATE_COLOURS[tier.state]}>
            <title>
              tier {tier.index} · {tier.role} · {tier.state} · {tier.originY}–{tier.originY + doc.tierMetres} m · {tier.floorsStanding} of {doc.storeysPerTier} floors standing
              {tier.fill > 0 ? ` · fill ${(tier.fill * 100).toFixed(0)}%` : ''}
              {tier.breachFace ? ` · breached on ${tier.breachFace}` : ''} · ruin life {tier.life}
            </title>
          </rect>
          {tier.fill > 0 ? <rect x={left} y={y(tier.index) + (row - 1) * (1 - tier.fill)} width={stackWidth} height={(row - 1) * tier.fill} fill="#4a3826" /> : null}
          {tier.role !== 'storeys' ? (
            <text x={left - 40} y={y(tier.index) + row - 2} fill="#e6e6e6" font-size="10" text-anchor="end">
              {tier.role === 'ground' ? 'ground floor · cache · gate' : tier.role}
            </text>
          ) : null}
          {tier.index % 10 === 0 ? (
            <text x={left + stackWidth + 70} y={y(tier.index) + row - 2} fill="#9aa" font-size="10">
              {tier.originY.toFixed(0)} m
            </text>
          ) : null}
          {linksAt(tier.index).map(link => {
            const x =
              link.kind === 'shaft' ? left + stackWidth + 14 + link.shaft * 14 : link.kind === 'drop' ? left - 28 : left - 14;
            const colour = link.kind === 'shaft' ? '#6fa8dc' : link.kind === 'drop' ? '#e06b5c' : '#f0f0f0';
            return (
              <line key={`${link.kind}${link.shaft}`} x1={x} x2={x} y1={y(tier.index) + 2} y2={y(tier.index - 1) + row - 3} stroke={colour} stroke-width={3}>
                <title>
                  {link.kind} from tier {link.upper} down to {link.upper - 1}
                </title>
              </line>
            );
          })}
        </g>
      ))}
    </svg>
  );
}
