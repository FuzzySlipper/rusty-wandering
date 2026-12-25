import type { RustyApplicationUiIntentsPort, RustyApplicationUiPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { button, isolateEvents } from './dom.js';
import { number, projectionValues, text } from './hud.js';
import { open as openLayer } from './layers.js';
import { mountScrollbar } from './scrollbar.js';

export const WORLD_INTENT = 'craftsurvive.world';
export const WORLD_CONTRACT = 'craftsurvive.world.action.v1';

const PLACE_TOKENS: Readonly<Record<string, string>> = {
  home: 'var(--mark-home)',
  visited: 'var(--mark-visited)',
  seen: 'var(--mark-seen)',
  entrance: 'var(--mark-entrance)',
  sled: 'var(--mark-sled)',
  town: 'var(--mark-town)',
  boat: 'var(--mark-boat)',
};

export interface WorldMapSurface {
  readonly screen: HTMLElement;
  readonly eventDialog: HTMLDialogElement;
  isOpen(): boolean;
  hasEvent(): boolean;
  open(): void;
  close(): void;
  dispose(): void;
}

/**
 * 3D World Map & Expedition HUD. The map itself is Engine terrain rendered behind this UI.
 * Purges the old floating top-center `World` button from gameplay HUD (opened via Journal/Map,
 * Pause Menu, or Phase 2's Command Radial) and strips raw seed/coordinate debug chrome.
 */
export function mountWorld(
  host: HTMLElement,
  playHud: HTMLElement,
  ui: RustyApplicationUiPort,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  onStateChange?: () => void,
): WorldMapSurface {
  const doc = host.ownerDocument;
  let freedCursor = false;

  const freeCursor = (free: boolean): void => {
    if (free === freedCursor) return;
    freedCursor = free;
    openLayer('scene', free);
    ui.setCursorMode(free ? 'unlocked' : 'pointer-lock');
    if (!free) ui.focusGameplay();
  };

  const claim = (data: Readonly<Record<string, string | number>>): void => {
    intents?.claim(WORLD_INTENT, { kind: 'product-payload', contract: WORLD_CONTRACT, data });
    // Keep keyboard/controller focus on World Map buttons while the map stays open (#11782 R11782-3).
    // Gameplay canvas focus returns cleanly via freeCursor(false) when leaving the map.
  };

  const screen = doc.createElement('section');
  screen.className = 'wy-world-screen';
  screen.setAttribute('aria-label', 'World map');
  screen.hidden = true;

  const heading = doc.createElement('header');
  heading.className = 'wy-world-header wy-frame';
  const title = doc.createElement('strong');
  title.className = 'wy-world-title';
  title.textContent = 'The Wider World';
  const identity = doc.createElement('span');
  identity.className = 'wy-world-identity';
  const closeBtn = button('Explore here');
  closeBtn.addEventListener('click', () => claim({ action: 'close' }));
  heading.append(title, identity, closeBtn);

  const destinations = doc.createElement('nav');
  destinations.className = 'wy-world-destinations wy-frame';
  destinations.setAttribute('aria-label', 'Known places');
  const destTitle = doc.createElement('h3');
  destTitle.textContent = 'Known Places';
  const destHelp = doc.createElement('p');
  destHelp.className = 'wy-world-help';
  destHelp.textContent = 'North lies toward the far edge. Click the map or pick a place to plot a route; WASD/T or Right Stick/X move and route the waypoint; Q/E/R/F/Z/X, right-drag/wheel, or LB + Right Stick and LT/RT steer the camera.';
  const sites = doc.createElement('div');
  sites.className = 'wy-world-sites';
  destinations.append(destTitle, destHelp, sites);
  const destScrollbar = mountScrollbar(destinations);

  const journey = doc.createElement('section');
  journey.className = 'wy-world-journey wy-frame';
  journey.setAttribute('aria-label', 'Journey');
  const journeyStatus = doc.createElement('p');
  const journeySupplies = doc.createElement('p');
  journeySupplies.className = 'wy-muted';
  const journeyWarning = doc.createElement('p');
  journeyWarning.className = 'wy-status-line';
  journeyWarning.setAttribute('role', 'status');
  journeyWarning.hidden = true;
  const travelButtons: Record<string, HTMLButtonElement> = {};
  const journeyRow = doc.createElement('div');
  journeyRow.className = 'wy-world-actions';
  for (const [action, label] of [
    ['go', 'Set out'],
    ['pause', 'Pause'],
    ['halt', 'Halt'],
    ['camp', 'Camp'],
    ['waypoint', 'Route to waypoint'],
    ['home', 'Set home here'],
    ['raft', 'Build raft'],
    ['canoe', 'Build canoe'],
  ] as const) {
    const control = button(label);
    control.addEventListener('click', () => claim({ action }));
    travelButtons[action] = control;
    journeyRow.append(control);
  }

  const speedRow = doc.createElement('div');
  speedRow.className = 'wy-world-speeds';
  const speedLabel = doc.createElement('span');
  speedLabel.className = 'wy-field-label';
  speedLabel.textContent = 'Pace';
  speedRow.append(speedLabel);
  const speedButtons: HTMLButtonElement[] = [];
  for (const speed of [1, 2, 4] as const) {
    const control = button(`×${speed}`);
    control.dataset.speed = String(speed);
    control.addEventListener('click', () => claim({ action: 'speed', speed }));
    speedButtons.push(control);
    speedRow.append(control);
  }
  journey.append(journeyStatus, journeySupplies, journeyWarning, journeyRow, speedRow);

  // Travel event card: top-layer paper <dialog> so navigation traps focus cleanly until answered.
  const eventDialog = doc.createElement('dialog');
  eventDialog.className = 'wy-world-event wy-frame';
  eventDialog.dataset.surface = 'paper';
  eventDialog.setAttribute('role', 'alertdialog');
  eventDialog.setAttribute('aria-label', 'Travel event');
  eventDialog.setAttribute('data-rusty-ui-interactive', '');
  isolateEvents(eventDialog);
  eventDialog.addEventListener('cancel', (event) => event.preventDefault());
  const eventTitle = doc.createElement('h3');
  const eventText = doc.createElement('p');
  const eventChoices = doc.createElement('div');
  eventChoices.className = 'wy-world-event-choices';
  eventDialog.append(eventTitle, eventText, eventChoices);

  const status = doc.createElement('p');
  status.className = 'wy-world-status wy-frame';
  status.setAttribute('role', 'status');
  status.hidden = true;

  for (const panel of [heading, destinations, status, journey]) {
    panel.setAttribute('data-rusty-ui-interactive', '');
    isolateEvents(panel);
  }
  screen.append(heading, destinations, status, journey);
  host.append(screen, eventDialog);

  let visible = false;
  let hasWorld = false;
  let renderedEvent = '';
  let renderedSites = '';
  const siteNodes = new Map<string, { readonly wrap: HTMLElement; readonly visit: HTMLButtonElement; readonly dot: HTMLElement; readonly label: Text; readonly meta: HTMLElement }>();

  const render = (): void => {
    const values = projectionValues(projection?.current() ?? null);
    if (values === null) return;
    const town = number(values, 'townOpen') === 1;
    const onTitle = number(values, 'menuTitle') === 1;
    hasWorld = number(values, 'menuHasWorld') === 1;
    const focusedInsideMap = visible && doc.activeElement instanceof HTMLElement && screen.contains(doc.activeElement);
    const focusedWasTravel = focusedInsideMap && doc.activeElement instanceof HTMLElement && journey.contains(doc.activeElement);
    const preparing = number(values, 'worldPreparing') === 1;
    closeBtn.disabled = !hasWorld || preparing;
    const nowVisible = number(values, 'worldMapOpen') === 1 && !town && !onTitle;
    const visibilityChanged = nowVisible !== visible;
    visible = nowVisible;
    screen.hidden = !visible;
    playHud.hidden = visible || town || onTitle;
    freeCursor(visible || town);

    const km = ((number(values, 'worldSize') ?? 0) / 1000).toFixed(1);
    identity.textContent = `Frontier expanse · ${km} km across`;

    const msg = text(values, 'worldMessage') ?? '';
    status.textContent = msg;
    status.hidden = msg.length === 0;

    const phase = text(values, 'worldTravelPhase') ?? 'idle';
    journeyStatus.textContent = text(values, 'worldTravel') ?? '';
    journeySupplies.textContent = text(values, 'worldTravelSupplies') ?? '';
    const warning = text(values, 'worldTravelWarning') ?? '';
    if (journeyWarning.textContent !== warning) journeyWarning.textContent = warning;
    journeyWarning.hidden = warning === '';

    const eventSource = visible ? (text(values, 'worldTravelEvent') ?? '') : '';
    const hadEvent = eventDialog.open;
    if (eventSource !== renderedEvent) {
      renderedEvent = eventSource;
      if (eventSource !== '') {
        const [kind = '', headingText = '', bodyText = '', choicesText = ''] = eventSource.split('|');
        eventDialog.dataset.event = kind;
        eventTitle.textContent = headingText;
        eventText.textContent = bodyText;
        eventChoices.replaceChildren(...choicesText.split(',').filter(Boolean).map((entry) => {
          const split = entry.indexOf(':');
          const answer = button(entry.slice(split + 1));
          answer.dataset.choice = entry.slice(0, split);
          answer.addEventListener('click', () => claim({ action: 'event', choice: entry.slice(0, split) }));
          return answer;
        }));
      }
    }
    if (eventSource !== '' && !eventDialog.open) eventDialog.showModal();
    else if (eventSource === '' && eventDialog.open) eventDialog.close();

    journey.hidden = (text(values, 'worldSites') ?? '') === '';
    const go = travelButtons['go'];
    const pause = travelButtons['pause'];
    const halt = travelButtons['halt'];
    if (go) {
      go.disabled = eventSource !== '' || !(phase === 'planned' || phase === 'paused');
      go.textContent = phase === 'paused' ? 'Resume' : 'Set out';
    }
    if (pause) pause.disabled = phase !== 'travelling';
    if (halt) halt.disabled = phase === 'idle' || phase === 'arrived';

    const speed = number(values, 'worldTravelSpeed') ?? 1;
    for (const control of speedButtons) {
      const chosen = Number(control.dataset.speed) === speed;
      control.setAttribute('aria-pressed', String(chosen));
    }

    // Reuse Known Places buttons by place key so travel distance updates never destroy keyboard/controller focus (#11782 R11782-7).
    const source = text(values, 'worldSites') ?? '';
    let sitesChanged = false;
    if (source !== renderedSites) {
      renderedSites = source;
      sitesChanged = true;
      const seenKeys = new Set<string>();
      const ordered: HTMLElement[] = [];
      for (const entry of source.split(';').filter(Boolean)) {
        const [key = '', name = '', detail = '', _x = '', _z = '', kilometres = '', kind = ''] = entry.split('|');
        seenKeys.add(key);
        let row = siteNodes.get(key);
        if (row === undefined) {
          const wrap = doc.createElement('div');
          wrap.className = 'wy-world-site-entry';
          const visit = button('');
          visit.className = 'wy-world-site-btn';
          visit.dataset.placeKey = key;
          const dot = doc.createElement('span');
          dot.className = 'wy-world-site-dot';
          const label = doc.createTextNode(name);
          visit.append(dot, label);
          visit.addEventListener('click', () => claim({ action: 'travel', place: key }));
          const meta = doc.createElement('small');
          meta.className = 'wy-world-site-meta';
          wrap.append(visit, meta);
          row = { wrap, visit, dot, label, meta };
          siteNodes.set(key, row);
        }
        row.visit.dataset.place = kind;
        row.dot.style.background = PLACE_TOKENS[kind] ?? 'var(--mark-seen)';
        if (row.label.nodeValue !== name) row.label.nodeValue = name;
        const metaText = `${detail} · ${kilometres} km away`;
        if (row.meta.textContent !== metaText) row.meta.textContent = metaText;
        ordered.push(row.wrap);
      }
      for (const key of [...siteNodes.keys()]) {
        if (!seenKeys.has(key)) {
          siteNodes.get(key)?.wrap.remove();
          siteNodes.delete(key);
        }
      }
      // Only reorder DOM if child list differs so the focused button stays undisturbed.
      const needsOrder = sites.children.length !== ordered.length
        || ordered.some((node, index) => sites.children[index] !== node);
      if (needsOrder) {
        const focusedKey = doc.activeElement instanceof HTMLElement ? doc.activeElement.dataset.placeKey : undefined;
        for (const node of ordered) sites.append(node);
        if (focusedKey && siteNodes.has(focusedKey)) {
          siteNodes.get(focusedKey)!.visit.focus({ preventScroll: true });
        }
      }
      destScrollbar.update();
    }

    // If a travel/map update disabled or detached the focused map control, hand focus to an enabled map control (#11782 R11782-3, R11782-7).
    let focusRecovered = false;
    if (visible && !eventDialog.open && focusedInsideMap) {
      const current = doc.activeElement;
      const lost = !(current instanceof HTMLElement)
        || !screen.contains(current)
        || (current as HTMLButtonElement).disabled
        || current.closest('[hidden]') !== null;
      if (lost) {
        const preferred = focusedWasTravel
          ? journey.querySelector<HTMLButtonElement>('button:not(:disabled)')
          : null;
        const fallback = preferred ?? screen.querySelector<HTMLButtonElement>('button:not(:disabled)');
        if (fallback !== null) {
          fallback.focus({ preventScroll: true });
          focusRecovered = true;
        }
      }
    }

    if (visibilityChanged || hadEvent !== eventDialog.open || focusRecovered || sitesChanged) onStateChange?.();
  };

  render();
  const unsubscribe = projection?.subscribe(render);

  return {
    screen,
    eventDialog,
    isOpen: () => visible,
    hasEvent: () => eventDialog.open,
    open: () => { freeCursor(true); claim({ action: 'open' }); },
    close: () => { if (hasWorld) claim({ action: 'close' }); },
    dispose() {
      unsubscribe?.();
      destScrollbar.dispose();
      freeCursor(false);
      if (eventDialog.open) eventDialog.close();
      screen.remove();
      eventDialog.remove();
      playHud.hidden = false;
    },
  };
}
