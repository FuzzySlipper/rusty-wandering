import { createLiveDebugHttpTransport } from '@rusty-engine/live-debug';
import type { RustyApplicationUiInputPort, RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { button, element, isolateEvents } from './dom.js';
import { number, projectionValues, text, type Values } from './hud.js';
import { layers, open as openLayer } from './layers.js';
import { mountOptions } from './options.js';
import { WORLD_CONTRACT, WORLD_INTENT } from './world.js';

const ESCAPE_KEY = 'Escape';
const MENU_PLAY = 'menu-play';
const DEBUG_START = 'debug-start';
const START_BUTTON = 'button-9';

const WORLD_SIZES = [[4096, '4 km'], [8192, '8 km'], [16384, '16 km'], [551000, '551 km continent (experimental)']] as const;
const DEFAULT_SEED = '12345';
const DEFAULT_SIZE = 8192;
const QUIT_HERE = 'Close the browser tab to quit; the world saves as you play.';

const HOUR_CHOICES = [['', 'Preset default'], ['6', '06:00 (Dawn)'], ['10', '10:00 (Mid-morning)'], ['18.5', '18:30 (Evening)'], ['22.5', '22:30 (Night)']] as const;
const WEATHER_CHOICES = [['', 'Preset default'], ['auto', 'Auto'], ['clear', 'Clear'], ['light-rain', 'Light rain'], ['heavy-rain', 'Heavy rain'], ['storm', 'Storm'], ['cold', 'Cold']] as const;
const SPEED_CHOICES = [['', 'Preset default'], ['1', '1×'], ['10', '10×'], ['30', '30×']] as const;
const SCHEMATIC_CHOICES = [['', 'Preset default'], ['on', 'On'], ['off', 'Off']] as const;

const PANEL = 'pointer-events:auto;background:rgb(20 24 27 / 96%);color:#eee7d5;padding:1.2rem 1.3rem;border:1px solid #84775c;border-radius:.45rem;'
  + 'box-shadow:0 .7rem 2.4rem rgb(0 0 0 / 60%);max-height:88vh;overflow:auto;box-sizing:border-box;';
const ENTRY = 'display:block;width:100%;margin:.42rem 0;padding:.62rem .85rem;font:600 1rem/1.2 system-ui,sans-serif;text-align:center;cursor:pointer;';
const UNOFFERED = 'background:transparent;color:#a99f88;border:1px dashed #84775c;border-radius:.2rem;cursor:not-allowed;';
const PRESET_BTN = 'display:block;width:100%;margin:.35rem 0;padding:.55rem .7rem;text-align:left;cursor:pointer;'
  + 'background:rgb(32 37 41 / 92%);color:#eee7d5;border:1px solid #6e634c;border-radius:.3rem;font:inherit;';
const FIELD_SELECT = 'width:100%;margin-top:.2rem;padding:.25rem .35rem;background:#14181b;color:#eee7d5;border:1px solid #6e634c;border-radius:.2rem;font:inherit;';

type TitlePage = 'main' | 'debug' | 'world' | 'options';

/** One declarative Debug Start preset published by C# `StartupMenu` (`menuDebugStarts`). */
interface DebugStartPresetView {
  readonly id: string;
  readonly label: string;
  readonly group: string;
  readonly description: string;
  readonly camera: string;
  readonly defaultOverlays: readonly string[];
  readonly defaultTimeScale: number;
  readonly defaultHour: number | null;
  readonly defaultWeather: string;
  readonly defaultSchematic: boolean;
}

/** One registered overlay layer published by C# `DebugOverlayHost` (`menuOverlayLayers`). */
interface OverlayLayerView {
  readonly name: string;
  readonly group: string;
  readonly description: string;
  readonly on: boolean;
}

/**
 * Thin DOM-only startup Title Screen (#11669): renders Continue/Play, New World, C#-declared Debug Starts
 * (plus pre-launch hour/weather/speed/schematic/overlay overrides), Options, Developer tools, and Quit.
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

  const liveDebug = createLiveDebugHttpTransport();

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

  // --- Debug Starts page ---
  const debugPage = element('div', '');
  const optsBox = element('div', 'padding:.55rem .65rem;margin-bottom:.7rem;background:rgb(12 15 18 / 78%);border:1px solid rgb(132 119 92 / 55%);border-radius:.3rem;font-size:.82rem;');
  optsBox.append(element('div', 'font-weight:700;font-size:.74rem;letter-spacing:.05em;text-transform:uppercase;color:#d6c5a0;margin-bottom:.4rem;', 'Pre-launch debug options'));

  const grid = element('div', 'display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:.45rem .6rem;');
  const makeSelect = (label: string, choices: readonly (readonly [string, string])[]): HTMLSelectElement => {
    const wrap = element('label', 'display:block;font-size:.78rem;opacity:.92;', label);
    const select = element('select', FIELD_SELECT);
    for (const [value, textLabel] of choices) {
      const opt = element('option', '', textLabel);
      opt.value = value;
      select.append(opt);
    }
    wrap.append(select);
    grid.append(wrap);
    return select;
  };
  const hourSelect = makeSelect('Start hour', HOUR_CHOICES);
  const weatherSelect = makeSelect('Weather override', WEATHER_CHOICES);
  const speedSelect = makeSelect('Initial speed', SPEED_CHOICES);
  const schematicSelect = makeSelect('Schematic mode', SCHEMATIC_CHOICES);
  optsBox.append(grid);

  const customOverlaysToggle = document.createElement('input');
  customOverlaysToggle.type = 'checkbox';
  const customOverlaysLabel = element('label', 'display:inline-flex;align-items:center;gap:.3rem;margin-top:.55rem;cursor:pointer;font-size:.78rem;');
  customOverlaysLabel.append(customOverlaysToggle, 'Override preset overlay layers');
  const overlayChecks = element('div', 'display:flex;flex-wrap:wrap;gap:.35rem .65rem;margin-top:.35rem;');
  overlayChecks.hidden = true;
  customOverlaysToggle.addEventListener('change', () => {
    overlayChecks.hidden = !customOverlaysToggle.checked;
  });
  optsBox.append(customOverlaysLabel, overlayChecks);

  const presetList = element('div', '');
  debugPage.append(optsBox, presetList, makeBack());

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
  let lastPresetsRaw = '';
  let lastOverlaysRaw = '';
  let lastMessage = '';
  const overlayBoxes = new Map<string, HTMLInputElement>();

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

  const launchPreset = (preset: DebugStartPresetView): void => {
    const payload: Record<string, string | number | boolean> = { action: DEBUG_START, preset: preset.id };
    if (hourSelect.value !== '') payload['hour'] = Number(hourSelect.value);
    if (weatherSelect.value !== '') payload['weather'] = weatherSelect.value;
    if (speedSelect.value !== '') payload['scale'] = Number(speedSelect.value);
    if (schematicSelect.value !== '') payload['schematic'] = schematicSelect.value === 'on';

    let hasOverlays = preset.defaultOverlays.length > 0;
    if (customOverlaysToggle.checked) {
      const picked = [...overlayBoxes.entries()].filter(([, box]) => box.checked).map(([name]) => name);
      payload['overlays'] = picked.length > 0 ? picked.join(',') : 'none';
      hasOverlays = picked.length > 0;
    }

    claim(payload);
    if (hasOverlays) {
      void liveDebug.execute('engine.inspect.overlay show').catch(() => {});
    }
  };

  const renderPresets = (raw: string): void => {
    let presets: readonly DebugStartPresetView[] = [];
    try {
      const parsed = JSON.parse(raw) as { presets?: readonly DebugStartPresetView[] };
      presets = parsed.presets ?? [];
    } catch {
      presetList.replaceChildren(element('p', 'margin:0;opacity:.75;', 'No debug start presets published.'));
      return;
    }

    const grouped = new Map<string, DebugStartPresetView[]>();
    for (const preset of presets) {
      const list = grouped.get(preset.group) ?? [];
      list.push(preset);
      grouped.set(preset.group, list);
    }

    presetList.replaceChildren();
    for (const [group, items] of grouped) {
      presetList.append(element('h3', 'margin:.55rem 0 .25rem;font-size:.75rem;letter-spacing:.05em;text-transform:uppercase;color:#d6c5a0;', group));
      for (const preset of items) {
        const card = button('');
        card.style.cssText = PRESET_BTN;
        const badges: string[] = [preset.camera === 'overhead' ? 'Overhead' : 'First-person'];
        if (preset.defaultHour !== null) {
          const hh = Math.floor(preset.defaultHour);
          const mm = Math.round((preset.defaultHour - hh) * 60);
          badges.push(`${String(hh).padStart(2, '0')}:${String(mm).padStart(2, '0')}`);
        }
        if (preset.defaultTimeScale !== 1) badges.push(`${preset.defaultTimeScale}×`);
        if (preset.defaultOverlays.length > 0) badges.push(preset.defaultOverlays.join(', '));
        card.append(
          element('div', 'font-weight:700;font-size:.92rem;', preset.label),
          element('div', 'font-size:.78rem;opacity:.82;margin-top:.12rem;', preset.description),
          element('div', 'font-size:.72rem;color:#c9b486;margin-top:.2rem;', badges.join(' · ')),
        );
        card.addEventListener('click', () => launchPreset(preset));
        presetList.append(card);
      }
    }
  };

  const renderOverlayLayers = (raw: string): void => {
    let sets: readonly OverlayLayerView[] = [];
    try {
      const parsed = JSON.parse(raw) as { sets?: readonly OverlayLayerView[] };
      sets = parsed.sets ?? [];
    } catch {
      return;
    }

    const prevChecked = new Set<string>([...overlayBoxes.entries()].filter(([, box]) => box.checked).map(([name]) => name));
    overlayBoxes.clear();
    overlayChecks.replaceChildren();
    if (sets.length === 0) {
      overlayChecks.append(element('span', 'opacity:.7;font-size:.75rem;', 'Overlay layers appear once the world is built.'));
      return;
    }

    for (const entry of sets) {
      const box = document.createElement('input');
      box.type = 'checkbox';
      box.checked = prevChecked.has(entry.name);
      overlayBoxes.set(entry.name, box);
      const label = element('label', 'display:inline-flex;align-items:center;gap:.22rem;cursor:pointer;font-size:.76rem;');
      label.title = entry.description;
      label.append(box, entry.name);
      overlayChecks.append(label);
    }
  };

  const render = (values: Values | null): void => {
    if (values === null) return;
    const nowTitle = number(values, 'menuTitle') === 1;
    const hasWorld = number(values, 'menuHasWorld') === 1;
    const canQuit = number(values, 'menuQuit') === 1;

    playBtn.textContent = hasWorld ? 'Continue' : 'Play';
    quitBtn.disabled = !canQuit;
    quitBtn.title = canQuit ? '' : QUIT_HERE;
    quitBtn.style.cssText = ENTRY + (canQuit ? '' : UNOFFERED);

    const presetsRaw = text(values, 'menuDebugStarts') ?? '';
    if (presetsRaw !== '' && presetsRaw !== lastPresetsRaw) {
      lastPresetsRaw = presetsRaw;
      renderPresets(presetsRaw);
    }

    const overlaysRaw = text(values, 'menuOverlayLayers') ?? '';
    if (overlaysRaw !== '' && overlaysRaw !== lastOverlaysRaw) {
      lastOverlaysRaw = overlaysRaw;
      renderOverlayLayers(overlaysRaw);
    }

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
    options.dispose();
    openLayer('title', false);
    overlay.remove();
  };
}
