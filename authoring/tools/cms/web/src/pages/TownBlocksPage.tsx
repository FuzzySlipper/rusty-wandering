import { useEffect, useRef, useState } from 'preact/hooks';
import { apiRequest } from '../api';
import { townBlocksUrl } from '../router';
import { Empty, FactList, PageHeading } from '../components/ui';
import type { TownBlockSceneHandle } from '../viewer/TownBlockScene';
import {
  EDGE_COLOURS,
  MARKER_COLOURS,
  TILE_COLOURS,
  TILE_METRES,
  TILE_NAMES,
  byRole,
  doorTile,
  footprintCorners,
  type BlockLayer,
  type TownBlock,
  type TownBlocksDocument,
} from '../townBlocks';

const LAYERS: Array<{ key: BlockLayer; label: string; swatch: string }> = [
  { key: 'pieces', label: 'Kit meshes', swatch: '#c9b99a' },
  { key: 'ground', label: 'Ground tiles', swatch: TILE_COLOURS.Y },
  { key: 'edges', label: 'Edges and street sockets', swatch: EDGE_COLOURS.street },
  { key: 'slots', label: 'Building footprints and doors', swatch: '#6fe0d0' },
  { key: 'markers', label: 'Markers and keepers', swatch: MARKER_COLOURS.arrival },
];
const ALL_LAYERS = Object.fromEntries(LAYERS.map(layer => [layer.key, true])) as Record<BlockLayer, boolean>;
const PLAN_SCALE = 14;
const MINI_SCALE = 5;

/** Town blocks (#11401): every authored 32 m block, flicked through with the arrow keys. */
export function TownBlocksPage({ blockKey }: { blockKey?: string }) {
  const [doc, setDoc] = useState<TownBlocksDocument | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    apiRequest<TownBlocksDocument>('/api/towns/blocks').then(setDoc).catch(err => setError(String(err)));
  }, []);

  const order = doc ? byRole(doc.blocks).flatMap(([, blocks]) => blocks) : [];
  const block = order.find(candidate => candidate.key === blockKey) ?? order[0];
  useEffect(() => {
    if (!block) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.target instanceof HTMLInputElement || event.target instanceof HTMLSelectElement) return;
      const step = event.key === 'ArrowRight' || event.key === 'j' ? 1 : event.key === 'ArrowLeft' || event.key === 'k' ? -1 : 0;
      if (!step) return;
      const next = order[(order.indexOf(block) + step + order.length) % order.length];
      window.location.hash = townBlocksUrl(next.key);
      event.preventDefault();
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [block?.key, order.length]);

  if (error) return <Empty>The town blocks could not be read ({error}).</Empty>;
  if (!doc) return <p class="muted">Loading town blocks…</p>;
  if (!block) return <Empty>No town blocks yet under content/game/towns/blocks.</Empty>;
  return (
    <>
      <PageHeading
        title="Town blocks"
        intro={
          <>
            The 32 m blocks towns are laid from (#11401): ground in 2 m tiles, street sockets at the middle of each street side, building slots an
            interior fills, kit pieces and markers. Each file is <code>content/game/towns/blocks/&lt;key&gt;.json</code>; the format is in{' '}
            <code>authoring/tools/towns/README.md</code>, and <code>tests/Towns</code> holds every block to its rules. ← and → (or j and k) flick
            between blocks.
          </>
        }
      />
      <div class="town-blocks">
        <nav class="town-block-list" aria-label="Town blocks">
          {byRole(doc.blocks).map(([role, blocks]) => (
            <section key={role}>
              <h3>{role}</h3>
              {blocks.map(candidate => (
                <a key={candidate.key} href={townBlocksUrl(candidate.key)} aria-current={candidate.key === block.key ? 'page' : undefined}>
                  <TilePlan block={candidate} scale={MINI_SCALE} />
                  <span>
                    {candidate.key}
                    {candidate.error || candidate.missing?.length ? <small class="warning-text">needs fixing</small> : null}
                  </span>
                </a>
              ))}
            </section>
          ))}
        </nav>
        <div class="town-block-main">
          <BlockDetail block={block} doc={doc} />
        </div>
      </div>
    </>
  );
}

function BlockDetail({ block, doc }: { block: TownBlock; doc: TownBlocksDocument }) {
  if (block.error) return <Empty>{block.file}: {block.error}</Empty>;
  const buildings = block.buildings ?? [];
  const pieces = block.pieces ?? [];
  const markers = block.markers ?? [];
  const counts = new Map<string, number>();
  for (const row of block.ground) for (const letter of row) counts.set(letter, (counts.get(letter) ?? 0) + 1);
  return (
    <>
      <h2>{block.key}</h2>
      {block.missing?.length ? <p class="warning-text">Not in the kit: {block.missing.join(', ')}</p> : null}
      <BlockScene block={block} doc={doc} />
      <div class="town-block-columns">
        <section class="panel">
          <h3>Plan</h3>
          <TilePlan block={block} scale={PLAN_SCALE} detail doc={doc} />
          <ul class="legend">
            {Object.entries(TILE_NAMES).map(([letter, name]) => (
              <li key={letter}>
                <i style={{ background: TILE_COLOURS[letter] }} />
                {letter} {name}
              </li>
            ))}
            {Object.entries(EDGE_COLOURS).map(([edge, colour]) => (
              <li key={edge}>
                <i style={{ background: colour }} />
                {edge} edge
              </li>
            ))}
          </ul>
        </section>
        <section class="panel">
          <h3>Facts</h3>
          <FactList
            facts={{
              Role: block.role,
              Size: `${(block.size ?? [1, 1]).join(' x ')} blocks`,
              Edges: (['north', 'east', 'south', 'west'] as const).map(side => `${side} ${block.edges[side]}`).join(', '),
              Ground: [...counts.entries()].map(([letter, count]) => `${count} ${TILE_NAMES[letter] ?? letter}`).join(', '),
              File: block.file,
            }}
          />
          <h3>Buildings</h3>
          {buildings.length ? (
            <ul class="plain">
              {buildings.map(building => (
                <li key={building.slot}>
                  <b>{building.slot}</b> ({building.type}{building.service ? `, ${building.service}` : ''}): {building.footprint.join(' x ')} m at {building.at.join(', ')}, yaw{' '}
                  {building.yaw ?? 0}; filled by {building.fill.join(' or ') || 'nothing'}
                </li>
              ))}
            </ul>
          ) : (
            <p class="muted">None.</p>
          )}
          <h3>Pieces</h3>
          {pieces.length ? (
            <ul class="plain">
              {pieces.map((piece, index) => (
                <li key={index}>
                  {piece.piece} at {piece.at.join(', ')}
                  {piece.yaw ? `, yaw ${piece.yaw}` : ''}
                  {piece.attached ? ' (attached)' : ''}
                </li>
              ))}
            </ul>
          ) : (
            <p class="muted">None.</p>
          )}
          <h3>Markers</h3>
          {markers.length ? (
            <ul class="plain">
              {markers.map((marker, index) => (
                <li key={index}>
                  {marker.kind} at {marker.at.join(', ')}
                  {marker.yaw ? `, yaw ${marker.yaw}` : ''}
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

/** The 3D view: one scene kept while flicking, so a block change only swaps what is in it. */
function BlockScene({ block, doc }: { block: TownBlock; doc: TownBlocksDocument }) {
  const container = useRef<HTMLDivElement>(null);
  const handle = useRef<TownBlockSceneHandle | null>(null);
  const [layers, setLayers] = useState(ALL_LAYERS);
  const [failure, setFailure] = useState<string | null>(null);
  const current = useRef(block);
  current.current = block;

  useEffect(() => {
    let disposed = false;
    import('../viewer/TownBlockScene')
      .then(({ mountTownBlocks }) => {
        if (disposed || !container.current) return;
        handle.current = mountTownBlocks(container.current, doc.kit);
        handle.current.setLayers(layers);
        handle.current.show(current.current).catch(err => setFailure(String(err)));
      })
      .catch(err => setFailure(String(err)));
    return () => {
      disposed = true;
      handle.current?.dispose();
      handle.current = null;
    };
  }, [doc]);

  useEffect(() => {
    setFailure(null);
    handle.current?.show(block).catch(err => setFailure(String(err)));
  }, [block.key]);

  useEffect(() => handle.current?.setLayers(layers), [layers]);

  return (
    <section class="panel">
      <div class="cave-3d-controls">
        {LAYERS.map(layer => (
          <label key={layer.key} class="toggle">
            <input type="checkbox" checked={layers[layer.key]} onChange={event => setLayers({ ...layers, [layer.key]: (event.target as HTMLInputElement).checked })} />
            <i style={{ background: layer.swatch }} />
            {layer.label}
          </label>
        ))}
      </div>
      {failure ? <p class="warning-text">{failure}</p> : null}
      <div class="town-block-canvas" ref={container} />
    </section>
  );
}

/** The block from above in SVG: ground tiles, edge bars, and with detail the footprints, doors, pieces and markers. */
function TilePlan({ block, scale, detail = false, doc }: { block: TownBlock; scale: number; detail?: boolean; doc?: TownBlocksDocument }) {
  if (block.error || !block.ground?.length) return <svg class="town-plan" width={16 * scale} height={16 * scale} />;
  const rows = block.ground.length;
  const columns = block.ground[0].length;
  const width = columns * TILE_METRES;
  const depth = rows * TILE_METRES;
  const bar = detail ? 0.6 : 1;
  const edgeLines = {
    north: [0, 0, width, 0],
    east: [width, 0, width, depth],
    south: [0, depth, width, depth],
    west: [0, 0, 0, depth],
  } as const;
  return (
    <svg class="town-plan" width={columns * TILE_METRES * scale * 0.5} height={rows * TILE_METRES * scale * 0.5} viewBox={`-1 -1 ${width + 2} ${depth + 2}`}>
      {block.ground.map((row, r) =>
        [...row].map((letter, c) => (
          <rect key={`${r}-${c}`} x={c * TILE_METRES} y={r * TILE_METRES} width={TILE_METRES} height={TILE_METRES} fill={TILE_COLOURS[letter] ?? '#f0f'} stroke={detail ? '#0002' : 'none'} stroke-width={0.05} />
        )),
      )}
      {(Object.keys(edgeLines) as Array<keyof typeof edgeLines>).map(side => {
        const [x1, y1, x2, y2] = edgeLines[side];
        return <line key={side} x1={x1} y1={y1} x2={x2} y2={y2} stroke={EDGE_COLOURS[block.edges[side]] ?? '#f0f'} stroke-width={bar} />;
      })}
      {detail &&
        (block.buildings ?? []).map(building => {
          const entrance = doc?.kit[building.fill[0]]?.entrance;
          const door = entrance ? doorTile(building, entrance) : null;
          return (
            <g key={building.slot}>
              <polygon points={footprintCorners(building).map(([x, z]) => `${x},${z}`).join(' ')} fill="#6fe0d022" stroke="#6fe0d0" stroke-width={0.15} />
              <text x={building.at[0]} y={building.at[1]} font-size={1.4} fill="#e8fff9" text-anchor="middle">
                {building.slot}
              </text>
              {door ? <circle cx={door[0]} cy={door[1]} r={0.45} fill="#6fe0d0" /> : null}
            </g>
          );
        })}
      {detail &&
        (block.pieces ?? []).map((piece, index) => {
          const bounds = doc?.kit[piece.piece]?.bounds;
          if (!bounds) return <circle key={index} cx={piece.at[0]} cy={piece.at[1]} r={0.4} fill="#f0f" />;
          const yaw = piece.yaw ?? 0;
          // SVG turns clockwise from +x toward +y (+z here); the block's yaw turns +z toward +x, so it is the negation.
          return (
            <rect
              key={index}
              x={bounds.min[0]}
              y={bounds.min[2]}
              width={bounds.max[0] - bounds.min[0]}
              height={bounds.max[2] - bounds.min[2]}
              transform={`translate(${piece.at[0]} ${piece.at[1]}) rotate(${-yaw})`}
              fill={piece.attached ? '#c9b99a55' : '#c9b99a99'}
              stroke="#3b3125"
              stroke-width={0.08}
            />
          );
        })}
      {detail &&
        (block.markers ?? []).map((marker, index) => (
          <circle key={index} cx={marker.at[0]} cy={marker.at[1]} r={0.55} fill={MARKER_COLOURS[marker.kind] ?? '#f0f'} stroke="#000" stroke-width={0.08} />
        ))}
    </svg>
  );
}
