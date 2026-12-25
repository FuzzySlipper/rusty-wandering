import { mountOptionsMenu, readPlayerOptions, type OptionsMenu, type PageOptions } from '@rusty-engine/options-menu';
import type { RustyApplicationUiContext } from '@rusty-engine/product-ui';
import { mountScreenNavigation } from '@rusty-engine/screen-navigation';
import { COMMAND_RADIAL_BUTTONS, mountCommandRadial } from './command-radial.js';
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
import { mountWorld } from './world.js';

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

function buildControlsHelp(options: PageOptions): string {
  const key = (id: string, fallback: string): string => options.label(id, 'keys') || fallback;
  const pad = (id: string, fallback: string): string => options.label(id, 'controller') || fallback;
  return `${key('move-forward', 'W')}/${key('move-left', 'A')}/${key('move-backward', 'S')}/${key('move-right', 'D')} and mouse to move and look; `
    + `${key('jump', 'Space')} jumps, ${key('sprint', 'Shift')} sprints, ${key('crouch', 'Ctrl')} crouches (and dives in water); `
    + `${key('use', 'E')} uses what you face (console buttons, town keepers, tower gates, boats, caves); ${key('climb', 'F')} climbs; `
    + `${key('primary', 'Left-Click')} strikes (or digs with a pickaxe in hand), ${key('aim', 'Right-Click')} aims firearms, ${key('ready-weapon', 'V')} readies or puts away weapon; `
    + `1-9 or wheel select a hotbar slot and ${key('hotbar-use', 'R')} uses it; `
    + `${key('radial', 'X')} opens the Command Radial (quick commands, character, fieldcraft, map, rest, field tools & provisional casting ring); `
    + `I opens Pack & Gear, U opens Character & Status, K opens Fieldcraft, M opens Journal & Local Map, Esc closes the open surface or opens the Pause Menu, \` opens Developer Tools. `
    + `Controller: left stick moves, right stick looks, ${pad('jump', 'A')} jumps/accepts, ${pad('crouch', 'B')} crouches/backs out, `
    + `${pad('use', 'X')} uses what you face, ${pad('climb', 'D-pad Left')} climbs, ${pad('hotbar-prev', 'LB')}/${pad('hotbar-next', 'RB')} step hotbar or menu tabs, `
    + `${pad('hotbar-use', 'D-pad Up')} uses chosen hotbar slot, ${pad('primary', 'RT')} strikes/digs, ${pad('aim', 'LT')} aims, ${pad('radial', 'Y')} opens the Command Radial, Start pauses.`;
}

/**
 * The DOM companion for Wandering Years.
 *
 * Mounts one game shell (`shell.ts`) with centralized CSS tokens and skin primitives, Engine
 * player options and interface scaling (`@rusty-engine/options-menu`), shared Engine screen
 * navigation (`@rusty-engine/screen-navigation`) for the options menu, one interaction-mode owner
 * (`interaction.ts`), and Servo-hardened controls (`select-list`, `tooltip`, `confirm`).
 * Diagnostic UI (`developer.ts`) mounts beside the shell, never inside it.
 */
export function mountProductUi(root: Element, context: RustyApplicationUiContext): Readonly<{ dispose(): void }> {
  let suspendModals = (_open: boolean): void => {};
  let isDeveloperBlocked = (): boolean => false;

  const pageOptions = readPlayerOptions(context);
  void pageOptions.refresh().catch(() => undefined);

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

  // Engine standard options menu (@rusty-engine/options-menu + @rusty-engine/screen-navigation, #12646),
  // shared by both the Title Screen and Player Menu -> System tab.
  const engineNavigation = mountScreenNavigation(context, { switchesMode: false }, shell.ownerDocument);
  const optionsOverlay = shell.ownerDocument.createElement('div');
  optionsOverlay.className = 'rusty-options-overlay';
  optionsOverlay.dataset.rustyUiInteractive = '';
  optionsOverlay.setAttribute('role', 'dialog');
  optionsOverlay.setAttribute('aria-modal', 'true');
  optionsOverlay.hidden = true;
  shell.append(optionsOverlay);

  let mountedOptions: OptionsMenu | null = null;
  const isOptionsOpen = (): boolean => mountedOptions !== null;
  const closeOptions = (): void => {
    if (mountedOptions === null) return;
    mountedOptions.dispose();
    mountedOptions = null;
    optionsOverlay.hidden = true;
    openLayer('options', false);
    sync();
  };
  const openOptions = (tab?: string): void => {
    if (mountedOptions === null) {
      optionsOverlay.hidden = false;
      mountedOptions = mountOptionsMenu(optionsOverlay, {
        context,
        navigation: engineNavigation,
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

  const openDeveloper = (): void => { if (!developer.isOpen()) void developer.toggle(); };

  const disposeOverlay = mountOverlay(playHud, context.projection);
  const hotbar = mountHotbar(playHud, context.intents, context.projection);
  const loading = mountLoading(shell, context.projection);
  const world = mountWorld(shell, playHud, context.ui, context.intents, context.projection, () => sync());
  const screens = mountScreens(shell, context.intents, context.projection, {
    onOpenWorldMap: () => world.open(),
    onPackOpenChange: (open) => hotbar.setSuppressed(open),
    openOptions: () => openOptions('game'),
    openDeveloper,
    confirm,
    onStateChange: () => sync(),
  });
  const town = mountTown(shell, context.ui, context.intents, context.projection, context.viewport);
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
  });
  const applyModalSuspension = (devOpen = developer.isOpen() || layers.developer): void => {
    // Keep sibling/background modal <dialog>s suspended while Developer Tools, Options, or a blocking travel/loading modal owns the top layer (#11782 R11782-13, #12646).
    const suspended = devOpen || isOptionsOpen() || world.hasEvent() || loading.isOpen();
    screens.setSuspended(suspended);
    commandRadial.setSuspended(suspended);
    castingRing.setSuspended(suspended);
  };
  suspendModals = (open: boolean) => applyModalSuspension(open);
  isDeveloperBlocked = () => loading.isOpen() || confirm.open() || selectList.isOpen() || isOptionsOpen() || world.hasEvent();

  const navigation = mountNavigation(shell, context.input, {
    isBlocked: () => layers.developer || isOptionsOpen(),
    onPlayEscape: () => {
      if (!loading.isOpen() && !title.isOpen() && !screens.isOpen()) screens.pause();
    },
    captureButton: (button) => {
      if (loading.isOpen()) return true;
      if (COMMAND_RADIAL_BUTTONS.has(button) && commandRadial.isOpen()) {
        return commandRadial.consumeToggleButton();
      }
      return false;
    },
    onButton: (button) => {
      if (confirm.open() || selectList.isOpen() || isOptionsOpen()) return;
      if (COMMAND_RADIAL_BUTTONS.has(button) && !title.isOpen() && !screens.isOpen() && !town.isOpen() && !world.isOpen() && !castingRing.isOpen()) {
        commandRadial.open('button');
        return;
      }
      if (button !== CONTROLLER.menu) return;
      if (title.isOpen()) title.start();
      else if (screens.isOpen()) screens.close();
    },
    onButtonRelease: (button) => {
      if (COMMAND_RADIAL_BUTTONS.has(button) && commandRadial.isOpen()) {
        commandRadial.releaseToggleButton();
      }
    },
  });

  // Register every interactive game surface in stacking priority order (topmost first).
  const unregisterSurfaces = [
    navigation.register({ name: 'loading', root: loading.dialog, layer: 110, isOpen: loading.isOpen, showHints: false }),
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
    }),
    navigation.register({ name: 'travel-event', root: world.eventDialog, layer: 60, isOpen: world.hasEvent }),
    navigation.register({
      name: 'title',
      root: title.root,
      layer: 55,
      isOpen: title.isOpen,
      back: title.back,
    }),
    navigation.register({ name: 'town', root: town.root, layer: 50, isOpen: town.isOpen, back: town.back, initialFocus: town.initialFocus }),
    navigation.register({ name: 'world-map', root: world.screen, layer: 40, isOpen: world.isOpen, back: () => screens.pause(), showHints: false }),
  ];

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
    },
  });
  sync = (focus = false) => interaction.sync(focus);
  sync();

  return Object.freeze({
    dispose: () => {
      for (const unregister of unregisterSurfaces) unregister();
      closeOptions();
      optionsOverlay.remove();
      engineNavigation.dispose();
      pageOptions.dispose();
      interaction.dispose();
      navigation.dispose();
      selectList.dispose();
      confirm.dispose();
      tooltips.dispose();
      unsubscribeSkin?.();
      shell.removeEventListener('wy-apply-skin', onSkinEvent);
      commandRadial.dispose();
      town.dispose();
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
