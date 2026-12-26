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
export function mountLoading(
  host: HTMLElement,
  projection: RustyApplicationUiProjectionView | undefined,
  onStateChange?: () => void,
): LoadingScreen {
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
    const wasOpen = dialog.open;
    const dungeonLoading = values !== null && text(values, 'dungeonState') === 'loading';
    const worldPreparing = values !== null && number(values, 'worldPreparing') === 1;
    const weatherPreparing = values !== null && number(values, 'worldWeatherPreparing') === 1;
    const loading = dungeonLoading || worldPreparing || weatherPreparing;
    if (dungeonLoading) {
      delete dialog.dataset.cover;
      const pct = Math.max(0, Math.min(100, Math.round((number(values, 'dungeonProgress') ?? 0) * 100)));
      caption.textContent = text(values, 'dungeonPrompt') || 'Descending';
      bar.style.width = `${pct}%`;
      track.setAttribute('aria-valuenow', String(pct));
      track.removeAttribute('aria-valuetext');
      if (!dialog.open) dialog.showModal();
    } else if (worldPreparing) {
      // Block input on top layer while a confirmed replacement or initial world generates (#11784 R11784-20).
      delete dialog.dataset.cover;
      caption.textContent = text(values, 'worldMessage') || 'Generating a new world…';
      bar.style.width = '100%';
      track.removeAttribute('aria-valuenow');
      track.setAttribute('aria-valuetext', 'Generating');
      if (!dialog.open) dialog.showModal();
    } else if (weatherPreparing) {
      // Keep the transition opaquely covered while the destination camera builds the arrival weather map (#12358 R12358-1).
      dialog.dataset.cover = 'opaque';
      caption.textContent = 'Arriving…';
      bar.style.width = '100%';
      track.removeAttribute('aria-valuenow');
      track.setAttribute('aria-valuetext', 'Arriving');
      if (!dialog.open) dialog.showModal();
    } else if (dialog.open) {
      delete dialog.dataset.cover;
      dialog.close();
    }
    openLayer('loading', loading);
    if (dialog.open !== wasOpen) onStateChange?.();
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
