import type { RustyApplicationUiContext } from '@rusty-engine/product-ui';
import { createLiveDebugHttpTransport, mountDeveloperShell, type DeveloperShellMount, type DeveloperShellPanel } from '@rusty-engine/live-debug';
import { mountActions } from './actions.js';
import { mountCasting } from './casting.js';
import { element, isolateEvents } from './dom.js';
import { mountHud } from './hud.js';
import { layers, open as openLayer } from './layers.js';
import { mountObservePanel } from './observe.js';

/** Opens and closes the developer tools; Escape closes them too. */
export const DEVELOPER_KEY = 'Backquote';
const CLOSE_KEY = 'Escape';

/** Visibly marks diagnostic panels so nobody reads them as game UI. */
const DIAGNOSTIC = 'background:rgb(28 12 34 / 92%);border:1px dashed #c86bd8;color:#f0e2f4;'
  + 'font:.76rem/1.3 ui-monospace,SFMono-Regular,Menlo,monospace;';
const BADGE = 'Diagnostic UI · not part of the game';
const HOST_CLASS = 'craft-developer';

/**
 * Diagnostic UI: the Engine's developer shell docked beside play, mounted outside the game's
 * `.wy-hud` shell so game skinning and modal focus never shape it. Opened via `` ` `` or the
 * collapsed diagnostic disclosure in the Pause/Title menu (no floating HUD opener button).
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
  const host = element('div', 'position:fixed;inset:0;pointer-events:none;z-index:40;');
  host.className = HOST_CLASS;
  const sheet = element('style', '', `.${HOST_CLASS} > * { pointer-events: auto; }`);
  host.append(sheet);
  root.append(host);

  let shell: DeveloperShellMount | null = null;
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

  const mountShell = (liveDebug: string | null): DeveloperShellMount => {
    const panels: DeveloperShellPanel[] = [
      productPanel('Craft', (target) => {
        if (liveDebug !== null) {
          target.append(element('p', 'margin:0 0 .3rem;opacity:.8;', `The Engine's console, scene, view and metrics need the host started with --live-debug (${liveDebug}).`));
        }
        const disposeFacts = mountHud(target, context.projection);
        const disposeActions = mountActions(target, context.intents, context.projection);
        const helpText = typeof controlsHelp === 'function' ? controlsHelp() : controlsHelp;
        target.append(element('p', 'margin:.35rem 0 0;opacity:.75;', helpText));
        return () => { disposeFacts(); disposeActions(); };
      }),
      productPanel('Casting', (target) => mountCasting(target, context.intents, context.projection)),
    ];
    if (liveDebug === null) {
      panels.unshift(productPanel('Observe', (target) => mountObservePanel(target, transport)));
      panels.push(
        { kind: 'console' },
        { kind: 'scene' },
        { kind: 'view', title: 'View', options: { viewport: context.viewport, transport } },
        { kind: 'metrics' },
      );
    }
    return mountDeveloperShell(host, {
      panels,
      presentation: 'tabs',
      side: 'right',
      transport,
      onClose: () => {
        openLayer('developer', false);
        onOpenChange?.(false);
      },
    });
  };

  const toggle = async (): Promise<void> => {
    if (shell?.isOpen) { shell.close(); return; }
    // Never open sibling Developer Tools behind an active blocking decision dialog (#11782 R11782-9).
    if (isBlocked?.()) return;
    if (deciding !== null) return deciding;
    deciding = (async () => {
      if (shell === null) {
        const refusal = await transport.catalog()
          .then((catalog) => catalog.available ? null : 'the host serves no live-debug catalog')
          .catch((error: unknown) => error instanceof Error ? error.message : String(error));
        shell = mountShell(refusal);
      }
      // Recheck blocking modals after async catalog fetch so a decision arriving mid-request wins (#11782 R11782-11).
      if (isBlocked?.()) return;
      openLayer('developer', true);
      onOpenChange?.(true);
      await shell.open();
      if (isBlocked?.() && shell.isOpen) shell.close();
    })().finally(() => { deciding = null; });
    return deciding;
  };

  const close = (): void => {
    if (shell?.isOpen) shell.close();
    if (layers.developer) {
      openLayer('developer', false);
      onOpenChange?.(false);
    }
  };

  const typing = (): boolean => document.activeElement instanceof HTMLInputElement || document.activeElement instanceof HTMLTextAreaElement;
  const onKey = (event: KeyboardEvent): void => {
    if (event.repeat) return;
    if (event.code === DEVELOPER_KEY && !typing()) {
      if (!shell?.isOpen && isBlocked?.()) return;
      event.preventDefault();
      void toggle();
    } else if (event.code === CLOSE_KEY && layers.developer && !event.defaultPrevented) {
      event.preventDefault();
      event.stopImmediatePropagation();
      shell?.close();
    }
  };
  window.addEventListener('keydown', onKey, true);

  return {
    isOpen: () => shell?.isOpen === true,
    toggle,
    close,
    dispose() {
      window.removeEventListener('keydown', onKey, true);
      shell?.dispose();
      shell = null;
      openLayer('developer', false);
      host.remove();
    },
  };
}
