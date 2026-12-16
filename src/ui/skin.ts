/**
 * Skin asset applicator (after rusty-dagger's `skin.ts`).
 *
 * Publishes any authored 9-slice, texture, icon, or cursor kit images as CSS custom properties
 * (`--skin-*` and `--wy-cursor*`) on the document root. When no art kit is published yet, every
 * primitive in `skin.css` draws its complete plain-CSS 1840s Frontier Ledger look from `tokens.css`.
 */

export interface UiArtDisplay {
  /** CSS pixels per image pixel at UI scale 1 (typically 0.5 for crisp 2x art). */
  readonly scale: number;
  /** 9-slice insets (top, right, bottom, left) in image pixels. */
  readonly slice?: readonly [number, number, number, number];
  /** Cursor hotspot (x, y) in image pixels. */
  readonly hotspot?: readonly [number, number];
}

export interface SkinAsset {
  readonly id: string;
  readonly source: string;
  readonly display?: UiArtDisplay;
}

const REM_PIXELS = 16;

/** Converts an art kit identity `ui.<family>.<name>[.<state>].vN` into `--skin-<family>-<name>[-<state>]`. */
export function skinProperty(id: string): string | null {
  const match = /^ui\.([a-z0-9-]+(?:\.[a-z0-9-]+)*)\.v\d+$/.exec(id);
  return match ? `--skin-${match[1]!.replace(/\./g, '-')}` : null;
}

/** Extracts an icon's semantic name from `ui.icon.<name>.vN`, or null for non-icon kit entries. */
export function skinIconName(id: string): string | null {
  const match = /^ui\.icon\.([a-z0-9-]+)\.v\d+$/.exec(id);
  return match ? match[1]! : null;
}

/**
 * Generates CSS binding rules bridging `--skin-icon-<name>` onto all three semantic icon hooks
 * (`[data-icon]`, `[data-status-icon]`, `[data-equip-slot]`) when an art kit supplies icons (#11782 R11782-1).
 */
export function buildSkinIconRules(iconNames: readonly string[]): string {
  return iconNames
    .map((name) =>
      `:root[data-skin] [data-icon="${name}"] { --icon: var(--skin-icon-${name}); }\n`
      + `:root[data-skin] .wy-slot[data-icon="${name}"] .wy-slot-icon { display: block; }\n`
      + `:root[data-skin] .wy-slot[data-icon="${name}"] .wy-slot-swatch,\n`
      + `:root[data-skin] .wy-slot[data-icon="${name}"] .wy-slot-glyph { opacity: 0; }\n`
      + `:root[data-skin] [data-status-icon="${name}"] { --status-icon: var(--skin-icon-${name}); }\n`
      + `:root[data-skin] [data-equip-slot="${name}"] { --equip-icon: var(--skin-icon-${name}); }`)
    .join('\n');
}

/** Reads pixel dimensions from a PNG data URL header, or null if not a PNG data URL. */
export function pngSize(source: string): { width: number; height: number } | null {
  const comma = source.indexOf(',');
  if (!source.startsWith('data:image/png;base64,') || comma < 0) return null;
  let header: string;
  try { header = atob(source.slice(comma + 1, comma + 1 + 44)); } catch { return null; }
  if (header.length < 24 || header.slice(12, 16) !== 'IHDR') return null;
  const word = (offset: number): number =>
    ((header.charCodeAt(offset) << 24) | (header.charCodeAt(offset + 1) << 16) | (header.charCodeAt(offset + 2) << 8) | header.charCodeAt(offset + 3)) >>> 0;
  return { width: word(16), height: word(20) };
}

const rem = (pixels: number): string => `${+(pixels / REM_PIXELS).toFixed(4)}rem`;

function cursorValue(source: string, drawn: UiArtDisplay, fallback: string): string {
  const [x, y] = drawn.hotspot ?? [0, 0];
  const density = +(1 / drawn.scale).toFixed(4);
  const hotspot = `${Math.round(x * drawn.scale)} ${Math.round(y * drawn.scale)}`;
  return `image-set(url("${source}") ${density}x) ${hotspot}, ${fallback}`;
}

const CURSORS: Readonly<Record<string, readonly [string, string]>> = {
  'ui.cursor.normal.v1': ['--wy-cursor', 'default'],
  'ui.cursor.pointer.v1': ['--wy-cursor-pointer', 'pointer'],
  'ui.cursor.grab.v1': ['--wy-cursor-grab', 'grabbing'],
};

const applied = new Set<string>();

/**
 * Publishes an authored UI art kit onto `target` (`document.documentElement` by default).
 * Passing an empty list clears any previously applied kit properties and falls back cleanly to CSS.
 */
const ICON_STYLE_ID = 'wy-skin-icons';

export function applySkin(assets: Iterable<SkinAsset> = [], target: HTMLElement = document.documentElement): void {
  const next = new Map<string, string>();
  const iconNames: string[] = [];
  for (const asset of assets) {
    const cursor = CURSORS[asset.id];
    if (cursor && asset.display) {
      next.set(cursor[0], cursorValue(asset.source, asset.display, cursor[1]));
      continue;
    }
    const property = skinProperty(asset.id);
    if (property === null) continue;
    next.set(property, `url("${asset.source}")`);
    const iconName = skinIconName(asset.id);
    if (iconName !== null) iconNames.push(iconName);
    const scale = asset.display?.scale ?? 0.5;
    const size = pngSize(asset.source);
    if (size !== null) {
      next.set(`${property}-size`, `${rem(size.width * scale)} ${rem(size.height * scale)}`);
      next.set(`${property}-height`, rem(size.height * scale));
    }
    if (asset.display?.slice) {
      next.set(`${property}-slice`, asset.display.slice.join(' '));
      next.set(`${property}-width`, asset.display.slice.map((inset) => rem(inset * scale)).join(' '));
    }
  }
  if (next.has('--skin-chrome-title')) next.set('--skin-title-face', 'transparent');
  if (next.has('--skin-chrome-panel')) next.set('--skin-panel-face', 'transparent');
  if (next.has('--skin-chrome-button')) next.set('--skin-button-face', 'transparent');
  if (next.has('--skin-chrome-button-focus')) next.set('--skin-button-focus-face', 'transparent');
  if (next.has('--skin-chrome-button-pressed')) next.set('--skin-button-pressed-face', 'transparent');
  if (next.has('--skin-chrome-button-disabled')) next.set('--skin-button-disabled-face', 'transparent');
  if (next.has('--skin-chrome-tab')) next.set('--skin-tab-face', 'transparent');
  if (next.has('--skin-chrome-tab-active')) next.set('--skin-tab-active-face', 'transparent');
  if (next.has('--skin-chrome-slot')) next.set('--skin-slot-face', 'transparent');
  if (next.has('--skin-chrome-slot-focus')) next.set('--skin-slot-focus-face', 'transparent');
  if (next.has('--skin-chrome-slot-invalid')) next.set('--skin-slot-invalid-face', 'transparent');

  for (const property of applied) {
    if (!next.has(property)) target.style.removeProperty(property);
  }
  applied.clear();
  for (const [property, value] of next) {
    target.style.setProperty(property, value);
    applied.add(property);
  }
  target.toggleAttribute('data-skin', next.size > 0);

  const doc = target.ownerDocument;
  if (doc) {
    let styleEl = doc.getElementById(ICON_STYLE_ID) as HTMLStyleElement | null;
    if (iconNames.length > 0) {
      if (!styleEl) {
        styleEl = doc.createElement('style');
        styleEl.id = ICON_STYLE_ID;
        doc.head?.append(styleEl);
      }
      styleEl.textContent = buildSkinIconRules(iconNames);
    } else if (styleEl) {
      styleEl.remove();
    }
  }
}

/** Switches the active CSS token preset in `tokens.css` (e.g. `'default'`, `'twilight-slate'`, `'minimal-neutral'`). */
export function setThemePreset(preset: string, target: HTMLElement = document.documentElement): void {
  if (preset === '' || preset === 'default' || preset === 'frontier-ledger') {
    target.removeAttribute('data-theme');
  } else {
    target.setAttribute('data-theme', preset);
  }
}
