import { useEffect, useRef } from 'preact/hooks';
import { mountAtlasCanvas, type AtlasCamera, type AtlasCanvasHandle } from '@asset-studio/viewer-atlas';
import { GRID_ORIGIN, SQUARES, SQUARE_METRES } from './gridRef';
import type {
  CanyonCensus,
  GoldenCaveRow,
  GoldenCrossing,
  GoldenPlace,
  GoldenPlaces,
  GoldenReach,
  GoldenTile,
  GoldenTileCave,
  GoldenWindow,
  GoldenWindowSummary,
  GoldenWorld,
  UndergroundSystemSummary,
  UndergroundDrains,
} from '../types';

/** One thing on the atlas a click can select, and how to refer to it in a design task. */
export interface Pick {
  ref: string;
  kind: 'town' | 'settlement' | 'lake' | 'site' | 'reach' | 'place' | 'crossing' | 'window' | 'map-river' | 'underground' | 'census';
  label: string;
  x: number;
  z: number;
  data: unknown;
}

export interface Camera {
  x: number;
  z: number;
  metresPerPixel: number;
}

export interface AtlasToggles {
  drainage: number; // the least navigability drawn; -1 hides the walked drainage
  mapRivers: boolean;
  canyons: boolean;
  /** The canyon census (#11247): crossings and town pads coloured by where they stand against the canyons. */
  census: boolean;
  lakes: boolean;
  towns: boolean;
  /** The settled land (#11425) by kind: the ports and towns beyond the walkable ones, and the map-only kinds. */
  settled?: Record<string, boolean>;
  /** The trails between the ports, towns and villages (#11454), wider where more routes merge, and their crossroads. */
  trails?: boolean;
  /** The farmland (#11428): each settlement's hinterland by band, finer inside the walking-detail windows. */
  farmland?: boolean;
  sites: boolean;
  windows: boolean;
  detail: boolean;
  places: Record<string, boolean>;
  caves: boolean;
  crossings: boolean;
  walkedRivers: boolean;
  labels: boolean;
  /** The grid references' squares (#11265), named, with their tenths when close. */
  grid: boolean;
  allCaves: boolean;
  underground: boolean;
  undergroundMultiOnly: boolean;
  undergroundMouths: boolean;
  /** The deep drains (#11290): their carved stretches and resurgences. */
  undergroundDrains?: boolean;
}

export const PLACE_COLOURS: Record<string, string> = {
  StandingStones: '#d8d2c4',
  Ruin: '#c5b4e3',
  CaveMouth: '#ff8a5c',
  DungeonEntrance: '#ff5c7a',
  VantagePoint: '#72c4ff',
};

/** A cave way's path points are x, y (height), z: its ground position is the first and third. */
export const CAVE_Z = 2;
const NAVIGABILITY_WIDTH = [0.6, 1.4, 2.4, 3.6];
const NAVIGABILITY_COLOUR = ['#4f8fa0', '#6fb6c9', '#8fd3ea', '#b5ecff'];
const TOWN_COLOUR = '#ffd166';
/** The settled land's kinds (#11425), biggest first, with the colour and radius (px) each is drawn at. */
export const SETTLEMENT_KINDS: Array<{ kind: string; colour: string; radius: number }> = [
  { kind: 'Port', colour: '#ffffff', radius: 7 },
  { kind: 'Town', colour: TOWN_COLOUR, radius: 5.5 },
  { kind: 'Hold', colour: '#4de0e6', radius: 5 },
  { kind: 'Village', colour: '#ff9a3c', radius: 4.5 },
  { kind: 'Hamlet', colour: '#f2e25c', radius: 3.2 },
  { kind: 'Farmstead', colour: '#c8ffa0', radius: 2 },
  { kind: 'TradingPost', colour: '#ff5cf0', radius: 4.5 },
];
/** The smaller kinds are labelled only once a pixel is this many metres or less, so the continent view stays legible. */
const SETTLEMENT_LABEL_METRES_PER_PIXEL: Record<string, number> = { Village: 150, Hamlet: 60, Farmstead: 20, TradingPost: 400 };
const SELECT_COLOUR = '#ffffff';
const DEPTH_BAND_COLOURS = ['#4de0c9', '#f2b84b', '#d96be6'];
const LINK_KIND_COLOURS = ['#7ef0e6', '#56b4ff', '#3a6fe6', '#ff9e64'];
const UNDERGROUND_STYLES = ['ActiveRiver', 'Relict', 'Hypogene', 'Ice'];
// Hillside, sinkhole, resurgence, cliff (#11209 round 3).
const MOUTH_KIND_COLOURS = ['#ff8a5c', '#ffd166', '#4de0c9', '#ff5cf0'];
const PICK_PIXELS = 9;
/** Grid lines: a square's tenths are drawn once they stand this many pixels apart; names once a square is this wide. */
const GRID_TENTH_PIXELS = 24;
const GRID_NAME_PIXELS = 34;
const GRID_COLOUR = 'rgba(255, 243, 214, 0.55)';
const GRID_TENTH_COLOUR = 'rgba(255, 243, 214, 0.22)';
/** The canyon census's cases (#11247): green is sound, red has no way up or out. */
export const CENSUS_COLOURS: Record<string, string> = {
  'rim-bridge': '#5ce08a',
  'floor-deep': '#ff4d4d',
  'floor-shallow': '#ffd166',
  wall: '#ff9e3d',
  'rim-bridge-on-wall': '#ff9e3d',
  rim: '#8fd3ea',
  apron: '#b8c4c8',
  None: '#5ce08a',
  Apron: '#b8c4c8',
  Rim: '#8fd3ea',
  Wall: '#ff9e3d',
  Floor: '#ff4d4d',
};
/** A canyon bridge's deck stretches by what carries them (#11251): Primary stone pale, rope straw, timber and planks brown. */
export const KIT_COLOURS: Record<string, string> = {
  PrimaryDeck: '#efe6cf',
  Primary: '#efe6cf',
  Rope: '#e8c547',
  Timber: '#b07a45',
  Planks: '#b07a45',
  Truss: '#7a4f28',
};

/** How far a Primary tower stands from a canyon bridge's line (m), as CanyonBridgeKit places it beside the deck. */
const TOWER_OFFSET_METRES = 6.6;
/** Places, caves and crossings show once a pixel is this many metres or fewer: closer than that they would be a smear. */
export const DETAIL_METRES_PER_PIXEL = 40;
const MIN_METRES_PER_PIXEL = 0.5;
const ZOOM_STEP = 1.2;

export function AtlasView({
  world,
  base,
  places,
  drainage,
  mapRivers,
  canyons,
  census,
  windows,
  details,
  detailImages,
  farmland,
  tiles,
  caveList,
  undergroundSystems,
  undergroundDrains,
  undergroundLevel,
  failedTiles,
  tileSpacing,
  toggles,
  camera,
  selected,
  onCamera,
  onPick,
  onHover,
}: {
  world: GoldenWorld;
  base: HTMLCanvasElement | null;
  places: GoldenPlaces | null;
  drainage: GoldenReach[];
  mapRivers: number[][] | null;
  /** Canyons (#11227): each one's centreline as x, z, depth per point. */
  canyons: Array<{ source: string; reach: number; points: number[] }> | null;
  census: CanyonCensus | null;
  windows: GoldenWindowSummary[];
  details: Record<string, GoldenWindow>;
  detailImages: Record<string, HTMLCanvasElement>;
  /** The farmland's band images (#11428): the continent's, and each walking-detail window's by id. */
  farmland: { continent: HTMLCanvasElement | null; windows: Record<string, HTMLCanvasElement> };
  tiles: GoldenTile[];
  caveList: GoldenCaveRow[] | null;
  undergroundSystems: UndergroundSystemSummary[] | null;
  undergroundDrains: UndergroundDrains | null;
  undergroundLevel: string;
  failedTiles: Array<[number, number]>;
  tileSpacing: number;
  toggles: AtlasToggles;
  camera: Camera;
  selected: Pick | null;
  onCamera: (camera: Camera) => void;
  onPick: (pick: Pick | null) => void;
  onHover: (point: { x: number; z: number } | null) => void;
}) {
  const wrap = useRef<HTMLDivElement>(null);
  const atlas = useRef<AtlasCanvasHandle | null>(null);
  // The camera the canvas draws with, which leads the page's during a drag or a wheel zoom, and the canvas's size.
  const cameraRef = useRef(camera);
  const size = useRef({ width: 800, height: 600 });

  const toScreen = (x: number, z: number, c = cameraRef.current) => ({
    sx: (x - c.x) / c.metresPerPixel + size.current.width / 2,
    sy: (z - c.z) / c.metresPerPixel + size.current.height / 2,
  });
  const toWorld = (sx: number, sy: number, c = cameraRef.current) => ({
    x: (sx - size.current.width / 2) * c.metresPerPixel + c.x,
    z: (sy - size.current.height / 2) * c.metresPerPixel + c.z,
  });

  /** The atlas's vectors over the rasters the canvas draws (#11517): rivers, places, caves, towns, the grid, the selection. */
  function draw(context: CanvasRenderingContext2D) {
    const { width, height } = size.current;
    const c = cameraRef.current;
    const fine = c.metresPerPixel <= DETAIL_METRES_PER_PIXEL;
    context.imageSmoothingEnabled = false;
    // A flat point list: x then z at zOffset within each stride (rivers x,z[,halfWidth]; cave ways x,y,z).
    const line = (points: number[], stride: number, zOffset = 1) => {
      context.beginPath();
      for (let i = 0; i < points.length; i += stride) {
        const p = toScreen(points[i], points[i + zOffset]);
        if (i === 0) context.moveTo(p.sx, p.sy);
        else context.lineTo(p.sx, p.sy);
      }
      context.stroke();
    };
    context.lineCap = 'round';
    context.lineJoin = 'round';
    if (toggles.mapRivers && mapRivers) {
      context.strokeStyle = 'rgba(255, 230, 140, 0.75)';
      context.lineWidth = 1;
      for (const reach of mapRivers) line(reach, 3);
    }
    if (toggles.canyons && canyons) {
      // Drawn under the rivers, wide and coloured by depth: natural pale shallow to deep red at 300 m; ruin (#11248) pale blue to violet at 180 m.
      for (const canyon of canyons) {
        const pts = canyon.points;
        const ruin = canyon.source === 'Ruin';
        for (let i = 3; i < pts.length; i += 3) {
          const depth = Math.min(1, (pts[i - 1] + pts[i + 2]) / 2 / (ruin ? 180 : 300));
          context.strokeStyle = ruin
            ? `rgba(${Math.round(190 - 40 * depth)}, ${Math.round(230 - 190 * depth)}, 255, 0.9)`
            : `rgba(${Math.round(255 - 55 * depth)}, ${Math.round(220 - 190 * depth)}, ${Math.round(140 - 100 * depth)}, 0.9)`;
          context.lineWidth = canyon.source === 'Natural' ? 4 : 3;
          const a = toScreen(pts[i - 3], pts[i - 2]);
          const b = toScreen(pts[i], pts[i + 1]);
          context.beginPath();
          context.moveTo(a.sx, a.sy);
          context.lineTo(b.sx, b.sy);
          context.stroke();
        }
      }
    }
    if (toggles.drainage >= 0) {
      for (const reach of drainage) {
        if (reach.navigability < toggles.drainage) continue;
        context.strokeStyle = NAVIGABILITY_COLOUR[reach.navigability] ?? NAVIGABILITY_COLOUR[0];
        context.lineWidth = NAVIGABILITY_WIDTH[reach.navigability] ?? 1;
        line(reach.points, 2);
        // A stretch whose stream has sunk into limestone (#11330): its dry valley, dashed in an earth colour over the river's line.
        if (reach.dry) {
          context.save();
          context.strokeStyle = '#d8b377';
          context.setLineDash([5, 4]);
          for (let d = 0; d + 1 < reach.dry.length; d += 2) {
            line(reach.points.slice(Math.max(0, reach.dry[d] - 1) * 2, Math.min(reach.points.length, (reach.dry[d + 1] + 1) * 2)), 2);
          }
          context.restore();
        }
      }
    }
    if (fine) {
      for (const detail of Object.values(details)) {
        if (toggles.walkedRivers) {
          for (const river of detail.rivers) {
            context.strokeStyle = 'rgba(120, 200, 230, 0.55)';
            for (let i = 0; i + 5 < river.points.length; i += 3) {
              // No water along a stretch whose stream has sunk (#11330).
              const at = i / 3;
              let sunk = false;
              for (let d = 0; river.dry && d + 1 < river.dry.length; d += 2) sunk ||= at >= river.dry[d] && at < river.dry[d + 1];
              if (sunk) continue;
              const a = toScreen(river.points[i], river.points[i + 1]);
              const b = toScreen(river.points[i + 3], river.points[i + 4]);
              context.lineWidth = Math.max(1, (2 * river.points[i + 2]) / c.metresPerPixel);
              context.beginPath();
              context.moveTo(a.sx, a.sy);
              context.lineTo(b.sx, b.sy);
              context.stroke();
            }
          }
        }
      }
      // The whole continent's places, cave ways and crossings, from the region tiles loaded about the view.
      for (const tile of tiles) {
        if (toggles.crossings) {
          context.strokeStyle = '#e4b282';
          context.lineWidth = 3;
          for (const crossing of tile.crossings) line([crossing[2], crossing[3], crossing[4], crossing[5]], 2);
        }
        if (toggles.caves) {
          context.strokeStyle = 'rgba(255, 138, 92, 0.85)';
          context.lineWidth = 2;
          context.setLineDash([4, 3]);
          for (const cave of tile.caves) line(cave.path, 3, CAVE_Z);
          context.setLineDash([]);
        }
        for (const place of tile.places) {
          const kind = world.placeKinds[place[2]];
          if (!toggles.places[kind]) continue;
          const p = toScreen(place[3], place[4]);
          context.fillStyle = PLACE_COLOURS[kind] ?? '#ffffff';
          context.beginPath();
          context.arc(p.sx, p.sy, kind === 'CaveMouth' || kind === 'DungeonEntrance' ? 4.5 : 3, 0, Math.PI * 2);
          context.fill();
        }
      }
    } else if (toggles.allCaves && caveList) {
      // Far out, every cave mouth that has a way underground, as a dot.
      context.fillStyle = 'rgba(255, 138, 92, 0.55)';
      for (const cave of caveList) {
        const p = toScreen(cave.x, cave.z);
        if (p.sx < -2 || p.sy < -2 || p.sx > width + 2 || p.sy > height + 2) continue;
        context.fillRect(p.sx - 0.75, p.sy - 0.75, 1.5, 1.5);
      }
    }
    // Underground cave-system plan overlay (#11209): systems, box footprints, inter-box links and mouths.
    // The deep drains (#11290): each carved stretch a cyan line, a sump on the lattice dashed; each resurgence a large cyan
    // drop, ringed white where it rises from a grotto, hollow where it rises unseen under a lake or the sea.
    if (toggles.underground && toggles.undergroundDrains && undergroundDrains) {
      context.lineWidth = c.metresPerPixel <= 85 ? 3 : 1.5;
      for (const [x0, z0, x1, z1, , sump] of undergroundDrains.stretches) {
        const a = toScreen(x0, z0), b = toScreen(x1, z1);
        if (Math.max(a.sx, b.sx) < 0 || Math.max(a.sy, b.sy) < 0 || Math.min(a.sx, b.sx) > width || Math.min(a.sy, b.sy) > height) continue;
        context.strokeStyle = sump ? 'rgba(120, 170, 200, 0.8)' : 'rgba(0, 230, 255, 0.9)';
        if (sump) context.setLineDash([3, 3]);
        context.beginPath();
        context.moveTo(a.sx, a.sy);
        context.lineTo(b.sx, b.sy);
        context.stroke();
        context.setLineDash([]);
      }
      for (const drain of undergroundDrains.drains) {
        const p = toScreen(drain.rs?.[0] ?? drain.x, drain.rs?.[1] ?? drain.z);
        if (p.sx < -20 || p.sy < -20 || p.sx > width + 20 || p.sy > height + 20) continue;
        context.fillStyle = drain.rs ? '#00e6ff' : 'transparent';
        context.strokeStyle = drain.rs?.[2] === 1 ? '#ffffff' : '#0b3a44';
        context.lineWidth = drain.rs?.[2] === 1 ? 2 : 1.5;
        context.beginPath();
        context.arc(p.sx, p.sy, 6, 0, Math.PI * 2);
        if (drain.rs) context.fill();
        context.stroke();
      }
    }
    if (toggles.underground && undergroundSystems) {
      const showBoxes = c.metresPerPixel <= 85;
      for (const sys of undergroundSystems) {
        if (toggles.undergroundMultiOnly && !sys.m) continue;
        const anchor = toScreen(sys.x, sys.z);
        if (anchor.sx < -80 || anchor.sy < -80 || anchor.sx > width + 80 || anchor.sy > height + 80) continue;
        if (showBoxes) {
          for (const [ox, oz, sx, sz, band] of sys.boxes) {
            const p = toScreen(ox, oz);
            const bw = Math.max(2, sx / c.metresPerPixel);
            const bh = Math.max(2, sz / c.metresPerPixel);
            const col = DEPTH_BAND_COLOURS[band] ?? DEPTH_BAND_COLOURS[0];
            context.fillStyle = sys.m ? `${col}38` : `${col}22`;
            context.strokeStyle = col;
            context.lineWidth = sys.m ? 1.5 : 1;
            context.fillRect(p.sx, p.sy, bw, bh);
            context.strokeRect(p.sx, p.sy, bw, bh);
          }
          for (const [x0, z0, x1, z1, kind] of sys.links) {
            const a = toScreen(x0, z0);
            const b = toScreen(x1, z1);
            context.strokeStyle = LINK_KIND_COLOURS[kind] ?? '#7ef0e6';
            context.lineWidth = 2;
            if (kind === 2) context.setLineDash([4, 3]);
            context.beginPath();
            context.moveTo(a.sx, a.sy);
            context.lineTo(b.sx, b.sy);
            context.stroke();
            context.setLineDash([]);
          }
          // Trunks joining the system to its network (#11260): a pale line from its port to the trunk's middle.
          for (const [x0, z0, x1, z1] of sys.tr ?? []) {
            const a = toScreen(x0, z0), b = toScreen(x1, z1);
            context.strokeStyle = 'rgba(214, 196, 255, 0.85)';
            context.lineWidth = 2;
            context.beginPath();
            context.moveTo(a.sx, a.sy);
            context.lineTo(b.sx, b.sy);
            context.stroke();
          }
          // The karst on the surface (#11331): a doline's bowl as a brown ring, a collapse's shaft as a dark disc, each at its
          // own size and never smaller than a few pixels.
          if (toggles.undergroundMouths) {
            for (const [x, z, radius] of sys.dl ?? []) {
              const p = toScreen(x, z), edge = toScreen(x + radius, z);
              context.strokeStyle = '#b07a3c';
              context.lineWidth = 2;
              context.beginPath();
              context.arc(p.sx, p.sy, Math.max(5, Math.abs(edge.sx - p.sx)), 0, Math.PI * 2);
              context.stroke();
            }
            for (const [x, z, radius] of sys.op ?? []) {
              const p = toScreen(x, z), edge = toScreen(x + radius, z);
              context.fillStyle = '#1b1511';
              context.strokeStyle = '#e0b070';
              context.lineWidth = 2;
              context.beginPath();
              context.arc(p.sx, p.sy, Math.max(6, Math.abs(edge.sx - p.sx)), 0, Math.PI * 2);
              context.fill();
              context.stroke();
            }
          }
          // The spring (#11330): a blue drop where the system's water comes out, ringed where the lowest level comes out there;
          // a teal one where it rises from a grotto (#11352).
          if (toggles.undergroundMouths && sys.sp) {
            const p = toScreen(sys.sp[0], sys.sp[1]);
            context.fillStyle = sys.sp[4] === 1 ? '#3fe0c0' : '#4fb6ff';
            context.strokeStyle = sys.sp[3] === 1 ? '#ffffff' : '#101412';
            context.lineWidth = sys.sp[3] === 1 ? 2 : 1;
            context.beginPath();
            context.arc(p.sx, p.sy, 4, 0, Math.PI * 2);
            context.fill();
            context.stroke();
          }
          if (toggles.undergroundMouths) {
            for (const mouth of sys.mouths) {
              const [mx, mz, kind] = mouth;
              // A monumental canyon entrance (#11249) carries a fifth element: a larger gold diamond.
              const monumental = mouth.length > 4 && mouth[4] === 1;
              const r = monumental ? 8 : 4;
              const p = toScreen(mx, mz);
              context.fillStyle = monumental ? '#f2c14e' : (MOUTH_KIND_COLOURS[kind] ?? '#ff8a5c');
              context.strokeStyle = '#101412';
              context.lineWidth = 1;
              context.beginPath();
              context.moveTo(p.sx, p.sy - r);
              context.lineTo(p.sx + r, p.sy);
              context.lineTo(p.sx, p.sy + r);
              context.lineTo(p.sx - r, p.sy);
              context.closePath();
              context.fill();
              context.stroke();
            }
          }
        } else {
          // Continent zoom: multi-box systems stand out as bright rings, single-box as small depth-tinted dots.
          const band = sys.d >= 60 ? 2 : sys.d >= 30 ? 1 : 0;
          const col = DEPTH_BAND_COLOURS[band];
          if (sys.m) {
            context.strokeStyle = col;
            context.fillStyle = `${col}66`;
            context.lineWidth = 1.2;
            context.beginPath();
            context.arc(anchor.sx, anchor.sy, Math.min(5, 2 + sys.boxes.length * 0.45), 0, Math.PI * 2);
            context.fill();
            context.stroke();
          } else {
            context.fillStyle = `${col}88`;
            context.fillRect(anchor.sx - 1, anchor.sy - 1, 2, 2);
          }
        }
      }
    }
    // Tiles the generator could not make: the export recorded their error.
    context.strokeStyle = '#ff5c5c';
    context.lineWidth = 2;
    context.setLineDash([6, 4]);
    for (const [tx, tz] of failedTiles) {
      const corner = toScreen((tx - 0.5) * tileSpacing, (tz - 0.5) * tileSpacing);
      context.strokeRect(corner.sx, corner.sy, tileSpacing / c.metresPerPixel, tileSpacing / c.metresPerPixel);
    }
    context.setLineDash([]);
    if (toggles.windows) {
      context.strokeStyle = 'rgba(228, 178, 130, 0.8)';
      context.lineWidth = 1;
      context.setLineDash([5, 4]);
      for (const window of windows) {
        const corner = toScreen(window.x - window.half, window.z - window.half);
        context.strokeRect(corner.sx, corner.sy, (2 * window.half) / c.metresPerPixel, (2 * window.half) / c.metresPerPixel);
      }
      context.setLineDash([]);
    }
    context.font = '12px system-ui, sans-serif';
    context.textBaseline = 'middle';
    if (places && toggles.lakes) {
      for (const lake of places.lakes) {
        const p = toScreen(lake.x, lake.z);
        context.strokeStyle = '#9fbcc0';
        context.lineWidth = 1.5;
        context.beginPath();
        context.arc(p.sx, p.sy, 4, 0, Math.PI * 2);
        context.stroke();
        if (toggles.labels) {
          context.fillStyle = '#cfe3e6';
          context.fillText(lake.name || `${lake.kind} lake ${lake.id}`, p.sx + 7, p.sy);
        }
      }
    }
    if (places && toggles.sites) {
      for (const site of places.sites) {
        const p = toScreen(site.x, site.z);
        context.fillStyle = '#c5b4e3';
        context.fillRect(p.sx - 3, p.sy - 3, 6, 6);
        if (toggles.labels) {
          context.fillStyle = '#e4dcf0';
          context.fillText(site.name, p.sx + 7, p.sy);
        }
      }
    }
    if (toggles.census && census) {
      // The census's own canyons, thin, so its crossings read against the canyons they were taken with (#11247).
      context.strokeStyle = 'rgba(255, 120, 60, 0.55)';
      context.lineWidth = 2;
      for (const canyon of census.canyonLines) line(canyon.points, 3);
      for (const crossing of census.crossings) {
        const colour = CENSUS_COLOURS[crossing.case] ?? '#ffffff';
        context.strokeStyle = colour;
        context.lineWidth = 3;
        line([crossing.from[0], crossing.from[1], crossing.to[0], crossing.to[1]], 2);
        if (crossing.kit) {
          // Its deck stretches over the case line, in the kit's colours, and its Primary piers as dark ticks (#11251).
          const span = crossing.span || 1;
          const at = (along: number) => [
            crossing.from[0] + ((crossing.to[0] - crossing.from[0]) * along) / span,
            crossing.from[1] + ((crossing.to[1] - crossing.from[1]) * along) / span,
          ];
          context.lineWidth = 6;
          for (const piece of crossing.kit.pieces) {
            context.strokeStyle = KIT_COLOURS[piece.kind] ?? '#ffffff';
            line([...at(piece.from), ...at(piece.to)], 2);
          }
          context.fillStyle = '#141414';
          for (const pier of crossing.kit.piers) {
            const [x, z] = at(pier);
            const q = toScreen(x, z);
            context.fillRect(q.sx - 2.5, q.sy - 2.5, 5, 5);
          }
          // Its Primary towers beside the deck, as cream discs ringed dark.
          const ux = (crossing.to[0] - crossing.from[0]) / span;
          const uz = (crossing.to[1] - crossing.from[1]) / span;
          for (const tower of crossing.kit.towers ?? []) {
            const [x, z] = at(tower.along);
            const q = toScreen(x + uz * tower.side * TOWER_OFFSET_METRES, z - ux * tower.side * TOWER_OFFSET_METRES);
            context.fillStyle = KIT_COLOURS.Primary;
            context.strokeStyle = '#141414';
            context.lineWidth = 1.5;
            context.beginPath();
            context.arc(q.sx, q.sy, Math.max(3, 3.2 / c.metresPerPixel), 0, Math.PI * 2);
            context.fill();
            context.stroke();
          }
        }
        const p = toScreen(crossing.x, crossing.z);
        context.fillStyle = colour;
        context.strokeStyle = '#141414';
        context.lineWidth = 1.5;
        context.beginPath();
        context.arc(p.sx, p.sy, 4.5, 0, Math.PI * 2);
        context.fill();
        context.stroke();
      }
      for (const settlement of census.settlements) {
        const p = toScreen(settlement.x, settlement.z);
        context.strokeStyle = CENSUS_COLOURS[settlement.worst] ?? '#ffffff';
        context.lineWidth = 2.5;
        context.beginPath();
        context.arc(p.sx, p.sy, Math.max(10, 54 / c.metresPerPixel), 0, Math.PI * 2);
        context.stroke();
      }
    }
    if (places?.trails && toggles.trails) {
      // The trails (#11454), under the settlements: wider and darker where more routes run along them.
      for (const path of [...places.trails.paths].sort((a, b) => a.uses - b.uses)) {
        context.strokeStyle = path.uses > 2 ? 'rgba(120, 62, 22, 0.95)' : 'rgba(176, 112, 58, 0.9)';
        context.lineWidth = Math.min(4, 1 + (0.6 * path.uses));
        line(path.points, 2);
      }
      context.fillStyle = '#5a2e0e';
      for (const crossroads of places.trails.crossroads) {
        const p = toScreen(crossroads.x, crossroads.z);
        context.fillRect(p.sx - 2, p.sy - 2, 4, 4);
      }
    }
    if (places?.settlements && toggles.settled) {
      // The settled land (#11425), smallest first so the bigger kinds draw over them; the walkable towns draw on top below.
      const walkable = new Set(places.towns.map(town => town.key));
      for (const style of [...SETTLEMENT_KINDS].reverse()) {
        if (!toggles.settled[style.kind]) continue;
        for (const settlement of places.settlements) {
          if (settlement.kind !== style.kind || (toggles.towns && walkable.has(settlement.key))) continue;
          const p = toScreen(settlement.x, settlement.z);
          if (p.sx < -20 || p.sy < -20 || p.sx > width + 20 || p.sy > height + 20) continue;
          context.fillStyle = style.colour;
          context.strokeStyle = '#1b1712';
          context.lineWidth = 1.2;
          context.beginPath();
          if (style.kind === 'TradingPost') {
            context.moveTo(p.sx, p.sy - style.radius);
            context.lineTo(p.sx + style.radius, p.sy);
            context.lineTo(p.sx, p.sy + style.radius);
            context.lineTo(p.sx - style.radius, p.sy);
            context.closePath();
          } else context.arc(p.sx, p.sy, style.radius, 0, Math.PI * 2);
          context.fill();
          context.stroke();
          if (toggles.labels && c.metresPerPixel <= (SETTLEMENT_LABEL_METRES_PER_PIXEL[style.kind] ?? Infinity)) {
            context.font = '12px system-ui, sans-serif';
            context.strokeStyle = 'rgba(16, 20, 18, 0.85)';
            context.lineWidth = 3;
            context.strokeText(settlement.name, p.sx + 7, p.sy);
            context.fillStyle = '#f2eee5';
            context.fillText(settlement.name, p.sx + 7, p.sy);
          }
        }
      }
    }
    if (places && toggles.towns) {
      for (const town of places.towns) {
        const p = toScreen(town.x, town.z);
        context.fillStyle = TOWN_COLOUR;
        context.strokeStyle = '#271c13';
        context.lineWidth = 2;
        context.beginPath();
        context.arc(p.sx, p.sy, town.kind === 'Port' ? 7 : 5.5, 0, Math.PI * 2);
        context.fill();
        context.stroke();
        if (toggles.labels) {
          context.font = '600 13px system-ui, sans-serif';
          context.strokeStyle = 'rgba(16, 20, 18, 0.85)';
          context.lineWidth = 3;
          context.strokeText(town.name, p.sx + 10, p.sy);
          context.fillStyle = '#fff3d0';
          context.fillText(town.name, p.sx + 10, p.sy);
          context.font = '12px system-ui, sans-serif';
        }
      }
    }
    if (toggles.grid) {
      // The grid references' squares (#11265): each square's edges, its tenths when they have room, and its name.
      const squarePixels = SQUARE_METRES / c.metresPerPixel;
      const corner = toScreen(GRID_ORIGIN, GRID_ORIGIN);
      const tenths = squarePixels / 10 >= GRID_TENTH_PIXELS;
      const steps = tenths ? SQUARES * 10 : SQUARES;
      const stepPixels = squarePixels * (SQUARES / steps);
      const span = SQUARES * squarePixels;
      for (let k = 0; k <= steps; k++) {
        const along = k * stepPixels;
        const square = !tenths || k % 10 === 0;
        if (corner.sx + along < 0 && corner.sy + along < 0) continue;
        context.strokeStyle = square ? GRID_COLOUR : GRID_TENTH_COLOUR;
        context.lineWidth = square ? 1.2 : 1;
        context.beginPath();
        context.moveTo(corner.sx + along, Math.max(corner.sy, 0));
        context.lineTo(corner.sx + along, Math.min(corner.sy + span, height));
        context.moveTo(Math.max(corner.sx, 0), corner.sy + along);
        context.lineTo(Math.min(corner.sx + span, width), corner.sy + along);
        context.stroke();
      }
      if (squarePixels >= GRID_NAME_PIXELS) {
        context.font = '600 12px system-ui, sans-serif';
        context.fillStyle = 'rgba(255, 243, 214, 0.85)';
        for (let row = 0; row < SQUARES; row++)
          for (let column = 0; column < SQUARES; column++) {
            const x = corner.sx + column * squarePixels + 4, y = corner.sy + row * squarePixels + 14;
            if (x < -40 || y < -20 || x > width || y > height) continue;
            context.fillText(`${column},${row}`, x, y);
          }
      }
    }
    if (selected) {
      const p = toScreen(selected.x, selected.z);
      context.strokeStyle = SELECT_COLOUR;
      context.lineWidth = 2;
      context.beginPath();
      context.arc(p.sx, p.sy, 11, 0, Math.PI * 2);
      context.stroke();
      if (selected.kind === 'reach') line((selected.data as GoldenReach).points, 2);
    }
    // A scale bar, so distances read without a grid.
    const target = 120 * c.metresPerPixel;
    const magnitude = 10 ** Math.floor(Math.log10(target));
    const metres = [1, 2, 5, 10].map(m => m * magnitude).filter(m => m <= target).pop() ?? magnitude;
    const barWidth = metres / c.metresPerPixel;
    context.fillStyle = '#f2eee5';
    context.fillRect(16, height - 22, barWidth, 3);
    context.fillText(metres >= 1000 ? `${metres / 1000} km` : `${metres} m`, 16 + barWidth + 8, height - 21);
  }

  function pickAt(sx: number, sy: number): Pick | null {
    const c = cameraRef.current;
    const candidates: Pick[] = [];
    if (places && toggles.towns)
      for (const town of places.towns) candidates.push({ ref: town.key, kind: 'town', label: town.name, x: town.x, z: town.z, data: town });
    if (places?.settlements && toggles.settled)
      for (const settlement of places.settlements)
        if (toggles.settled[settlement.kind])
          candidates.push({ ref: settlement.key, kind: 'settlement', label: `${settlement.kind} ${settlement.name}`, x: settlement.x, z: settlement.z, data: settlement });
    if (toggles.census && census) {
      for (const crossing of census.crossings)
        candidates.push({
          ref: crossing.id,
          kind: 'census',
          label: `Crossing ${crossing.id} (${crossing.case}${crossing.kit ? `, ${crossing.kit.kind} ${crossing.span} m` : ''})`,
          x: crossing.x,
          z: crossing.z,
          data: crossing,
        });
      for (const settlement of census.settlements)
        candidates.push({ ref: `census:${settlement.name}`, kind: 'census', label: `${settlement.kind} ${settlement.name} (pad: ${settlement.worst})`, x: settlement.x, z: settlement.z, data: settlement });
    }
    if (places && toggles.sites)
      for (const site of places.sites) candidates.push({ ref: `site:${site.name}`, kind: 'site', label: site.name, x: site.x, z: site.z, data: site });
    if (places && toggles.lakes)
      for (const lake of places.lakes)
        candidates.push({ ref: lake.key, kind: 'lake', label: lake.name || `${lake.kind} lake ${lake.id}`, x: lake.x, z: lake.z, data: lake });
    if (c.metresPerPixel <= DETAIL_METRES_PER_PIXEL) {
      for (const tile of tiles) {
        const caves = new Map(tile.caves.map(cave => [cave.id, cave]));
        for (const row of tile.places) {
          const kind = world.placeKinds[row[2]];
          if (!toggles.places[kind]) continue;
          const id = `poi:${row[0]}:${row[1]}`;
          candidates.push({ ref: id, kind: 'place', label: `${kind} ${id}`, x: row[3], z: row[4], data: placeOf(row, kind, caves.get(id)) });
        }
        if (toggles.crossings)
          for (const row of tile.crossings)
            candidates.push({
              ref: `crossing:${row[0]}:${row[1]}`,
              kind: 'crossing',
              label: `Crossing crossing:${row[0]}:${row[1]}`,
              x: (row[2] + row[4]) / 2,
              z: (row[3] + row[5]) / 2,
              data: crossingOf(row),
            });
      }
    } else if (toggles.allCaves && caveList) {
      for (const cave of caveList) candidates.push({ ref: cave.id, kind: 'place', label: `CaveMouth ${cave.id}`, x: cave.x, z: cave.z, data: cave });
    }
    if (toggles.underground && toggles.undergroundDrains && undergroundDrains) {
      for (const drain of undergroundDrains.drains) {
        const x = drain.rs?.[0] ?? drain.x, z = drain.rs?.[1] ?? drain.z;
        candidates.push({
          ref: `dd:${drain.id}`,
          kind: 'underground',
          label: `Deep drain ${drain.id}: resurgence ${drain.rs ? (drain.rs[2] === 1 ? 'from a grotto' : 'in a rise pool') : 'unseen'} (${undergroundLevel})`,
          x,
          z,
          data: {
            drain: drain.id,
            outlet: drain.kind,
            flowCubicMetresASecond: drain.flow,
            joinedSystems: drain.joins,
            carvedKm: drain.km,
            mostCoverMetres: drain.cover,
            resurgenceSize: drain.rs?.[3] ?? 0,
          },
        });
      }
    }
    if (toggles.underground && undergroundSystems) {
      for (const sys of undergroundSystems) {
        if (toggles.undergroundMultiOnly && !sys.m) continue;
        const p = toScreen(sys.x, sys.z);
        if (Math.abs(p.sx - sx) > 60 || Math.abs(p.sy - sy) > 60) continue;
        candidates.push({
          ref: sys.id,
          kind: 'underground',
          label: `Underground ${sys.m ? `${sys.boxes.length}-box system` : 'single cave'}${sys.lv && sys.lv > 1 ? `, ${sys.lv} levels` : ''} (${undergroundLevel})`,
          x: sys.x,
          z: sys.z,
          data: {
            level: undergroundLevel,
            id: sys.id,
            boxes: sys.boxes.length,
            links: sys.links.length,
            mouths: sys.mouths.length,
            bigSpaces: sys.big.length,
            floorBelowGroundMetres: sys.d,
            levels: sys.lv ?? 1,
            style: UNDERGROUND_STYLES[sys.st ?? 0] ?? 'ActiveRiver',
            regionalFloor: sys.f === 1,
            solubility: sys.s,
            hardness: sys.h,
            biome: sys.b,
            tile: sys.tile.join(', '),
            drain: sys.dr ?? 'none',
          },
        });
      }
    }
    let best: Pick | null = null;
    let bestDistance = PICK_PIXELS;
    for (const candidate of candidates) {
      const p = toScreen(candidate.x, candidate.z);
      const distance = Math.hypot(p.sx - sx, p.sy - sy);
      if (distance < bestDistance) {
        best = candidate;
        bestDistance = distance;
      }
    }
    if (best || toggles.drainage < 0) return best;
    // Otherwise the nearest walked reach drawn under the cursor.
    let reachBest: GoldenReach | null = null;
    let reachDistance = PICK_PIXELS / 2 + 2;
    const point = toWorld(sx, sy);
    for (const reach of drainage) {
      if (reach.navigability < toggles.drainage) continue;
      for (let i = 0; i + 3 < reach.points.length; i += 2) {
        const distance = segmentDistance(point.x, point.z, reach.points[i], reach.points[i + 1], reach.points[i + 2], reach.points[i + 3]) / c.metresPerPixel;
        if (distance < reachDistance) {
          reachDistance = distance;
          reachBest = reach;
        }
      }
    }
    if (!reachBest) return null;
    const middle = Math.floor(reachBest.points.length / 4) * 2;
    return { ref: reachBest.key, kind: 'reach', label: `Reach ${reachBest.key}`, x: reachBest.points[middle], z: reachBest.points[middle + 1], data: reachBest };
  }

  const latest = useRef({ draw, pickAt, onCamera, onPick, onHover });
  latest.current = { draw, pickAt, onCamera, onPick, onHover };

  // One canvas a mount (@asset-studio/viewer-atlas): it pans and zooms, and this view draws over it and answers its clicks.
  useEffect(() => {
    const element = wrap.current;
    if (!element) return;
    const bounds = { minX: -world.radius, maxX: world.radius, minY: -world.radius, maxY: world.radius };
    const shortest = Math.max(1, Math.min(element.clientWidth || 800, element.clientHeight || 600));
    const handle = mountAtlasCanvas(element, {
      bounds,
      initialCamera: toAtlas(cameraRef.current),
      minZoom: shortest / (world.radius * 2.4),
      maxZoom: 1 / MIN_METRES_PER_PIXEL,
      wheelFactor: ZOOM_STEP,
      background: BACKGROUND,
      onCameraChange: next => {
        cameraRef.current = fromAtlas(next);
        latest.current.onCamera(cameraRef.current);
      },
      onPick: (_hit, wx, wy) => {
        const [sx, sy] = toPixels(wx, wy);
        latest.current.onPick(latest.current.pickAt(sx, sy));
      },
      onHover: (_hit, wx, wy) => latest.current.onHover({ x: wx, z: wy }),
    });
    const toPixels = (wx: number, wy: number) => {
      const { width, height, camera: at } = handle.getViewport();
      return [(wx - at.cx) * at.zoom + width / 2, (wy - at.cy) * at.zoom + height / 2] as const;
    };
    const removeOverlay = handle.addOverlay('wandering', 0, ({ ctx, viewport }) => {
      size.current = { width: viewport.width, height: viewport.height };
      cameraRef.current = fromAtlas(viewport.camera);
      latest.current.draw(ctx);
    });
    const left = () => latest.current.onHover(null);
    handle.canvas.addEventListener('pointerleave', left);
    atlas.current = handle;
    return () => {
      handle.canvas.removeEventListener('pointerleave', left);
      removeOverlay();
      handle.dispose();
      atlas.current = null;
    };
  }, [world.radius]);

  // The page moved the camera (a link, a search, a fly to): the canvas follows. Its own moves come back equal.
  useEffect(() => {
    const handle = atlas.current;
    if (!handle) return;
    const shown = fromAtlas(handle.getCamera());
    const close = (a: number, b: number) => Math.abs(a - b) <= Math.max(1e-6, Math.abs(b) * 1e-9);
    if (!close(shown.x, camera.x) || !close(shown.z, camera.z) || !close(shown.metresPerPixel, camera.metresPerPixel)) {
      cameraRef.current = camera;
      handle.setCamera(toAtlas(camera));
    }
  }, [camera.x, camera.z, camera.metresPerPixel]);

  // The rasters under the vectors: the continent's base and farmland, each walking-detail window's ground and farmland.
  useEffect(() => {
    const handle = atlas.current;
    if (!handle) return;
    const continent = { minX: -world.radius, maxX: world.radius, minY: -world.radius, maxY: world.radius };
    const layers: Array<{ id: string; source: HTMLCanvasElement | null | undefined; bounds: typeof continent; visible: boolean }> = [
      { id: 'base', source: base, bounds: continent, visible: true },
      { id: 'farmland', source: farmland.continent, bounds: continent, visible: Boolean(toggles.farmland) },
    ];
    for (const window of windows) {
      const half = window.half + window.step / 2;
      const square = { minX: window.x - half, maxX: window.x + half, minY: window.z - half, maxY: window.z + half };
      layers.push({ id: `detail:${window.id}`, source: detailImages[window.id], bounds: square, visible: Boolean(toggles.detail) });
      layers.push({ id: `detail-farmland:${window.id}`, source: farmland.windows[window.id], bounds: square, visible: Boolean(toggles.detail && toggles.farmland) });
    }
    layers.forEach((layer, zIndex) => {
      if (layer.source) handle.setRasterLayer({ id: layer.id, source: layer.source, bounds: layer.bounds, visible: layer.visible, smoothing: false, zIndex });
      else handle.removeRasterLayer(layer.id);
    });
    return () => layers.forEach(layer => handle.removeRasterLayer(layer.id));
  }, [world.radius, base, farmland, windows, detailImages, toggles.farmland, toggles.detail]);

  // Anything else the page changed (toggles, data, the selection) is drawn on the next frame.
  useEffect(() => atlas.current?.redraw());

  return <div class="atlas-canvas" ref={wrap} />;
}

const BACKGROUND = '#101412';
const toAtlas = (camera: Camera): AtlasCamera => ({ cx: camera.x, cy: camera.z, zoom: 1 / camera.metresPerPixel });
const fromAtlas = (camera: AtlasCamera): Camera => ({ x: camera.cx, z: camera.cy, metresPerPixel: 1 / camera.zoom });

function segmentDistance(px: number, pz: number, ax: number, az: number, bx: number, bz: number): number {
  const dx = bx - ax;
  const dz = bz - az;
  const length = dx * dx + dz * dz;
  const t = length > 0 ? Math.max(0, Math.min(1, ((px - ax) * dx + (pz - az) * dz) / length)) : 0;
  return Math.hypot(px - (ax + t * dx), pz - (az + t * dz));
}

/** A tile's place row as the inspector shows it, with its cave way when it has one. */
export function placeOf(row: number[], kind: string, cave?: GoldenTileCave): GoldenPlace & { seed?: string; setting?: number[] } {
  return {
    id: `poi:${row[0]}:${row[1]}`,
    kind,
    x: row[3],
    z: row[4],
    ground: row[5],
    height: row[6],
    variant: row[7],
    aspect: row[8],
    ...(cave ? { cave: { path: cave.path, box: cave.box }, seed: cave.seed, setting: cave.setting } : {}),
  };
}

export function crossingOf(row: number[]): GoldenCrossing {
  return { id: `crossing:${row[0]}:${row[1]}`, fromX: row[2], fromZ: row[3], toX: row[4], toZ: row[5], deck: row[6] };
}

/** The region tile owning a world position (MapRegions.TileAt). */
export function tileAt(x: number, z: number, spacing: number): [number, number] {
  return [Math.floor(x / spacing + 0.5), Math.floor(z / spacing + 0.5)];
}
