import { number, text, type Values } from './hud.js';

/** What one occupied slot holds, from the product's `packItems`. */
export interface SlotItem {
  readonly slot: number;
  readonly id: string;
  readonly name: string;
  readonly count: number;
  readonly use: string;
}

export const MAX_STACK = 99;

/**
 * Matches C#'s `InventorySlots.PlanMove` eligibility exactly (#11784 R11784-5):
 * - Source slot is never a valid destination.
 * - Empty slots accept whole stacks and partial splits.
 * - Same-item slots accept moves/splits when below `maxStack`.
 * - Different-item slots accept whole-stack swaps only (never partial splits).
 */
export function canAcceptSlotDrop(
  held: ReadonlyMap<number, SlotItem>,
  source: { readonly item: SlotItem; readonly count: number },
  targetSlot: number,
  maxStack = MAX_STACK,
): boolean {
  if (!Number.isInteger(targetSlot) || targetSlot < 0 || targetSlot === source.item.slot) return false;
  const onto = held.get(targetSlot);
  if (onto === undefined) return true;
  if (onto.id === source.item.id) return onto.count < maxStack;
  const isPartial = source.count > 0 && source.count < source.item.count;
  return !isPartial;
}

export interface HotbarSlotSummary {
  readonly slot: number;
  readonly kind: string;
  readonly id?: string;
  readonly label?: string;
  readonly use?: string;
}

/**
 * Picks the destination hotbar slot for "Assign Hotbar" (#11784 R11784-8):
 * prefers the first hotbar slot that holds neither a carried item nor a non-empty typed binding
 * (formula/action/technique), falling back to the selected hotbar slot when all slots are occupied.
 */
export function pickAssignHotbarSlot(
  hotbarCount: number,
  held: ReadonlyMap<number, SlotItem>,
  entries: readonly HotbarSlotSummary[] | null | undefined,
  fallbackSelected: number,
): number {
  const bySlot = new Map<number, HotbarSlotSummary>();
  if (entries) {
    for (const entry of entries) bySlot.set(entry.slot, entry);
  }
  for (let s = 0; s < hotbarCount; s++) {
    const entry = bySlot.get(s);
    const hasBinding = entry !== undefined && entry.kind !== 'empty';
    if (!held.has(s) && !hasBinding) return s;
  }
  if (hotbarCount <= 0) return 0;
  return Math.max(0, Math.min(hotbarCount - 1, Math.trunc(fallbackSelected)));
}

/** Equipment slot labels shown beside the pack until full equipment lands. */
export const EQUIPMENT = ['Head', 'Body', 'Hands', 'Feet', 'Main hand', 'Off hand'] as const;

export const slotItems = (values: Values): Map<number, SlotItem> => new Map((text(values, 'packItems') ?? '').split(';')
  .filter((entry) => entry.length > 0)
  .map((entry) => {
    const [slot = '-1', id = '', name = '', count = '0', use = 'material'] = entry.split('|');
    return [Number(slot), { slot: Number(slot), id, name, count: Number(count), use }] as const;
  }));

export const hotbarSlots = (values: Values): number => number(values, 'hotbarSlots') ?? 0;
export const packSlots = (values: Values): number => number(values, 'packSlots') ?? 0;
export const selectedSlot = (values: Values): number => number(values, 'hotbarSelected') ?? 0;

/** Builds the inner visual nodes (skin icon hook, swatch, glyph, stack count) for an item slot or drag ghost. */
export function renderSlotFace(doc: Document, item: SlotItem): HTMLElement[] {
  const icon = doc.createElement('span');
  icon.className = 'wy-slot-icon';
  icon.setAttribute('aria-hidden', 'true');

  const swatch = doc.createElement('span');
  swatch.className = 'wy-slot-swatch';
  swatch.dataset.use = item.use;

  const glyph = doc.createElement('span');
  glyph.className = 'wy-slot-glyph';
  glyph.textContent = item.name.slice(0, 1);

  const count = doc.createElement('span');
  count.className = 'wy-slot-count';
  count.textContent = item.count > 1 ? String(item.count) : '';

  return [icon, swatch, glyph, count];
}

export interface SlotButtonOptions {
  readonly hotbar?: boolean;
  readonly selected?: boolean;
  readonly active?: boolean;
  readonly dimmed?: boolean;
  readonly binding?: HotbarSlotSummary;
  readonly onActivate?: (index: number, item: SlotItem | undefined) => void;
  readonly onDoubleUse?: (item: SlotItem) => void;
}

/** Builds one rem-scaled, skinnable `.wy-slot` button for Pack or Hotbar grids. */
export function createSlotButton(
  doc: Document,
  index: number,
  item: SlotItem | undefined,
  options: SlotButtonOptions = {},
): HTMLButtonElement {
  const cell = doc.createElement('button');
  cell.type = 'button';
  cell.className = 'wy-slot';
  if (options.selected) cell.classList.add('is-selected');
  if (options.active) cell.classList.add('is-active-item');
  if (options.dimmed) cell.classList.add('is-dimmed');
  cell.dataset.slot = String(index);
  cell.dataset.redrawKey = `slot-${index}`;
  if (options.hotbar) {
    cell.dataset.hotbar = '';
    const keyBadge = doc.createElement('span');
    keyBadge.className = 'wy-slot-key';
    keyBadge.textContent = String(index + 1);
    cell.append(keyBadge);
  }

  if (item === undefined) {
    const bound = options.binding;
    if (bound !== undefined && bound.kind !== 'empty' && bound.kind !== 'item') {
      if (bound.id) cell.dataset.icon = bound.id;
      const icon = doc.createElement('span');
      icon.className = 'wy-slot-icon';
      icon.setAttribute('aria-hidden', 'true');
      const swatch = doc.createElement('span');
      swatch.className = 'wy-slot-swatch';
      swatch.dataset.use = bound.use ?? bound.kind;
      const glyph = doc.createElement('span');
      glyph.className = 'wy-slot-glyph';
      const label = bound.label || bound.id || bound.kind;
      glyph.textContent = label.slice(0, 1);
      cell.append(icon, swatch, glyph);
      cell.dataset.tooltip = `${label}\nBound ${bound.kind} · click to change or clear binding`;
      cell.setAttribute('aria-label', `Hotbar slot ${index + 1}: ${label} (${bound.kind})`);
    } else {
      cell.setAttribute('aria-label', options.hotbar ? `Hotbar slot ${index + 1} (empty)` : `Pack slot ${index + 1} (empty)`);
    }
  } else {
    cell.dataset.itemId = item.id;
    cell.dataset.icon = item.id;
    cell.append(...renderSlotFace(doc, item));
    const useHint = item.use === 'food' ? 'Food · press or double-click to eat'
      : item.use === 'healing' ? 'Healing · press or double-click to apply'
      : item.use === 'light' ? 'Light source'
      : 'Material';
    cell.dataset.tooltip = `${item.name} ×${item.count}\n${useHint}`;
    cell.setAttribute('aria-label', `${item.name} ×${item.count}`);
    cell.addEventListener('contextmenu', (event) => {
      event.preventDefault();
      options.onActivate?.(index, item);
    });
    cell.addEventListener('dblclick', () => {
      if (item.use === 'food' || item.use === 'healing') options.onDoubleUse?.(item);
    });
  }

  cell.addEventListener('click', () => options.onActivate?.(index, item));
  return cell;
}

/** Builds a placeholder equipment socket ready for future worn gear. */
export function createEquipmentButton(doc: Document, name: string, onRefuse: (why: string) => void): HTMLButtonElement {
  const cell = doc.createElement('button');
  cell.type = 'button';
  cell.className = 'wy-slot is-placeholder';
  cell.dataset.equipment = name;
  cell.dataset.equipSlot = name.toLowerCase().replace(/\s+/g, '-');
  cell.dataset.tooltip = `${name}\nEquipment slots are not active yet.`;
  cell.setAttribute('aria-label', `${name} equipment slot`);
  const label = doc.createElement('span');
  label.className = 'wy-slot-placeholder-label';
  label.textContent = name;
  cell.append(label);
  cell.addEventListener('click', () => onRefuse(`${name}: equipment is not in the game yet`));
  return cell;
}
