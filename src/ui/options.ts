import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import type { ProductVideoOption, VideoOptionsMount } from '@rusty-engine/video-options';
import { ACTION_CONTRACT, ACTION_INTENT } from './actions.js';
import { createCycler, type Cycler, type CyclerOption } from './cycler.js';
import { message } from './dom.js';
import { projectionValues, text, type Values } from './hud.js';
import { readProjectedUiScale } from './projection.js';
import { DEFAULT_SCALE_RANGE, type UiScaleRange } from './scale.js';

const SETTLE_MS = 1500;
const WORLD_GROUP = 'World';

export type OptionsTab = 'game' | 'video' | 'lighting' | 'controls';
export const OPTIONS_TABS: readonly OptionsTab[] = ['game', 'video', 'lighting', 'controls'];
const TAB_LABELS: Readonly<Record<OptionsTab, string>> = {
  game: 'Game',
  video: 'Video',
  lighting: 'Lighting',
  controls: 'Controls',
};

/** Product options placed in the Game tab (feel, view, interface); the rest live under Video -> World. */
const GAME_TAB_IDS = new Set(['uiscale', 'fieldofview', 'weathereffects']);
/** Engine video-options group legends shown under the Lighting tab instead of Video. */
const LIGHTING_GROUP_NAMES = new Set(['lighting', 'advanced']);

export interface GameOption {
  readonly id: string;
  readonly label: string;
  readonly min: number;
  readonly max: number;
  readonly step: number;
  readonly unit: string;
  readonly value: number;
  readonly description: string;
}

export interface OptionsView {
  show(): void;
  selectTab(tab: OptionsTab): void;
  stepTab(direction: -1 | 1): void;
  activeTab(): OptionsTab;
  dispose(): void;
}

interface ControlBinding {
  readonly action: string;
  readonly keyboard: string;
  readonly controller: string;
}

interface ControlSection {
  readonly heading: string;
  readonly rows: readonly ControlBinding[];
}

const CONTROL_SECTIONS: readonly ControlSection[] = [
  {
    heading: 'Movement & World',
    rows: [
      { action: 'Move / Look', keyboard: 'W A S D / Mouse', controller: 'Left / Right Stick' },
      { action: 'Jump / Climb', keyboard: 'Space / F', controller: 'A / D-Pad Left' },
      { action: 'Sprint / Crouch & Dive', keyboard: 'Shift / Ctrl', controller: 'LS / B' },
      { action: 'Use what you face', keyboard: 'E', controller: 'X' },
    ],
  },
  {
    heading: 'Hotbar & Combat',
    rows: [
      { action: 'Select Hotbar Slot', keyboard: '1–9 / Wheel', controller: 'LB / RB' },
      { action: 'Use Chosen Hotbar Slot', keyboard: 'R', controller: 'D-Pad Up' },
      { action: 'Strike / Dig (with Pickaxe)', keyboard: 'Left-Click / J', controller: 'RT' },
      { action: 'Aim Down Sights / Ready Weapon', keyboard: 'Right-Click / V', controller: 'LT' },
    ],
  },
  {
    heading: 'Menus & Command Radial',
    rows: [
      { action: 'Command Radial', keyboard: 'X / Middle-Click', controller: 'Y / Select' },
      { action: 'Pack / Character / Fieldcraft / Map', keyboard: 'I / U / K / M', controller: 'Command Radial' },
      { action: 'Step Menu Tabs', keyboard: '[ / ]', controller: 'LB / RB' },
      { action: 'Scroll Panel', keyboard: 'PgUp / PgDn', controller: 'LT / RT' },
      { action: 'Pause / Back', keyboard: 'Esc', controller: 'Start / B' },
    ],
  },
];

export function parseGameOptions(values: Values): GameOption[] {
  return (text(values, 'gameOptions') ?? '')
    .split(';')
    .filter((entry) => entry.length > 0)
    .map((entry) => {
      const [id = '', label = '', min = '0', max = '0', step = '1', unit = '', value = '0', description = ''] = entry.split('|');
      return { id, label, min: Number(min), max: Number(max), step: Number(step), unit, value: Number(value), description };
    });
}

export function partitionGameOptions(options: readonly GameOption[]): {
  readonly game: readonly GameOption[];
  readonly video: readonly GameOption[];
} {
  const game: GameOption[] = [];
  const video: GameOption[] = [];
  for (const option of options) {
    if (GAME_TAB_IDS.has(option.id)) game.push(option);
    else video.push(option);
  }
  return { game, video };
}

export function formatOptionValue(option: Pick<GameOption, 'id' | 'unit'>, value: number): string {
  if (option.id === 'uiscale' && value <= 0) return 'Auto';
  if (option.unit === '' || option.unit === '°' || option.unit === '%' || option.unit === '×') {
    return `${value}${option.unit}`;
  }
  return `${value} ${option.unit}`;
}

/**
 * Builds discrete Interface Scale choices from the C#-published scale bounds (`uiScaleRange`):
 * `Auto` (0) followed by every valid step from `minimum` to `maximum` (e.g. 50%..300% in 25% steps),
 * so an invalid value such as 25% is never offered.
 */
export function buildUiScaleOptions(range: UiScaleRange = DEFAULT_SCALE_RANGE): readonly CyclerOption[] {
  const stepPct = Math.max(1, Math.round(range.step * 100));
  const minPct = Math.max(stepPct, Math.round(range.minimum * 100));
  const maxPct = Math.max(minPct, Math.round(range.maximum * 100));
  const choices: CyclerOption[] = [{ id: '0', label: 'Auto' }];
  for (let pct = minPct; pct <= maxPct; pct += stepPct) {
    choices.push({ id: String(pct), label: `${pct}%` });
  }
  return choices;
}

export function videoGroupBelongsToTab(legendText: string, tab: OptionsTab): boolean {
  const normalized = legendText.trim().toLowerCase();
  if (tab === 'lighting') return LIGHTING_GROUP_NAMES.has(normalized);
  if (tab === 'video') return !LIGHTING_GROUP_NAMES.has(normalized);
  return false;
}

/**
 * Tabbed Options surface (`Game`, `Video`, `Lighting`, `Controls`), shared by Title and Pause menus.
 *
 * - **Game**: Interface scale (`Auto` at 0), field of view, and weather intensity — native Frontier Ledger rows.
 * - **Video**: Quality presets, Display, Quality, and World distance (`View distance`, `Ground cover`).
 * - **Lighting**: Ambient occlusion, volumetrics, reflections, ray tracing, and advanced renderer toggles.
 * - **Controls**: Clean Keyboard/Mouse and Controller reference table.
 *
 * One `@rusty-engine/video-options` mount serves both `Video` and `Lighting` so Engine presets and
 * persistence stay in sync without duplicate fetches; tabs filter its fieldsets cleanly.
 */
export function mountOptions(
  host: HTMLElement,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  status: HTMLElement,
  onTabChange?: () => void,
): OptionsView {
  const doc = host.ownerDocument;
  const holder = doc.createElement('div');
  holder.className = 'wy-options';
  host.append(holder);

  // Tab bar matching unified RPG Player Menu (.wy-screen-tabs)
  const tabBar = doc.createElement('div');
  tabBar.className = 'wy-screen-tabs wy-options-tabs';
  tabBar.setAttribute('role', 'tablist');
  tabBar.setAttribute('aria-label', 'Options sections');

  const tabButtons = {} as Record<OptionsTab, HTMLButtonElement>;
  const tabPanels = {} as Record<OptionsTab, HTMLElement>;

  for (const tab of OPTIONS_TABS) {
    const btn = doc.createElement('button');
    btn.type = 'button';
    btn.dataset.optionsTab = tab;
    btn.setAttribute('role', 'tab');
    btn.setAttribute('aria-selected', 'false');
    btn.textContent = TAB_LABELS[tab];
    btn.addEventListener('click', () => selectTab(tab));
    btn.addEventListener('focus', () => { if (currentTab !== tab) selectTab(tab); });
    tabBar.append(btn);
    tabButtons[tab] = btn;

    const panel = doc.createElement('div');
    panel.className = 'wy-options-panel';
    panel.dataset.optionsPanel = tab;
    panel.setAttribute('role', 'tabpanel');
    panel.hidden = true;
    tabPanels[tab] = panel;
  }

  tabBar.addEventListener('keydown', (event) => {
    if (event.code !== 'Home' && event.code !== 'End') return;
    event.preventDefault();
    const target = event.code === 'Home' ? OPTIONS_TABS[0]! : OPTIONS_TABS[OPTIONS_TABS.length - 1]!;
    selectTab(target);
    tabButtons[target].focus();
  });

  // Shared video-options mount host (visible on both 'video' and 'lighting' tabs with filtered fieldsets)
  const videoHost = doc.createElement('div');
  videoHost.className = 'wy-options-video-host';
  videoHost.hidden = true;

  // Game tab rows container
  const gameSection = doc.createElement('div');
  gameSection.className = 'wy-options-group wy-panel';
  tabPanels.game.append(gameSection);

  // Controls reference tab (static, clean keycap grid)
  const controlsStack = doc.createElement('div');
  controlsStack.className = 'wy-options-controls';
  for (const section of CONTROL_SECTIONS) {
    const card = doc.createElement('section');
    card.className = 'wy-panel wy-controls-card';
    const heading = doc.createElement('h3');
    heading.className = 'wy-section-label';
    heading.textContent = section.heading;
    const table = doc.createElement('div');
    table.className = 'wy-controls-list';
    for (const row of section.rows) {
      const line = doc.createElement('div');
      line.className = 'wy-controls-row';
      const label = doc.createElement('span');
      label.className = 'wy-controls-action';
      label.textContent = row.action;
      const kb = doc.createElement('kbd');
      kb.className = 'wy-controls-key';
      kb.textContent = row.keyboard;
      const pad = doc.createElement('span');
      pad.className = 'wy-controls-pad';
      pad.textContent = row.controller;
      line.append(label, kb, pad);
      table.append(line);
    }
    card.append(heading, table);
    controlsStack.append(card);
  }
  tabPanels.controls.append(controlsStack);

  holder.append(tabBar, tabPanels.game, videoHost, tabPanels.controls);

  let currentTab: OptionsTab = 'game';
  let published: GameOption[] = [];
  let projectedScale: { readonly chosen: number | null; readonly range: UiScaleRange } = { chosen: null, range: DEFAULT_SCALE_RANGE };
  let videoMount: VideoOptionsMount | null = null;
  let mounting = false;
  let disposed = false;
  const sent = new Map<string, number>();
  let settle: ReturnType<typeof setTimeout> | undefined;

  // Game tab live inputs map so slider drags aren't clobbered by projection updates
  const gameRowControls = new Map<string, { input: HTMLInputElement; out: HTMLOutputElement; option: GameOption }>();
  let scaleCycler: { cycler: Cycler; rangeSig: string } | null = null;

  const sendOption = (id: string, value: number): void => {
    const chosen = Math.round(value);
    sent.set(id, chosen);
    clearTimeout(settle);
    settle = setTimeout(() => { sent.clear(); syncAll(); }, SETTLE_MS);
    intents?.claim(ACTION_INTENT, {
      kind: 'product-payload',
      contract: ACTION_CONTRACT,
      data: { action: 'option', name: id, value: chosen },
    });
  };

  const renderGameTab = (options: readonly GameOption[]): void => {
    const sliderOptions = options.filter((o) => o.id !== 'uiscale');
    const scaleOption = options.find((o) => o.id === 'uiscale') ?? null;
    const rangeSig = `${projectedScale.range.minimum}:${projectedScale.range.maximum}:${projectedScale.range.step}`;
    const existingIds = new Set(sliderOptions.map((o) => o.id));
    const currentIds = new Set(gameRowControls.keys());
    const shapeChanged = existingIds.size !== currentIds.size
      || [...existingIds].some((id) => !currentIds.has(id))
      || (scaleCycler?.rangeSig ?? '') !== rangeSig;

    const currentScaleId = projectedScale.chosen === null
      ? '0'
      : String(Math.round(projectedScale.chosen * 100));

    if (shapeChanged) {
      gameRowControls.clear();
      scaleCycler = null;
      gameSection.replaceChildren();
      if (sliderOptions.length === 0 && scaleOption === null) {
        const empty = doc.createElement('p');
        empty.className = 'wy-form-note';
        empty.textContent = 'Game options will appear once the session connects.';
        gameSection.append(empty);
        return;
      }
      for (const option of sliderOptions) {
        const row = doc.createElement('div');
        row.className = 'wy-option-row';
        row.dataset.option = option.id;

        const inputId = `wy-game-opt-${option.id}`;
        const label = doc.createElement('label');
        label.className = 'wy-option-label';
        label.htmlFor = inputId;
        label.textContent = option.label;

        const control = doc.createElement('div');
        control.className = 'wy-option-control';

        const input = doc.createElement('input');
        input.id = inputId;
        input.type = 'range';
        input.min = String(option.min);
        input.max = String(option.max);
        input.step = String(option.step);
        input.value = String(option.value);

        const out = doc.createElement('output');
        out.className = 'wy-option-value';
        out.setAttribute('for', inputId);
        out.textContent = formatOptionValue(option, option.value);

        input.addEventListener('input', () => {
          const entry = gameRowControls.get(option.id);
          if (entry) entry.out.textContent = formatOptionValue(entry.option, Number(input.value));
        });
        input.addEventListener('change', () => {
          sendOption(option.id, Number(input.value));
        });

        control.append(input, out);

        const desc = doc.createElement('p');
        desc.className = 'wy-option-desc';
        desc.textContent = option.description;

        row.append(label, control, desc);
        gameSection.append(row);
        gameRowControls.set(option.id, { input, out, option });
      }

      // Interface scale driven strictly by C#'s structured uiScale + uiScaleRange (Auto or 50%..300% step 25%).
      const scaleRow = doc.createElement('div');
      scaleRow.className = 'wy-option-row';
      scaleRow.dataset.option = 'uiscale';
      const scaleLabel = doc.createElement('span');
      scaleLabel.className = 'wy-option-label';
      scaleLabel.textContent = scaleOption?.label ?? 'Interface scale';
      const choices = buildUiScaleOptions(projectedScale.range);
      const cycler = createCycler(scaleLabel.textContent, choices, currentScaleId, (id) => {
        sendOption('uiscale', Number(id));
      });
      const scaleDesc = doc.createElement('p');
      scaleDesc.className = 'wy-option-desc';
      scaleDesc.textContent = scaleOption?.description
        ?? 'Scale of the game HUD and menus. Auto fits your window (100% at 1080p, 200% at 4K); fixed steps run from 50% to 300%.';
      scaleRow.append(scaleLabel, cycler.element, scaleDesc);
      gameSection.append(scaleRow);
      scaleCycler = { cycler, rangeSig };
      return;
    }

    for (const option of sliderOptions) {
      const entry = gameRowControls.get(option.id);
      if (!entry) continue;
      entry.option = option;
      entry.input.min = String(option.min);
      entry.input.max = String(option.max);
      entry.input.step = String(option.step);
      if (doc.activeElement !== entry.input) {
        entry.input.value = String(option.value);
        entry.out.textContent = formatOptionValue(option, option.value);
      }
    }
    scaleCycler?.cycler.set(currentScaleId);
  };

  const videoProductOptions = (): ProductVideoOption[] => partitionGameOptions(published).video.map((option) => ({
    id: option.id,
    label: option.label,
    group: WORLD_GROUP,
    description: option.description,
    kind: 'range',
    min: option.min,
    max: option.max,
    step: option.step,
    unit: option.unit,
    value: option.value,
    onChange: (value) => {
      if (typeof value !== 'number') return;
      sendOption(option.id, value);
    },
  }));

  const syncVideoTabGroups = (): void => {
    const root = videoHost.querySelector('.rusty-video-options');
    if (!root) return;
    const presets = root.querySelector<HTMLElement>('.rusty-video-options__presets');
    if (presets) presets.hidden = currentTab !== 'video';

    const groups = Array.from(root.querySelectorAll<HTMLFieldSetElement>('fieldset.rusty-video-options__group'));
    for (const group of groups) {
      const legend = group.querySelector('legend')?.textContent ?? '';
      group.hidden = !videoGroupBelongsToTab(legend, currentTab);
    }
  };

  const observer = new MutationObserver(() => {
    if (currentTab === 'video' || currentTab === 'lighting') syncVideoTabGroups();
  });

  const ensureVideoMounted = (): void => {
    if (videoMount !== null || mounting) {
      syncVideoTabGroups();
      return;
    }
    mounting = true;
    status.hidden = true;
    void import('@rusty-engine/video-options').then(async ({ mountVideoOptions }) => {
      const mounted = await mountVideoOptions(videoHost, { title: '', productOptions: videoProductOptions() });
      if (disposed) { mounted.dispose(); return; }
      videoMount = mounted;
      observer.observe(videoHost, { childList: true, subtree: true });
      syncVideoTabGroups();
      onTabChange?.();
    }).catch((error: unknown) => {
      if (disposed) return;
      status.textContent = message(error, 'Video options could not be loaded.');
      status.hidden = false;
    }).finally(() => { mounting = false; });
  };

  const syncVisibility = (): void => {
    for (const tab of OPTIONS_TABS) {
      const active = tab === currentTab;
      tabButtons[tab].setAttribute('aria-selected', String(active));
      tabButtons[tab].tabIndex = active ? 0 : -1;
    }
    tabPanels.game.hidden = currentTab !== 'game';
    tabPanels.controls.hidden = currentTab !== 'controls';
    const showVideo = currentTab === 'video' || currentTab === 'lighting';
    videoHost.hidden = !showVideo;
    if (showVideo) {
      ensureVideoMounted();
      syncVideoTabGroups();
    }
  };

  const selectTab = (tab: OptionsTab): void => {
    const changed = tab !== currentTab;
    currentTab = tab;
    syncVisibility();
    if (changed) onTabChange?.();
  };

  const stepTab = (direction: -1 | 1): void => {
    const index = OPTIONS_TABS.indexOf(currentTab);
    const next = OPTIONS_TABS[(index + direction + OPTIONS_TABS.length) % OPTIONS_TABS.length]!;
    selectTab(next);
    tabButtons[next].focus();
  };

  const syncAll = (): void => {
    const { game } = partitionGameOptions(published);
    renderGameTab(game);
    videoMount?.setProductOptions(videoProductOptions());
    syncVideoTabGroups();
  };

  const read = (values: Values | null): void => {
    if (values === null) return;
    const next = parseGameOptions(values);
    const nextScale = readProjectedUiScale(values);
    const scaleChanged = nextScale !== null
      && (nextScale.chosen !== projectedScale.chosen
        || nextScale.range.minimum !== projectedScale.range.minimum
        || nextScale.range.maximum !== projectedScale.range.maximum
        || nextScale.range.step !== projectedScale.range.step);
    if (nextScale !== null) projectedScale = nextScale;
    const optsChanged = JSON.stringify(next) !== JSON.stringify(published);
    if (!optsChanged && !scaleChanged) return;
    published = next;
    if (next.some((option) => sent.has(option.id) && sent.get(option.id) !== option.value)) return;
    sent.clear();
    clearTimeout(settle);
    syncAll();
  };

  if (projection !== undefined) read(projectionValues(projection.current()));
  const unsubscribe = projection?.subscribe((envelope) => read(projectionValues(envelope))) ?? ((): void => {});
  syncVisibility();

  return Object.freeze({
    show: () => {
      syncVisibility();
      if (currentTab === 'video' || currentTab === 'lighting') {
        if (videoMount) void videoMount.refresh();
        else ensureVideoMounted();
      }
      onTabChange?.();
    },
    selectTab,
    stepTab,
    activeTab: () => currentTab,
    dispose: () => {
      disposed = true;
      clearTimeout(settle);
      observer.disconnect();
      unsubscribe();
      videoMount?.dispose();
      holder.remove();
    },
  });
}
