import type { RustyApplicationUiInputPort } from '@rusty-engine/product-ui';

/**
 * Single owner of keyboard and controller focus navigation across all game-UI surfaces
 * (after rusty-dagger's `navigation.ts`).
 *
 * Every surface that holds focus registers with `navigation.register`. The topmost open surface
 * owns Tab wrapping, spatial directional movement (arrows, D-pad, left stick), Accept (Enter / A),
 * Back (Escape / B), shoulder panel stepping (LB / RB), trigger paging (LT / RT / PgUp / PgDn),
 * and device-aware footer key hints. Adds `.keyed-navigation` so Servo renders focus rings on
 * script-focused controls.
 */
export interface NavigationSurface {
  readonly name: string;
  readonly root: HTMLElement;
  /** Higher layers sit above lower ones when several surfaces are open. */
  readonly layer: number;
  isOpen(): boolean;
  /** Escape or controller Back. Omit for surfaces that require an explicit answer. */
  back?(source: 'escape' | 'controller'): void;
  /** Shoulder buttons: step to previous (-1) or next (+1) panel/tab. */
  panel?(direction: -1 | 1): void;
  /** Triggers or PageUp/PageDown: turn a page or adjust zoom. */
  page?(direction: -1 | 1): void;
  pageHint?(): string | null;
  initialFocus?(): HTMLElement | null;
  /** Set false to omit the automatic footer hints bar on compact/special surfaces (e.g. select-list). */
  readonly showHints?: boolean;
}

export interface Navigation {
  register(surface: NavigationSurface): () => void;
  topmost(): NavigationSurface | null;
  refresh(): void;
  move(direction: Direction): void;
  dispose(): void;
}

export type Direction = 'up' | 'down' | 'left' | 'right';

export const FOCUSABLE = 'button:not(:disabled),select:not(:disabled),input:not(:disabled),textarea:not(:disabled),a[href],summary,[tabindex="0"]';

export const CONTROLLER = Object.freeze({
  accept: 'button-0',
  back: 'button-1',
  menu: 'button-9',
  previousPanel: 'button-4',
  nextPanel: 'button-5',
  previousPage: 'button-6',
  nextPage: 'button-7',
  up: 'button-12',
  down: 'button-13',
  left: 'button-14',
  right: 'button-15',
  horizontalAxis: 'axis-0',
  verticalAxis: 'axis-1',
  axisThreshold: 0.55,
});

const ARROWS: Readonly<Record<string, Direction>> = {
  ArrowUp: 'up',
  ArrowDown: 'down',
  ArrowLeft: 'left',
  ArrowRight: 'right',
};

const TEXT_ENTRY = 'input:not([type="number"]):not([type="range"]):not([type="checkbox"]):not([type="radio"]),textarea,[contenteditable="true"]';

export const DIRECTION_EVENT = 'wy-direction';
export const BACK_EVENT = 'wy-back';

function claimed(doc: Document, name: string, detail?: Direction): boolean {
  const active = doc.activeElement;
  if (!(active instanceof Element)) return false;
  const EventCtor = active.ownerDocument.defaultView?.CustomEvent ?? CustomEvent;
  return !active.dispatchEvent(new EventCtor(name, { detail, bubbles: true, cancelable: true }));
}

export interface NavigationOptions {
  readonly onPlayEscape?: () => void;
  readonly onButton?: (button: string) => void;
  readonly onButtonRelease?: (button: string) => void;
  readonly captureButton?: (button: string) => boolean;
  /** Returns true while diagnostic developer tools hold focus outside the game shell. */
  readonly isBlocked?: () => boolean;
}

export function mountNavigation(
  shell: HTMLElement,
  input: RustyApplicationUiInputPort | undefined,
  options: NavigationOptions = {},
): Navigation {
  const doc = shell.ownerDocument;
  const surfaces: NavigationSurface[] = [];
  const lastFocus = new Map<NavigationSurface, HTMLElement>();
  const returnFocus = new Map<NavigationSurface, HTMLElement | null>();
  let current: NavigationSurface | null = null;
  let held = { horizontal: 0, vertical: 0 };
  let device: 'keyboard' | 'controller' = 'keyboard';

  const hints = doc.createElement('p');
  hints.className = 'wy-input-hints';
  hints.setAttribute('aria-hidden', 'true');

  const openSurfaces = (): NavigationSurface[] => surfaces.filter((s) => s.isOpen()).sort((a, b) => b.layer - a.layer);
  const topmost = (): NavigationSurface | null => openSurfaces()[0] ?? null;

  const drawHints = (): void => {
    const top = topmost();
    if (top === null || top.showHints === false) {
      hints.remove();
      return;
    }
    const page = top.pageHint?.() ?? null;
    const parts: [string, string][] = device === 'controller'
      ? [
          ['A', 'Select'],
          ...(top.back ? [['B', 'Back'] as [string, string]] : []),
          ...(top.panel ? [['LB / RB', 'Tabs'] as [string, string]] : []),
          ...(page ? [['LT / RT', page] as [string, string]] : []),
        ]
      : [
          ['Enter', 'Select'],
          ...(top.back ? [['Esc', 'Back'] as [string, string]] : []),
          ['Tab', 'Next'],
          ...(top.panel ? [['[ / ]', 'Tabs'] as [string, string]] : []),
          ...(page ? [['PgUp / PgDn', page] as [string, string]] : []),
        ];
    const summary = parts.map(([k, l]) => `${k} ${l}`).join(' · ');
    if (hints.textContent !== summary) {
      hints.replaceChildren(...parts.flatMap(([key, label], index) => {
        const glyph = doc.createElement('kbd');
        glyph.textContent = key;
        return [...(index > 0 ? [' · '] : []), glyph, ` ${label}`];
      }));
    }
    hints.dataset.device = device;
    if (hints.parentElement !== top.root) top.root.append(hints);
  };

  const useDevice = (next: 'keyboard' | 'controller'): void => {
    shell.classList.toggle('controller-navigation', next === 'controller');
    shell.classList.add('keyed-navigation');
    if (next !== device) {
      device = next;
      drawHints();
    }
  };

  const hasLayout = (): boolean => doc.documentElement.getBoundingClientRect().width > 0;
  const visible = (el: HTMLElement): boolean => el.getClientRects().length > 0 || !hasLayout();
  const folded = (el: HTMLElement): boolean => el.closest('details:not([open]) > :not(summary)') !== null;
  const focusables = (scope: HTMLElement): HTMLElement[] =>
    Array.from(scope.querySelectorAll<HTMLElement>(FOCUSABLE)).filter((el) => visible(el) && !el.closest('[hidden]') && !folded(el));

  const usable = (surface: NavigationSurface, el: HTMLElement | null | undefined): el is HTMLElement =>
    el != null && el.isConnected && surface.root.contains(el) && el.matches(FOCUSABLE) && !el.closest('[hidden]') && !folded(el) && visible(el);

  const focusInto = (surface: NavigationSurface): void => {
    const preferred = [lastFocus.get(surface), surface.initialFocus?.(), surface.root.querySelector<HTMLElement>('[autofocus]')];
    const target = preferred.find((candidate) => usable(surface, candidate)) ?? focusables(surface.root)[0] ?? null;
    target?.focus({ preventScroll: false });
  };

  const refresh = (): void => {
    const top = topmost();
    drawHints();
    if (top === current) {
      if (top !== null && !top.root.contains(doc.activeElement)) focusInto(top);
      return;
    }
    const previous = current;
    current = top;
    if (previous && !previous.isOpen()) {
      const prevReturn = returnFocus.get(previous);
      returnFocus.delete(previous);
      if (top === null && prevReturn?.isConnected) prevReturn.focus({ preventScroll: true });
    }
    if (top && !top.root.contains(doc.activeElement)) {
      if (!returnFocus.has(top)) returnFocus.set(top, doc.activeElement instanceof HTMLElement ? doc.activeElement : null);
      focusInto(top);
    }
  };

  const onFocusIn = (event: FocusEvent): void => {
    const target = event.target instanceof HTMLElement ? event.target : null;
    if (!target) return;
    for (const surface of surfaces) {
      if (surface.root.contains(target)) lastFocus.set(surface, target);
    }
    drawHints();
  };

  const move = (direction: Direction): void => {
    const scope = topmost()?.root;
    if (!scope) return;
    if (scope.contains(doc.activeElement) && claimed(doc, DIRECTION_EVENT, direction)) return;
    const items = focusables(scope);
    if (items.length === 0) return;
    const active = doc.activeElement instanceof HTMLElement && scope.contains(doc.activeElement) ? doc.activeElement : null;
    if (!active) {
      items[direction === 'up' || direction === 'left' ? items.length - 1 : 0]?.focus();
      return;
    }
    for (let pool = items; ;) {
      const candidate = nearest(active, pool, direction, hasLayout());
      if (!candidate) { active.focus(); return; }
      const tablist = candidate.matches('[role="tab"]') ? candidate.closest('[role="tablist"]') : null;
      const next = tablist && !tablist.contains(active)
        ? tablist.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]') ?? candidate
        : candidate;
      next.focus();
      if (doc.activeElement !== active) return;
      pool = pool.filter((item) => item !== candidate && item !== next);
    }
  };

  const adjust = (direction: -1 | 1): boolean => {
    const active = doc.activeElement;
    if (active instanceof HTMLSelectElement && !active.disabled && active.dataset.noStep === undefined && active.options.length > 0) {
      const next = Math.min(active.options.length - 1, Math.max(0, active.selectedIndex + direction));
      if (next !== active.selectedIndex) {
        active.selectedIndex = next;
        active.dispatchEvent(new Event('input', { bubbles: true }));
        active.dispatchEvent(new Event('change', { bubbles: true }));
      }
      return true;
    }
    if (active instanceof HTMLInputElement && !active.disabled && (active.type === 'number' || active.type === 'range')) {
      const before = active.value;
      try { if (direction > 0) active.stepUp(); else active.stepDown(); } catch { return true; }
      if (active.value !== before) {
        active.dispatchEvent(new Event('input', { bubbles: true }));
        active.dispatchEvent(new Event('change', { bubbles: true }));
      }
      return true;
    }
    return false;
  };

  const back = (source: 'escape' | 'controller'): void => {
    const top = topmost();
    if (top?.root.contains(doc.activeElement) && claimed(doc, BACK_EVENT)) return;
    if (top) top.back?.(source);
    else options.onPlayEscape?.();
  };

  const onKeyDown = (event: KeyboardEvent): void => {
    if (event.defaultPrevented || options.isBlocked?.()) return;
    useDevice('keyboard');
    const top = topmost();
    if (event.code === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      if (!event.repeat) back('escape');
      return;
    }
    if (!top) return;
    const target = event.target instanceof Element ? event.target : null;
    if (event.code === 'Tab') {
      const items = focusables(top.root);
      if (items.length === 0) return;
      const index = items.indexOf(doc.activeElement as HTMLElement);
      if (index < 0 || (!event.shiftKey && index === items.length - 1) || (event.shiftKey && index === 0)) {
        event.preventDefault();
        event.stopPropagation();
        items[event.shiftKey ? items.length - 1 : 0]?.focus();
      }
      return;
    }
    if (event.ctrlKey || event.altKey || event.metaKey || target?.closest(`${TEXT_ENTRY},select:not([data-no-step])`)) return;
    if ((event.code === 'BracketLeft' || event.code === 'BracketRight') && top.panel) {
      event.preventDefault();
      top.panel(event.code === 'BracketLeft' ? -1 : 1);
      return;
    }
    if (event.code === 'PageUp' || event.code === 'PageDown') {
      if (top.page && top.pageHint?.()) {
        event.preventDefault();
        top.page(event.code === 'PageUp' ? -1 : 1);
        return;
      }
      if (target?.matches('select[data-no-step]')) {
        event.preventDefault();
        return;
      }
    }
    const direction = ARROWS[event.code];
    if (direction === undefined || !top.root.contains(target)) return;
    if ((direction === 'left' || direction === 'right') && target?.matches('input[type="number"],input[type="range"]')) return;
    event.preventDefault();
    move(direction);
  };

  const press = (button: string): void => {
    if (options.isBlocked?.() || options.captureButton?.(button)) return;
    const top = topmost();
    if (button === CONTROLLER.accept && top) {
      const active = doc.activeElement instanceof HTMLElement && top.root.contains(doc.activeElement) ? doc.activeElement : null;
      if (!active || !active.matches(FOCUSABLE)) { move('down'); return; }
      active.click();
    } else if (button === CONTROLLER.back && top) {
      back('controller');
    } else if ((button === CONTROLLER.previousPanel || button === CONTROLLER.nextPanel) && top?.panel) {
      top.panel(button === CONTROLLER.previousPanel ? -1 : 1);
    } else if ((button === CONTROLLER.previousPage || button === CONTROLLER.nextPage) && top?.page && top.pageHint?.()) {
      top.page(button === CONTROLLER.previousPage ? -1 : 1);
    } else if (top && (button === CONTROLLER.up || button === CONTROLLER.down)) {
      move(button === CONTROLLER.up ? 'up' : 'down');
    } else if (top && (button === CONTROLLER.left || button === CONTROLLER.right)) {
      if (!adjust(button === CONTROLLER.left ? -1 : 1)) move(button === CONTROLLER.left ? 'left' : 'right');
    } else {
      options.onButton?.(button);
    }
  };

  const unsubscribe = input?.subscribe(({ fact }) => {
    if (options.isBlocked?.()) return;
    useDevice('controller');
    if (fact.kind === 'controller-axis' && (fact.axis === CONTROLLER.verticalAxis || fact.axis === CONTROLLER.horizontalAxis)) {
      const vertical = fact.axis === CONTROLLER.verticalAxis;
      const sign = Math.abs(fact.value) < CONTROLLER.axisThreshold ? 0 : Math.sign(fact.value);
      const previous = vertical ? held.vertical : held.horizontal;
      held = vertical ? { ...held, vertical: sign } : { ...held, horizontal: sign };
      if (sign === 0 || sign === previous || !topmost()) return;
      if (vertical) move(sign < 0 ? 'up' : 'down');
      else if (!adjust(sign < 0 ? -1 : 1)) move(sign < 0 ? 'left' : 'right');
      return;
    }
    if (fact.kind === 'controller-button') {
      if (fact.edge === 'pressed') press(fact.button);
      else if (fact.edge === 'released') options.onButtonRelease?.(fact.button);
    }
  }) ?? null;

  const onBlur = (): void => { held = { horizontal: 0, vertical: 0 }; };
  const onPointerMove = (event: PointerEvent): void => {
    if (event.movementX !== 0 || event.movementY !== 0) {
      shell.classList.remove('keyed-navigation');
      if (device === 'controller') {
        device = 'keyboard';
        shell.classList.remove('controller-navigation');
        drawHints();
      }
    }
  };

  doc.addEventListener('keydown', onKeyDown, true);
  doc.addEventListener('focusin', onFocusIn);
  doc.defaultView?.addEventListener('blur', onBlur);
  doc.addEventListener('pointermove', onPointerMove, true);

  return {
    register(surface) {
      surface.root.dataset.navSurface = surface.name;
      surfaces.push(surface);
      return () => {
        const index = surfaces.indexOf(surface);
        if (index >= 0) surfaces.splice(index, 1);
        lastFocus.delete(surface);
        returnFocus.delete(surface);
        if (current === surface) current = null;
      };
    },
    topmost,
    refresh,
    move,
    dispose() {
      unsubscribe?.();
      doc.removeEventListener('keydown', onKeyDown, true);
      doc.removeEventListener('focusin', onFocusIn);
      doc.defaultView?.removeEventListener('blur', onBlur);
      doc.removeEventListener('pointermove', onPointerMove, true);
      hints.remove();
      surfaces.length = 0;
    },
  };
}

function nearest(from: HTMLElement, items: readonly HTMLElement[], direction: Direction, layoutAvailable: boolean): HTMLElement | null {
  const index = items.indexOf(from);
  if (!layoutAvailable) {
    const step = direction === 'up' || direction === 'left' ? -1 : 1;
    return items[(index + step + items.length) % items.length] ?? null;
  }
  const origin = from.getBoundingClientRect();
  const ox = origin.left + origin.width / 2;
  const oy = origin.top + origin.height / 2;
  let best: HTMLElement | null = null;
  let bestClear: HTMLElement | null = null;
  let bestScore = Infinity;
  let bestClearScore = Infinity;
  for (const item of items) {
    if (item === from) continue;
    const rect = item.getBoundingClientRect();
    const x = rect.left + rect.width / 2;
    const y = rect.top + rect.height / 2;
    const along = direction === 'up' ? oy - y : direction === 'down' ? y - oy : direction === 'left' ? ox - x : x - ox;
    if (along <= 1) continue;
    const across = direction === 'up' || direction === 'down'
      ? Math.max(0, rect.left - origin.right, origin.left - rect.right)
      : Math.max(0, rect.top - origin.bottom, origin.top - rect.bottom);
    const score = along + across * 3;
    if (score < bestScore) { bestScore = score; best = item; }
    const clear = direction === 'up' ? rect.bottom <= origin.top + 1
      : direction === 'down' ? rect.top >= origin.bottom - 1
      : direction === 'left' ? rect.right <= origin.left + 1
      : rect.left >= origin.right - 1;
    if (clear && score < bestClearScore) { bestClearScore = score; bestClear = item; }
  }
  if (bestClear) return bestClear;
  if (best) return best;
  if (direction === 'up' || direction === 'down') {
    return items[(index + (direction === 'up' ? -1 : 1) + items.length) % items.length] ?? null;
  }
  return null;
}
