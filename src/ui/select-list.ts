/**
 * Skinned `<select>` dropdown listbox (after rusty-dagger's `select-list.ts`).
 *
 * Intercepts every `<select>` inside the game shell (such as Pack hotbar binding and debug starts)
 * so the desktop window's Servo never opens an unstyled native popup. Choosing an option updates
 * the `<select>` and dispatches `input` and `change` as a browser would.
 */
export interface SelectList {
  readonly dialog: HTMLDialogElement;
  isOpen(): boolean;
  open(select: HTMLSelectElement): void;
  close(): void;
  dispose(): void;
}

const OPENING_KEYS = new Set(['Enter', 'NumpadEnter', 'Space', 'F4']);

export function mountSelectList(shell: HTMLElement, sync: () => void): SelectList {
  const doc = shell.ownerDocument;
  const dialog = doc.createElement('dialog');
  dialog.className = 'wy-select-list';
  dialog.setAttribute('data-rusty-ui-interactive', '');
  const list = doc.createElement('div');
  list.setAttribute('role', 'listbox');
  dialog.append(list);
  shell.append(dialog);

  const choosable = (target: EventTarget | null): HTMLSelectElement | null => {
    const select = target instanceof Element ? target.closest('select') : null;
    return select instanceof HTMLSelectElement && shell.contains(select) && !select.disabled && !select.multiple && select.size <= 1
      ? select
      : null;
  };

  let owner: HTMLSelectElement | null = null;
  let ownerDialog: HTMLDialogElement | null = null;

  const close = (): void => {
    const select = owner;
    owner = null;
    ownerDialog?.removeEventListener('close', close);
    ownerDialog = null;
    if (dialog.open) dialog.close();
    list.replaceChildren();
    if (select?.isConnected) select.focus({ preventScroll: true });
    sync();
  };

  const choose = (index: number): void => {
    const select = owner;
    if (!select?.isConnected || select.disabled) { close(); return; }
    const option = select.options[index];
    if (!option || option.disabled) return;
    const changed = select.selectedIndex !== index;
    close();
    if (!changed) return;
    select.selectedIndex = index;
    const view = select.ownerDocument.defaultView;
    select.dispatchEvent(new (view?.Event ?? Event)('input', { bubbles: true }));
    select.dispatchEvent(new (view?.Event ?? Event)('change', { bubbles: true }));
  };

  const place = (select: HTMLSelectElement): void => {
    const view = doc.defaultView;
    const width = view?.innerWidth ?? 0;
    const height = view?.innerHeight ?? 0;
    const anchor = select.getBoundingClientRect();
    dialog.style.minWidth = `${anchor.width}px`;
    const below = height - anchor.bottom;
    const above = anchor.top;
    const room = Math.max(below, above) - 8;
    dialog.style.maxHeight = room > 0 ? `${room}px` : '';
    const box = dialog.getBoundingClientRect();
    const top = box.height <= below - 8 || below >= above ? anchor.bottom : anchor.top - box.height;
    dialog.style.top = `${Math.max(0, top)}px`;
    dialog.style.left = `${Math.max(0, Math.min(anchor.left, width - box.width))}px`;
  };

  const open = (select: HTMLSelectElement): void => {
    if (owner === select && dialog.open) return;
    if (owner) close();
    owner = select;
    const rows: HTMLElement[] = [];
    let current: HTMLElement | null = null;
    list.setAttribute('aria-label', select.getAttribute('aria-label') ?? select.labels?.[0]?.textContent?.trim() ?? '');
    for (const child of Array.from(select.children)) {
      const group = child.tagName === 'OPTGROUP' ? child as HTMLOptGroupElement : null;
      if (group) {
        const heading = doc.createElement('div');
        heading.className = 'wy-select-group';
        heading.setAttribute('role', 'presentation');
        heading.textContent = group.label;
        rows.push(heading);
      }
      for (const el of group ? Array.from(group.children) : [child]) {
        if (el.tagName !== 'OPTION') continue;
        const option = el as HTMLOptionElement;
        if (option.hidden) continue;
        const row = doc.createElement('div');
        row.className = 'wy-select-option';
        row.setAttribute('role', 'option');
        row.textContent = option.label || option.textContent;
        const index = option.index;
        const disabled = option.disabled || group?.disabled === true;
        row.setAttribute('aria-selected', String(index === select.selectedIndex));
        if (disabled) row.setAttribute('aria-disabled', 'true');
        else {
          row.tabIndex = 0;
          row.addEventListener('click', () => choose(index));
        }
        if (index === select.selectedIndex) current = row;
        rows.push(row);
      }
    }
    list.replaceChildren(...rows);
    ownerDialog = select.closest('dialog');
    ownerDialog?.addEventListener('close', close);
    if (!dialog.open) dialog.showModal();
    place(select);
    const first = current && current.tabIndex === 0 ? current : list.querySelector<HTMLElement>('[role="option"][tabindex="0"]');
    first?.focus();
    sync();
  };

  let pressTaken = false;
  const onPress = (event: MouseEvent): void => {
    const repeat = pressTaken && event.type === 'mousedown';
    pressTaken = event.type === 'pointerdown';
    const inside = event.target instanceof Element && event.target !== dialog && dialog.contains(event.target);
    if (inside) return;
    const select = dialog.open ? null : choosable(event.target);
    if (!dialog.open && !select) return;
    event.preventDefault();
    event.stopPropagation();
    if (repeat) return;
    if (dialog.open) close();
    else if (select && event.button === 0) {
      select.focus({ preventScroll: true });
      open(select);
    }
  };
  const onRelease = (): void => { pressTaken = false; };
  const onClick = (event: MouseEvent): void => {
    const select = choosable(event.target);
    if (!select) return;
    event.preventDefault();
    if (event.detail === 0 && !dialog.open) open(select);
  };
  const onKeyDown = (event: KeyboardEvent): void => {
    if (dialog.open) {
      const row = event.target instanceof HTMLElement ? event.target.closest<HTMLElement>('.wy-select-option') : null;
      if (row && (event.code === 'Enter' || event.code === 'NumpadEnter' || event.code === 'Space')) {
        event.preventDefault();
        event.stopPropagation();
        row.click();
      } else if (event.code === 'Home' || event.code === 'End') {
        event.preventDefault();
        const rows = list.querySelectorAll<HTMLElement>('[role="option"][tabindex="0"]');
        rows[event.code === 'Home' ? 0 : rows.length - 1]?.focus();
      }
      return;
    }
    const select = choosable(event.target);
    if (!select || event.ctrlKey || event.metaKey) return;
    if (OPENING_KEYS.has(event.code) || (event.altKey && (event.code === 'ArrowDown' || event.code === 'ArrowUp'))) {
      event.preventDefault();
      event.stopPropagation();
      open(select);
      return;
    }
    // Action pickers (data-no-step, e.g. hotbar rebind) must never silently change on closed Home/End/typeahead keys (#11785 R11785-24).
    if (select.dataset.noStep !== undefined && !event.altKey && (
      event.code === 'Home' || event.code === 'End'
      || (event.key.length === 1 && event.code !== 'BracketLeft' && event.code !== 'BracketRight')
    )) {
      event.preventDefault();
    }
  };

  dialog.addEventListener('cancel', (event) => { event.preventDefault(); close(); });
  doc.addEventListener('pointerdown', onPress, true);
  doc.addEventListener('mousedown', onPress, true);
  doc.addEventListener('pointerup', onRelease, true);
  doc.addEventListener('click', onClick, true);
  doc.addEventListener('keydown', onKeyDown, true);

  return {
    dialog,
    isOpen: () => dialog.open,
    open,
    close: () => { if (dialog.open) close(); },
    dispose() {
      doc.removeEventListener('pointerdown', onPress, true);
      doc.removeEventListener('mousedown', onPress, true);
      doc.removeEventListener('pointerup', onRelease, true);
      doc.removeEventListener('click', onClick, true);
      doc.removeEventListener('keydown', onKeyDown, true);
      ownerDialog?.removeEventListener('close', close);
      if (dialog.open) dialog.close();
      dialog.remove();
    },
  };
}
