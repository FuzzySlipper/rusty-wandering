# Game UI rules

On top of the root `AGENTS.md` and Rusty Engine's game-UI rules. Settled design: `wiki/wandering-years/game-ui.md`.

## Ownership

- C# owns all game state, rules, eligibility, and player-facing wording. TypeScript draws the projection and claims semantic intents; never decide a rule or mutate state optimistically.
- Diagnostic UI (`developer.ts`, `actions.ts`, `casting.ts`, `observe.ts`, `hud.ts`) mounts outside `.wy-hud` and never shapes a game surface. Never pin floating developer or debug buttons onto the gameplay HUD or primary player menu rows.

## The window (Servo)

- No `::backdrop` (dim modals with `--wy-scrim` spread shadow), no `:has()`; focus rings match both `:focus-visible` and `.keyed-navigation :focus`.
- Every `<select>` inside `.wy-hud` opens `select-list.ts`'s skinned modal list, never Servo's native popup; `range.ts` adds pointer drag and arrow keys to `<input type="range">`; `scrollbar.ts` draws scrollbars for overflowing panels.
- Menus and HUD set `user-select: none`; text entry fields remain selectable.
- Inline SVG keeps all paint, `display`, and `font-family` in attributes; no SVG `<title>` tooltips.
- Never use `alert`, `confirm`, `prompt`, native HTML `title` for tooltips, `window.open`, `target="_blank"`, native file/colour pickers, native HTML5 drag (`draggable`), `system-ui`, `ui-monospace`, or browser-tab copy in game UI.

## Input

- Every action works with mouse alone, keyboard alone, and controller alone.
- Every cursor-holding surface registers with `navigation.ts` in `main.ts`; no screen rolls its own focus/Escape/controller table.
- Tooltips use `data-tooltip` (`tooltip.ts`), confirmations use `confirm.ts`, choices use `cycler.ts` or skinned `<select>`, bounded amounts use `stepper.ts`, and per-update rebuilds go through `redraw.ts` so focus survives snapshots.

## Scale, tokens, and skin

- Size in `rem`, hairlines excepted. Only `scale.ts` calls `context.ui.setScale`. Design for 1920×1080 at scale 1.
- All colors, typefaces (`--font-title`, `--font-label`, `--font-body` via bundled static `.woff2` fonts), radii, borders, scrims, and panel/slot dimensions live centrally in `tokens.css`.
- Screens lay out in `layout.css` and apply semantic hooks from `skin.css`; never write inline visual `style.cssText` in game-UI TypeScript modules. Every primitive in `skin.css` must render completely from `tokens.css` when no authored art kit is loaded via `skin.ts`.

| Hook | Draws |
| --- | --- |
| `.wy-frame` | Chrome window (1840s Frontier Ledger default) |
| `.wy-frame[data-surface="paper"]` | Parchment reading surface with sepia ink; controls stay chrome |
| `.wy-frame-title` | Framed title plate in `--font-title` |
| `.wy-panel` | Recessed chrome or paper inset |
| `.wy-divider` | Copper-brass divider rule |
| `.wy-hud button`, `[role="tab"]` | Tactile chrome button / tab |
| `.wy-slot` | Hotbar, pack, or equipment socket |
| `.wy-bar` | Smooth continuous meter bar |
| `[data-icon]`, `[data-status-icon]`, `[data-equip-slot]` | Art-kit icon hooks |

## Verification

- `pnpm run check:ui` (TypeScript check against the pinned SDK types) and `pnpm run test:ui` (`tests/Ui/*.test.mjs`).
- Release build of `src/CraftSurvive.Game` and visual/input verification in `rusty dev --output window` at 1920×1080+.
