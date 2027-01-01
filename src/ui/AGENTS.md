# Game UI technical rules

Applies on top of the root `AGENTS.md` and Rusty Engine's game-UI rules. Design lives on `den-wiki` (`wiki/wandering-years/game-ui`).

## Ownership

- C# owns all game state, rules, eligibility, and player-facing wording. TypeScript draws the projection and claims semantic intents; never decide a rule or mutate state optimistically.
- Diagnostic UI (`developer.ts`, `actions.ts`, `casting.ts`, `hud.ts`) mounts outside `.wy-hud` and never shapes a game surface.

## Servo window constraints

- No `::backdrop` (dim modals with `--wy-scrim` spread shadow), no `:has()`; focus rings match both `:focus-visible` and `.keyed-navigation :focus`.
- Every `<select>` inside `.wy-hud` opens `select-list.ts`'s custom modal list, never Servo's native popup; `scrollbar.ts` draws scrollbars for overflowing panels.
- Inline SVG keeps all paint, `display`, and `font-family` in attributes; no SVG `<title>` tooltips.
- Never use `alert`, `confirm`, `prompt`, native HTML `title` for tooltips, `window.open`, `target="_blank"`, native file/colour pickers, native HTML5 drag (`draggable`), `system-ui`, `ui-monospace`, or browser-tab copy in game UI.

## Input and focus

- Every player action works with mouse alone, keyboard alone, and controller alone.
- Every cursor-holding surface registers with `navigation.ts` in `main.ts`; no screen rolls its own focus/Escape/controller table.
- Tooltips use `data-tooltip` (`tooltip.ts`), confirmations use `confirm.ts`, choices use `cycler.ts` or custom `<select>`, bounded amounts use `stepper.ts`, and per-update rebuilds go through `redraw.ts` so focus survives snapshots.

## Scale and CSS separation

- Size in `rem`, hairlines excepted. Only `@rusty-engine/options-menu`'s `readPlayerOptions` calls `context.ui.setScale`.
- Keep theme tokens (colors, bundled static `.woff2` font variables, radii, borders, scrims, dimensions) centralized in `tokens.css`, layout in `layout.css`, and skin hooks in `skin.css` / `skin.ts`. Never write inline visual `style.cssText` in game-UI TypeScript modules; every skin primitive must render cleanly from `tokens.css` when no art kit is loaded.

## Verification

- `pnpm run check:ui` (TypeScript check against the pinned SDK types) and `pnpm run test:ui` (`tests/Ui/*.test.mjs`).
- Release build of `src/CraftSurvive.Game`, plus live/playtest verification when changing rendered UI behavior.
