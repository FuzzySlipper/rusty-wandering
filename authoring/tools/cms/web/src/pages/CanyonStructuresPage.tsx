import { useEffect, useState } from 'preact/hooks';
import { apiRequest } from '@asset-studio/plugin-kit';
import { atlasUrl, canyonStructuresUrl } from '../router';
import { Breadcrumb, Empty, FactList, PageHeading } from '../host/ui';

interface StructureBox {
  index: number;
  role: 'approach' | 'hall' | 'building';
  min: [number, number, number];
  max: [number, number, number];
  offsetIn: number;
  offsetAcross: number;
  baseY: number;
}

interface ExcavatedBuilding {
  cellX: number;
  cellZ: number;
  width: number;
  depth: number;
  storeys: number;
  halfDug: boolean;
  vault: boolean;
}

interface Structure {
  id: string;
  index: number;
  kind: 'excavation' | 'megastructure';
  city: number;
  gate: number;
  canyon: number;
  origin: [number, number, number];
  in: [number, number];
  footY: number;
  oldGroundY: number;
  rise: number;
  centreShare: number;
  boxes: StructureBox[];
  excavation?: { hallHeight: number; hallReach: number; buildings: ExcavatedBuilding[]; pillars: [number, number, number][] };
  megastructure?: {
    kind: string;
    cellsIn: number;
    cellsAcross: number;
    storeys: number;
    groundStorey: number;
    spaces: number;
    spaceKinds: Record<string, number>;
    doors: number;
    stairs: number;
    damage: Record<string, number>;
    damagedShare: number;
    tornCells: number;
    sillY: number;
    faceIn: number;
    talusRise: number;
    kitPieces: number;
  };
  storeyMaps?: string[][];
  walk?: {
    passes: boolean;
    passageClimbs?: boolean;
    passageReturns?: boolean;
    rooms?: number;
    roomsReached?: number;
    sillReached?: boolean;
    spacesStanding?: number;
    spacesReached?: number;
    vaultReached: boolean;
    unreached: string[];
  };
  approachReadout?: string;
  hallReadout?: string;
  passageProfile?: number[];
  hallMap?: string[];
  modules?: number;
  kitPieces?: number;
  ruinSize?: string | null;
  summary: string;
}

interface StructuresDocument {
  generatorVersion: number;
  seed: number;
  boxMetres: [number, number, number];
  cities: { id: number; x: number; z: number; radius: number; cover: number }[];
  structures: Structure[];
}

function useStructures(): { doc: StructuresDocument | null; error: string | null } {
  const [doc, setDoc] = useState<StructuresDocument | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    apiRequest<StructuresDocument>('/api/golden/canyon-structures').then(setDoc).catch(err => setError(String(err)));
  }, []);
  return { doc, error };
}

const KIND_NOTES: Record<Structure['kind'], string> = {
  excavation: 'dug after the Ancients, its diggers long gone: a made portal, a dug passage and a great hall with Ancient buildings standing in it (#11286)',
  megastructure: 'a large Ancient building the canyon tore through, walked as artificial caves of halls and rooms (#11287)',
};

/** The ruin canyons' structures (#11286, #11287): every structure from golden-seed canyon-structures. */
export function CanyonStructuresPage() {
  const { doc, error } = useStructures();
  if (error) return <Empty>No canyon structures export yet ({error}). Run <code>dotnet run --project authoring/tools/golden-seed -c Release -- canyon-structures</code>.</Empty>;
  if (!doc) return <p class="muted">Loading canyon structures…</p>;
  const kinds = (['excavation', 'megastructure'] as const).map(kind => [kind, doc.structures.filter(s => s.kind === kind).length] as const);
  return (
    <>
      <PageHeading
        title="Ruin canyons' structures"
        intro={
          <>
            The two kinds of structure embedded in ruin canyons (Patch, 2026-12-01): {kinds.map(([kind, n]) => `${n} ${kind}s`).join(', ')} on {doc.cities.length} buried cities
            (generator {doc.generatorVersion}, seed {doc.seed}). Each is laid out at a ruin canyon's gate point that opens onto no cave, in boxes of{' '}
            {doc.boxMetres.join(' × ')} m built from the plan as the game builds them, and walked: the passage both ways, then every room and the vault from the
            hall's way in. Written by <code>golden-seed canyon-structures</code>.
          </>
        }
      />
      <section class="panel">
        <table>
          <thead>
            <tr>
              <th>Structure</th>
              <th>City</th>
              <th>Wall's foot</th>
              <th>Old ground</th>
              <th>Hall / building</th>
              <th>Buildings / spaces</th>
              <th>Walk</th>
            </tr>
          </thead>
          <tbody>
            {doc.structures.map(s => (
              <tr key={s.id}>
                <td>
                  <a href={canyonStructuresUrl(s.index)}>{s.id}</a>
                </td>
                <td>{s.city}</td>
                <td>
                  <a href={atlasUrl(`${s.origin[0]},${s.origin[2]}`)}>
                    {s.origin[0]}, {s.origin[2]}
                  </a>{' '}
                  ({s.footY} m)
                </td>
                <td>
                  {s.oldGroundY} m (+{s.rise} m)
                </td>
                <td>
                  {s.excavation
                    ? `${s.excavation.hallHeight} m vault`
                    : s.megastructure
                      ? `${s.megastructure.kind}, ${s.megastructure.cellsIn * 8}×${s.megastructure.cellsAcross * 8} m, ${s.megastructure.storeys} storeys`
                      : '—'}
                </td>
                <td>
                  {s.excavation
                    ? s.excavation.buildings.map(b => `${b.width}×${b.depth}×${b.storeys}${b.halfDug ? ' half-dug' : ''}`).join(', ')
                    : s.megastructure
                      ? `${s.megastructure.spaces} spaces, ${(s.megastructure.damagedShare * 100).toFixed(0)}% collapsed`
                      : '—'}
                </td>
                <td>{s.walk ? (s.walk.passes ? 'passes' : 'FAILS') : '—'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </section>
    </>
  );
}

export function CanyonStructurePage({ index }: { index: number }) {
  const { doc, error } = useStructures();
  if (error) return <Empty>{error}</Empty>;
  if (!doc) return <p class="muted">Loading structure…</p>;
  const s = doc.structures.find(x => x.index === index);
  if (!s) return <Empty>No structure {index}.</Empty>;
  const facing = s.in[0] === 1 ? '+x' : s.in[0] === -1 ? '−x' : s.in[1] === 1 ? '+z' : '−z';
  return (
    <>
      <Breadcrumb href={canyonStructuresUrl()} label="Ruin canyons' structures" />
      <PageHeading title={s.id} intro={KIND_NOTES[s.kind]} />
      <section class="panel">
        <FactList
          facts={{
            City: `${s.city} (${(s.centreShare * 100).toFixed(0)}% of its radius out)`,
            "Wall's foot": `${s.origin[0]}, ${s.origin[1]}, ${s.origin[2]}, facing ${facing} into the wall`,
            'Old ground': `${s.oldGroundY} m, ${s.rise} m above the wall's foot`,
            Boxes: s.boxes.map(b => `${b.index} ${b.role} (${b.min.join(',')} … ${b.max.join(',')})`).join('; '),
            Hall: s.excavation ? `${s.excavation.hallHeight} m vault, dug ${s.excavation.hallReach} m in, ${s.excavation.pillars.length} pillars of fill` : '—',
            Modules: `${s.modules ?? 0} kit modules, ${s.kitPieces ?? 0} kit pieces; ruin life ${s.ruinSize ?? 'none'}`,
            ...(s.megastructure
              ? {
                  Building: `${s.megastructure.kind}: ${s.megastructure.cellsIn * 8} m deep, ${s.megastructure.cellsAcross * 8} m across, ${s.megastructure.storeys} storeys (the old ground on storey ${s.megastructure.groundStorey})`,
                  Spaces: Object.entries(s.megastructure.spaceKinds)
                    .map(([k, n]) => `${n} ${k}`)
                    .join(', '),
                  Collapse: `${(s.megastructure.damagedShare * 100).toFixed(0)}% of cells: ${Object.entries(s.megastructure.damage)
                    .map(([k, n]) => `${n} ${k}`)
                    .join(', ')}`,
                  'Torn way in': `the canyon took ${s.megastructure.tornCells} cells; the talus climbs ${s.megastructure.talusRise} m to the way in at ${s.megastructure.sillY} m`,
                }
              : {}),
            Walk: s.walk
              ? s.megastructure
                ? `${s.walk.passes ? 'passes' : 'FAILS'}: the way in ${s.walk.sillReached ? 'reached' : 'NOT reached'} up the talus; spaces ${s.walk.spacesReached}/${s.walk.spacesStanding} standing; vault ${s.walk.vaultReached ? 'reached' : 'NOT reached'}`
                : `${s.walk.passes ? 'passes' : 'FAILS'}: passage ${s.walk.passageClimbs ? 'climbs' : 'does NOT climb'} and ${s.walk.passageReturns ? 'returns' : 'does NOT return'}; rooms ${s.walk.roomsReached}/${s.walk.rooms}; vault ${s.walk.vaultReached ? 'reached' : 'NOT reached'}`
              : '—',
            'Live check': `craft.canyon.structure goto:${s.index} (the canyon's floor before its portal) or hall:${s.index}`,
          }}
        />
      </section>
      {s.hallMap ? (
        <section class="panel">
          <h3>The hall, from above</h3>
          <p class="muted">
            One square a metre, a metre over the hall's floor. The passage comes in on the left. Dug air (pale), the Ancient buildings' masonry (jade), the burial fill and its pillars
            (brown); blank where the box holds nothing of its own and the ground stands.
          </p>
          <HallMap rows={s.hallMap} />
        </section>
      ) : null}
      {s.storeyMaps ? <StoreyMaps s={s} /> : null}
      {s.passageProfile ? (
        <section class="panel">
          <h3>The passage, in section</h3>
          <p class="muted">
            Its floor along the approach box, from the canyon's air (left) through the portal at the wall's foot to the old ground (right). Equal scales.
          </p>
          <Profile floors={s.passageProfile} foot={s.footY} />
        </section>
      ) : null}
    </>
  );
}

const MAP_COLOURS: Record<string, string> = { '.': '#d9d2bf', '#': '#6f9f8e', '%': '#6b5139', '~': '#b9a77e', ',': '#2b3a4a' };

function StoreyMaps({ s }: { s: Structure }) {
  const maps = s.storeyMaps ?? [];
  const [storey, setStorey] = useState(s.megastructure?.groundStorey ?? 0);
  return (
    <section class="panel">
      <h3>The building, storey by storey, from above</h3>
      <p class="muted">
        One square a metre, a metre over the storey's floor; the canyon on the left. Its air (pale), its masonry (jade), fill, slumped earth and talus (brown),
        flowstone crust on the torn face (sand), the canyon's open air (slate); blank where the ground stands.
      </p>
      <p>
        {maps.map((_, k) => (
          <button key={k} type="button" aria-pressed={k === storey} onClick={() => setStorey(k)} style={{ marginRight: '0.3em' }}>
            {k === s.megastructure?.groundStorey ? `${k} (old ground)` : k}
          </button>
        ))}
      </p>
      {maps[storey] ? <HallMap rows={maps[storey]} /> : null}
    </section>
  );
}

function HallMap({ rows }: { rows: string[] }) {
  const cell = 6;
  const width = rows[0].length * cell,
    height = rows.length * cell;
  const rects: preact.JSX.Element[] = [];
  rows.forEach((row, z) => {
    let x = 0;
    while (x < row.length) {
      const c = row[x];
      let run = 1;
      while (x + run < row.length && row[x + run] === c) run++;
      if (MAP_COLOURS[c]) rects.push(<rect key={`${z}-${x}`} x={x * cell} y={z * cell} width={run * cell} height={cell} fill={MAP_COLOURS[c]} />);
      x += run;
    }
  });
  return (
    <svg viewBox={`0 0 ${width} ${height}`} style={{ width: '100%', maxWidth: `${width}px`, background: '#11161a' }}>
      {rects}
    </svg>
  );
}

function Profile({ floors, foot }: { floors: number[]; foot: number }) {
  const scale = 7,
    pad = 10;
  const known = floors.filter(f => f >= 0);
  const top = Math.max(...known) + 8;
  const width = floors.length * scale + 2 * pad,
    height = top * scale + 2 * pad;
  const y = (v: number) => height - pad - v * scale;
  const path = floors
    .map((f, x) => (f < 0 ? null : `${x * scale + pad},${y(f)}`))
    .filter(Boolean)
    .join(' L');
  return (
    <svg viewBox={`0 0 ${width} ${height}`} style={{ width: '100%', maxWidth: `${width}px`, background: '#11161a' }}>
      <path d={`M${path}`} fill="none" stroke="#d9d2bf" stroke-width={2} />
      <text x={pad} y={height - 2} fill="#9aa" font-size="10">
        portal floor {foot} m · climbs {Math.max(...known) - Math.min(...known)} m
      </text>
    </svg>
  );
}
