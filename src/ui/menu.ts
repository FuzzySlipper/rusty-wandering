import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import type { ConfirmPrompt } from './confirm.js';
import { createCycler, type CyclerOption } from './cycler.js';
import { mountDebugStarts } from './debugStarts.js';
import { button, isolateEvents } from './dom.js';
import { number, projectionValues, text, type Values } from './hud.js';
import { open as openLayer } from './layers.js';
import { mountOptions } from './options.js';
import { mountScrollbar } from './scrollbar.js';
import { WORLD_CONTRACT, WORLD_INTENT } from './world.js';

const MENU_PAUSE = 'menu-pause';
const MENU_RESUME = 'menu-resume';
const MENU_TITLE = 'menu-title';

export const WORLD_SIZE_OPTIONS: readonly CyclerOption[] = Object.freeze([
  { id: '4096', label: '4 km' },
  { id: '8192', label: '8 km' },
  { id: '16384', label: '16 km' },
  { id: '551000', label: '551 km continent (experimental)' },
]);
export const DEFAULT_SEED = '12345';
export const DEFAULT_SIZE = '8192';

type Page = 'main' | 'debug' | 'world' | 'options';

export interface Menu {
  readonly dialog: HTMLDialogElement;
  isOpen(): boolean;
  pause(): void;
  back(): void;
  hasTabs(): boolean;
  stepTab(direction: -1 | 1): void;
  setSuspended(suspended: boolean): void;
  dispose(): void;
}

export interface MenuCallbacks {
  readonly openDeveloper: () => void;
  readonly openWorldMap: () => void;
  readonly openPack?: () => void;
  readonly openCharacter?: () => void;
  readonly confirm: ConfirmPrompt;
  readonly onStateChange?: () => void;
}

/**
 * Shared New Expedition form (reused by both Pause Menu and Title Screen).
 * Uses `createCycler` for world width (no native `<select>` popup) and asks through `confirm`
 * when replacing an active world.
 */
export function buildNewWorldForm(
  doc: Document,
  claim: (data: Readonly<Record<string, string | number | boolean>>) => void,
  backButton: HTMLButtonElement,
  options: { readonly confirm?: ConfirmPrompt; readonly hasActiveWorld?: () => boolean } = {},
): { form: HTMLFormElement; seedInput: HTMLInputElement } {
  const form = doc.createElement('form');
  form.className = 'wy-menu-form';

  const seedField = doc.createElement('label');
  seedField.className = 'wy-field';
  const seedLabel = doc.createElement('span');
  seedLabel.className = 'wy-field-label';
  seedLabel.textContent = 'World seed';
  const seedInput = doc.createElement('input');
  seedInput.name = 'seed';
  seedInput.inputMode = 'numeric';
  seedInput.pattern = '[0-9]+';
  seedInput.required = true;
  seedInput.maxLength = 20;
  seedInput.value = DEFAULT_SEED;
  seedField.append(seedLabel, seedInput);

  const sizeField = doc.createElement('div');
  sizeField.className = 'wy-field';
  const sizeLabel = doc.createElement('span');
  sizeLabel.className = 'wy-field-label';
  sizeLabel.textContent = 'World width';
  let chosenSize = DEFAULT_SIZE;
  const sizeCycler = createCycler('World width', WORLD_SIZE_OPTIONS, DEFAULT_SIZE, (id) => { chosenSize = id; });
  sizeField.append(sizeLabel, sizeCycler.element);

  const note = doc.createElement('p');
  note.className = 'wy-form-note';
  note.textContent = 'Starts a fresh expedition and replaces your active world.';

  const createBtn = button('Begin new expedition');
  createBtn.type = 'submit';
  form.append(seedField, sizeField, note, createBtn, backButton);

  form.addEventListener('submit', (event) => {
    event.preventDefault();
    const run = (): void => claim({ action: 'create', seed: seedInput.value, size: Number(chosenSize) });
    if (options.confirm && options.hasActiveWorld?.()) {
      options.confirm.ask({
        message: 'Begin a new expedition? Your active world will be replaced.',
        accept: 'Begin new expedition',
        onAccept: run,
      });
    } else {
      run();
    }
  });

  return { form, seedInput };
}

/**
 * Shared collapsed diagnostic disclosure for Developer Tools & Debug Starts (plainly styled,
 * closed by default, keeping diagnostic entry points out of primary player menu rows).
 */
export function buildDiagnosticDisclosure(
  doc: Document,
  openDeveloper: () => void,
  openDebugStarts: () => void,
): HTMLDetailsElement {
  const details = doc.createElement('details');
  details.className = 'wy-menu-developer';
  const summary = doc.createElement('summary');
  summary.textContent = 'Developer & diagnostics';
  const note = doc.createElement('p');
  note.textContent = 'Diagnostic tools and debug start rooms, not part of the game.';
  const actions = doc.createElement('div');
  actions.className = 'wy-dev-actions';

  const debugBtn = button('Debug starts');
  debugBtn.className = 'wy-dev-btn';
  debugBtn.addEventListener('click', openDebugStarts);

  const toolsBtn = button('Developer tools (`)');
  toolsBtn.className = 'wy-dev-btn';
  toolsBtn.addEventListener('click', openDeveloper);

  actions.append(debugBtn, toolsBtn);
  details.append(summary, note, actions);
  return details;
}

/**
 * Pause menu (`<dialog class="wy-menu-dialog wy-frame">`).
 * Clean game-centered actions: Continue, World Map, New Expedition, Options, Return to Title,
 * Quit (hidden when the host cannot exit), plus collapsed diagnostic disclosure.
 */
export function mountMenu(
  host: HTMLElement,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  callbacks: MenuCallbacks,
): Menu {
  const doc = host.ownerDocument;
  const claim = (data: Readonly<Record<string, string | number | boolean>>): void => {
    intents?.claim(WORLD_INTENT, { kind: 'product-payload', contract: WORLD_CONTRACT, data });
  };

  const dialog = doc.createElement('dialog');
  dialog.className = 'wy-menu-dialog wy-frame';
  dialog.dataset.size = 'narrow';
  dialog.setAttribute('aria-labelledby', 'wy-menu-title');
  dialog.setAttribute('data-rusty-ui-interactive', '');
  isolateEvents(dialog);
  dialog.addEventListener('cancel', (event) => { event.preventDefault(); back(); });

  const heading = doc.createElement('h2');
  heading.id = 'wy-menu-title';
  heading.className = 'wy-frame-title';
  heading.textContent = 'Paused';

  const status = doc.createElement('p');
  status.className = 'wy-status-line';
  status.setAttribute('role', 'status');
  status.hidden = true;

  const main = doc.createElement('nav');
  main.className = 'wy-menu-nav';
  const entry = (label: string, action: () => void): HTMLButtonElement => {
    const control = button(label);
    control.addEventListener('click', action);
    main.append(control);
    return control;
  };
  const resumeBtn = entry('Continue', () => claim({ action: MENU_RESUME }));
  resumeBtn.setAttribute('autofocus', '');
  if (callbacks.openPack) {
    entry('Pack & Gear', () => { claim({ action: MENU_RESUME }); callbacks.openPack?.(); });
  }
  if (callbacks.openCharacter) {
    entry('Character & Status', () => { claim({ action: MENU_RESUME }); callbacks.openCharacter?.(); });
  }
  entry('World map', () => { claim({ action: MENU_RESUME }); callbacks.openWorldMap(); });
  entry('New expedition', () => show('world'));
  entry('Options', () => show('options'));
  entry('Return to title', () => claim({ action: MENU_TITLE }));
  const quitBtn = entry('Quit', () => claim({ action: 'quit' }));
  main.append(buildDiagnosticDisclosure(doc, callbacks.openDeveloper, () => show('debug')));

  const makeBack = (): HTMLButtonElement => {
    const control = button('Back');
    control.addEventListener('click', () => show('main'));
    return control;
  };

  const { form: worldPage, seedInput } = buildNewWorldForm(doc, claim, makeBack(), {
    confirm: callbacks.confirm,
    hasActiveWorld: () => true,
  });

  const debugHost = doc.createElement('div');
  const debugStarts = mountDebugStarts(debugHost, claim);
  const debugPage = doc.createElement('div');
  debugPage.className = 'wy-page-stack';
  debugPage.append(debugHost, makeBack());

  const settingsHost = doc.createElement('div');
  const options = mountOptions(settingsHost, intents, projection, status, () => {
    scrollbar.update();
    callbacks.onStateChange?.();
  });
  const optionsPage = doc.createElement('div');
  optionsPage.className = 'wy-page-stack';
  optionsPage.append(settingsHost, makeBack());

  dialog.append(heading, main, debugPage, worldPage, optionsPage, status);
  const scrollbar = mountScrollbar(dialog);
  host.append(dialog);

  let page: Page = 'main';
  let paused = false;
  let suspended = false;
  let message = '';

  const show = (next: Page): void => {
    page = next;
    main.hidden = page !== 'main';
    debugPage.hidden = page !== 'debug';
    worldPage.hidden = page !== 'world';
    optionsPage.hidden = page !== 'options';
    heading.textContent = page === 'debug' ? 'Debug starts'
      : page === 'world' ? 'New expedition'
      : page === 'options' ? 'Options'
      : 'Paused';
    dialog.dataset.size = page === 'debug' || page === 'options' ? 'medium' : 'narrow';
    status.hidden = true;
    if (page === 'options') options.show();
    if (page === 'world') seedInput.focus();
    scrollbar.update();
    callbacks.onStateChange?.();
  };
  show('main');

  const back = (): void => {
    if (!paused) return;
    if (page !== 'main') show('main');
    else claim({ action: MENU_RESUME });
  };

  const render = (values: Values | null): void => {
    if (values === null) return;
    const now = number(values, 'menuPaused') === 1;
    const canQuit = number(values, 'menuQuit') === 1;
    quitBtn.hidden = !canQuit;
    debugStarts.render(values);

    const said = text(values, 'worldMessage') ?? '';
    if (now && said !== message && (page === 'world' || page === 'debug')) {
      status.textContent = said;
      status.hidden = said.length === 0;
    }
    message = said;
    if (now === paused) return;
    paused = now;
    if (paused) {
      show('main');
      if (!suspended && !dialog.open) dialog.showModal();
      scrollbar.update();
    } else if (dialog.open) {
      dialog.close();
    }
    openLayer('menu', paused);
  };

  render(projectionValues(projection?.current() ?? null));
  const unsubscribe = projection?.subscribe((envelope) => render(projectionValues(envelope)));

  return {
    dialog,
    isOpen: () => dialog.open,
    pause: () => { if (!paused) claim({ action: MENU_PAUSE }); },
    back,
    hasTabs: () => page === 'options',
    stepTab: (direction) => { if (page === 'options') options.stepTab(direction); },
    setSuspended(next: boolean) {
      if (suspended === next) return;
      suspended = next;
      if (suspended && dialog.open) dialog.close();
      else if (!suspended && paused && !dialog.open) {
        dialog.showModal();
        scrollbar.update();
      }
    },
    dispose() {
      unsubscribe?.();
      debugStarts.dispose();
      options.dispose();
      scrollbar.dispose();
      openLayer('menu', false);
      if (dialog.open) dialog.close();
      dialog.remove();
    },
  };
}
