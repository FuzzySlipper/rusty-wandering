import type { RustyApplicationUiContext } from '@rusty-engine/product-ui';
import {
  createLiveDebugHttpTransport,
  mountDeveloperShell,
  mountLiveDebugPanel,
  type DeveloperShellMount,
  type DeveloperShellPanel,
} from '@rusty-engine/live-debug';
import { mountActions } from './actions.js';
import { mountCasting } from './casting.js';
import { element, isolateEvents } from './dom.js';
import { mountHud } from './hud.js';
import { layers, open as openLayer } from './layers.js';
import { linkHere } from './worlds/words-line.js';
import { mountDeveloperMenu, type MenuShell } from './worlds/worlds-developer.js';

/** Opens and closes the developer tools; Escape closes them too. */
export const DEVELOPER_KEY = 'Backquote';
const CLOSE_KEY = 'Escape';

/** Visibly marks diagnostic panels so nobody reads them as game UI. */
const DIAGNOSTIC = 'background:rgb(28 12 34 / 92%);border:1px dashed #c86bd8;color:#f0e2f4;'
  + 'font:.76rem/1.3 ui-monospace,SFMono-Regular,Menlo,monospace;';
const BADGE = 'Diagnostic UI · not part of the game';
const HOST_CLASS = 'craft-developer';

/**
 * Diagnostic UI backed by Rusty Worlds' shared `mountDeveloperMenu` (`worlds-developer.ts`, #13098):
 * renders C#-declared `DeveloperPage`s (`Overlays`, `Observe`, `Starts`, `Saving`, `Slow moments`)
 * plus shared `Console` and `Commands` alongside Wandering's `Craft`, `Casting`, `Scene`, `View`,
 * and `Metrics` tabs inside the Engine's developer shell. Mounted outside `.wy-hud` so game skinning
 * never shapes it; opened via `` ` `` or the collapsed diagnostic disclosure in the Pause/Title menu
 * (no floating HUD opener button).
 */
export interface DeveloperTools {
  isOpen(): boolean;
  toggle(): Promise<void>;
  close(): void;
  dispose(): void;
}

export function mountDeveloperTools(
  root: Element,
  context: RustyApplicationUiContext,
  controlsHelp: string | (() => string),
  onOpenChange?: (open: boolean) => void,
  isBlocked?: () => boolean,
): DeveloperTools {
  const transport = createLiveDebugHttpTransport();
  const link = linkHere(transport);
  const host = element('div', 'position:fixed;inset:0;pointer-events:none;z-index:40;');
  host.className = HOST_CLASS;
  // Keep Worlds' floating top-right "Developer" opener tab hidden; Wandering opens Developer Tools
  // via Backquote or the collapsed diagnostic disclosure in Title/Pause menus (#11782).
  const sheet = element(
    'style',
    '',
    `.${HOST_CLASS} .worlds-developer, .${HOST_CLASS} .worlds-developer__note { pointer-events: auto; }`
    + ` .${HOST_CLASS} .worlds-developer__opener { display: none !important; }`,
  );
  host.append(sheet);
  root.append(host);

  let activeShell: DeveloperShellMount | null = null;
  let deciding: Promise<void> | null = null;

  const productPanel = (title: string, fill: (target: HTMLElement) => () => void): DeveloperShellPanel => ({
    kind: 'product',
    title,
    mount: (target) => {
      target.style.cssText = DIAGNOSTIC + 'padding:.45rem .55rem;overflow:auto;';
      isolateEvents(target);
      target.append(element('p', 'margin:0 0 .3rem;color:#e7a6f2;font-weight:700;letter-spacing:.04em;text-transform:uppercase;font-size:.68rem;', BADGE));
      const dispose = fill(target);
      return { dispose: () => { dispose(); target.replaceChildren(); } };
    },
  });

  const extraPanels: DeveloperShellPanel[] = [
    productPanel('Craft', (target) => {
      const disposeFacts = mountHud(target, context.projection);
      const disposeActions = mountActions(target, context.intents, context.projection);
      const helpText = typeof controlsHelp === 'function' ? controlsHelp() : controlsHelp;
      target.append(element('p', 'margin:.35rem 0 0;opacity:.75;', helpText));
      return () => { disposeFacts(); disposeActions(); };
    }),
    productPanel('Casting', (target) => mountCasting(target, context.intents, context.projection)),
    { kind: 'scene' },
    { kind: 'view', title: 'View', options: { viewport: context.viewport, transport } },
    { kind: 'metrics' },
  ];

  const menu = mountDeveloperMenu<DeveloperShellPanel>(host, {
    mountShell: (shellHost, options): MenuShell => {
      const shell = mountDeveloperShell(shellHost, {
        panels: options.panels as readonly DeveloperShellPanel[],
        presentation: options.presentation,
        side: options.side,
        transport,
        onClose: () => {
          options.onClose();
          if (layers.developer) {
            openLayer('developer', false);
            onOpenChange?.(false);
          }
        },
      });
      activeShell = shell;
      return shell;
    },
    mountConsole: mountLiveDebugPanel,
    link,
    panels: extraPanels,
    leaveGame: () => {
      openLayer('developer', true);
      onOpenChange?.(true);
    },
    focusGame: () => {
      openLayer('developer', false);
      onOpenChange?.(false);
    },
  });

  const close = (): void => {
    if (activeShell?.isOpen) activeShell.close();
    if (layers.developer) {
      openLayer('developer', false);
      onOpenChange?.(false);
    }
  };

  const toggle = async (): Promise<void> => {
    if (activeShell?.isOpen) {
      close();
      return;
    }
    // Never open sibling Developer Tools behind an active blocking decision dialog (#11782 R11782-9).
    if (isBlocked?.()) return;
    if (deciding !== null) return deciding;
    deciding = (async () => {
      await menu.toggle();
      // Recheck blocking modals after async catalog fetch so a decision arriving mid-request wins (#11782 R11782-11).
      if (isBlocked?.() && (activeShell?.isOpen || layers.developer)) close();
    })().finally(() => { deciding = null; });
    return deciding;
  };

  const typing = (): boolean => document.activeElement instanceof HTMLInputElement || document.activeElement instanceof HTMLTextAreaElement;
  const onKey = (event: KeyboardEvent): void => {
    if (event.repeat) return;
    if (event.code === DEVELOPER_KEY && !typing()) {
      if (!activeShell?.isOpen && isBlocked?.()) return;
      event.preventDefault();
      void toggle();
    } else if (event.code === CLOSE_KEY && layers.developer && !event.defaultPrevented) {
      event.preventDefault();
      event.stopImmediatePropagation();
      close();
    }
  };
  window.addEventListener('keydown', onKey, true);

  return {
    isOpen: () => activeShell?.isOpen === true,
    toggle,
    close,
    dispose() {
      window.removeEventListener('keydown', onKey, true);
      menu.dispose();
      activeShell = null;
      openLayer('developer', false);
      host.remove();
    },
  };
}
