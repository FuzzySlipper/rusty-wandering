import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { createLiveBindings, type LiveBindings } from './bindings.js';
import { projectionValues } from './hud.js';
import { open as openLayer } from './layers.js';
import { CONTROLLER } from './navigation.js';
import { readProjectedWorldsUse } from './projection.js';
import {
  mountUse,
  USE_CONTRACT,
  USE_INTENT,
  type UseFacts,
  type UseRequest,
} from './worlds/worlds-use.js';

/** Matches `worlds-use.ts` / `UseKey.HoldFor` hold duration for minded actions (ms). */
const MINDED_HOLD_MS = 350;

export interface UseMenuSurface {
  readonly element: HTMLElement;
  isOpen(): boolean;
  /** Steps back / closes the open use list via `worlds.use` `act: "back"`. */
  back(): boolean;
  /** Handles controller buttons (D-pad, LB/RB, A, X) while the use list is open. */
  handleButton(button: string): boolean;
  /** Handles controller button release for minded hold-to-confirm on A/X. */
  handleButtonRelease(button: string): void;
  dispose(): void;
}

export interface UseMenuOptions {
  readonly bindings?: LiveBindings;
  /** True while a higher modal (options, loading, confirm, select-list, developer) owns input. */
  readonly busy?: () => boolean;
  readonly onStateChange?: () => void;
}

/**
 * Interactive multi-offer hold-Use menu backed by Rusty Worlds' `UsePage` + `worlds-use.ts`
 * (`worlds.use` / `payload:worlds.use.v1`, #13195).
 *
 * Mounts inside `.wy-hud` so Frontier Ledger CSS tokens in `layout.css` skin `.worlds-use` natively.
 * Supports mouse click/hold-click (owned by `worlds-use.ts`), numbered `1`–`9` selection, arrows/wheel,
 * rebound Use key, controller D-pad/LB/RB + A/X with 350 ms minded hold-to-confirm and rule-9 snapshot
 * validation, and Escape/B back via `mountEscape`.
 */
export function mountUseMenu(
  host: HTMLElement,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  options: UseMenuOptions = {},
): UseMenuSurface {
  const doc = host.ownerDocument;
  const view = doc.defaultView;
  const bindings = options.bindings ?? createLiveBindings(undefined);

  const ask = (data: UseRequest): void => {
    intents?.claim(USE_INTENT, { kind: 'product-payload', contract: USE_CONTRACT, data });
  };

  let latest: UseFacts | null = null;
  let activeHold: {
    readonly trigger: string;
    readonly index: number;
    readonly meant: string;
    readonly followsSelection: boolean;
    spoiled: boolean;
    fired: boolean;
  } | null = null;
  let holdTimer = 0;

  const mounted = mountUse(host, {
    ask,
    busy: options.busy,
    opened: (open) => {
      openLayer('use', open);
      options.onStateChange?.();
    },
  });

  const requestOf = (index: number): UseRequest | null => {
    const line = latest?.lines[index];
    if (!latest || !line) return null;
    return { act: 'choose', thing: latest.thing, line: index, verb: line.verb, words: line.words };
  };

  const snapshotOf = (index: number): string | null => {
    const req = requestOf(index);
    const line = latest?.lines[index];
    if (req === null || line === undefined) return null;
    return JSON.stringify({ req, minded: line.minded, whyNot: line.whyNot });
  };

  const setRowHolding = (index: number, holding: boolean): void => {
    const rows = mounted.element.querySelectorAll('.line');
    rows[index]?.classList.toggle('holding', holding);
  };

  const clearHold = (): void => {
    if (activeHold !== null) setRowHolding(activeHold.index, false);
    activeHold = null;
    view?.clearTimeout(holdTimer);
    holdTimer = 0;
  };

  const holdStillMatches = (hold: NonNullable<typeof activeHold>): boolean =>
    latest !== null
    && (!hold.followsSelection || latest.chosen === hold.index)
    && snapshotOf(hold.index) === hold.meant;

  const spoilActiveHold = (): void => {
    if (activeHold === null) return;
    activeHold.spoiled = true;
    setRowHolding(activeHold.index, false);
    view?.clearTimeout(holdTimer);
    holdTimer = 0;
  };

  const stepChosen = (delta: number): void => {
    if (latest === null || latest.lines.length === 0) return;
    const count = latest.lines.length;
    const next = ((latest.chosen + delta) % count + count) % count;
    if (next !== latest.chosen && activeHold?.followsSelection) spoilActiveHold();
    ask({ act: 'point', thing: latest.thing, line: next });
  };

  const beginChoose = (trigger: string, index: number, followsSelection: boolean): void => {
    if (latest === null) return;
    const line = latest.lines[index];
    const req = requestOf(index);
    const meant = snapshotOf(index);
    if (line === undefined || req === null || meant === null) return;
    if (!line.minded || line.whyNot !== '') {
      ask({ ...req, held: false });
      return;
    }
    clearHold();
    activeHold = { trigger, index, meant, followsSelection, spoiled: false, fired: false };
    setRowHolding(index, true);
    holdTimer = view?.setTimeout(() => {
      if (activeHold === null || activeHold.spoiled || activeHold.fired) return;
      if (!holdStillMatches(activeHold)) {
        spoilActiveHold();
        return;
      }
      const nowReq = requestOf(activeHold.index);
      activeHold.fired = true;
      setRowHolding(activeHold.index, false);
      if (nowReq !== null) ask({ ...nowReq, held: true });
    }, MINDED_HOLD_MS) ?? 0;
  };

  const finishChoose = (trigger: string): void => {
    if (activeHold === null || activeHold.trigger !== trigger) return;
    const was = activeHold;
    clearHold();
    if (was.fired || was.spoiled || !holdStillMatches(was)) return;
    const req = requestOf(was.index);
    if (req !== null) ask({ ...req, held: false });
  };

  const numberIndexForKey = (event: KeyboardEvent): number => {
    if (event.code.startsWith('Digit') && event.code.length === 6) {
      const digit = Number(event.code.slice(5));
      if (digit >= 1 && digit <= 9) return digit - 1;
    }
    if (event.key.length === 1 && event.key >= '1' && event.key <= '9') {
      return Number(event.key) - 1;
    }
    return -1;
  };

  const onKeyDown = (event: KeyboardEvent): void => {
    if (latest === null || event.defaultPrevented || options.busy?.() === true) return;
    if (event.ctrlKey || event.altKey || event.metaKey) return;
    const tag = (event.target as { readonly tagName?: string } | null)?.tagName?.toUpperCase();
    if (tag === 'INPUT' || tag === 'TEXTAREA') return;

    if (event.code === 'ArrowUp' || event.key === 'ArrowUp') {
      event.preventDefault();
      event.stopPropagation();
      stepChosen(-1);
      return;
    }
    if (event.code === 'ArrowDown' || event.key === 'ArrowDown') {
      event.preventDefault();
      event.stopPropagation();
      stepChosen(1);
      return;
    }

    const numIdx = numberIndexForKey(event);
    if (numIdx >= 0 && numIdx < latest.lines.length) {
      event.preventDefault();
      event.stopPropagation();
      if (event.repeat) return;
      beginChoose(`key:${event.code || event.key}`, numIdx, false);
      return;
    }

    if (bindings.matchesKey('use', event.code)) {
      event.preventDefault();
      event.stopPropagation();
      if (event.repeat) return;
      beginChoose(`key:${event.code}`, latest.chosen, true);
    }
  };

  const onKeyUp = (event: KeyboardEvent): void => {
    if (activeHold === null) return;
    const keyTag = `key:${event.code || event.key}`;
    if (activeHold.trigger === keyTag || activeHold.trigger === `key:${event.code}`) {
      finishChoose(activeHold.trigger);
    }
  };

  const onWheel = (event: WheelEvent): void => {
    if (latest === null || options.busy?.() === true || event.deltaY === 0) return;
    event.preventDefault();
    stepChosen(event.deltaY > 0 ? 1 : -1);
  };

  const onBlur = (): void => clearHold();

  doc.addEventListener('keydown', onKeyDown, true);
  doc.addEventListener('keyup', onKeyUp, true);
  mounted.element.addEventListener('wheel', onWheel, { passive: false });
  view?.addEventListener('blur', onBlur);

  const render = (facts: UseFacts | null): void => {
    latest = facts;
    if (facts === null) {
      clearHold();
    } else if (activeHold !== null && !holdStillMatches(activeHold)) {
      spoilActiveHold();
    }
    mounted.show(facts);
  };

  const syncFromProjection = (envelope: Parameters<typeof projectionValues>[0]): void => {
    const values = projectionValues(envelope);
    render(values === null ? null : readProjectedWorldsUse(values));
  };

  syncFromProjection(projection?.current() ?? null);
  const unsubscribe = projection?.subscribe(syncFromProjection);

  return {
    element: mounted.element,
    isOpen: () => latest !== null,
    back: () => {
      if (latest === null || options.busy?.() === true) return false;
      clearHold();
      return mounted.back();
    },
    handleButton(button) {
      if (latest === null || options.busy?.() === true) return false;
      if (button === CONTROLLER.up || button === CONTROLLER.previousPanel) {
        stepChosen(-1);
        return true;
      }
      if (button === CONTROLLER.down || button === CONTROLLER.nextPanel) {
        stepChosen(1);
        return true;
      }
      if (button === CONTROLLER.accept || button === 'button-2') {
        beginChoose(`pad:${button}`, latest.chosen, true);
        return true;
      }
      return false;
    },
    handleButtonRelease(button) {
      finishChoose(`pad:${button}`);
    },
    dispose() {
      unsubscribe?.();
      clearHold();
      doc.removeEventListener('keydown', onKeyDown, true);
      doc.removeEventListener('keyup', onKeyUp, true);
      mounted.element.removeEventListener('wheel', onWheel);
      view?.removeEventListener('blur', onBlur);
      openLayer('use', false);
      mounted.dispose();
    },
  };
}
