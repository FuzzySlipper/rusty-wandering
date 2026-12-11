import { useEffect, useRef, useState } from 'preact/hooks';
import { apiRequest } from '@asset-studio/plugin-kit';
import { townBlocksUrl } from '../router';
import { useFlick } from '../host/kit';
import { Empty, FactList, PageHeading } from '../host/ui';
import type { BlockEditing, TownBlockSceneHandle } from '../viewer/TownBlockScene';
import { BLOCK_LAYERS, moved } from '../viewer/townBlockAdapter';
import { BlockEditPanel, painted } from './TownBlockEdit';
import { BlockDrafts, drafted, type BlockDraft } from '../townBlockDrafts';
import {
  EDGE_COLOURS,
  MARKER_COLOURS,
  TILE_COLOURS,
  TILE_METRES,
  TILE_NAMES,
  byRole,
  doorTile,
  fits,
  footprintCorners,
  fillDesigns,
  paletteSets,
  variantCount,
  UPKEEP,
  WEALTH,
  wealthSets,
  slotInterior,
  type BlockLayer,
  type TownBlock,
  type TownBlocksDocument,
  type TownInterior,
} from '../townBlocks';

const ALL_LAYERS = Object.fromEntries(BLOCK_LAYERS.map(layer => [layer.id, true])) as Record<BlockLayer, boolean>;
const PLAN_SCALE = 14;
const MINI_SCALE = 5;
/** An interior's page key: the Town blocks page lists interiors after the blocks, under their own keys (#11406). */
const INTERIOR = 'interior:';

/** Town blocks (#11401): every authored 32 m block, flicked through with the arrow keys. */
export function TownBlocksPage({ blockKey }: { blockKey?: string }) {
  const [doc, setDoc] = useState<TownBlocksDocument | null>(null);
  const [error, setError] = useState<string | null>(null);
  const load = () => apiRequest<TownBlocksDocument>('/api/towns/blocks').then(setDoc);
  useEffect(() => {
    load().catch(err => setError(String(err)));
  }, []);
  // Editing (#11517): a draft a block, kept while the page is open; the selected element and the ground brush.
  const drafts = useRef(new BlockDrafts()).current;
  const [editing, setEditing] = useState(false);
  const [allowMain, setAllowMain] = useState(false);
  const [, setRevision] = useState(0);
  const changed = () => setRevision(revision => revision + 1);
  const [selected, setSelected] = useState<string | null>(null);
  const [brush, setBrush] = useState('Y');

  const interiors = doc ? [...(doc.interiors ?? [])].sort((a, b) => a.trade.localeCompare(b.trade) || a.key.localeCompare(b.key)) : [];
  const order = doc ? [...byRole(doc.blocks).flatMap(([, blocks]) => blocks.map(block => block.key)), ...interiors.map(interior => INTERIOR + interior.key)] : [];
  const chosen = order.find(key => key === blockKey) ?? order[0];
  const block = doc?.blocks.find(candidate => candidate.key === chosen);
  const interior = interiors.find(candidate => INTERIOR + candidate.key === chosen);
  useFlick(order, chosen, townBlocksUrl);
  useEffect(() => setSelected(null), [chosen]);
  const onWorktree = Boolean(doc?.editing?.worktree);
  const editable = Boolean(block && !block.error && editing && (onWorktree || allowMain));
  const stack = editable && block ? drafts.for(block) : null;
  const shown = block ? drafted(block, stack) : undefined;
  const edit = (next: BlockDraft | null) => {
    if (!stack || !next) return;
    stack.push(next);
    changed();
  };

  if (error) return <Empty>The town blocks could not be read ({error}).</Empty>;
  if (!doc) return <p class="muted">Loading town blocks…</p>;
  if (!block && !interior) return <Empty>No town blocks yet under content/game/towns/blocks.</Empty>;
  return (
    <>
      <PageHeading
        title="Town blocks"
        intro={
          <>
            The 32 m blocks towns are laid from (#11401): ground in 2 m tiles, street sockets at the middle of each street side, building slots an
            interior fills, kit pieces and markers. Each file is <code>content/game/towns/blocks/&lt;key&gt;.json</code>; the format is in{' '}
            <code>authoring/tools/towns/README.md</code>, and <code>tests/Towns</code> holds every block to its rules. Interior blocks (#11406),
            <code>content/game/towns/interiors/&lt;key&gt;.json</code>, fill a stall's or the inn's room for its trade; a block shows its rooms
            filled by the first interior that fits, and each interior shows standing in every building it fits. The arrow keys (or j and k) flick
            between blocks and interiors.
          </>
        }
      />
      <div class="town-blocks">
        <nav class="town-block-list" aria-label="Town blocks">
          {byRole(doc.blocks).map(([role, blocks]) => (
            <section key={role}>
              <h3>{role}</h3>
              {blocks.map(candidate => (
                <a key={candidate.key} href={townBlocksUrl(candidate.key)} aria-current={candidate.key === chosen ? 'page' : undefined}>
                  <TilePlan block={candidate} scale={MINI_SCALE} />
                  <span>
                    {candidate.key}
                    {candidate.error || candidate.missing?.length ? <small class="warning-text">needs fixing</small> : null}
                    {drafts.dirty(candidate.key) ? <small class="warning-text">unsaved</small> : null}
                  </span>
                </a>
              ))}
            </section>
          ))}
          {interiors.length ? (
            <section>
              <h3>interiors</h3>
              {interiors.map(candidate => (
                <a key={candidate.key} href={townBlocksUrl(INTERIOR + candidate.key)} aria-current={INTERIOR + candidate.key === chosen ? 'page' : undefined}>
                  <span>
                    {candidate.key}
                    <small class="muted">{candidate.trade}</small>
                    {candidate.error || candidate.missing?.length ? <small class="warning-text">needs fixing</small> : null}
                  </span>
                </a>
              ))}
            </section>
          ) : null}
        </nav>
        <div class="town-block-main">
          {block && !block.error ? (
            <div class="cave-3d-controls town-block-editing">
              <label class="toggle">
                <input type="checkbox" checked={editing} onChange={event => setEditing((event.target as HTMLInputElement).checked)} />
                Edit this block
              </label>
              {editing && !onWorktree ? (
                <label class="toggle">
                  <input type="checkbox" checked={allowMain} onChange={event => setAllowMain((event.target as HTMLInputElement).checked)} />
                  Unlock the shared main checkout (a save changes the file there; a worktree, &amp;wt=, is the usual place to edit)
                </label>
              ) : null}
            </div>
          ) : null}
          <BlockScene
            block={shown}
            interior={interior}
            doc={doc}
            editing={
              stack
                ? {
                    onSelect: setSelected,
                    onMove: (id, at, yaw) => edit(moved(drafted(block!, stack), id, at, yaw) as BlockDraft),
                  }
                : null
            }
            selected={selected}
          />
          {stack && block ? (
            <BlockEditPanel
              block={block}
              doc={doc}
              stack={stack}
              changed={changed}
              selected={selected}
              select={setSelected}
              brush={brush}
              setBrush={setBrush}
              allowMain={allowMain}
              onSaved={async submitted => {
                const listed = await apiRequest<TownBlocksDocument>('/api/towns/blocks');
                setDoc(listed);
                const saved = listed.blocks.find(candidate => candidate.key === block.key);
                if (saved) drafts.saved(saved, submitted);
                changed();
              }}
            />
          ) : null}
          {shown ? <BlockDetail block={shown} doc={doc} onTile={stack ? (row, column) => edit(painted(stack.current, row, column, brush)) : undefined} /> : null}
          {interior ? <InteriorDetail interior={interior} doc={doc} /> : null}
        </div>
      </div>
    </>
  );
}

function BlockDetail({ block, doc, onTile }: { block: TownBlock; doc: TownBlocksDocument; onTile?: (row: number, column: number) => void }) {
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
      <div class="town-block-columns">
        <section class="panel">
          <h3>Plan</h3>
          <TilePlan block={block} scale={PLAN_SCALE} detail doc={doc} onTile={onTile} />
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
                  {building.yaw ?? 0}; filled by {fillDesigns(building, doc.kit).join('; or ') || 'nothing'}
                  {slotInterior(building, doc) ? (
                    <>
                      , shown with <a href={townBlocksUrl(INTERIOR + slotInterior(building, doc)!.key)}>{slotInterior(building, doc)!.key}</a>
                    </>
                  ) : null}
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

/** An interior block (#11406): its trade, the room it needs, its fittings, and the buildings whose rooms it fits. */
function InteriorDetail({ interior, doc }: { interior: TownInterior; doc: TownBlocksDocument }) {
  if (interior.error) return <Empty>{interior.file}: {interior.error}</Empty>;
  const buildings = Object.entries(doc.kit).filter(([, entry]) => fits(interior, entry)).map(([key]) => key);
  return (
    <>
      <h2>
        {interior.key} <small class="muted">{interior.trade}</small>
      </h2>
      {interior.missing?.length ? <p class="warning-text">Not in the kit: {interior.missing.join(', ')}</p> : null}
      <section class="panel">
        <h3>Facts</h3>
        <FactList
          facts={{
            Trade: interior.trade,
            Room: `${interior.space[0]} m across, ${interior.space[1]} m high, ${interior.space[2]} m out from the back wall`,
            Fits: buildings.join(', ') || 'no building yet',
            File: interior.file,
          }}
        />
        <h3>Pieces</h3>
        <ul class="plain">
          {interior.pieces.map((piece, index) => (
            <li key={index}>
              {piece.piece} at {piece.at.join(', ')}
              {piece.yaw ? `, yaw ${piece.yaw}` : ''}
            </li>
          ))}
        </ul>
      </section>
    </>
  );
}

/**
 * The 3D view: one scene kept while flicking, so a block or interior change only swaps what is in it. An interior stands in one
 * of the buildings it fits, picked under the view.
 */
function BlockScene({
  block,
  interior,
  doc,
  editing,
  selected,
}: {
  block?: TownBlock;
  interior?: TownInterior;
  doc: TownBlocksDocument;
  editing: BlockEditing | null;
  selected: string | null;
}) {
  const container = useRef<HTMLDivElement>(null);
  const handle = useRef<TownBlockSceneHandle | null>(null);
  const [layers, setLayers] = useState(ALL_LAYERS);
  const [failure, setFailure] = useState<string | null>(null);
  const [building, setBuilding] = useState<string | null>(null);
  const [wealth, setWealth] = useState<string>('');
  const sets = wealthSets(doc.kit, wealth || undefined);
  const [set, setSet] = useState<string>('');
  const [upkeep, setUpkeep] = useState<string>('kept');
  const variants = variantCount(doc.kit);
  const [variant, setVariant] = useState(1);
  const hosts = interior ? Object.entries(doc.kit).filter(([, entry]) => fits(interior, entry)).map(([key]) => key) : [];
  const host = building && hosts.includes(building) ? building : hosts[0];
  const showing = { block, interior, host, set, variant, upkeep };
  const current = useRef(showing);
  current.current = showing;
  const shown = (scene: TownBlockSceneHandle) => {
    const { block: b, interior: i, host: h, set: s, variant: v, upkeep: u } = current.current;
    return b ? scene.show(b, { set: s || undefined, variant: v, upkeep: u }, doc.generated) : i && h ? scene.showInterior(i, h) : Promise.resolve();
  };
  // The scene's editing callbacks read the latest page state through a ref, since the scene keeps the object it is handed.
  const callbacks = useRef(editing);
  callbacks.current = editing;
  const isEditing = Boolean(editing);

  useEffect(() => {
    let disposed = false;
    import('../viewer/TownBlockScene')
      .then(({ mountTownBlocks }) => {
        if (disposed || !container.current) return;
        handle.current = mountTownBlocks(container.current, doc.kit, doc.interiors ?? []);
        handle.current.setLayers(layers);
        applyEditing(handle.current);
        shown(handle.current).catch(err => setFailure(String(err)));
      })
      .catch(err => setFailure(String(err)));
    return () => {
      disposed = true;
      handle.current?.dispose();
      handle.current = null;
    };
  }, [doc]);

  // A draft's every change re-shows it: the kit meshes come from the host's cache, so only the changed block is rebuilt.
  const drawn = block ? JSON.stringify([block.key, block.size, block.edges, block.ground, block.buildings, block.pieces, block.markers]) : '';
  useEffect(() => {
    setFailure(null);
    if (handle.current) shown(handle.current).catch(err => setFailure(String(err)));
  }, [drawn, interior?.key, host, set, variant, upkeep]);

  const applyEditing = (scene: TownBlockSceneHandle) =>
    scene.setEditing(
      callbacks.current
        ? { onSelect: id => callbacks.current?.onSelect(id), onMove: (id, at, yaw) => callbacks.current?.onMove(id, at, yaw) }
        : null,
    );
  useEffect(() => {
    if (handle.current) applyEditing(handle.current);
  }, [isEditing]);
  useEffect(() => handle.current?.select(isEditing ? selected : null), [selected, isEditing]);

  useEffect(() => handle.current?.setLayers(layers), [layers]);

  return (
    <section class="panel">
      <div class="cave-3d-controls">
        {BLOCK_LAYERS.map(layer => (
          <label key={layer.id} class="toggle">
            <input type="checkbox" checked={layers[layer.id]} onChange={event => setLayers({ ...layers, [layer.id]: (event.target as HTMLInputElement).checked })} />
            <i style={{ background: layer.color }} />
            {layer.label}
          </label>
        ))}
      </div>
      {block && paletteSets(doc.kit).length ? (
        <div class="cave-3d-controls">
          <span class="muted">Wealth (#11486):</span>
          {['', ...WEALTH].map(name => (
            <label key={name || 'any'} class="toggle">
              <input
                type="radio"
                name="building-wealth"
                checked={name === wealth}
                onChange={() => {
                  setWealth(name);
                  if (set && !wealthSets(doc.kit, name || undefined).includes(set)) setSet('');
                }}
              />
              {name || 'any'}
            </label>
          ))}
        </div>
      ) : null}
      {block && sets.length ? (
        <div class="cave-3d-controls">
          <span class="muted">Buildings (#11468):</span>
          {['', ...sets].map(name => (
            <label key={name || 'first'} class="toggle">
              <input type="radio" name="palette-set" checked={name === set} onChange={() => setSet(name)} />
              {name || 'first fill'}
            </label>
          ))}
        </div>
      ) : null}
      {block && set && variants > 1 ? (
        <div class="cave-3d-controls">
          <span class="muted">Variant (#11488):</span>
          {Array.from({ length: variants }, (_, index) => index + 1).map(n => (
            <label key={n} class="toggle">
              <input type="radio" name="building-variant" checked={n === variant} onChange={() => setVariant(n)} />
              {n}
            </label>
          ))}
          <span class="muted">a design with fewer shows its first</span>
        </div>
      ) : null}
      {block && set ? (
        <div class="cave-3d-controls">
          <span class="muted">Upkeep (#11486):</span>
          {UPKEEP.map(level => (
            <label key={level} class="toggle">
              <input type="radio" name="building-upkeep" checked={level === upkeep} onChange={() => setUpkeep(level)} />
              {level}
            </label>
          ))}
        </div>
      ) : null}
      {interior ? (
        <div class="cave-3d-controls">
          {hosts.map(key => (
            <label key={key} class="toggle">
              <input type="radio" name="interior-building" checked={key === host} onChange={() => setBuilding(key)} />
              in {key}
            </label>
          ))}
        </div>
      ) : null}
      {failure ? <p class="warning-text">{failure}</p> : null}
      <div class="town-block-canvas" ref={container} />
    </section>
  );
}

/** The block from above in SVG: ground tiles, edge bars, and with detail the footprints, doors, pieces and markers. */
function TilePlan({
  block,
  scale,
  detail = false,
  doc,
  onTile,
}: {
  block: TownBlock;
  scale: number;
  detail?: boolean;
  doc?: TownBlocksDocument;
  /** Painting the ground while editing: a click, or a drag with the button held, sets each tile it crosses. */
  onTile?: (row: number, column: number) => void;
}) {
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
          <rect
            key={`${r}-${c}`}
            x={c * TILE_METRES}
            y={r * TILE_METRES}
            width={TILE_METRES}
            height={TILE_METRES}
            fill={TILE_COLOURS[letter] ?? '#f0f'}
            stroke={detail ? '#0002' : 'none'}
            stroke-width={0.05}
            class={onTile ? 'paintable' : undefined}
            onPointerDown={onTile ? () => onTile(r, c) : undefined}
            onPointerEnter={onTile ? event => event.buttons === 1 && onTile(r, c) : undefined}
          />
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
