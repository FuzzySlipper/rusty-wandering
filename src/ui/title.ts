import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import type { ConfirmPrompt } from './confirm.js';
import { mountDebugStarts } from './debugStarts.js';
import { button, isolateEvents } from './dom.js';
import { number, projectionValues, text, type Values } from './hud.js';
import { open as openLayer } from './layers.js';
import { buildDiagnosticDisclosure, buildNewWorldForm } from './menu.js';
import { mountScrollbar } from './scrollbar.js';
import { WORLD_CONTRACT, WORLD_INTENT } from './world.js';

const MENU_PLAY = 'menu-play';

type TitlePage = 'main' | 'debug' | 'world';

export interface TitleScreen {
  readonly root: HTMLElement;
  isOpen(): boolean;
  back(): void;
  start(): void;
  dispose(): void;
}

/**
 * Startup Title Screen (`Wandering Years`). Reuses the shared New Expedition form,
 * Engine standard options menu callback (`openOptions`), and collapsed diagnostic disclosure.
 */
export function mountTitleScreen(
  host: HTMLElement,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  openDeveloper: () => void,
  openOptions: () => void,
  confirm: ConfirmPrompt,
  onStateChange?: () => void,
): TitleScreen {
  const doc = host.ownerDocument;
  const claim = (data: Readonly<Record<string, string | number | boolean>>): void => {
    intents?.claim(WORLD_INTENT, { kind: 'product-payload', contract: WORLD_CONTRACT, data });
  };

  const overlay = doc.createElement('div');
  overlay.className = 'wy-title-screen';
  overlay.hidden = true;

  const panel = doc.createElement('section');
  panel.className = 'wy-title-card wy-frame';
  panel.dataset.size = 'narrow';
  panel.setAttribute('role', 'dialog');
  panel.setAttribute('aria-label', 'Wandering Years');
  panel.setAttribute('data-rusty-ui-interactive', '');
  isolateEvents(panel);
  overlay.append(panel);
  host.append(overlay);

  const heading = doc.createElement('h1');
  heading.className = 'wy-title-heading';
  heading.textContent = 'Wandering Years';

  const status = doc.createElement('p');
  status.className = 'wy-status-line';
  status.setAttribute('role', 'status');
  status.hidden = true;

  const mainPage = doc.createElement('nav');
  mainPage.className = 'wy-menu-nav';
  const addEntry = (label: string, action: () => void): HTMLButtonElement => {
    const control = button(label);
    control.addEventListener('click', action);
    mainPage.append(control);
    return control;
  };
  const playBtn = addEntry('Continue', () => claim({ action: MENU_PLAY }));
  playBtn.setAttribute('autofocus', '');
  addEntry('New expedition', () => show('world'));
  addEntry('Options', () => openOptions());
  const quitBtn = addEntry('Quit', () => claim({ action: 'quit' }));
  mainPage.append(buildDiagnosticDisclosure(doc, openDeveloper, () => show('debug')));

  const makeBack = (): HTMLButtonElement => {
    const control = button('Back');
    control.addEventListener('click', () => show('main'));
    return control;
  };

  let hasWorld = false;
  const { form: worldPage, seedInput } = buildNewWorldForm(doc, claim, makeBack(), {
    confirm,
    hasActiveWorld: () => hasWorld,
  });

  const debugHost = doc.createElement('div');
  const debugStarts = mountDebugStarts(debugHost, claim);
  const debugPage = doc.createElement('div');
  debugPage.className = 'wy-page-stack';
  debugPage.append(debugHost, makeBack());

  panel.append(heading, mainPage, debugPage, worldPage, status);
  const scrollbar = mountScrollbar(panel);

  let page: TitlePage = 'main';
  let onTitle = false;
  let lastMessage = '';

  const show = (next: TitlePage): void => {
    page = next;
    mainPage.hidden = page !== 'main';
    debugPage.hidden = page !== 'debug';
    worldPage.hidden = page !== 'world';
    heading.textContent = page === 'debug' ? 'Debug starts'
      : page === 'world' ? 'New expedition'
      : 'Wandering Years';
    panel.dataset.size = page === 'debug' ? 'medium' : 'narrow';
    status.hidden = true;
    if (page === 'world') seedInput.focus();
    scrollbar.update();
    onStateChange?.();
  };
  show('main');

  const back = (): void => {
    if (!onTitle) return;
    if (page !== 'main') show('main');
  };

  const render = (values: Values | null): void => {
    if (values === null) return;
    const nowTitle = number(values, 'menuTitle') === 1;
    hasWorld = number(values, 'menuHasWorld') === 1;
    const canQuit = number(values, 'menuQuit') === 1;

    playBtn.textContent = hasWorld ? 'Continue' : 'Play';
    quitBtn.hidden = !canQuit;
    debugStarts.render(values);

    const said = text(values, 'worldMessage') ?? '';
    if (nowTitle && said !== lastMessage && (page === 'world' || page === 'debug')) {
      status.textContent = said;
      status.hidden = said.length === 0;
    }
    lastMessage = said;

    if (nowTitle === onTitle) return;
    onTitle = nowTitle;
    overlay.hidden = !onTitle;
    if (onTitle) {
      show('main');
      scrollbar.update();
    }
    openLayer('title', onTitle);
  };

  render(projectionValues(projection?.current() ?? null));
  const unsubscribe = projection?.subscribe((envelope) => render(projectionValues(envelope)));

  return {
    root: panel,
    isOpen: () => onTitle,
    back,
    start: () => {
      if (!onTitle) return;
      if (page !== 'main') show('main');
      else claim({ action: MENU_PLAY });
    },
    dispose() {
      unsubscribe?.();
      debugStarts.dispose();
      scrollbar.dispose();
      openLayer('title', false);
      overlay.remove();
    },
  };
}
