import type { LiveDebugTransport } from '@rusty-engine/live-debug';
import { button, element } from './dom.js';

/** One overlay layer reported by `debug.overlays` (auto-discovered from C# `DebugOverlayHost`). */
interface OverlayDescriptor {
  readonly name: string;
  readonly group: string;
  readonly description: string;
  readonly on: boolean;
}

/** One resident row parsed from `craft.people.live all` for Follow / Inspect pickers. */
interface ResidentOption {
  readonly hex: string;
  readonly label: string;
}

const POLL_MS = 1500;
const FIVE_GAME_MINUTES_PLAY_SECONDS = '4.167';
const COLLISION_RADIUS_METRES = 16;

const SECTION_CSS = 'margin:.45rem 0 0;padding-top:.4rem;border-top:1px solid rgb(200 107 216 / 28%);';
const HEADING_CSS = 'margin:0 0 .25rem;font-size:.7rem;font-weight:700;letter-spacing:.05em;text-transform:uppercase;color:#e7a6f2;';
const ROW_CSS = 'display:flex;flex-wrap:wrap;gap:.25rem;align-items:center;margin:.2rem 0;';
const BTN_CSS = 'padding:.18rem .42rem;font:inherit;cursor:pointer;background:rgb(54 26 66 / 88%);color:#f0e2f4;border:1px solid #8a4b99;border-radius:.2rem;';
const PRE_CSS = 'margin:.25rem 0 0;padding:.3rem .4rem;background:rgb(14 6 18 / 80%);border:1px solid rgb(200 107 216 / 25%);'
  + 'font-size:.7rem;line-height:1.35;white-space:pre-wrap;word-break:break-word;max-height:11rem;overflow:auto;';

const SPEED_PRESETS = [
  ['Pause', '0'],
  ['1×', '1'],
  ['5×', '5'],
  ['15×', '15'],
  ['30×', '30'],
  ['60×', '60'],
] as const;

const HOUR_PRESETS = [
  ['06:00', '6'],
  ['10:00', '10'],
  ['18:30', '18.5'],
  ['22:30', '22.5'],
] as const;

const WEATHER_PRESETS = [
  ['Auto', 'auto'],
  ['Clear', 'clear'],
  ['Light rain', 'light-rain'],
  ['Heavy rain', 'heavy-rain'],
  ['Storm', 'storm'],
  ['Cold', 'cold'],
] as const;

/**
 * Diagnostic `Observe` panel inside the Developer Shell (#11668): pure DOM controls over the existing
 * `LiveDebugTransport` (`debug.observe.*`, `debug.time.*`, `debug.weather.override`, `debug.overlays`,
 * `craft.world.hour`, `craft.people.live`, `craft.people.inspect`, and `engine.inspect.overlay`).
 * Holds zero gameplay state; overlay layers are auto-discovered from `debug.overlays` so adding new
 * C# `IDebugOverlayLayer` instances requires zero TypeScript edits.
 */
export function mountObservePanel(host: HTMLElement, transport: LiveDebugTransport): () => void {
  let disposed = false;

  const status = element('pre', PRE_CSS, 'Connecting to live-debug…');
  const summary = element('pre', PRE_CSS, 'active=none');
  const selectedReadout = element('pre', PRE_CSS, 'selected=none');

  const run = async (...commands: readonly string[]): Promise<string | null> => {
    let last: string | null = null;
    for (const command of commands) {
      try {
        const result = await transport.execute(command);
        if (!result.succeeded) {
          if (!disposed) status.textContent = `${command}: ${result.message}`;
          return null;
        }
        last = result.message;
      } catch (error: unknown) {
        if (!disposed) status.textContent = `${command}: ${error instanceof Error ? error.message : String(error)}`;
        return null;
      }
    }
    return last;
  };

  const makeSection = (title: string): HTMLElement => {
    const block = element('section', SECTION_CSS);
    block.append(element('h3', HEADING_CSS, title));
    host.append(block);
    return block;
  };

  const makeButton = (parent: HTMLElement, label: string, onClick: () => void, title = ''): HTMLButtonElement => {
    const control = button(label);
    control.style.cssText = BTN_CSS;
    if (title.length > 0) control.title = title;
    control.addEventListener('click', onClick);
    parent.append(control);
    return control;
  };

  // --- View & Follow ---
  const viewSection = makeSection('Camera & View');
  const viewRow = element('div', ROW_CSS);
  makeButton(viewRow, 'First-person', () => void run('debug.observe.mode off').then((msg) => { if (msg !== null && !disposed) status.textContent = msg; }));
  makeButton(viewRow, 'Overhead town', () => void run('debug.observe.town').then((msg) => { if (msg !== null && !disposed) status.textContent = msg; }),
    'Snap 60–90 m above the currently stood town while keeping the player anchored below');
  makeButton(viewRow, 'Free-fly', () => void run('debug.observe.mode free').then((msg) => { if (msg !== null && !disposed) status.textContent = msg; }));

  const schematicToggle = document.createElement('input');
  schematicToggle.type = 'checkbox';
  schematicToggle.addEventListener('change', () => {
    const target = schematicToggle.checked ? 'on' : 'off';
    void run(`debug.observe.schematic ${target}`).then((msg) => {
      if (disposed) return;
      if (msg === null) schematicToggle.checked = !schematicToggle.checked;
      else status.textContent = msg;
    });
  });
  const schematicLabel = element('label', 'display:inline-flex;align-items:center;gap:.25rem;cursor:pointer;margin-left:.25rem;');
  schematicLabel.append(schematicToggle, 'Schematic');
  viewRow.append(schematicLabel);
  viewSection.append(viewRow);

  const followRow = element('div', ROW_CSS);
  const residentPicker = element('select', 'flex:1;min-width:9rem;font:inherit;background:#190c20;color:#f0e2f4;border:1px solid #8a4b99;border-radius:.2rem;padding:.15rem;');
  residentPicker.setAttribute('aria-label', 'Active town resident');
  residentPicker.addEventListener('change', () => {
    void refreshSelectedResident(residentPicker.value);
  });
  followRow.append(residentPicker);
  makeButton(followRow, 'Follow', () => {
    if (residentPicker.value === '') return;
    void run(`debug.observe.follow ${residentPicker.value}`).then((msg) => {
      if (msg !== null && !disposed) {
        status.textContent = msg;
        void refreshSelectedResident(residentPicker.value);
      }
    });
  });
  makeButton(followRow, 'Inspect', () => {
    if (residentPicker.value === '') return;
    void run(`craft.people.inspect ${residentPicker.value}`).then((msg) => {
      if (msg !== null && !disposed) {
        status.textContent = msg;
        applySelectedInspect(msg);
      }
    });
  });
  viewSection.append(followRow, selectedReadout);

  // --- Clock & Weather ---
  const clockSection = makeSection('Time & Weather');
  const speedRow = element('div', ROW_CSS);
  for (const [label, scale] of SPEED_PRESETS) {
    makeButton(speedRow, label, () => void run(`debug.time.scale ${scale}`).then((msg) => { if (msg !== null && !disposed) status.textContent = msg; }));
  }
  makeButton(speedRow, '+5m', () => void run(`debug.time.step ${FIVE_GAME_MINUTES_PLAY_SECONDS}`).then((msg) => {
    if (msg !== null && !disposed) { status.textContent = msg; void refreshReadouts(); }
  }), 'Advance 5 in-game minutes in bounded live walking sub-steps');
  clockSection.append(speedRow);

  const hourRow = element('div', ROW_CSS);
  hourRow.append(element('span', 'opacity:.8;margin-right:.15rem;', 'Jump:'));
  for (const [label, hour] of HOUR_PRESETS) {
    makeButton(hourRow, label, () => void run(`craft.world.hour ${hour}`).then((msg) => {
      if (msg !== null && !disposed) { status.textContent = msg; void refreshReadouts(); }
    }));
  }
  clockSection.append(hourRow);

  const weatherRow = element('div', ROW_CSS);
  weatherRow.append(element('span', 'opacity:.8;margin-right:.15rem;', 'Weather:'));
  for (const [label, token] of WEATHER_PRESETS) {
    makeButton(weatherRow, label, () => void run(`debug.weather.override ${token}`).then((msg) => {
      if (msg !== null && !disposed) status.textContent = msg;
    }));
  }
  clockSection.append(weatherRow);

  // --- Auto-discovered Overlay Layers ---
  const overlaySection = makeSection('Overlay Layers');
  const overlayList = element('div', 'display:flex;flex-direction:column;gap:.25rem;');
  overlaySection.append(overlayList);

  const overlayActions = element('div', ROW_CSS);
  const collisionToggle = document.createElement('input');
  collisionToggle.type = 'checkbox';
  collisionToggle.addEventListener('change', () => {
    const cmd = collisionToggle.checked
      ? `engine.inspect.overlay show collision ${COLLISION_RADIUS_METRES}`
      : 'engine.inspect.overlay hide collision';
    void run(cmd).then((msg) => {
      if (disposed) return;
      if (msg === null) collisionToggle.checked = !collisionToggle.checked;
      else status.textContent = msg;
    });
  });
  const collisionLabel = element('label', 'display:inline-flex;align-items:center;gap:.25rem;cursor:pointer;margin-right:.4rem;');
  collisionLabel.append(collisionToggle, `Engine collision (${COLLISION_RADIUS_METRES} m)`);
  overlayActions.append(collisionLabel);
  makeButton(overlayActions, 'Clear all', () => void run('debug.overlay.clear').then((msg) => {
    if (msg !== null && !disposed) { status.textContent = msg; void refreshOverlays(); }
  }));
  makeButton(overlayActions, 'Refresh', () => { void refreshOverlays(); void refreshReadouts(); });
  overlaySection.append(overlayActions);

  // --- Live Town Summary & Command Status ---
  const readoutSection = makeSection('Active Town & Status');
  readoutSection.append(summary, status);

  const refreshOverlays = async (): Promise<void> => {
    const raw = await run('debug.overlays');
    if (raw === null || disposed) return;
    let sets: readonly OverlayDescriptor[] = [];
    try {
      const parsed = JSON.parse(raw) as { sets?: readonly OverlayDescriptor[] };
      sets = parsed.sets ?? [];
    } catch {
      status.textContent = `debug.overlays returned invalid JSON: ${raw}`;
      return;
    }

    const grouped = new Map<string, OverlayDescriptor[]>();
    for (const entry of sets) {
      const list = grouped.get(entry.group) ?? [];
      list.push(entry);
      grouped.set(entry.group, list);
    }

    overlayList.replaceChildren();
    if (sets.length === 0) {
      overlayList.append(element('p', 'margin:0;opacity:.75;', 'No debug overlay layers registered yet.'));
      return;
    }

    for (const [group, entries] of grouped) {
      const groupRow = element('div', 'display:flex;flex-wrap:wrap;gap:.35rem .6rem;align-items:center;');
      groupRow.append(element('strong', 'font-size:.7rem;opacity:.85;min-width:4.5rem;', group));
      for (const entry of entries) {
        const box = document.createElement('input');
        box.type = 'checkbox';
        box.checked = entry.on;
        box.addEventListener('change', () => {
          const cmds = box.checked
            ? [`debug.overlay.on ${entry.name}`, 'engine.inspect.overlay show']
            : [`debug.overlay.off ${entry.name}`];
          void run(...cmds).then((msg) => {
            if (disposed) return;
            if (msg === null) box.checked = !box.checked;
            else status.textContent = msg;
          });
        });
        const label = element('label', 'display:inline-flex;align-items:center;gap:.2rem;cursor:pointer;');
        label.title = entry.description;
        label.append(box, entry.name);
        groupRow.append(label);
      }
      overlayList.append(groupRow);
    }
  };

  const parseResidents = (liveOutput: string): ResidentOption[] => {
    const options: ResidentOption[] = [];
    for (const line of liveOutput.split('\n')) {
      const match = /^\s+([0-9a-f]{8})\s+(.+?)\s+(Anchored|Walking|IndoorsOffStage|Suppressed)\s+\[([^\]]+)\]/i.exec(line);
      if (match !== null) {
        options.push({ hex: match[1]!, label: `${match[2]!} · ${match[3]!} [${match[4]!}]` });
      }
    }
    return options;
  };

  const applySelectedInspect = (inspectOutput: string): void => {
    const keep = inspectOutput
      .split('\n')
      .filter((line) => line.startsWith('name=') || line.startsWith('role=') || line.startsWith('live=') || line.startsWith('doorway='));
    selectedReadout.textContent = keep.length > 0 ? keep.join('\n') : inspectOutput;
  };

  const refreshSelectedResident = async (hex: string): Promise<void> => {
    if (hex === '') {
      if (!disposed) selectedReadout.textContent = 'selected=none';
      return;
    }
    const inspect = await run(`craft.people.inspect ${hex}`);
    if (inspect !== null && !disposed) {
      applySelectedInspect(inspect);
    }
  };

  const refreshReadouts = async (): Promise<void> => {
    const [live, time, obs] = await Promise.all([
      run('craft.people.live all'),
      run('debug.time.readout'),
      run('debug.observe.readout'),
    ]);
    if (disposed) return;

    const lines: string[] = [];
    if (time !== null) lines.push(time);
    if (obs !== null) {
      lines.push(obs);
      schematicToggle.checked = obs.includes('schematic=on');
    }
    if (live !== null) {
      const firstTwo = live.split('\n').slice(0, 2);
      lines.push(...firstTwo);
      const residents = parseResidents(live);
      const prev = residentPicker.value;
      residentPicker.replaceChildren();
      if (residents.length === 0) {
        const empty = element('option', '', 'No active town residents');
        empty.value = '';
        residentPicker.append(empty);
      } else {
        for (const r of residents) {
          const opt = element('option', '', r.label);
          opt.value = r.hex;
          residentPicker.append(opt);
        }
        if (residents.some((r) => r.hex === prev)) residentPicker.value = prev;
      }
    }
    summary.textContent = lines.join('\n');
    await refreshSelectedResident(residentPicker.value);
  };

  void refreshOverlays();
  void refreshReadouts().then(() => {
    if (!disposed && status.textContent === 'Connecting to live-debug…') {
      status.textContent = 'Ready. Toggle overlays or click Overhead town.';
    }
  });

  const timer = window.setInterval(() => {
    if (!disposed) void refreshReadouts();
  }, POLL_MS);

  return () => {
    disposed = true;
    window.clearInterval(timer);
  };
}
