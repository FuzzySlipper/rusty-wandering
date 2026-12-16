import type { RustyApplicationUiPort } from '@rusty-engine/product-ui';

/** Steps and bounds of the interface scale. */
export interface UiScaleRange {
  readonly minimum: number;
  readonly maximum: number;
  readonly step: number;
}

/** Reference window size at UI scale 1 (1920x1080 in CSS pixels). */
export const REFERENCE_WIDTH = 1920;
export const REFERENCE_HEIGHT = 1080;

export const DEFAULT_SCALE_RANGE: UiScaleRange = Object.freeze({
  minimum: 0.5,
  maximum: 3,
  step: 0.25,
});

/**
 * Computes the UI scale: the player's chosen scale when set, otherwise the exact fit of the
 * 1920x1080 reference layout to the window within bounds.
 */
export function chooseScale(width: number, height: number, chosen: number | null, range: UiScaleRange = DEFAULT_SCALE_RANGE): number {
  const clamp = (value: number): number => Math.min(range.maximum, Math.max(range.minimum, value));
  if (chosen !== null) return clamp(chosen);
  if (!(width > 0) || !(height > 0)) return clamp(1);
  const fit = Math.min(width / REFERENCE_WIDTH, height / REFERENCE_HEIGHT);
  return clamp(Math.floor(fit * 1000 + 1e-9) / 1000);
}

export interface UiScale {
  update(chosen: number | null, range?: UiScaleRange): void;
  current(): number;
  dispose(): void;
}

/**
 * Single owner of `context.ui.setScale`, which sets the root font size so every rem-sized game
 * surface scales uniformly across 1080p, 1440p, and 4K windows.
 */
export function mountScale(ui: RustyApplicationUiPort): UiScale {
  let chosen: number | null = null;
  let range: UiScaleRange = DEFAULT_SCALE_RANGE;

  const apply = (): void => {
    const next = chooseScale(window.innerWidth, window.innerHeight, chosen, range);
    if (ui.scale() !== next) ui.setScale(next);
  };

  window.addEventListener('resize', apply);
  apply();

  return {
    update(value, published = DEFAULT_SCALE_RANGE) {
      if (value === chosen && published.minimum === range.minimum && published.maximum === range.maximum && published.step === range.step) return;
      chosen = value;
      range = published;
      apply();
    },
    current: () => ui.scale(),
    dispose() {
      window.removeEventListener('resize', apply);
    },
  };
}
