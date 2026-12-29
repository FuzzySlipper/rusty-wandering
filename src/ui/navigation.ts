import type { RustyApplicationUiContext } from '@rusty-engine/product-ui';
import {
  BACK_EVENT,
  DIRECTION_EVENT,
  mountScreenNavigation,
  reachable,
  type Direction,
  type ScreenNavigation,
} from '@rusty-engine/screen-navigation';

export { BACK_EVENT, DIRECTION_EVENT, type Direction, type ScreenNavigation };

/**
 * Shared game-UI surface navigation backed by `@rusty-engine/screen-navigation` (#12646 R12646-2).
 *
 * One `ScreenNavigation` instance owns focus memory, Tab wrap, spatial directional movement
 * (arrows, D-pad, left stick), Accept (Enter / A), Back (Escape / B), tab stepping (`[ / ]`,
 * `LB / RB`), paging (`PgUp / PgDn`, `LT / RT`), device tracking, and footer hints across every
 * surface — Title, Player Menu, Options, Town, Confirm, Select-List, Command Radial, Casting Ring,
 * Travel Event, World Map, and Loading. This thin module adds Wandering-only hooks: `.keyed-navigation`
 * / `.controller-navigation` Servo focus classes, `select[data-no-step]` closed-arrow guarding,
 * and controller button release delivery for Command Radial hold-steer-release.
 */
export interface NavigationSurface {
  readonly name: string;
  readonly root: HTMLElement;
  /** Higher layers sit above lower ones when several surfaces are open. */
  readonly layer: number;
  isOpen(): boolean;
  /** Escape or controller Back. Omit for surfaces that require an explicit answer. */
  back?(source: 'escape' | 'controller'): void;
  /** Shoulder buttons or `[ / ]`: step to previous (-1) or next (+1) panel/tab. */
  panel?(direction: -1 | 1): void;
  /** Triggers or PageUp/PageDown: turn a page or adjust zoom. */
  page?(direction: -1 | 1): void;
  pageHint?(): string | null;
  initialFocus?(): HTMLElement | null;
  /** Set false to omit the automatic footer hints bar on compact/special surfaces (e.g. select-list). */
  readonly showHints?: boolean;
}

export interface Navigation {
  /** The underlying Engine `@rusty-engine/screen-navigation` owner shared with `@rusty-engine/options-menu`. */
  readonly engine: ScreenNavigation;
  register(surface: NavigationSurface): () => void;
  topmost(): NavigationSurface | null;
  refresh(): void;
  dispose(): void;
}

export const FOCUSABLE = 'button:not(:disabled),select:not(:disabled),input:not(:disabled),textarea:not(:disabled),a[href],summary,[tabindex="0"]';

export const CONTROLLER = Object.freeze({
  accept: 'button-0',
  back: 'button-1',
  view: 'button-8',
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

const NO_STEP_ARROWS: Readonly<Record<string, -1 | 1>> = {
  ArrowUp: -1,
  ArrowLeft: -1,
  ArrowDown: 1,
  ArrowRight: 1,
};

export interface NavigationOptions {
  readonly onPlayEscape?: () => void;
  readonly onButton?: (button: string) => void;
  readonly onButtonRelease?: (button: string) => void;
  readonly captureButton?: (button: string) => boolean;
  readonly captureKey?: (event: KeyboardEvent) => boolean;
  /** Returns true while diagnostic developer tools hold focus outside the game shell. */
  readonly isBlocked?: () => boolean;
}

export function mountNavigation(
  shell: HTMLElement,
  context: Pick<RustyApplicationUiContext, 'input' | 'ui'>,
  options: NavigationOptions = {},
): Navigation {
  const doc = shell.ownerDocument;
  const surfaces = new Map<HTMLElement, NavigationSurface>();

  const engine = mountScreenNavigation(
    context,
    {
      switchesMode: false,
      onEscape: () => {
        if (!options.isBlocked?.()) options.onPlayEscape?.();
      },
      onButton: (button) => {
        if (!options.isBlocked?.()) options.onButton?.(button);
      },
    },
    doc,
  );

  const syncDeviceClasses = (device: ReturnType<ScreenNavigation['device']>): void => {
    shell.classList.toggle('keyed-navigation', device !== 'pointer');
    shell.classList.toggle('controller-navigation', device === 'controller');
  };
  syncDeviceClasses(engine.device());
  const unsubscribeDevice = engine.onDevice(syncDeviceClasses);

  // Hook Engine navigation capture for controller button capture (e.g. Command Radial bounce / Loading lock)
  // and closed `select[data-no-step]` arrow interception (#11785 R11785-24).
  const uncapture = engine.capture((control) => {
    if ('button' in control) {
      return Boolean(options.isBlocked?.() || options.captureButton?.(control.button));
    }
    if (options.isBlocked?.()) return false;
    if (options.captureKey?.(control)) return true;
    if (control.ctrlKey || control.altKey || control.metaKey) return false;
    const target = control.target instanceof Element ? control.target : null;
    if (!target?.matches('select[data-no-step]')) return false;
    if (control.code === 'PageUp' || control.code === 'PageDown') return true;
    const step = NO_STEP_ARROWS[control.code];
    if (step === undefined) return false;
    const top = engine.top();
    if (top !== null) {
      const items = reachable(top.root);
      const index = items.indexOf(target as HTMLElement);
      if (index >= 0 && items.length > 1) {
        items[(index + step + items.length) % items.length]?.focus();
      }
    }
    return true;
  });

  // `@rusty-engine/screen-navigation` handles pressed edges; forward released edges for radial hold-steer-release.
  const unsubscribeRelease = context.input?.subscribe(({ fact }) => {
    if (options.isBlocked?.()) return;
    if (fact.kind === 'controller-button' && fact.edge === 'released') {
      options.onButtonRelease?.(fact.button);
    }
  }) ?? null;

  return {
    engine,
    register(surface) {
      surface.root.dataset.navSurface = surface.name;
      surfaces.set(surface.root, surface);

      let hints: HTMLElement | undefined;
      if (surface.showHints !== false) {
        hints = doc.createElement('p');
        hints.className = 'wy-input-hints';
        hints.setAttribute('aria-hidden', 'true');
        surface.root.append(hints);
      }

      const unregisterEngine = engine.register({
        name: surface.name,
        root: surface.root,
        layer: surface.layer,
        isOpen: () => !options.isBlocked?.() && surface.isOpen(),
        back: surface.back
          ? () => surface.back!(engine.device() === 'controller' ? 'controller' : 'escape')
          : undefined,
        tab: surface.panel,
        page: surface.page,
        pageHint: surface.pageHint,
        start: surface.initialFocus,
        hints,
      });

      return () => {
        unregisterEngine();
        hints?.remove();
        surfaces.delete(surface.root);
      };
    },
    topmost() {
      const top = engine.top();
      return top === null ? null : (surfaces.get(top.root) ?? null);
    },
    refresh() {
      engine.refresh();
    },
    dispose() {
      unsubscribeRelease?.();
      uncapture();
      unsubscribeDevice();
      surfaces.clear();
      engine.dispose();
    },
  };
}
