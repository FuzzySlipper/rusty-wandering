import * as THREE from 'three';
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js';

/**
 * The continent in relief (#11263): a fixed grid displaced in the shader by a float height texture, so switching the
 * ground (the game's raster, an influence rule switched off, a proposal) swaps one texture. Scene units are kilometres.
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

export interface ReliefSceneHandle {
  setGround: (ground: ReliefGround) => void;
  /** A drape, or null for height bands drawn from the ground itself. */
  setDrape: (drape: ReliefDrape | null) => void;
  setLines: (lines: ReliefLine[]) => void;
  setCrowns: (crowns: ReliefCrown[]) => void;
  setExaggeration: (exaggeration: number) => void;
  view: () => ReliefView;
  dispose: () => void;
}

const vertexShader = `
  uniform sampler2D heightTex; uniform float n; uniform float exag; uniform float water;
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

const fragmentShader = `
  uniform sampler2D heightTex; uniform sampler2D drapeTex; uniform sampler2D overlayTex;
  uniform float n; uniform float spacing; uniform float exag; uniform float water; uniform float radius; uniform int bands;
  varying vec2 vTex; varying vec3 vWorld; varying float vHeight;
  vec3 heightBands(float h) {
    if (h <= water) return vec3(${SEA_COLOUR.join(', ')});
    float t = clamp(h / ${BANDS_TOP_METRES.toFixed(1)}, 0.0, 1.0);
    vec3 a = vec3(0.33, 0.47, 0.25), b = vec3(0.72, 0.62, 0.42), c = vec3(0.55, 0.47, 0.42), d = vec3(0.95, 0.95, 0.93);
    vec3 col = t < 0.2 ? mix(a, b, t / 0.2) : t < 0.6 ? mix(b, c, (t - 0.2) / 0.4) : mix(c, d, (t - 0.6) / 0.4);
    return col * (abs(fract(h / ${CONTOUR_METRES.toFixed(1)}) - 0.5) > 0.47 ? 0.85 : 1.0);
  }
  void main() {
    float t = 1.0 / n;
    float hl = max(texture2D(heightTex, vTex - vec2(t, 0.0)).r, water), hr = max(texture2D(heightTex, vTex + vec2(t, 0.0)).r, water);
    float hu = max(texture2D(heightTex, vTex - vec2(0.0, t)).r, water), hd = max(texture2D(heightTex, vTex + vec2(0.0, t)).r, water);
    vec3 normal = normalize(vec3(-(hr - hl) * exag / (2.0 * spacing), 1.0, -(hd - hu) * exag / (2.0 * spacing)));
    float light = 0.35 + 0.75 * max(dot(normal, normalize(vec3(-0.6, 0.75, -0.45))), 0.0);
    vec2 world = (vWorld.xz / ${KM} + radius) / (2.0 * radius);
    vec3 col = bands == 1 ? heightBands(vHeight) : texture2D(drapeTex, world).rgb;
    vec4 over = texture2D(overlayTex, world);
    gl_FragColor = vec4(mix(col * light, over.rgb, over.a), 1.0);
  }`;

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
  const material = new THREE.ShaderMaterial({
    vertexShader,
    fragmentShader,
    uniforms: {
      heightTex: { value: blank },
      drapeTex: { value: blank },
      overlayTex: { value: overlay },
      n: { value: 1 },
      spacing: { value: 1 },
      exag: { value: 6 },
      water: { value: waterLevel },
      radius: { value: radius },
      bands: { value: 0 },
    },
  });
  const terrain = new THREE.Mesh(new THREE.BufferGeometry(), material);
  terrain.frustumCulled = false;
  scene.add(terrain);
  const crowns = new THREE.Group();
  scene.add(crowns);
  const pinGeometry = new THREE.CylinderGeometry(0.4, 0.4, 1, 8);
  const pinMaterial = new THREE.MeshBasicMaterial({ color: CROWN_COLOUR });
  let crownData: ReliefCrown[] = [];
  let heightTexture: THREE.DataTexture | null = null;
  let drapeTexture: THREE.DataTexture | null = null;
  let gridPixels = 0;

  let dirty = true;
  const redraw = () => {
    dirty = true;
  };
  const placeCrowns = () => {
    const exag = material.uniforms.exag.value as number;
    crowns.children.forEach((pin, i) => {
      const top = crownData[i].elevation * exag * KM + CROWN_PIN_KM;
      pin.scale.set(1, top, 1);
      pin.position.set(crownData[i].x * KM, top / 2, crownData[i].z * KM);
    });
  };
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
  controls.addEventListener('change', redraw);
  // Drawn on change only: a still view costs nothing, and a software-GL screenshot can catch it.
  renderer.setAnimationLoop(() => {
    if (controls.update()) dirty = true;
    if (!dirty) return;
    dirty = false;
    renderer.render(scene, camera);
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
      const texture = new THREE.DataTexture(ground.heights, ground.pixels, ground.pixels, THREE.RedFormat, THREE.FloatType);
      texture.magFilter = texture.minFilter = THREE.NearestFilter;
      texture.needsUpdate = true;
      heightTexture?.dispose();
      heightTexture = texture;
      material.uniforms.heightTex.value = texture;
      material.uniforms.n.value = ground.pixels;
      material.uniforms.spacing.value = spacing;
      redraw();
    },
    setDrape(drape) {
      material.uniforms.bands.value = drape ? 0 : 1;
      drapeTexture?.dispose();
      drapeTexture = null;
      if (drape) {
        drapeTexture = new THREE.DataTexture(drape.rgba, drape.pixels, drape.pixels, THREE.RGBAFormat);
        drapeTexture.magFilter = THREE.LinearFilter;
        drapeTexture.needsUpdate = true;
      }
      material.uniforms.drapeTex.value = drapeTexture ?? blank;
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
      material.uniforms.exag.value = exaggeration;
      placeCrowns();
      redraw();
    },
    view() {
      return { x: controls.target.x / KM, z: controls.target.z / KM, km: camera.position.distanceTo(controls.target) };
    },
    dispose() {
      renderer.setAnimationLoop(null);
      observer.disconnect();
      controls.dispose();
      terrain.geometry.dispose();
      material.dispose();
      heightTexture?.dispose();
      drapeTexture?.dispose();
      overlay.dispose();
      blank.dispose();
      pinGeometry.dispose();
      pinMaterial.dispose();
      renderer.dispose();
      container.replaceChildren();
    },
  };
}
