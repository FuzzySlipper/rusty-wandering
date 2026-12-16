import { places, mark, standing, type Place } from './map.js';
import type { Values } from './hud.js';

/** Half-width of the visible compass horizon in degrees (90° each side = 180° strip). */
export const COMPASS_HALF_SPAN_DEGREES = 90;

/** Maximum distance (metres) for discovered landmarks to show on the compass strip. */
const MARKER_RANGE_METRES = 500;

/** How many nearest in-range landmarks show labels beside their compass pip. */
const NAMED_MARKERS = 2;

const CARDINALS = ['N', 'NE', 'E', 'SE', 'S', 'SW', 'W', 'NW'] as const;

/** Wraps an angle in degrees into (-180, 180]. */
export function wrapDegrees(degrees: number): number {
  const wrapped = ((degrees % 360) + 360) % 360;
  return wrapped > 180 ? wrapped - 360 : wrapped;
}

/**
 * Horizontal percentage [0, 100] along the compass strip for a world bearing (degrees clockwise
 * from north -Z) when the player faces `yawDegrees`, or null when outside the 180° horizon.
 */
export function compassOffset(bearingDegrees: number, yawDegrees: number): number | null {
  const delta = wrapDegrees(bearingDegrees - yawDegrees);
  return Math.abs(delta) > COMPASS_HALF_SPAN_DEGREES
    ? null
    : 50 + (delta / COMPASS_HALF_SPAN_DEGREES) * 50;
}

/** Bearing in degrees clockwise from north (-Z) for a world delta (dx, dz). */
export function bearingDegrees(dx: number, dz: number): number {
  return ((Math.atan2(dx, -dz) * 180) / Math.PI + 360) % 360;
}

export interface Compass {
  readonly element: HTMLElement;
  update(values: Values): void;
  dispose(): void;
}

interface MarkerNode {
  readonly element: HTMLElement;
  readonly pip: HTMLElement;
  readonly label: HTMLElement;
}

/**
 * Top-center 180° horizon Compass Strip (after rusty-dagger's `dagger-compass`).
 * Replaces the old circular minimap: displays cardinal/intercardinal winds, 15° ticks, and
 * directional markers for nearby charted places from `journalPlaces`.
 */
export function mountCompass(host: HTMLElement): Compass {
  const doc = host.ownerDocument;
  const root = doc.createElement('div');
  root.className = 'wy-compass';
  root.setAttribute('aria-hidden', 'true');

  const strip = doc.createElement('div');
  strip.className = 'wy-compass-strip';

  const markerLayer = doc.createElement('div');
  markerLayer.className = 'wy-compass-markers';

  const caret = doc.createElement('div');
  caret.className = 'wy-compass-caret';

  root.append(strip, markerLayer, caret);
  host.append(root);

  const windMarks: { readonly element: HTMLElement; readonly bearing: number }[] = [];
  for (let deg = 0; deg < 360; deg += 15) {
    const node = doc.createElement('span');
    const cardinal = deg % 45 === 0 ? CARDINALS[deg / 45]! : null;
    node.className = cardinal
      ? `wy-compass-wind${cardinal.length === 1 ? ' is-cardinal' : ''}`
      : 'wy-compass-tick';
    if (cardinal) node.textContent = cardinal;
    strip.append(node);
    windMarks.push({ element: node, bearing: deg });
  }

  const markerPool: MarkerNode[] = [];
  const ensurePool = (needed: number): void => {
    while (markerPool.length < needed) {
      const element = doc.createElement('span');
      element.className = 'wy-compass-marker';
      const pip = doc.createElement('span');
      pip.className = 'wy-compass-pip';
      const label = doc.createElement('span');
      label.className = 'wy-compass-marker-label';
      element.append(pip, label);
      markerLayer.append(element);
      markerPool.push({ element, pip, label });
    }
  };

  let lastSignature = '';

  const update = (values: Values): void => {
    const me = standing(values);
    const yawRounded = Math.round(me.yaw * 2) / 2;
    const signature = `${yawRounded}/${Math.round(me.x / 2)}/${Math.round(me.z / 2)}/${String(values['journalPlaces'] ?? '')}`;
    if (signature === lastSignature) return;
    lastSignature = signature;

    for (const wind of windMarks) {
      const offset = compassOffset(wind.bearing, me.yaw);
      wind.element.hidden = offset === null;
      if (offset !== null) wind.element.style.left = `${offset}%`;
    }

    const nearby: { readonly place: Place; readonly dist: number; readonly bearing: number; readonly offset: number }[] = [];
    for (const place of places(values)) {
      const dx = place.x - me.x;
      const dz = place.z - me.z;
      const dist = Math.hypot(dx, dz);
      if (dist < 4 || dist > MARKER_RANGE_METRES) continue;
      const deg = bearingDegrees(dx, dz);
      const offset = compassOffset(deg, me.yaw);
      if (offset === null) continue;
      nearby.push({ place, dist, bearing: deg, offset });
    }
    nearby.sort((a, b) => a.dist - b.dist);

    ensurePool(nearby.length);
    for (let i = 0; i < markerPool.length; i++) {
      const slot = markerPool[i]!;
      const item = nearby[i];
      if (!item) {
        slot.element.hidden = true;
        continue;
      }
      slot.element.hidden = false;
      slot.element.style.left = `${item.offset}%`;
      const colour = mark(item.place);
      slot.pip.style.borderColor = colour;
      slot.pip.style.background = item.place.visited ? colour : 'transparent';
      if (i < NAMED_MARKERS && Math.abs(item.offset - 50) < 24) {
        slot.label.hidden = false;
        slot.label.textContent = `${item.place.name} · ${Math.round(item.dist)}m`;
      } else {
        slot.label.hidden = true;
      }
    }
  };

  return {
    element: root,
    update,
    dispose() {
      root.remove();
    },
  };
}
