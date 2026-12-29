import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { ACTION_CONTRACT, ACTION_INTENT } from './actions.js';
import { createLiveBindings, RADIAL_ACTIONS, type LiveBindings } from './bindings.js';
import { isolateEvents } from './dom.js';
import { number, projectionValues, text, type Values } from './hud.js';
import { layers, open as openLayer } from './layers.js';
import { DIRECTION_EVENT } from './navigation.js';
import { readProjectedPrompt, readProjectedRadialContext } from './projection.js';
import { redraw } from './redraw.js';

/**
 * Guard window after C# opens the radial from locked gameplay via `radialOpenSequence`: a controller
 * button pressed event arriving within this window is the same press transitioning into interface mode,
 * not a second press asking to close the radial (after rusty-dagger's `OPENING_PRESS_MS`).
 */
const OPENING_PRESS_MS = 200;

/** Minimum pointer travel (px) after radial open before zero-delta pointer motion counts as deliberate steering. */
const POINTER_STEER_PX = 4;

/** Radial command item: either executes an action or pushes a nested submenu onto the ring. */
export interface CommandRadialEntry {
  readonly id: string;
  readonly label: string;
  readonly glyph: string;
  readonly available: boolean;
  readonly reason?: string;
  readonly run?: () => void;
  readonly submenuTitle?: string;
  readonly submenu?: readonly CommandRadialEntry[];
}

export interface CommandRadialHost {
  readonly openPack: () => void;
  readonly openCharacter: () => void;
  readonly openFieldcraft: () => void;
  readonly openJournal: () => void;
  readonly openWorldMap: () => void;
  readonly openMenu: () => void;
  readonly openCastingRing: () => void;
  readonly isWorldMapOpen: () => boolean;
  readonly bindings?: LiveBindings;
}

export interface CommandRadial {
  readonly dialog: HTMLDialogElement;
  isOpen(): boolean;
  open(source?: 'pointer' | 'key' | 'button'): void;
  close(): void;
  back(): void;
  toggle(): void;
  /** Handles a radial toggle button press (Pad Y / Select) while open, ignoring opening-press bounce. */
  consumeToggleButton(): boolean;
  /** Handles Pad Y / Select release: selects the steered command on hold-release, or keeps open on tap. */
  releaseToggleButton(): void;
  setSuspended(suspended: boolean): void;
  dispose(): void;
}

/**
 * Computes which radial command index a pointer/stick offset (dx, dy) points at, clockwise from
 * straight up (0 = top). Returns null when inside `innerRadius` or outside `outerRadius`.
 */
export function radialIndexAt(dx: number, dy: number, count: number, innerRadius: number, outerRadius = Infinity): number | null {
  if (count <= 0) return null;
  const dist = Math.hypot(dx, dy);
  if (dist < innerRadius || dist > outerRadius) return null;
  const turn = (Math.atan2(dx, -dy) / (2 * Math.PI) + 1) % 1;
  return Math.round(turn * count) % count;
}

/**
 * Controller-friendly Command Radial (after rusty-dagger's `radial.ts` and `wiki/wandering-years/game-ui.md`).
 *
 * Serves as the authorized quick-action and experimental-feature hub so new menus and actions have
 * a clean home without HUD clutter or obscure hotkeys. Supports mouse bearing selection, keyboard
 * arrows/Enter/hold-release, controller D-pad/stick/A/B, and nested submenus.
 */
export function mountCommandRadial(
  host: HTMLElement,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  callbacks: CommandRadialHost,
): CommandRadial {
  const doc = host.ownerDocument;
  const bindings = callbacks.bindings ?? createLiveBindings(undefined);
  const claim = (data: Readonly<Record<string, string | number>>): void => {
    intents?.claim(ACTION_INTENT, { kind: 'product-payload', contract: ACTION_CONTRACT, data });
  };

  const dialog = doc.createElement('dialog');
  dialog.className = 'wy-cmd-radial-dialog';
  dialog.setAttribute('aria-label', 'Command radial');
  dialog.setAttribute('data-rusty-ui-interactive', '');
  isolateEvents(dialog);
  dialog.addEventListener('cancel', (event) => { event.preventDefault(); back(); });

  const stage = doc.createElement('div');
  stage.className = 'wy-cmd-radial';

  const ring = doc.createElement('div');
  ring.className = 'wy-cmd-radial-ring';
  ring.setAttribute('role', 'menu');
  ring.setAttribute('aria-label', 'Quick commands');

  const centre = doc.createElement('div');
  centre.className = 'wy-cmd-radial-centre wy-frame';
  const subTitle = doc.createElement('span');
  subTitle.className = 'wy-cmd-radial-sub';
  const label = doc.createElement('strong');
  label.className = 'wy-cmd-radial-label';
  label.setAttribute('aria-live', 'polite');
  const reason = doc.createElement('p');
  reason.className = 'wy-cmd-radial-reason';
  const meta = doc.createElement('div');
  meta.className = 'wy-cmd-radial-meta';
  const placeLine = doc.createElement('span');
  placeLine.className = 'wy-cmd-radial-place';
  const clockLine = doc.createElement('span');
  const weatherLine = doc.createElement('span');
  const loadLine = doc.createElement('span');
  meta.append(placeLine, clockLine, weatherLine, loadLine);
  centre.append(subTitle, label, reason, meta);

  stage.append(ring, centre);
  dialog.append(stage);
  host.append(dialog);

  let latest: Values | null = null;
  let openedAt = 0;
  let openedViaProjection = false;
  let holdingOpen: 'key' | 'button' | null = null;
  let steered = false;
  let lastPointer: { readonly x: number; readonly y: number } | null = null;
  let pointerOrigin: { readonly x: number; readonly y: number } | null = null;
  let pointerMoved = false;
  let submenuPath: string[] = [];
  let buttons: HTMLButtonElement[] = [];

  const rootCommands = (values: Values | null): readonly CommandRadialEntry[] => {
    const radialCtx = values !== null ? readProjectedRadialContext(values) : null;
    const prompt = values !== null ? readProjectedPrompt(values) : null;
    const isNight = values !== null && number(values, 'night') === 1;
    const restAllowed = radialCtx !== null ? radialCtx.restAllowed : isNight;
    const restReason = radialCtx !== null
      ? radialCtx.restReason
      : (isNight ? '' : 'Can only rest at night');
    const canEnter = radialCtx !== null ? radialCtx.enterAllowed : (values !== null && number(values, 'dungeonCanEnter') === 1);
    const canLeave = radialCtx !== null ? radialCtx.leaveAllowed : (values !== null && number(values, 'dungeonCanLeave') === 1);
    const caveReason = radialCtx !== null ? radialCtx.caveReason : (canEnter || canLeave ? '' : 'No entrance or exit in reach.');
    const undoAllowed = radialCtx !== null ? radialCtx.undoAllowed : false;
    const undoReason = radialCtx !== null
      ? radialCtx.undoReason
      : (undoAllowed ? '' : 'Nothing to undo.');
    const composed = values !== null ? (text(values, 'castComposed') ?? '') : '';
    const hasFormula = composed !== '' && composed !== 'none';
    const weaponReady = values === null || (number(values, 'weaponReady') ?? 1) === 1;

    const passageLabel = canLeave ? 'Leave Cave' : 'Enter Cave';
    const passageAvailable = canEnter || canLeave;

    const commands: CommandRadialEntry[] = [];
    // Contextual Talk sector when C# projects a town-keeper prompt so mouse-only players can act on it (#11785 R11785-21).
    if (prompt?.action === 'talk') {
      commands.push({
        id: 'talk',
        label: prompt.label || 'Talk',
        glyph: 'TK',
        available: intents !== undefined,
        run: () => { close(); claim({ action: 'talk' }); },
      });
    }

    commands.push(
      {
        id: 'pack',
        label: 'Pack',
        glyph: 'PK',
        available: true,
        run: () => { close(true); callbacks.openPack(); },
      },
      {
        id: 'character',
        label: 'Character',
        glyph: 'CH',
        available: true,
        run: () => { close(true); callbacks.openCharacter(); },
      },
      {
        id: 'fieldcraft',
        label: 'Fieldcraft',
        glyph: 'FC',
        available: true,
        run: () => { close(true); callbacks.openFieldcraft(); },
      },
      {
        id: 'journal',
        label: 'Journal & Map',
        glyph: 'JM',
        available: true,
        run: () => { close(true); callbacks.openJournal(); },
      },
      {
        id: 'world-map',
        label: 'World Map',
        glyph: 'WM',
        available: true,
        run: () => { close(); callbacks.openWorldMap(); },
      },
      {
        id: 'rest',
        label: 'Rest',
        glyph: 'RS',
        available: intents !== undefined && restAllowed,
        reason: restAllowed ? '' : restReason,
        run: () => { close(); claim({ action: 'rest' }); },
      },
      {
        id: 'passage',
        label: passageLabel,
        glyph: 'CV',
        available: intents !== undefined && passageAvailable,
        reason: passageAvailable ? '' : caveReason,
        run: () => { close(); claim({ action: canLeave ? 'leave' : 'enter' }); },
      },
      {
        id: 'tools',
        label: 'Field Tools',
        glyph: 'TL',
        available: true,
        submenuTitle: 'Field Tools',
        submenu: [
          {
            id: 'ready-weapon',
            label: weaponReady ? 'Put Away Weapon' : 'Ready Weapon',
            glyph: 'WP',
            available: intents !== undefined,
            run: () => { close(); claim({ action: 'ready-weapon' }); },
          },
          {
            id: 'casting-ring',
            label: 'Casting Ring',
            glyph: '☰',
            available: true,
            run: () => { close(true); callbacks.openCastingRing(); },
          },
          {
            id: 'cast-ready',
            label: 'Cast Formula',
            glyph: 'CS',
            available: intents !== undefined && hasFormula,
            reason: hasFormula ? '' : 'Compose a formula in the Casting Ring first.',
            run: () => { close(); claim({ action: 'cast' }); },
          },
          {
            id: 'undo-build',
            label: 'Undo Build',
            glyph: 'UN',
            available: intents !== undefined && undoAllowed,
            reason: undoAllowed ? '' : undoReason,
            run: () => { close(); claim({ action: 'undo' }); },
          },
          {
            id: 'light-charge',
            label: 'Light Charge',
            glyph: 'LC',
            available: intents !== undefined,
            run: () => { close(); claim({ action: 'light-charge' }); },
          },
          {
            id: 'throw-charge',
            label: 'Throw Charge',
            glyph: 'TC',
            available: intents !== undefined,
            run: () => { close(); claim({ action: 'throw-charge' }); },
          },
          {
            id: 'place-keg',
            label: 'Place Powder Keg',
            glyph: 'KG',
            available: intents !== undefined,
            run: () => { close(); claim({ action: 'place-keg' }); },
          },
          {
            id: 'back-root',
            label: 'Back',
            glyph: '←',
            available: true,
            run: () => { back(); },
          },
        ],
      },
      {
        id: 'menu',
        label: 'Pause Menu',
        glyph: 'MN',
        available: true,
        run: () => { close(); callbacks.openMenu(); },
      },
    );
    return commands;
  };

  const activeLevel = (): { readonly title: string; readonly items: readonly CommandRadialEntry[] } => {
    let title = 'Commands';
    let items = rootCommands(latest);
    for (const id of submenuPath) {
      const match = items.find((entry) => entry.id === id && entry.submenu && entry.submenu.length > 0);
      if (!match || !match.submenu) break;
      title = match.submenuTitle ?? match.label;
      items = match.submenu;
    }
    return { title, items };
  };

  const describe = (entry: CommandRadialEntry | undefined): void => {
    const level = activeLevel();
    subTitle.textContent = level.title;
    label.textContent = entry?.label ?? level.title;
    reason.textContent = entry !== undefined && !entry.available ? (entry.reason ?? 'Unavailable') : '';
    reason.hidden = reason.textContent === '';
  };

  const execute = (entry: CommandRadialEntry | undefined): void => {
    if (!entry || !entry.available) return;
    if (entry.submenu && entry.submenu.length > 0) {
      submenuPath = [...submenuPath, entry.id];
      drawRing();
      buttons[0]?.focus({ preventScroll: true });
      return;
    }
    entry.run?.();
  };

  const drawCentreMeta = (): void => {
    if (latest === null) {
      placeLine.textContent = '';
      clockLine.textContent = '';
      weatherLine.textContent = '';
      loadLine.textContent = '';
      return;
    }
    const radialCtx = readProjectedRadialContext(latest);
    placeLine.textContent = radialCtx?.place ?? '';
    placeLine.hidden = placeLine.textContent === '';

    const time = text(latest, 'worldTime') ?? '';
    const night = number(latest, 'night') === 1;
    clockLine.textContent = time ? `${time}${night ? ' · Night' : ''}` : '';

    const weather = text(latest, 'weather') ?? '';
    const sheltered = number(latest, 'sheltered') === 1;
    weatherLine.textContent = weather ? `${weather}${sheltered ? ' · Sheltered' : ''}` : 'Clear skies';

    const load = number(latest, 'packLoad');
    const limit = number(latest, 'packLimit');
    loadLine.textContent = load !== null && limit !== null ? `Pack ${load} / ${limit}` : '';
  };

  const drawRing = (): void => {
    const level = activeLevel();
    const items = level.items;
    const sig = `${level.title}:${items.map((c) => `${c.id}|${c.label}|${c.available ? 1 : 0}|${c.reason ?? ''}`).join(';')}`;
    redraw(ring, sig, () => {
      buttons = items.map((entry, index) => {
        const btn = doc.createElement('button');
        btn.type = 'button';
        btn.className = 'wy-radial-command';
        if (!entry.available) btn.classList.add('is-unavailable');
        btn.dataset.command = entry.id;
        btn.dataset.redrawKey = `cmd-${entry.id}`;
        btn.setAttribute('role', 'menuitem');
        btn.setAttribute('aria-disabled', String(!entry.available));

        const angle = (index / items.length) * 2 * Math.PI;
        btn.style.left = `${50 + Math.sin(angle) * 39}%`;
        btn.style.top = `${50 - Math.cos(angle) * 39}%`;

        const glyph = doc.createElement('span');
        glyph.className = 'wy-radial-glyph';
        glyph.textContent = entry.glyph;
        const caption = doc.createElement('span');
        caption.className = 'wy-radial-caption';
        caption.textContent = entry.label;
        btn.append(glyph, caption);

        btn.addEventListener('pointerenter', () => {
          if (!pointerMoved || holdingOpen === 'button') return;
          steered = true;
          btn.focus({ preventScroll: true });
        });
        btn.addEventListener('focus', () => describe(items[index]));
        btn.addEventListener('click', (event) => { event.stopPropagation(); execute(items[index]); });
        return btn;
      });
      ring.replaceChildren(...buttons);
    });
    drawCentreMeta();
    const focusedIdx = buttons.indexOf(doc.activeElement as HTMLButtonElement);
    describe(focusedIdx >= 0 ? items[focusedIdx] : items[0]);
  };

  let wantOpen = false;
  let suspended = false;
  let heldKeyCode: string | null = null;

  const close = (handover = false): void => {
    if (!wantOpen && !dialog.open) return;
    wantOpen = false;
    openedViaProjection = false;
    holdingOpen = null;
    heldKeyCode = null;
    steered = false;
    pointerOrigin = null;
    pointerMoved = false;
    submenuPath = [];
    if (dialog.open) dialog.close();
    if (handover) layers.ring = false;
    else openLayer('ring', false);
  };

  const back = (): void => {
    if (!dialog.open) return;
    if (submenuPath.length > 0) {
      submenuPath = submenuPath.slice(0, -1);
      drawRing();
      buttons[0]?.focus({ preventScroll: true });
      return;
    }
    close();
  };

  const open = (source: 'pointer' | 'key' | 'button' = 'pointer', fromProjection = false): void => {
    if (wantOpen || dialog.open || layers.developer) return;
    wantOpen = true;
    openedViaProjection = fromProjection;
    holdingOpen = source === 'key' || source === 'button' ? source : null;
    steered = false;
    pointerOrigin = lastPointer;
    pointerMoved = false;
    submenuPath = [];
    openedAt = performance.now();
    if (fromProjection || source === 'button') host.classList.add('keyed-navigation', 'controller-navigation');
    if (!suspended) dialog.showModal();
    drawRing();
    buttons[0]?.focus({ preventScroll: true });
    openLayer('ring', true);
  };

  const toggle = (): void => {
    if (dialog.open) close();
    else open('pointer');
  };

  const consumeToggleButton = (): boolean => {
    if (!dialog.open) return false;
    if (openedViaProjection && performance.now() - openedAt < OPENING_PRESS_MS) return true;
    close();
    return true;
  };

  const acceptHeldSelection = (): void => {
    if (!dialog.open || !steered) return;
    const idx = buttons.indexOf(doc.activeElement as HTMLButtonElement);
    if (idx >= 0) execute(activeLevel().items[idx]);
    else close();
  };

  const releaseToggleButton = (): void => {
    openedViaProjection = false;
    if (!dialog.open || holdingOpen !== 'button') return;
    holdingOpen = null;
    acceptHeldSelection();
  };

  const commandAtEvent = (event: MouseEvent, clampOuter: boolean): number | null => {
    const box = stage.getBoundingClientRect();
    const dx = event.clientX - (box.left + box.width / 2);
    const dy = event.clientY - (box.top + box.height / 2);
    const inner = centre.offsetWidth / 2;
    const outer = clampOuter ? box.width / 2 : Infinity;
    return radialIndexAt(dx, dy, buttons.length, inner, outer);
  };

  // Any keyboard arrow, D-pad, or left-stick navigation while open marks deliberate steering (#11783 R11783-14).
  dialog.addEventListener(DIRECTION_EVENT, () => {
    if (dialog.open) steered = true;
  });

  dialog.addEventListener('click', (event) => {
    if (!dialog.open) return;
    const index = commandAtEvent(event, true);
    if (index !== null) {
      execute(activeLevel().items[index]);
    } else if (event.target === dialog || event.target === stage) {
      back();
    }
  });

  const canOpen = (): boolean =>
    !layers.loading && !layers.menu && !layers.options && !layers.title && !layers.town && !layers.screen && !layers.developer && !callbacks.isWorldMapOpen();

  const onKeyDown = (event: KeyboardEvent): void => {
    if (event.repeat || !bindings.matchesKey(RADIAL_ACTIONS, event.code)) return;
    if (dialog.open) {
      event.preventDefault();
      event.stopImmediatePropagation();
      if (openedViaProjection && performance.now() - openedAt < OPENING_PRESS_MS) return;
      close();
    } else if (canOpen() && !layers.ring) {
      event.preventDefault();
      event.stopImmediatePropagation();
      heldKeyCode = event.code;
      open('key');
    }
  };

  const onKeyUp = (event: KeyboardEvent): void => {
    if (!dialog.open) return;
    const matchedHeldKey = holdingOpen === 'key' && (heldKeyCode !== null ? event.code === heldKeyCode : bindings.matchesKey(RADIAL_ACTIONS, event.code));
    const matchedProjectedKey = openedViaProjection && holdingOpen === 'button' && bindings.matchesKey(RADIAL_ACTIONS, event.code);
    if (!matchedHeldKey && !matchedProjectedKey) return;
    openedViaProjection = false;
    holdingOpen = null;
    heldKeyCode = null;
    // Hold-steer-release quick pick works with both mouse bearing and keyboard arrows (#11783 R11783-14);
    // a quick tap without steering leaves the radial open for tap-to-toggle.
    if (steered) {
      event.preventDefault();
      acceptHeldSelection();
    }
  };

  const onPointerDownGlobal = (event: PointerEvent): void => {
    // Bound mouse button (middle-click by default) opens the Command Radial from locked gameplay (#11784 R11784-2, #12646 R12646-5).
    if (!bindings.matchesMouse(RADIAL_ACTIONS, event.button)) return;
    if (dialog.open) {
      event.preventDefault();
      close();
    } else if (canOpen() && !layers.ring) {
      event.preventDefault();
      open('pointer');
    }
  };

  const onPointerMoveGlobal = (event: PointerEvent): void => {
    if (!dialog.open) {
      lastPointer = { x: event.clientX, y: event.clientY };
      return;
    }
    // Listen on window so fast mouse steering works anywhere along a command's bearing (even outside the 29rem ring).
    // Never let resting mouse position override a gamepad hold-steer-release, and ignore a zero-delta
    // cursor-reveal event at the resting coordinate while accepting immediate deliberate motion (#11783 R11783-14, R11783-17).
    if (holdingOpen === 'button') return;
    const deltaMoved = event.movementX !== 0 || event.movementY !== 0;
    if (pointerOrigin === null) {
      pointerOrigin = { x: event.clientX, y: event.clientY };
      if (!deltaMoved) return;
    } else if (!pointerMoved && !deltaMoved
      && Math.hypot(event.clientX - pointerOrigin.x, event.clientY - pointerOrigin.y) < POINTER_STEER_PX) {
      return;
    }
    pointerMoved = true;
    const index = commandAtEvent(event, false);
    if (index === null) return;
    steered = true;
    buttons[index]?.focus({ preventScroll: true });
  };

  window.addEventListener('keydown', onKeyDown, true);
  window.addEventListener('keyup', onKeyUp, true);
  window.addEventListener('pointerdown', onPointerDownGlobal, true);
  window.addEventListener('pointermove', onPointerMoveGlobal, true);

  latest = projection === undefined ? null : projectionValues(projection.current());
  let lastOpenSeq: number | null = latest === null ? null : number(latest, 'radialOpenSequence');
  const unsubscribe = projection?.subscribe((envelope) => {
    latest = projectionValues(envelope);
    const openSeq = latest === null ? null : number(latest, 'radialOpenSequence');
    if (openSeq !== null) {
      if (lastOpenSeq === null) {
        lastOpenSeq = openSeq;
      } else if (openSeq > lastOpenSeq) {
        lastOpenSeq = openSeq;
        // Pad Y / Select pressed in locked gameplay routes to C#, which bumps radialOpenSequence (#11783).
        if (!dialog.open && canOpen() && !layers.ring) open('button', true);
      }
    }
    if (dialog.open) drawRing();
  });

  return {
    dialog,
    isOpen: () => dialog.open,
    open: (source = 'pointer') => open(source, false),
    close: () => close(false),
    back,
    toggle,
    consumeToggleButton,
    releaseToggleButton,
    setSuspended(next: boolean) {
      if (suspended === next) return;
      suspended = next;
      if (suspended && dialog.open) dialog.close();
      else if (!suspended && wantOpen && !dialog.open) dialog.showModal();
    },
    dispose() {
      unsubscribe?.();
      window.removeEventListener('keydown', onKeyDown, true);
      window.removeEventListener('keyup', onKeyUp, true);
      window.removeEventListener('pointerdown', onPointerDownGlobal, true);
      window.removeEventListener('pointermove', onPointerMoveGlobal, true);
      openLayer('ring', false);
      if (dialog.open) dialog.close();
      dialog.remove();
    },
  };
}
