import type { RustyApplicationUiIntentsPort, RustyApplicationUiProjectionView } from '@rusty-engine/product-ui';
import type { ProductVideoOption, VideoOptionsMount } from '@rusty-engine/video-options';
import { ACTION_CONTRACT, ACTION_INTENT } from './actions.js';
import { message } from './dom.js';
import { projectionValues, text, type Values } from './hud.js';

const SETTLE_MS = 1500;
const GAME_GROUP = 'Game';

interface GameOption {
  readonly id: string;
  readonly label: string;
  readonly min: number;
  readonly max: number;
  readonly step: number;
  readonly unit: string;
  readonly value: number;
  readonly description: string;
}

const gameOptions = (values: Values): GameOption[] => (text(values, 'gameOptions') ?? '').split(';').filter((entry) => entry.length > 0)
  .map((entry) => {
    const [id = '', label = '', min = '0', max = '0', step = '1', unit = '', value = '0', description = ''] = entry.split('|');
    return { id, label, min: Number(min), max: Number(max), step: Number(step), unit, value: Number(value), description };
  });

/**
 * Game & Engine video options (`@rusty-engine/video-options`).
 * Styled centrally via `.wy-options .rusty-video-options` in `skin.css` (using `tokens.css`),
 * and enhanced automatically by `select-list.ts` and `range.ts` in the Servo window.
 */
export function mountOptions(
  host: HTMLElement,
  intents: RustyApplicationUiIntentsPort | undefined,
  projection: RustyApplicationUiProjectionView | undefined,
  status: HTMLElement,
): Readonly<{ show(): void; dispose(): void }> {
  const holder = host.ownerDocument.createElement('div');
  holder.className = 'wy-options';
  host.append(holder);

  let published: GameOption[] = [];
  let panel: VideoOptionsMount | null = null;
  let mounting = false;
  let disposed = false;
  const sent = new Map<string, number>();
  let settle: ReturnType<typeof setTimeout> | undefined;

  const show = (): void => { panel?.setProductOptions(productOptions()); };

  const productOptions = (): ProductVideoOption[] => published.map((option) => ({
    id: option.id,
    label: option.label,
    group: GAME_GROUP,
    description: option.description,
    kind: 'range',
    min: option.min,
    max: option.max,
    step: option.step,
    unit: option.unit,
    value: option.value,
    onChange: (value) => {
      if (typeof value !== 'number') return;
      const chosen = Math.round(value);
      sent.set(option.id, chosen);
      clearTimeout(settle);
      settle = setTimeout(() => { sent.clear(); show(); }, SETTLE_MS);
      intents?.claim(ACTION_INTENT, { kind: 'product-payload', contract: ACTION_CONTRACT, data: { action: 'option', name: option.id, value: chosen } });
    },
  }));

  const read = (values: Values | null): void => {
    if (values === null) return;
    const next = gameOptions(values);
    if (JSON.stringify(next) === JSON.stringify(published)) return;
    published = next;
    if (next.some((option) => sent.has(option.id) && sent.get(option.id) !== option.value)) return;
    sent.clear();
    clearTimeout(settle);
    show();
  };

  const open = (): void => {
    if (panel !== null || mounting) return;
    mounting = true;
    status.hidden = true;
    void import('@rusty-engine/video-options').then(async ({ mountVideoOptions }) => {
      const mounted = await mountVideoOptions(holder, { title: '', productOptions: productOptions() });
      if (disposed) { mounted.dispose(); return; }
      panel = mounted;
    }).catch((error: unknown) => {
      if (disposed) return;
      status.textContent = message(error, 'Options could not be loaded.');
      status.hidden = false;
    }).finally(() => { mounting = false; });
  };

  if (projection !== undefined) read(projectionValues(projection.current()));
  const unsubscribe = projection?.subscribe((envelope) => read(projectionValues(envelope))) ?? ((): void => {});

  return Object.freeze({
    show: open,
    dispose: () => {
      disposed = true;
      clearTimeout(settle);
      unsubscribe();
      panel?.dispose();
      holder.remove();
    },
  });
}
