import { useEffect, useMemo, useRef, useState } from 'preact/hooks';
import { apiRequest } from '../host/api';
import { reliefUrl, townBlocksUrl, townsUrl } from '../router';
import { go } from '../host/route';
import { Empty, FactList, PageHeading } from '../host/ui';
import { TILE_COLOURS, TILE_NAMES, type KitEntry, type TownBlocksDocument } from '../townBlocks';
import { cellKey, flagged, pieceAt, steps, swappedTown, toFrame, type StoodPiece, type TownDetail, type TownsIndex } from '../towns';
import type { TownGround, TownSceneHandle } from '../viewer/TownScene';

/** The plan's scale: SVG pixels a metre. */
const PLAN_SCALE = 4.5;
const WATER_STRIP_METRES = 10;
const STEP_COLOUR = '#e05a3a';
const ARRIVAL_COLOUR = '#f2c94c';
const SERVICE_COLOUR = '#6fe0d0';
const SWAP_COLOUR = '#b48cf2';
/** How far from the relief camera a town is looked at from (km). */
const RELIEF_KM = 3;
/** Room above and below the grid (m) for the arrival point, which stands just outside it. */
const PLAN_MARGIN_METRES = 6;

interface Loaded {
  town: TownDetail;
  ground: TownGround;
}

/** Each town once: its detail and ground patch, so flicking back is instant and the next town can be fetched ahead. */
const loaded = new Map<string, Promise<Loaded>>();
function load(slug: string): Promise<Loaded> {
  if (!loaded.has(slug)) {
    const promise = apiRequest<TownDetail>(`/api/golden/towns/${encodeURIComponent(slug)}`).then(async town => {
      const [heights, water] = await Promise.all(
        [town.patch.groundUrl, town.patch.waterUrl].map(url =>
          fetch(url).then(response => {
            if (!response.ok) throw new Error(`${url}: ${response.status}`);
            return response.arrayBuffer();
          }),
        ),
      );
      return { town, ground: { heights: new Float32Array(heights), water: new Float32Array(water) } };
    });
    promise.catch(() => loaded.delete(slug));
    loaded.set(slug, promise);
  }
  return loaded.get(slug)!;
}

/** Towns (#11404): every town on the golden seed as the game lays it, flicked through with the arrow keys. */
export function TownsPage({ slug }: { slug?: string }) {
  const [index, setIndex] = useState<TownsIndex | null>(null);
  const [kit, setKit] = useState<Record<string, KitEntry> | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [current, setCurrent] = useState<Loaded | null>(null);
  useEffect(() => {
    apiRequest<TownsIndex>('/api/golden/towns').then(setIndex).catch(err => setError(String(err)));
    apiRequest<TownBlocksDocument>('/api/towns/blocks').then(doc => setKit(doc.kit)).catch(() => setKit({}));
  }, []);

  const order = index?.towns ?? [];
  const chosen = order.find(town => town.slug === slug) ?? order[0];
  useEffect(() => {
    if (!chosen) return;
    let stale = false;
    load(chosen.slug)
      .then(result => {
        if (!stale) setCurrent(result);
      })
      .catch(err => setError(String(err)));
    // Fetch the neighbours ahead, so the next flick needs no wait.
    const at = order.indexOf(chosen);
    for (const step of [1, -1]) void load(order[(at + step + order.length) % order.length].slug).catch(() => undefined);
    return () => {
      stale = true;
    };
  }, [chosen?.slug]);

  useEffect(() => {
    if (!chosen) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.target instanceof HTMLInputElement || event.target instanceof HTMLSelectElement) return;
      const step = event.key === 'ArrowRight' || event.key === 'ArrowDown' || event.key === 'j' ? 1 : event.key === 'ArrowLeft' || event.key === 'ArrowUp' || event.key === 'k' ? -1 : 0;
      if (!step) return;
      go(townsUrl(order[(order.indexOf(chosen) + step + order.length) % order.length].slug));
      event.preventDefault();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [chosen?.slug, order.length]);

  if (error) return <Empty>The towns could not be read ({error}).</Empty>;
  if (!index) return <p class="muted">Loading towns…</p>;
  if (!chosen) return <Empty>The census found no towns; run <code>{index.command}</code>.</Empty>;
  // The last town stays drawn while the next loads, so the 3D view (its renderer, its loaded kit meshes, its toggle) stays mounted.
  const town = current;
  const loading = current?.town.slug !== chosen.slug;
  return (
    <>
      <PageHeading
        title="Golden-seed towns"
        intro={
          <>
            Every town on the golden seed (seed {index.seed}, {Math.round(index.size / 1000)} km, generator {index.generatorVersion}) as the game lays it
            (#11404): its grid of blocks with their levels, its ground tiles, and in 3D its pieces where the game stands them on the walked ground and
            water. Written by <code>{index.command}</code> into the export's <code>towns/</code>, with the census in <code>towns/census.txt</code>. ← and →
            (or j and k) flick between towns; a block in the plan opens it on the Town blocks page.
          </>
        }
      />
      <div class="town-blocks">
        <nav class="town-block-list" aria-label="Towns">
          {order.map(candidate => (
            <a key={candidate.slug} href={townsUrl(candidate.slug)} aria-current={candidate.slug === chosen.slug ? 'page' : undefined}>
              <span>
                {candidate.name}
                <small class="muted">
                  {candidate.kind}, {candidate.columns}x{candidate.rows}
                  {candidate.fit !== 'Level' ? ` ${candidate.fit.toLowerCase()}` : ''}
                </small>
                {flagged(candidate) ? (
                  <small class="warning-text">
                    {[
                      candidate.overWater ? `${candidate.overWater} over water` : '',
                      candidate.offPad ? `${candidate.offPad} off the pad` : '',
                      candidate.problems ? `${candidate.problems} problems` : '',
                    ]
                      .filter(Boolean)
                      .join(', ') || 'grid shrunk'}
                  </small>
                ) : null}
              </span>
            </a>
          ))}
          {index.rejected.length ? (
            <section>
              <h3>Passed over</h3>
              {index.rejected.map(site => (
                <p key={site.name} class="muted">
                  {site.name} ({site.kind}): {site.why}
                </p>
              ))}
            </section>
          ) : null}
        </nav>
        <div class="town-block-main">
          {loading ? <p class="muted town-loading">Loading {chosen.name}…</p> : null}
          {town && kit ? <TownDetailView loaded={town} kit={kit} /> : null}
        </div>
      </div>
    </>
  );
}

function TownDetailView({ loaded: { town: laid, ground }, kit }: { loaded: Loaded; kit: Record<string, KitEntry> }) {
  // Swaps (#11407): a block chosen for some cells, and whether the town is shown with them (after) or as laid (before).
  const [chosen, setChosen] = useState<Record<string, number>>({});
  const [after, setAfter] = useState(true);
  useEffect(() => setChosen({}), [laid.slug]);
  const town = useMemo(() => (after ? swappedTown(laid, chosen) : laid), [laid, chosen, after]);
  const { grid, census } = laid;
  const shore = census.shore.map(edge => (edge === null ? 'none' : `${edge > 0 ? '+' : ''}${edge.toFixed(1)}`)).join(', ');
  return (
    <>
      <h2>
        {town.name} <small class="muted">{town.key}</small>
      </h2>
      <TownView town={town} ground={ground} kit={kit} />
      <div class="town-block-columns">
        <section class="panel">
          <h3>Plan</h3>
          <TownPlan town={town} kit={kit} />
          <TownSwaps
            town={laid}
            chosen={chosen}
            after={after}
            onChoose={(key, pick) => {
              const next = { ...chosen };
              if (pick === undefined) delete next[key];
              else next[key] = pick;
              setChosen(next);
              setAfter(true);
            }}
            onAfter={setAfter}
          />
          <ul class="legend">
            {Object.entries(TILE_NAMES).map(([letter, name]) => (
              <li key={letter}>
                <i style={{ background: TILE_COLOURS[letter] }} />
                {name}
              </li>
            ))}
            <li>
              <i style={{ background: STEP_COLOUR }} />
              step between blocks
            </li>
            <li>
              <i style={{ background: ARRIVAL_COLOUR }} />
              arrival
            </li>
            <li>
              <i style={{ background: SWAP_COLOUR }} />
              block with swaps
            </li>
          </ul>
        </section>
        <section class="panel">
          <h3>Census</h3>
          <FactList
            facts={{
              Kind: `${town.kind} (${town.reason})`,
              Seat: `${town.x.toFixed(0)}, ${town.z.toFixed(0)}; pad ${town.height.toFixed(1)} m; shore ${town.measured ? 'measured' : 'ESTIMATED'}`,
              Grid: `${grid.columns} x ${grid.rows} blocks, ${grid.fit.toLowerCase()}${grid.columns * grid.rows < grid.nominal[0] * grid.nominal[1] ? ` (shrunk from ${grid.nominal.join(' x ')})` : ''}`,
              Plan: `${town.plan.source}; arrival ${town.arrival.side} at column ${town.arrival.column}`,
              'Largest step': `${grid.largestStep} m`,
              "Water's edge past the waterfront": `${shore} m by row`,
              'Rim clearance': census.rimClearance === null ? 'no canyon near' : `${census.rimClearance} m`,
              Pieces: `${town.pieces.length}, and ${town.edges.length} retaining edge pieces`,
              Services: Object.entries(town.services).map(([service, name]) => `${service}: ${name}, kept by ${town.keepers[service]}`).join('; '),
              Palette: town.palette,
            }}
          />
          <p>
            <a href={reliefUrl({ x: town.x, z: town.z, km: RELIEF_KM })}>See it on the golden seed's relief</a>
          </p>
          <CensusList title="Over water" pieces={census.overWater} detail={piece => `${piece.depth} m deep`} />
          <CensusList title="Off the pad" pieces={census.offPad} detail={piece => `${piece.outside} m outside`} />
          <h3>Problems</h3>
          {census.problems.length ? (
            <ul class="plain">
              {census.problems.map(problem => (
                <li key={problem} class="warning-text">
                  {problem}
                </li>
              ))}
            </ul>
          ) : (
            <p class="muted">None.</p>
          )}
        </section>
      </div>
    </>
  );
}

function CensusList({ title, pieces, detail }: { title: string; pieces: TownDetail['census']['overWater']; detail: (piece: TownDetail['census']['overWater'][number]) => string }) {
  return (
    <>
      <h3>{title}</h3>
      {pieces.length ? (
        <ul class="plain">
          {pieces.map((piece, index) => (
            <li key={index} class="warning-text">
              {piece.piece} at {piece.x}, {piece.z}: {detail(piece)}
            </li>
          ))}
        </ul>
      ) : (
        <p class="muted">None.</p>
      )}
    </>
  );
}

/** The 3D view: one scene kept while flicking, so a town change only swaps what is in it. */
function TownView({ town, ground, kit }: { town: TownDetail; ground: TownGround; kit: Record<string, KitEntry> }) {
  const container = useRef<HTMLDivElement>(null);
  const handle = useRef<TownSceneHandle | null>(null);
  const [failure, setFailure] = useState<string | null>(null);
  const [piecesShown, setPiecesShown] = useState(true);
  const current = useRef({ town, ground });
  current.current = { town, ground };

  useEffect(() => {
    let disposed = false;
    import('../viewer/TownScene')
      .then(({ mountTown }) => {
        if (disposed || !container.current) return;
        handle.current = mountTown(container.current, kit);
        handle.current.show(current.current.town, current.current.ground).catch(err => setFailure(String(err)));
      })
      .catch(err => setFailure(String(err)));
    return () => {
      disposed = true;
      handle.current?.dispose();
      handle.current = null;
    };
  }, [kit]);

  useEffect(() => {
    setFailure(null);
    handle.current?.show(town, ground).catch(err => setFailure(String(err)));
  }, [town]);

  useEffect(() => handle.current?.setPiecesShown(piecesShown), [piecesShown]);

  return (
    <section class="panel">
      <div class="cave-3d-controls">
        <label class="toggle">
          <input type="checkbox" checked={piecesShown} onChange={event => setPiecesShown((event.target as HTMLInputElement).checked)} />
          Kit pieces
        </label>
        <span class="muted">Ground tiles drawn in the plan's colours; the arrival point is the yellow pin.</span>
      </div>
      {failure ? <p class="warning-text">{failure}</p> : null}
      <div class="town-block-canvas" ref={container} />
    </section>
  );
}

/**
 * The town's plan from above in its own frame: land on the left, its water on the right, rows down the page. Each block's ground
 * tiles, its name and level, steps between blocks, building footprints (services outlined), the arrival point; a block links to
 * its page.
 */
function TownPlan({ town, kit }: { town: TownDetail; kit: Record<string, KitEntry> }) {
  const { landward, waterfront, acrossMin, blockMetres, columns, rows } = town.grid;
  const width = columns * blockMetres;
  const depth = rows * blockMetres;
  const x = (along: number) => along - landward;
  const y = (across: number) => across - acrossMin;
  const arrival = toFrame(town, town.arrival.x, town.arrival.z);
  const footprint = (piece: StoodPiece) => {
    const bounds = kit[piece.piece]?.bounds;
    if (!bounds) return null;
    const corners: Array<[number, number]> = [
      [bounds.min[0], bounds.min[2]],
      [bounds.max[0], bounds.min[2]],
      [bounds.max[0], bounds.max[2]],
      [bounds.min[0], bounds.max[2]],
    ];
    return corners
      .map(local => {
        const [wx, wz] = pieceAt(piece, local);
        const at = toFrame(town, wx, wz);
        return `${x(at.along)},${y(at.across)}`;
      })
      .join(' ');
  };
  return (
    <svg
      class="town-plan"
      width={(width + WATER_STRIP_METRES + 2) * PLAN_SCALE}
      height={(depth + 2 * PLAN_MARGIN_METRES) * PLAN_SCALE}
      viewBox={`-1 ${-PLAN_MARGIN_METRES} ${width + WATER_STRIP_METRES + 2} ${depth + 2 * PLAN_MARGIN_METRES}`}
    >
      <rect x={x(waterfront)} y={0} width={WATER_STRIP_METRES} height={depth} fill={TILE_COLOURS.W} opacity={0.5} />
      {town.cells.map(cell =>
        cell.ground.map((line, z) =>
          [...line].map((letter, along) => (
            <rect
              key={`${cell.column}-${cell.row}-${z}-${along}`}
              x={cell.column * blockMetres + along * 2}
              y={cell.row * blockMetres + z * 2}
              width={2}
              height={2}
              fill={TILE_COLOURS[letter] ?? '#f0f'}
            />
          )),
        ),
      )}
      {[...town.pieces, ...town.edges].map((piece, index) => {
        const points = footprint(piece);
        if (!points || piece.kind !== 'building') return null;
        return <polygon key={index} points={points} fill="#c9b99acc" stroke={piece.service ? SERVICE_COLOUR : '#3b3125'} stroke-width={piece.service ? 0.6 : 0.15} />;
      })}
      {town.cells.map(cell => (
        <a key={`${cell.column}-${cell.row}`} href={townBlocksUrl(cell.block)}>
          <title>
            {cell.variant} ({cell.role}) at level {cell.level} m: open the block
          </title>
          <rect
            x={cell.column * blockMetres}
            y={cell.row * blockMetres}
            width={blockMetres}
            height={blockMetres}
            fill="transparent"
            stroke={cell.swaps?.length ? SWAP_COLOUR : '#000a'}
            stroke-width={cell.swaps?.length ? 0.6 : 0.3}
            stroke-dasharray={cell.swaps?.length ? '1.5 1' : undefined}
          />
          <text x={cell.column * blockMetres + 1.2} y={cell.row * blockMetres + 3.2} font-size={2.6} fill="#fff" stroke="#000" stroke-width={0.5} paint-order="stroke">
            {cell.variant}
          </text>
          <text x={cell.column * blockMetres + 1.2} y={cell.row * blockMetres + blockMetres - 1.2} font-size={2.6} fill="#fff" stroke="#000" stroke-width={0.5} paint-order="stroke">
            {cell.level} m
          </text>
        </a>
      ))}
      {steps(town).map(({ a, b, rise }, index) => {
        const vertical = a.row === b.row;
        const along = vertical ? b.column * blockMetres : a.column * blockMetres;
        const across = vertical ? a.row * blockMetres : b.row * blockMetres;
        return (
          <line
            key={index}
            x1={along}
            y1={across}
            x2={vertical ? along : along + blockMetres}
            y2={vertical ? across + blockMetres : across}
            stroke={STEP_COLOUR}
            stroke-width={0.6 + rise * 0.4}
          />
        );
      })}
      <circle cx={x(arrival.along)} cy={y(arrival.across)} r={1.6} fill={ARRIVAL_COLOUR} stroke="#000" stroke-width={0.3} />
    </svg>
  );
}

/**
 * A town's growth by block swaps (#11407): each cell that may swap, with the block it shows (as laid, or one of its swaps), and a
 * toggle between the town before and after the swaps chosen. What decides a swap in the game is still open; the game's own command
 * is craft.town.swap.
 */
function TownSwaps({
  town,
  chosen,
  after,
  onChoose,
  onAfter,
}: {
  town: TownDetail;
  chosen: Record<string, number>;
  after: boolean;
  onChoose: (key: string, pick: number | undefined) => void;
  onAfter: (after: boolean) => void;
}) {
  const swappable = town.cells.filter(cell => cell.swaps?.length);
  return (
    <>
      <h3>Swaps</h3>
      {swappable.length === 0 ? (
        <p class="muted">No block of this town has another with its building slots to swap to.</p>
      ) : (
        <>
          <label class="toggle">
            <input type="checkbox" checked={after} disabled={Object.keys(chosen).length === 0} onChange={event => onAfter((event.target as HTMLInputElement).checked)} />
            After the swaps chosen ({Object.keys(chosen).length}); unchecked, the town as laid
          </label>
          <ul class="plain">
            {swappable.map(cell => {
              const key = cellKey(cell);
              return (
                <li key={key}>
                  <label>
                    {cell.column},{cell.row}{' '}
                    <select
                      value={chosen[key] === undefined ? '' : String(chosen[key])}
                      onChange={event => {
                        const value = (event.target as HTMLSelectElement).value;
                        onChoose(key, value === '' ? undefined : Number(value));
                      }}
                    >
                      <option value="">{cell.variant} (as laid)</option>
                      {cell.swaps!.map((swap, index) => (
                        <option key={swap.variant} value={String(index)}>
                          {swap.variant}
                        </option>
                      ))}
                    </select>
                  </label>
                </li>
              );
            })}
          </ul>
        </>
      )}
    </>
  );
}
