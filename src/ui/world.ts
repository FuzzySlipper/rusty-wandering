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
  destHelp.textContent = 'North lies toward the far edge. Click the map or pick a place to plot a route; WASD and T move and route to the waypoint.';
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
  journey.append(journeyStatus, journeySupplies, journeyRow, speedRow);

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

  const render = (): void => {
    const values = projectionValues(projection?.current() ?? null);
    if (values === null) return;
    const town = number(values, 'townOpen') === 1;
    const onTitle = number(values, 'menuTitle') === 1;
    hasWorld = number(values, 'menuHasWorld') === 1;
    closeBtn.disabled = !hasWorld;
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

    const source = text(values, 'worldSites') ?? '';
    if (source !== renderedSites) {
      renderedSites = source;
      sites.replaceChildren();
      for (const entry of source.split(';').filter(Boolean)) {
        const [key = '', name = '', detail = '', _x = '', _z = '', kilometres = '', kind = ''] = entry.split('|');
        const wrap = doc.createElement('div');
        wrap.className = 'wy-world-site-entry';
        const visit = button(name);
        visit.className = 'wy-world-site-btn';
        visit.dataset.place = kind;
        const dot = doc.createElement('span');
        dot.className = 'wy-world-site-dot';
        dot.style.background = PLACE_TOKENS[kind] ?? 'var(--mark-seen)';
        visit.prepend(dot);
        visit.addEventListener('click', () => claim({ action: 'travel', place: key }));
        const meta = doc.createElement('small');
        meta.className = 'wy-world-site-meta';
        meta.textContent = `${detail} · ${kilometres} km away`;
        wrap.append(visit, meta);
        sites.append(wrap);
      }
      destScrollbar.update();
    }

    if (visibilityChanged || hadEvent !== eventDialog.open) onStateChange?.();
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
