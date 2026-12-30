import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { ACTION_CONTRACT, ACTION_INTENT } from './actions.js';
import { createLiveBindings, type LiveBindings } from './bindings.js';
import { buildCharacterView } from './character.js';
import type { ConfirmPrompt } from './confirm.js';
import { mountDebugStarts } from './debugStarts.js';
import { button, isolateEvents } from './dom.js';
import { buildFieldcraftView } from './fieldcraft.js';
import { number, projectionValues, text, type Values } from './hud.js';
import { layers, open as openLayer } from './layers.js';
import { drawMap, mark, places, standing } from './map.js';
import { buildDiagnosticDisclosure, buildNewWorldForm } from './menu.js';
import { CONTROLLER, DIRECTION_EVENT, FOCUSABLE, type Direction } from './navigation.js';
import {
  readProjectedBindableEntries,
  readProjectedWorldsHotbar,
  readProjectedWorldsPack,
  type ProjectedBindOption,
} from './projection.js';
import { redraw } from './redraw.js';
import { mountScrollbar } from './scrollbar.js';
import { pickAssignHotbarSlot } from './slots.js';
import { WORLD_CONTRACT, WORLD_INTENT } from './world.js';
import {
  HOTBAR_CONTRACT,
  HOTBAR_INTENT,
  mountHotbar as mountWorldsHotbar,
  type HotbarFacts,
  type HotbarRequest,
} from './worlds/worlds-hotbar.js';
import {
  mountPack,
  PACK_CONTRACT,
  PACK_INTENT,
  type PackFacts,
  type PackRequest,
} from './worlds/worlds-pack.js';

const MAP_VIEW_SIZE = 300;
const MAP_REACH_METRES = 800;
const MAP_MARGIN = 18;
const JOURNAL_STEP_METRES = 5;
const COMPASS = ['N', 'NE', 'E', 'SE', 'S', 'SW', 'W', 'NW'] as const;

export { pickAssignHotbarSlot };

export type ScreenTab = 'pack' | 'character' | 'fieldcraft' | 'journal' | 'system';
export type ScreenDialogSize = 'narrow' | 'wide' | 'full';

/** Maps each Player Menu tab / System sub-page to its panel size (wide, narrow, or full-screen, #11784 R11784-16). */
export function screenDialogSize(
  tab: ScreenTab,
  systemSubPage: 'main' | 'world' | 'debug' = 'main',
): ScreenDialogSize {
  if (tab === 'journal') return 'full';
  if (tab === 'system' && systemSubPage !== 'debug') return 'narrow';
  return 'wide';
}
export const SCREEN_TABS: readonly ScreenTab[] = ['pack', 'character', 'fieldcraft', 'journal', 'system'];
const TABS = SCREEN_TABS;
const TAB_LABELS: Readonly<Record<ScreenTab, string>> = {
  pack: 'Pack & Gear',
  character: 'Character',
  fieldcraft: 'Fieldcraft',
  journal: 'Journal & Map',
  system: 'System',
};

type JournalFilter = 'all' | 'visited' | 'seen';

const bearing = (dx: number, dz: number): string => {
  const degrees = (Math.atan2(dx, -dz) * 180 / Math.PI + 360) % 360;
  return COMPASS[Math.round(degrees / 45) % COMPASS.length]!;
};

export interface PlayerScreens {
  readonly dialog: HTMLDialogElement;
  isOpen(): boolean;
  isPaused(): boolean;
  activeTab(): ScreenTab | null;
  open(tab: ScreenTab): void;
  pause(): void;
  close(): void;
  stepTab(direction: -1 | 1): void;
  pageScroll(direction: -1 | 1): void;
  pageHint(): string | null;
  initialFocus(): HTMLElement | null;
  /** Handles a controller button bound to Pack, Character, Fieldcraft, or Journal (#12646 R12646-7). */
  handleShortcutButton(button: string): boolean;
  /** Routes keyboard controls to shared Rusty Worlds Pack/Hotbar while the Pack tab owns focus (#13110). */
  handlePackKey(event: KeyboardEvent): boolean;
  /** Routes controller buttons to shared Rusty Worlds Pack/Hotbar while the Pack tab is open (#13110). */
  handlePackButton(button: string): boolean;
  setSuspended(suspended: boolean): void;
  dispose(): void;
}

export interface PlayerScreensCallbacks {
  readonly onOpenWorldMap?: () => void;
  readonly onPackOpenChange?: (open: boolean) => void;
  readonly openOptions?: () => void;
  readonly openDeveloper?: () => void;
  readonly confirm?: ConfirmPrompt;
  readonly bindings?: LiveBindings;
  readonly onStateChange?: () => void;
}

/**
 * Unified Tabbed RPG Player Menu (`<dialog class="wy-screen-dialog wy-frame">`):
 * - **Pack & Gear (`I`)**: Embeds Rusty Worlds' shared `mountPack(..., { inside: true })`
 *   and `mountHotbar(...)` (`#13110`, `docs/screens.md`): 9×4 pack places with hotbar marks 1–9,
 *   2×3 worn gear places with carry-capacity swap rules (`#11804`), category filter tabs, load bars,
 *   Sort pack (leaving hotbar 1–9 untouched), two-sided Sled & world-container transfers, and
 *   drag/keyboard/controller hotbar arrangement.
 * - **Character (`U`)**: Active status effect cards with focusable tooltips (`#11091`), full body &
 *   exposure meters, traveller record, and attributes/Winter-Work hooks.
 * - **Fieldcraft (`K`)**: Split-pane recipe catalog and crafting view.
 * - **Journal & Map (`M`)**: Paper reading surface (`data-surface="paper"`), Servo-safe SVG local
 *   map, filterable place directory, and World Map handoff.
 * - **System (`Esc`)**: Pause menu, Options, World Map, New Expedition, Return to Title, Quit, and
 *   Diagnostic Disclosure.
 */
export function mountScreens(
  host: HTMLElement,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  callbacks: PlayerScreensCallbacks = {},
): PlayerScreens {
  const { onOpenWorldMap, onPackOpenChange, openOptions, openDeveloper, confirm, bindings: suppliedBindings, onStateChange } = callbacks;
  const bindings = suppliedBindings ?? createLiveBindings(undefined);
  const doc = host.ownerDocument;
  const claim = (data: Readonly<Record<string, string | number>>): void => {
    intents?.claim(ACTION_INTENT, { kind: 'product-payload', contract: ACTION_CONTRACT, data });
  };
  const worldClaim = (data: Readonly<Record<string, string | number | boolean>>): void => {
    intents?.claim(WORLD_INTENT, { kind: 'product-payload', contract: WORLD_CONTRACT, data });
  };
  const packNav = (op: string, extra?: Readonly<Record<string, string | number>>): void => {
    claim({ action: 'pack-nav', op, ...extra });
  };

  // Unified Player Menu modal dialog
  const dialog = doc.createElement('dialog');
  dialog.className = 'wy-screen-dialog wy-frame';
  dialog.dataset.size = 'wide';
  dialog.setAttribute('aria-labelledby', 'wy-screen-title');
  dialog.setAttribute('data-rusty-ui-interactive', '');
  isolateEvents(dialog);
  dialog.addEventListener('cancel', (event) => {
    event.preventDefault();
    close();
  });

  const heading = doc.createElement('div');
  heading.className = 'wy-screen-head';
  const title = doc.createElement('h2');
  title.id = 'wy-screen-title';
  title.className = 'wy-frame-title';
  const closeBtn = button('Close');
  closeBtn.dataset.rustyBack = '';
  closeBtn.addEventListener('click', () => close());
  heading.append(title, closeBtn);

  const tablist = doc.createElement('div');
  tablist.className = 'wy-screen-tabs';
  tablist.setAttribute('role', 'tablist');
  tablist.setAttribute('aria-label', 'Player menu');
  const tabButtons: Record<ScreenTab, HTMLButtonElement> = {
    pack: doc.createElement('button'),
    character: doc.createElement('button'),
    fieldcraft: doc.createElement('button'),
    journal: doc.createElement('button'),
    system: doc.createElement('button'),
  };
  for (const tab of TABS) {
    const btn = tabButtons[tab];
    btn.type = 'button';
    btn.dataset.screenTab = tab;
    btn.setAttribute('role', 'tab');
    btn.textContent = TAB_LABELS[tab];
    btn.addEventListener('click', () => selectTab(tab));
    tablist.append(btn);
  }

  const body = doc.createElement('div');
  dialog.append(heading, tablist, body);
  const scrollbar = mountScrollbar(dialog);
  host.append(dialog);

  // Persistent Pack & Hotbar surface backed by Rusty Worlds (`worlds-pack.ts` + `worlds-hotbar.ts`, #13110).
  // Kept mounted across projection redraws so pointer capture, KeptPart revision cache, and held-button
  // state survive every snapshot update; worldsHotbar mounts inside <dialog> top layer so pointer drags
  // from worldsPack hit hotbar cells via elementFromPoint cleanly.
  const worldsHotbar = mountWorldsHotbar(dialog, {
    ask: (data: HotbarRequest) => {
      intents?.claim(HOTBAR_INTENT, { kind: 'product-payload', contract: HOTBAR_CONTRACT, data });
    },
    labels: { empty: 'Take off hotbar', close: 'Done' },
  });

  const packTabRoot = doc.createElement('div');
  packTabRoot.className = 'wy-worlds-pack-shell';

  const packToolbar = doc.createElement('div');
  packToolbar.className = 'wy-pack-toolbar';

  const sledToggleBtn = button('Open Sled Cargo');
  sledToggleBtn.dataset.packAction = 'toggle-sled';
  sledToggleBtn.hidden = true;
  sledToggleBtn.addEventListener('click', () => {
    if (openSideKind === 'sled') packNav('close-open');
    else packNav('open-sled');
  });

  const closeContainerBtn = button('Close Container');
  closeContainerBtn.dataset.packAction = 'close-container';
  closeContainerBtn.hidden = true;
  closeContainerBtn.addEventListener('click', () => {
    packNav('close-open');
    focusPackGrid();
  });

  const arrangeHotbarBtn = button('Arrange Hotbar');
  arrangeHotbarBtn.dataset.packAction = 'arrange-hotbar';
  arrangeHotbarBtn.addEventListener('click', () => {
    if (latestWorldsHotbar?.open) {
      intents?.claim(HOTBAR_INTENT, { kind: 'product-payload', contract: HOTBAR_CONTRACT, data: { act: 'close' } });
      focusPackGrid();
    } else {
      packNav('arrange-open');
      focusPackGrid();
    }
  });

  const bindSelect = doc.createElement('select');
  bindSelect.className = 'wy-bind-select';
  bindSelect.dataset.noStep = '';
  bindSelect.setAttribute('aria-label', 'Bind a formula, action, or technique to the hotbar');
  bindSelect.hidden = true;
  bindSelect.addEventListener('change', () => {
    const spec = bindSelect.value;
    bindSelect.value = '';
    if (spec.length > 0) {
      packNav('arrange-bind', { arg: spec });
      focusPackGrid();
    }
  });

  packToolbar.append(sledToggleBtn, closeContainerBtn, arrangeHotbarBtn, bindSelect);
  packToolbar.addEventListener(DIRECTION_EVENT, (event) => {
    if (!dialog.open || activeTab !== 'pack') return;
    const dir = (event as CustomEvent<Direction>).detail;
    if (dir === 'left') {
      event.preventDefault();
      stepPackToolbar(-1);
    } else if (dir === 'right') {
      event.preventDefault();
      stepPackToolbar(1);
    } else if (dir === 'down') {
      event.preventDefault();
      focusPackGrid();
    } else if (dir === 'up') {
      event.preventDefault();
    }
  });

  const packMountHost = doc.createElement('div');
  packMountHost.className = 'wy-worlds-pack-host';
  packMountHost.tabIndex = 0;
  packMountHost.setAttribute('role', 'region');
  packMountHost.setAttribute('aria-label', 'Pack grid');
  packMountHost.dataset.packGrid = '';
  packMountHost.addEventListener(DIRECTION_EVENT, (event) => {
    if (!dialog.open || activeTab !== 'pack') return;
    const dir = (event as CustomEvent<Direction>).detail;
    if (dir === 'up' && isAtPackTopEdge() && focusPackToolbar()) {
      event.preventDefault();
      return;
    }
    const delta = dir === 'left' ? { dx: -1, dy: 0 }
      : dir === 'right' ? { dx: 1, dy: 0 }
      : dir === 'up' ? { dx: 0, dy: -1 }
      : dir === 'down' ? { dx: 0, dy: 1 }
      : null;
    if (delta === null) return;
    event.preventDefault();
    packNav('go', delta);
  });
  packTabRoot.append(packToolbar, packMountHost);

  const worldsPack = mountPack(packMountHost, {
    inside: true,
    ask: (data: PackRequest) => {
      intents?.claim(PACK_INTENT, { kind: 'product-payload', contract: PACK_CONTRACT, data });
    },
    onto: worldsHotbar,
    labels: { sort: 'Sort pack', all: 'Everything', nothing: 'Empty' },
  });

  // Persistent System tab inside the unified Player Menu (#11784 R11784-4); Options opens @rusty-engine/options-menu (#12646).
  type SystemSubPage = 'main' | 'world' | 'debug';
  let systemSubPage: SystemSubPage = 'main';
  const systemRoot = doc.createElement('div');
  systemRoot.className = 'wy-page-stack wy-system-tab';
  const systemStatus = doc.createElement('p');
  systemStatus.className = 'wy-status-line';
  systemStatus.setAttribute('role', 'status');
  systemStatus.hidden = true;

  const systemNav = doc.createElement('nav');
  systemNav.className = 'wy-menu-nav';
  const addSysBtn = (label: string, action: () => void): HTMLButtonElement => {
    const control = button(label);
    control.addEventListener('click', action);
    systemNav.append(control);
    return control;
  };
  addSysBtn('Resume play', () => closeAll());
  addSysBtn('Options', () => openOptions?.());
  addSysBtn('World map', () => { closeAll(); onOpenWorldMap?.(); });
  addSysBtn('New expedition', () => showSystemPage('world'));
  addSysBtn('Return to title', () => { closeAll(); worldClaim({ action: 'menu-title' }); });
  const sysQuitBtn = addSysBtn('Quit', () => worldClaim({ action: 'quit' }));
  if (openDeveloper) {
    systemNav.append(buildDiagnosticDisclosure(doc, openDeveloper, () => showSystemPage('debug')));
  }

  const makeSysBack = (): HTMLButtonElement => {
    const control = button('Back to System');
    control.addEventListener('click', () => showSystemPage('main'));
    return control;
  };

  const { form: sysWorldPage, seedInput: sysSeedInput } = buildNewWorldForm(doc, worldClaim, makeSysBack(), {
    confirm,
    hasActiveWorld: () => true,
  });

  const sysDebugHost = doc.createElement('div');
  const sysDebugStarts = mountDebugStarts(sysDebugHost, worldClaim);
  const sysDebugPage = doc.createElement('div');
  sysDebugPage.className = 'wy-page-stack';
  sysDebugPage.append(sysDebugHost, makeSysBack());

  systemRoot.append(systemNav, sysWorldPage, sysDebugPage, systemStatus);

  let activeTab: ScreenTab | null = null;
  let paused = false;
  let passingInPause = false;
  let suspended = false;
  let latest: Values | null = null;
  let latestWorldsPack: PackFacts | null = null;
  let latestWorldsHotbar: HotbarFacts | null = null;
  let latestHotbarHasCarried = false;
  let packOwnColumns = 9;
  let packOpenColumns = 1;
  let openSideKind: 'none' | 'sled' | 'container' = 'none';
  let drawnBindablesKey = '';
  let selectedRecipeId: string | null = null;
  let journalFilter: JournalFilter = 'all';

  let lastWorldMessage = '';
  const showSystemPage = (next: SystemSubPage): void => {
    systemSubPage = next;
    systemNav.hidden = next !== 'main';
    sysWorldPage.hidden = next !== 'world';
    sysDebugPage.hidden = next !== 'debug';
    if (activeTab === 'system') {
      dialog.dataset.size = screenDialogSize('system', next);
      title.textContent = next === 'world' ? 'New Expedition'
        : next === 'debug' ? 'Debug Starts'
        : (paused ? 'Paused' : TAB_LABELS.system);
    }
    const worldMsg = latest !== null ? (text(latest, 'worldMessage') ?? '') : '';
    if ((next === 'world' || next === 'debug') && worldMsg !== '') {
      systemStatus.textContent = worldMsg;
      systemStatus.hidden = false;
    } else {
      systemStatus.hidden = true;
    }
    if (next === 'world') sysSeedInput.focus();
    scrollbar.update();
    onStateChange?.();
  };
  showSystemPage('main');

  const syncBindOptions = (bindables: readonly ProjectedBindOption[]): void => {
    const key = bindables.map((b) => `${b.kind}:${b.id}:${b.label}`).join('|');
    if (key === drawnBindablesKey) return;
    drawnBindablesKey = key;
    bindSelect.hidden = bindables.length === 0;
    bindSelect.disabled = intents === undefined;
    const placeholder = doc.createElement('option');
    placeholder.value = '';
    placeholder.textContent = 'Bind formula / action…';
    const opts = [placeholder];
    for (const entry of bindables) {
      const option = doc.createElement('option');
      option.value = `${entry.kind}:${entry.id}`;
      option.textContent = entry.label;
      opts.push(option);
    }
    bindSelect.replaceChildren(...opts);
    bindSelect.value = '';
  };

  const syncPackSurface = (values: Values | null): void => {
    if (activeTab !== 'pack' || values === null) {
      latestWorldsPack = null;
      latestWorldsHotbar = null;
      latestHotbarHasCarried = false;
      openSideKind = 'none';
      worldsPack.show(null);
      worldsHotbar.show(null);
      return;
    }

    const wasArranging = latestWorldsHotbar?.open === true;
    const packFacts = readProjectedWorldsPack(values);
    const hotbarFacts = readProjectedWorldsHotbar(values);
    latestWorldsPack = packFacts;
    latestWorldsHotbar = hotbarFacts;
    if (hotbarFacts === null || !hotbarFacts.open) {
      latestHotbarHasCarried = false;
    } else if (hotbarFacts.lies !== null) {
      latestHotbarHasCarried = hotbarFacts.lies.carried !== null;
    }

    if (packFacts?.sides) {
      packOwnColumns = Math.max(1, packFacts.sides.own.columns || 9);
      packOpenColumns = Math.max(1, packFacts.sides.open?.columns || 1);
      const openTitle = packFacts.sides.open?.title ?? '';
      openSideKind = openTitle === '' ? 'none' : /sled/i.test(openTitle) ? 'sled' : 'container';
    } else if (packFacts === null) {
      openSideKind = 'none';
    }

    const sledNear = number(values, 'sledNear') === 1;
    sledToggleBtn.hidden = !sledNear;
    if (sledNear) {
      const sledLoad = number(values, 'sledLoad') ?? 0;
      const sledLimit = number(values, 'sledLimit') ?? 0;
      sledToggleBtn.textContent = openSideKind === 'sled'
        ? `Hide Sled Cargo (${sledLoad}/${sledLimit})`
        : `Sled Cargo (${sledLoad}/${sledLimit})`;
      sledToggleBtn.setAttribute('aria-pressed', String(openSideKind === 'sled'));
    }

    closeContainerBtn.hidden = openSideKind !== 'container';
    if (openSideKind === 'container') {
      const openTitle = packFacts?.sides?.open?.title ?? '';
      closeContainerBtn.textContent = /counter/i.test(openTitle) ? 'Close Counter' : 'Close Container';
    }
    arrangeHotbarBtn.textContent = hotbarFacts?.open ? 'Finish Hotbar' : 'Arrange Hotbar';
    arrangeHotbarBtn.setAttribute('aria-pressed', String(hotbarFacts?.open === true));
    syncBindOptions(readProjectedBindableEntries(values));

    worldsPack.show(packFacts);
    worldsHotbar.show(hotbarFacts);
    if (!wasArranging && hotbarFacts?.open === true) focusPackGrid();
  };

  const journalView = (values: Values): HTMLElement => {
    const view = doc.createElement('div');
    view.className = 'wy-journal-layout';
    const known = places(values);
    const me = standing(values);
    const found = number(values, 'discoveryPlaces') ?? known.length;
    const visited = number(values, 'discoveryVisited') ?? 0;

    const mapCol = doc.createElement('div');
    mapCol.className = 'wy-journal-map-col';
    const map = doc.createElementNS('http://www.w3.org/2000/svg', 'svg');
    map.setAttribute('class', 'wy-journal-map');
    map.setAttribute('role', 'img');
    map.setAttribute('aria-label', 'Local map of discovered places');
    drawMap(map, values, MAP_VIEW_SIZE, { maximumReach: MAP_REACH_METRES, margin: MAP_MARGIN, labels: true });
    mapCol.append(map);

    if (onOpenWorldMap) {
      const openWorldBtn = button('Open world map');
      openWorldBtn.dataset.redrawKey = 'open-world-map';
      openWorldBtn.addEventListener('click', () => { close(); onOpenWorldMap(); });
      mapCol.append(openWorldBtn);
    }

    const list = doc.createElement('div');
    list.className = 'wy-journal-places';

    // Calm plain-prose field notes heard on the frontier (never a chore checklist, #13247).
    const rawNotes = values['journalNotes'];
    if (Array.isArray(rawNotes) && rawNotes.length > 0) {
      const notesSection = doc.createElement('section');
      notesSection.className = 'wy-journal-notes';
      notesSection.setAttribute('aria-label', 'Field notes');
      const notesHeading = doc.createElement('h3');
      notesHeading.className = 'wy-journal-section-title';
      notesHeading.textContent = 'Field Notes';
      notesSection.append(notesHeading);
      for (const item of rawNotes) {
        if (typeof item !== 'object' || item === null) continue;
        const rec = item as Record<string, unknown>;
        const id = typeof rec['id'] === 'string' ? rec['id'] : '';
        const headingText = typeof rec['heading'] === 'string' ? rec['heading'] : '';
        const speakerText = typeof rec['speaker'] === 'string' ? rec['speaker'] : '';
        const whenText = typeof rec['when'] === 'string' ? rec['when'] : '';
        const bodyText = typeof rec['body'] === 'string' ? rec['body'] : '';
        const settled = rec['settled'] === true;
        if (headingText === '' && bodyText === '') continue;

        const card = doc.createElement('article');
        card.className = 'wy-journal-note wy-panel';
        card.tabIndex = 0;
        card.dataset.settled = settled ? 'true' : 'false';
        card.dataset.redrawKey = `journal-note-${id || headingText}`;
        const head = doc.createElement('div');
        head.className = 'wy-journal-note-head';
        const h = doc.createElement('span');
        h.className = 'wy-journal-note-title';
        h.textContent = headingText;
        head.append(h);
        const bylineParts = [speakerText, whenText].filter((part) => part !== '');
        if (bylineParts.length > 0) {
          const meta = doc.createElement('span');
          meta.className = 'wy-journal-note-meta';
          meta.textContent = bylineParts.join(' · ');
          head.append(meta);
        }
        const copy = doc.createElement('p');
        copy.className = 'wy-journal-note-body';
        copy.textContent = bodyText;
        card.append(head, copy);
        notesSection.append(card);
      }
      if (notesSection.childElementCount > 1) list.append(notesSection);
    }

    const summary = doc.createElement('p');
    summary.className = 'wy-form-note';
    summary.textContent = `${found} places charted, ${visited} visited. Filled marks show places you have stood at.`;
    list.append(summary);

    const filterRow = doc.createElement('div');
    filterRow.className = 'wy-subtab-row';
    for (const [id, label] of [['all', 'All'], ['visited', 'Visited'], ['seen', 'Seen']] as const) {
      const btn = button(label);
      btn.dataset.redrawKey = `journal-filter-${id}`;
      btn.setAttribute('aria-pressed', String(journalFilter === id));
      btn.addEventListener('click', () => { journalFilter = id; draw(); });
      filterRow.append(btn);
    }
    list.append(filterRow);

    const distance = (x: number, z: number): number => Math.hypot(x - me.x, z - me.z);
    const filtered = known
      .filter((p) => journalFilter === 'all' || (journalFilter === 'visited' ? p.visited : !p.visited))
      .sort((a, b) => distance(a.x, a.z) - distance(b.x, b.z));

    if (filtered.length === 0) {
      const empty = doc.createElement('p');
      empty.className = 'wy-form-note';
      empty.textContent = known.length === 0
        ? 'Nothing charted yet. Landmarks enter the journal as you approach them.'
        : 'No places match this filter.';
      list.append(empty);
    }
    for (const place of filtered) {
      const row = doc.createElement('div');
      row.className = 'wy-row-card wy-panel';
      // Make journal rows focusable so D-pad / Left Stick reach every entry down to row 48 (#11784 R11784-17).
      row.tabIndex = 0;
      row.dataset.redrawKey = `journal-place-${place.name}-${Math.round(place.x)}-${Math.round(place.z)}`;
      const swatch = doc.createElement('span');
      swatch.className = 'wy-place-swatch';
      const colour = mark(place);
      swatch.style.color = colour;
      if (place.visited) swatch.style.background = colour;
      const name = doc.createElement('span');
      name.className = 'wy-place-name';
      name.textContent = place.name;
      const stage = doc.createElement('span');
      stage.className = 'wy-place-stage';
      stage.textContent = place.visited ? 'Visited' : 'Seen';
      const dist = doc.createElement('span');
      dist.className = 'wy-place-dist';
      dist.textContent = `${Math.round(distance(place.x, place.z))} m ${bearing(place.x - me.x, place.z - me.z)}`;
      row.append(swatch, name, stage, dist);
      list.append(row);
    }

    view.append(mapCol, list);
    return view;
  };

  const screenSignature = (values: Values | null): string => {
    if (values === null) return 'waiting';
    if (activeTab === 'pack') return 'pack-worlds-persistent';
    if (activeTab === 'character') {
      return [
        'health', 'maximumHealth', 'stamina', 'maximumStamina', 'satiety', 'breath', 'maximumBreath', 'airShowing',
        'wetness', 'chill', 'weather', 'sheltered', 'sporeMark', 'footing', 'level', 'experience',
        'worldTime', 'night', 'packLoad', 'packLimit', 'discoveryPlaces', 'discoveryVisited', 'defeats',
      ].map((key) => String(values[key])).join('/') + `/${JSON.stringify(values['statuses'] ?? null)}/${JSON.stringify(values['character'] ?? null)}/${JSON.stringify(values['equipmentSummary'] ?? null)}`;
    }
    if (activeTab === 'fieldcraft') {
      return `${selectedRecipeId ?? ''}/${String(values['recipeBook'])}/${String(values['packItems'])}/${String(values['lastInventory'])}`;
    }
    if (activeTab === 'system') {
      return 'system-persistent';
    }
    const step = (key: string): number => Math.round((number(values, key) ?? 0) / JOURNAL_STEP_METRES);
    return `${journalFilter}/${text(values, 'journalPlaces')}/${JSON.stringify(values['journalNotes'] ?? null)}/${step('playerX')}/${step('playerZ')}`;
  };

  const syncFullscreenClass = (): void => {
    host.classList.toggle('is-fullscreen-dialog', dialog.open && activeTab === 'journal');
  };

  const closeAll = (resumeIfPaused = true): void => {
    const wasPaused = paused;
    const wasPack = activeTab === 'pack';
    if (activeTab === null && !wasPaused) return;
    // #12787 / #12826 R12826-1: while a paused pack deed is actively passing time, the first
    // Escape/Start/Back press stops time from passing and keeps the Player Menu open until a second press resumes.
    if (wasPaused && resumeIfPaused && passingInPause) {
      worldClaim({ action: 'menu-resume', stopOnly: true });
      return;
    }
    if (wasPack || latestWorldsPack !== null) {
      worldsPack.close();
      worldsPack.show(null);
      worldsHotbar.show(null);
    }
    activeTab = null;
    latestWorldsPack = null;
    latestWorldsHotbar = null;
    openSideKind = 'none';
    if (dialog.open) dialog.close();
    showSystemPage('main');
    syncFullscreenClass();
    if (wasPaused && resumeIfPaused) worldClaim({ action: 'menu-resume' });
    draw();
    openLayer('menu', false);
    openLayer('screen', false);
    onStateChange?.();
  };

  const draw = (): void => {
    onPackOpenChange?.(activeTab === 'pack');
    if (latest !== null) {
      const nowPaused = number(latest, 'menuPaused') === 1;
      passingInPause = nowPaused && number(latest, 'menuPassing') === 1;
      const onTitle = number(latest, 'menuTitle') === 1;
      const onWorldMap = number(latest, 'worldMapOpen') === 1;
      sysQuitBtn.hidden = number(latest, 'menuQuit') !== 1;
      sysDebugStarts.render(latest);
      const worldMsg = text(latest, 'worldMessage') ?? '';
      if (worldMsg !== lastWorldMessage) {
        lastWorldMessage = worldMsg;
        if (activeTab === 'system' && worldMsg !== '') {
          systemStatus.textContent = worldMsg;
          systemStatus.hidden = false;
        }
      }
      if (onTitle) {
        paused = false;
        if (activeTab !== null) closeAll(false);
        return;
      }
      // Pause (Esc, controller Start, radial Pause Menu) opens the unified Player Menu directly on System (#11784 R11784-4).
      if (nowPaused !== paused) {
        paused = nowPaused;
        if (paused) {
          if (activeTab === 'pack') worldsPack.close();
          systemSubPage = 'main';
          activeTab = 'system';
          showSystemPage('main');
          if (!suspended && !dialog.open) dialog.showModal();
          openLayer('menu', true);
          openLayer('screen', activeTab !== null && (dialog.open || suspended));
          onStateChange?.();
        } else {
          openLayer('menu', false);
          if (activeTab === 'system') {
            closeAll(false);
            return;
          }
        }
      }
      // Close non-system gameplay tabs if World Map took over (#11784 R11784-11).
      if (activeTab !== null && activeTab !== 'system' && onWorldMap) {
        closeAll(false);
        return;
      }
    }
    if (activeTab === null) {
      syncPackSurface(null);
      return;
    }

    const onWorldMap = latest !== null && number(latest, 'worldMapOpen') === 1;
    tablist.hidden = onWorldMap;
    title.textContent = activeTab === 'system'
      ? (systemSubPage === 'world' ? 'New Expedition'
        : systemSubPage === 'debug' ? 'Debug Starts'
        : (paused ? 'Paused' : TAB_LABELS.system))
      : TAB_LABELS[activeTab];
    dialog.dataset.size = screenDialogSize(activeTab, systemSubPage);
    if (activeTab === 'journal') dialog.dataset.surface = 'paper';
    else delete dialog.dataset.surface;
    syncFullscreenClass();

    for (const tab of TABS) {
      tabButtons[tab].setAttribute('aria-selected', String(tab === activeTab));
    }

    const sig = `${activeTab}:${screenSignature(latest)}`;
    redraw(body, sig, () => {
      if (activeTab === 'system') {
        body.replaceChildren(systemRoot);
        return;
      }
      if (activeTab === 'pack') {
        body.replaceChildren(packTabRoot);
        return;
      }
      if (latest === null) {
        const waiting = doc.createElement('p');
        waiting.className = 'wy-form-note';
        waiting.textContent = 'Waiting for the game…';
        body.replaceChildren(waiting);
        return;
      }
      if (activeTab === 'character') body.replaceChildren(buildCharacterView(doc, latest));
      else if (activeTab === 'fieldcraft') {
        body.replaceChildren(buildFieldcraftView(doc, latest, {
          selectedId: selectedRecipeId,
          onSelect: (id) => { selectedRecipeId = id; draw(); },
          onCraft: (id) => claim({ action: 'craft', recipe: id }),
          canCraft: intents !== undefined,
        }));
      } else {
        body.replaceChildren(journalView(latest));
      }
    });
    syncPackSurface(latest);
    scrollbar.update();
  };

  const close = (): void => {
    if (activeTab === null) return;
    // docs/screens.md Rule 3 (#13195): Back takes one step at a time via shared HotbarPage / PackPage `act: "back"`
    // — first release carried hotbar entry or close hotbar arranging, then put down a carried pack stack,
    // then leave System sub-page, then close Player Menu.
    if (activeTab === 'pack') {
      if (worldsHotbar.back()) return;
      if (latestWorldsPack?.carried !== null && latestWorldsPack?.carried !== undefined && worldsPack.back()) {
        return;
      }
    }
    if (activeTab === 'system' && systemSubPage !== 'main') {
      showSystemPage('main');
      return;
    }
    closeAll();
  };

  const isBlockedByWorldOrTitle = (which?: ScreenTab): boolean => {
    if (latest === null) return false;
    if (number(latest, 'menuTitle') === 1) return true;
    return which !== 'system' && number(latest, 'worldMapOpen') === 1;
  };

  const selectTab = (which: ScreenTab, openSledAfter = false): void => {
    // Never open or leak `layers.screen` while the World Map (for gameplay tabs) or Title Screen owns the view (#11784 R11784-12).
    if (isBlockedByWorldOrTitle(which)) {
      if (!paused) closeAll(false);
      return;
    }
    const leavingPack = activeTab === 'pack' && which !== 'pack';
    const enteringPack = activeTab !== 'pack' && which === 'pack';
    if (leavingPack) {
      worldsPack.close();
      worldsPack.show(null);
      worldsHotbar.show(null);
    }
    activeTab = which;
    if (!suspended && !dialog.open) dialog.showModal();
    if (enteringPack) {
      const alreadyOpen = latest !== null && readProjectedWorldsPack(latest) !== null;
      if (openSledAfter) packNav('open-sled');
      else if (!alreadyOpen) worldsPack.open();
    } else if (which === 'pack' && openSledAfter) {
      packNav('open-sled');
    }
    draw();
    if (which === 'pack') focusPackGrid();
    openLayer('screen', activeTab !== null && (dialog.open || suspended));
    onStateChange?.();
  };

  const show = (which: ScreenTab): void => {
    if (activeTab === which && dialog.open) {
      close();
      return;
    }
    selectTab(which);
  };

  const pause = (): void => {
    if (!paused) worldClaim({ action: 'menu-pause' });
    else if (!dialog.open) selectTab('system');
  };

  const stepTab = (direction: -1 | 1): void => {
    if (activeTab === null) return;
    if (latest !== null && number(latest, 'worldMapOpen') === 1) return;
    const index = TABS.indexOf(activeTab);
    const next = TABS[(index + direction + TABS.length) % TABS.length]!;
    selectTab(next);
  };

  const focusPackGrid = (): void => {
    if (dialog.open && activeTab === 'pack' && packMountHost.isConnected && doc.activeElement !== packMountHost) {
      packMountHost.focus();
    }
  };

  const visiblePackToolbarControls = (): HTMLElement[] =>
    [sledToggleBtn, closeContainerBtn, arrangeHotbarBtn, bindSelect].filter((el) => !el.hidden && !el.disabled);

  const packToolbarFocusIndex = (): number => {
    const active = doc.activeElement;
    if (!(active instanceof HTMLElement)) return -1;
    return visiblePackToolbarControls().indexOf(active);
  };

  const focusPackToolbar = (): boolean => {
    if (!dialog.open || activeTab !== 'pack') return false;
    const controls = visiblePackToolbarControls();
    if (controls.length === 0) return false;
    controls[0]!.focus();
    return true;
  };

  const stepPackToolbar = (direction: -1 | 1): boolean => {
    const controls = visiblePackToolbarControls();
    if (controls.length === 0) return false;
    const current = packToolbarFocusIndex();
    const next = current < 0
      ? (direction > 0 ? 0 : controls.length - 1)
      : (current + direction + controls.length) % controls.length;
    controls[next]!.focus();
    return true;
  };

  const isAtPackTopEdge = (): boolean => {
    if (latestWorldsHotbar?.open === true) {
      return !latestHotbarHasCarried && latestWorldsHotbar.row <= 0;
    }
    if (latestWorldsPack === null) return true;
    if (latestWorldsPack.carried !== null && latestWorldsPack.carried !== undefined) return false;
    if (latestWorldsPack.onOwn) {
      const chosenWorn = latestWorldsPack.chosenWorn ?? -1;
      if (chosenWorn >= 0) return chosenWorn < 2;
      return latestWorldsPack.chosen < packOwnColumns;
    }
    return latestWorldsPack.chosen < packOpenColumns;
  };

  const initialFocus = (): HTMLElement | null =>
    activeTab === 'pack' && packMountHost.isConnected ? packMountHost : null;

  const isFormControlFocused = (): boolean => {
    const active = doc.activeElement;
    if (!(active instanceof HTMLElement) || !dialog.contains(active)) return false;
    const tag = active.tagName;
    return tag === 'SELECT' || tag === 'INPUT' || tag === 'TEXTAREA';
  };

  const isMenuChromeButtonFocused = (): boolean => {
    const active = doc.activeElement;
    if (!(active instanceof HTMLElement) || !dialog.contains(active)) return false;
    return active === closeBtn || tablist.contains(active) || packToolbar.contains(active);
  };

  const handlePackKey = (event: KeyboardEvent): boolean => {
    if (!dialog.open || activeTab !== 'pack' || event.ctrlKey || event.altKey || event.metaKey) return false;
    const toolbarIdx = packToolbarFocusIndex();
    if (toolbarIdx >= 0) {
      if (event.code === 'ArrowLeft') { stepPackToolbar(-1); return true; }
      if (event.code === 'ArrowRight') { stepPackToolbar(1); return true; }
      if (event.code === 'ArrowDown') { focusPackGrid(); return true; }
      if (event.code === 'ArrowUp') return true;
      return false;
    }
    if (isFormControlFocused()) return false;
    // Allow normal activation when user explicitly tabbed onto top tabs, Close, or toolbar controls.
    if (isMenuChromeButtonFocused() && (event.code === 'Enter' || event.code === 'Space' || event.code === 'Tab')) {
      return false;
    }

    switch (event.code) {
      case 'ArrowLeft': focusPackGrid(); packNav('go', { dx: -1, dy: 0 }); return true;
      case 'ArrowRight': focusPackGrid(); packNav('go', { dx: 1, dy: 0 }); return true;
      case 'ArrowUp':
        if (isAtPackTopEdge() && focusPackToolbar()) return true;
        focusPackGrid();
        packNav('go', { dx: 0, dy: -1 });
        return true;
      case 'ArrowDown': focusPackGrid(); packNav('go', { dx: 0, dy: 1 }); return true;
      case 'Space':
      case 'Enter':
        focusPackGrid();
        packNav('pick', event.shiftKey ? { count: 1 } : undefined);
        return true;
      case 'KeyH':
        focusPackGrid();
        packNav('pick', { count: 1 });
        return true;
      case 'KeyE':
        focusPackGrid();
        packNav(latestWorldsHotbar?.open ? 'empty' : 'use');
        return true;
      case 'KeyQ':
        focusPackGrid();
        packNav('another', { count: 1 });
        return true;
      case 'KeyX':
        focusPackGrid();
        packNav('turn');
        return true;
      case 'KeyF':
        focusPackGrid();
        packNav('filter', { count: 1 });
        return true;
      case 'KeyZ':
        focusPackGrid();
        packNav('sort');
        return true;
      case 'KeyB':
        focusPackGrid();
        packNav('to-hotbar');
        return true;
      case 'Minus':
        focusPackGrid();
        packNav('more', { count: -1 });
        return true;
      case 'Equal':
        focusPackGrid();
        packNav('more', { count: 1 });
        return true;
      case 'Backspace':
        if (latestWorldsHotbar?.open) {
          focusPackGrid();
          packNav('empty');
          return true;
        }
        return false;
      default:
        return false;
    }
  };

  const handlePackButton = (btn: string): boolean => {
    if (!dialog.open || activeTab !== 'pack') return false;
    // Controller navigation while focused on the Pack toolbar (Sled Cargo, Arrange Hotbar, Bind formula/action picker, R13110-4).
    const toolbarIdx = packToolbarFocusIndex();
    if (toolbarIdx >= 0) {
      switch (btn) {
        case CONTROLLER.left: stepPackToolbar(-1); return true;
        case CONTROLLER.right: stepPackToolbar(1); return true;
        case CONTROLLER.down: focusPackGrid(); return true;
        case CONTROLLER.up: return true;
        default: return false;
      }
    }
    if (isFormControlFocused()) return false;

    switch (btn) {
      case CONTROLLER.left: focusPackGrid(); packNav('go', { dx: -1, dy: 0 }); return true;
      case CONTROLLER.right: focusPackGrid(); packNav('go', { dx: 1, dy: 0 }); return true;
      case CONTROLLER.up:
        if (isAtPackTopEdge() && focusPackToolbar()) return true;
        focusPackGrid();
        packNav('go', { dx: 0, dy: -1 });
        return true;
      case CONTROLLER.down: focusPackGrid(); packNav('go', { dx: 0, dy: 1 }); return true;
      case CONTROLLER.accept:
        if (isMenuChromeButtonFocused()) return false;
        focusPackGrid();
        packNav('pick');
        return true;
      case 'button-2': // X: Use / Take off hotbar
        focusPackGrid();
        packNav(latestWorldsHotbar?.open ? 'empty' : 'use');
        return true;
      case CONTROLLER.view: // View / Select: Cycle secondary action (e.g. Eat -> Drop) (#13110 R13110-1)
        if (latestWorldsHotbar?.open) return false;
        focusPackGrid();
        packNav('another', { count: 1 });
        return true;
      case 'button-3': // Y: Cycle filter
        focusPackGrid();
        packNav('filter', { count: 1 });
        return true;
      case CONTROLLER.previousPage: // LT: Pick half
        focusPackGrid();
        packNav('pick', { count: 1 });
        return true;
      case CONTROLLER.nextPage: // RT: Turn side (Pack <-> Worn / Sled / Container)
        focusPackGrid();
        packNav('turn');
        return true;
      case 'button-10': // L3: Sort pack
        focusPackGrid();
        packNav('sort');
        return true;
      case 'button-11': // R3: Send to hotbar
        focusPackGrid();
        packNav('to-hotbar');
        return true;
      default:
        return false;
    }
  };

  const SCREEN_SHORTCUTS: readonly ScreenTab[] = ['pack', 'character', 'fieldcraft', 'journal'];
  const OPENING_PRESS_MS = 200;
  let openedViaProjectionAt = -Infinity;

  const canOpenFromProjection = (): boolean =>
    !layers.loading && !layers.menu && !layers.options && !layers.title && !layers.town && !layers.ring && !layers.developer && !isBlockedByWorldOrTitle();

  const canTriggerShortcut = (): boolean => !layers.use && canOpenFromProjection();

  const onKey = (event: KeyboardEvent): void => {
    if (event.repeat || !canTriggerShortcut()) return;
    for (const tab of SCREEN_SHORTCUTS) {
      if (!bindings.matchesKey(tab, event.code)) continue;
      event.preventDefault();
      if (dialog.open && activeTab === tab && performance.now() - openedViaProjectionAt < OPENING_PRESS_MS) return;
      show(tab);
      return;
    }
  };

  const onPointerDown = (event: PointerEvent): void => {
    if (!canTriggerShortcut()) return;
    for (const tab of SCREEN_SHORTCUTS) {
      if (!bindings.matchesMouse(tab, event.button)) continue;
      // Never intercept normal primary left-click on controls inside the already-open Player Menu dialog.
      if (dialog.open && event.button === 0 && event.target instanceof Element && dialog.contains(event.target) && event.target !== dialog) return;
      event.preventDefault();
      if (dialog.open && activeTab === tab && performance.now() - openedViaProjectionAt < OPENING_PRESS_MS) return;
      show(tab);
      return;
    }
  };

  const handleShortcutButton = (btn: string): boolean => {
    if (!canTriggerShortcut()) return false;
    for (const tab of SCREEN_SHORTCUTS) {
      if (!bindings.matchesButton(tab, btn)) continue;
      if (dialog.open && activeTab === tab && performance.now() - openedViaProjectionAt < OPENING_PRESS_MS) return true;
      show(tab);
      return true;
    }
    return false;
  };

  window.addEventListener('keydown', onKey, true);
  window.addEventListener('pointerdown', onPointerDown, true);
  latest = projection === undefined ? null : projectionValues(projection.current());
  let lastScreenOpenSeq: number = (latest === null ? null : number(latest, 'screenOpenSequence')) ?? 0;
  const unsubscribe = projection?.subscribe((envelope) => {
    latest = projectionValues(envelope);
    const openSeq = latest === null ? null : number(latest, 'screenOpenSequence');
    if (openSeq !== null && openSeq > lastScreenOpenSeq) {
      lastScreenOpenSeq = openSeq;
      const target = latest === null ? null : text(latest, 'screenOpenTarget');
      if (target === 'sled' && canOpenFromProjection()) {
        openedViaProjectionAt = performance.now();
        selectTab('pack', true);
      } else if (target !== null && SCREEN_SHORTCUTS.includes(target as ScreenTab) && canOpenFromProjection()) {
        openedViaProjectionAt = performance.now();
        show(target as ScreenTab);
      }
    }
    draw();
  });
  draw();

  const isVisibleInDialog = (el: HTMLElement, view: DOMRect): boolean => {
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0 && r.bottom > view.top + 1 && r.top < view.bottom - 1;
  };

  const isFullyVisibleInDialog = (el: HTMLElement, view: DOMRect): boolean => {
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0 && r.top >= view.top && r.bottom <= view.bottom;
  };

  const pageScroll = (direction: -1 | 1): void => {
    if (!dialog.open) return;
    const maxScroll = Math.max(0, dialog.scrollHeight - dialog.clientHeight);
    if (maxScroll <= 0) return;
    const step = Math.max(120, Math.round(dialog.clientHeight * 0.7));
    dialog.scrollTop = Math.max(0, Math.min(maxScroll, dialog.scrollTop + direction * step));
    scrollbar.update();
    // Never leave an offscreen button focused after page scrolling so A cannot activate scrolled-away controls (#11784 R11784-18).
    const active = doc.activeElement instanceof HTMLElement && dialog.contains(doc.activeElement) ? doc.activeElement : null;
    const view = dialog.getBoundingClientRect();
    if (active && !isVisibleInDialog(active, view)) {
      const all = Array.from(dialog.querySelectorAll<HTMLElement>(FOCUSABLE));
      const full = all.filter((el) => isFullyVisibleInDialog(el, view));
      const candidates = full.length > 0 ? full : all.filter((el) => isVisibleInDialog(el, view));
      const next = direction > 0 ? candidates[0] : candidates[candidates.length - 1];
      if (next) next.focus({ preventScroll: true });
      else active.blur();
    }
  };

  const pageHint = (): string | null =>
    dialog.open && dialog.scrollHeight > dialog.clientHeight + 2 ? 'Scroll' : null;

  return {
    dialog,
    isOpen: () => dialog.open,
    isPaused: () => paused,
    activeTab: () => activeTab,
    open: show,
    pause,
    close,
    stepTab,
    pageScroll,
    pageHint,
    initialFocus,
    handleShortcutButton,
    handlePackKey,
    handlePackButton,
    setSuspended(next: boolean) {
      if (suspended === next) return;
      suspended = next;
      if (suspended && dialog.open) dialog.close();
      else if (!suspended && activeTab !== null && !dialog.open) {
        dialog.showModal();
        if (activeTab === 'pack') focusPackGrid();
        scrollbar.update();
      }
      syncFullscreenClass();
    },
    dispose() {
      unsubscribe?.();
      window.removeEventListener('keydown', onKey, true);
      window.removeEventListener('pointerdown', onPointerDown, true);
      onPackOpenChange?.(false);
      host.classList.remove('is-fullscreen-dialog');
      openLayer('menu', false);
      openLayer('screen', false);
      scrollbar.dispose();
      sysDebugStarts.dispose();
      worldsPack.dispose();
      worldsHotbar.dispose();
      if (dialog.open) dialog.close();
      dialog.remove();
    },
  };
}
