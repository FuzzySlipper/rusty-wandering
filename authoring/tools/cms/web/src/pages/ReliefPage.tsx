import { useEffect, useRef, useState } from 'preact/hooks';
import { apiRequest } from '../api';
import { atlasUrl, influencesUrl, reliefUrl } from '../router';
import { cellCentre, cellMetres, digitsFor, gridRef, parseGridRef } from '../atlas/gridRef';
import type { GoldenOverview } from '../types';
import { Empty } from '../components/ui';
import { useSessionState } from '../useSessionState';
import { CHANGE_FULL_METRES, LOWERED_COLOUR, RAISED_COLOUR, biomeDrape, changeDrape, changeDrapeOf, footprintDrape, rockDrape, type Drape } from '../relief/drapes';
import { decodeReliefTile, ruleEffect, switchedOff } from '../relief/grounds';
import type { ReliefLine, ReliefSceneHandle, ReliefView, WalkedStatus } from '../viewer/ReliefScene';

/** The parts of an influences export (#11227) the relief view reads. */
interface InfluenceExport {
  available: boolean;
  export?: string;
  exports?: string[];
  mediaBase?: string;
  manifest?: {
    world: { design: string | null; proposal?: boolean; rockKinds: Array<{ name: string; colour: string }> };
    pixels: number;
    metresPerPixel: number;
    base: { elevation: string; biome: string; water: string; rock: string };
    canyons?: { file?: string };
    ancientTowers?: Array<{ x: number; z: number; elevation: number }>;
    rules: Array<{
      id: string;
      group: string;
      name: string;
      layers: { weight?: string };
      off?: { layers?: { elevation: string; biome: string }; changedKm2?: number; meanChangeMetres?: number };
    }>;
  };
}

/** The walked relief (#11264) as the CMS serves it: golden-seed relief's manifest, and whether it matches the export. */
interface WalkedRelief {
  available: boolean;
  command: string;
  matchesExport?: boolean | null;
  manifest?: { format: number; step: number; spacing: number; side: number; tiles: Array<[number, number]>; bytes: number; seconds: { total: number } };
}

/** The walked relief encoding the view reads (golden-seed ReliefExport's manifest format). */
const WALKED_FORMAT = 1;

type Ground = 'game' | 'base' | 'off' | 'proposal';
type DrapeMode = 'biome' | 'height' | 'rock' | 'footprint' | 'rule-effect' | 'proposal-change';

const GAME_EXPORT = 'influences';
const DEFAULT_EXAGGERATION = 6;
/** The seam wall's colour in the scene (ReliefScene SEAM_COLOUR), for its swatch. */
const SEAM_SWATCH = '#c770c9';
const MAX_EXAGGERATION = 30;
const DEFAULT_RULE = 'belt:0';
const RIVER_COLOUR = 'rgba(120, 200, 255, 0.85)';
const RIVER_WIDTH = 1.6;
const CANYON_WIDTH = 3;
const CANYON_COLOURS: Record<string, string> = { Natural: 'rgba(255, 120, 60, 0.95)', Ruin: 'rgba(220, 90, 255, 0.95)' };
/** The view's place in the address is rewritten this long after the camera stops. */
const VIEW_SETTLE_MS = 400;
/** A reference is given to a cell about this many times smaller than the camera's distance (#11265): 1.6 km at 100 km. */
const REFERENCE_SHARE = 20;
/** Going to a reference views its cell from this many times its side, and never nearer than this (km). */
const GOTO_DISTANCE_PER_CELL = 12;
const GOTO_NEAREST_KM = 1.5;
/** A press that moves no farther than this (px) is a click, which copies the reference under it. */
const CLICK_PIXELS = 4;
const COPIED_MS = 1500;

// Rasters and JSON are read once a session: switching back and forth reuses them.
const cache = new Map<string, Promise<unknown>>();
function once<T>(key: string, load: () => Promise<T>): Promise<T> {
  if (!cache.has(key)) cache.set(key, load().catch(error => (cache.delete(key), Promise.reject(error))));
  return cache.get(key) as Promise<T>;
}
const bytes = (url: string) =>
  once(url, async () => {
    const response = await fetch(url);
    if (!response.ok) throw new Error(`${url}: ${response.status}`);
    return response.arrayBuffer();
  });
const floats = async (url: string) => new Float32Array(await bytes(url));
const octets = async (url: string) => new Uint8Array(await bytes(url));
const influences = (name: string) => once(`influences:${name}`, () => apiRequest<InfluenceExport>(`/api/golden/influences?export=${encodeURIComponent(name)}`));

export function ReliefPage({ initialView }: { initialView?: ReliefView }) {
  const [overview, setOverview] = useState<GoldenOverview | null>(null);
  const [game, setGame] = useState<InfluenceExport | null>(null);
  const [proposal, setProposal] = useState<InfluenceExport | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [ground, setGround] = useSessionState<Ground>('relief-ground', 'game');
  const [alternative, setAlternative] = useSessionState<'off' | 'proposal'>('relief-alternative', 'off');
  const [ruleId, setRuleId] = useSessionState('relief-rule', DEFAULT_RULE);
  const [proposalName, setProposalName] = useSessionState<string | null>('relief-proposal', null);
  const [drapeMode, setDrapeMode] = useSessionState<DrapeMode>('relief-drape', 'biome');
  const [exaggeration, setExaggeration] = useSessionState('relief-exaggeration', DEFAULT_EXAGGERATION);
  const [lines, setLines] = useSessionState('relief-lines', { rivers: true, canyons: true, crowns: true });
  const [status, setStatus] = useState('');
  const [relief, setRelief] = useState<WalkedRelief | null>(null);
  const [walkedOn, setWalkedOn] = useSessionState('relief-walked', true);
  const [seamMarked, setSeamMarked] = useSessionState('relief-seam-marked', true);
  const [walkedStatus, setWalkedStatus] = useState<WalkedStatus | null>(null);
  const [gridShown, setGridShown] = useSessionState('relief-grid', true);
  const [pointer, setPointer] = useState<{ x: number; z: number } | null>(null);
  const [centre, setCentre] = useState<{ x: number; z: number; km: number } | null>(null);
  const [target, setTarget] = useState('');
  const [targetError, setTargetError] = useState<string | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const host = useRef<HTMLDivElement>(null);
  const [scene, setScene] = useState<ReliefSceneHandle | null>(null);

  useEffect(() => {
    Promise.all([apiRequest<GoldenOverview>('/api/golden'), influences(GAME_EXPORT)])
      .then(([found, design]) => {
        setOverview(found);
        setGame(design);
      })
      .catch(err => setError(err instanceof Error ? err.message : String(err)));
    apiRequest<WalkedRelief>('/api/golden/relief')
      .then(setRelief)
      .catch(() => setRelief(null));
  }, []);

  const proposals = (game?.exports ?? []).filter(name => name !== GAME_EXPORT);
  const chosenProposal = proposalName && proposals.includes(proposalName) ? proposalName : (proposals[0] ?? null);
  useEffect(() => {
    if (!chosenProposal) return setProposal(null);
    influences(chosenProposal).then(setProposal).catch(err => setError(err instanceof Error ? err.message : String(err)));
  }, [chosenProposal]);

  const world = overview?.manifest?.world;
  const manifest = game?.manifest;
  const rules = manifest?.rules.filter(rule => rule.off?.layers || rule.layers.weight) ?? [];
  const rule = rules.find(item => item.id === ruleId) ?? rules[0];
  // The ground falls back to the game's design when what it asks for is missing.
  const shown: Ground = ground === 'off' && !rule?.off?.layers ? 'base' : ground === 'proposal' && !proposal?.manifest ? 'base' : ground;

  // three.js loads as its own chunk the first time the view opens.
  useEffect(() => {
    if (!world || !host.current) return;
    let cancelled = false;
    let mounted: ReliefSceneHandle | null = null;
    void import('../viewer/ReliefScene')
      .then(module => {
        if (cancelled || !host.current) return;
        mounted = module.mountRelief(host.current, world.radius, world.waterLevel, initialView ?? null);
        setScene(mounted);
      })
      .catch(err => setError(err instanceof Error ? err.message : String(err)));
    return () => {
      cancelled = true;
      mounted?.dispose();
      setScene(null);
    };
  }, [world]);

  // Keep the address on the camera, so a view can be linked or reopened in the atlas.
  useEffect(() => {
    const element = host.current;
    if (!scene || !element) return;
    let timer = 0;
    const settle = () => {
      window.clearTimeout(timer);
      timer = window.setTimeout(() => history.replaceState(null, '', reliefUrl(scene.view())), VIEW_SETTLE_MS);
    };
    element.addEventListener('pointerup', settle);
    element.addEventListener('wheel', settle, { passive: true });
    return () => {
      window.clearTimeout(timer);
      element.removeEventListener('pointerup', settle);
      element.removeEventListener('wheel', settle);
    };
  }, [scene]);

  // The ground, its drape and its lines, as the controls ask.
  useEffect(() => {
    if (!scene || !overview?.manifest || !game?.manifest || !world) return;
    const golden = overview.mediaBase ?? '/media/golden/';
    const gameBase = game.mediaBase!;
    const design = shown === 'proposal' ? proposal! : game;
    const designBase = design.mediaBase!;
    const designManifest = design.manifest!;
    const colours = world.biomeColours ?? [];
    const waterColours = { lake: world.mapColours?.lake ?? '#335f74', river: world.mapColours?.river ?? '#3f7378' };
    const rockColours = designManifest.world.rockKinds.map(kind => kind.colour);
    let cancelled = false;

    async function heights(which: Ground): Promise<Float32Array> {
      if (which === 'game') return floats(`${golden}continent/elevation.f32`);
      if (which === 'off') {
        // The off raster is a difference, not a height: the switched-off ground is the game's design moved by it.
        const offFile = `${gameBase}${rule!.off!.layers!.elevation}`;
        return once(`switched-off:${offFile}`, async () => switchedOff(await heights('base'), await floats(offFile)));
      }
      if (which === 'proposal') return floats(`${proposal!.mediaBase}${proposal!.manifest!.base.elevation}`);
      return floats(`${gameBase}${game!.manifest!.base.elevation}`);
    }

    async function drape(): Promise<{ drape: Drape | null; note: string }> {
      switch (drapeMode) {
        case 'height':
          return { drape: null, note: 'Height bands, a contour every 100 m.' };
        case 'rock':
          return { drape: rockDrape(await octets(`${designBase}rock.u8`), rockColours), note: 'Rock kinds of the design shown.' };
        case 'footprint': {
          const designRule = designManifest.rules.find(item => item.id === rule?.id);
          if (!designRule?.layers.weight) return { drape: null, note: `${rule?.name ?? 'This rule'} has no footprint here; height bands instead.` };
          const biome = await octets(`${golden}continent/biome.u8`);
          return { drape: footprintDrape(await octets(`${designBase}${designRule.layers.weight}`), biome, colours), note: `Where ${designRule.name} acts, in orange.` };
        }
        case 'rule-effect': {
          if (!rule?.off?.layers) return { drape: null, note: `${rule?.name ?? 'This rule'} has no switched-off export; height bands instead.` };
          const offDifference = await floats(`${gameBase}${rule.off.layers.elevation}`);
          return { drape: changeDrapeOf(ruleEffect(offDifference)), note: `What ${rule.name} does: where it raises the ground and where it lowers it.` };
        }
        case 'proposal-change': {
          if (!proposal?.manifest) return { drape: null, note: 'No proposal is exported; height bands instead.' };
          const [proposed, current] = await Promise.all([heights('proposal'), heights('base')]);
          return { drape: changeDrape(proposed, current), note: `How ${proposal.export} differs from the game's design.` };
        }
        default: {
          if (shown === 'game') {
            const [biome, water] = await Promise.all([octets(`${golden}continent/biome.u8`), octets(`${golden}continent/water.u8`)]);
            return { drape: biomeDrape(biome, water, colours, waterColours), note: 'Biomes, lakes and rivers.' };
          }
          if (shown === 'off') return { drape: biomeDrape(await octets(`${gameBase}${rule!.off!.layers!.biome}`), null, colours, waterColours), note: 'Biomes with the rule switched off.' };
          const [biome, water] = await Promise.all([octets(`${designBase}${designManifest.base.biome}`), octets(`${designBase}${designManifest.base.water}`)]);
          return { drape: biomeDrape(biome, water, colours, waterColours), note: 'Biomes, lakes and rivers of the design shown.' };
        }
      }
    }

    async function overlay(): Promise<ReliefLine[]> {
      const drawn: ReliefLine[] = [];
      // The map rivers are the game's: drawn over the game's own ground only.
      if (lines.rivers && (shown === 'game' || shown === 'base')) {
        const rivers = await once('rivers', () => apiRequest<{ reaches: number[][] }>('/api/golden/rivers'));
        for (const reach of rivers.reaches) {
          const points: number[] = [];
          for (let i = 0; i < reach.length; i += 3) points.push(reach[i], reach[i + 1]);
          drawn.push({ points, colour: RIVER_COLOUR, width: RIVER_WIDTH });
        }
      }
      const canyonFile = designManifest.canyons?.file;
      if (lines.canyons && canyonFile && shown !== 'off') {
        const canyons = await once(`${designBase}${canyonFile}`, () =>
          fetch(`${designBase}${canyonFile}`).then(response => response.json() as Promise<{ canyons: Array<{ source: string; points: Array<[number, number, number]> }> }>),
        );
        for (const canyon of canyons.canyons)
          drawn.push({ points: canyon.points.flatMap(([x, z]) => [x, z]), colour: CANYON_COLOURS[canyon.source] ?? CANYON_COLOURS.Natural, width: CANYON_WIDTH });
      }
      return drawn;
    }

    setStatus('Loading…');
    Promise.all([heights(shown), drape(), overlay()])
      .then(([found, draped, drawn]) => {
        if (cancelled) return;
        scene.setGround({ heights: found, pixels: Math.round(Math.sqrt(found.length)) });
        scene.setDrape(draped.drape);
        scene.setLines(drawn);
        scene.setCrowns(lines.crowns ? (designManifest.ancientTowers ?? []) : []);
        const pixels = Math.round(Math.sqrt(found.length));
        setStatus(`${pixels}² heights, ${Math.round((world.radius * 2) / pixels)} m apart. ${draped.note}`);
      })
      .catch(err => !cancelled && setError(err instanceof Error ? err.message : String(err)));
    return () => {
      cancelled = true;
    };
  }, [scene, overview, game, proposal, shown, rule?.id, drapeMode, lines]);

  useEffect(() => scene?.setExaggeration(exaggeration), [scene, exaggeration]);
  useEffect(() => scene?.setSeamMarked(seamMarked), [scene, seamMarked]);
  useEffect(() => scene?.setGridShown(gridShown), [scene, gridShown]);

  // The grid reference under the pointer and at the view's centre, to the precision the camera's distance suits (#11265);
  // a click copies the one under the pointer.
  useEffect(() => {
    const element = host.current;
    if (!scene || !element) return;
    let frame = 0, press: { x: number; y: number } | null = null, copiedTimer = 0;
    const readCentre = () => {
      const rect = element.getBoundingClientRect();
      const ground = scene.pick(rect.left + rect.width / 2, rect.top + rect.height / 2);
      setCentre(ground ? { ...ground, km: scene.view().km } : null);
    };
    const move = (event: PointerEvent) => {
      cancelAnimationFrame(frame);
      frame = requestAnimationFrame(() => {
        setPointer(scene.pick(event.clientX, event.clientY));
        readCentre();
      });
    };
    const down = (event: PointerEvent) => {
      press = { x: event.clientX, y: event.clientY };
    };
    const up = (event: PointerEvent) => {
      if (!press || Math.hypot(event.clientX - press.x, event.clientY - press.y) > CLICK_PIXELS) return;
      const ground = scene.pick(event.clientX, event.clientY);
      const reference = ground && gridRef(ground.x, ground.z, digitsFor((scene.view().km * 1000) / REFERENCE_SHARE));
      if (!reference) return;
      void navigator.clipboard?.writeText(reference);
      setCopied(reference);
      window.clearTimeout(copiedTimer);
      copiedTimer = window.setTimeout(() => setCopied(null), COPIED_MS);
    };
    const leave = () => setPointer(null);
    element.addEventListener('pointermove', move);
    element.addEventListener('pointerdown', down);
    element.addEventListener('pointerup', up);
    element.addEventListener('pointerleave', leave);
    element.addEventListener('wheel', readCentre, { passive: true });
    const first = window.setTimeout(readCentre, VIEW_SETTLE_MS);
    return () => {
      cancelAnimationFrame(frame);
      window.clearTimeout(copiedTimer);
      window.clearTimeout(first);
      element.removeEventListener('pointermove', move);
      element.removeEventListener('pointerdown', down);
      element.removeEventListener('pointerup', up);
      element.removeEventListener('pointerleave', leave);
      element.removeEventListener('wheel', readCentre);
    };
  }, [scene]);

  const goTo = () => {
    const cell = parseGridRef(target);
    if (typeof cell === 'string') return setTargetError(cell);
    setTargetError(null);
    const { x, z } = cellCentre(cell);
    scene?.flyTo(x, z, Math.max(GOTO_NEAREST_KM, (cellMetres(cell.digits) * GOTO_DISTANCE_PER_CELL) / 1000));
    window.setTimeout(() => scene && history.replaceState(null, '', reliefUrl(scene.view())), VIEW_SETTLE_MS);
  };
  const digits = digitsFor(((centre?.km ?? scene?.view().km ?? 1000) * 1000) / REFERENCE_SHARE);
  const pointerRef = pointer ? gridRef(pointer.x, pointer.z, digits) : null;
  const centreRef = centre ? gridRef(centre.x, centre.z, digits) : null;

  // The walked relief near the camera: the game's own ground, so it is drawn over the game's continent only.
  const walkedManifest = relief?.available && relief.manifest?.format === WALKED_FORMAT ? relief.manifest : null;
  const walkedShown = Boolean(walkedManifest && walkedOn && shown === 'game');
  useEffect(() => {
    if (!scene) return;
    if (!walkedShown || !walkedManifest) {
      scene.setWalked(null);
      setWalkedStatus(null);
      return;
    }
    const { side, spacing, tiles } = walkedManifest;
    scene.setWalked(
      {
        spacing,
        side,
        tiles,
        load: async (x, z) => {
          const response = await fetch(`/api/golden/relief/${x}/${z}`);
          if (!response.ok) throw new Error(`relief tile ${x},${z}: ${response.status}`);
          return decodeReliefTile(await response.arrayBuffer(), side);
        },
      },
      setWalkedStatus,
    );
  }, [scene, walkedShown, walkedManifest]);

  // T swaps the game's design with the alternative being compared: the rule switched off, or the proposal.
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 't' && event.key !== 'T') return;
      if (event.target instanceof HTMLInputElement || event.target instanceof HTMLSelectElement || event.target instanceof HTMLTextAreaElement) return;
      setGround(shown === 'base' || shown === 'game' ? alternative : 'base');
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [shown, alternative]);

  if (error) return <Empty>{error}</Empty>;
  if (overview && !overview.available) return <Empty>No golden-seed export yet: run {overview.command}.</Empty>;
  if (game && !game.available) return <Empty>No influences export yet: run {(game as { command?: string }).command ?? 'golden-seed influences'}.</Empty>;

  const chooseGround = (next: Ground) => {
    if (next === 'off' || next === 'proposal') setAlternative(next);
    setGround(next);
  };
  const groups = [...new Set(rules.map(item => item.group))];
  return (
    <div class="relief">
      <header class="atlas-heading">
        <h1>Relief</h1>
        <p class="muted">
          The golden seed's continent in 3D, to judge design changes: not the game's look. Drag to orbit, right-drag to pan, wheel to zoom; <kbd>T</kbd> swaps
          the game's design with what it is compared to. <a href={atlasUrl()}>Back to the atlas</a> · <a href={influencesUrl()}>Terrain influences</a>
        </p>
      </header>
      <div class="atlas-body">
        <aside class="atlas-controls panel">
          <label>
            Ground
            <select value={shown} onChange={event => chooseGround((event.currentTarget as HTMLSelectElement).value as Ground)}>
              <option value="game">The game's continent (1024², 538 m)</option>
              <option value="base">The game's design at the influences' 512²</option>
              <option value="off">With a rule switched off (512²)</option>
              <option value="proposal" disabled={!proposals.length}>
                A proposed design (512²){proposals.length ? '' : ': none exported'}
              </option>
            </select>
          </label>
          <label>
            Rule
            <select value={rule?.id} onChange={event => setRuleId((event.currentTarget as HTMLSelectElement).value)}>
              {groups.map(group => (
                <optgroup key={group} label={group}>
                  {rules
                    .filter(item => item.group === group)
                    .map(item => (
                      <option key={item.id} value={item.id}>
                        {item.name}
                        {item.off?.layers ? '' : ' (footprint only)'}
                      </option>
                    ))}
                </optgroup>
              ))}
            </select>
          </label>
          {proposals.length ? (
            <label>
              Proposal
              <select value={chosenProposal ?? ''} onChange={event => setProposalName((event.currentTarget as HTMLSelectElement).value)}>
                {proposals.map(name => (
                  <option key={name} value={name}>
                    {name.replace(/^influences-/, '')}
                  </option>
                ))}
              </select>
            </label>
          ) : (
            <small>
              No proposal exported. <code>golden-seed influences --design FILE</code> writes one beside the game's.
            </small>
          )}
          <label>
            Drape
            <select value={drapeMode} onChange={event => setDrapeMode((event.currentTarget as HTMLSelectElement).value as DrapeMode)}>
              <option value="biome">Biomes</option>
              <option value="height">Height bands</option>
              <option value="rock">Rock kinds</option>
              <option value="footprint">The rule's footprint</option>
              <option value="rule-effect">The rule's effect (on − off)</option>
              <option value="proposal-change" disabled={!proposals.length}>
                The proposal's change (proposal − game)
              </option>
            </select>
          </label>
          {drapeMode === 'rule-effect' || drapeMode === 'proposal-change' ? (
            <div class="legend-ramp">
              <i style={{ background: `linear-gradient(90deg, ${LOWERED_COLOUR}, #464646, ${RAISED_COLOUR})` }} />
              <span>lowered</span>
              <span>raised (full at {CHANGE_FULL_METRES} m)</span>
            </div>
          ) : null}
          <label>
            Vertical exaggeration: {exaggeration}×
            <input type="range" min={1} max={MAX_EXAGGERATION} step={0.5} value={exaggeration} onInput={event => setExaggeration(Number((event.currentTarget as HTMLInputElement).value))} />
          </label>
          <label class="toggle">
            <input type="checkbox" checked={lines.rivers} onChange={event => setLines({ ...lines, rivers: (event.currentTarget as HTMLInputElement).checked })} /> Map rivers (the game's)
          </label>
          <label class="toggle">
            <input type="checkbox" checked={lines.canyons} onChange={event => setLines({ ...lines, canyons: (event.currentTarget as HTMLInputElement).checked })} /> Canyons (natural orange, ruin violet)
          </label>
          <label class="toggle">
            <input type="checkbox" checked={lines.crowns} onChange={event => setLines({ ...lines, crowns: (event.currentTarget as HTMLInputElement).checked })} /> Ancient tower crowns
          </label>
          {rule?.off?.changedKm2 !== undefined ? (
            <small>
              {rule.name} switched off changes {rule.off.changedKm2.toLocaleString()} km², by {rule.off.meanChangeMetres} m on average.
            </small>
          ) : null}
          <label class="toggle">
            <input type="checkbox" checked={gridShown} onChange={event => setGridShown((event.currentTarget as HTMLInputElement).checked)} /> Grid squares (16 km, then tenths)
          </label>
          {walkedManifest ? (
            <>
              <label class="toggle">
                <input type="checkbox" checked={walkedOn} onChange={event => setWalkedOn((event.currentTarget as HTMLInputElement).checked)} /> Walked ground near the camera ({walkedManifest.step} m)
              </label>
              <label class="toggle">
                <input type="checkbox" checked={seamMarked} onChange={event => setSeamMarked((event.currentTarget as HTMLInputElement).checked)} />{' '}
                <i style={{ background: SEAM_SWATCH }} /> Mark the seam
              </label>
              <small>
                {shown !== 'game'
                  ? 'The walked ground is the game\'s: it shows over the game\'s continent only.'
                  : walkedOn
                    ? walkedStatus && walkedStatus.drawn + walkedStatus.loading > 0
                      ? `${walkedStatus.drawn} walked tile${walkedStatus.drawn === 1 ? '' : 's'} of 16 km drawn${walkedStatus.loading ? `, ${walkedStatus.loading} loading` : ''}${walkedStatus.failed ? `, ${walkedStatus.failed} failed` : ''}. `
                      : 'Come within about 140 km of the ground for the walked tiles. '
                    : ''}
                {walkedOn && shown === 'game'
                  ? 'The seam is shown, not blended: the walked ground stands on average 3-32 m below the 538 m raster, and a wall joins the two where they meet.'
                  : ''}
              </small>
              {relief?.matchesExport === false ? (
                <small class="warning-text">The walked relief was baked from another generator than this export: rerun both to compare them.</small>
              ) : null}
            </>
          ) : relief && !relief.available ? (
            <small>
              No walked relief baked: <code>{relief.command}</code> writes it (about half an hour).
            </small>
          ) : null}
          <small>{status}</small>
        </aside>
        <div class="relief-main">
          <div class="relief-readout">
            <span>
              Pointer <code>{pointerRef ?? '-'}</code>
            </span>
            <span>
              Centre <code>{centreRef ?? '-'}</code>
            </span>
            <span class="muted">cells of {Math.round(cellMetres(digits)).toLocaleString()} m · click to copy</span>
            {copied ? <span>Copied {copied}</span> : null}
            <form
              class="relief-goto"
              onSubmit={event => {
                event.preventDefault();
                goTo();
              }}
            >
              <input placeholder="5,2-192,325" value={target} onInput={event => setTarget((event.currentTarget as HTMLInputElement).value)} />
              <button type="submit">Go</button>
            </form>
            {targetError ? <span class="warning-text">{targetError}</span> : null}
          </div>
          <div class="relief-canvas" ref={host} />
        </div>
      </div>
    </div>
  );
}
