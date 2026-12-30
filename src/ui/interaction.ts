import type { RustyApplicationUiPort } from '@rusty-engine/product-ui';
import { layers } from './layers.js';

/**
 * Single owner of interface versus gameplay mode (after rusty-dagger's `interaction.ts`).
 *
 * The Engine owns pointer lock and input; this tells it through `setInteractionMode` whether any
 * open surface needs the cursor. Leaving the last cursor surface returns to gameplay and calls
 * `focusGameplay()` so pointer lock resumes without an extra click.
 */
export interface Interaction {
  sync(focus?: boolean): void;
  mode(): 'interface' | 'gameplay' | null;
  dispose(): void;
}

export interface InteractionOptions {
  /** A pointer lock held by gameplay was lost with no surface open (Escape in play). */
  readonly onLockLostInPlay?: () => void;
  /** Additional predicate for modal overlays (confirm, select-list, travel events). */
  readonly extraNeedsCursor?: () => boolean;
  /** Called alongside `sync` so navigation refreshes focus in lockstep with interaction mode. */
  readonly onSync?: (mode: 'interface' | 'gameplay') => void;
}

export const needsCursor = (): boolean =>
  layers.loading || layers.screen || layers.ring || layers.menu || layers.options || layers.title || layers.use || layers.developer;

export function mountInteraction(ui: RustyApplicationUiPort, options: InteractionOptions = {}): Interaction {
  let mode: 'interface' | 'gameplay' | null = null;

  const sync = (focus = false): void => {
    const wantsCursor = needsCursor() || (options.extraNeedsCursor?.() ?? false);
    const next = wantsCursor ? 'interface' : 'gameplay';
    const resuming = next === 'gameplay' && mode === 'interface';
    if (next !== mode) {
      mode = next;
      ui.setInteractionMode(next);
    }
    if (next === 'gameplay' && (focus || resuming)) ui.focusGameplay();
    options.onSync?.(next);
  };

  let pointerWasLocked = document.pointerLockElement !== null;
  const onPointerLockChange = (): void => {
    const locked = document.pointerLockElement !== null;
    const wantsCursor = needsCursor() || (options.extraNeedsCursor?.() ?? false);
    if (pointerWasLocked && !locked && mode === 'gameplay' && !wantsCursor && !layers.scene) {
      options.onLockLostInPlay?.();
    }
    pointerWasLocked = locked;
  };
  document.addEventListener('pointerlockchange', onPointerLockChange);
  layers.changed = sync;
  sync();

  return {
    sync,
    mode: () => mode,
    dispose() {
      document.removeEventListener('pointerlockchange', onPointerLockChange);
      layers.changed = () => {};
    },
  };
}
