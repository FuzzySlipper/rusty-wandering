import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { ACTION_CONTRACT, ACTION_INTENT } from './actions.js';
import { createLiveBindings, type LiveBindings } from './bindings.js';
import { buildCharacterView } from './character.js';
import type { ConfirmPrompt } from './confirm.js';
import { mountDebugStarts } from './debugStarts.js';
import { button, isolateEvents } from './dom.js';
import { mountDrag } from './drag.js';
import { buildFieldcraftView } from './fieldcraft.js';
import { number, projectionValues, text, type Values } from './hud.js';
import { layers, open as openLayer } from './layers.js';
import { drawMap, mark, places, standing } from './map.js';
import { buildDiagnosticDisclosure, buildNewWorldForm } from './menu.js';
import { FOCUSABLE } from './navigation.js';
import { readProjectedBindableEntries, readProjectedEquipment, readProjectedEquipmentSummary, readProjectedHotbar, readProjectedSlotDropRules, type ProjectedBindOption, type ProjectedEquipmentSlot, type ProjectedHotbarEntry } from './projection.js';
import { redraw } from './redraw.js';
import { mountScrollbar } from './scrollbar.js';
import { createEquipmentButton, createSlotButton, EQUIPMENT, formatGearStats, hotbarSlots, packSlots, pickAssignHotbarSlot, renderSlotFace, selectedSlot, slotItems, type SlotItem } from './slots.js';
import { buildTransferView } from './transfer.js';
import { WORLD_CONTRACT, WORLD_INTENT } from './world.js';

const MAP_VIEW_SIZE = 300;
const MAP_REACH_METRES = 800;
const MAP_MARGIN = 18;
const JOURNAL_STEP_METRES = 5;
const ROW_SLOTS = 9;
const REFUSAL_MS = 2400;
const COMPASS = ['N', 'NE', 'E', 'SE', 'S', 'SW', 'W', 'NW'] as const;

export { pickAssignHotbarSlot };

export type ScreenTab = 'pack' | 'character' | 'fieldcraft' | 'journal' | 'system';
export type ScreenDialogSize = 'narrow' | 'wide' | 'full';

/** Maps each Player Menu tab / System sub-page to its panel size (wide, narrow, or full-screen, #11784 R11784-16). */
export function screenDialogSize(
  tab: ScreenTab,
  systemSubPage: 'main' | 'world' | 'debug' = 'main',
): ScreenDialogSize {
  if (tab === 'journal') return 'full';
  if (tab === 'system' && systemSubPage !== 'debug') return 'narrow';
  return 'wide';
}
export const SCREEN_TABS: readonly ScreenTab[] = ['pack', 'character', 'fieldcraft', 'journal', 'system'];
const TABS = SCREEN_TABS;
const TAB_LABELS: Readonly<Record<ScreenTab, string>> = {
  pack: 'Pack & Gear',
  character: 'Character',
  fieldcraft: 'Fieldcraft',
  journal: 'Journal & Map',
  system: 'System',
};

type PackFilter = 'all' | 'supplies' | 'light' | 'material';
const PACK_FILTERS: readonly { readonly id: PackFilter; readonly label: string }[] = [
  { id: 'all', label: 'All' },
  { id: 'supplies', label: 'Supplies' },
  { id: 'light', label: 'Light & Gear' },
  { id: 'material', label: 'Materials' },
];

type JournalFilter = 'all' | 'visited' | 'seen';

const matchesFilter = (item: SlotItem, filter: PackFilter): boolean => {
  if (filter === 'all') return true;
  if (filter === 'supplies') return item.use === 'food' || item.use === 'healing';
  if (filter === 'light') return item.use === 'light' || item.use === 'equipment';
  return item.use === filter;
};

const defaultEquipmentSlots = (): readonly ProjectedEquipmentSlot[] =>
  EQUIPMENT.map((label) => ({
    slotId: label.toLowerCase().replace(/\s+/g, '-'),
    label,
    equipped: false,
    itemId: '',
    itemName: '',
    armour: 0,
    guardBonus: 0,
    warmth: 0,
    waterproof: 0,
    weaponId: '',
    summary: '',
    unequipTargets: new Set<number>(),
  }));

const resolveEquipmentSlots = (values: Values | null): readonly ProjectedEquipmentSlot[] => {
  const projected = values !== null ? readProjectedEquipment(values) : null;
  return projected !== null && projected.length > 0 ? projected : defaultEquipmentSlots();
};

const bearing = (dx: number, dz: number): string => {
  const degrees = (Math.atan2(dx, -dz) * 180 / Math.PI + 360) % 360;
  return COMPASS[Math.round(degrees / 45) % COMPASS.length]!;
};

export interface PlayerScreens {
  readonly dialog: HTMLDialogElement;
  isOpen(): boolean;
  isPaused(): boolean;
  open(tab: ScreenTab): void;
  pause(): void;
  close(): void;
  stepTab(direction: -1 | 1): void;
  pageScroll(direction: -1 | 1): void;
  pageHint(): string | null;
  /** Handles a controller button bound to Pack, Character, Fieldcraft, or Journal (#12646 R12646-7). */
  handleShortcutButton(button: string): boolean;
  setSuspended(suspended: boolean): void;
  dispose(): void;
}

export interface PlayerScreensCallbacks {
  readonly onOpenWorldMap?: () => void;
  readonly onPackOpenChange?: (open: boolean) => void;
  readonly openOptions?: () => void;
  readonly openDeveloper?: () => void;
  readonly confirm?: ConfirmPrompt;
  readonly bindings?: LiveBindings;
  readonly onStateChange?: () => void;
}

type DragPayload =
  | { readonly kind: 'pack'; readonly item: SlotItem; readonly count: number }
  | { readonly kind: 'equip'; readonly slot: ProjectedEquipmentSlot };

/**
 * Unified Tabbed RPG Player Menu (`<dialog class="wy-screen-dialog wy-frame">`):
 * - **Pack & Gear (`I`)**: Equipment sockets, category filter tabs, Item Action Bar (zero drag-only
 *   actions), Pack & Hotbar grids with pointer-capture drag + keyboard/controller pick-up-and-place
 *   (`drag.ts`), and a clean two-pane Sled Cargo transfer view (`transfer.ts`) when near the sled.
 * - **Character (`U`)**: Active status effect cards with focusable tooltips (`#11091`), full body &
 *   exposure meters, traveller record, and attributes/Winter-Work hooks.
 * - **Fieldcraft (`K`)**: Split-pane recipe catalog and crafting view.
 * - **Journal & Map (`M`)**: Paper reading surface (`data-surface="paper"`), Servo-safe SVG local
 *   map, filterable place directory, and World Map handoff.
 */
export function mountScreens(
  host: HTMLElement,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  callbacks: PlayerScreensCallbacks = {},
): PlayerScreens {
  const { onOpenWorldMap, onPackOpenChange, openOptions, openDeveloper, confirm, bindings: suppliedBindings, onStateChange } = callbacks;
  const bindings = suppliedBindings ?? createLiveBindings(undefined);
  const doc = host.ownerDocument;
  const claim = (data: Readonly<Record<string, string | number>>): void => {
    intents?.claim(ACTION_INTENT, { kind: 'product-payload', contract: ACTION_CONTRACT, data });
  };
  const worldClaim = (data: Readonly<Record<string, string | number | boolean>>): void => {
    intents?.claim(WORLD_INTENT, { kind: 'product-payload', contract: WORLD_CONTRACT, data });
  };

  const refusal = doc.createElement('div');
  refusal.className = 'wy-refusal';
  refusal.setAttribute('role', 'status');
  refusal.hidden = true;
  let refusalTimer = 0;

  const showRefusal = (why: string): void => {
    refusal.textContent = why;
    refusal.hidden = false;
    window.clearTimeout(refusalTimer);
    refusalTimer = window.setTimeout(() => { refusal.hidden = true; }, REFUSAL_MS);
  };

  // Unified Player Menu modal dialog
  const dialog = doc.createElement('dialog');
  dialog.className = 'wy-screen-dialog wy-frame';
  dialog.dataset.size = 'wide';
  dialog.setAttribute('aria-labelledby', 'wy-screen-title');
  dialog.setAttribute('data-rusty-ui-interactive', '');
  isolateEvents(dialog);
  dialog.addEventListener('cancel', (event) => {
    event.preventDefault();
    if (!drag.release()) close();
  });

  const heading = doc.createElement('div');
  heading.className = 'wy-screen-head';
  const title = doc.createElement('h2');
  title.id = 'wy-screen-title';
  title.className = 'wy-frame-title';
  const closeBtn = button('Close');
  closeBtn.addEventListener('click', () => close());
  heading.append(title, closeBtn);

  const tablist = doc.createElement('div');
  tablist.className = 'wy-screen-tabs';
  tablist.setAttribute('role', 'tablist');
  tablist.setAttribute('aria-label', 'Player menu');
  const tabButtons: Record<ScreenTab, HTMLButtonElement> = {
    pack: doc.createElement('button'),
    character: doc.createElement('button'),
    fieldcraft: doc.createElement('button'),
    journal: doc.createElement('button'),
    system: doc.createElement('button'),
  };
  for (const tab of TABS) {
    const btn = tabButtons[tab];
    btn.type = 'button';
    btn.dataset.screenTab = tab;
    btn.setAttribute('role', 'tab');
    btn.textContent = TAB_LABELS[tab];
    btn.addEventListener('click', () => selectTab(tab));
    tablist.append(btn);
  }

  const body = doc.createElement('div');
  dialog.append(heading, tablist, body);
  const scrollbar = mountScrollbar(dialog);
  host.append(dialog, refusal);

  // Persistent System tab inside the unified Player Menu (#11784 R11784-4); Options opens @rusty-engine/options-menu (#12646).
  type SystemSubPage = 'main' | 'world' | 'debug';
  let systemSubPage: SystemSubPage = 'main';
  const systemRoot = doc.createElement('div');
  systemRoot.className = 'wy-page-stack wy-system-tab';
  const systemStatus = doc.createElement('p');
  systemStatus.className = 'wy-status-line';
  systemStatus.setAttribute('role', 'status');
  systemStatus.hidden = true;

  const systemNav = doc.createElement('nav');
  systemNav.className = 'wy-menu-nav';
  const addSysBtn = (label: string, action: () => void): HTMLButtonElement => {
    const control = button(label);
    control.addEventListener('click', action);
    systemNav.append(control);
    return control;
  };
  addSysBtn('Resume play', () => closeAll());
  addSysBtn('Options', () => openOptions?.());
  addSysBtn('World map', () => { closeAll(); onOpenWorldMap?.(); });
  addSysBtn('New expedition', () => showSystemPage('world'));
  addSysBtn('Return to title', () => { closeAll(); worldClaim({ action: 'menu-title' }); });
  const sysQuitBtn = addSysBtn('Quit', () => worldClaim({ action: 'quit' }));
  if (openDeveloper) {
    systemNav.append(buildDiagnosticDisclosure(doc, openDeveloper, () => showSystemPage('debug')));
  }

  const makeSysBack = (): HTMLButtonElement => {
    const control = button('Back to System');
    control.addEventListener('click', () => showSystemPage('main'));
    return control;
  };

  const { form: sysWorldPage, seedInput: sysSeedInput } = buildNewWorldForm(doc, worldClaim, makeSysBack(), {
    confirm,
    hasActiveWorld: () => true,
  });

  const sysDebugHost = doc.createElement('div');
  const sysDebugStarts = mountDebugStarts(sysDebugHost, worldClaim);
  const sysDebugPage = doc.createElement('div');
  sysDebugPage.className = 'wy-page-stack';
  sysDebugPage.append(sysDebugHost, makeSysBack());

  systemRoot.append(systemNav, sysWorldPage, sysDebugPage, systemStatus);

  let activeTab: ScreenTab | null = null;
  let paused = false;
  let passingInPause = false;
  let suspended = false;
  let latest: Values | null = null;
  let packSubView: 'pack' | 'sled' = 'pack';
  let openedSledNoticeSeq = 0;
  const transferAmounts = new Map<string, number>();
  let packFilter: PackFilter = 'all';
  let inspectedSlot: number | null = null;
  let inspectedEquipSlot: string | null = null;
  let selectedRecipeId: string | null = null;
  let journalFilter: JournalFilter = 'all';

  let lastWorldMessage = '';
  const showSystemPage = (next: SystemSubPage): void => {
    systemSubPage = next;
    systemNav.hidden = next !== 'main';
    sysWorldPage.hidden = next !== 'world';
    sysDebugPage.hidden = next !== 'debug';
    if (activeTab === 'system') {
      dialog.dataset.size = screenDialogSize('system', next);
      title.textContent = next === 'world' ? 'New Expedition'
        : next === 'debug' ? 'Debug Starts'
        : (paused ? 'Paused' : TAB_LABELS.system);
    }
    const worldMsg = latest !== null ? (text(latest, 'worldMessage') ?? '') : '';
    if ((next === 'world' || next === 'debug') && worldMsg !== '') {
      systemStatus.textContent = worldMsg;
      systemStatus.hidden = false;
    } else {
      systemStatus.hidden = true;
    }
    if (next === 'world') sysSeedInput.focus();
    scrollbar.update();
    onStateChange?.();
  };
  showSystemPage('main');

  const drag = mountDrag<DragPayload>({
    root: body,
    sourceSelector: '[data-slot][data-item-id], [data-equip-slot][data-item-id]',
    targetSelector: '[data-slot], [data-equip-slot]',
    source(element, event) {
      if (latest === null) return null;
      if (element.dataset.equipSlot !== undefined) {
        const eq = resolveEquipmentSlots(latest).find((s) => s.slotId === element.dataset.equipSlot && s.equipped);
        return eq ? { kind: 'equip', slot: eq } : null;
      }
      const slotIndex = Number(element.dataset.slot);
      const item = slotItems(latest).get(slotIndex);
      if (!item) return null;
      const half = event ? (event.shiftKey || event.button === 2) : false;
      return { kind: 'pack', item, count: half && item.count > 1 ? Math.ceil(item.count / 2) : 0 };
    },
    accepts(source, target) {
      if (latest === null) return false;
      // Drop/split/equip eligibility comes solely from C#'s slotDropRules projection (#11784 R11784-5, #11804).
      const rules = readProjectedSlotDropRules(latest);
      if (source.kind === 'pack') {
        if (rules === null) return false;
        const entry = rules.get(source.item.slot);
        if (!entry) return false;
        if (target.dataset.equipSlot !== undefined) {
          return source.count === 0 && entry.equipSlot !== '' && entry.equipSlot === target.dataset.equipSlot;
        }
        if (target.dataset.slot === undefined) return false;
        const to = Number(target.dataset.slot);
        return (source.count > 0 ? entry.split : entry.move).has(to);
      }
      if (target.dataset.slot === undefined) return false;
      const to = Number(target.dataset.slot);
      // Unequip/swap destinations come solely from C#'s capacity-checked unequipTargets (#11804 R11804-1).
      const liveEq = resolveEquipmentSlots(latest).find((s) => s.slotId === source.slot.slotId && s.equipped);
      return liveEq !== undefined && liveEq.unequipTargets.has(to);
    },
    drop(source, target) {
      if (source.kind === 'pack') {
        if (target.dataset.equipSlot !== undefined) {
          claim({ action: 'equip', slot: source.item.slot, target: target.dataset.equipSlot });
          inspectedSlot = null;
          inspectedEquipSlot = target.dataset.equipSlot;
          return;
        }
        const to = Number(target.dataset.slot);
        if (to !== source.item.slot) {
          claim(source.count > 0
            ? { action: 'move', from: source.item.slot, to, count: source.count, item: source.item.id }
            : { action: 'move', from: source.item.slot, to, item: source.item.id });
        }
        inspectedEquipSlot = null;
        inspectedSlot = to;
        return;
      }
      const to = Number(target.dataset.slot);
      claim({ action: 'unequip', equipSlot: source.slot.slotId, slot: to });
      inspectedEquipSlot = null;
      inspectedSlot = to;
    },
    renderGhost(source) {
      if (source.kind === 'equip') {
        return renderSlotFace(doc, { slot: -1, id: source.slot.itemId, name: source.slot.itemName, count: 1, use: 'equipment' });
      }
      const shown = source.count > 0 ? { ...source.item, count: source.count } : source.item;
      return renderSlotFace(doc, shown);
    },
    onHold() { draw(); },
    onRefused(source, target) {
      if (source.kind === 'pack') {
        if (target.dataset.equipSlot !== undefined) {
          claim({ action: 'equip', slot: source.item.slot, target: target.dataset.equipSlot });
        } else if (target.dataset.slot !== undefined) {
          const to = Number(target.dataset.slot);
          if (to === source.item.slot) showRefusal('Choose a different slot to place the stack.');
          else if (latest !== null && slotItems(latest).get(source.item.slot)?.id !== source.item.id) showRefusal('That slot changed — nothing was moved.');
          else showRefusal('A split stack can only go into an empty slot or onto the same item.');
        }
      } else if (target.dataset.slot !== undefined) {
        showRefusal('Pack capacity or slot contents prevent unequipping there.');
      } else if (target.dataset.equipSlot !== undefined) {
        showRefusal('Drag equipped gear to a pack slot to unequip it.');
      }
    },
    onEnd() { draw(); },
  });

  const sledClaim = (op: 'stow' | 'take', item: string, count: number): void => {
    intents?.claim(WORLD_INTENT, { kind: 'product-payload', contract: WORLD_CONTRACT, data: { action: 'sled', op, item, count } });
  };

  const grid = (columns: number, cells: HTMLElement[]): HTMLElement => {
    const box = doc.createElement('div');
    box.className = 'wy-slot-grid';
    box.style.gridTemplateColumns = `repeat(${columns}, var(--slot-size))`;
    box.append(...cells);
    return box;
  };

  const buildSledTransfer = (values: Values, held: Map<number, SlotItem>): HTMLElement => {
    const activeKeys = new Set<string>();
    const cargoRows = (text(values, 'sledCargo') ?? '').split(';').filter(Boolean).map((entry) => {
      const [id = '', name = '', count = '0'] = entry.split('|');
      const total = Number(count);
      const key = `take:${id}`;
      activeKeys.add(key);
      const saved = transferAmounts.get(key);
      const initialAmount = saved !== undefined ? Math.max(1, Math.min(total, saved)) : undefined;
      if (initialAmount !== undefined) transferAmounts.set(key, initialAmount);
      return { id, name, count: total, initialAmount, disabled: intents === undefined };
    });

    const carriedMap = new Map<string, { name: string; count: number }>();
    for (const item of held.values()) {
      const seen = carriedMap.get(item.id);
      carriedMap.set(item.id, { name: item.name, count: (seen?.count ?? 0) + item.count });
    }
    const packRows = [...carriedMap.entries()].map(([id, item]) => {
      const key = `stow:${id}`;
      activeKeys.add(key);
      const saved = transferAmounts.get(key);
      const initialAmount = saved !== undefined ? Math.max(1, Math.min(item.count, saved)) : undefined;
      if (initialAmount !== undefined) transferAmounts.set(key, initialAmount);
      return {
        id,
        name: item.name,
        count: item.count,
        initialAmount,
        disabled: intents === undefined,
      };
    });
    for (const key of [...transferAmounts.keys()]) {
      if (!activeKeys.has(key)) transferAmounts.delete(key);
    }

    const sledNotice = text(values, 'sledNotice') ?? '';
    const sledNoticeSeq = number(values, 'sledNoticeSeq') ?? 0;
    const transferStatus = sledNoticeSeq > openedSledNoticeSeq && sledNotice.length > 0
      ? {
          text: sledNotice,
          tone: (/full|cannot|choose|stand beside|must be/i.test(sledNotice) ? 'warn' : 'info') as 'warn' | 'info',
        }
      : null;

    const view = buildTransferView(
      doc,
      {
        title: 'On the Sled',
        load: number(values, 'sledLoad') ?? 0,
        limit: number(values, 'sledLimit') ?? 0,
        emptyMessage: 'The sled is empty.',
        actionLabel: 'Take',
        supportsAmount: true,
        rows: cargoRows,
        onAmountChange: (id, amount) => { transferAmounts.set(`take:${id}`, amount); },
        onTransfer: (id, amount) => sledClaim('take', id, amount),
        dataOp: 'take',
      },
      {
        title: 'In Your Pack',
        load: number(values, 'packLoad') ?? 0,
        limit: number(values, 'packLimit') ?? 0,
        emptyMessage: 'Your pack is empty.',
        actionLabel: 'Stow',
        supportsAmount: true,
        rows: packRows,
        onAmountChange: (id, amount) => { transferAmounts.set(`stow:${id}`, amount); },
        onTransfer: (id, amount) => sledClaim('stow', id, amount),
        dataOp: 'stow',
      },
      transferStatus,
    );
    view.dataset.sled = 'near';
    return view;
  };

  const buildActionBar = (
    held: Map<number, SlotItem>,
    hotbarCount: number,
    hotbarEntries: readonly ProjectedHotbarEntry[] | null,
    bindables: readonly ProjectedBindOption[],
    equipmentSlots: readonly ProjectedEquipmentSlot[],
  ): HTMLElement => {
    const bar = doc.createElement('div');
    bar.className = 'wy-action-bar wy-panel';
    bar.setAttribute('role', 'region');
    bar.setAttribute('aria-label', 'Item actions');

    const activeDrag = drag.held();
    if (activeDrag !== null) {
      const prompt = doc.createElement('span');
      prompt.className = 'wy-action-summary';
      if (activeDrag.kind === 'equip') {
        prompt.textContent = `Placing ${activeDrag.slot.itemName} — choose an empty pack slot or matching gear to swap, or press Back to cancel.`;
      } else {
        const qty = activeDrag.count > 0 ? activeDrag.count : activeDrag.item.count;
        prompt.textContent = `Placing ${activeDrag.item.name} ×${qty} — choose a highlighted slot or press Back to cancel.`;
      }
      const cancelMove = button('Cancel move');
      cancelMove.dataset.redrawKey = 'action-cancel-move';
      cancelMove.addEventListener('click', () => { drag.release(); draw(); });
      bar.append(prompt, cancelMove);
      return bar;
    }

    if (inspectedEquipSlot !== null) {
      const eq = equipmentSlots.find((s) => s.slotId === inspectedEquipSlot);
      if (eq) {
        const summary = doc.createElement('span');
        summary.className = 'wy-action-summary';
        const stats = eq.equipped ? formatGearStats(eq) : '';
        summary.textContent = eq.equipped
          ? `${eq.label}: ${eq.itemName}${stats ? ` · ${stats}` : ''}`
          : `${eq.label} (empty)`;
        const actions = doc.createElement('div');
        actions.className = 'wy-action-buttons';
        if (eq.equipped) {
          const unequipBtn = button('Unequip');
          unequipBtn.dataset.redrawKey = 'action-unequip';
          unequipBtn.disabled = intents === undefined;
          unequipBtn.addEventListener('click', () => {
            claim({ action: 'unequip', equipSlot: eq.slotId });
            inspectedEquipSlot = null;
          });
          const moveOutBtn = button('Move to slot');
          moveOutBtn.dataset.redrawKey = 'action-unequip-move';
          moveOutBtn.disabled = intents === undefined;
          moveOutBtn.addEventListener('click', () => { drag.hold({ kind: 'equip', slot: eq }); });
          actions.append(unequipBtn, moveOutBtn);
        }
        const clearBtn = button('Clear');
        clearBtn.dataset.redrawKey = 'action-clear';
        clearBtn.addEventListener('click', () => { inspectedEquipSlot = null; draw(); });
        actions.append(clearBtn);
        bar.append(summary, actions);
        return bar;
      }
      inspectedEquipSlot = null;
    }

    const buildBindControls = (slotIdx: number, boundEntry: ProjectedHotbarEntry | undefined): HTMLElement[] => {
      const nodes: HTMLElement[] = [];
      if (bindables.length > 0) {
        const bindSelect = doc.createElement('select');
        bindSelect.className = 'wy-bind-select';
        bindSelect.dataset.noStep = '';
        bindSelect.dataset.redrawKey = `action-bind-select-${slotIdx}`;
        bindSelect.setAttribute('aria-label', `Bind formula, action, or technique to hotbar slot ${slotIdx + 1}`);
        bindSelect.disabled = intents === undefined;
        const placeholder = doc.createElement('option');
        placeholder.value = '';
        placeholder.textContent = boundEntry && boundEntry.kind !== 'empty' && boundEntry.kind !== 'item'
          ? `Rebind slot ${slotIdx + 1}…`
          : `Bind slot ${slotIdx + 1}…`;
        bindSelect.append(placeholder);
        for (const opt of bindables) {
          const option = doc.createElement('option');
          option.value = `${opt.kind}:${opt.id}`;
          option.textContent = opt.label;
          bindSelect.append(option);
        }
        bindSelect.addEventListener('change', () => {
          const raw = bindSelect.value;
          const sep = raw.indexOf(':');
          if (sep > 0) {
            claim({ action: 'bind', slot: slotIdx, kind: raw.slice(0, sep), id: raw.slice(sep + 1) });
          }
          bindSelect.value = '';
        });
        nodes.push(bindSelect);
      }
      if (boundEntry && boundEntry.kind !== 'empty' && boundEntry.kind !== 'item') {
        const unbindBtn = button('Clear binding');
        unbindBtn.dataset.redrawKey = 'action-unbind-hotbar';
        unbindBtn.disabled = intents === undefined;
        unbindBtn.addEventListener('click', () => claim({ action: 'bind', slot: slotIdx, kind: 'empty' }));
        nodes.push(unbindBtn);
      }
      return nodes;
    };

    const inspectedEntry = inspectedSlot !== null && inspectedSlot < hotbarCount
      ? hotbarEntries?.find((e) => e.slot === inspectedSlot)
      : undefined;
    const isBoundNonItem = inspectedEntry !== undefined && inspectedEntry.kind !== 'empty' && inspectedEntry.kind !== 'item';
    const item = inspectedSlot !== null && !isBoundNonItem ? held.get(inspectedSlot) : undefined;

    if (inspectedSlot !== null && inspectedSlot < hotbarCount && item === undefined) {
      const summary = doc.createElement('span');
      summary.className = 'wy-action-summary';
      summary.textContent = isBoundNonItem
        ? `Hotbar ${inspectedSlot + 1}: ${inspectedEntry.label} (${inspectedEntry.kind})`
        : `Hotbar slot ${inspectedSlot + 1} (empty)`;
      const actions = doc.createElement('div');
      actions.className = 'wy-action-buttons';
      const readyBtn = button('Ready slot');
      readyBtn.dataset.redrawKey = 'action-select-hotbar';
      readyBtn.disabled = intents === undefined;
      readyBtn.addEventListener('click', () => claim({ action: 'select', slot: inspectedSlot! }));
      actions.append(readyBtn);
      if (isBoundNonItem) {
        const activateBtn = button('Activate');
        activateBtn.dataset.redrawKey = 'action-activate-binding';
        activateBtn.disabled = intents === undefined || paused || !inspectedEntry.usable;
        if (paused) activateBtn.dataset.tooltip = 'Resume play to activate hotbar bindings.';
        else if (inspectedEntry.refusal) activateBtn.dataset.tooltip = inspectedEntry.refusal;
        activateBtn.addEventListener('click', () => claim({ action: 'use', slot: inspectedSlot! }));
        actions.append(activateBtn);
      }
      actions.append(...buildBindControls(inspectedSlot, inspectedEntry));
      const clearBtn = button('Clear');
      clearBtn.dataset.redrawKey = 'action-clear';
      clearBtn.addEventListener('click', () => { inspectedSlot = null; draw(); });
      actions.append(clearBtn);
      bar.append(summary, actions);
      return bar;
    }

    if (item === undefined || inspectedSlot === null) {
      const hint = doc.createElement('span');
      hint.className = 'wy-action-summary wy-muted';
      hint.textContent = 'Select any item or hotbar slot for actions & bindings, or drag stacks (Shift/right-drag for half).';
      bar.append(hint);
      return bar;
    }

    const summary = doc.createElement('span');
    summary.className = 'wy-action-summary';
    summary.textContent = `${item.name} ×${item.count}`;

    const actions = doc.createElement('div');
    actions.className = 'wy-action-buttons';

    const usable = item.use === 'food' || item.use === 'healing';
    const useBtn = button(item.use === 'food' ? 'Eat' : item.use === 'healing' ? 'Apply' : 'Use');
    useBtn.dataset.redrawKey = 'action-use';
    useBtn.disabled = intents === undefined || !usable;
    if (!usable) {
      useBtn.dataset.tooltip = item.use === 'equipment'
        ? `Equip ${item.name} to wear or wield it.`
        : `${item.name} cannot be consumed directly from the pack.`;
    }
    useBtn.addEventListener('click', () => claim({ action: 'use', item: item.id, slot: item.slot }));

    const equipBtn = button('Equip');
    equipBtn.dataset.redrawKey = 'action-equip';
    equipBtn.disabled = intents === undefined;
    equipBtn.addEventListener('click', () => {
      claim({ action: 'equip', slot: item.slot });
      if (item.use === 'equipment') inspectedSlot = null;
    });

    const moveBtn = button('Move');
    moveBtn.dataset.redrawKey = 'action-move';
    moveBtn.disabled = intents === undefined;
    moveBtn.addEventListener('click', () => { drag.hold({ kind: 'pack', item, count: 0 }); });

    const splitBtn = button('Split half');
    splitBtn.dataset.redrawKey = 'action-split';
    splitBtn.disabled = intents === undefined || item.count <= 1;
    if (item.count <= 1) splitBtn.dataset.tooltip = 'Requires more than one item in the stack.';
    splitBtn.addEventListener('click', () => { drag.hold({ kind: 'pack', item, count: Math.ceil(item.count / 2) }); });

    actions.append(useBtn, equipBtn);

    if (inspectedSlot < hotbarCount) {
      const selectBtn = button('Ready slot');
      selectBtn.dataset.redrawKey = 'action-select-hotbar';
      selectBtn.disabled = intents === undefined;
      selectBtn.addEventListener('click', () => claim({ action: 'select', slot: item.slot }));
      actions.append(selectBtn, ...buildBindControls(inspectedSlot, inspectedEntry));
    } else if (hotbarCount > 0) {
      const assignBtn = button('Assign Hotbar');
      assignBtn.dataset.redrawKey = 'action-assign-hotbar';
      assignBtn.disabled = intents === undefined;
      assignBtn.addEventListener('click', () => {
        // Prefer a hotbar slot free of both items and typed bindings; fall back to selected slot (C# clears any prior binding on move).
        const targetSlot = pickAssignHotbarSlot(hotbarCount, held, hotbarEntries, latest !== null ? selectedSlot(latest) : 0);
        claim({ action: 'move', from: item.slot, to: targetSlot, item: item.id });
        inspectedSlot = targetSlot;
      });
      actions.append(assignBtn);
    }

    const requestDiscard = (amount: number): void => {
      const slot = item.slot;
      const itemId = item.id;
      const count = Math.max(1, Math.min(amount, item.count));
      const all = count >= item.count;
      const runDiscard = (): void => {
        claim({ action: 'drop', slot, count, item: itemId });
        if (all) inspectedSlot = null;
      };
      if (confirm) {
        confirm.ask({
          message: all
            ? `Permanently discard ${item.count > 1 ? `all ${count}` : '1'} × ${item.name}? Discarded items cannot be recovered.`
            : `Permanently discard ${count} of ${item.count} × ${item.name}? Discarded items cannot be recovered.`,
          accept: all && item.count > 1 ? `Discard all (${count})` : `Discard ${count}`,
          onAccept: runDiscard,
        });
      } else {
        runDiscard();
      }
    };

    const clearBtn = button('Clear');
    clearBtn.dataset.redrawKey = 'action-clear';
    clearBtn.addEventListener('click', () => { inspectedSlot = null; draw(); });

    actions.append(moveBtn, splitBtn);
    if (item.count > 1) {
      const discardOneBtn = button('Discard 1');
      discardOneBtn.dataset.redrawKey = 'action-discard-one';
      discardOneBtn.dataset.tooltip = 'Permanently discard 1 item from this stack (asks to confirm).';
      discardOneBtn.disabled = intents === undefined;
      discardOneBtn.addEventListener('click', () => requestDiscard(1));

      const discardAllBtn = button(`Discard all (${item.count})`);
      discardAllBtn.dataset.redrawKey = 'action-discard-all';
      discardAllBtn.dataset.tooltip = 'Permanently discard the entire stack (asks to confirm).';
      discardAllBtn.disabled = intents === undefined;
      discardAllBtn.addEventListener('click', () => requestDiscard(item.count));
      actions.append(discardOneBtn, discardAllBtn);
    } else {
      const discardBtn = button('Discard');
      discardBtn.dataset.redrawKey = 'action-discard';
      discardBtn.dataset.tooltip = 'Permanently discard this item (asks to confirm).';
      discardBtn.disabled = intents === undefined;
      discardBtn.addEventListener('click', () => requestDiscard(1));
      actions.append(discardBtn);
    }
    actions.append(clearBtn);

    bar.append(summary, actions);
    return bar;
  };

  const packView = (values: Values): HTMLElement => {
    const view = doc.createElement('div');
    view.className = 'wy-pack-layout';
    const held = slotItems(values);
    const first = hotbarSlots(values);
    const sledNear = number(values, 'sledNear') === 1;
    if (!sledNear && packSubView === 'sled') packSubView = 'pack';

    if (sledNear) {
      const subRow = doc.createElement('div');
      subRow.className = 'wy-subtab-row';
      const packBtn = button('Pack & Gear');
      packBtn.dataset.redrawKey = 'sub-pack';
      packBtn.setAttribute('aria-pressed', String(packSubView === 'pack'));
      packBtn.addEventListener('click', () => { packSubView = 'pack'; transferAmounts.clear(); draw(); });

      const sledBtn = button(`Sled Cargo (${number(values, 'sledLoad') ?? 0}/${number(values, 'sledLimit') ?? 0})`);
      sledBtn.dataset.redrawKey = 'sub-sled';
      sledBtn.setAttribute('aria-pressed', String(packSubView === 'sled'));
      sledBtn.addEventListener('click', () => {
        if (packSubView !== 'sled') openedSledNoticeSeq = number(values, 'sledNoticeSeq') ?? 0;
        packSubView = 'sled';
        draw();
      });

      subRow.append(packBtn, sledBtn);
      view.append(subRow);
    }

    if (packSubView === 'sled' && sledNear) {
      view.append(buildSledTransfer(values, held));
      return view;
    }

    const load = number(values, 'packLoad') ?? 0;
    const limit = number(values, 'packLimit') ?? 0;

    const top = doc.createElement('div');
    top.className = 'wy-pack-columns';

    // Left column: Equipment + Gear Totals + Carrying load
    const worn = doc.createElement('section');
    worn.className = 'wy-pack-section wy-panel wy-pack-equip-pane';
    const wornHeading = doc.createElement('h3');
    wornHeading.className = 'wy-section-label';
    wornHeading.textContent = 'Equipment';

    const equipmentSlots = resolveEquipmentSlots(values);
    const equipSummary = readProjectedEquipmentSummary(values);
    const onEquipSelect = (eq: ProjectedEquipmentSlot): void => {
      inspectedSlot = null;
      inspectedEquipSlot = inspectedEquipSlot === eq.slotId ? null : eq.slotId;
      draw();
    };
    const onDoubleUnequip = (eq: ProjectedEquipmentSlot): void => {
      if (eq.equipped) {
        claim({ action: 'unequip', equipSlot: eq.slotId });
        inspectedEquipSlot = null;
      }
    };

    const meter = doc.createElement('div');
    meter.className = 'wy-pack-load';
    const loadLabel = doc.createElement('span');
    loadLabel.textContent = 'Load';
    const bar = doc.createElement('span');
    bar.className = 'wy-bar';
    bar.style.setProperty('--bar-fill', 'var(--vital-stamina)');
    const fill = doc.createElement('span');
    fill.style.width = `${limit > 0 ? Math.min(100, (load / limit) * 100) : 0}%`;
    bar.append(fill);
    const loadValue = doc.createElement('span');
    loadValue.textContent = `${load} / ${limit}`;
    meter.append(loadLabel, bar, loadValue);

    worn.append(
      wornHeading,
      grid(2, equipmentSlots.map((eq) => createEquipmentButton(doc, eq, {
        active: inspectedEquipSlot === eq.slotId,
        onSelect: onEquipSelect,
        onDoubleUnequip,
      }))),
    );
    if (equipSummary !== null) {
      const statsList = doc.createElement('dl');
      statsList.className = 'wy-equip-summary';
      const addStat = (term: string, val: string): void => {
        const dt = doc.createElement('dt');
        dt.textContent = term;
        const dd = doc.createElement('dd');
        dd.textContent = val;
        statsList.append(dt, dd);
      };
      addStat('Armour', equipSummary.guardBonus > 0 ? `${equipSummary.armour} (+${equipSummary.guardBonus})` : String(equipSummary.armour));
      addStat('Warmth', `${Math.round(equipSummary.warmth)}%`);
      addStat('Waterproof', `${Math.round(equipSummary.waterproof)}%`);
      worn.append(statsList);
    }
    worn.append(meter);

    // Right column: Category filters, Item Action Bar, Pack grid, Hotbar row
    const packPane = doc.createElement('section');
    packPane.className = 'wy-pack-section wy-pack-grid-pane';

    const filterRow = doc.createElement('div');
    filterRow.className = 'wy-subtab-row';
    for (const filter of PACK_FILTERS) {
      const btn = button(filter.label);
      btn.dataset.redrawKey = `filter-${filter.id}`;
      btn.setAttribute('aria-pressed', String(packFilter === filter.id));
      btn.addEventListener('click', () => { packFilter = filter.id; draw(); });
      filterRow.append(btn);
    }

    const onSlotActivate = (slotIndex: number, item: SlotItem | undefined): void => {
      if (item !== undefined || slotIndex < first) {
        inspectedEquipSlot = null;
        inspectedSlot = inspectedSlot === slotIndex ? null : slotIndex;
        if (slotIndex < first && item === undefined) {
          claim({ action: 'select', slot: slotIndex });
        }
        draw();
      }
    };
    const onDoubleUse = (item: SlotItem): void => {
      if (item.use === 'equipment') {
        claim({ action: 'equip', slot: item.slot });
        inspectedSlot = null;
      } else {
        claim({ action: 'use', item: item.id, slot: item.slot });
      }
    };

    const packHeading = doc.createElement('h3');
    packHeading.className = 'wy-section-label';
    packHeading.textContent = 'Pack';

    const hotbarHeading = doc.createElement('h3');
    hotbarHeading.className = 'wy-section-label';
    hotbarHeading.textContent = 'Hotbar';

    const chosenHotbar = selectedSlot(values);
    const projectedHotbar = readProjectedHotbar(values);
    const bindables = readProjectedBindableEntries(values);
    const hotbarBySlot = new Map<number, ProjectedHotbarEntry>();
    if (projectedHotbar) {
      for (const entry of projectedHotbar) hotbarBySlot.set(entry.slot, entry);
    }
    packPane.append(
      filterRow,
      buildActionBar(held, first, projectedHotbar, bindables, equipmentSlots),
      packHeading,
      grid(ROW_SLOTS, Array.from({ length: packSlots(values) }, (_, index) => {
        const slotIndex = first + index;
        const item = held.get(slotIndex);
        return createSlotButton(doc, slotIndex, item, {
          active: inspectedSlot === slotIndex,
          dimmed: item !== undefined && !matchesFilter(item, packFilter),
          onActivate: onSlotActivate,
          onDoubleUse,
        });
      })),
      hotbarHeading,
      grid(ROW_SLOTS, Array.from({ length: first }, (_, slot) => {
        const projected = hotbarBySlot.get(slot);
        const boundNonItem = projected !== undefined && projected.kind !== 'empty' && projected.kind !== 'item';
        const item = boundNonItem ? undefined : held.get(slot);
        return createSlotButton(doc, slot, item, {
          hotbar: true,
          selected: slot === chosenHotbar,
          active: inspectedSlot === slot,
          dimmed: item !== undefined && !matchesFilter(item, packFilter),
          binding: projected,
          onActivate: onSlotActivate,
          onDoubleUse,
        });
      })),
    );

    top.append(worn, packPane);
    view.append(top);

    const last = text(values, 'lastInventory');
    if (last !== null && last !== '' && last !== 'none') {
      const note = doc.createElement('p');
      note.className = 'wy-pack-hint';
      note.textContent = last;
      view.append(note);
    }
    return view;
  };

  const journalView = (values: Values): HTMLElement => {
    const view = doc.createElement('div');
    view.className = 'wy-journal-layout';
    const known = places(values);
    const me = standing(values);
    const found = number(values, 'discoveryPlaces') ?? known.length;
    const visited = number(values, 'discoveryVisited') ?? 0;

    const mapCol = doc.createElement('div');
    mapCol.className = 'wy-journal-map-col';
    const map = doc.createElementNS('http://www.w3.org/2000/svg', 'svg');
    map.setAttribute('class', 'wy-journal-map');
    map.setAttribute('role', 'img');
    map.setAttribute('aria-label', 'Local map of discovered places');
    drawMap(map, values, MAP_VIEW_SIZE, { maximumReach: MAP_REACH_METRES, margin: MAP_MARGIN, labels: true });
    mapCol.append(map);

    if (onOpenWorldMap) {
      const openWorldBtn = button('Open world map');
      openWorldBtn.dataset.redrawKey = 'open-world-map';
      openWorldBtn.addEventListener('click', () => { close(); onOpenWorldMap(); });
      mapCol.append(openWorldBtn);
    }

    const list = doc.createElement('div');
    list.className = 'wy-journal-places';
    const summary = doc.createElement('p');
    summary.className = 'wy-form-note';
    summary.textContent = `${found} places charted, ${visited} visited. Filled marks show places you have stood at.`;
    list.append(summary);

    const filterRow = doc.createElement('div');
    filterRow.className = 'wy-subtab-row';
    for (const [id, label] of [['all', 'All'], ['visited', 'Visited'], ['seen', 'Seen']] as const) {
      const btn = button(label);
      btn.dataset.redrawKey = `journal-filter-${id}`;
      btn.setAttribute('aria-pressed', String(journalFilter === id));
      btn.addEventListener('click', () => { journalFilter = id; draw(); });
      filterRow.append(btn);
    }
    list.append(filterRow);

    const distance = (x: number, z: number): number => Math.hypot(x - me.x, z - me.z);
    const filtered = known
      .filter((p) => journalFilter === 'all' || (journalFilter === 'visited' ? p.visited : !p.visited))
      .sort((a, b) => distance(a.x, a.z) - distance(b.x, b.z));

    if (filtered.length === 0) {
      const empty = doc.createElement('p');
      empty.className = 'wy-form-note';
      empty.textContent = known.length === 0
        ? 'Nothing charted yet. Landmarks enter the journal as you approach them.'
        : 'No places match this filter.';
      list.append(empty);
    }
    for (const place of filtered) {
      const row = doc.createElement('div');
      row.className = 'wy-row-card wy-panel';
      // Make journal rows focusable so D-pad / Left Stick reach every entry down to row 48 (#11784 R11784-17).
      row.tabIndex = 0;
      row.dataset.redrawKey = `journal-place-${place.name}-${Math.round(place.x)}-${Math.round(place.z)}`;
      const swatch = doc.createElement('span');
      swatch.className = 'wy-place-swatch';
      const colour = mark(place);
      swatch.style.color = colour;
      if (place.visited) swatch.style.background = colour;
      const name = doc.createElement('span');
      name.className = 'wy-place-name';
      name.textContent = place.name;
      const stage = doc.createElement('span');
      stage.className = 'wy-place-stage';
      stage.textContent = place.visited ? 'Visited' : 'Seen';
      const dist = doc.createElement('span');
      dist.className = 'wy-place-dist';
      dist.textContent = `${Math.round(distance(place.x, place.z))} m ${bearing(place.x - me.x, place.z - me.z)}`;
      row.append(swatch, name, stage, dist);
      list.append(row);
    }

    view.append(mapCol, list);
    return view;
  };

  const screenSignature = (values: Values | null): string => {
    if (values === null) return 'waiting';
    if (activeTab === 'pack') {
      const heldDrag = drag.held();
      const dragSig = heldDrag === null ? ''
        : heldDrag.kind === 'equip' ? `equip:${heldDrag.slot.slotId}:${heldDrag.slot.itemId}`
        : `pack:${heldDrag.item.slot}:${heldDrag.item.id}:${heldDrag.count}`;
      return [
        packSubView,
        packFilter,
        String(inspectedSlot ?? ''),
        String(inspectedEquipSlot ?? ''),
        dragSig,
        String(openedSledNoticeSeq),
        String(paused),
        ...['packItems', 'packLoad', 'packLimit', 'lastInventory', 'hotbarSelected', 'sledNear', 'sledLoad', 'sledLimit', 'sledCargo', 'sledNotice', 'sledNoticeSeq']
          .map((key) => String(values[key])),
        JSON.stringify(values['hotbarEntries'] ?? null),
        JSON.stringify(values['equipment'] ?? null),
        JSON.stringify(values['equipmentSummary'] ?? null),
      ].join('/');
    }
    if (activeTab === 'character') {
      return [
        'health', 'maximumHealth', 'stamina', 'maximumStamina', 'satiety', 'breath', 'maximumBreath',
        'wetness', 'chill', 'weather', 'sheltered', 'sporeMark', 'footing', 'level', 'experience',
        'worldTime', 'night', 'packLoad', 'packLimit', 'discoveryPlaces', 'discoveryVisited', 'defeats',
      ].map((key) => String(values[key])).join('/') + `/${JSON.stringify(values['statuses'] ?? null)}/${JSON.stringify(values['character'] ?? null)}/${JSON.stringify(values['equipmentSummary'] ?? null)}`;
    }
    if (activeTab === 'fieldcraft') {
      return `${selectedRecipeId ?? ''}/${String(values['recipeBook'])}/${String(values['packItems'])}/${String(values['lastInventory'])}`;
    }
    if (activeTab === 'system') {
      return 'system-persistent';
    }
    const step = (key: string): number => Math.round((number(values, key) ?? 0) / JOURNAL_STEP_METRES);
    return `${journalFilter}/${text(values, 'journalPlaces')}/${step('playerX')}/${step('playerZ')}`;
  };

  const syncFullscreenClass = (): void => {
    host.classList.toggle('is-fullscreen-dialog', dialog.open && activeTab === 'journal');
  };

  const closeAll = (resumeIfPaused = true): void => {
    const wasPaused = paused;
    if (activeTab === null && !wasPaused) return;
    // #12787 / #12826 R12826-1: while a paused pack deed is actively passing time, the first
    // Escape/Start/Back press stops time from passing and keeps the Player Menu open until a second press resumes.
    if (wasPaused && resumeIfPaused && passingInPause) {
      worldClaim({ action: 'menu-resume', stopOnly: true });
      return;
    }
    activeTab = null;
    inspectedSlot = null;
    inspectedEquipSlot = null;
    openedSledNoticeSeq = latest !== null ? (number(latest, 'sledNoticeSeq') ?? 0) : 0;
    transferAmounts.clear();
    showSystemPage('main');
    drag.release();
    if (dialog.open) dialog.close();
    syncFullscreenClass();
    if (wasPaused && resumeIfPaused) worldClaim({ action: 'menu-resume' });
    draw();
    openLayer('menu', false);
    openLayer('screen', false);
    onStateChange?.();
  };

  const draw = (): void => {
    onPackOpenChange?.(activeTab === 'pack');
    if (latest !== null) {
      const nowPaused = number(latest, 'menuPaused') === 1;
      passingInPause = nowPaused && number(latest, 'menuPassing') === 1;
      const onTitle = number(latest, 'menuTitle') === 1;
      const onWorldMap = number(latest, 'worldMapOpen') === 1;
      sysQuitBtn.hidden = number(latest, 'menuQuit') !== 1;
      sysDebugStarts.render(latest);
      const worldMsg = text(latest, 'worldMessage') ?? '';
      if (worldMsg !== lastWorldMessage) {
        lastWorldMessage = worldMsg;
        if (activeTab === 'system' && worldMsg !== '') {
          systemStatus.textContent = worldMsg;
          systemStatus.hidden = false;
        }
      }
      if (onTitle) {
        paused = false;
        if (activeTab !== null) closeAll(false);
        return;
      }
      // Pause (Esc, controller Start, radial Pause Menu) opens the unified Player Menu directly on System (#11784 R11784-4).
      if (nowPaused !== paused) {
        paused = nowPaused;
        if (paused) {
          systemSubPage = 'main';
          activeTab = 'system';
          showSystemPage('main');
          if (!suspended && !dialog.open) dialog.showModal();
          openLayer('menu', true);
          openLayer('screen', activeTab !== null && (dialog.open || suspended));
        } else {
          openLayer('menu', false);
          if (activeTab === 'system') {
            closeAll(false);
            return;
          }
        }
      }
      // Close non-system gameplay tabs if World Map took over (#11784 R11784-11).
      if (activeTab !== null && activeTab !== 'system' && onWorldMap) {
        closeAll(false);
        return;
      }
    }
    if (activeTab === null) return;

    const onWorldMap = latest !== null && number(latest, 'worldMapOpen') === 1;
    tablist.hidden = onWorldMap;
    title.textContent = activeTab === 'system'
      ? (systemSubPage === 'world' ? 'New Expedition'
        : systemSubPage === 'debug' ? 'Debug Starts'
        : (paused ? 'Paused' : TAB_LABELS.system))
      : TAB_LABELS[activeTab];
    dialog.dataset.size = screenDialogSize(activeTab, systemSubPage);
    if (activeTab === 'journal') dialog.dataset.surface = 'paper';
    else delete dialog.dataset.surface;
    syncFullscreenClass();

    for (const tab of TABS) {
      tabButtons[tab].setAttribute('aria-selected', String(tab === activeTab));
    }

    const sig = `${activeTab}:${screenSignature(latest)}`;
    const rebuilt = redraw(body, sig, () => {
      if (activeTab === 'system') {
        body.replaceChildren(systemRoot);
        return;
      }
      if (latest === null) {
        const waiting = doc.createElement('p');
        waiting.className = 'wy-form-note';
        waiting.textContent = 'Waiting for the game…';
        body.replaceChildren(waiting);
        return;
      }
      if (activeTab === 'pack') body.replaceChildren(packView(latest));
      else if (activeTab === 'character') body.replaceChildren(buildCharacterView(doc, latest));
      else if (activeTab === 'fieldcraft') {
        body.replaceChildren(buildFieldcraftView(doc, latest, {
          selectedId: selectedRecipeId,
          onSelect: (id) => { selectedRecipeId = id; draw(); },
          onCraft: (id) => claim({ action: 'craft', recipe: id }),
          canCraft: intents !== undefined,
        }));
      } else {
        body.replaceChildren(journalView(latest));
      }
    });
    if (rebuilt && activeTab === 'pack') drag.remark();
    scrollbar.update();
  };

  const close = (): void => {
    if (activeTab === null) return;
    if (activeTab === 'system' && systemSubPage !== 'main') {
      showSystemPage('main');
      return;
    }
    closeAll();
  };

  const isBlockedByWorldOrTitle = (which?: ScreenTab): boolean => {
    if (latest === null) return false;
    if (number(latest, 'menuTitle') === 1) return true;
    return which !== 'system' && number(latest, 'worldMapOpen') === 1;
  };

  const selectTab = (which: ScreenTab): void => {
    // Never open or leak `layers.screen` while the World Map (for gameplay tabs) or Title Screen owns the view (#11784 R11784-12).
    if (isBlockedByWorldOrTitle(which)) {
      if (!paused) closeAll(false);
      return;
    }
    drag.release();
    if (which === 'pack' && activeTab !== 'pack') {
      openedSledNoticeSeq = latest !== null ? (number(latest, 'sledNoticeSeq') ?? 0) : 0;
      transferAmounts.clear();
    }
    activeTab = which;
    if (!suspended && !dialog.open) dialog.showModal();
    draw();
    openLayer('screen', activeTab !== null && (dialog.open || suspended));
    onStateChange?.();
  };

  const show = (which: ScreenTab): void => {
    if (activeTab === which && dialog.open) {
      close();
      return;
    }
    selectTab(which);
  };

  const pause = (): void => {
    if (!paused) worldClaim({ action: 'menu-pause' });
    else if (!dialog.open) selectTab('system');
  };

  const stepTab = (direction: -1 | 1): void => {
    if (activeTab === null) return;
    if (latest !== null && number(latest, 'worldMapOpen') === 1) return;
    const index = TABS.indexOf(activeTab);
    const next = TABS[(index + direction + TABS.length) % TABS.length]!;
    selectTab(next);
  };

  const SCREEN_SHORTCUTS: readonly ScreenTab[] = ['pack', 'character', 'fieldcraft', 'journal'];
  const OPENING_PRESS_MS = 200;
  let openedViaProjectionAt = -Infinity;

  const canTriggerShortcut = (): boolean =>
    !layers.loading && !layers.menu && !layers.options && !layers.title && !layers.town && !layers.ring && !layers.developer && !isBlockedByWorldOrTitle();

  const onKey = (event: KeyboardEvent): void => {
    if (event.repeat || !canTriggerShortcut()) return;
    for (const tab of SCREEN_SHORTCUTS) {
      if (!bindings.matchesKey(tab, event.code)) continue;
      event.preventDefault();
      if (dialog.open && activeTab === tab && performance.now() - openedViaProjectionAt < OPENING_PRESS_MS) return;
      show(tab);
      return;
    }
  };

  const onPointerDown = (event: PointerEvent): void => {
    if (!canTriggerShortcut()) return;
    for (const tab of SCREEN_SHORTCUTS) {
      if (!bindings.matchesMouse(tab, event.button)) continue;
      // Never intercept normal primary left-click on controls inside the already-open Player Menu dialog.
      if (dialog.open && event.button === 0 && event.target instanceof Element && dialog.contains(event.target) && event.target !== dialog) return;
      event.preventDefault();
      if (dialog.open && activeTab === tab && performance.now() - openedViaProjectionAt < OPENING_PRESS_MS) return;
      show(tab);
      return;
    }
  };

  const handleShortcutButton = (button: string): boolean => {
    if (!canTriggerShortcut()) return false;
    for (const tab of SCREEN_SHORTCUTS) {
      if (!bindings.matchesButton(tab, button)) continue;
      if (dialog.open && activeTab === tab && performance.now() - openedViaProjectionAt < OPENING_PRESS_MS) return true;
      show(tab);
      return true;
    }
    return false;
  };

  window.addEventListener('keydown', onKey, true);
  window.addEventListener('pointerdown', onPointerDown, true);
  latest = projection === undefined ? null : projectionValues(projection.current());
  let lastScreenOpenSeq: number = (latest === null ? null : number(latest, 'screenOpenSequence')) ?? 0;
  const unsubscribe = projection?.subscribe((envelope) => {
    latest = projectionValues(envelope);
    const openSeq = latest === null ? null : number(latest, 'screenOpenSequence');
    if (openSeq !== null && openSeq > lastScreenOpenSeq) {
      lastScreenOpenSeq = openSeq;
      const target = latest === null ? null : text(latest, 'screenOpenTarget');
      if (target !== null && SCREEN_SHORTCUTS.includes(target as ScreenTab) && canTriggerShortcut()) {
        openedViaProjectionAt = performance.now();
        show(target as ScreenTab);
      }
    }
    draw();
  });
  draw();

  const isVisibleInDialog = (el: HTMLElement, view: DOMRect): boolean => {
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0 && r.bottom > view.top + 1 && r.top < view.bottom - 1;
  };

  const isFullyVisibleInDialog = (el: HTMLElement, view: DOMRect): boolean => {
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0 && r.top >= view.top && r.bottom <= view.bottom;
  };

  const pageScroll = (direction: -1 | 1): void => {
    if (!dialog.open) return;
    const maxScroll = Math.max(0, dialog.scrollHeight - dialog.clientHeight);
    if (maxScroll <= 0) return;
    const step = Math.max(120, Math.round(dialog.clientHeight * 0.7));
    dialog.scrollTop = Math.max(0, Math.min(maxScroll, dialog.scrollTop + direction * step));
    scrollbar.update();
    // Never leave an offscreen button focused after page scrolling so A cannot activate scrolled-away controls (#11784 R11784-18).
    const active = doc.activeElement instanceof HTMLElement && dialog.contains(doc.activeElement) ? doc.activeElement : null;
    const view = dialog.getBoundingClientRect();
    if (active && !isVisibleInDialog(active, view)) {
      const all = Array.from(dialog.querySelectorAll<HTMLElement>(FOCUSABLE));
      const full = all.filter((el) => isFullyVisibleInDialog(el, view));
      const candidates = full.length > 0 ? full : all.filter((el) => isVisibleInDialog(el, view));
      const next = direction > 0 ? candidates[0] : candidates[candidates.length - 1];
      if (next) next.focus({ preventScroll: true });
      else active.blur();
    }
  };

  const pageHint = (): string | null =>
    dialog.open && dialog.scrollHeight > dialog.clientHeight + 2 ? 'Scroll' : null;

  return {
    dialog,
    isOpen: () => dialog.open,
    isPaused: () => paused,
    open: show,
    pause,
    close,
    stepTab,
    pageScroll,
    pageHint,
    handleShortcutButton,
    setSuspended(next: boolean) {
      if (suspended === next) return;
      suspended = next;
      if (suspended && dialog.open) dialog.close();
      else if (!suspended && activeTab !== null && !dialog.open) {
        dialog.showModal();
        scrollbar.update();
      }
      syncFullscreenClass();
    },
    dispose() {
      unsubscribe?.();
      window.removeEventListener('keydown', onKey, true);
      window.removeEventListener('pointerdown', onPointerDown, true);
      window.clearTimeout(refusalTimer);
      onPackOpenChange?.(false);
      host.classList.remove('is-fullscreen-dialog');
      openLayer('menu', false);
      openLayer('screen', false);
      scrollbar.dispose();
      sysDebugStarts.dispose();
      drag.dispose();
      if (dialog.open) dialog.close();
      dialog.remove();
      refusal.remove();
    },
  };
}
