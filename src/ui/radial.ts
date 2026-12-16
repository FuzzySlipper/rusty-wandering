import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { ACTION_CONTRACT, ACTION_INTENT } from './actions.js';
import { isolateEvents } from './dom.js';
import { projectionValues, text, type Values } from './hud.js';
import { layers, open as openLayer } from './layers.js';

const RING_KEY = 'KeyV';
const EARLIER_HEAVEN = ['heaven', 'wind', 'water', 'mountain', 'earth', 'thunder', 'fire', 'lake'] as const;

/** Normalized SVG coordinate space (scales cleanly with the rem-sized `.wy-casting-ring` box). */
const VIEW = 400;
const RING_RADIUS = 148;
const OUTER_STROKE = '#cfa144';
const INNER_STROKE = '#6fb3a8';
const TRACK_STROKE = 'rgb(184 147 88 / 38%)';

interface Trigram { readonly id: string; readonly glyph: string; readonly name: string }
interface Hexagram { readonly number: string; readonly upper: string; readonly lower: string; readonly name: string }

const trigramsOf = (values: Values): Map<string, Trigram> => new Map((text(values, 'castTrigrams') ?? '').split(';')
  .filter((entry) => entry.length > 0).map((entry) => {
    const [id = '', glyph = '', name = ''] = entry.split('|');
    return [id, { id, glyph, name }] as const;
  }));

const hexagramsOf = (values: Values): Hexagram[] => (text(values, 'castHexagrams') ?? '').split(';')
  .filter((entry) => entry.length > 0).map((entry) => {
    const [number = '', upper = '', lower = '', name = ''] = entry.split('|');
    return { number, upper, lower, name };
  });

const spot = (index: number): { x: number; y: number } => {
  const angle = (index / EARLIER_HEAVEN.length) * 2 * Math.PI - Math.PI / 2;
  return { x: VIEW / 2 + RING_RADIUS * Math.cos(angle), y: VIEW / 2 + RING_RADIUS * Math.sin(angle) };
};

export interface CastingRingSurface {
  readonly dialog: HTMLDialogElement;
  isOpen(): boolean;
  open(): void;
  close(): void;
  back(): void;
  setSuspended(suspended: boolean): void;
  dispose(): void;
}

/**
 * Provisional Casting Ring (`V`), migrated onto a rem-scaled `<dialog>` and the shared
 * `navigation.ts` focus owner (mouse, keyboard, and controller). Phase 2 introduces the general
 * Command Radial as the primary quick-action ring and demotes this to a radial entry/submenu.
 */
export function mountCastingRing(
  host: HTMLElement,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
): CastingRingSurface {
  const doc = host.ownerDocument;
  const dialog = doc.createElement('dialog');
  dialog.className = 'wy-casting-dialog';
  dialog.setAttribute('aria-label', 'Casting ring');
  dialog.setAttribute('data-rusty-ui-interactive', '');
  isolateEvents(dialog);
  dialog.addEventListener('cancel', (event) => { event.preventDefault(); back(); });

  const ring = doc.createElement('div');
  ring.className = 'wy-casting-ring';

  const svgNs = 'http://www.w3.org/2000/svg';
  const trail = doc.createElementNS(svgNs, 'svg');
  trail.setAttribute('class', 'wy-casting-trail');
  trail.setAttribute('viewBox', `0 0 ${VIEW} ${VIEW}`);

  const circle = doc.createElementNS(svgNs, 'circle');
  circle.setAttribute('cx', String(VIEW / 2));
  circle.setAttribute('cy', String(VIEW / 2));
  circle.setAttribute('r', String(RING_RADIUS));
  circle.setAttribute('fill', 'none');
  circle.setAttribute('stroke', TRACK_STROKE);
  circle.setAttribute('stroke-width', '2');

  const path = doc.createElementNS(svgNs, 'polyline');
  path.setAttribute('fill', 'none');
  path.setAttribute('stroke', OUTER_STROKE);
  path.setAttribute('stroke-width', '5');
  path.setAttribute('stroke-linecap', 'round');
  path.setAttribute('stroke-linejoin', 'round');

  const reach = doc.createElementNS(svgNs, 'line');
  reach.setAttribute('stroke', INNER_STROKE);
  reach.setAttribute('stroke-width', '3');
  reach.setAttribute('stroke-dasharray', '6 6');
  trail.append(circle, path, reach);

  const centre = doc.createElement('div');
  centre.className = 'wy-casting-centre';
  const stage = doc.createElement('div');
  stage.className = 'wy-casting-stage';
  const glyphs = doc.createElement('div');
  glyphs.className = 'wy-casting-glyphs';
  const outerGlyph = doc.createElement('div');
  const innerGlyph = doc.createElement('div');
  innerGlyph.className = 'wy-casting-inner-glyph';
  glyphs.append(outerGlyph, innerGlyph);
  const name = doc.createElement('div');
  name.className = 'wy-casting-name';
  centre.append(stage, glyphs, name);

  ring.append(trail, centre);
  dialog.append(ring);
  host.append(dialog);

  const buttons = EARLIER_HEAVEN.map((id, index) => {
    const at = spot(index);
    const btn = doc.createElement('button');
    btn.type = 'button';
    btn.className = 'wy-radial-command';
    btn.dataset.trigram = id;
    btn.style.left = `${(at.x / VIEW) * 100}%`;
    btn.style.top = `${(at.y / VIEW) * 100}%`;

    const glyph = doc.createElement('span');
    glyph.className = 'wy-radial-glyph';
    const label = doc.createElement('span');
    const plain = doc.createElement('span');
    plain.className = 'wy-radial-plain';
    plain.textContent = id;
    btn.append(glyph, label, plain);
    ring.append(btn);
    return { button: btn, glyph, label };
  });

  let outer: string | null = null;
  let hovered: string | null = null;
  let trigrams = new Map<string, Trigram>();
  let hexagrams: Hexagram[] = [];

  const claim = (data: Readonly<Record<string, string>>): void => {
    intents?.claim(ACTION_INTENT, { kind: 'product-payload', contract: ACTION_CONTRACT, data });
  };
  const indexOf = (id: string): number => EARLIER_HEAVEN.indexOf(id as typeof EARLIER_HEAVEN[number]);
  const hexagram = (upper: string, lower: string): Hexagram | undefined =>
    hexagrams.find((entry) => entry.upper === upper && entry.lower === lower);

  const draw = (): void => {
    buttons.forEach(({ button: btn, glyph, label }, index) => {
      const id = EARLIER_HEAVEN[index]!;
      const trigram = trigrams.get(id);
      glyph.textContent = trigram?.glyph ?? '?';
      label.textContent = trigram?.name ?? id;
      btn.classList.toggle('is-outer', id === outer);
    });
    const middle = `${VIEW / 2},${VIEW / 2}`;
    const first = outer === null ? null : spot(indexOf(outer));
    path.setAttribute('points', first === null ? `${middle} ${middle}` : `${middle} ${first.x},${first.y}`);
    const second = hovered !== null && outer !== null ? spot(indexOf(hovered)) : null;
    reach.setAttribute('display', first !== null && second !== null ? 'inline' : 'none');
    if (first !== null && second !== null) {
      reach.setAttribute('x1', String(first.x));
      reach.setAttribute('y1', String(first.y));
      reach.setAttribute('x2', String(second.x));
      reach.setAttribute('y2', String(second.y));
    }

    if (outer === null) {
      stage.textContent = 'Outer · how it reaches';
      const look = hovered === null ? undefined : trigrams.get(hovered);
      outerGlyph.textContent = look?.glyph ?? '';
      innerGlyph.textContent = '';
      name.textContent = look === undefined ? 'Choose outer trigram' : look.name;
    } else {
      stage.textContent = 'Inner · what acts';
      const upper = trigrams.get(outer);
      const lower = hovered === null ? undefined : trigrams.get(hovered);
      outerGlyph.textContent = upper?.glyph ?? '';
      innerGlyph.textContent = lower?.glyph ?? '·';
      const made = hovered === null ? undefined : hexagram(outer, hovered);
      name.textContent = made === undefined ? 'Choose inner trigram' : `${made.number} ${made.name}`;
    }
  };

  let wantOpen = false;
  let suspended = false;

  const close = (): void => {
    if (!wantOpen && !dialog.open) return;
    wantOpen = false;
    if (dialog.open) dialog.close();
    openLayer('ring', false);
  };

  const back = (): void => {
    if (outer !== null) {
      outer = null;
      draw();
      return;
    }
    close();
  };

  const show = (): void => {
    outer = null;
    hovered = null;
    wantOpen = true;
    if (!suspended && !dialog.open) dialog.showModal();
    draw();
    openLayer('ring', true);
  };

  const choose = (id: string): void => {
    if (outer === null) {
      outer = id;
      hovered = null;
      draw();
      return;
    }
    claim({ action: 'compose', upper: outer, lower: id });
    close();
  };

  buttons.forEach(({ button: btn }) => {
    const id = btn.dataset.trigram!;
    btn.addEventListener('pointerenter', () => { hovered = id; draw(); });
    btn.addEventListener('pointerleave', () => { if (hovered === id) { hovered = null; draw(); } });
    btn.addEventListener('focus', () => { hovered = id; draw(); });
    btn.addEventListener('click', (event) => { event.stopPropagation(); choose(id); });
  });

  dialog.addEventListener('click', (event) => {
    if (event.target === dialog || event.target === ring) back();
  });

  const onKey = (event: KeyboardEvent): void => {
    if (event.repeat || layers.loading || layers.menu || layers.title || layers.town || layers.developer) return;
    if (event.code === RING_KEY && !layers.screen) {
      if (!dialog.open && layers.ring) return;
      event.preventDefault();
      if (dialog.open) close();
      else show();
    }
  };
  window.addEventListener('keydown', onKey, true);

  let published = '';
  const read = (values: Values | null): void => {
    if (values === null) return;
    const now = `${text(values, 'castTrigrams') ?? ''}/${text(values, 'castHexagrams') ?? ''}`;
    if (now === published) return;
    published = now;
    trigrams = trigramsOf(values);
    hexagrams = hexagramsOf(values);
    if (dialog.open) draw();
  };
  read(projectionValues(projection?.current() ?? null));
  const unsubscribe = projection?.subscribe((envelope) => read(projectionValues(envelope)));
  if (intents === undefined) buttons.forEach(({ button: btn }) => { btn.disabled = true; });

  return {
    dialog,
    isOpen: () => dialog.open,
    open: show,
    close,
    back,
    setSuspended(next: boolean) {
      if (suspended === next) return;
      suspended = next;
      if (suspended && dialog.open) dialog.close();
      else if (!suspended && wantOpen && !dialog.open) dialog.showModal();
    },
    dispose() {
      unsubscribe?.();
      window.removeEventListener('keydown', onKey, true);
      openLayer('ring', false);
      if (dialog.open) dialog.close();
      dialog.remove();
    },
  };
}
