import { number, text, type Values } from './hud.js';

/** A place the journal knows, from the product's `journalPlaces`. */
export interface Place {
  readonly name: string;
  readonly visited: boolean;
  readonly x: number;
  readonly z: number;
}

const SVG = 'http://www.w3.org/2000/svg';
const INK = '#efe5d2';
const RING = '#4d3d2c';
const SVG_FONT = "'Spectral SC', Georgia, serif";

/** The closest a map ever zooms: its rim is at least this far, in metres. */
const NEAREST_REACH_METRES = 50;

/** Semantic map marker colors aligned with `tokens.css` (kept as explicit SVG attributes for Servo). */
export const MARKS: Readonly<Record<string, string>> = {
  'Standing stones': '#cfa144',
  Ruin: '#c2824b',
  'Cave mouth': '#8c969e',
  'Dungeon entrance': '#b84336',
  'Vantage point': '#528eb3',
};

export const mark = (place: Place): string => MARKS[place.name] ?? INK;

export const places = (values: Values): Place[] => (text(values, 'journalPlaces') ?? '').split(';')
  .filter((entry) => entry.length > 0)
  .map((entry) => {
    const [name = '', stage = '', x = '0', z = '0'] = entry.split('|');
    return { name, visited: stage === 'visited', x: Number(x), z: Number(z) };
  });

/** Where the player stands, in world metres, and which way they face: yaw clockwise from north (-Z). */
export const standing = (values: Values): { x: number; z: number; yaw: number } =>
  ({ x: number(values, 'playerX') ?? 0, z: number(values, 'playerZ') ?? 0, yaw: number(values, 'yawDegrees') ?? 0 });

/**
 * Draws the journal's local map into an SVG as a north-up diagram around the player.
 * Keeps all SVG paint and `font-family` in element attributes for Servo fidelity, with no `<title>` tooltips.
 */
export function drawMap(
  svg: SVGSVGElement,
  values: Values,
  viewSize: number,
  options: { reach?: number; maximumReach: number; margin: number; labels: boolean },
): void {
  const known = places(values);
  const me = standing(values);
  const doc = svg.ownerDocument;
  const shape = (tag: string, attributes: Readonly<Record<string, string | number>>, parent: Element = svg): SVGElement => {
    const node = doc.createElementNS(SVG, tag);
    for (const [name, value] of Object.entries(attributes)) node.setAttribute(name, String(value));
    parent.append(node);
    return node;
  };

  svg.replaceChildren();
  svg.setAttribute('viewBox', `0 0 ${viewSize} ${viewSize}`);
  const centre = viewSize / 2;
  const radius = centre - options.margin;
  const reach = options.reach ?? Math.min(
    options.maximumReach,
    Math.max(NEAREST_REACH_METRES, ...known.map((place) => Math.hypot(place.x - me.x, place.z - me.z))),
  );
  const scale = radius / reach;

  shape('circle', { cx: centre, cy: centre, r: radius, fill: 'none', stroke: RING, 'stroke-width': 1.5 });
  shape('circle', { cx: centre, cy: centre, r: radius / 2, fill: 'none', stroke: RING, 'stroke-width': 1, 'stroke-dasharray': '3 4' });
  shape('line', { x1: centre, y1: options.margin, x2: centre, y2: viewSize - options.margin, stroke: RING, 'stroke-width': 0.75, opacity: 0.45 });
  shape('line', { x1: options.margin, y1: centre, x2: viewSize - options.margin, y2: centre, stroke: RING, 'stroke-width': 0.75, opacity: 0.45 });
  shape('text', {
    x: centre,
    y: options.margin - 4,
    fill: INK,
    'font-family': SVG_FONT,
    'font-size': 11,
    'font-weight': 700,
    'text-anchor': 'middle',
  }).textContent = 'N';

  if (options.labels) {
    shape('text', {
      x: viewSize - 8,
      y: viewSize - 8,
      fill: INK,
      opacity: 0.72,
      'font-family': SVG_FONT,
      'font-size': 10,
      'text-anchor': 'end',
    }).textContent = `${Math.round(reach)} m`;
  }

  for (const place of known) {
    const dx = place.x - me.x;
    const dz = place.z - me.z;
    if (Math.hypot(dx, dz) > reach) continue;
    const colour = mark(place);
    shape('rect', {
      x: centre + dx * scale - 4,
      y: centre + dz * scale - 4,
      width: 8,
      height: 8,
      fill: place.visited ? colour : 'none',
      stroke: colour,
      'stroke-width': 2,
    });
  }

  shape('path', {
    d: `M ${centre} ${centre - 7} L ${centre + 5} ${centre + 5} L ${centre} ${centre + 2} L ${centre - 5} ${centre + 5} Z`,
    fill: INK,
    stroke: '#191410',
    'stroke-width': 1,
    transform: `rotate(${me.yaw} ${centre} ${centre})`,
  });
}
