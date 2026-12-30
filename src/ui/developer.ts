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
import { linkHere, type Catalog, type CommandLink } from './worlds/words-line.js';
import { mountDeveloperMenu, type MenuShell } from './worlds/worlds-developer.js';

/** Opens and closes the developer tools; unified `mountEscape` owns Escape/Back closing (#13195). */
export const DEVELOPER_KEY = 'Backquote';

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
  hasKeys(): boolean;
  toggle(): Promise<void>;
  /** Closes Developer Tools if open, returning true when it was open (for `worlds-escape.ts` `EscapeLayer`). */
  close(): boolean;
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
  const baseLink = linkHere(transport);
  let nextCatalog: (() => Promise<Catalog>) | null = null;
  const link: CommandLink = {
    catalog(signal) {
      if (nextCatalog !== null) {
        const read = nextCatalog;
        nextCatalog = null;
        return read();
      }
      return baseLink.catalog(signal);
    },
    execute(command, signal) {
      return baseLink.execute(command, signal);
    },
  };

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

  let activeShell: MenuShell | null = null;
  let shellOpen = false;
  let deciding: Promise<void> | null = null;

  /** Modal suspension (#11782) tracks actual developer shell visibility, never transient outside clicks (#13098 R13098-1). */
  const setShellOpen = (open: boolean): void => {
    if (shellOpen === open) return;
    shellOpen = open;
    onOpenChange?.(open);
  };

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
      const shell: DeveloperShellMount = mountDeveloperShell(shellHost, {
        panels: options.panels as readonly DeveloperShellPanel[],
        presentation: options.presentation,
        side: options.side,
        transport,
        onClose: () => {
          setShellOpen(false);
          options.onClose();
          openLayer('developer', false);
        },
      });
      const guarded: MenuShell = {
        get isOpen() { return shell.isOpen; },
        open: async () => {
          if (isBlocked?.()) return;
          await shell.open();
          if (shell.isOpen) setShellOpen(true);
        },
        close: () => { shell.close(); },
        dispose: () => {
          setShellOpen(false);
          shell.dispose();
        },
      };
      activeShell = guarded;
      return guarded;
    },
    mountConsole: mountLiveDebugPanel,
    link,
    panels: extraPanels,
    leaveGame: () => {
      // Never take focus if a blocking modal arrived before the shell opened (#11782 R11782-11, #13098 R13098-1).
      if (!shellOpen && isBlocked?.()) return;
      openLayer('developer', true);
    },
    focusGame: () => {
      // Clicking outside the panel while the shell remains open must NOT unsuspend game modals (#13098 R13098-1);
      // only release gameplay input focus when no game modal layer is suspended underneath.
      if (!shellOpen || (!layers.menu && !layers.screen && !layers.ring && !layers.title)) {
        openLayer('developer', false);
      }
    },
  });

  const close = (): boolean => {
    const wasOpen = shellOpen || activeShell?.isOpen === true || layers.developer;
    if (!wasOpen) return false;
    if (activeShell?.isOpen) activeShell.close();
    setShellOpen(false);
    openLayer('developer', false);
    return true;
  };

  const toggle = async (): Promise<void> => {
    if (shellOpen || activeShell?.isOpen) {
      close();
      return;
    }
    // Never open sibling Developer Tools behind an active blocking decision dialog (#11782 R11782-9).
    if (isBlocked?.()) return;
    if (deciding !== null) return deciding;
    deciding = (async () => {
      // Gate catalog lookup BEFORE Worlds calls leaveGame / mountShell / shell.open so a blocking
      // confirmation arriving mid-fetch never has its owner disturbed (#11782 R11782-11, #13098 R13098-1).
      let fetched: Catalog;
      try {
        fetched = await baseLink.catalog();
      } catch (problem: unknown) {
        if (isBlocked?.()) return;
        nextCatalog = () => Promise.reject(problem);
        await menu.toggle();
        return;
      }
      if (isBlocked?.()) return;
      nextCatalog = () => Promise.resolve(fetched);
      await menu.toggle();
    })().finally(() => {
      nextCatalog = null;
      deciding = null;
    });
    return deciding;
  };

  const typing = (): boolean => document.activeElement instanceof HTMLInputElement || document.activeElement instanceof HTMLTextAreaElement;
  const onKey = (event: KeyboardEvent): void => {
    if (event.repeat) return;
    if (event.code === DEVELOPER_KEY && !typing()) {
      if (!shellOpen && !activeShell?.isOpen && isBlocked?.()) return;
      event.preventDefault();
      void toggle();
    }
  };
  window.addEventListener('keydown', onKey, true);

  return {
    isOpen: () => shellOpen || activeShell?.isOpen === true,
    hasKeys: () => menu.hasKeys(),
    toggle,
    close,
    dispose() {
      window.removeEventListener('keydown', onKey, true);
      setShellOpen(false);
      menu.dispose();
      activeShell = null;
      openLayer('developer', false);
      host.remove();
    },
  };
}
