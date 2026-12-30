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
Pack & Gear embedding Rusty Worlds' shared `worlds-pack.ts` + `worlds-hotbar.ts` with 2×3 worn places,
filters, load bars, two-sided Sled/container transfers, and drag/keyboard/controller hotbar arrangement;
Character & Status sheet `character.ts`; split-pane Fieldcraft `fieldcraft.ts`; paper Journal & Local Map
`map.ts`), the provisional casting ring (`radial.ts`, reachable from the Command Radial's Field Tools
submenu), town conversations (`town.ts`), the 3D world map HUD (`world.ts`), the modal loading screen
(`loading.ts`), the Title screen (`title.ts`), and the Engine standard options menu
(`@rusty-engine/options-menu` + `@rusty-engine/screen-navigation`, `#12646`). It obeys Servo
window rules and is verified in `rusty dev --output window` at 1920×1080 or larger.

**Diagnostic UI** (`developer.ts`, `actions.ts`, `casting.ts`, `hud.ts`, backed by Rusty Worlds' shared
`worlds-developer.ts`) mounts outside `.wy-hud` and never shapes a game surface. It opens with `` ` `` or through the collapsed diagnostic
disclosure in the Pause/Title menu; no floating developer button sits on the gameplay HUD.

## Central theme, scale, and Servo hardening

- **Single visual control panel (`tokens.css`):** All colors, typefaces (`Playfair Display`,
  `Spectral SC`, `Libre Baskerville` shipped as static `.woff2` files in `src/ui/fonts/`), borders,
  radii, scrims, and panel/slot dimensions live here, defaulting to **1840s Frontier Ledger**.
- **Skin & layout separation (`skin.css`, `skin.ts`, `layout.css`):** Screens lay out in `rem` via
  `layout.css` and apply semantic hooks (`.wy-frame`, `.wy-frame[data-surface="paper"]`, `.wy-panel`,
  `.wy-slot`, `.wy-bar`). Plain CSS renders cleanly from `tokens.css` today; a future 9-slice/icon
  art kit plugs into `skin.ts` without touching screens.
- **Options & Scale (`@rusty-engine/options-menu`):** `readPlayerOptions(context)` reads Engine
  options (including `interfaceSize`) and owns `context.ui.setScale`; `mountOptionsMenu` renders `Game`,
  `Video`, `Lighting`, `Sound`, and `Controls` (with rebindable keys, hold-or-switch, mouse/stick speed,
  and sound volumes) themed via `--rusty-options-*` tokens in `tokens.css`.
- **Structured projections (`projection.ts`):** Runtime type guards validate structured C# arrays and
  objects emitted by `ProductUiProjection` (`UiValueBuilder`) — active status effects from
  `PlayerStatusEffects` (`statuses`), mixed-slot hotbar entries (`hotbarEntries`), dynamic prompts
  (`prompt`), character facts, and outcomes — so DOM surfaces render C#-owned meaning without guessing.
- **Servo shims:** `select-list.ts` replaces native `<select>` popups in Pack hotbar binding and debug
  starts, `scrollbar.ts` draws scrollbars, `tooltip.ts` renders `data-tooltip` on hover and focus,
  `confirm.ts` provides a drawn modal confirmation, and `redraw.ts` preserves focus across per-update
  snapshots.

## Input and navigation

- **One interaction owner (`interaction.ts`):** Tracks open cursor surfaces (`layers.ts`, including
  `use` for the interactive `worlds-commands.ts` hold-Use radial) and switches between `'interface'` and
  `'gameplay'`, calling `context.ui.focusGameplay()` on resume. Free-cursor 3D scenes (world map,
  town conversation) mark `layers.scene` before unlocking so pointer-lock loss is not taken for Escape.
- **Unified Escape & Back (`worlds/worlds-escape.ts` + `navigation.ts`):** `mountEscape` mounts in
  `main.ts` ahead of `developer.ts`, `navigation.ts`, `interaction.ts`, and `@rusty-engine/options-menu`
  so Escape, pointer-lock Escape (when Developer Tools stays open beside gameplay), held-Escape repeats,
  and controller Back (`button-1`) close exactly one layer at a time without falling through to Pause
  or Options. Pack & Hotbar step back one layer at a time via `worldsPack.back()` / `worldsHotbar.back()`
  (`act: "back"`).
- **One focus navigator (`navigation.ts`):** Every cursor-holding page surface registers in `main.ts` in
  priority order (`loading` > `select-list` > `confirm` > `screens` > `command-radial` > `casting-ring` >
  `travel-event` > `title` > `town` > `world-map`). Handles Tab wrapping, spatial arrow/D-pad/stick
  movement, Escape/B back, LB/RB tab stepping, PgUp/PgDn & LT/RT paging (including scrollable town
  conversation replies), `.keyed-navigation` focus rings for Servo, and device-aware footer hints.
- **Shared Rusty Worlds screen primitives:** `use-menu.ts` wraps `worlds-commands.ts` (`CommandsPage` + `CommandRing` + live container `Search`, `worlds.commands`)
  for numbered `1`–`8` hold-`E` unified radials with fixed clock directions, container `Take ›` / inline `Number…` pickers, 350 ms minded hold-to-confirm, and rule-9 safety;
  `words-log.ts` mounts the shared resting `mountWordsConsole` (`TextLog` / `WordsPage`, `worlds.words`) with `setCovered` menu/screen coverage (staying visible in play and beside Town conversations while sending a single `have`/`want` ack);
  `town.ts` preserves the 3D `rusty-parahuman` portrait cutout (`viewport.anchor`) while adapting `TalkView` / `TalkPage` (`worlds.talk`) and `wordsLog.entries()`
  so topics stay in fixed order with `✓` asked marks, reachable `aria-disabled` reasons, and non-overwriting scrollable replies; `WanderingDeveloperPages` emits live `PageLines.Panel` blocks
  ("How to play now" and structured status panels).
