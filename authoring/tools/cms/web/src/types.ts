export type Rating = 'good' | 'maybe' | 'bad';

export interface ReviewRow {
  category: string;
  id: string;
  marked: boolean;
  rating: Rating | null;
  previousRating?: Rating | null;
  note: string;
  revision: string | null;
  updated: string | null;
}

export interface ReviewPatch {
  marked?: boolean;
  rating?: Rating | null;
  note?: string;
  expectedRevision?: string;
}

export interface Category {
  id: string;
  label: string;
  about: string;
  records?: number;
  files?: number;
  bytes?: number;
  unprovenanced?: number;
}

export interface ModelRef {
  type: 'glb' | 'prop-mesh';
  url: string;
  path?: string;
}

export interface RecordCard {
  id: string;
  category: string;
  kind: string;
  name: string;
  summary: string;
  tags: string[];
  preview: string | null;
  model: ModelRef | null;
  audio: string | null;
  revision: string;
  bytes: number;
  files: number;
  authoring: number;
  provenance: number;
  unprovenanced: number;
}

export interface FileRow {
  path: string;
  url: string | null;
  size: number;
  type: string;
}

export interface ProvenanceEntry {
  source: string;
  pointer: string;
  field: string;
  entry: Record<string, unknown>;
}

export interface RecordDetail extends Omit<RecordCard, 'files' | 'authoring' | 'provenance' | 'unprovenanced'> {
  files: FileRow[];
  authoring: FileRow[];
  provenance: ProvenanceEntry[];
  unprovenanced: string[];
  data: unknown;
  images: string[];
  models: ModelRef[];
}

export interface CatalogResponse {
  categories: Category[];
  records: RecordCard[];
  contentFiles: number;
  unclaimed: string[];
}

export interface ProvenanceResponse {
  sources: Array<{ path: string; purpose: string | null; generated?: string | null; paths: number; error?: string }>;
  missing: Record<string, Array<{ id: string; name: string; path: string }>>;
  dangling: string[];
}

// ---- golden seed

export interface GoldenWorld {
  seed: number;
  size: number;
  radius: number;
  generatorVersion: number;
  fingerprint: string;
  continental: boolean;
  design: string | null;
  waterLevel: number;
  mapSpacing: number;
  drainageSpacing: number;
  placeCell: number;
  mapRivers: number;
  drainageReaches: number;
  biomes: string[];
  placeKinds: string[];
  navigability: string[];
  channels: string[];
  water: string[];
  biomeColours?: string[];
  mapColours?: { stone: string; river: string; lake: string; saltLake: string; playa: string; town: string };
}

export interface GoldenWindowSummary {
  id: string;
  name: string;
  town: string | null;
  x: number;
  z: number;
  half: number;
  step: number;
  side: number;
  places: number;
  crossings: number;
  caves: number;
}

export interface GoldenManifest {
  format: number;
  identity?: { key: string; map: string; terrain: string; sources: string };
  tiles?: { spacing: number; land: number; sea: number; built: number; cached: number; failed?: number; caves: number; complete: boolean };
  world: GoldenWorld;
  config: Record<string, unknown>;
  exportedAt: string;
  source: { commit: string; dirty: boolean; enginePair: string | null };
  continent: { pixels: number; metresPerPixel: number; layers: Record<string, string> };
  windows: GoldenWindowSummary[];
  timings: Record<string, number>;
}

export interface GoldenOverview {
  available: boolean;
  command: string;
  config: Record<string, unknown> | null;
  manifest?: GoldenManifest;
  configChanged?: boolean;
  mediaBase?: string;
  exporterBuilt?: boolean;
  drift?: { head: string | null; commitsSince: number | null; generatorCommitsSince: number | null; dirtyNow: boolean; dirtyAtExport: boolean } | null;
}

export interface GoldenTown {
  key: string;
  name: string;
  kind: string;
  reason: string;
  x: number;
  z: number;
  ground: number;
  facingX: number;
  facingZ: number;
  arrivalX: number;
  arrivalZ: number;
  recipe: string;
  plan: string;
  /** The plan's blocks, rows across the town, each cell from land to water (#11403). */
  blocks: string;
  palette: string;
  reach: number;
  reachFlow: number;
  score: number;
  shelter: number;
  flat: number;
  services: Record<string, string>;
  keepers: Record<string, string>;
}

export interface GoldenLake {
  key: string;
  id: number;
  name: string;
  kind: string;
  level: number;
  areaKm2: number;
  depth: number;
  closed: boolean;
  inflow: number;
  x: number;
  z: number;
  bounds: number[];
}

export interface GoldenSite {
  name: string;
  x: number;
  z: number;
  elevation: number;
  biome: string;
}

/** A settlement of any kind (#11425): ports and towns as chosen, and the map-only villages, hamlets, farmsteads and trading posts. */
export interface GoldenSettlement {
  key: string;
  name: string;
  kind: string;
  reason: string;
  x: number;
  z: number;
  reach: number;
  /** The settlement field where it was chosen (0 to 1); 0 for a town seated before the field existed. */
  field: number;
  /** The bigger settlement a farmstead gathers about. */
  parent?: string;
  /** Whether it is farmed (#11482): farmsteads gather only about farmed places. */
  farmed?: boolean;
  /** The one capital, the start port (#11482). */
  capital?: boolean;
}

/** The trails (#11454): each path as the walked ground draws it, the routes laid and the crossroads. */
export interface GoldenTrails {
  /** Each path's points as x, z pairs (world metres), with the most routes that run along it. */
  paths: { uses: number; points: number[] }[];
  routes: { from: string; to: string; length: number; streams: number; fords: number; wades: number; bridges: number }[];
  crossroads: { x: number; z: number; arms: number }[];
}

export interface GoldenPlaces {
  towns: GoldenTown[];
  /** Every settlement of every kind (#11425); absent in an older export. */
  settlements?: GoldenSettlement[];
  /** The trails between the ports, towns and villages (#11454); absent in an older export. */
  trails?: GoldenTrails;
  lakes: GoldenLake[];
  sites: GoldenSite[];
}

export interface GoldenReach {
  key: string;
  id: number;
  downstream: number;
  mouth: boolean;
  flow: number;
  catchmentKm2: number;
  lengthM: number;
  width: number;
  depth: number;
  navigability: number;
  channel: number;
  points: number[];
  /** Stretches whose stream has sunk into limestone (#11330): pairs of point indices, from and up to but not including. */
  dry?: number[];
}

export interface GoldenPlace {
  id: string;
  kind: string;
  x: number;
  z: number;
  ground: number;
  height: number;
  variant: number;
  aspect: number;
  cave?: { path: number[]; box: number[] };
}

/** One crossing a canyon reaches (#11247), from golden-seed canyon-census. */
export interface CensusCrossing {
  id: string;
  x: number;
  z: number;
  from: [number, number];
  to: [number, number];
  style: string;
  span: number;
  deckY: number;
  /** Where its middle and its two abutments stand: None, Apron, Rim, Wall or Floor. */
  mid: string;
  near: string;
  far: string;
  canyonDepth: number | null;
  rimSpan: number | null;
  /** rim-bridge, floor-deep, floor-shallow, wall, rim or apron. */
  case: string;
}

/** One settlement's pad against the canyons (#11247). */
export interface CensusSettlement {
  name: string;
  kind: string;
  x: number;
  z: number;
  seat: string;
  worst: string;
  padFloorShare?: number;
  padWallShare?: number;
  canyonDepth?: number | null;
}

/** The canyon census (#11247): crossings and settlements read against the canyons they were taken with. */
export interface CanyonCensus {
  generatorVersion: number;
  canyons: number;
  settlements: CensusSettlement[];
  canyonLines: Array<{ source: string; points: number[] }>;
  crossingCounts: Record<string, number>;
  crossings: CensusCrossing[];
}

export interface GoldenCrossing {
  id: string;
  fromX: number;
  fromZ: number;
  toX: number;
  toZ: number;
  deck: number;
}

export interface GoldenWindow {
  id: string;
  name: string;
  town: string | null;
  x: number;
  z: number;
  half: number;
  step: number;
  side: number;
  places: GoldenPlace[];
  crossings: GoldenCrossing[];
  rivers: Array<{ id: number; points: number[]; dry?: number[] }>; // dry: stretches whose stream has sunk (#11330), pairs of point indices
  heightUrl: string;
  biomeUrl: string;
}

// ---- golden seed, whole continent (export format 2)

export interface GoldenTileCave {
  id: string;
  x: number;
  z: number;
  ground: number;
  seed: string;
  setting: number[];
  turns: number;
  path: number[];
  box: number[];
}

/** A region tile's page: places are [cellX, cellZ, kind, x, z, ground, height, variant, aspect]; crossings [cellX, cellZ, fromX, fromZ, toX, toZ, deck]. */
export interface GoldenTile {
  tile: [number, number];
  cells: number;
  places: number[][];
  caves: GoldenTileCave[];
  crossings: number[][];
}

export interface GoldenTileSummary {
  tile: [number, number];
  sea?: boolean;
  failed?: string;
  places?: Record<string, number>;
  caves?: number;
  crossings?: number;
}

export interface GoldenCaveRow {
  id: string;
  x: number;
  z: number;
  ground: number;
  seed: string;
  setting: number[];
  tile: [number, number];
}

export interface CaveViewStats {
  openCubicMetres: number;
  standCubicMetres: number;
  crawlCubicMetres: number;
  tightCubicMetres: number;
  narrowCubicMetres: number;
  resolutionMetres: number;
  cutOffSpaces: number;
  cutOffCubicMetres: number;
  unreachedShare: number;
  lowestOpen: number | null;
  lowestReached: number | null;
  standRadius: number;
  crawlRadius: number;
  climbReach: number;
  routeMetres: number;
  routeWalk: number;
  routeSteep: number;
  routeClimb: number;
  longestClimb: number;
  climbsOverReach: number;
  routeDescent: number;
  routeAscent: number;
  routeReachedShare: number;
  routeTightShare: number;
  routeStandShare: number;
  deadEnds: number;
}

export interface CaveView {
  id: string;
  seed: string;
  setting: number[];
  size: [number, number, number];
  grid: [number, number, number];
  step: number;
  generateMs: number;
  viewMs: number;
  verdict: string;
  arrival: number[];
  start: number[] | null;
  tendril: number[][];
  route: number[][];
  profile: number[][];
  features: {
    sinks?: number[][];
    spring?: number[];
    chambers?: number[][];
    rifts?: number[][];
    beddingRooms?: number[][];
    sponge?: number[];
    maze?: number[];
    tiankeng?: { floor: number[]; radius: number };
    chasm?: number[];
    hall?: number[];
    passages?: Array<{ name: string; metres: number; narrowest: number; widened: number }>;
    skyOpen?: boolean;
    water?: Array<{ kind: string; surface: number; cells: number; at: number[] | null }>;
    ruin?: number[];
    deadEnds?: number[][];
  };
  plan: { state: string; top: string };
  sideX: string;
  sideZ: string;
  cells: { size: [number, number, number]; metres: number; state: string };
  stats: CaveViewStats;
}

// ---- underground plan (#11209, CMS-only exploratory)


export interface UndergroundCensusBucket {
  systems: number;
  systemShare?: number;
  singleBox: number;
  multiBox: number;
  multiShare: number;
  stacked?: number;
  fromRegionalFloor?: number;
  boxes: number;
  mouths: number;
  avgDepth: number;
  avgSolubility: number;
  landKm2?: number;
  landShare?: number;
  karstShareOfBand?: number;
  systemsPer1000Km2?: number;
}

export interface UndergroundQuantiles {
  count: number;
  p10: number;
  p50: number;
  p90: number;
  max: number;
}

export interface UndergroundSampleSystem {
  id: string;
  why?: string;
  tile: [number, number];
  x: number;
  z: number;
  ground?: number;
  boxes: number;
  levels?: number;
  spanMetres?: number;
  floorBelowGround?: number;
  links: number;
  mouths: number;
  mouthKinds?: string[];
  style?: string;
  bigSpaces: string[];
  biome: string;
  maxDepth: number;
  solubility: number;
  nearestTown: string;
  nearestTownKm: number;
}

export interface UndergroundDepthCensus {
  boxTopBelowGround: UndergroundQuantiles;
  boxFloorBelowGround: UndergroundQuantiles;
  systemSpan: UndergroundQuantiles;
  relief: UndergroundQuantiles;
  boxFloorHistogram: Record<string, number>;
  systemSpanHistogram: Record<string, number>;
  byElevationBand: Record<
    string,
    {
      systems: number;
      floorBelowGroundP50: number;
      floorBelowGroundP90: number;
      floorBelowGroundMax: number;
      spanP50: number;
      spanP90: number;
      spanMax: number;
    }
  >;
}

export interface UndergroundLevelReport {
  name: string;
  description: string;
  settings: {
    siteSpacingMetres: number;
    boxSize: [number, number, number];
    boxChunks: [number, number, number];
    minSystemSeparationMetres: number;
    maxBoxesPerSystem: number;
    maxLevels?: number;
    targetMultiBoxShare: number;
    subChambersPerBox: number;
    includeFieldGrid: boolean;
  };
  metrics: {
    wallMs: number;
    exportMs?: number;
    generateMs?: number;
    serializeMs?: number;
    avgLandTileMs: number;
    maxTileMs: number;
    landTiles: number;
    totalTiles: number;
    allocatedMB: number;
    retainedInMemoryMB: number;
    retainedPerLandTileKB: number;
    retainedIncludesRegionTiles?: boolean;
    rawJsonMB: number;
    gzipTilesMB: number;
    rawGridMB: number;
    gzipGridMB: number;
    totalGzipMB: number;
    summaryGzipMB: number;
  };
  census: {
    systems: number;
    singleBoxSystems: number;
    multiBoxSystems: number;
    multiBoxShare: number;
    totalBoxes: number;
    avgBoxesPerSystem: number;
    avgBoxesPerMultiSystem: number;
    maxBoxesInSystem: number;
    links: number;
    shafts?: number;
    mouths: number;
    rooms: number;
    conduits: number;
    fromRegionalFloor?: number;
    reachesBaseLevel?: number;
    /** Systems whose base level is a canyon's floor (#11249). */
    canyonBase?: number;
    /** Systems whose base level is a walked river's surface, a lake's or the sea's, and those with a spring (#11330). */
    riverBase?: number;
    standingWaterBase?: number;
    springs?: number;
    /** Monumental canyon entrances (#11249). */
    monumentalEntrances?: number;
    /** Sinkholes a stream of the walked drainage runs into (#11330). */
    swallets?: number;
    floorClampedAtWorldFloor?: number;
    rejectedForOverlap?: number;
    overlapPairs?: number;
    boxesHistogram: Record<string, number>;
    levelsHistogram?: Record<string, number>;
    mouthLevelsHistogram?: Record<string, number>;
    mouthKinds?: Record<string, number>;
    linkKinds?: Record<string, number>;
    styles?: Record<string, number>;
    styleByBiome?: Record<string, Record<string, number>>;
    byDepthBand: Record<string, number>;
    byBigSpace: Record<string, number>;
    depth?: UndergroundDepthCensus;
    sideMouths?: { tendril: UndergroundQuantiles; slope: UndergroundQuantiles };
    land?: { landKm2: number; karstKm2: number; karstShare: number; systemsPer1000Km2: number; systemsPer1000KarstKm2: number };
    byBiome: Record<string, UndergroundCensusBucket>;
    byElevationBand?: Record<string, UndergroundCensusBucket>;
    byMoistureBand?: Record<string, UndergroundCensusBucket>;
    byHardness: Record<string, UndergroundCensusBucket>;
  };
  sampleMultiSystems: UndergroundSampleSystem[];
}

export interface UndergroundManifest {
  format: number;
  provisional: boolean;
  note: string;
  ground?: string;
  world: { seed: number; size: number; radius: number; fingerprint: string; tileSpacing: number; totalTiles: number };
  solubilityRaster: { file: string; pixels: number; metresPerPixel: number; karstThreshold?: number };
  levels: UndergroundLevelReport[];
}

export interface UndergroundOverview {
  available: boolean;
  command: string;
  manifest?: UndergroundManifest;
  solubilityUrl?: string | null;
  exporterBuilt?: boolean;
}

export interface UndergroundSystemSummary {
  id: string;
  tile: [number, number];
  x: number;
  z: number;
  d: number; // max depth
  s: number; // solubility
  h: number; // hardness
  b: string; // biome
  m: number; // 1 if multi-box
  st?: number; // style: 0 active river, 1 relict, 2 hypogene, 3 ice (round 3)
  lv?: number; // stacked levels (round 3)
  f?: number; // 1 if placed by its region's floor (round 3)
  boxes: Array<[number, number, number, number, number, number?]>; // originX, originZ, sizeX, sizeZ, depthBand, level
  links: Array<[number, number, number, number, number]>; // x0, z0, x1, z1, kind
  sp?: [number, number, number, number, number?] | null; // the spring (#11330): x, z, kind (0 river bank, 1 low ground, 2 canyon floor), 1 with a way in, 1 from a grotto (#11352)
  dl?: Array<[number, number, number]>; // the dolines round its sinkholes and swallets (#11331): x, z, radius
  op?: Array<[number, number, number, number]>; // the collapses that open its top boxes to the sky (#11331): x, z, radius, floor
  mouths: Array<[number, number, number, number?, number?]>; // x, z, kind, level, 1 for a monumental entrance (#11249)
  big: Array<[number, number, number]>; // x, z, kind
  net?: string | null; // the network it joined (#11260)
  tr?: Array<[number, number, number, number]>; // each trunk end: port x, z to the trunk's middle x, z (#11260)
  dr?: number | null; // the deep drain it joined (#11290)
}

/** The deep drains under the limestone (#11290), as the underground export's summary has them. */
export interface UndergroundDrains {
  stretches: Array<[number, number, number, number, number, number]>; // x0, z0, x1, z1, drain, 1 where a sump on the lattice
  drains: Array<{
    id: number;
    x: number;
    z: number;
    kind: string; // where it comes out: River, Lake, Sea or Contact
    flow: number; // cubic metres a second
    joins: number;
    km: number; // carved length
    cover: number; // the most rock over it, metres
    rs: [number, number, number, number] | null; // its resurgence: x, z, 1 from a grotto, size against a spring's; null where it rises unseen
  }>;
}

export interface UndergroundRoom {
  id: number;
  kind: string;
  at: [number, number, number];
  radii: [number, number, number];
  water: number;
}

export interface UndergroundConduit {
  from: number;
  to: number;
  radius: number;
  water: number;
  loop: boolean;
}

export interface UndergroundBox {
  index: number;
  grid: [number, number, number];
  origin: [number, number, number];
  chunks: [number, number, number];
  size: [number, number, number];
  ground: number;
  groundMin?: number;
  depth: number;
  topBelowGround?: number;
  waterLocalY: number;
  depthBand: string;
  seed: string;
  rooms: UndergroundRoom[];
  conduits: UndergroundConduit[];
}

export interface UndergroundLink {
  from: number;
  to: number;
  fromFace: string;
  toFace: string;
  faceU: number;
  faceV: number;
  at: [number, number, number];
  radius: number;
  waterY: number;
  kind: string;
  seamSeed: string;
}

export interface UndergroundMouth {
  box: number;
  face: string;
  portU: number;
  portV: number;
  portY: number;
  at: [number, number, number];
  tendril: number;
  slope: number;
  level: number;
  kind: string;
  /** The canyon whose wall a cliff mouth comes out on, or -1 (#11249). */
  canyon?: number;
  /** Whether the mouth is its canyon's monumental entrance (#11249). */
  monumental?: boolean;
  /** Whether the mouth is a swallet (#11330): a sinkhole a stream runs into. */
  swallet?: boolean;
}

export interface UndergroundBigSpace {
  box: number;
  kind: string;
  local: [number, number, number];
  radius: number;
}

export interface UndergroundSection {
  axis: string;
  start: number;
  step: number;
  ground: number[];
}

export interface UndergroundSystemDetail {
  id: string;
  tile: [number, number];
  seed: string;
  x: number;
  z: number;
  ground: number;
  biome: string;
  hardness: number;
  solubility: number;
  discharge: number;
  temperature: number;
  moisture: number;
  maxDepth: number;
  style?: string;
  baseLevelY?: number;
  relief?: number;
  levels?: number;
  reachesBaseLevel?: boolean;
  /** Whether the base level is a canyon's floor (#11249): the system drains to a canyon cutting its rock. */
  canyonBase?: boolean;
  /** Where the base level was read (#11330): the walked river's reach (-1 for none), the place, and whether it is standing water. */
  baseReach?: number;
  baseAt?: [number, number];
  baseStandingWater?: boolean;
  /** The spring (#11330): where the system's water comes out, the river it feeds, and the mouth that is its way in (-1 for none). */
  spring?: { at: [number, number, number]; kind: string; reach: number; mouth: number } | null;
  /** The network the system joined (#11260), and its trunks to the others. */
  networkId?: string | null;
  trunks?: Array<{ id: string; other: string; box: number; face: string; portU: number; portV: number; length: number; from: number[]; to: number[] }>;
  fromRegionalFloor?: boolean;
  floorY?: number;
  topY?: number;
  multi: boolean;
  boxes: UndergroundBox[];
  links: UndergroundLink[];
  mouths: UndergroundMouth[];
  bigSpaces: UndergroundBigSpace[];
  section?: UndergroundSection;
}

export interface SystemPortRoute {
  missing?: boolean;
  before?: number;
  after?: number;
  widened?: number;
  anchorTubeMetres?: number;
  pocketConnector?: boolean;
  standFallback?: boolean;
}

export interface SystemKarstSeam {
  index: number;
  from: number;
  to: number;
  kind: string;
  vertical?: boolean;
  radius: number;
  at: [number, number, number];
  openShareA: number;
  openShareB: number;
  overlapIoU: number;
  connectedBothSides: boolean;
  seamReachedStand?: boolean;
  seamReachedCrawl: boolean;
  seamReachedTight?: boolean;
  fallbackFired?: boolean;
  routeA?: SystemPortRoute;
  routeB?: SystemPortRoute;
  pitchMetres?: number;
}

export interface SystemKarstView {
  id: string;
  level: string;
  origin: [number, number, number];
  size: [number, number, number];
  step: number;
  start: [number, number, number];
  generateMs: number;
  totalMs: number;
  stats: {
    boxes: number;
    boxesReachedStand?: number;
    boxesReachedCrawl: number;
    boxesReachedTight?: number;
    links: number;
    shafts?: number;
    seamsMatched: number;
    seamsTraversedStand?: number;
    seamsTraversedCrawl?: number;
    seamsTraversedTight?: number;
    seamsWithFallback?: number;
    mouths?: number;
    mouthsReachedStand?: number;
    mouthsReachedCrawl?: number;
    mouthsWithFallback?: number;
    requiredRoutes?: number;
    standFallbacks?: number;
    pocketConnectors?: number;
    avgSeamOverlapIoU: number;
    openCubicMetres: number;
    standCubicMetres: number;
    crawlCubicMetres: number;
    tightCubicMetres: number;
    narrowCubicMetres: number;
    cutOffCubicMetres: number;
  };
  boxes: Array<{
    index: number;
    offset: [number, number, number];
    size: [number, number, number];
    depth: number;
    waterLocalY: number;
    generateMs: number;
    reachedStand?: boolean;
    reachedCrawl: boolean;
    reachedTight?: boolean;
    requiredRoutes?: number;
    standFallbacks?: number;
    pocketConnectors?: number;
    verdict: string;
  }>;
  seams: SystemKarstSeam[];
  routes: number[][][];
  mouths: Array<{
    box: number;
    kind: string;
    face?: string;
    entry?: boolean;
    tendril?: number;
    at: [number, number, number];
    reachedStand?: boolean;
    reachedCrawl?: boolean;
    fallbackFired?: boolean;
    route?: SystemPortRoute;
  }>;
  bigSpaces: Array<{ box: number; kind: string; radius: number; at: [number, number, number] }>;
  plan: { state: string; top: string };
  sideX: string;
  sideZ: string;
  cells: { metres: number; size: [number, number, number]; state: string };
}

/** A traversal spot's 3D dump (#11226, craft.cave.dump): world positions; cells x fastest, then y, then z, from origin. */
export interface TraversalSpot {
  kind: 'traversal-spot';
  feet: number[];
  heading: number;
  origin: number[];
  size: number;
  openAtLeast: number;
  /** The walker's measure per cell (metres clear of rock; -1 rock). */
  openness: number[];
  terrain: number[];
  engine: number[];
  materials: Record<string, string>;
  /** x, y, z, normal x, y, z, kind (1 voxel, 2 static mesh, 3 entity). */
  hits: number[][];
  meshes: Array<{ instance: number; asset: number; variant: number; variants: number; triangles: number[][][] }>;
  /** x, y, z (feet), move (0 walk, 1 drop, 2 climb), cell index along the walker's way. */
  walker: number[][];
  way: number[][];
  player: { feet: number[]; heading: number; radius: number; height: number };
  climb?: { foot: number[]; ledge: number[]; axis: number[]; pitch: number };
  report: string;
}

export interface TraversalSpotRow {
  name: string;
  modified: number;
  from?: number;
  to?: number;
  along?: number;
  wayLength?: number;
  verdict?: string | null;
}

export interface TraversalSpotRecord {
  name: string;
  stall: Record<string, unknown> | null;
  why: string;
  spot: TraversalSpot;
}
