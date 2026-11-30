import * as THREE from 'three';
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js';
import { GRID_ORIGIN, SQUARES, SQUARE_METRES } from '../atlas/gridRef';
import { renderedGrid, renderedRaster } from '../relief/grounds';

/**
 * The continent in relief (#11263): a fixed grid displaced in the shader by a float height texture, so switching the
 * ground (the game's raster, an influence rule switched off, a proposal) swaps one texture. Scene units are kilometres.
 *
 * Near the camera the walked relief (#11264) replaces the raster a region tile at a time: each tile is its own grid over
 * its own height texture, finer the nearer it is, and the raster is cut away under every tile drawn (a mask texture, one
 * texel a tile). The walked ground stands on average 3-32 m below the raster, so where a walked tile meets the raster a
 * wall bridges the two heights: the seam is shown, not blended, and is marked in its own colour unless asked not to be.
 */

const KM = 1 / 1000;
const BACKGROUND = 0x101412;
const FIELD_OF_VIEW = 45;
/** The line overlay's side: rivers and canyons are drawn once onto a canvas this many pixels across the continent. */
const OVERLAY_PIXELS = 4096;
const SEA_COLOUR = [0.17, 0.33, 0.38];
/** Height bands: contours every this many metres, and the height the ramp reaches white. */
const CONTOUR_METRES = 100;
const BANDS_TOP_METRES = 5000;
const CROWN_PIN_KM = 4;
const CROWN_COLOUR = 0xffd166;
/** The seam wall's colour where a walked tile meets the raster. */
const SEAM_COLOUR = [0.78, 0.44, 0.79];
/** A skirt reaches this far below a walked tile's edge (m, before exaggeration), closing cracks between tiles of two levels. */
const SKIRT_METRES = 6;

/** Walked tiles are drawn only while the camera is nearer the ground than this (km): farther, a 538 m pixel is small enough. */
const WALKED_NEAREST_VIEW_KM = 140;
/** Tiles are wanted out to this many times the camera's distance from what it looks at, within these bounds (km). */
const WALKED_REACH_PER_DISTANCE = 1.6;
const WALKED_LEAST_REACH_KM = 20;
const WALKED_MOST_REACH_KM = 100;
/** The most walked tiles drawn at once, and kept loaded (each holds a 513² float texture, about 1 MB). */
const WALKED_MOST_DRAWN = 48;
const WALKED_MOST_KEPT = 80;
const WALKED_LOADS_AT_ONCE = 6;
/** A tile's grid by its distance from the camera (km): the finest is every sample. */
const WALKED_LEVELS: Array<[number, number]> = [
  [12, 512],
  [25, 256],
  [50, 128],
  [Infinity, 64],
];
/** Grid squares are labelled every this many squares as the camera draws away (km): every one when near. */
const LABEL_STRIDES: Array<[number, number]> = [
  [300, 1],
  [700, 5],
  [Infinity, 0],
];
/** A pick marches the ray this many times at most before giving up, then halves its last step this many times. */
const PICK_STEPS = 400;
const PICK_REFINES = 12;
/** The view counts as settled (#11265 R11265-2) once nothing has been drawn for this long (ms). */
const VIEW_SETTLED_MS = 150;
/** The camera must rest this long (ms) before the walked tiles it needs are worked out again. */
const WALKED_SETTLE_MS = 200;

export interface ReliefGround {
  heights: Float32Array;
  pixels: number;
}

export interface ReliefDrape {
  /** RGBA bytes, pixels² of them, north-west first, rows running south. */
  rgba: Uint8ClampedArray;
  pixels: number;
}

export interface ReliefLine {
  /** x, z pairs in world metres. */
  points: number[];
  colour: string;
  width: number;
}

export interface ReliefCrown {
  x: number;
  z: number;
  elevation: number;
}

export interface ReliefView {
  x: number;
  z: number;
  /** The camera's distance from where it looks, in kilometres. */
  km: number;
}

/** The walked relief's tiles (#11264): which there are, how big, and how to load one as heights (side², north-west first). */
export interface WalkedSource {
  spacing: number;
  side: number;
  tiles: Array<[number, number]>;
  load: (x: number, z: number) => Promise<Float32Array>;
}

export interface WalkedStatus {
  drawn: number;
  loading: number;
  failed: number;
}

export interface ReliefSceneHandle {
  setGround: (ground: ReliefGround) => void;
  /** A drape, or null for height bands drawn from the ground itself. */
  setDrape: (drape: ReliefDrape | null) => void;
  setLines: (lines: ReliefLine[]) => void;
  setCrowns: (crowns: ReliefCrown[]) => void;
  setExaggeration: (exaggeration: number) => void;
  /** The walked relief to draw near the camera, or null for the raster alone. */
  setWalked: (source: WalkedSource | null, onStatus?: (status: WalkedStatus) => void) => void;
  setSeamMarked: (marked: boolean) => void;
  /** The grid references' squares (#11265): lines that grow finer as the camera nears, and the squares' names. */
  setGridShown: (shown: boolean) => void;
  /** The ground (world metres) under a point of the page, or null off the ground. */
  pick: (clientX: number, clientY: number) => { x: number; z: number } | null;
  /** Look at a point (world metres) from km away. */
  flyTo: (x: number, z: number, km: number) => void;
  /** Called once the view has settled after anything changed what is drawn: the camera, the ground, a tile arriving. */
  onSettled: (listener: (() => void) | null) => void;
  view: () => ReliefView;
  dispose: () => void;
}

const commonHead = `
  uniform sampler2D heightTex; uniform float n; uniform float spacing; uniform float exag; uniform float water; uniform float radius;
  uniform sampler2D maskTex; uniform float maskLow; uniform float maskCount; uniform float tileSpacing;
  float walkedAt(vec2 world) {
    vec2 tile = floor(world / tileSpacing + 0.5) - maskLow;
    if (tile.x < 0.0 || tile.y < 0.0 || tile.x >= maskCount || tile.y >= maskCount) return 0.0;
    return texture2D(maskTex, (tile + 0.5) / maskCount).r;
  }`;

const fragmentHead = `
  uniform sampler2D drapeTex; uniform sampler2D overlayTex; uniform int bands; uniform float normalStep; uniform float gridShown;
  // The grid references' lines (#11265): squares, then each tenth, hundredth and thousandth of one, each drawn a pixel or
  // so wide where its lines stand far enough apart on screen and fading out before they crowd.
  vec3 gridLines(vec3 col, vec2 worldMetres) {
    if (gridShown < 0.5) return col;
    vec2 g = (worldMetres - ${GRID_ORIGIN.toFixed(1)}) / ${SQUARE_METRES.toFixed(1)};
    if (g.x < 0.0 || g.y < 0.0 || g.x > ${SQUARES.toFixed(1)} || g.y > ${SQUARES.toFixed(1)}) return col;
    float scale = 1.0;
    for (int k = 0; k < 4; k++) {
      vec2 c = g * scale;
      vec2 width = max(fwidth(c), vec2(1e-6));
      vec2 away = abs(fract(c - 0.5) - 0.5) / width;
      float line = 1.0 - min(min(away.x, away.y) / 1.2, 1.0);
      float room = 1.0 - smoothstep(0.06, 0.2, max(width.x, width.y));
      col = mix(col, vec3(1.0, 0.95, 0.82), line * room * (k == 0 ? 0.85 : 0.5));
      scale *= 10.0;
    }
    return col;
  }
  vec3 heightBands(float h) {
    if (h <= water) return vec3(${SEA_COLOUR.join(', ')});
    float t = clamp(h / ${BANDS_TOP_METRES.toFixed(1)}, 0.0, 1.0);
    vec3 a = vec3(0.33, 0.47, 0.25), b = vec3(0.72, 0.62, 0.42), c = vec3(0.55, 0.47, 0.42), d = vec3(0.95, 0.95, 0.93);
    vec3 col = t < 0.2 ? mix(a, b, t / 0.2) : t < 0.6 ? mix(b, c, (t - 0.2) / 0.4) : mix(c, d, (t - 0.6) / 0.4);
    return col * (abs(fract(h / ${CONTOUR_METRES.toFixed(1)}) - 0.5) > 0.47 ? 0.85 : 1.0);
  }
  vec3 shade(vec2 tex, vec2 worldMetres, float h) {
    // Slopes read over the grid's own cell, so a coarse grid far off is not speckled by detail it does not draw.
    float t = normalStep / n;
    float hl = max(texture2D(heightTex, tex - vec2(t, 0.0)).r, water), hr = max(texture2D(heightTex, tex + vec2(t, 0.0)).r, water);
    float hu = max(texture2D(heightTex, tex - vec2(0.0, t)).r, water), hd = max(texture2D(heightTex, tex + vec2(0.0, t)).r, water);
    vec3 normal = normalize(vec3(-(hr - hl) * exag / (2.0 * spacing * normalStep), 1.0, -(hd - hu) * exag / (2.0 * spacing * normalStep)));
    float light = 0.35 + 0.75 * max(dot(normal, normalize(vec3(-0.6, 0.75, -0.45))), 0.0);
    vec2 world = (worldMetres + radius) / (2.0 * radius);
    vec3 col = bands == 1 ? heightBands(h) : texture2D(drapeTex, world).rgb;
    vec4 over = texture2D(overlayTex, world);
    return gridLines(mix(col * light, over.rgb, over.a), worldMetres);
  }`;

/** The continent's grid: cut away wherever a walked tile is drawn. */
const continentVertex = `${commonHead}
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight;
  void main() {
    vTex = vec2(uv.x, 1.0 - uv.y) * (n - 1.0) / n + 0.5 / n;
    float h = texture2D(heightTex, vTex).r;
    vHeight = h;
    vec3 p = position;
    p.y = max(h, water) * exag * ${KM};
    vec4 w = modelMatrix * vec4(p, 1.0);
    vWorld = w.xyz;
    gl_Position = projectionMatrix * viewMatrix * w;
  }`;
const continentFragment = `${commonHead}${fragmentHead}
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight;
  void main() {
    vec2 world = vWorld.xz / ${KM};
    if (walkedAt(world) > 0.5) discard;
    gl_FragColor = vec4(shade(vTex, world, vHeight), 1.0);
  }`;

/**
 * A walked tile: its own heights, and a skirt about its edge. Where the neighbour is the raster, the skirt is a wall that
 * spans the tile's edge and the raster as its grid draws it (R11264-1): each wall vertex reaches the lowest and highest
 * the drawn raster stands over the stretch out to its neighbouring vertices, so the straight wall between two vertices
 * covers both surfaces however the raster's cells bend between them. rasterAt and rasterSpan mirror relief/grounds.ts
 * renderedRaster and rasterSpan, which the CMS's tests check.
 */
const walkedVertex = `${commonHead}
  uniform sampler2D rasterTex; uniform float rasterN; uniform float gridCell;
  attribute vec2 tex; attribute float skirt; attribute vec2 outward;
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight; varying float vSeam; varying float vSkirt;
  float rasterCorner(vec2 pixel) { return max(texture2D(rasterTex, (pixel + 0.5) / rasterN).r, water); }
  // Two flat triangles a cell, split from its south-west corner to its north-east (three.js PlaneGeometry), corners clamped to the water.
  float rasterAt(vec2 world) {
    vec2 g = clamp((world + radius) / (2.0 * radius) * rasterN - 0.5, vec2(0.0), vec2(rasterN - 1.0));
    vec2 base = min(floor(g), vec2(rasterN - 2.0));
    vec2 f = g - base;
    float h00 = rasterCorner(base), h10 = rasterCorner(base + vec2(1.0, 0.0));
    float h01 = rasterCorner(base + vec2(0.0, 1.0)), h11 = rasterCorner(base + vec2(1.0, 1.0));
    return f.x + f.y <= 1.0 ? h00 + f.x * (h10 - h00) + f.y * (h01 - h00) : h11 + (1.0 - f.x) * (h01 - h11) + (1.0 - f.y) * (h10 - h11);
  }
  // The drawn raster's lowest and highest along the edge, reach metres either side: at the stretch's ends and wherever it
  // crosses a cell's edge or diagonal, between which the drawn raster is flat. A stretch never spans more than three cells.
  vec2 rasterSpan(vec2 world, vec2 along, float reach) {
    float cell = 2.0 * radius / rasterN;
    vec2 g = (world + radius) / (2.0 * radius) * rasterN - 0.5;
    float run = dot(g, along), across = dot(g, vec2(1.0) - along);
    float acrossFraction = across - floor(across);
    float lo = run - reach / cell, hi = run + reach / cell;
    float h = rasterAt(world), low = h, high = h;
    h = rasterAt(world - along * reach); low = min(low, h); high = max(high, h);
    h = rasterAt(world + along * reach); low = min(low, h); high = max(high, h);
    for (int k = 0; k < 4; k++) {
      float edge = floor(lo) + float(k);
      float diagonal = edge + 1.0 - acrossFraction;
      if (edge > lo && edge < hi) { h = rasterAt(world + along * (edge - run) * cell); low = min(low, h); high = max(high, h); }
      if (diagonal > lo && diagonal < hi) { h = rasterAt(world + along * (diagonal - run) * cell); low = min(low, h); high = max(high, h); }
    }
    return vec2(low, high);
  }
  void main() {
    vTex = tex * (n - 1.0) / n + 0.5 / n;
    float h = max(texture2D(heightTex, vTex).r, water);
    vec4 w = modelMatrix * vec4(position, 1.0);
    vec2 world = w.xz / ${KM};
    vSeam = 0.0;
    vSkirt = skirt > 0.5 ? 1.0 : 0.0;
    float y = h;
    if (skirt > 0.5) {
      bool rasterBeside = walkedAt(world + outward * 2.0) < 0.5;
      vec2 span = rasterBeside ? rasterSpan(world, vec2(abs(outward.y), abs(outward.x)), gridCell) : vec2(h);
      float top = max(h, span.y);
      float bottom = min(h, span.x) - ${SKIRT_METRES.toFixed(1)};
      y = skirt < 1.5 ? top : bottom;
      vSeam = rasterBeside ? 1.0 : 0.0;
    }
    vHeight = h;
    w.y = y * exag * ${KM};
    vWorld = w.xyz;
    gl_Position = projectionMatrix * viewMatrix * w;
  }`;
const walkedFragment = `${commonHead}${fragmentHead}
  uniform float seamMarked;
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight; varying float vSeam; varying float vSkirt;
  void main() {
    vec2 world = vWorld.xz / ${KM};
    vec3 col = shade(vTex, world, vHeight);
    if (vSkirt > 0.5) col *= 0.7;
    if (vSeam > 0.5 && seamMarked > 0.5) col = vec3(${SEAM_COLOUR.join(', ')});
    gl_FragColor = vec4(col, 1.0);
  }`;

/** A walked tile's grid of `segments`² cells over `sideKm`, with a skirt strip along each of its four edges. */
function walkedGeometry(segments: number, sideKm: number): THREE.BufferGeometry {
  const positions: number[] = [], texes: number[] = [], skirts: number[] = [], outwards: number[] = [], indices: number[] = [];
  const vertex = (i: number, j: number, skirt: number, ox: number, oz: number) => {
    positions.push((i / segments - 0.5) * sideKm, 0, (j / segments - 0.5) * sideKm);
    texes.push(i / segments, j / segments);
    skirts.push(skirt);
    outwards.push(ox, oz);
    return positions.length / 3 - 1;
  };
  for (let j = 0; j <= segments; j++) for (let i = 0; i <= segments; i++) vertex(i, j, 0, 0, 0);
  const row = segments + 1;
  for (let j = 0; j < segments; j++)
    for (let i = 0; i < segments; i++) {
      const a = j * row + i;
      indices.push(a, a + row, a + 1, a + 1, a + row, a + row + 1);
    }
  // North (j = 0), east (i = segments), south (j = segments), west (i = 0): each edge's top and bottom.
  const edges: Array<[(k: number) => [number, number], number, number]> = [
    [k => [k, 0], 0, -1],
    [k => [segments, k], 1, 0],
    [k => [k, segments], 0, 1],
    [k => [0, k], -1, 0],
  ];
  for (const [at, ox, oz] of edges) {
    let previous: [number, number] | null = null;
    for (let k = 0; k <= segments; k++) {
      const [i, j] = at(k);
      const pair: [number, number] = [vertex(i, j, 1, ox, oz), vertex(i, j, 2, ox, oz)];
      if (previous) indices.push(previous[0], previous[1], pair[0], pair[0], previous[1], pair[1]);
      previous = pair;
    }
  }
  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute('position', new THREE.Float32BufferAttribute(positions, 3));
  geometry.setAttribute('tex', new THREE.Float32BufferAttribute(texes, 2));
  geometry.setAttribute('skirt', new THREE.Float32BufferAttribute(skirts, 1));
  geometry.setAttribute('outward', new THREE.Float32BufferAttribute(outwards, 2));
  geometry.setIndex(indices);
  return geometry;
}

function floatTexture(data: Float32Array, pixels: number): THREE.DataTexture {
  const texture = new THREE.DataTexture(data, pixels, pixels, THREE.RedFormat, THREE.FloatType);
  texture.magFilter = texture.minFilter = THREE.NearestFilter;
  texture.needsUpdate = true;
  return texture;
}

interface WalkedTile {
  key: string;
  x: number;
  z: number;
  texture: THREE.DataTexture | null;
  mesh: THREE.Mesh | null;
  material: THREE.ShaderMaterial | null;
  failed: boolean;
  pending: boolean;
  heights: Float32Array | null;
  /** The grid it is drawn with: cells a side. */
  segments: number;
}

export function mountRelief(container: HTMLElement, radius: number, waterLevel: number, start: ReliefView | null): ReliefSceneHandle {
  const renderer = new THREE.WebGLRenderer({ antialias: true });
  renderer.setPixelRatio(window.devicePixelRatio);
  container.replaceChildren(renderer.domElement);
  const scene = new THREE.Scene();
  scene.background = new THREE.Color(BACKGROUND);
  const camera = new THREE.PerspectiveCamera(FIELD_OF_VIEW, 1, 0.01, 5000);
  const controls = new OrbitControls(camera, renderer.domElement);
  controls.enableDamping = true;
  controls.maxPolarAngle = Math.PI * 0.495;
  controls.screenSpacePanning = false;

  const look = (view: ReliefView) => {
    const x = view.x * KM, z = view.z * KM, d = view.km;
    controls.target.set(x, 0, z);
    camera.position.set(x - d * 0.35, d * 0.75, z + d * 0.6);
    controls.update();
  };
  look(start ?? { x: 0, z: radius * 0.15, km: radius * 2.4 * KM });

  const blank = new THREE.DataTexture(new Uint8Array([0, 0, 0, 0]), 1, 1);
  blank.needsUpdate = true;
  const overlayCanvas = document.createElement('canvas');
  overlayCanvas.width = overlayCanvas.height = OVERLAY_PIXELS;
  const overlay = new THREE.CanvasTexture(overlayCanvas);
  overlay.flipY = false;
  // One texel a region tile: 1 where its walked tile is drawn and the raster is cut away.
  let mask = new THREE.DataTexture(new Uint8Array(1), 1, 1, THREE.RedFormat);
  mask.needsUpdate = true;
  let maskData = new Uint8Array(1);
  let maskLow = 0, maskCount = 1;

  // Uniforms every grid shares, by reference: the walked tiles follow the continent's drape, overlay and exaggeration.
  const shared = {
    drapeTex: { value: blank as THREE.Texture },
    overlayTex: { value: overlay as THREE.Texture },
    exag: { value: 6 },
    water: { value: waterLevel },
    radius: { value: radius },
    bands: { value: 0 },
    maskTex: { value: mask as THREE.Texture },
    maskLow: { value: 0 },
    maskCount: { value: 1 },
    tileSpacing: { value: 1 },
    rasterTex: { value: blank as THREE.Texture },
    rasterN: { value: 1 },
    seamMarked: { value: 1 },
    gridShown: { value: 1 },
  };
  const material = new THREE.ShaderMaterial({
    vertexShader: continentVertex,
    fragmentShader: continentFragment,
    uniforms: { ...shared, heightTex: { value: blank }, n: { value: 1 }, spacing: { value: 1 }, normalStep: { value: 1 } },
  });
  const terrain = new THREE.Mesh(new THREE.BufferGeometry(), material);
  terrain.frustumCulled = false;
  scene.add(terrain);
  const crowns = new THREE.Group();
  scene.add(crowns);
  const walkedGroup = new THREE.Group();
  scene.add(walkedGroup);
  const pinGeometry = new THREE.CylinderGeometry(0.4, 0.4, 1, 8);
  const pinMaterial = new THREE.MeshBasicMaterial({ color: CROWN_COLOUR });
  let crownData: ReliefCrown[] = [];
  let rasterHeights: Float32Array | null = null;
  let rasterPixels = 0;
  let heightTexture: THREE.DataTexture | null = null;
  let drapeTexture: THREE.DataTexture | null = null;
  let gridPixels = 0;

  let dirty = true;
  const redraw = () => {
    dirty = true;
  };
  let settledListener: (() => void) | null = null;
  let settledTimer = 0;
  /** Keep the orbit's pivot on the ground: at 6x a 5 km summit stands 30 km high, and a pivot at sea level hides it. */
  const seatTarget = () => {
    if (!rasterHeights) return;
    const column = Math.floor(((controls.target.x / KM + radius) / (radius * 2)) * rasterPixels);
    const row = Math.floor(((controls.target.z / KM + radius) / (radius * 2)) * rasterPixels);
    if (column < 0 || row < 0 || column >= rasterPixels || row >= rasterPixels) return;
    const ground = Math.max(rasterHeights[row * rasterPixels + column], waterLevel) * shared.exag.value * KM;
    const rise = ground - controls.target.y;
    controls.target.y += rise;
    camera.position.y += rise;
    controls.update();
  };
  const placeCrowns = () => {
    const exag = shared.exag.value;
    crowns.children.forEach((pin, i) => {
      const top = crownData[i].elevation * exag * KM + CROWN_PIN_KM;
      pin.scale.set(1, top, 1);
      pin.position.set(crownData[i].x * KM, top / 2, crownData[i].z * KM);
    });
  };

  // ---- the walked relief near the camera ----
  let walked: WalkedSource | null = null;
  let walkedStatus: ((status: WalkedStatus) => void) | undefined;
  const tiles = new Map<string, WalkedTile>();
  const geometries = new Map<number, THREE.BufferGeometry>();
  let loading = 0;
  let generation = 0;
  let settleTimer = 0;

  const reportWalked = () => {
    let drawn = 0, failed = 0;
    for (const tile of tiles.values()) {
      if (tile.mesh?.visible) drawn++;
      if (tile.failed) failed++;
    }
    walkedStatus?.({ drawn, loading, failed });
  };
  const geometryFor = (segments: number) => {
    let geometry = geometries.get(segments);
    if (!geometry) {
      geometry = walkedGeometry(segments, walked!.spacing * KM);
      geometries.set(segments, geometry);
    }
    return geometry;
  };
  /** A tile's grid, with the cell its shading and its seam wall read over. */
  const useGrid = (tile: WalkedTile, segments: number) => {
    if (!tile.mesh || !tile.material || !walked) return;
    tile.mesh.geometry = geometryFor(segments);
    tile.segments = segments;
    tile.material.uniforms.normalStep.value = (walked.side - 1) / segments;
    tile.material.uniforms.gridCell.value = walked.spacing / segments;
  };
  const dropTile = (tile: WalkedTile) => {
    if (tile.mesh) walkedGroup.remove(tile.mesh);
    tile.material?.dispose();
    tile.texture?.dispose();
    tiles.delete(tile.key);
  };
  const clearWalked = () => {
    for (const tile of [...tiles.values()]) dropTile(tile);
    maskData.fill(0);
    mask.needsUpdate = true;
  };

  /** Which walked tiles the view needs, nearest first, and each one's grid. */
  function updateWalked() {
    if (!walked) return;
    const target = controls.target;
    const distance = camera.position.distanceTo(target);
    const wanted = new Map<string, number>();
    if (distance <= WALKED_NEAREST_VIEW_KM) {
      const reach = Math.min(WALKED_MOST_REACH_KM, Math.max(WALKED_LEAST_REACH_KM, distance * WALKED_REACH_PER_DISTANCE));
      const spacingKm = walked.spacing * KM;
      const near = walked.tiles
        .map(([x, z]) => ({ key: `${x}_${z}`, x, z, ground: Math.hypot(x * spacingKm - target.x, z * spacingKm - target.z) }))
        .filter(tile => tile.ground <= reach + spacingKm * 0.71)
        .sort((a, b) => a.ground - b.ground)
        .slice(0, WALKED_MOST_DRAWN);
      for (const tile of near) {
        const fromCamera = Math.hypot(tile.x * spacingKm - camera.position.x, camera.position.y, tile.z * spacingKm - camera.position.z);
        const segments = WALKED_LEVELS.find(([within]) => fromCamera < within)![1];
        wanted.set(tile.key, segments);
        if (!tiles.has(tile.key)) tiles.set(tile.key, { key: tile.key, x: tile.x, z: tile.z, texture: null, mesh: null, material: null, failed: false, pending: false, heights: null, segments: 0 });
      }
    }

    // Drawn tiles take their grid; unwanted ones hide, and the farthest beyond what is kept are let go.
    for (const tile of tiles.values()) {
      const segments = wanted.get(tile.key);
      if (tile.mesh) {
        tile.mesh.visible = segments !== undefined;
        if (segments !== undefined) useGrid(tile, segments);
      }
    }
    if (tiles.size > WALKED_MOST_KEPT) {
      const spacingKm = walked.spacing * KM;
      const away = (tile: WalkedTile) => Math.hypot(tile.x * spacingKm - target.x, tile.z * spacingKm - target.z);
      const spare = [...tiles.values()].filter(tile => !wanted.has(tile.key) && tile.texture).sort((a, b) => away(b) - away(a));
      for (const tile of spare.slice(0, tiles.size - WALKED_MOST_KEPT)) dropTile(tile);
    }
    // A tile no longer wanted and not yet loaded is forgotten; a load still under way is dropped when it lands.
    for (const tile of [...tiles.values()]) if (!wanted.has(tile.key) && !tile.texture && !tile.failed && !tile.pending) tiles.delete(tile.key);
    writeMask();
    loadWanted([...wanted.keys()]);
    reportWalked();
    redraw();
  }

  function writeMask() {
    maskData.fill(0);
    for (const tile of tiles.values()) {
      if (!tile.mesh?.visible) continue;
      const i = tile.x - maskLow, j = tile.z - maskLow;
      if (i >= 0 && j >= 0 && i < maskCount && j < maskCount) maskData[j * maskCount + i] = 255;
    }
    mask.needsUpdate = true;
  }

  function loadWanted(keys: string[]) {
    const source = walked!;
    const asked = generation;
    for (const key of keys) {
      if (loading >= WALKED_LOADS_AT_ONCE) return;
      const tile = tiles.get(key)!;
      if (tile.texture || tile.failed || tile.pending) continue;
      tile.pending = true;
      loading++;
      source
        .load(tile.x, tile.z)
        .then(heights => {
          if (asked !== generation || !tiles.has(key)) return;
          tile.texture = floatTexture(heights, source.side);
          tile.heights = heights;
          tile.material = new THREE.ShaderMaterial({
            vertexShader: walkedVertex,
            fragmentShader: walkedFragment,
            side: THREE.DoubleSide,
            uniforms: {
              ...shared,
              heightTex: { value: tile.texture },
              n: { value: source.side },
              spacing: { value: source.spacing / (source.side - 1) },
              normalStep: { value: 1 },
              gridCell: { value: 1 },
            },
          });
          tile.mesh = new THREE.Mesh(geometryFor(WALKED_LEVELS[WALKED_LEVELS.length - 1][1]), tile.material);
          useGrid(tile, WALKED_LEVELS[WALKED_LEVELS.length - 1][1]);
          tile.mesh.position.set(tile.x * source.spacing * KM, 0, tile.z * source.spacing * KM);
          tile.mesh.frustumCulled = false;
          tile.mesh.visible = false;
          walkedGroup.add(tile.mesh);
        })
        .catch(() => {
          tile.failed = true;
        })
        .finally(() => {
          tile.pending = false;
          if (asked !== generation) return;
          loading--;
          updateWalked();
        });
    }
  }

  const scheduleWalked = () => {
    if (!walked) return;
    window.clearTimeout(settleTimer);
    settleTimer = window.setTimeout(updateWalked, WALKED_SETTLE_MS);
  };

  // ---- the grid squares' names: a label at each square's centre, on the ground ----
  const labels = document.createElement('div');
  labels.className = 'relief-labels';
  container.appendChild(labels);
  let labelsShown = true;
  const pool: HTMLSpanElement[] = [];
  const projected = new THREE.Vector3();
  function placeLabels() {
    let used = 0;
    const distance = camera.position.distanceTo(controls.target);
    const stride = labelsShown ? LABEL_STRIDES.find(([within]) => distance < within)![1] : 0;
    const width = renderer.domElement.clientWidth, height = renderer.domElement.clientHeight;
    if (stride > 0) {
      for (let row = 0; row < SQUARES; row += stride)
        for (let column = 0; column < SQUARES; column += stride) {
          const x = GRID_ORIGIN + (column + 0.5) * SQUARE_METRES, z = GRID_ORIGIN + (row + 0.5) * SQUARE_METRES;
          if (Math.abs(x) > radius || Math.abs(z) > radius) continue;
          projected.set(x * KM, groundAt(x, z) * shared.exag.value * KM, z * KM).project(camera);
          if (projected.z > 1 || Math.abs(projected.x) > 1 || Math.abs(projected.y) > 1) continue;
          const label = pool[used] ?? labels.appendChild(Object.assign(document.createElement('span'), { className: 'relief-label' }));
          pool[used++] = label;
          label.textContent = `${column},${row}`;
          label.style.transform = `translate(${((projected.x + 1) / 2) * width}px, ${((1 - projected.y) / 2) * height}px) translate(-50%, -50%)`;
          label.style.display = '';
        }
    }
    for (let i = used; i < pool.length; i++) pool[i].style.display = 'none';
  }

  // ---- what lies under a point of the page: the ray marched down to the ground drawn there ----
  /**
   * The ground's height (m) as drawn (R11265-1): where a walked tile is drawn, its grid at its current level (a vertex every
   * so many samples, two triangles a cell), else the raster's triangles.
   */
  function groundAt(x: number, z: number): number {
    if (walked) {
      const tx = Math.floor(x / walked.spacing + 0.5), tz = Math.floor(z / walked.spacing + 0.5);
      const tile = tiles.get(`${tx}_${tz}`);
      if (tile?.heights && tile.mesh?.visible && tile.segments > 0) {
        const step = walked.spacing / (walked.side - 1);
        const gx = (x - (tx * walked.spacing - walked.spacing / 2)) / step, gz = (z - (tz * walked.spacing - walked.spacing / 2)) / step;
        return renderedGrid(tile.heights, walked.side, (walked.side - 1) / tile.segments, waterLevel, gx, gz);
      }
    }
    return rasterHeights ? renderedRaster(rasterHeights, rasterPixels, radius, waterLevel, x, z) : waterLevel;
  }
  const raycaster = new THREE.Raycaster();
  const pointer = new THREE.Vector2();
  function pick(clientX: number, clientY: number): { x: number; z: number } | null {
    const rect = renderer.domElement.getBoundingClientRect();
    pointer.set(((clientX - rect.left) / rect.width) * 2 - 1, -((clientY - rect.top) / rect.height) * 2 + 1);
    raycaster.setFromCamera(pointer, camera);
    const { origin, direction } = raycaster.ray;
    const exag = shared.exag.value * KM;
    const above = (t: number) => origin.y + direction.y * t - groundAt((origin.x + direction.x * t) / KM, (origin.z + direction.z * t) / KM) * exag;
    let t = 0, previous = 0;
    for (let i = 0; i < PICK_STEPS; i++) {
      const gap = above(t);
      if (gap <= 0) {
        // Halve back between the last point above the ground and this one below it.
        let low = previous, high = t;
        for (let j = 0; j < PICK_REFINES; j++) {
          const middle = (low + high) / 2;
          if (above(middle) > 0) low = middle;
          else high = middle;
        }
        const x = (origin.x + direction.x * high) / KM, z = (origin.z + direction.z * high) / KM;
        return Math.abs(x) <= radius && Math.abs(z) <= radius ? { x, z } : null;
      }
      previous = t;
      // Step by a share of the height above the ground along the ray, never less than 10 m nor more than 20 km.
      t += Math.min(20, Math.max(0.01, (gap / Math.max(-direction.y, 0.05)) * 0.5));
      if (direction.y >= 0 && origin.y + direction.y * t > 60) return null;
    }
    return null;
  }

  const resize = () => {
    const width = container.clientWidth || 800, height = container.clientHeight || 600;
    renderer.setSize(width, height);
    camera.aspect = width / height;
    camera.updateProjectionMatrix();
    redraw();
  };
  const observer = new ResizeObserver(resize);
  observer.observe(container);
  resize();
  controls.addEventListener('change', () => {
    redraw();
    scheduleWalked();
  });
  // Drawn on change only: a still view costs nothing, and a software-GL screenshot can catch it.
  renderer.setAnimationLoop(() => {
    if (controls.update()) dirty = true;
    if (!dirty) return;
    dirty = false;
    renderer.render(scene, camera);
    placeLabels();
    window.clearTimeout(settledTimer);
    settledTimer = window.setTimeout(() => settledListener?.(), VIEW_SETTLED_MS);
  });

  return {
    setGround(ground) {
      const spacing = (radius * 2) / ground.pixels;
      if (ground.pixels !== gridPixels) {
        const side = (ground.pixels - 1) * spacing * KM;
        const geometry = new THREE.PlaneGeometry(side, side, ground.pixels - 1, ground.pixels - 1);
        geometry.rotateX(-Math.PI / 2);
        terrain.geometry.dispose();
        terrain.geometry = geometry;
        gridPixels = ground.pixels;
      }
      const texture = floatTexture(ground.heights, ground.pixels);
      heightTexture?.dispose();
      heightTexture = texture;
      material.uniforms.heightTex.value = texture;
      material.uniforms.n.value = ground.pixels;
      material.uniforms.spacing.value = spacing;
      shared.rasterTex.value = texture;
      shared.rasterN.value = ground.pixels;
      rasterHeights = ground.heights;
      rasterPixels = ground.pixels;
      seatTarget();
      redraw();
    },
    setDrape(drape) {
      shared.bands.value = drape ? 0 : 1;
      drapeTexture?.dispose();
      drapeTexture = null;
      if (drape) {
        drapeTexture = new THREE.DataTexture(drape.rgba, drape.pixels, drape.pixels, THREE.RGBAFormat);
        drapeTexture.magFilter = THREE.LinearFilter;
        drapeTexture.needsUpdate = true;
      }
      shared.drapeTex.value = drapeTexture ?? blank;
      redraw();
    },
    setLines(lines) {
      const context = overlayCanvas.getContext('2d')!;
      context.clearRect(0, 0, OVERLAY_PIXELS, OVERLAY_PIXELS);
      context.lineCap = context.lineJoin = 'round';
      const toPixel = (value: number) => ((value + radius) / (radius * 2)) * OVERLAY_PIXELS;
      for (const line of lines) {
        context.strokeStyle = line.colour;
        context.lineWidth = line.width;
        context.beginPath();
        for (let i = 0; i < line.points.length; i += 2) {
          const x = toPixel(line.points[i]), y = toPixel(line.points[i + 1]);
          if (i === 0) context.moveTo(x, y);
          else context.lineTo(x, y);
        }
        context.stroke();
      }
      overlay.needsUpdate = true;
      redraw();
    },
    setCrowns(list) {
      crownData = list;
      crowns.clear();
      for (let i = 0; i < list.length; i++) crowns.add(new THREE.Mesh(pinGeometry, pinMaterial));
      placeCrowns();
      redraw();
    },
    setExaggeration(exaggeration) {
      shared.exag.value = exaggeration;
      placeCrowns();
      seatTarget();
      redraw();
    },
    setWalked(source, onStatus) {
      generation++;
      loading = 0;
      clearWalked();
      for (const geometry of geometries.values()) geometry.dispose();
      geometries.clear();
      walked = source;
      walkedStatus = onStatus;
      if (source?.tiles.length) {
        const xs = source.tiles.map(([x]) => x), zs = source.tiles.map(([, z]) => z);
        maskLow = Math.min(...xs, ...zs);
        maskCount = Math.max(...xs, ...zs) - maskLow + 1;
      } else {
        maskLow = 0;
        maskCount = 1;
      }
      mask.dispose();
      maskData = new Uint8Array(maskCount * maskCount);
      mask = new THREE.DataTexture(maskData, maskCount, maskCount, THREE.RedFormat);
      // A row is maskCount bytes, rarely a multiple of four: read it unpadded.
      mask.unpackAlignment = 1;
      mask.needsUpdate = true;
      shared.maskTex.value = mask;
      shared.maskLow.value = maskLow;
      shared.maskCount.value = maskCount;
      shared.tileSpacing.value = source?.spacing ?? 1;
      if (source) updateWalked();
      else reportWalked();
      redraw();
    },
    setGridShown(shown) {
      shared.gridShown.value = shown ? 1 : 0;
      labelsShown = shown;
      redraw();
    },
    pick,
    flyTo(x, z, km) {
      const ground = groundAt(x, z) * shared.exag.value * KM;
      controls.target.set(x * KM, ground, z * KM);
      camera.position.set(x * KM - km * 0.35, ground + km * 0.75, z * KM + km * 0.6);
      controls.update();
      redraw();
      scheduleWalked();
    },
    onSettled(listener) {
      settledListener = listener;
    },
    setSeamMarked(marked) {
      shared.seamMarked.value = marked ? 1 : 0;
      redraw();
    },
    view() {
      return { x: controls.target.x / KM, z: controls.target.z / KM, km: camera.position.distanceTo(controls.target) };
    },
    dispose() {
      generation++;
      settledListener = null;
      window.clearTimeout(settledTimer);
      window.clearTimeout(settleTimer);
      renderer.setAnimationLoop(null);
      observer.disconnect();
      controls.dispose();
      clearWalked();
      for (const geometry of geometries.values()) geometry.dispose();
      terrain.geometry.dispose();
      material.dispose();
      heightTexture?.dispose();
      drapeTexture?.dispose();
      overlay.dispose();
      mask.dispose();
      blank.dispose();
      pinGeometry.dispose();
      pinMaterial.dispose();
      renderer.dispose();
      container.replaceChildren();
    },
  };
}
