import type { RustyApplicationUiInputPort, RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { mountDebugStarts } from './debugStarts.js';
import { button, element, isolateEvents } from './dom.js';
import { number, projectionValues, text, type Values } from './hud.js';
import { layers, open as openLayer } from './layers.js';
import { mountOptions } from './options.js';
import { WORLD_CONTRACT, WORLD_INTENT } from './world.js';

const ESCAPE_KEY = 'Escape';
const MENU_PLAY = 'menu-play';
const START_BUTTON = 'button-9';

const WORLD_SIZES = [[4096, '4 km'], [8192, '8 km'], [16384, '16 km'], [551000, '551 km continent (experimental)']] as const;
const DEFAULT_SEED = '12345';
const DEFAULT_SIZE = 8192;
const QUIT_HERE = 'Close the browser tab to quit; the world saves as you play.';

const PANEL = 'pointer-events:auto;background:rgb(20 24 27 / 96%);color:#eee7d5;padding:1.2rem 1.3rem;border:1px solid #84775c;border-radius:.45rem;'
  + 'box-shadow:0 .7rem 2.4rem rgb(0 0 0 / 60%);max-height:88vh;overflow:auto;box-sizing:border-box;';
const ENTRY = 'display:block;width:100%;margin:.42rem 0;padding:.62rem .85rem;font:600 1rem/1.2 system-ui,sans-serif;text-align:center;cursor:pointer;';
const UNOFFERED = 'background:transparent;color:#a99f88;border:1px dashed #84775c;border-radius:.2rem;cursor:not-allowed;';

type TitlePage = 'main' | 'debug' | 'world' | 'options';

/**
 * Thin DOM-only startup Title Screen (#11669): renders Continue/Play, New World, C#-declared Debug Starts
 * (including artificial Debug Rooms and pre-launch overrides), Options, Developer tools, and Quit.
 * Holds zero gameplay state and zero hardcoded preset or overlay IDs; every list comes from `ProductUiProjection`.
 */
export function mountTitleScreen(
  host: Element,
  input: RustyApplicationUiInputPort | undefined,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  openDeveloper: () => void,
): () => void {
  const claim = (data: Readonly<Record<string, string | number | boolean>>): void => {
    intents?.claim(WORLD_INTENT, { kind: 'product-payload', contract: WORLD_CONTRACT, data });
  };

  const overlay = element('div', 'position:fixed;inset:0;z-index:22;display:none;align-items:center;justify-content:center;'
    + 'background:radial-gradient(circle at 50% 35%,rgb(16 22 28 / 68%),rgb(6 8 10 / 82%));pointer-events:none;font:15px/1.45 system-ui,sans-serif;');
  const panel = element('section', PANEL + 'width:min(21rem,calc(100vw - 2rem));');
  panel.setAttribute('role', 'dialog');
  panel.setAttribute('aria-label', 'Wandering Years');
  panel.setAttribute('data-rusty-ui-interactive', '');
  isolateEvents(panel);
  overlay.append(panel);
  host.append(overlay);

  const heading = element('h1', 'margin:0;text-align:center;font:700 1.45rem/1.2 system-ui,sans-serif;letter-spacing:.05em;', 'Wandering Years');
  const subtitle = element('p', 'margin:.2rem 0 .85rem;text-align:center;font-size:.82rem;opacity:.75;letter-spacing:.06em;text-transform:uppercase;', 'CraftSurvive');
  const status = element('p', 'margin:.65rem 0 0;font-size:.85rem;color:#e0b070;');
  status.setAttribute('role', 'status');
  status.hidden = true;

  // --- Main landing page ---
  const mainPage = element('nav', '');
  const addEntry = (label: string, action: () => void): HTMLButtonElement => {
    const control = button(label);
    control.style.cssText = ENTRY;
    control.addEventListener('click', action);
    mainPage.append(control);
    return control;
  };
  const playBtn = addEntry('Continue', () => claim({ action: MENU_PLAY }));
  addEntry('New world', () => show('world'));
  addEntry('Debug starts', () => show('debug'));
  addEntry('Options', () => show('options'));
  addEntry('Developer tools', openDeveloper);
  const quitBtn = addEntry('Quit', () => claim({ action: 'quit' }));

  const makeBack = (): HTMLButtonElement => {
    const control = button('Back');
    control.style.cssText = ENTRY;
    control.addEventListener('click', () => show('main'));
    return control;
  };

  // --- Debug Starts page (shared with Pause Menu) ---
  const debugHost = element('div', '');
  const debugStarts = mountDebugStarts(debugHost, claim);
  const debugPage = element('div', '');
  debugPage.append(debugHost, makeBack());

  // --- New World page ---
  const worldPage = element('form', '');
  const seedLabel = element('label', 'display:block;', 'World seed');
  const seed = element('input', 'box-sizing:border-box;width:100%;margin:.3rem 0 .7rem;');
  seed.name = 'seed'; seed.inputMode = 'numeric'; seed.pattern = '[0-9]+'; seed.required = true; seed.maxLength = 20;
  seed.value = DEFAULT_SEED; seedLabel.append(seed);
  const sizeLabel = element('label', 'display:block;', 'World width');
  const size = element('select', 'margin:.3rem 0 .7rem;width:100%;');
  size.name = 'size';
  for (const [value, label] of WORLD_SIZES) {
    const opt = element('option', '', label); opt.value = String(value); size.append(opt);
  }
  size.value = String(DEFAULT_SIZE); sizeLabel.append(size);
  const createBtn = button('Create new world'); createBtn.type = 'submit'; createBtn.style.cssText = ENTRY;
  worldPage.append(seedLabel, sizeLabel, element('p', 'font-size:.85rem;opacity:.75;margin:0;', 'Starts a fresh expedition and replaces your active world.'), createBtn, makeBack());
  worldPage.addEventListener('submit', (event) => {
    event.preventDefault();
    claim({ action: 'create', seed: seed.value, size: Number(size.value) });
  });

  // --- Options page ---
  const settingsHost = element('div', '');
  const options = mountOptions(settingsHost, intents, projection, status);
  const optionsPage = element('div', '');
  optionsPage.append(settingsHost, makeBack());

  panel.append(heading, subtitle, mainPage, debugPage, worldPage, optionsPage, status);

  let page: TitlePage = 'main';
  let onTitle = false;
  let lastMessage = '';

  const show = (next: TitlePage): void => {
    page = next;
    mainPage.hidden = page !== 'main';
    debugPage.hidden = page !== 'debug';
    worldPage.hidden = page !== 'world';
    optionsPage.hidden = page !== 'options';
    heading.textContent = page === 'debug' ? 'Debug starts' : page === 'world' ? 'New world' : page === 'options' ? 'Options' : 'Wandering Years';
    subtitle.hidden = page !== 'main';
    panel.style.width = page === 'debug'
      ? 'min(36rem,calc(100vw - 2rem))'
      : page === 'options'
        ? 'min(30rem,calc(100vw - 2rem))'
        : 'min(21rem,calc(100vw - 2rem))';
    status.hidden = true;
    if (page === 'options') options.show();
    if (page === 'world') seed.focus();
  };
  show('main');

  const render = (values: Values | null): void => {
    if (values === null) return;
    const nowTitle = number(values, 'menuTitle') === 1;
    const hasWorld = number(values, 'menuHasWorld') === 1;
    const canQuit = number(values, 'menuQuit') === 1;

    playBtn.textContent = hasWorld ? 'Continue' : 'Play';
    quitBtn.disabled = !canQuit;
    quitBtn.title = canQuit ? '' : QUIT_HERE;
    quitBtn.style.cssText = ENTRY + (canQuit ? '' : UNOFFERED);

    debugStarts.render(values);

    const said = text(values, 'worldMessage') ?? '';
    if (nowTitle && said !== lastMessage && (page === 'world' || page === 'debug')) {
      status.textContent = said;
      status.hidden = said.length === 0;
    }
    lastMessage = said;

    if (nowTitle === onTitle) return;
    onTitle = nowTitle;
    overlay.style.display = onTitle ? 'flex' : 'none';
    if (onTitle) show('main');
    openLayer('title', onTitle);
  };

  const onKey = (event: KeyboardEvent): void => {
    if (!onTitle || event.code !== ESCAPE_KEY || event.repeat || event.defaultPrevented || layers.developer) return;
    event.preventDefault();
    if (page !== 'main') show('main');
  };

  const unsubscribeInput = input?.subscribe(({ fact }) => {
    if (fact.kind !== 'controller-button' || fact.button !== START_BUTTON || fact.edge !== 'pressed' || !onTitle) return;
    if (page !== 'main') show('main');
    else claim({ action: MENU_PLAY });
  });

  window.addEventListener('keydown', onKey, true);
  render(projectionValues(projection?.current() ?? null));
  const unsubscribe = projection?.subscribe((envelope) => render(projectionValues(envelope)));

  return () => {
    unsubscribe?.();
    unsubscribeInput?.();
    window.removeEventListener('keydown', onKey, true);
    debugStarts.dispose();
    options.dispose();
    openLayer('title', false);
    overlay.remove();
  };
}
