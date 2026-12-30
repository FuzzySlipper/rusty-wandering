import { mountOptionsMenu, readPlayerOptions, type OptionsMenu, type PageOptions } from '@rusty-engine/options-menu';
import type { RustyApplicationUiContext } from '@rusty-engine/product-ui';
import { createLiveBindings, RADIAL_ACTIONS } from './bindings.js';
import { mountCommandRadial } from './command-radial.js';
import { mountConfirm } from './confirm.js';
import { mountDeveloperTools } from './developer.js';
import { mountHotbar } from './hotbar.js';
import { mountInteraction } from './interaction.js';
import { layers, open as openLayer } from './layers.js';
import { mountLoading } from './loading.js';
import { CONTROLLER, mountNavigation } from './navigation.js';
import { mountOverlay } from './overlay.js';
import { mountCastingRing } from './radial.js';
import { projectionValues } from './hud.js';
import { mountScreens } from './screens.js';
import { mountSelectList } from './select-list.js';
import { mountShell } from './shell.js';
import type { SkinAsset } from './skin.js';
import { mountTitleScreen } from './title.js';
import { mountTooltips } from './tooltip.js';
import { mountTown } from './town.js';
import { mountUseMenu } from './use-menu.js';
import { mountWordsLog } from './words-log.js';
import { mountWorld, WORLD_CONTRACT, WORLD_INTENT } from './world.js';
import { mountEscape, type EscapeInputPort, type EscapeLayer } from './worlds/worlds-escape.js';

/** Tab layout and Lighting tab placement for `@rusty-engine/options-menu` (#12646). */
export const WANDERING_OPTIONS_MENU_CONFIG = Object.freeze({
  title: 'Options',
  tabs: ['game', 'video', 'lighting', 'sound', 'controls'] as const,
  place: Object.freeze({
    View: 'game',
    Interface: 'game',
    Lighting: 'lighting',
    Advanced: 'lighting',
  }),
  order: [
    'Interface',
    'View',
    'Display',
    'Quality',
    'Lighting',
    'Advanced',
    'Mouse',
    'Controller',
    'Movement',
    'World',
    'Saving',
    'Combat',
    'Hotbar',
    'Menus',
  ] as const,
  labels: Object.freeze({
    lighting: 'Lighting',
  }),
  hide: [
    'impulse',
    'combat-weapon-1',
    'combat-weapon-2',
    'combat-weapon-3',
    'combat-weapon-4',
  ] as const,
});

const DEFAULT_HOTBAR_LABELS = ['1', '2', '3', '4', '5', '6', '7', '8', '9'] as const;

/**
 * Formats live controls help from Engine `PlayerOptions` bindings and stick choices,
 * separating fixed menu navigation (`Enter`/`A`, `Esc`/`B`) from rebindable gameplay actions (#12646 R12646-3).
 */
export function buildControlsHelp(options: Pick<PageOptions, 'catalogue' | 'label' | 'value'>): string {
  const live = createLiveBindings(options);
  const key = (id: string, fallback: string): string => live.label(id, 'keys', fallback);
  const pad = (id: string, fallback: string): string => live.label(id, 'controller', fallback);

  const slotLabels = DEFAULT_HOTBAR_LABELS.map((fallback, idx) => key(`hotbar-${idx + 1}`, fallback));
  const hotbarSummary = slotLabels.every((label, idx) => label === DEFAULT_HOTBAR_LABELS[idx])
    ? '1-9'
    : slotLabels.join('/');

  const sticksSwapped = live.value('sticksSwapped') === true;
  const moveStick = sticksSwapped ? 'right stick' : 'left stick';
  const lookStick = sticksSwapped ? 'left stick' : 'right stick';

  return `${key('move-forward', 'W')}/${key('move-left', 'A')}/${key('move-backward', 'S')}/${key('move-right', 'D')} and mouse to move and look; `
    + `${key('jump', 'Space')} jumps, ${key('sprint', 'Shift')} sprints, ${key('crouch', 'Ctrl')} crouches (and dives in water); `
    + `${key('use', 'E')} uses what you face (console buttons, town keepers, tower gates, boats, caves); ${key('climb', 'F')} climbs; `
    + `${key('primary', 'Left-Click')} strikes (or digs with a pickaxe in hand), ${key('aim', 'Right-Click')} aims firearms, ${key('ready-weapon', 'V')} readies or puts away weapon; `
    + `${hotbarSummary} or wheel select a hotbar slot and ${key('hotbar-use', 'R')} uses it; `
    + `${key('radial', 'X')} opens the Command Radial (quick commands, character, fieldcraft, map, rest, field tools & provisional casting ring); `
    + `${key('pack', 'I')} opens Pack & Gear, ${key('character', 'U')} opens Character & Status, ${key('fieldcraft', 'K')} opens Fieldcraft, ${key('journal', 'M')} opens Journal & Local Map, \` opens Developer Tools. `
    + `Controller: ${moveStick} moves, ${lookStick} looks, ${pad('jump', 'A')} jumps, ${pad('crouch', 'B')} crouches (and dives in water), `
    + `${pad('use', 'X')} uses what you face, ${pad('climb', 'D-pad Left')} climbs, ${pad('hotbar-prev', 'LB')}/${pad('hotbar-next', 'RB')} step hotbar, `
    + `${pad('hotbar-use', 'D-pad Up')} uses chosen hotbar slot, ${pad('primary', 'RT')} strikes/digs, ${pad('aim', 'LT')} aims, ${pad('radial', 'Y')} opens the Command Radial. `
    + `Menus (fixed): Enter/A selects, Esc/B closes or pauses, [ / ] or LB/RB step tabs, Start pauses.`;
}

/**
 * The DOM companion for Wandering Years.
 *
 * Mounts one game shell (`shell.ts`) with centralized CSS tokens and skin primitives, Engine
 * player options and interface scaling (`@rusty-engine/options-menu`), one shared Engine screen
 * navigation owner (`@rusty-engine/screen-navigation` via `navigation.ts`) across every screen,
 * one interaction-mode owner (`interaction.ts`), and Servo-hardened controls (`select-list`,
 * `tooltip`, `confirm`). Diagnostic UI (`developer.ts`) mounts beside the shell, never inside it.
 */
export function mountProductUi(root: Element, context: RustyApplicationUiContext): Readonly<{ dispose(): void }> {
  let suspendModals = (_open: boolean): void => {};
  let isDeveloperBlocked = (): boolean => false;
  let isEscapePaused = (): boolean => false;
  let lastBackEventConsumed = false;

  const pageOptions = readPlayerOptions(context);
  const liveBindings = createLiveBindings(pageOptions);
  void pageOptions.refresh().catch(() => undefined);

  // Unified Escape / pointer-lock Escape / controller Back (`worlds-escape.ts`, #13195):
  // Mounted BEFORE developer tools, screen navigation, interaction, and options menu so Escape and
  // pointer-lock loss close the topmost open overlay one step at a time with repeat-Escape suppression
  // and never fall through to Pause/Options.
  const escapeLayers: EscapeLayer[] = [];
  const trackEscapeLayer = (layer: EscapeLayer): EscapeLayer => ({
    back() {
      if (!layer.back()) return false;
      lastBackEventConsumed = true;
      return true;
    },
  });
  const escapeInput: EscapeInputPort | undefined = context.input === undefined ? undefined : {
    subscribe: (observer) => context.input!.subscribe((ev) => {
      lastBackEventConsumed = false;
      observer(ev);
    }),
  };
  const escape = mountEscape(root as HTMLElement, {
    layers: escapeLayers,
    paused: () => isEscapePaused(),
    ui: context.ui,
    input: escapeInput,
  });

  // Diagnostic developer tools mount outside the game shell so game skinning never affects them.
  const developer = mountDeveloperTools(
    root,
    context,
    () => buildControlsHelp(pageOptions),
    (open) => suspendModals(open),
    () => isDeveloperBlocked(),
  );
  const { shell, setSkin, dispose: disposeShell } = mountShell(root);
  // Expose live skin-kit hook on the shell element and subscribe to projected `skinAssets` when supplied (#11782 R11782-1, R11782-5).
  const applyProjectedSkin = (envelope: Parameters<typeof projectionValues>[0]): void => {
    const values = projectionValues(envelope);
    if (values === null || !('skinAssets' in values)) return;
    const raw = values['skinAssets'];
    if (Array.isArray(raw)) {
      const assets: SkinAsset[] = [];
      for (const entry of raw) {
        if (entry && typeof entry === 'object' && typeof (entry as { id?: unknown }).id === 'string' && typeof (entry as { source?: unknown }).source === 'string') {
          assets.push(entry as SkinAsset);
        }
      }
      setSkin(assets);
    }
  };
  applyProjectedSkin(context.projection?.current() ?? null);
  const unsubscribeSkin = context.projection?.subscribe(applyProjectedSkin);
  const onSkinEvent = (event: Event): void => {
    const detail = (event as CustomEvent<Iterable<SkinAsset> | null>).detail;
    setSkin(detail ?? []);
  };
  shell.addEventListener('wy-apply-skin', onSkinEvent);

  const playHud = shell.ownerDocument.createElement('div');
  playHud.className = 'wy-play-hud';
  shell.append(playHud);

  const tooltips = mountTooltips(shell);

  let sync = (_focus = false): void => {};

  const confirm = mountConfirm(shell, () => sync());
  const selectList = mountSelectList(shell, () => sync());

  const optionsOverlay = shell.ownerDocument.createElement('div');
  optionsOverlay.className = 'rusty-options-overlay';
  optionsOverlay.dataset.rustyUiInteractive = '';
  optionsOverlay.setAttribute('role', 'dialog');
  optionsOverlay.setAttribute('aria-modal', 'true');
  optionsOverlay.hidden = true;
  shell.append(optionsOverlay);

  let mountedOptions: OptionsMenu | null = null;
  const isOptionsOpen = (): boolean => mountedOptions !== null;
  let openOptions = (_tab?: string): void => {};
  const closeOptions = (): void => {
    if (mountedOptions === null) return;
    mountedOptions.dispose();
    mountedOptions = null;
    optionsOverlay.hidden = true;
    openLayer('options', false);
    sync();
  };

  const openDeveloper = (): void => { if (!developer.isOpen()) void developer.toggle(); };

  const disposeOverlay = mountOverlay(playHud, context.projection);
  const hotbar = mountHotbar(playHud, context.intents, context.projection);
  const wordsLog = mountWordsLog(context.intents, context.projection, {
    host: shell,
    focusGame: (clicked) => {
      if (!context.ui.active()) return;
      context.ui.setInteractionMode('gameplay');
      if (!clicked) context.ui.focusGameplay();
    },
    leaveGame: () => context.ui.setInteractionMode('interface'),
    input: context.input,
  });
  const loading = mountLoading(shell, context.projection, () => sync());
  const world = mountWorld(shell, playHud, context.ui, context.intents, context.projection, () => sync());
  const screens = mountScreens(shell, context.intents, context.projection, {
    onOpenWorldMap: () => world.open(),
    onPackOpenChange: (open) => hotbar.setSuppressed(open),
    openOptions: () => openOptions('game'),
    openDeveloper,
    confirm,
    bindings: liveBindings,
    onStateChange: () => sync(),
  });
  const town = mountTown(shell, context.ui, context.intents, context.projection, context.viewport, wordsLog);
  const castingRing = mountCastingRing(shell, context.intents, context.projection);
  const title = mountTitleScreen(
    shell,
    context.intents,
    context.projection,
    openDeveloper,
    () => openOptions('game'),
    confirm,
    () => sync(),
  );
  const commandRadial = mountCommandRadial(shell, context.intents, context.projection, {
    openPack: () => screens.open('pack'),
    openCharacter: () => screens.open('character'),
    openFieldcraft: () => screens.open('fieldcraft'),
    openJournal: () => screens.open('journal'),
    openWorldMap: () => world.open(),
    openMenu: () => screens.pause(),
    openCastingRing: () => castingRing.open(),
    isWorldMapOpen: () => world.isOpen(),
    bindings: liveBindings,
  });
  const useMenu = mountUseMenu(shell, context.intents, context.projection, {
    bindings: liveBindings,
    busy: () => loading.isOpen() || isOptionsOpen() || confirm.open() || selectList.isOpen() || world.hasEvent()
      || developer.hasKeys() || wordsLog.hasKeys() || screens.isOpen() || town.isOpen() || title.isOpen()
      || commandRadial.isOpen() || castingRing.isOpen(),
    onStateChange: () => sync(),
  });
  // Cover the resting Words log behind screens and menus, leaving it visible in play and beside Town conversation (#13243 R13243-2).
  const isWordsCovered = (devOpen = developer.isOpen()): boolean =>
    title.isOpen()
    || loading.isOpen()
    || screens.isOpen()
    || isOptionsOpen()
    || world.isOpen()
    || world.hasEvent()
    || confirm.open()
    || selectList.isOpen()
    || commandRadial.isOpen()
    || castingRing.isOpen()
    || useMenu.isOpen()
    || devOpen;
  const syncWordsCoverage = (devOpen = developer.isOpen()): void => {
    const inTown = town.isOpen();
    const covered = isWordsCovered(devOpen);
    shell.classList.toggle('is-town', inTown);
    wordsLog.setCovered(covered);
    wordsLog.setUnlocked(!covered && inTown);
  };
  const applyModalSuspension = (devOpen = developer.isOpen()): void => {
    // Keep sibling/background modal <dialog>s suspended while Developer Tools, Options, or a blocking travel/loading modal owns the top layer (#11782 R11782-13, #12646).
    const suspended = devOpen || isOptionsOpen() || world.hasEvent() || loading.isOpen();
    screens.setSuspended(suspended);
    commandRadial.setSuspended(suspended);
    castingRing.setSuspended(suspended);
    syncWordsCoverage(devOpen);
  };
  suspendModals = (open: boolean) => applyModalSuspension(open);
  isDeveloperBlocked = () => loading.isOpen() || confirm.open() || selectList.isOpen() || isOptionsOpen() || world.hasEvent();
  isEscapePaused = () => loading.isOpen() || isOptionsOpen() || confirm.open() || selectList.isOpen() || world.hasEvent();
  escapeLayers.push(
    trackEscapeLayer({ back: () => wordsLog.hasKeys() && wordsLog.back() }),
    trackEscapeLayer({ back: () => developer.hasKeys() && developer.close() }),
    trackEscapeLayer({ back: () => developer.close() }),
    trackEscapeLayer(wordsLog),
    trackEscapeLayer(useMenu),
  );

  // One shared `@rusty-engine/screen-navigation` owner across Title, Pause/Player Menu, Options,
  // Town, Confirm, Select-List, Command Radial, Casting Ring, Travel Event, World Map, and Loading (#12646 R12646-2).
  const navigation = mountNavigation(shell, context, {
    isBlocked: () => layers.developer,
    onPlayEscape: () => {
      if (!loading.isOpen() && !title.isOpen() && !screens.isOpen() && !isOptionsOpen() && !useMenu.isOpen()) screens.pause();
    },
    captureButton: (button) => {
      if (button === CONTROLLER.back && lastBackEventConsumed) {
        lastBackEventConsumed = false;
        return true;
      }
      if (loading.isOpen()) return true;
      if (useMenu.isOpen() && useMenu.handleButton(button)) return true;
      if (liveBindings.matchesButton(RADIAL_ACTIONS, button) && commandRadial.isOpen()) {
        return commandRadial.consumeToggleButton();
      }
      if (!confirm.open() && !selectList.isOpen() && !isOptionsOpen() && !world.hasEvent() && !commandRadial.isOpen() && !castingRing.isOpen()) {
        if (screens.handlePackButton(button)) return true;
      }
      return false;
    },
    captureKey: (event) => {
      if (loading.isOpen() || confirm.open() || selectList.isOpen() || isOptionsOpen() || world.hasEvent() || commandRadial.isOpen() || castingRing.isOpen() || (useMenu.isOpen() && !screens.isOpen())) {
        return false;
      }
      return screens.handlePackKey(event);
    },
    onButton: (button) => {
      if (confirm.open() || selectList.isOpen() || isOptionsOpen() || useMenu.isOpen()) return;
      if (liveBindings.matchesButton(RADIAL_ACTIONS, button) && !title.isOpen() && !screens.isOpen() && !town.isOpen() && !world.isOpen() && !castingRing.isOpen()) {
        commandRadial.open('button');
        return;
      }
      if (!title.isOpen() && !town.isOpen() && !world.isOpen() && !castingRing.isOpen() && !commandRadial.isOpen() && screens.handleShortcutButton(button)) {
        return;
      }
      if (button !== CONTROLLER.menu) return;
      if (title.isOpen()) title.start();
      else if (screens.isOpen()) screens.close();
    },
    onButtonRelease: (button) => {
      useMenu.handleButtonRelease(button);
      if (liveBindings.matchesButton(RADIAL_ACTIONS, button) && commandRadial.isOpen()) {
        commandRadial.releaseToggleButton();
      }
    },
  });

  openOptions = (tab?: string): void => {
    if (mountedOptions === null) {
      optionsOverlay.hidden = false;
      mountedOptions = mountOptionsMenu(optionsOverlay, {
        context,
        navigation: navigation.engine,
        options: pageOptions,
        title: WANDERING_OPTIONS_MENU_CONFIG.title,
        tabs: WANDERING_OPTIONS_MENU_CONFIG.tabs,
        place: WANDERING_OPTIONS_MENU_CONFIG.place,
        order: WANDERING_OPTIONS_MENU_CONFIG.order,
        labels: WANDERING_OPTIONS_MENU_CONFIG.labels,
        hide: WANDERING_OPTIONS_MENU_CONFIG.hide,
        onClose: closeOptions,
      });
      openLayer('options', true);
      sync();
    }
    if (tab !== undefined) mountedOptions.show(tab);
  };

  // Register every interactive game surface on the shared Engine screen-navigation owner.
  // Loading (1100) sits above Options (900/901); all other surfaces sit below Options so Options takes priority when open.
  const unregisterSurfaces = [
    navigation.register({ name: 'loading', root: loading.dialog, layer: 1100, isOpen: loading.isOpen, showHints: false }),
    navigation.register({ name: 'select-list', root: selectList.dialog, layer: 105, isOpen: selectList.isOpen, back: selectList.close, showHints: false }),
    navigation.register({ name: 'confirm', root: confirm.dialog, layer: 100, isOpen: confirm.open, back: confirm.cancel }),
    navigation.register({ name: 'command-radial', root: commandRadial.dialog, layer: 85, isOpen: commandRadial.isOpen, back: commandRadial.back, showHints: false }),
    navigation.register({ name: 'casting-ring', root: castingRing.dialog, layer: 80, isOpen: castingRing.isOpen, back: castingRing.back, showHints: false }),
    navigation.register({
      name: 'screens',
      root: screens.dialog,
      layer: 90,
      isOpen: screens.isOpen,
      back: screens.close,
      panel: screens.stepTab,
      page: screens.pageScroll,
      pageHint: screens.pageHint,
      initialFocus: screens.initialFocus,
    }),
    navigation.register({ name: 'travel-event', root: world.eventDialog, layer: 60, isOpen: world.hasEvent }),
    navigation.register({
      name: 'title',
      root: title.root,
      layer: 55,
      isOpen: title.isOpen,
      back: title.back,
    }),
    navigation.register({
      name: 'town',
      root: town.root,
      layer: 50,
      isOpen: town.isOpen,
      back: town.back,
      page: town.pageScroll,
      pageHint: town.pageHint,
      initialFocus: town.initialFocus,
    }),
    navigation.register({ name: 'world-map', root: world.screen, layer: 40, isOpen: world.isOpen, back: () => screens.pause(), showHints: false }),
  ];

  // Report UI-owned screen focus ownership (open, tab-switch, close) to C# StickControl so Radial,
  // Journal, Character, Fieldcraft, Pack, System, Options, Casting Ring, Confirm, and Select-List keep
  // ControlFocus.Screen for their full lifetime and preserve two-way per-stick latches (#13264).
  const desiredUiScreenFocusOwner = (): string => {
    if (title.isOpen() || loading.isOpen()) return '';
    if (isOptionsOpen()) return 'options';
    if (selectList.isOpen()) return 'select-list';
    if (confirm.open()) return 'confirm';
    const openTab = screens.isOpen() ? screens.activeTab() : null;
    if (openTab !== null) return openTab;
    if (commandRadial.isOpen()) return 'radial';
    if (castingRing.isOpen()) return 'casting-ring';
    return '';
  };
  let lastClaimedScreenFocusOwner = '';
  const syncScreenFocusOwner = (): void => {
    const next = desiredUiScreenFocusOwner();
    if (next === lastClaimedScreenFocusOwner) return;
    lastClaimedScreenFocusOwner = next;
    context.intents?.claim(WORLD_INTENT, {
      kind: 'product-payload',
      contract: WORLD_CONTRACT,
      data: { action: 'menu-screen-focus', owner: next },
    });
  };

  const interaction = mountInteraction(context.ui, {
    onLockLostInPlay: () => {
      if (!loading.isOpen() && !title.isOpen() && !screens.isOpen() && !isOptionsOpen()) screens.pause();
    },
    extraNeedsCursor: () => confirm.open() || selectList.isOpen() || isOptionsOpen() || world.hasEvent(),
    onSync: (mode) => {
      shell.classList.toggle('is-interface', mode === 'interface');
      if (isDeveloperBlocked() && (developer.isOpen() || layers.developer)) developer.close();
      applyModalSuspension();
      confirm.dropIfOwnerClosed();
      navigation.refresh();
      syncScreenFocusOwner();
    },
  });
  sync = (focus = false) => interaction.sync(focus);
  sync();

  return Object.freeze({
    dispose: () => {
      for (const unregister of unregisterSurfaces) unregister();
      escape.dispose();
      closeOptions();
      optionsOverlay.remove();
      pageOptions.dispose();
      interaction.dispose();
      navigation.dispose();
      selectList.dispose();
      confirm.dispose();
      tooltips.dispose();
      unsubscribeSkin?.();
      shell.removeEventListener('wy-apply-skin', onSkinEvent);
      useMenu.dispose();
      commandRadial.dispose();
      town.dispose();
      wordsLog.dispose();
      castingRing.dispose();
      title.dispose();
      hotbar.dispose();
      disposeOverlay();
      loading.dispose();
      screens.dispose();
      world.dispose();
      developer.dispose();
      disposeShell();
    },
  });
}
