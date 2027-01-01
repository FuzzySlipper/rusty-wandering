# Game UI

Technical architecture for Wandering Years' DOM companion on Rusty Engine. Rules live in
[src/ui/AGENTS.md](AGENTS.md); settled UI design lives on
[den-wiki (`wiki/wandering-years/game-ui`)](https://wiki.dragonden.stream/wiki/wandering-years/game-ui).

## Surface separation

- **Game UI** mounts inside `.wy-hud` (`shell.ts`): HUD modules (`overlay.ts`, `compass.ts`, `hotbar.ts`),
  radial & menu screens (`command-radial.ts`, `screens.ts`, `character.ts`, `fieldcraft.ts`, `map.ts`,
  `radial.ts`, `town.ts`, `world.ts`, `loading.ts`, `title.ts`), shared Rusty Worlds screens
  (`worlds-pack.ts`, `worlds-hotbar.ts`, `worlds-commands.ts`, `worlds-words.ts`, `worlds-talk.ts`),
  and the Engine options menu (`@rusty-engine/options-menu` + `@rusty-engine/screen-navigation`).
- **Diagnostic UI** (`developer.ts`, `actions.ts`, `casting.ts`, `hud.ts`, backed by `worlds-developer.ts`)
  mounts outside `.wy-hud` and toggles with `` ` `` or the Pause/Title diagnostic disclosure.

## CSS architecture, projections, and Servo shims

- **Central tokens & skinning (`tokens.css`, `layout.css`, `skin.css`, `skin.ts`):** All colors, bundled static
  `.woff2` font faces (`src/ui/fonts/`), borders, radii, scrims, and dimensions live in `tokens.css`; screens lay
  out in `rem` in `layout.css` and apply semantic hooks from `skin.css`. Art-kit assets plug into `skin.ts` without
  changing screen modules.
- **Options & scale (`@rusty-engine/options-menu`):** `readPlayerOptions(context)` reads Engine options
  (including `interfaceSize`) and owns `context.ui.setScale`; `mountOptionsMenu` is themed via `--rusty-options-*`
  tokens in `tokens.css`.
- **Structured projections (`projection.ts`):** Runtime type guards validate structured C# payloads emitted by
  `ProductUiProjection` (`UiValueBuilder`) so DOM surfaces render C#-owned meaning without guessing.
- **Servo shims:** `select-list.ts` replaces native `<select>` popups, `scrollbar.ts` draws custom scrollbars,
  `tooltip.ts` renders `data-tooltip` on hover/focus, `confirm.ts` provides drawn modal confirmations, and
  `redraw.ts` preserves focus across per-update snapshots.

## Input and navigation wiring

- **Interaction mode (`interaction.ts`, `layers.ts`):** Tracks open cursor surfaces (including `use` for the
  hold-`E` radial) and switches between `'interface'` and `'gameplay'`, calling `context.ui.focusGameplay()` on
  resume. Free-cursor 3D scenes (`world`, `town`) mark `layers.scene` before unlocking so pointer-lock loss is not
  treated as Escape.
- **Unified Escape & Back (`worlds/worlds-escape.ts` + `navigation.ts`):** `mountEscape` mounts in `main.ts` ahead
  of `developer.ts`, `navigation.ts`, `interaction.ts`, and `@rusty-engine/options-menu` so Escape, pointer-lock
  Escape, held-Escape repeats, and controller Back close one layer at a time. Pack & Hotbar step back via
  `worldsPack.back()` / `worldsHotbar.back()`.
- **Focus navigation (`navigation.ts`):** Every cursor-holding surface registers in `main.ts` in priority order
  (`loading` > `select-list` > `confirm` > `screens` > `command-radial` > `casting-ring` > `travel-event` > `title`
  > `town` > `world-map`) for Tab wrapping, arrow/D-pad/stick movement, LB/RB tab stepping, PgUp/PgDn & LT/RT
  paging, and `.keyed-navigation` focus rings.
- **Shared Rusty Worlds adapters:** `use-menu.ts` wraps `worlds-commands.ts` (`worlds.commands`); `words-log.ts`
  mounts `mountWordsConsole` (`worlds.words`) with `setCovered` menu/screen coverage; `town.ts` pairs a 3D portrait
  cutout (`viewport.anchor`) with `TalkPage` (`worlds.talk`) and `wordsLog.entries()`.
