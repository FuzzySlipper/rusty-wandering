import { createLiveDebugHttpTransport } from '@rusty-engine/live-debug';
import { button, element } from './dom.js';
import { text, type Values } from './hud.js';

const DEBUG_START = 'debug-start';
const DEBUG_ROOM_LEAVE = 'debug-room-leave';
const DEBUG_ROOM_RESET = 'debug-room-reset';

const HOUR_CHOICES = [['', 'Preset default'], ['6', '06:00 (Dawn)'], ['10', '10:00 (Mid-morning)'], ['18.5', '18:30 (Evening)'], ['22.5', '22:30 (Night)']] as const;
const WEATHER_CHOICES = [['', 'Preset default'], ['auto', 'Auto'], ['clear', 'Clear'], ['light-rain', 'Light rain'], ['heavy-rain', 'Heavy rain'], ['storm', 'Storm'], ['cold', 'Cold']] as const;
const SPEED_CHOICES = [['', 'Preset default'], ['1', '1×'], ['10', '10×'], ['30', '30×']] as const;
const SCHEMATIC_CHOICES = [['', 'Preset default'], ['on', 'On'], ['off', 'Off']] as const;

const PRESET_BTN = 'display:block;width:100%;margin:.35rem 0;padding:.55rem .7rem;text-align:left;cursor:pointer;'
  + 'background:rgb(32 37 41 / 92%);color:#eee7d5;border:1px solid #6e634c;border-radius:.3rem;font:inherit;';
const ROOM_BTN = 'padding:.38rem .65rem;cursor:pointer;background:rgb(42 52 58 / 95%);color:#eee7d5;border:1px solid #7d96a4;border-radius:.25rem;font:600 .8rem/1.2 system-ui,sans-serif;';
const FIELD_SELECT = 'width:100%;margin-top:.2rem;padding:.25rem .35rem;background:#14181b;color:#eee7d5;border:1px solid #6e634c;border-radius:.2rem;font:inherit;';

/** One declarative Debug Start preset published by C# `StartupMenu` (`menuDebugStarts`). */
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

/** One registered overlay layer published by C# `DebugOverlayHost` (`menuOverlayLayers`). */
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
 * Shared thin DOM-only Debug Scenarios / Debug Rooms launcher used by both the startup Title Screen
 * and the in-game Pause Menu. Renders whatever C# publishes in `menuDebugStarts` and `menuOverlayLayers`
 * with zero hardcoded preset IDs or gameplay state.
 */
export function mountDebugStarts(
  host: HTMLElement,
  claim: (data: Readonly<Record<string, string | number | boolean>>) => void,
): DebugStartsPanel {
  const liveDebug = createLiveDebugHttpTransport();

  // Active debug room quick bar (only shown while inside a debug room).
  const activeRoomBar = element('div', 'display:none;margin-bottom:.65rem;padding:.55rem .65rem;background:rgb(22 34 40 / 92%);border:1px solid #6fa3bd;border-radius:.3rem;font-size:.82rem;');
  const activeRoomLabel = element('div', 'font-weight:700;margin-bottom:.4rem;color:#c7e7f7;');
  const activeRoomButtons = element('div', 'display:flex;gap:.45rem;flex-wrap:wrap;');
  const resetRoomBtn = button('Reset room');
  resetRoomBtn.style.cssText = ROOM_BTN;
  resetRoomBtn.addEventListener('click', () => claim({ action: DEBUG_ROOM_RESET }));
  const leaveRoomBtn = button('Return to overworld');
  leaveRoomBtn.style.cssText = ROOM_BTN;
  leaveRoomBtn.addEventListener('click', () => claim({ action: DEBUG_ROOM_LEAVE }));
  activeRoomButtons.append(resetRoomBtn, leaveRoomBtn);
  activeRoomBar.append(activeRoomLabel, activeRoomButtons);

  // Pre-launch debug options box.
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

  return {
    render(values: Values): void {
      const activeRoom = text(values, 'menuDebugRoom') ?? '';
      activeRoomBar.style.display = activeRoom.length > 0 ? 'block' : 'none';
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
