import type { RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import { number, projectionValues, text } from './hud.js';
import { open as openLayer } from './layers.js';

export interface LoadingScreen {
  readonly dialog: HTMLDialogElement;
  isOpen(): boolean;
  dispose(): void;
}

/**
 * Top-layer modal loading screen (`<dialog>`). Blocks all input while the product loads
 * (dungeon entry, world generation) and renders progress via the shared `.wy-bar` primitive.
 */
export function mountLoading(host: HTMLElement, projection: RustyApplicationUiProjectionView | undefined): LoadingScreen {
  const doc = host.ownerDocument;
  const dialog = doc.createElement('dialog');
  dialog.className = 'wy-loading-dialog wy-frame';
  dialog.setAttribute('aria-label', 'Loading');
  dialog.setAttribute('data-rusty-ui-interactive', '');

  const caption = doc.createElement('p');
  caption.className = 'wy-loading-caption';
  caption.textContent = 'Descending';

  const track = doc.createElement('span');
  track.className = 'wy-bar';
  track.setAttribute('role', 'progressbar');
  track.setAttribute('aria-valuemin', '0');
  track.setAttribute('aria-valuemax', '100');
  const bar = doc.createElement('span');
  track.append(bar);

  dialog.append(caption, track);
  dialog.addEventListener('cancel', (event) => event.preventDefault());
  host.append(dialog);

  const show = (values: ReturnType<typeof projectionValues>): void => {
    const loading = values !== null && text(values, 'dungeonState') === 'loading';
    if (loading) {
      const pct = Math.max(0, Math.min(100, Math.round((number(values, 'dungeonProgress') ?? 0) * 100)));
      caption.textContent = text(values, 'dungeonPrompt') || 'Descending';
      bar.style.width = `${pct}%`;
      track.setAttribute('aria-valuenow', String(pct));
      if (!dialog.open) dialog.showModal();
    } else if (dialog.open) {
      dialog.close();
    }
    openLayer('loading', loading);
  };

  if (projection !== undefined) show(projectionValues(projection.current()));
  const unsubscribe = projection?.subscribe((envelope) => show(projectionValues(envelope)));

  return {
    dialog,
    isOpen: () => dialog.open,
    dispose() {
      unsubscribe?.();
      openLayer('loading', false);
      if (dialog.open) dialog.close();
      dialog.remove();
    },
  };
}
