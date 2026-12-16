import type { RustyApplicationUiContext } from '@rusty-engine/product-ui';
import { COMMAND_RADIAL_BUTTONS, mountCommandRadial } from './command-radial.js';
import { mountConfirm } from './confirm.js';
import { mountDeveloperTools } from './developer.js';
import { mountHotbar } from './hotbar.js';
import { mountInteraction } from './interaction.js';
import { layers } from './layers.js';
import { mountLoading } from './loading.js';
import { mountMenu } from './menu.js';
import { CONTROLLER, mountNavigation } from './navigation.js';
import { mountOverlay } from './overlay.js';
import { mountCastingRing } from './radial.js';
import { projectionValues } from './hud.js';
import { readProjectedUiScale } from './projection.js';
import { mountRangeInput } from './range.js';
import { mountScale } from './scale.js';
import { mountScreens } from './screens.js';
import { mountSelectList } from './select-list.js';
import { mountShell } from './shell.js';
import type { SkinAsset } from './skin.js';
import { mountTitleScreen } from './title.js';
import { mountTooltips } from './tooltip.js';
import { mountTown } from './town.js';
import { mountWorld } from './world.js';

const CONTROLS_HELP = 'WASD and mouse to move and look; Space jumps, Shift sprints, Ctrl crouches (and dives in water); E climbs; '
  + 'J attacks; F digs; T cycles building and terrain brush (G places, F removes, Q steps piece, Z material, B brush); '
  + '1-9 or wheel select a hotbar slot and R uses it or talks to a town keeper you face; '
  + 'X opens the Command Radial (quick commands, character, fieldcraft, map, rest, field tools & provisional casting ring); '
  + 'I opens Pack & Gear, U opens Character & Status, K opens Fieldcraft, M opens Journal & Local Map, Esc closes the open surface or opens the Pause Menu, ` opens Developer Tools. '
  + 'Controller: left stick moves, right stick looks, A jumps/accepts, B crouches/backs out, D-pad left climbs, LB/RB step hotbar or menu tabs, D-pad up uses or talks, Y or Select opens the Command Radial, Start pauses.';

/**
 * The DOM companion for Wandering Years.
 *
 * Mounts one game shell (`shell.ts`) with centralized CSS tokens and skin primitives, one rem
 * scale owner (`scale.ts`), one interaction-mode owner (`interaction.ts`), one keyboard/controller
 * focus navigator (`navigation.ts`), and Servo-hardened controls (`select-list`, `range`,
 * `tooltip`, `confirm`). Diagnostic UI (`developer.ts`) mounts beside the shell, never inside it.
 */
export function mountProductUi(root: Element, context: RustyApplicationUiContext): Readonly<{ dispose(): void }> {
  let suspendModals = (_open: boolean): void => {};
  let isDeveloperBlocked = (): boolean => false;
  // Diagnostic developer tools mount outside the game shell so game skinning never affects them.
  const developer = mountDeveloperTools(root, context, CONTROLS_HELP, (open) => suspendModals(open), () => isDeveloperBlocked());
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

  const scale = mountScale(context.ui);
  const applyProjectedScale = (envelope: Parameters<typeof projectionValues>[0]): void => {
    const values = projectionValues(envelope);
    if (values === null) return;
    const pref = readProjectedUiScale(values);
    if (pref !== null) scale.update(pref.chosen, pref.range);
  };
  applyProjectedScale(context.projection?.current() ?? null);
  const unsubscribeScale = context.projection?.subscribe(applyProjectedScale);
  const tooltips = mountTooltips(shell);
  const rangeInput = mountRangeInput(shell.ownerDocument);

  let sync = (_focus = false): void => {};

  const confirm = mountConfirm(shell, () => sync());
  const selectList = mountSelectList(shell, () => sync());

  const openDeveloper = (): void => { if (!developer.isOpen()) void developer.toggle(); };

  const disposeOverlay = mountOverlay(playHud, context.projection);
  const hotbar = mountHotbar(playHud, context.intents, context.projection);
  const loading = mountLoading(shell, context.projection);
  const world = mountWorld(shell, playHud, context.ui, context.intents, context.projection, () => sync());
  const screens = mountScreens(shell, context.intents, context.projection, {
    onOpenWorldMap: () => world.open(),
    onPackOpenChange: (open) => hotbar.setSuppressed(open),
    openDeveloper,
    confirm,
  });
  const town = mountTown(shell, context.ui, context.intents, context.projection, context.viewport);
  const castingRing = mountCastingRing(shell, context.intents, context.projection);
  const title = mountTitleScreen(shell, context.intents, context.projection, openDeveloper, confirm, () => sync());
  const menu = mountMenu(shell, context.intents, context.projection, {
    openDeveloper,
    openWorldMap: () => world.open(),
    openPack: () => screens.open('pack'),
    openCharacter: () => screens.open('character'),
    confirm,
    onStateChange: () => sync(),
  });
  const commandRadial = mountCommandRadial(shell, context.intents, context.projection, {
    openPack: () => screens.open('pack'),
    openCharacter: () => screens.open('character'),
    openFieldcraft: () => screens.open('fieldcraft'),
    openJournal: () => screens.open('journal'),
    openWorldMap: () => world.open(),
    openMenu: () => menu.pause(),
    openCastingRing: () => castingRing.open(),
    isWorldMapOpen: () => world.isOpen(),
  });
  const applyModalSuspension = (devOpen = developer.isOpen() || layers.developer): void => {
    // Keep sibling/background dialogs suspended while Developer Tools OR a blocking travel/loading modal owns the top layer (#11782 R11782-13).
    const suspended = devOpen || world.hasEvent() || loading.isOpen();
    menu.setSuspended(suspended);
    screens.setSuspended(suspended);
    commandRadial.setSuspended(suspended);
    castingRing.setSuspended(suspended);
  };
  suspendModals = (open: boolean) => applyModalSuspension(open);
  isDeveloperBlocked = () => loading.isOpen() || confirm.open() || selectList.isOpen() || world.hasEvent();

  const navigation = mountNavigation(shell, context.input, {
    isBlocked: () => layers.developer,
    onPlayEscape: () => {
      if (!loading.isOpen() && !title.isOpen() && !menu.isOpen()) menu.pause();
    },
    captureButton: (button) => {
      if (loading.isOpen()) return true;
      if (COMMAND_RADIAL_BUTTONS.has(button) && commandRadial.isOpen()) {
        return commandRadial.consumeToggleButton();
      }
      return false;
    },
    onButton: (button) => {
      if (confirm.open() || selectList.isOpen()) return;
      if (COMMAND_RADIAL_BUTTONS.has(button) && !title.isOpen() && !menu.isOpen() && !screens.isOpen() && !town.isOpen() && !world.isOpen() && !castingRing.isOpen()) {
        commandRadial.open('button');
        return;
      }
      if (button !== CONTROLLER.menu) return;
      if (title.isOpen()) title.start();
      else if (menu.isOpen()) menu.back();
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
    navigation.register({
      name: 'menu',
      root: menu.dialog,
      layer: 90,
      isOpen: menu.isOpen,
      back: menu.back,
      panel: menu.stepTab,
    }),
    navigation.register({ name: 'command-radial', root: commandRadial.dialog, layer: 85, isOpen: commandRadial.isOpen, back: commandRadial.back, showHints: false }),
    navigation.register({ name: 'casting-ring', root: castingRing.dialog, layer: 80, isOpen: castingRing.isOpen, back: castingRing.back, showHints: false }),
    navigation.register({
      name: 'screens',
      root: screens.dialog,
      layer: 70,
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
      panel: title.stepTab,
    }),
    navigation.register({ name: 'town', root: town.root, layer: 50, isOpen: town.isOpen, back: town.back, initialFocus: town.initialFocus }),
    navigation.register({ name: 'world-map', root: world.screen, layer: 40, isOpen: world.isOpen, back: () => menu.pause(), showHints: false }),
  ];

  const interaction = mountInteraction(context.ui, {
    onLockLostInPlay: () => {
      if (!loading.isOpen() && !title.isOpen() && !menu.isOpen()) menu.pause();
    },
    extraNeedsCursor: () => confirm.open() || selectList.isOpen() || world.hasEvent(),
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
      interaction.dispose();
      navigation.dispose();
      selectList.dispose();
      confirm.dispose();
      rangeInput.dispose();
      tooltips.dispose();
      unsubscribeScale?.();
      unsubscribeSkin?.();
      shell.removeEventListener('wy-apply-skin', onSkinEvent);
      scale.dispose();
      commandRadial.dispose();
      town.dispose();
      castingRing.dispose();
      menu.dispose();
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
