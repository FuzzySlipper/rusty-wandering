import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { ACTION_CONTRACT, ACTION_INTENT } from './actions.js';
import { isolateEvents } from './dom.js';
import { number, projectionValues, text, type Values } from './hud.js';
import { readProjectedHotbar } from './projection.js';
import { hotbarSlots, selectedSlot, slotItems, type SlotItem } from './slots.js';

const SELECTED_NAME_MS = 1800;

/**
 * Mixed-slot hotbar binding model (settled 2026-12-15, `wiki/wandering-years/game-ui.md`).
 * Today slots bind to inventory items; later pinned techniques, formulae, and quick actions drop
 * into the exact same hotbar slots without reworking HUD layout or drag/assign controls.
 */
export type HotbarEntryKind = 'item' | 'technique' | 'formula' | 'action' | 'empty';

export interface HotbarEntry {
  readonly slot: number;
  readonly kind: HotbarEntryKind;
  readonly id: string;
  readonly label: string;
  readonly use: string;
  readonly count: number;
  /** Optional durability/fuel/charge share in [0, 1]; null hides the micro-bar. */
  readonly chargeShare: number | null;
  readonly usable: boolean;
  readonly refusal: string;
  readonly item?: SlotItem;
}

/**
 * Reads typed mixed hotbar entries from the projection.
 * Prefers structured `hotbarEntries[]` when published (Phase 4); otherwise adapts `packItems` +
 * `hotbarSlots` cleanly into `item` / `empty` entries.
 */
export function readHotbarEntries(values: Values): HotbarEntry[] {
  const projected = readProjectedHotbar(values);
  if (projected !== null) return [...projected];

  const count = hotbarSlots(values);

  const held = slotItems(values);
  return Array.from({ length: count }, (_, slot): HotbarEntry => {
    const item = held.get(slot);
    if (!item) {
      return { slot, kind: 'empty', id: '', label: '', use: 'material', count: 0, chargeShare: null, usable: true, refusal: '' };
    }
    return {
      slot,
      kind: 'item',
      id: item.id,
      label: item.name,
      use: item.use,
      count: item.count,
      chargeShare: null,
      usable: true,
      refusal: '',
      item,
    };
  });
}

/** Active tactical/mode context shown beside the hotbar only when relevant (hidden when idle). */
export function readModeCue(values: Values): { readonly title: string; readonly detail: string; readonly tone: 'neutral' | 'warn' | 'danger' } | null {
  const guideline = text(values, 'guideline') ?? '';
  if (guideline !== '') {
    const attacked = /attack|fray|sever|tug|bite/i.test(guideline);
    return { title: 'Guideline', detail: guideline, tone: attacked ? 'danger' : 'neutral' };
  }
  const building = text(values, 'building') ?? '';
  if (building !== '') {
    return { title: 'Building', detail: building, tone: 'neutral' };
  }
  const combat = text(values, 'combat') ?? '';
  if (combat !== '') {
    return { title: 'Combat', detail: combat, tone: 'neutral' };
  }
  return null;
}

export interface HudHotbar {
  setSuppressed(suppressed: boolean): void;
  dispose(): void;
}

/**
 * Bottom-center mixed-slot Hotbar anchor + fade-out active label + contextual right-flank Mode Cue.
 */
export function mountHotbar(
  host: HTMLElement,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
): HudHotbar {
  const doc = host.ownerDocument;
  const claim = (data: Readonly<Record<string, string | number>>): void => {
    intents?.claim(ACTION_INTENT, { kind: 'product-payload', contract: ACTION_CONTRACT, data });
  };

  const dock = doc.createElement('div');
  dock.className = 'wy-hotbar-dock';

  const hotbar = doc.createElement('div');
  hotbar.className = 'wy-hotbar';
  hotbar.setAttribute('aria-label', 'Hotbar');
  hotbar.setAttribute('data-rusty-ui-interactive', '');
  isolateEvents(hotbar);

  const selectedName = doc.createElement('div');
  selectedName.className = 'wy-selected-name';

  const modeCue = doc.createElement('aside');
  modeCue.className = 'wy-mode-cue';
  modeCue.setAttribute('aria-live', 'polite');
  modeCue.hidden = true;
  const modeTitle = doc.createElement('span');
  modeTitle.className = 'wy-mode-cue-title';
  const modeDetail = doc.createElement('span');
  modeDetail.className = 'wy-mode-cue-detail';
  modeCue.append(modeTitle, modeDetail);

  const lbCue = doc.createElement('kbd');
  lbCue.className = 'wy-hotbar-pad-cue';
  lbCue.textContent = 'LB';
  lbCue.setAttribute('aria-hidden', 'true');

  const rbCue = doc.createElement('kbd');
  rbCue.className = 'wy-hotbar-pad-cue';
  rbCue.textContent = 'RB';
  rbCue.setAttribute('aria-hidden', 'true');

  dock.append(selectedName, lbCue, hotbar, rbCue, modeCue);
  host.append(dock);

  let suppressed = false;
  let drawnHotbar = '';
  let shownSelection = '';
  let selectedNameTimer = 0;

  const renderSlot = (entry: HotbarEntry, selected: boolean): HTMLButtonElement => {
    const cell = doc.createElement('button');
    cell.type = 'button';
    cell.className = selected ? 'wy-slot is-selected' : 'wy-slot';
    if (!entry.usable) cell.classList.add('is-unavailable');
    cell.dataset.slot = String(entry.slot);
    cell.dataset.hotbar = '';
    cell.dataset.kind = entry.kind;

    const keyBadge = doc.createElement('span');
    keyBadge.className = 'wy-slot-key';
    keyBadge.textContent = String(entry.slot + 1);
    cell.append(keyBadge);

    if (entry.kind === 'empty') {
      cell.setAttribute('aria-label', `Hotbar slot ${entry.slot + 1} (empty)`);
    } else {
      if (entry.id) cell.dataset.icon = entry.id;
      const icon = doc.createElement('span');
      icon.className = 'wy-slot-icon';
      icon.setAttribute('aria-hidden', 'true');

      const swatch = doc.createElement('span');
      swatch.className = 'wy-slot-swatch';
      swatch.dataset.use = entry.kind === 'item' ? entry.use : entry.kind;

      const glyph = doc.createElement('span');
      glyph.className = 'wy-slot-glyph';
      glyph.textContent = entry.label.slice(0, 1);

      const count = doc.createElement('span');
      count.className = 'wy-slot-count';
      count.textContent = entry.count > 1 ? String(entry.count) : '';

      cell.append(icon, swatch, glyph, count);

      if (entry.chargeShare !== null) {
        const meter = doc.createElement('span');
        meter.className = 'wy-slot-meter';
        const fill = doc.createElement('span');
        fill.style.width = `${Math.round(entry.chargeShare * 100)}%`;
        meter.append(fill);
        cell.append(meter);
      }

      const tip = entry.refusal ? `${entry.label}\n${entry.refusal}` : `${entry.label}${entry.count > 1 ? ` ×${entry.count}` : ''}`;
      cell.dataset.tooltip = tip;
      cell.setAttribute('aria-label', entry.label);
    }

    cell.addEventListener('click', () => {
      if (selected && entry.kind !== 'empty') {
        claim({ action: 'use', slot: entry.slot });
      } else {
        claim({ action: 'select', slot: entry.slot });
      }
    });
    return cell;
  };

  let latest: Values | null = null;

  const draw = (): void => {
    dock.hidden = suppressed || latest === null;
    if (latest === null || suppressed) return;

    const entries = readHotbarEntries(latest);
    const chosen = selectedSlot(latest);
    const sig = `${JSON.stringify(entries)}/${chosen}`;
    if (sig !== drawnHotbar) {
      drawnHotbar = sig;
      hotbar.replaceChildren(...entries.map((entry) => renderSlot(entry, entry.slot === chosen)));

      const active = entries.find((entry) => entry.slot === chosen);
      const selection = `${chosen}/${active?.kind ?? 'empty'}/${active?.id ?? ''}`;
      if (selection !== shownSelection) {
        const first = shownSelection === '';
        shownSelection = selection;
        if (!first && active && active.kind !== 'empty') {
          selectedName.textContent = active.label;
          selectedName.style.opacity = '1';
          window.clearTimeout(selectedNameTimer);
          selectedNameTimer = window.setTimeout(() => { selectedName.style.opacity = '0'; }, SELECTED_NAME_MS);
        } else if (!active || active.kind === 'empty') {
          selectedName.style.opacity = '0';
        }
      }
    }

    const cue = readModeCue(latest);
    modeCue.hidden = cue === null;
    if (cue !== null) {
      modeCue.dataset.tone = cue.tone;
      modeTitle.textContent = cue.title;
      modeDetail.textContent = cue.detail;
    }
  };

  latest = projection === undefined ? null : projectionValues(projection.current());
  draw();
  const unsubscribe = projection?.subscribe((envelope) => {
    latest = projectionValues(envelope);
    draw();
  });

  return {
    setSuppressed(value) {
      if (suppressed === value) return;
      suppressed = value;
      draw();
    },
    dispose() {
      unsubscribe?.();
      window.clearTimeout(selectedNameTimer);
      dock.remove();
    },
  };
}
