import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { createLiveBindings, type LiveBindings } from './bindings.js';
import { projectionValues } from './hud.js';
import { open as openLayer } from './layers.js';
import { CONTROLLER } from './navigation.js';
import { readProjectedWorldsCommands } from './projection.js';
import {
  COMMANDS_CONTRACT,
  COMMANDS_INTENT,
  mountCommands,
  type CommandsFacts,
  type CommandsRequest,
} from './worlds/worlds-commands.js';

/** Matches `worlds-commands.ts` / `CommandRing.HoldFor` hold duration for minded actions (ms). */
const MINDED_HOLD_MS = 350;

export interface UseMenuSurface {
  readonly element: HTMLElement;
  isOpen(): boolean;
  /** Steps back / closes the open use radial (or inline number picker) via `worlds.commands` `act: "back"`. */
  back(): boolean;
  /** Handles controller buttons (D-pad, LB/RB, A, X) while the use radial or number picker is open. */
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
  /** Optional callback when the inline `Number…` picker takes or releases keyboard focus. */
  readonly onTypingChange?: (typing: boolean) => void;
}

/**
 * Interactive multi-offer hold-Use radial backed by Rusty Worlds' unified `CommandsPage` + `CommandRing`
 * + `worlds-commands.ts` (`worlds.commands` / `payload:worlds.commands.v1`, #13195, #13243).
 *
 * Mounts inside `.wy-hud` so Frontier Ledger CSS tokens in `layout.css` skin `.worlds-commands` natively.
 * Supports pointer direction/click/hold-click/right-click-back, `Enter` confirm, and the inline `Number…`
 * picker (owned by `worlds-commands.ts`), plus numbered `1`–`8` direct slice selection, arrows/wheel,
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

  const ask = (data: CommandsRequest): void => {
    intents?.claim(COMMANDS_INTENT, { kind: 'product-payload', contract: COMMANDS_CONTRACT, data });
  };

  let latest: CommandsFacts | null = null;
  let activeHold: {
    readonly trigger: string;
    readonly index: number;
    readonly meant: string;
    readonly followsSelection: boolean;
    spoiled: boolean;
    fired: boolean;
  } | null = null;
  let holdTimer = 0;

  let numberPadHold: {
    readonly trigger: string;
    readonly meant: string;
    spoiled: boolean;
    fired: boolean;
  } | null = null;
  let numberHoldTimer = 0;

  const mounted = mountCommands(host, {
    ask,
    busy: options.busy,
    opened: (open) => {
      openLayer('use', open);
      options.onStateChange?.();
    },
    types: (typing) => {
      options.onTypingChange?.(typing);
    },
  });

  const requestOf = (index: number): CommandsRequest | null => {
    const line = latest?.lines[index];
    if (!latest || !line) return null;
    return { act: 'choose', line: index, words: line.words };
  };

  const snapshotOf = (index: number): string | null => {
    const line = latest?.lines[index];
    if (!latest || !line) return null;
    return JSON.stringify({
      title: latest.title,
      line: index,
      words: line.words,
      minded: line.minded === true,
      whyNot: line.whyNot,
      opens: line.opens,
    });
  };

  const numberSnapshot = (): string | null => {
    const num = latest?.number;
    if (!num) return null;
    return JSON.stringify({
      title: num.title,
      value: num.value,
      typed: num.typed,
      minded: num.minded,
    });
  };

  const setSliceHolding = (index: number, holding: boolean): void => {
    const rows = mounted.element.querySelectorAll('.line');
    rows[index]?.classList.toggle('holding', holding);
  };

  const setOkHolding = (holding: boolean): void => {
    mounted.element.querySelector('.ok')?.classList.toggle('holding', holding);
  };

  const clearHold = (): void => {
    if (activeHold !== null) setSliceHolding(activeHold.index, false);
    activeHold = null;
    view?.clearTimeout(holdTimer);
    holdTimer = 0;
  };

  const clearNumberHold = (): void => {
    if (numberPadHold !== null) setOkHolding(false);
    numberPadHold = null;
    view?.clearTimeout(numberHoldTimer);
    numberHoldTimer = 0;
  };

  const holdStillMatches = (hold: NonNullable<typeof activeHold>): boolean =>
    latest !== null
    && latest.number == null
    && (!hold.followsSelection || latest.pointed === hold.index)
    && snapshotOf(hold.index) === hold.meant;

  const spoilActiveHold = (): void => {
    if (activeHold === null) return;
    activeHold.spoiled = true;
    setSliceHolding(activeHold.index, false);
    view?.clearTimeout(holdTimer);
    holdTimer = 0;
  };

  const spoilNumberHold = (): void => {
    if (numberPadHold === null) return;
    numberPadHold.spoiled = true;
    setOkHolding(false);
    view?.clearTimeout(numberHoldTimer);
    numberHoldTimer = 0;
  };

  const stepPointed = (delta: number): void => {
    if (latest === null || latest.number != null || latest.lines.length === 0 || delta === 0) return;
    const count = latest.lines.length;
    const way = delta > 0 ? 1 : -1;
    let at = latest.pointed >= 0 && latest.pointed < count ? latest.pointed : (way > 0 ? -1 : 0);
    for (let i = 0; i < count; i++) {
      at = ((at + way) % count + count) % count;
      const line = latest.lines[at];
      if (!line) continue;
      if (at !== latest.pointed && activeHold?.followsSelection) spoilActiveHold();
      ask({ act: 'point', line: at, words: line.words });
      return;
    }
  };

  const beginChoose = (trigger: string, index: number, followsSelection: boolean): void => {
    if (latest === null || latest.number != null || index < 0 || index >= latest.lines.length) return;
    const line = latest.lines[index];
    const req = requestOf(index);
    const meant = snapshotOf(index);
    if (!line || req === null || meant === null) return;
    if (!line.minded || line.whyNot !== '' || line.opens) {
      ask({ ...req, held: false });
      return;
    }
    clearHold();
    activeHold = { trigger, index, meant, followsSelection, spoiled: false, fired: false };
    setSliceHolding(index, true);
    holdTimer = view?.setTimeout(() => {
      if (activeHold === null || activeHold.spoiled || activeHold.fired) return;
      if (!holdStillMatches(activeHold)) {
        spoilActiveHold();
        return;
      }
      const nowReq = requestOf(activeHold.index);
      activeHold.fired = true;
      setSliceHolding(activeHold.index, false);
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

  const beginNumberConfirm = (trigger: string): void => {
    const num = latest?.number;
    const meant = numberSnapshot();
    if (!num || meant === null) return;
    if (!num.minded) {
      ask({ act: 'number-confirm', value: num.value, typed: num.typed, held: false });
      return;
    }
    clearNumberHold();
    numberPadHold = { trigger, meant, spoiled: false, fired: false };
    setOkHolding(true);
    numberHoldTimer = view?.setTimeout(() => {
      if (numberPadHold === null || numberPadHold.spoiled || numberPadHold.fired) return;
      const nowNum = latest?.number;
      if (!nowNum || numberSnapshot() !== numberPadHold.meant) {
        spoilNumberHold();
        return;
      }
      numberPadHold.fired = true;
      setOkHolding(false);
      ask({ act: 'number-confirm', value: nowNum.value, typed: nowNum.typed, held: true });
    }, MINDED_HOLD_MS) ?? 0;
  };

  const finishNumberConfirm = (trigger: string): void => {
    if (numberPadHold === null || numberPadHold.trigger !== trigger) return;
    const was = numberPadHold;
    clearNumberHold();
    const nowNum = latest?.number;
    if (was.fired || was.spoiled || !nowNum || numberSnapshot() !== was.meant) return;
    ask({ act: 'number-confirm', value: nowNum.value, typed: nowNum.typed, held: false });
  };

  const numberIndexForKey = (event: KeyboardEvent): number => {
    if (event.code.startsWith('Digit') && event.code.length === 6) {
      const digit = Number(event.code.slice(5));
      if (digit >= 1 && digit <= 8) return digit - 1;
    }
    if (event.key.length === 1 && event.key >= '1' && event.key <= '8') {
      return Number(event.key) - 1;
    }
    return -1;
  };

  const onKeyDown = (event: KeyboardEvent): void => {
    if (latest === null || latest.number != null || event.defaultPrevented || options.busy?.() === true) return;
    if (event.ctrlKey || event.altKey || event.metaKey) return;
    const tag = (event.target as { readonly tagName?: string } | null)?.tagName?.toUpperCase();
    if (tag === 'INPUT' || tag === 'TEXTAREA') return;

    if (event.code === 'ArrowUp' || event.key === 'ArrowUp' || event.code === 'ArrowLeft' || event.key === 'ArrowLeft') {
      event.preventDefault();
      event.stopPropagation();
      stepPointed(-1);
      return;
    }
    if (event.code === 'ArrowDown' || event.key === 'ArrowDown' || event.code === 'ArrowRight' || event.key === 'ArrowRight') {
      event.preventDefault();
      event.stopPropagation();
      stepPointed(1);
      return;
    }

    const numIdx = numberIndexForKey(event);
    if (numIdx >= 0 && numIdx < latest.lines.length && latest.lines[numIdx] !== null) {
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
      beginChoose(`key:${event.code}`, latest.pointed, true);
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
    if (latest === null || latest.number != null || options.busy?.() === true || event.deltaY === 0) return;
    event.preventDefault();
    stepPointed(event.deltaY > 0 ? 1 : -1);
  };

  const onBlur = (): void => {
    clearHold();
    clearNumberHold();
  };

  doc.addEventListener('keydown', onKeyDown, true);
  doc.addEventListener('keyup', onKeyUp, true);
  mounted.element.addEventListener('wheel', onWheel, { passive: false });
  view?.addEventListener('blur', onBlur);

  const render = (facts: CommandsFacts | null): void => {
    latest = facts;
    if (facts === null) {
      clearHold();
      clearNumberHold();
    } else {
      if (activeHold !== null && !holdStillMatches(activeHold)) spoilActiveHold();
      if (numberPadHold !== null && (facts.number == null || numberSnapshot() !== numberPadHold.meant)) spoilNumberHold();
    }
    mounted.show(facts);
  };

  const syncFromProjection = (envelope: Parameters<typeof projectionValues>[0]): void => {
    const values = projectionValues(envelope);
    render(values === null ? null : readProjectedWorldsCommands(values));
  };

  syncFromProjection(projection?.current() ?? null);
  const unsubscribe = projection?.subscribe(syncFromProjection);

  return {
    element: mounted.element,
    isOpen: () => latest !== null,
    back: () => {
      if (latest === null || options.busy?.() === true) return false;
      clearHold();
      clearNumberHold();
      return mounted.back();
    },
    handleButton(button) {
      if (latest === null || options.busy?.() === true) return false;
      if (latest.number != null) {
        if (button === CONTROLLER.up || button === CONTROLLER.right || button === CONTROLLER.nextPanel) {
          spoilNumberHold();
          ask({ act: 'number-step', step: 1 });
          return true;
        }
        if (button === CONTROLLER.down || button === CONTROLLER.left || button === CONTROLLER.previousPanel) {
          spoilNumberHold();
          ask({ act: 'number-step', step: -1 });
          return true;
        }
        if (button === CONTROLLER.accept || button === 'button-2') {
          beginNumberConfirm(`pad:${button}`);
          return true;
        }
        return false;
      }
      if (button === CONTROLLER.up || button === CONTROLLER.left || button === CONTROLLER.previousPanel) {
        stepPointed(-1);
        return true;
      }
      if (button === CONTROLLER.down || button === CONTROLLER.right || button === CONTROLLER.nextPanel) {
        stepPointed(1);
        return true;
      }
      if (button === CONTROLLER.accept || button === 'button-2') {
        beginChoose(`pad:${button}`, latest.pointed, true);
        return true;
      }
      return false;
    },
    handleButtonRelease(button) {
      finishChoose(`pad:${button}`);
      finishNumberConfirm(`pad:${button}`);
    },
    dispose() {
      unsubscribe?.();
      clearHold();
      clearNumberHold();
      doc.removeEventListener('keydown', onKeyDown, true);
      doc.removeEventListener('keyup', onKeyUp, true);
      mounted.element.removeEventListener('wheel', onWheel);
      view?.removeEventListener('blur', onBlur);
      openLayer('use', false);
      mounted.dispose();
    },
  };
}
