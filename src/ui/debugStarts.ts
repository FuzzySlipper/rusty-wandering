import { createLiveDebugHttpTransport } from '@rusty-engine/live-debug';
import { button } from './dom.js';
import { text, type Values } from './hud.js';

const DEBUG_START = 'debug-start';
const DEBUG_ROOM_LEAVE = 'debug-room-leave';
const DEBUG_ROOM_RESET = 'debug-room-reset';

const HOUR_CHOICES = [['', 'Preset default'], ['6', '06:00 (Dawn)'], ['10', '10:00 (Mid-morning)'], ['18.5', '18:30 (Evening)'], ['22.5', '22:30 (Night)']] as const;
const WEATHER_CHOICES = [['', 'Preset default'], ['auto', 'Auto'], ['clear', 'Clear'], ['light-rain', 'Light rain'], ['heavy-rain', 'Heavy rain'], ['storm', 'Storm'], ['cold', 'Cold']] as const;
const SPEED_CHOICES = [['', 'Preset default'], ['1', '1×'], ['10', '10×'], ['30', '30×']] as const;
const SCHEMATIC_CHOICES = [['', 'Preset default'], ['on', 'On'], ['off', 'Off']] as const;

export interface DebugStartPresetView {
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

interface OverlayLayerView {
  readonly name: string;
  readonly group: string;
  readonly description: string;
  readonly on: boolean;
}

export interface DebugStartsPanel {
  render(values: Values): void;
  dispose(): void;
}

/**
 * Shared diagnostic Debug Starts / Debug Rooms launcher hosted inside the diagnostic disclosure
 * of the Pause Menu and Title Screen. Renders whatever C# publishes in `menuDebugStarts` and
 * `menuOverlayLayers` with zero hardcoded preset IDs or inline visual styling.
 */
export function mountDebugStarts(
  host: HTMLElement,
  claim: (data: Readonly<Record<string, string | number | boolean>>) => void,
): DebugStartsPanel {
  const doc = host.ownerDocument;
  const liveDebug = createLiveDebugHttpTransport();

  const el = <K extends keyof HTMLElementTagNameMap>(tag: K, className = '', content = ''): HTMLElementTagNameMap[K] => {
    const node = doc.createElement(tag);
    if (className) node.className = className;
    if (content) node.textContent = content;
    return node;
  };

  const activeRoomBar = el('div', 'wy-debug-room-bar');
  activeRoomBar.hidden = true;
  const activeRoomLabel = el('div', 'wy-debug-room-label');
  const activeRoomButtons = el('div', 'wy-debug-room-actions');
  const resetRoomBtn = button('Reset room');
  resetRoomBtn.className = 'wy-dev-btn';
  resetRoomBtn.addEventListener('click', () => claim({ action: DEBUG_ROOM_RESET }));
  const leaveRoomBtn = button('Return to overworld');
  leaveRoomBtn.className = 'wy-dev-btn';
  leaveRoomBtn.addEventListener('click', () => claim({ action: DEBUG_ROOM_LEAVE }));
  activeRoomButtons.append(resetRoomBtn, leaveRoomBtn);
  activeRoomBar.append(activeRoomLabel, activeRoomButtons);

  const optsBox = el('div', 'wy-debug-opts wy-panel');
  optsBox.append(el('div', 'wy-section-label', 'Pre-launch debug options'));

  const grid = el('div', 'wy-debug-grid');
  const makeSelect = (labelText: string, choices: readonly (readonly [string, string])[]): HTMLSelectElement => {
    const wrap = el('label', 'wy-field');
    wrap.append(el('span', 'wy-field-label', labelText));
    const select = doc.createElement('select');
    for (const [value, textLabel] of choices) {
      const opt = doc.createElement('option');
      opt.value = value;
      opt.textContent = textLabel;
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

  const customOverlaysToggle = doc.createElement('input');
  customOverlaysToggle.type = 'checkbox';
  const customOverlaysLabel = el('label', 'wy-debug-check-label');
  customOverlaysLabel.append(customOverlaysToggle, 'Override preset overlay layers');
  const overlayChecks = el('div', 'wy-debug-overlays');
  overlayChecks.hidden = true;
  customOverlaysToggle.addEventListener('change', () => {
    overlayChecks.hidden = !customOverlaysToggle.checked;
  });
  optsBox.append(customOverlaysLabel, overlayChecks);

  const presetList = el('div', 'wy-debug-presets');
  host.append(activeRoomBar, optsBox, presetList);

  let lastPresetsRaw = '';
  let lastOverlaysRaw = '';
  const overlayBoxes = new Map<string, HTMLInputElement>();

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
      presetList.replaceChildren(el('p', 'wy-form-note', 'No debug start presets published.'));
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
      presetList.append(el('h3', 'wy-section-label', group));
      for (const preset of items) {
        const card = button('');
        card.className = 'wy-debug-preset-card';
        const badges: string[] = [preset.camera === 'overhead' ? 'Overhead' : 'First-person'];
        if (preset.defaultHour !== null) {
          const hh = Math.floor(preset.defaultHour);
          const mm = Math.round((preset.defaultHour - hh) * 60);
          badges.push(`${String(hh).padStart(2, '0')}:${String(mm).padStart(2, '0')}`);
        }
        if (preset.defaultTimeScale !== 1) badges.push(`${preset.defaultTimeScale}×`);
        if (preset.defaultOverlays.length > 0) badges.push(preset.defaultOverlays.join(', '));
        card.append(
          el('div', 'wy-debug-preset-title', preset.label),
          el('div', 'wy-debug-preset-desc', preset.description),
          el('div', 'wy-debug-preset-meta', badges.join(' · ')),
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
      overlayChecks.append(el('span', 'wy-form-note', 'Overlay layers appear once the world is built.'));
      return;
    }

    for (const entry of sets) {
      const box = doc.createElement('input');
      box.type = 'checkbox';
      box.checked = prevChecked.has(entry.name);
      overlayBoxes.set(entry.name, box);
      const label = el('label', 'wy-debug-check-label');
      if (entry.description) label.dataset.tooltip = entry.description;
      label.append(box, entry.name);
      overlayChecks.append(label);
    }
  };

  return {
    render(values: Values): void {
      const activeRoom = text(values, 'menuDebugRoom') ?? '';
      activeRoomBar.hidden = activeRoom.length === 0;
      if (activeRoom.length > 0) {
        activeRoomLabel.textContent = `Active debug room: ${activeRoom}`;
      }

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
    },
    dispose(): void {
      activeRoomBar.remove();
      optsBox.remove();
      presetList.remove();
    },
  };
}
