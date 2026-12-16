# Game UI

How Wandering Years builds its DOM companion on Rusty Engine. It applies the Engine's game-UI
green path and the conventions from `../rusty-dagger`, fitted to Wandering Years' settled design
([Wandering Years — Game UI](https://wiki.dragonden.stream/wiki/wandering-years/game-ui)) and rules
([src/ui/AGENTS.md](AGENTS.md)).

## Two kinds of UI

**Game UI** lives inside `.wy-hud` (`shell.ts`): the hotbar-anchored RPG HUD (`overlay.ts`, `compass.ts`,
`hotbar.ts` — top compass strip with no minimap, mixed-slot hotbar + mode cue, smooth vitals + status
effect badges, unified contextual prompt, reading-pace outcome feed), the controller-friendly **Command
Radial** (`command-radial.ts`, `X` / pad `Select`), the unified tabbed **RPG Player Menu** (`screens.ts`:
Pack & Gear with Item Action Bar, pointer + keyboard/controller `drag.ts`, and two-pane Sled/Container
`transfer.ts`; Character & Status sheet `character.ts`; split-pane Fieldcraft `fieldcraft.ts`; paper
Journal & Local Map `map.ts`), the provisional casting ring (`radial.ts`, reachable from the Command
Radial's Field Tools submenu), town conversations (`town.ts`), the 3D world map HUD (`world.ts`), the
modal loading screen (`loading.ts`), and the Title / Pause menu with options (`title.ts`, `menu.ts`,
`options.ts`). It obeys Servo window rules and is verified in `rusty dev --output window` at 1920×1080
or larger.

**Diagnostic UI** (`developer.ts`, `actions.ts`, `casting.ts`, `observe.ts`, `hud.ts`) mounts outside
`.wy-hud` and never shapes a game surface. It opens with `` ` `` or through the collapsed diagnostic
disclosure in the Pause/Title menu; no floating developer button sits on the gameplay HUD.

## Central theme, scale, and Servo hardening

- **Single visual control panel (`tokens.css`):** All colors, typefaces (`Playfair Display`,
  `Spectral SC`, `Libre Baskerville` shipped as static `.woff2` files in `src/ui/fonts/`), borders,
  radii, scrims, and panel/slot dimensions live here, defaulting to **1840s Frontier Ledger**.
- **Skin & layout separation (`skin.css`, `skin.ts`, `layout.css`):** Screens lay out in `rem` via
  `layout.css` and apply semantic hooks (`.wy-frame`, `.wy-frame[data-surface="paper"]`, `.wy-panel`,
  `.wy-slot`, `.wy-bar`). Plain CSS renders cleanly from `tokens.css` today; a future 9-slice/icon
  art kit plugs into `skin.ts` without touching screens.
- **Scale (`scale.ts`):** Single owner of `context.ui.setScale` (1920×1080 = scale 1), driven by the
  persisted `uiscale` option (`GameOptions.UiScalePercent`, 0 = Automatic) projected in `projection`.
- **Structured projections (`projection.ts`):** Runtime type guards validate structured C# arrays and
  objects emitted by `ProductUiProjection` (`UiValueBuilder`) — active status effects from
  `PlayerStatusEffects` (`statuses`), mixed-slot hotbar entries (`hotbarEntries`), and UI scale
  preferences (`uiScale`, `uiScaleRange`) — so DOM surfaces render C#-owned meaning without guessing.
- **Servo shims:** `select-list.ts` replaces native `<select>` popups (including inside
  `@rusty-engine/video-options`), `range.ts` enables slider dragging/arrows, `scrollbar.ts` draws
  scrollbars, `tooltip.ts` renders `data-tooltip` on hover and focus, `confirm.ts` provides a drawn
  modal confirmation, and `redraw.ts` preserves focus across per-update snapshots.

## Input and navigation

- **One interaction owner (`interaction.ts`):** Tracks open cursor surfaces (`layers.ts`) and switches
  between `'interface'` and `'gameplay'`, calling `context.ui.focusGameplay()` on resume. Free-cursor
  3D scenes (world map, town conversation) mark `layers.scene` before unlocking so pointer-lock loss
  is not taken for Escape.
- **One focus navigator (`navigation.ts`):** Every cursor-holding surface registers in `main.ts` in
  priority order (`loading` > `select-list` > `confirm` > `menu` > `casting-ring` > `screens` >
  `travel-event` > `town` > `world-map` > `title`). Handles Tab wrapping, spatial arrow/D-pad/stick
  movement, Escape/B back, LB/RB tab stepping, `.keyed-navigation` focus rings for Servo, and
  device-aware footer hints.
