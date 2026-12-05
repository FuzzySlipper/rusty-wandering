using System.Numerics;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// What the underground plan reads of the walked world's water (#11330), so a system's base level is the water its valley
/// really holds and not a guess from the ground's shape.
/// </summary>
/// <param name="SurfaceAt">The water standing over a world point (<see cref="WaterRules.Surface"/>): the sea's level at least, a river's surface in its channel, a lake's level over its basin.</param>
/// <param name="RiversWithin">The walked drainage's river nodes within a radius of a world point; null where the world has no drainage network.</param>
/// <param name="RunningWaterNear">Where a reach's water runs nearest a world point (<see cref="MapDrainage.RunningWaterNear"/>): the nearest point of its shaped channel, or its rising where its stream has sunk there; null with no network.</param>
/// <param name="Sinks">Every sink of the drainage's streams, in the drainage's order, each where its water gives out (<see cref="MapDrainage.SinkAt"/>); null with no network.</param>
/// <param name="Drainage">The walked drainage itself, which the limestone's deep drains are worked out over (#11290); null with no network.</param>
internal sealed record UndergroundWater(
    Func<double, double, double> SurfaceAt,
    Func<double, double, double, IEnumerable<RiverNode>>? RiversWithin,
    Func<int, double, double, RiverChannelPoint?>? RunningWaterNear,
    Func<IReadOnlyList<RiverChannelPoint>>? Sinks,
    Func<MapDrainage>? Drainage = null);

/// <summary>
/// A point on a walked river's shaped centreline (#11330): where, its surface and half width, the unit way downstream, its
/// reach, and for a sink its index among the drainage's sinks.
/// </summary>
internal readonly record struct RiverChannelPoint(double X, double Z, double Surface, double HalfWidth, double DownX, double DownZ, int Reach = -1, int Sink = -1);

/// <summary>Where a cave system's water comes out on the surface (#11330).</summary>
internal enum UndergroundSpringKind : byte
{
    /// <summary>On the bank of the walked river the system drains to.</summary>
    RiverBank = 0,
    /// <summary>On low ground no mapped river runs over: a hillside or dry-valley spring at the base level.</summary>
    Ground = 1,
    /// <summary>On a canyon's floor, at its wall's foot.</summary>
    CanyonFloor = 2,
}

/// <summary>
/// A cave system's spring (#11330; Patch, 2026-12-02, board den-01M8TNFRNB337DJH22NB7YZH3R: springs as surface features): where
/// the water of a system that reaches its base level and still runs comes out, at the base level, on the surface. The conduit
/// from the lowest level to it is not carved or walked, as most real resurgences are sumps, unless the lowest level comes out
/// there itself (<see cref="Mouth"/>).
/// </summary>
/// <param name="X">Where it rises, in world metres: on the river's bank on the system's side, or the low ground.</param>
/// <param name="Y">The water's height there: the river's surface, or the ground's.</param>
/// <param name="Reach">The walked river it feeds (its reach in the water network), or -1.</param>
/// <param name="Mouth">The system's resurgence mouth where the lowest level itself comes out here, or -1 for a spring with no way in.</param>
internal sealed record UndergroundSpring(double X, double Y, double Z, UndergroundSpringKind Kind, int Reach, int Mouth)
{
    /// <summary>
    /// The short grotto the water comes out of (#11352), or null where the ground behind the spring is too low and flat to open
    /// one, or where the lowest level comes out here itself (its own passage is the way).
    /// </summary>
    internal UndergroundGrotto? Grotto { get; init; }

    /// <summary>
    /// Where the spring's water runs on the ground (#11352), world metres: from the grotto's mouth (or the spring) down to its
    /// river, or downhill from a spring on low ground. A look, drawn over the ground; empty where it runs nowhere.
    /// </summary>
    internal IReadOnlyList<(double X, double Z)> Runnel { get; init; } = [];

    /// <summary>
    /// How many times an ordinary spring's size it is (#11290): its grotto's section and the slope it needs, its rise pool and
    /// its bed. A deep drain's resurgence is larger by its flow; a system's own spring is 1.
    /// </summary>
    internal float Scale { get; init; } = 1f;
}

/// <summary>
/// A spring's grotto (#11352): a short passage carved into the slope behind the spring, its floor at the water's height, ending
/// blind (the sump the water rises from is implied). It runs from <see cref="FaceX"/>, <see cref="FaceZ"/>, where it opens on the
/// slope, along <see cref="DirX"/>, <see cref="DirZ"/> into the hill for <see cref="Length"/> metres.
/// </summary>
internal sealed record UndergroundGrotto(double FaceX, double FaceZ, double DirX, double DirZ, float Length, float FloorY);

/// <summary>
/// Configurable coarseness preset for the continent-scale underground cave-system plan (#11209).
/// The lattice is the site scan's spacing; box size, separation, system size and level count are set apart from it (round 2),
/// so a level changes the plan's detail rather than how many caves there are.
/// </summary>
internal sealed record UndergroundCoarseness(
    string Name,
    string Description,
    double SiteSpacingMetres,
    int BoxChunksX,
    int BoxChunksY,
    int BoxChunksZ,
    int MinSystemSeparationMetres,
    int MaxBoxesPerSystem,
    int MaxLevels,
    double TargetMultiBoxShare,
    int SubChambersPerBox,
    bool IncludeFieldGrid)
{
    /// <summary>Horizontal X extent of one box in metres (16 m per chunk).</summary>
    internal int BoxMetresX => BoxChunksX * 16;

    /// <summary>Vertical Y extent of one box in metres (16 m per chunk).</summary>
    internal int BoxMetresY => BoxChunksY * 16;

    /// <summary>Horizontal Z extent of one box in metres (16 m per chunk).</summary>
    internal int BoxMetresZ => BoxChunksZ * 16;
}

/// <summary>Depth band of a planned cave box, aligned with <c>CaveCommunities</c> depth tiers (15 / 45 / 75 m).</summary>
internal enum UndergroundDepthBand : byte
{
    Shallow = 0,
    Mid = 1,
    Deep = 2,
}

/// <summary>Face of a box where an inter-box passage, shaft or mouth crosses.</summary>
internal enum UndergroundFace : byte
{
    NegX = 0,
    PosX = 1,
    NegZ = 2,
    PosZ = 3,
    /// <summary>The box's floor (round 3): a shaft or pitch down to the level below.</summary>
    NegY = 4,
    /// <summary>The box's roof (round 3): a shaft up to the level above, or a sinkhole to the surface.</summary>
    PosY = 5,
}

/// <summary>Character of a link between two neighbouring boxes.</summary>
internal enum UndergroundLinkKind : byte
{
    DryPassage = 0,
    StreamTube = 1,
    WetSump = 2,
    TallRift = 3,
    /// <summary>A vertical shaft between stacked levels (round 3): a pitch to climb or descend.</summary>
    Shaft = 4,
}

/// <summary>How a cave system breaks to the surface.</summary>
internal enum UndergroundMouthKind : byte
{
    /// <summary>A level meets a slope: a tendril runs from the box's face to the hillside.</summary>
    Hillside = 0,
    /// <summary>A shaft from the top box's roof up to the ground.</summary>
    Sinkhole = 1,
    /// <summary>The lowest level meets the valley: where the system's water comes out.</summary>
    Resurgence = 2,
    /// <summary>A box face meets a steep cliff and opens directly, with no tendril (round 3).</summary>
    Cliff = 3,
}

/// <summary>
/// What the climate made of a system's caves (round 3): the rock decides whether caves exist, the climate only their style.
/// </summary>
internal enum UndergroundStyle : byte
{
    /// <summary>Wet ground: streams still run through the caves.</summary>
    ActiveRiver = 0,
    /// <summary>Dry ground: old caves a wetter past left, drained and decorated.</summary>
    Relict = 1,
    /// <summary>Dry ground far above its base level: dissolved by water rising from below rather than rain falling.</summary>
    Hypogene = 2,
    /// <summary>Cold ground: ice fills the caves.</summary>
    Ice = 3,
}

/// <summary>Major planned underground landmarks hosted inside a natural karst cave system.</summary>
internal enum UndergroundBigSpaceKind : byte
{
    UndergroundLake = 0,
    FogSpace = 1,
    CaveRuin = 2,
    GreatHall = 3,
}

/// <summary>Coarse room / node role inside a box when the coarseness level pre-plans interior topology.</summary>
internal enum UndergroundRoomKind : byte
{
    Chamber = 0,
    Junction = 1,
    Shaft = 2,
    Pool = 3,
    Pocket = 4,
    Hall = 5,
}

/// <summary>One pre-planned room or junction inside a box (local box coordinates in metres).</summary>
internal sealed record UndergroundRoom(
    int Id,
    UndergroundRoomKind Kind,
    float X,
    float Y,
    float Z,
    float RadiusX,
    float RadiusY,
    float RadiusZ,
    float WaterLevel);

/// <summary>One pre-planned conduit segment joining two rooms inside a box.</summary>
internal sealed record UndergroundConduit(
    int FromRoom,
    int ToRoom,
    float Radius,
    float WaterLevel,
    bool IsLoop);

/// <summary>
/// One contiguous chunk-aligned box belonging to a planned cave system. Boxes sit on the system's own lattice
/// (<see cref="GridX"/>, <see cref="GridY"/>, <see cref="GridZ"/>), so neighbours on any axis share a whole face with no gap.
/// </summary>
internal sealed record UndergroundBox(
    int Index,
    int GridX,
    int GridY,
    int GridZ,
    double OriginX,
    double OriginY,
    double OriginZ,
    int ChunksX,
    int ChunksY,
    int ChunksZ,
    float GroundElevation,
    float GroundMinimum,
    float DepthBelowSurface,
    float WaterTableLocalY,
    UndergroundDepthBand DepthBand,
    ulong BoxSeed,
    IReadOnlyList<UndergroundRoom> Rooms,
    IReadOnlyList<UndergroundConduit> Conduits)
{
    /// <summary>The box's top in world metres.</summary>
    internal double TopY => OriginY + (ChunksY * 16.0);

    /// <summary>
    /// Where the box's thin roof has fallen in and opens it to the sky (#11331), or null: a top box only, decided by the plan, so
    /// the ground over it is opened before the cave is ever generated.
    /// </summary>
    internal UndergroundOpening? Opening { get; init; }
}

/// <summary>
/// A collapse that opens a top box to the sky (#11331): a tiankeng, a near-round shaft whose wall wanders a little, from the
/// ground down to its floor inside the box. The walked ground stands at the floor within it (the overworld's own pit, seen from
/// afar before the cave is ever generated); the cave's passages open from its walls, and the box is generated with its shaft.
/// </summary>
/// <param name="X">Its middle, world metres.</param>
/// <param name="Radius">Its mean radius, metres.</param>
/// <param name="FloorY">Its floor, world metres.</param>
/// <param name="PhaseA">The wall's wander, two phases (radians).</param>
internal sealed record UndergroundOpening(double X, double Z, float Radius, float FloorY, float PhaseA, float PhaseB)
{
    /// <summary>How far the wall wanders in and out of the mean radius, as a share of it.</summary>
    internal const float Wander = 0.12f;

    /// <summary>
    /// The wall's radius in a direction (radians from +x toward +z), metres: the cave's shaft is the same wall (KarstCave.SkyOpening,
    /// which the golden-seed check holds equal to this).
    /// </summary>
    internal static float RadiusAt(float radius, float phaseA, float phaseB, float angle) =>
        radius * (1f + (Wander * ((0.6f * MathF.Sin((3f * angle) + phaseA)) + (0.4f * MathF.Sin((5f * angle) + phaseB)))));

    /// <summary>Whether a world point lies within the shaft.</summary>
    internal bool Inside(double x, double z)
    {
        double dx = x - X, dz = z - Z, d2 = (dx * dx) + (dz * dz), most = Radius * (1 + Wander);
        if (d2 >= most * most) return false;
        float r = RadiusAt(Radius, PhaseA, PhaseB, MathF.Atan2((float)dz, (float)dx));
        return d2 < (double)r * r;
    }
}

/// <summary>
/// An explicit passage port joining two neighbouring boxes in a system across their shared face.
/// Both boxes agree on exact world coordinates, face offset, radius, water level, and deterministic seam seed.
/// On a side face <see cref="FaceU"/> runs along the face and <see cref="FaceV"/> is the height above the first box's floor;
/// on a floor or roof (a shaft) they are the box-local x and z.
/// </summary>
internal sealed record UndergroundLink(
    int FromBox,
    int ToBox,
    UndergroundFace FromFace,
    UndergroundFace ToFace,
    float FaceU,
    float FaceV,
    float WorldX,
    float WorldY,
    float WorldZ,
    float RadiusMetres,
    float WaterLevelWorldY,
    UndergroundLinkKind Kind,
    ulong SeamSeed)
{
    /// <summary>
    /// The port in each box's own frame: on a side face, the offset along the face and the height above that box's floor (the
    /// boxes of one level share the lattice); on a shaft, each box's local x and z. A level moved up to a canyon's wall (#11249)
    /// stands off the one above it by whole metres, so the upper box's x and z are the shaft's offset by that difference.
    /// </summary>
    internal (float UFrom, float VFrom, float UTo, float VTo) Local(UndergroundBox from, UndergroundBox to) => Kind == UndergroundLinkKind.Shaft
        ? (FaceU, FaceV, FaceU + (float)(from.OriginX - to.OriginX), FaceV + (float)(from.OriginZ - to.OriginZ))
        : (FaceU, WorldY - (float)from.OriginY, FaceU, WorldY - (float)to.OriginY);
}

/// <summary>
/// A surface opening belonging to a planned cave system (round 3: where a level meets the ground). The port is on
/// <see cref="Face"/> of box <see cref="BoxIndex"/> at (<see cref="PortU"/>, <see cref="PortV"/>) as a link's is; the
/// surface point (<see cref="WorldX"/>, <see cref="WorldY"/>, <see cref="WorldZ"/>) is where its tendril comes out, which for a
/// cliff mouth is the face itself.
/// </summary>
internal sealed record UndergroundMouth(
    int BoxIndex,
    UndergroundFace Face,
    float PortU,
    float PortV,
    float PortWorldY,
    double WorldX,
    double WorldY,
    double WorldZ,
    float TendrilMetres,
    float SlopeAtMouth,
    int Level,
    UndergroundMouthKind Kind)
{
    /// <summary>The canyon whose wall a cliff mouth comes out on (its index in the continent's MapCanyons, #11249), or -1.</summary>
    internal int Canyon { get; init; } = -1;

    /// <summary>
    /// Whether the mouth is its canyon's monumental entrance (#11249): a large Ancient opening built into the wall, with a hall
    /// of the ruin behind it before the natural cave begins (<see cref="CanyonGates"/>).
    /// </summary>
    internal bool Monumental { get; init; }

    /// <summary>
    /// The sink of the walked drainage this mouth takes (#11330), its index among the drainage's sinks, or -1: the stream runs
    /// into the mouth where its water gives out. A system seated at a sink takes it by its sinkhole; a sink that seats none
    /// reaches the nearest box by a passage from the sink down to a port on the box's face (R11330-1).
    /// </summary>
    internal int Sink { get; init; } = -1;

    /// <summary>Whether the mouth is a swallet (#11330): a way in a stream of the walked drainage runs into.</summary>
    internal bool Swallet => Sink >= 0;

    /// <summary>
    /// The closed depression round a mouth that opens from above (#11331): a sinkhole's or a swallet's, its shaft or passage
    /// starting at the bottom (<see cref="WorldY"/>); null for a side mouth, or where the doline would reach water or a canyon.
    /// </summary>
    internal UndergroundDoline? Doline { get; init; }
}

/// <summary>
/// A doline (#11331): a closed bowl stamped into the walked ground round a sinkhole or swallet, so a way into the karst reads as
/// a landform from a distance. It is a pure function of the plan: the ground's tilt over it (a plane through its rim, read from
/// the plan's walked ground) and a bowl under it whose rim stands above the plane everywhere, so the bowl is closed on a slope as
/// on the flat. The ground keeps its own small relief over the bowl: what a doline lowers is the plane's height less the bowl's.
/// </summary>
/// <param name="X">Its centre, world metres: the mouth's place.</param>
/// <param name="Radius">How far from the centre it lowers the ground, metres.</param>
/// <param name="PlaneY">The rim's plane at the centre, world metres.</param>
/// <param name="SlopeX">The plane's rise a metre along x and z.</param>
/// <param name="Bottom">The bowl's bottom, world metres, below the lowest of its rim.</param>
/// <param name="Rise">How far the bowl rises from its bottom to its rim, metres.</param>
internal sealed record UndergroundDoline(double X, double Z, float Radius, float PlaneY, float SlopeX, float SlopeZ, float Bottom, float Rise)
{
    /// <summary>How far the doline lowers the ground at a point, metres (0 outside it).</summary>
    internal double Drop(double x, double z)
    {
        double dx = x - X, dz = z - Z, d2 = (dx * dx) + (dz * dz), r2 = (double)Radius * Radius;
        if (d2 >= r2) return 0;
        // The bowl rises from its bottom and flattens into its rim, so it meets the ground without a lip.
        double t = d2 / r2, rim = 1 - ((1 - t) * (1 - t));
        double bowl = Bottom + (Rise * rim), plane = PlaneY + (SlopeX * dx) + (SlopeZ * dz);
        return Math.Max(0, plane - bowl);
    }
}

/// <summary>A major underground landmark (lake, fog space, cave-hosted ruin, or great hall) placed inside a box.</summary>
internal sealed record UndergroundBigSpace(
    int BoxIndex,
    UndergroundBigSpaceKind Kind,
    float LocalX,
    float LocalY,
    float LocalZ,
    float RadiusMetres);

/// <summary>
/// The ground along a system's main axis (round 3), for its side-on section: sampled every <see cref="StepMetres"/> from
/// <see cref="StartMetres"/> (measured along the axis from the anchor box's centre).
/// </summary>
internal sealed record UndergroundSection(
    UndergroundFace Axis,
    float StartMetres,
    float StepMetres,
    IReadOnlyList<float> Ground);

/// <summary>One bounded natural karst cave system (either a single box or a cluster of 2..N linked boxes).</summary>
internal sealed record UndergroundSystem(
    string Id,
    int TileX,
    int TileZ,
    ulong Seed,
    double AnchorX,
    double AnchorZ,
    float GroundElevation,
    MapBiome Biome,
    float Hardness,
    float Solubility,
    float Discharge,
    float Temperature,
    float Moisture,
    float MaxDepthMetres,
    IReadOnlyList<UndergroundBox> Boxes,
    IReadOnlyList<UndergroundLink> Links,
    IReadOnlyList<UndergroundMouth> Mouths,
    IReadOnlyList<UndergroundBigSpace> BigSpaces)
{
    internal bool IsMultiBox => Boxes.Count > 1;

    /// <summary>What the climate made of the caves (round 3).</summary>
    internal UndergroundStyle Style { get; init; }

    /// <summary>The local base level (world Y): the lowest ground the system's water can reach nearby, its valley floor or spring.</summary>
    internal float BaseLevelY { get; init; }

    /// <summary>Whether the base level is a canyon's floor (#11249): the system drains to a canyon that cuts its rock.</summary>
    internal bool CanyonBase { get; init; }

    /// <summary>
    /// The walked river the base level was read from (#11330): its reach in the drainage's water network (for a canyon's floor,
    /// the river that runs on it), or -1 where the base level is ground, a lake or the sea. The system's water drains to it.
    /// </summary>
    internal int BaseReach { get; init; } = -1;

    /// <summary>Where the base level was found (#11330), in world metres: the river's node, the low ground, or the canyon's centreline.</summary>
    internal double BaseX { get; init; }

    /// <inheritdoc cref="BaseX"/>
    internal double BaseZ { get; init; }

    /// <summary>Whether the base level is water standing over lower ground (#11330): a lake's level or the sea's, not the bed under it.</summary>
    internal bool BaseStandingWater { get; init; }

    /// <summary>Where the system's water comes out on the surface (#11330), or null for a system that is drained, frozen or stops above its base level.</summary>
    internal UndergroundSpring? Spring { get; init; }

    /// <summary>The network the system joined (#11260), or null for a system on its own.</summary>
    internal string? NetworkId { get; init; }

    /// <summary>The deep drain the system joined (#11290), or -1: its water goes down to it, by its feeder where it has one.</summary>
    internal int Drain { get; init; } = -1;

    /// <summary>The trunks joining the system to others in its network (#11260): one end each.</summary>
    internal IReadOnlyList<UndergroundTrunkEnd> Trunks { get; init; } = [];

    /// <summary>How far the anchor's ground stands above the base level.</summary>
    internal float ReliefMetres { get; init; }

    /// <summary>How many stacked levels the system has.</summary>
    internal int Levels { get; init; } = 1;

    /// <summary>Whether the lowest level reaches down to the base level (false where the level count, not the relief, stopped it).</summary>
    internal bool ReachesBaseLevel { get; init; }

    /// <summary>Whether the system was placed by its region's floor (best remaining site by rank) rather than by its roll.</summary>
    internal bool FromRegionalFloor { get; init; }

    /// <summary>The ground along the system's main axis, for its side-on section.</summary>
    internal UndergroundSection? Section { get; init; }

    /// <summary>Whether boxes were cut because they came too near a higher-ranked neighbour's (#11219).</summary>
    internal bool CutForOverlap { get; init; }

    /// <summary>Lowest box floor (world Y).</summary>
    internal double FloorY => Boxes.Min(b => b.OriginY);

    /// <summary>Highest box top (world Y).</summary>
    internal double TopY => Boxes.Max(b => b.TopY);
}

/// <summary>Optional upfront 2D underground layer grid stored per 16 km tile at fine/detailed coarseness.</summary>
internal sealed record UndergroundTileGrid(
    int Side,
    double SpacingMetres,
    byte[] Solubility,
    short[] WaterTableMetres,
    byte[] DepthBand);

/// <summary>Deterministic underground plan for one 16 km region tile (<see cref="MapRegions.TileSpacing"/>).</summary>
internal sealed record UndergroundTilePlan(
    int TileX,
    int TileZ,
    string CoarsenessName,
    IReadOnlyList<UndergroundSystem> Systems,
    UndergroundTileGrid? FieldGrid)
{
    /// <summary>Sites whose system went entirely, its head box overlapping a higher-ranked neighbour's (#11219).</summary>
    internal int RejectedForOverlap { get; init; }

    /// <summary>Systems that lost boxes to a higher-ranked neighbour's (#11219).</summary>
    internal int CutForOverlap { get; init; }
}

/// <summary>
/// Pure, Engine-free, deterministic underground cave-system planner (#11209).
/// Reads only the continent map's fields plus the rock model's limestone field (<see cref="Lithology.Solubility"/>); the ground the boxes are buried under comes from a caller's ground function (the continent's smooth ground
/// when none is given, the walked ground in the golden-seed exporter). Computed per 16 km region tile.
/// <para>Round 3 rules: the rock decides where caves are (the limestone belts, independent of climate); the climate decides
/// their style; the relief to the local base level decides their depth, with stacked levels joined by shafts and a mouth
/// where each level meets the slope; and each region gets a floor of systems, filled from its best-scoring sites.</para>
/// </summary>
internal static class UndergroundPlan
{
    // Plan-only salts (independent of every runtime terrain/POI/dungeon salt).
    private const ulong SiteSalt = 0x5B28F019D6A4E7C5UL;
    private const ulong GrowthSalt = 0x9C4E12B837F6A051UL;
    private const ulong LinkSalt = 0x6F10A8E4B92C53D7UL;
    private const ulong DetailSalt = 0x2D73E914C8A5B06FUL;

    // The limestone field is the rock model's (Lithology, #11227): the rock alone decides whether caves exist (round 3).
    /// <summary>Limestone at or above this is karst country: caves may form.</summary>
    internal const double KarstThreshold = Lithology.KarstThreshold;
    private const double HighKarstThreshold = Lithology.StrongKarstThreshold;

    // Climate decides the style (round 3).
    private const double IceTemperature = MapBiomes.TundraTemperature;
    private const double WetMoisture = 0.4;

    // Site scan and density.
    private const double MinimumLandAboveSeaMetres = 5.0;
    private const double ReferenceSpacingMetres = 256.0;
    private const double BaseSiteProbabilityAt256m = 0.0115;
    private const double KarstDensityFloor = 0.35;
    private const double KarstDensityBoost = 2.4;
    private const double ReliefDensityBoost = 1.4;
    private const double ReliefForFullBoost = 500.0;
    /// <summary>What a sink adds to its site's rank (#11330): more than any rank without one, so sinks keep their systems where sites crowd.</summary>
    private const double SinkPriority = 10.0;

    /// <summary>A sink's rank as a site (#11330): the sinks' priority, then its limestone and relief as any site's.</summary>
    internal static double SinkRank(double solubility, double relief) =>
        SinkPriority + Math.Max(0.0, (solubility - KarstThreshold) / (1.0 - KarstThreshold)) + (0.6 * Math.Clamp(relief / ReliefForFullBoost, 0.0, 1.0));

    /// <summary>
    /// Whether a cave system can be seated at a place (R11330-1): on the map, inside the frontier, on land clear of the sea's
    /// level, on limestone, and not under a lake. The drainage asks before it sinks a stream there, so no stream disappears
    /// where the plan holds no cave to take it.
    /// </summary>
    internal static bool SinkSeatable(WorldMap continent, FrontierBound? bound, double x, double z)
    {
        if (!continent.Contains(x, z) || (bound is not null && !bound.Open(x, z))) return false;
        MapSample broad = continent.Broad(x, z);
        if (broad.Elevation < GenerationConstants.WaterLevel + MinimumLandAboveSeaMetres) return false;
        double lake = continent.LakeLevelAt(x, z);
        if (double.IsFinite(lake) && broad.Elevation <= lake + 1.5) return false;
        return SolubilityAt(continent, x, z) >= KarstThreshold;
    }

    /// <summary>
    /// Which sinks seat a system (R11330-1), for the whole world at once so every region tile agrees: taken by rank, a sink
    /// seats one unless a sink already seated stands within the systems' separation. Every sink left unseated therefore has a
    /// seated one within that distance, whose system (or the one that displaced it) it reaches by a passage.
    /// </summary>
    /// <param name="rank">Each sink's rank as a site, higher first; ties go to the lower index.</param>
    internal static bool[] SeatSinks(IReadOnlyList<RiverChannelPoint> sinks, IReadOnlyList<double> rank, double separation)
    {
        bool[] seated = new bool[sinks.Count];
        double separationSquared = separation * separation;
        Dictionary<(long, long), List<int>> byCell = [];
        (long, long) Cell(RiverChannelPoint p) => ((long)Math.Floor(p.X / separation), (long)Math.Floor(p.Z / separation));
        foreach (int i in Enumerable.Range(0, sinks.Count).OrderByDescending(i => rank[i]).ThenBy(i => i))
        {
            (long cx, long cz) = Cell(sinks[i]);
            bool crowded = false;
            for (long dz = -1; dz <= 1 && !crowded; dz++)
            for (long dx = -1; dx <= 1 && !crowded; dx++)
            {
                if (!byCell.TryGetValue((cx + dx, cz + dz), out List<int>? near)) continue;
                foreach (int j in near)
                {
                    double ax = sinks[j].X - sinks[i].X, az = sinks[j].Z - sinks[i].Z;
                    if ((ax * ax) + (az * az) < separationSquared)
                    {
                        crowded = true;
                        break;
                    }
                }
            }

            if (crowded) continue;
            seated[i] = true;
            if (!byCell.TryGetValue((cx, cz), out List<int>? list)) byCell[(cx, cz)] = list = [];
            list.Add(i);
        }

        return seated;
    }

    // Dolines (#11331): a radius that grows with the system's levels and more for a swallet, which a stream has worn, varied a
    // little by the system's seed; the bowl's depth a share of its radius; the rim read in so many directions; and a margin of
    // bowl over the rim's highest point, so it closes.
    private const float DolineLeastMetres = 9f, DolinePerLevelMetres = 3f, DolineSwalletMetres = 5f, DolineMostMetres = 28f, DolineVary = 0.15f;
    private const float DolineDepthShare = 0.28f, DolineRimMarginMetres = 0.3f, DolineAboveSeaMetres = 3f, DolineSteepestRim = 0.8f;
    private const int DolineRimDirections = 8;

    /// <summary>The widest a doline is, metres: what reads the ground looks this far round a mouth.</summary>
    internal const float DolineReachMetres = DolineMostMetres * (1f + DolineVary);

    /// <summary>
    /// A system with a doline round each mouth that opens from above (#11331): its sinkholes and swallets. The mouth's height
    /// becomes the doline's bottom, so its shaft or passage starts there. None is made by the sea or where a canyon cuts it; a
    /// river's own water is lowered with its ground (TerrainRecipe.Geography).
    /// </summary>
    internal static UndergroundSystem WithDolines(UndergroundSystem system, Func<double, double, double> ground, MapCanyons? canyons)
    {
        UndergroundMouth[] mouths = [.. system.Mouths];
        bool changed = false;
        for (int i = 0; i < mouths.Length; i++)
        {
            UndergroundMouth m = mouths[i];
            if (m.Face != UndergroundFace.PosY && !m.Swallet) continue;
            if (DolineAt(system, m, i, ground, canyons) is not UndergroundDoline doline) continue;
            double bottom = ground(m.WorldX, m.WorldZ) - doline.Drop(m.WorldX, m.WorldZ);
            float run = m.TendrilMetres - (float)(m.WorldY - bottom);
            mouths[i] = m with { Doline = doline, WorldY = Math.Round(bottom, 1), TendrilMetres = MathF.Round(Math.Max(0f, run), 1) };
            changed = true;
        }

        return changed ? system with { Mouths = mouths } : system;
    }

    private static UndergroundDoline? DolineAt(UndergroundSystem system, UndergroundMouth mouth, int index, Func<double, double, double> ground,
        MapCanyons? canyons)
    {
        float vary = 1f + (DolineVary * (float)((Unit(system.Seed, 0xD011_0000UL + (ulong)index) * 2) - 1));
        float radius = MathF.Min(DolineMostMetres, DolineLeastMetres + (DolinePerLevelMetres * system.Levels) + (mouth.Swallet ? DolineSwalletMetres : 0f)) * vary;
        double cx = mouth.WorldX, cz = mouth.WorldZ;
        double centre = ground(cx, cz), sum = 0, sumX = 0, sumZ = 0, low = double.MaxValue, high = double.MinValue;
        for (int k = 0; k < DolineRimDirections; k++)
        {
            double angle = k * Math.Tau / DolineRimDirections, ux = Math.Cos(angle), uz = Math.Sin(angle);
            double x = cx + (ux * radius), z = cz + (uz * radius), g = ground(x, z);
            // Not by the sea, and not where a canyon cuts it (a river's water is lowered with its ground).
            if (g < GenerationConstants.WaterLevel + DolineAboveSeaMetres || canyons?.At(x, z) is not null) return null;
            sum += g;
            sumX += g * ux;
            sumZ += g * uz;
            low = Math.Min(low, g);
            high = Math.Max(high, g);
        }

        if (canyons?.At(cx, cz) is not null) return null;
        double plane = sum / DolineRimDirections;
        // A least-squares plane through the ring: its tilt along x and z.
        double slopeX = sumX * 2 / (DolineRimDirections * radius), slopeZ = sumZ * 2 / (DolineRimDirections * radius);
        double bottom = Math.Min(low, centre) - (radius * DolineDepthShare);
        // On a slope too steep to hold a closed bowl (its rim more than this share of its radius higher on one side), none.
        if (high - low > radius * DolineSteepestRim || bottom < GenerationConstants.WaterLevel + DolineAboveSeaMetres) return null;
        double rimTop = plane + (Math.Sqrt((slopeX * slopeX) + (slopeZ * slopeZ)) * radius);
        return new UndergroundDoline(Math.Round(cx, 1), Math.Round(cz, 1), MathF.Round(radius, 1), (float)plane, (float)slopeX, (float)slopeZ, (float)bottom,
            (float)(Math.Max(rimTop, high) - bottom + DolineRimMarginMetres));
    }

    // Collapses (#11331): a top box whose roof somewhere is thinner than this may fall in, at a chance by style (none for a
    // hypogene system, dissolved from below, or an ice one); one a system at most. The shaft's radius, how far its floor lies under
    // the box's top, and how far it keeps from the box's sides, its water table and its floor; the roof read on a lattice.
    internal const float CollapseRoofMetres = 12f;
    private static readonly float[] CollapseChance = [0.20f, 0.13f, 0f, 0f];
    private const float OpeningLeastMetres = 9f, OpeningMostMetres = 14f, OpeningFloorLeast = 10f, OpeningFloorMost = 24f;
    private const float OpeningFromSideMetres = 10f, OpeningAboveTableMetres = 3f, OpeningAboveBottomMetres = 10f;
    private const int CollapseProbeMetres = 8;

    /// <summary>The widest a collapse's shaft is, metres: what reads the ground looks this far round its middle.</summary>
    internal const float OpeningReachMetres = OpeningMostMetres * (1f + UndergroundOpening.Wander);

    /// <summary>
    /// A system with a top box opened to the sky where its roof has fallen in (#11331): of its top boxes whose roof is somewhere
    /// thinner than <see cref="CollapseRoofMetres"/> on the walked ground (read every 8 m), the thinnest, at its style's chance.
    /// The shaft stands over the thinnest point, kept clear of the box's sides; none is opened by the sea, a canyon, standing water
    /// or a monumental entrance.
    /// </summary>
    internal static UndergroundSystem WithOpening(UndergroundSystem system, Func<double, double, double> ground, MapCanyons? canyons, UndergroundWater? water)
    {
        float chance = CollapseChance[(int)system.Style];
        if (chance <= 0f || Unit(system.Seed, 0xC011_A95EUL) >= chance) return system;
        int top = system.Boxes.Max(b => b.GridY);
        (UndergroundBox Box, double Roof, double X, double Z)? thinnest = null;
        foreach (UndergroundBox box in system.Boxes.Where(b => b.GridY == top))
        {
            if (system.Mouths.Any(m => m.Monumental && m.BoxIndex == box.Index)) continue;
            int sx = box.ChunksX * 16, sz = box.ChunksZ * 16;
            for (int z = CollapseProbeMetres; z < sz; z += CollapseProbeMetres)
                for (int x = CollapseProbeMetres; x < sx; x += CollapseProbeMetres)
                {
                    double roof = ground(box.OriginX + x, box.OriginZ + z) - box.TopY;
                    if (roof < CollapseRoofMetres && (thinnest is null || roof < thinnest.Value.Roof)) thinnest = (box, roof, x, z);
                }
        }

        if (thinnest is not (UndergroundBox chosen, _, double tx, double tz)) return system;
        float radius = OpeningLeastMetres + ((float)Unit(system.Seed, 0xC011_A95FUL) * (OpeningMostMetres - OpeningLeastMetres));
        float keep = (radius * (1f + UndergroundOpening.Wander)) + OpeningFromSideMetres;
        double lx = Math.Clamp(tx, keep, (chosen.ChunksX * 16) - keep), lz = Math.Clamp(tz, keep, (chosen.ChunksZ * 16) - keep);
        double cx = chosen.OriginX + lx, cz = chosen.OriginZ + lz;
        float drop = OpeningFloorLeast + ((float)Unit(system.Seed, 0xC011_A960UL) * (OpeningFloorMost - OpeningFloorLeast));
        float lowest = Math.Max(chosen.WaterTableLocalY + OpeningAboveTableMetres, OpeningAboveBottomMetres);
        // Never under the sea's level, which would stand in it.
        lowest = Math.Max(lowest, (float)(GenerationConstants.WaterLevel + DolineAboveSeaMetres - chosen.OriginY));
        float floorLocal = Math.Max((chosen.ChunksY * 16f) - drop, lowest);
        if (floorLocal > (chosen.ChunksY * 16f) - OpeningFloorLeast) return system;
        // Its rim on the walked ground: dry, above the sea, clear of canyons.
        for (int k = 0; k < 12; k++)
        {
            double angle = k * Math.Tau / 12, x = cx + (Math.Cos(angle) * keep), z = cz + (Math.Sin(angle) * keep);
            double g = ground(x, z);
            if (g < GenerationConstants.WaterLevel + DolineAboveSeaMetres || canyons?.At(x, z) is not null || (water is not null && water.SurfaceAt(x, z) > g)) return system;
        }

        UndergroundOpening opening = new(Math.Round(cx, 1), Math.Round(cz, 1), MathF.Round(radius, 1), MathF.Round((float)chosen.OriginY + floorLocal, 1),
            (float)(Unit(system.Seed, 0xC011_A961UL) * Math.Tau), (float)(Unit(system.Seed, 0xC011_A962UL) * Math.Tau));
        UndergroundBox[] boxes = [.. system.Boxes];
        boxes[chosen.Index] = chosen with { Opening = opening };
        return system with { Boxes = boxes };
    }

    // Springs on the ground (#11352): how far behind a spring the slope is looked for, how high over the water it must stand where
    // the grotto opens and a few metres in (its roof's cover), how long the grotto runs in, and how far a runnel is followed down.
    private const double GrottoSearchMetres = 30, GrottoStepMetres = 1;
    private const double GrottoOpenRise = 3.2, GrottoCoverRise = 4.8, GrottoCoverIn = 4;
    private const float GrottoLeastMetres = 7f, GrottoMostMetres = 11f;
    private const double RunnelStepMetres = 1.5, RunnelMostMetres = 90, RunnelGradientProbe = 1.5;

    /// <summary>A runnel's shortest step before it stops in a hollow, and the least a step must fall (metres).</summary>
    private const double RunnelShortestStepMetres = 0.2, RunnelLeastFallMetres = 0.005;

    /// <summary>
    /// A system whose spring has its look on the ground (#11352): a grotto where the slope behind it rises high enough to open one
    /// at the water's height, and the runnel its water takes to the river (or downhill, for a spring with no mapped stream). A
    /// walk-in resurgence keeps its own passage and has only the runnel.
    /// </summary>
    internal static UndergroundSystem WithSpringLook(UndergroundSystem system, Func<double, double, double> ground, UndergroundWater? water) =>
        system.Spring is UndergroundSpring spring ? system with { Spring = SpringLook(spring, system.Seed, ground, water) } : system;

    /// <summary>
    /// A spring with its look on the ground (#11352): its grotto, where the slope behind it rises high enough for one of its
    /// size, and its runnel. Shared by a system's spring and a deep drain's resurgence (#11290).
    /// </summary>
    internal static UndergroundSpring SpringLook(UndergroundSpring spring, ulong seed, Func<double, double, double> ground, UndergroundWater? water)
    {
        // Away from the water: across from the river's channel for a spring on its bank, else up the slope.
        (double ax, double az) = UpSlope(ground, spring.X, spring.Z);
        RiverChannelPoint? channel = spring.Reach >= 0 ? water?.RunningWaterNear?.Invoke(spring.Reach, spring.X, spring.Z) : null;
        if (channel is RiverChannelPoint c)
        {
            double dx = spring.X - c.X, dz = spring.Z - c.Z, d = Math.Sqrt((dx * dx) + (dz * dz));
            if (d > 0.01) (ax, az) = (dx / d, dz / d);
        }

        UndergroundGrotto? grotto = null;
        if (spring.Mouth < 0 && (ax != 0 || az != 0))
        {
            for (double t = 0; t <= GrottoSearchMetres && grotto is null; t += GrottoStepMetres)
            {
                double fx = spring.X + (ax * t), fz = spring.Z + (az * t);
                if (ground(fx, fz) < spring.Y + (GrottoOpenRise * spring.Scale)) continue;
                if (ground(fx + (ax * GrottoCoverIn * spring.Scale), fz + (az * GrottoCoverIn * spring.Scale)) < spring.Y + (GrottoCoverRise * spring.Scale)) break;
                float length = (GrottoLeastMetres + ((float)Unit(seed, 0x5981_0001UL) * (GrottoMostMetres - GrottoLeastMetres))) * spring.Scale;
                grotto = new UndergroundGrotto(Math.Round(fx, 1), Math.Round(fz, 1), Math.Round(ax, 4), Math.Round(az, 4), MathF.Round(length, 1), (float)spring.Y);
            }
        }

        // The runnel: from the grotto's mouth to the spring and on to its river's channel; for a spring with no river, downhill.
        List<(double X, double Z)> runnel = [];
        if (grotto is not null) runnel.Add((grotto.FaceX, grotto.FaceZ));
        runnel.Add((spring.X, spring.Z));
        if (channel is RiverChannelPoint to)
        {
            runnel.Add((Math.Round(to.X, 1), Math.Round(to.Z, 1)));
        }
        else if (spring.Kind == UndergroundSpringKind.Ground)
        {
            runnel.AddRange(DownhillRunnel(ground, spring.X, spring.Z, water));
        }

        return spring with { Grotto = grotto, Runnel = runnel.Count > 1 ? runnel : [] };
    }

    /// <summary>
    /// A spring on a river's bank (#11330): across the channel from its centreline on the side toward a point, on the first dry
    /// ground past the channel (a wide water, a lake's arm or a confluence, may stand over the bank); null where none is dry
    /// within <see cref="SpringBankSearchMetres"/>.
    /// </summary>
    internal static UndergroundSpring? BankSpring(WorldMap continent, Func<double, double, double> ground, UndergroundWater water, RiverChannelPoint channel,
        double towardX, double towardZ, UndergroundSpringKind kind)
    {
        double acrossX = -channel.DownZ, acrossZ = channel.DownX;
        double side = ((towardX - channel.X) * acrossX) + ((towardZ - channel.Z) * acrossZ) >= 0 ? 1 : -1;
        for (double off = channel.HalfWidth + SpringBankMetres; off <= channel.HalfWidth + SpringBankSearchMetres; off += SpringBankMetres)
        {
            double bankX = channel.X + (acrossX * side * off), bankZ = channel.Z + (acrossZ * side * off);
            if (continent.Contains(bankX, bankZ) && water.SurfaceAt(bankX, bankZ) <= ground(bankX, bankZ) + SpringDryMetres)
            {
                return new UndergroundSpring(Math.Round(bankX, 1), Math.Round(channel.Surface, 1), Math.Round(bankZ, 1), kind, channel.Reach, -1);
            }
        }

        return null;
    }

    /// <summary>
    /// The way a spring's water runs downhill from a point on low ground with no mapped stream (#11352), after the point itself:
    /// every step lower than the last (R11352-1). A step that would not descend is halved, and where even the shortest does not,
    /// the water has reached a hollow and stops there, never retracing its way. It stops too at standing water or after
    /// <see cref="RunnelMostMetres"/>; empty on level ground.
    /// </summary>
    internal static List<(double X, double Z)> DownhillRunnel(Func<double, double, double> ground, double x, double z, UndergroundWater? water)
    {
        List<(double X, double Z)> way = [];
        double here = ground(x, z);
        for (double run = 0; run < RunnelMostMetres;)
        {
            (double ux, double uz) = UpSlope(ground, x, z);
            if (ux == 0 && uz == 0) break;
            double step = RunnelStepMetres, nx = x, nz = z, there = here;
            for (; step >= RunnelShortestStepMetres; step *= 0.5)
            {
                nx = x - (ux * step);
                nz = z - (uz * step);
                there = ground(nx, nz);
                if (there < here - RunnelLeastFallMetres) break;
            }

            if (step < RunnelShortestStepMetres) break;
            (x, z, here) = (nx, nz, there);
            run += step;
            way.Add((Math.Round(x, 1), Math.Round(z, 1)));
            if (water is not null && water.SurfaceAt(x, z) > here) break;
        }

        return way;
    }

    /// <summary>The unit way up the ground's slope at a point (0, 0 where it is level).</summary>
    private static (double X, double Z) UpSlope(Func<double, double, double> ground, double x, double z)
    {
        double gx = ground(x + RunnelGradientProbe, z) - ground(x - RunnelGradientProbe, z);
        double gz = ground(x, z + RunnelGradientProbe) - ground(x, z - RunnelGradientProbe);
        double g = Math.Sqrt((gx * gx) + (gz * gz));
        return g < 1e-3 ? (0, 0) : (gx / g, gz / g);
    }

    /// <summary>How far a sink that seats no system looks for a cave box to run into (R11330-1), in metres.</summary>
    internal const double SinkPassageReachMetres = 900;

    /// <summary>
    /// A sink's passage into a box (R11330-1): from the sink, where its stream's water gives out, straight down to a port high
    /// on the face of the box that best looks toward it and has no box of its system behind it. It is the stream's way in, a
    /// pitch where the sink stands close, and needs no cover or slope: it opens in the channel's bed. Null only for a box
    /// walled in on every side by its own system.
    /// </summary>
    internal static UndergroundMouth? SinkPassage(RiverChannelPoint sink, UndergroundSystem system, UndergroundBox box, Func<double, double, double> ground)
    {
        float sx = box.ChunksX * 16f, sy = box.ChunksY * 16f, sz = box.ChunksZ * 16f;
        double cx = box.OriginX + (sx * 0.5), cz = box.OriginZ + (sz * 0.5);
        double g = ground(sink.X, sink.Z);
        // The faces in order of how squarely each looks toward the sink; the lattice's order breaks a tie.
        foreach ((int dx, int dz, UndergroundFace face, _) in Neighbours.OrderByDescending(n => ((sink.X - cx) * n.Dx) + ((sink.Z - cz) * n.Dz)))
        {
            if (system.Boxes.Any(b => b.GridY == box.GridY && b.GridX == box.GridX + dx && b.GridZ == box.GridZ + dz)) continue;
            float span = dx != 0 ? sz : sx;
            float u = MathF.Round((float)Math.Clamp(dx != 0 ? sink.Z - box.OriginZ : sink.X - box.OriginX, PortHorizontalMarginMetres, span - PortHorizontalMarginMetres), 1);
            float v = sy - MouthPortBelowTop, portY = (float)box.OriginY + v;
            double fx = dx > 0 ? box.OriginX + sx : dx < 0 ? box.OriginX : box.OriginX + u;
            double fz = dz > 0 ? box.OriginZ + sz : dz < 0 ? box.OriginZ : box.OriginZ + u;
            double run = Math.Sqrt(((sink.X - fx) * (sink.X - fx)) + ((sink.Z - fz) * (sink.Z - fz)));
            double length = Math.Sqrt((run * run) + ((g - portY) * (g - portY)));
            return new UndergroundMouth(box.Index, face, u, v, portY, Math.Round(sink.X, 1), Math.Round(g, 1), Math.Round(sink.Z, 1), MathF.Round((float)length, 1),
                (float)Math.Round(SlopeAt(ground, sink.X, sink.Z), 2), box.GridY, UndergroundMouthKind.Sinkhole) { Sink = sink.Sink };
        }

        return null;
    }
    private static readonly double[] ReliefProbeRadii = [900.0, 1_800.0];
    private const int ReliefProbeDirections = 8;

    // A floor of systems per region (16 km tile) and biome, filled by rank where chance left fewer.
    private const double FloorKarstAreaPerSystemKm2 = 45.0;
    private const int FloorAtMostPerBiome = 6;

    // Base level: the lowest ground the system's water reaches, searched on rings about the anchor.
    internal static readonly double[] BaseProbeRadii = [192.0, 384.0, 640.0, 960.0, 1_400.0];
    internal const int BaseProbeDirections = 12;
    /// <summary>A farther base level must stand lower by this much for each metre of the way to it: the slope a stream falls.</summary>
    internal const double BaseFallPerMetre = 0.01;
    /// <summary>The base level (the stream) runs this far up the lowest level's box.</summary>
    internal const float BaseLevelShareOfBox = 0.3f;

    // Burial and the box lattice.
    internal const float BoxCoverMetres = 12f;
    private const float FaceCoverMetres = 4f;
    internal const float MinimumBoxFloorY = -GenerationConstants.TerrainDepth + 6f;
    private const float FootprintInsetMetres = 2f;
    private const int MaxRunAlongAxis = 4;
    private const int MaxRunUpperLevels = 2;
    /// <summary>How far a stacked level is followed toward the valley looking for where it meets the slope.</summary>
    private const int MaxReachColumns = 8;
    private const double LateralBranchChance = 0.35;
    private const int MostLateralBranches = 2;

    // Mouths where a level meets the slope (round 3).
    private const float MouthPortBelowTop = 14f;
    private const float MouthHeadroomMetres = 2.5f;
    /// <summary>A hillside mouth's tendril at most (today's caves run 60 m into the hill).</summary>
    private const float MaxTendrilMetres = 100f;
    /// <summary>A resurgence's at most: the stream passage out to a valley floor that flattens out runs longer.</summary>
    private const float MaxResurgenceTendrilMetres = 240f;

    /// <summary>How far any mouth's tendril runs from its box at most (a resurgence's), in metres.</summary>
    internal const float LongestTendrilMetres = GatePassageMostMetres;

    /// <summary>The longest a ruin canyon gate's passage runs (#11249): its reach, and the wall's run to the opening.</summary>
    private const float GatePassageMostMetres = (float)CanyonGates.PassageReachMetres + 200f;
    private const float TendrilStepMetres = 2f;
    /// <summary>A tendril this short through ground this steep is a cliff: the box face opens directly.</summary>
    private const float CliffTendrilMetres = 8f;
    private const float CliffSlope = 1.0f;
    /// <summary>How finely a footprint a canyon's cut reaches is read for its wall (#11249): 4 m, as 8 m passed over side gullies.</summary>
    private const double WallReadMetres = 4.0;
    /// <summary>How far a level moved up to a canyon's wall steps at a time, and how far it may stand off the levels its shafts join (#11249).</summary>
    private const double WallStepMetres = 2.0, MostShaftOffsetMetres = 64.0;
    private const double SinkholeChance = 0.4;
    private const double SideMouthKeepChance = 0.85;
    /// <summary>How far outside a river's channel its bank's spring rises (#11330), in metres.</summary>
    private const double SpringBankMetres = 3;
    /// <summary>How far past the channel a bank's spring looks for dry ground, and how much water over the ground still counts as dry.</summary>
    internal const double SpringBankSearchMetres = 60, SpringDryMetres = 0.3;
    /// <summary>The steepest a side mouth's passage climbs from its port to the ground (#11330): a trunk's grade, walked both ways.</summary>
    private const float SideMouthGrade = 0.25f;
    /// <summary>How high over the ground a mouth's passage starts: where <see cref="PlannedCaves"/> lays its centre line.</summary>
    private const float MouthStartAboveGround = PlannedCaves.StartAboveGround;
    /// <summary>How far a side mouth's passage keeps from the system's other boxes, in metres.</summary>
    private const double SideMouthClearMetres = 6;

    // Sections.
    private const float SectionStepMetres = 16f;
    private const float SectionMarginMetres = 160f;

    // Depth bands (matching the communities' tiers).
    private const double ShallowBandLimit = 30.0;
    private const double MidBandLimit = 60.0;
    private const double HighDischargeThreshold = 25.0;

    // Port geometry (so ports never collide with KarstCave's outer rind or box corners).
    private const float PortHorizontalMarginMetres = 14f;
    private const float PortVerticalMarginMetres = 9f;
    private const float MinPortRadiusMetres = 1.6f;
    private const float MaxPortRadiusMetres = 3.1f;
    private const float ShaftRadiusMin = 2.2f;
    private const float ShaftRadiusMax = 3.4f;
    private const float WaterTableMinRatio = 0.18f;
    private const float WaterTableMaxRatio = 0.55f;
    private const float DrainedTableShare = 0.12f;
    /// <summary>
    /// The lowest a drained system's water table stands in a box (#11234), as a share of its height: a relict or hypogene cave's
    /// water lies well below its passages, leaving only the lowest pools; ice and active-river caves keep <see cref="WaterTableMinRatio"/>.
    /// </summary>
    private const float DrainedTableMinRatio = 0.1f;

    // Big-space placement probabilities per box.
    private const double LakeChanceBase = 0.22;
    private const double FogSpaceChanceBase = 0.14;
    private const double RuinChanceBase = 0.18;
    private const double GreatHallChanceBase = 0.12;

    private const float BoxApartMetres = 8f;

    // Horizontal cardinal steps (dx, dz) and the faces they leave and enter by.
    private static readonly (int Dx, int Dz, UndergroundFace OutFace, UndergroundFace InFace)[] Neighbours =
    [
        (1, 0, UndergroundFace.PosX, UndergroundFace.NegX),
        (-1, 0, UndergroundFace.NegX, UndergroundFace.PosX),
        (0, 1, UndergroundFace.PosZ, UndergroundFace.NegZ),
        (0, -1, UndergroundFace.NegZ, UndergroundFace.PosZ),
    ];

    /// <summary>
    /// Presets (#11209 round 3): <c>fine</c> is the baseline Patch took after round 2, <c>detailed</c> its comparison. Both hold
    /// box size (96x64x96 m), separation (560 m), at most 12 boxes and 5 stacked levels per system, and vary the scan lattice and
    /// the upfront interior detail. Rounds 1-2's coarse/medium/fine-64m presets are retired (their numbers are in Den).
    /// </summary>
    internal static IReadOnlyList<UndergroundCoarseness> Presets { get; } =
    [
        new(
            Name: "fine",
            Description: "Baseline: 128 m scan lattice, 96x64x96 m boxes, up to 12 boxes in up to 5 stacked levels, 4 rooms + loops per box.",
            SiteSpacingMetres: 128,
            BoxChunksX: 6,
            BoxChunksY: 4,
            BoxChunksZ: 6,
            MinSystemSeparationMetres: 560,
            MaxBoxesPerSystem: 12,
            MaxLevels: 5,
            TargetMultiBoxShare: 0.30,
            SubChambersPerBox: 4,
            IncludeFieldGrid: false),
        new(
            Name: "detailed",
            Description: "Comparison: 64 m scan lattice, 96x64x96 m boxes, up to 12 boxes in up to 5 stacked levels, 6 rooms + loops per box + per-tile 2D karst grid.",
            SiteSpacingMetres: 64,
            BoxChunksX: 6,
            BoxChunksY: 4,
            BoxChunksZ: 6,
            MinSystemSeparationMetres: 560,
            MaxBoxesPerSystem: 12,
            MaxLevels: 5,
            TargetMultiBoxShare: 0.30,
            SubChambersPerBox: 6,
            IncludeFieldGrid: true),
    ];

    internal static UndergroundCoarseness Preset(string name) =>
        Presets.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"Unknown underground coarseness preset '{name}'. Available: {string.Join(", ", Presets.Select(p => p.Name))}.");

    /// <summary>
    /// Limestone in [0, 1] at world point (x, z): the rock model's solubility (<see cref="Lithology.Solubility"/>), the rock
    /// alone with no climate or hardness in it (round 3: rounds 1-2 multiplied in moisture and a hardness fit, which kept caves
    /// out of dry and mountain country).
    /// </summary>
    internal static double SolubilityAt(WorldMap continent, double x, double z) =>
        Lithology.Solubility(continent.Configuration.Contract.GeographyNoiseSeed, ContinentDesign.For(continent.Configuration.Size), continent.Radius, x, z);

    /// <summary>The style the climate gives a system's caves (round 3).</summary>
    internal static UndergroundStyle StyleFor(MapSample anchor, bool reachesBaseLevel)
    {
        if (anchor.Temperature < IceTemperature) return UndergroundStyle.Ice;
        if (anchor.Moisture >= WetMoisture) return UndergroundStyle.ActiveRiver;
        return reachesBaseLevel ? UndergroundStyle.Relict : UndergroundStyle.Hypogene;
    }

    /// <summary>The relief about a point on the smooth continent: how far its ground stands above the lowest ground within two kilometres.</summary>
    internal static double ReliefAt(WorldMap continent, double x, double z)
    {
        double here = continent.Broad(x, z).Elevation;
        double lowest = here;
        foreach (double radius in ReliefProbeRadii)
        {
            for (int d = 0; d < ReliefProbeDirections; d++)
            {
                double angle = d * (Math.PI * 2.0 / ReliefProbeDirections);
                double px = x + (Math.Cos(angle) * radius), pz = z + (Math.Sin(angle) * radius);
                if (!continent.Contains(px, pz)) continue;
                lowest = Math.Min(lowest, continent.Broad(px, pz).Elevation);
            }
        }

        return Math.Max(0.0, here - Math.Max(GenerationConstants.WaterLevel, lowest));
    }

    internal readonly record struct Candidate(
        long CellX,
        long CellZ,
        double Priority,
        double X,
        double Z,
        MapSample Sample,
        MapBiome Biome,
        double Solubility,
        double Relief,
        bool Rolled,
        bool InTile,
        int Sink = -1)
    {
        /// <summary>Whether the site is seated at a sink of the walked drainage (#11330): its index there is <see cref="Sink"/>.</summary>
        internal bool AtSink => Sink >= 0;
    }

    /// <summary>
    /// Builds the deterministic underground plan for one 16 km region tile (<paramref name="tileX"/>, <paramref name="tileZ"/>).
    /// Pure function of its arguments. <paramref name="groundAt"/> gives the ground boxes are buried under and mouths open
    /// onto; null takes the continent's smooth ground. A caller building many tiles shares one <see cref="UndergroundPlanner"/>.
    /// </summary>
    internal static UndergroundTilePlan BuildTile(WorldMap continent, int tileX, int tileZ, UndergroundCoarseness coarseness,
        Func<double, double, double>? groundAt = null) =>
        new UndergroundPlanner(continent, coarseness, groundAt).BuildTile(tileX, tileZ);

    /// <summary>
    /// A region tile's skeleton (#11219): which candidate sites become systems, their ids and ranks, decided on the continent's
    /// smooth ground alone (no walked ground, no region tiles), so it is cheap enough to compute where the player is.
    /// The systems' geometry is built from it, one at a time, by <see cref="UndergroundPlanner"/>.
    /// </summary>
    /// <param name="seatsWithin">
    /// The sinks of the walked drainage that seat a system, within a rectangle (#11330): chosen once for the whole world
    /// (<see cref="SeatSinks"/>), so they stand apart by the systems' separation and every tile seats the same ones; null for none.
    /// </param>
    internal static UndergroundSkeleton Skeleton(WorldMap continent, int tileX, int tileZ, UndergroundCoarseness coarseness,
        Func<double, double, double, double, IEnumerable<RiverChannelPoint>>? seatsWithin = null)
    {
        double half = MapRegions.TileSpacing * 0.5;
        (double centreX, double centreZ) = MapRegions.Centre((tileX, tileZ));
        double minX = centreX - half;
        double minZ = centreZ - half;
        double spacing = coarseness.SiteSpacingMetres;
        int cells = Math.Max(1, (int)Math.Round(MapRegions.TileSpacing / spacing));
        // Candidates in a ring about the tile take part in the separation, so a system near a tile edge keeps clear of its
        // neighbour's: every tile sees the same candidates near the edge and orders them the same way.
        int margin = (int)Math.Ceiling((coarseness.MinSystemSeparationMetres * 1.5) / spacing);

        ulong baseSeed = continent.Configuration.Contract.GeographyNoiseSeed;
        ulong presetSalt = HashString(coarseness.Name);
        FrontierBound? bound = FrontierBound.For(continent);

        byte[]? gridSolubility = coarseness.IncludeFieldGrid ? new byte[cells * cells] : null;
        short[]? gridWaterTable = coarseness.IncludeFieldGrid ? new short[cells * cells] : null;
        byte[]? gridDepthBand = coarseness.IncludeFieldGrid ? new byte[cells * cells] : null;

        // Area-normalised rate so total cave counts stay steady as lattice spacing refines (#11209 round 2).
        double spacingRatio = spacing / ReferenceSpacingMetres;
        double baseChance = BaseSiteProbabilityAt256m * spacingRatio * spacingRatio;
        double cellKm2 = spacing * spacing / 1_000_000.0;

        List<Candidate> candidates = [];
        Dictionary<MapBiome, double> karstAreaKm2 = [];
        long tileBaseCellX = (long)Math.Floor(minX / spacing);
        long tileBaseCellZ = (long)Math.Floor(minZ / spacing);

        // The seated sinks in the tile and its ring, by the lattice cell each lies in: they stand farther apart than a cell is
        // wide, so no cell holds two.
        Dictionary<(int, int), RiverChannelPoint> sinks = [];
        if (seatsWithin is not null)
        {
            double pad = margin * spacing;
            foreach (RiverChannelPoint sink in seatsWithin(minX - pad, minZ - pad, minX + (cells * spacing) + pad, minZ + (cells * spacing) + pad))
            {
                sinks[((int)Math.Floor((sink.X - minX) / spacing), (int)Math.Floor((sink.Z - minZ) / spacing))] = sink;
            }
        }

        for (int lz = -margin; lz < cells + margin; lz++)
        {
            double z = minZ + ((lz + 0.5) * spacing);
            for (int lx = -margin; lx < cells + margin; lx++)
            {
                double x = minX + ((lx + 0.5) * spacing);
                bool inTile = lx >= 0 && lz >= 0 && lx < cells && lz < cells;
                int idx = inTile ? (lz * cells) + lx : -1;

                if (!continent.Contains(x, z))
                {
                    if (inTile && gridWaterTable is not null) gridWaterTable[idx] = short.MinValue;
                    continue;
                }

                MapSample broad = continent.Broad(x, z);
                bool dryLand = broad.Elevation >= GenerationConstants.WaterLevel + MinimumLandAboveSeaMetres;
                double solubility = dryLand ? SolubilityAt(continent, x, z) : 0.0;

                if (inTile && gridSolubility is not null)
                {
                    gridSolubility[idx] = (byte)Math.Clamp(Math.Round(solubility * 255.0), 0, 255);
                    double relief = dryLand ? ReliefAt(continent, x, z) : 0.0;
                    gridDepthBand![idx] = (byte)ClassifyDepthBand(Math.Min(relief, MidBandLimit + 1));
                    gridWaterTable![idx] = dryLand
                        ? (short)Math.Clamp(Math.Round(broad.Elevation - Math.Min(relief, broad.Elevation - GenerationConstants.WaterLevel)), short.MinValue + 1, short.MaxValue)
                        : (short)GenerationConstants.WaterLevel;
                }

                // A seated sink's site (#11330): where a stream goes underground a cave takes it, so the cell's site stands at the
                // sink itself, is placed whatever its roll, and ranks before every site with none. The drainage made it a sink
                // only where a system can be seated (SinkSeatable), and the seats stand apart, so each is placed.
                bool seated = sinks.TryGetValue((lx, lz), out RiverChannelPoint sink);
                if (seated)
                {
                    MapSample at = continent.Broad(sink.X, sink.Z);
                    double rock = SolubilityAt(continent, sink.X, sink.Z), sinkRelief = ReliefAt(continent, sink.X, sink.Z);
                    candidates.Add(new Candidate(tileBaseCellX + lx, tileBaseCellZ + lz, SinkRank(rock, sinkRelief), sink.X, sink.Z, at, MapBiomes.Classify(at), rock, sinkRelief, true, inTile, sink.Sink));
                }

                if (!dryLand) continue;
                if (bound is not null && !bound.Open(x, z)) continue;
                double lakeLevel = continent.LakeLevelAt(x, z);
                if (double.IsFinite(lakeLevel) && broad.Elevation <= lakeLevel + 1.5) continue;
                if (solubility < KarstThreshold) continue;

                MapBiome biome = MapBiomes.Classify(broad);
                if (inTile) karstAreaKm2[biome] = karstAreaKm2.GetValueOrDefault(biome) + cellKm2;

                if (seated) continue;
                long cx = tileBaseCellX + lx;
                long cz = tileBaseCellZ + lz;
                ulong cellHash = TerrainRecipe.CoordinateHash(baseSeed ^ SiteSalt ^ presetSalt, cx, cz);
                double wx = x + ((Unit(cellHash, 1) - 0.5) * spacing * 0.65);
                double wz = z + ((Unit(cellHash, 2) - 0.5) * spacing * 0.65);
                if (!continent.Contains(wx, wz)) continue;
                if (bound is not null && !bound.Open(wx, wz)) continue;

                double reliefHere = ReliefAt(continent, wx, wz);
                double reliefFactor = Math.Clamp(reliefHere / ReliefForFullBoost, 0.0, 1.0);
                double karstExcess = (solubility - KarstThreshold) / (1.0 - KarstThreshold);
                double probability = baseChance * (KarstDensityFloor + (KarstDensityBoost * karstExcess)) * (1.0 + (ReliefDensityBoost * reliefFactor));
                bool rolled = TerrainRecipe.HashUnit(cellHash) < Math.Min(0.95, probability);
                // The rank a region's floor fills by: the most limestone and the most relief first.
                double priority = karstExcess + (0.6 * reliefFactor) + (0.05 * Unit(cellHash, 3));
                candidates.Add(new Candidate(cx, cz, priority, wx, wz, continent.Broad(wx, wz), biome, solubility, reliefHere, rolled, inTile));
            }
        }

        candidates.Sort(ByRank);
        double minSepSq = (double)coarseness.MinSystemSeparationMetres * coarseness.MinSystemSeparationMetres;
        List<(double X, double Z)> accepted = [];
        List<UndergroundSite> sites = [];

        bool TryPlace(Candidate c, bool fromFloor)
        {
            if (accepted.Any(a => ((a.X - c.X) * (a.X - c.X)) + ((a.Z - c.Z) * (a.Z - c.Z)) < minSepSq)) return false;
            accepted.Add((c.X, c.Z));
            if (c.InTile)
            {
                ulong systemSeed = TerrainRecipe.CoordinateHash(baseSeed ^ GrowthSalt ^ presetSalt, c.CellX, c.CellZ);
                sites.Add(new UndergroundSite($"ug:{coarseness.Name}:{tileX}:{tileZ}:{sites.Count}", tileX, tileZ, systemSeed, c, fromFloor));
            }

            return true;
        }

        // The roll first, in rank order across the tile and its ring; separation alone decides (#11219: a box overlapping a
        // higher-ranked neighbour's is cut when the system is built, so no walked ground is needed here).
        foreach (Candidate c in candidates)
        {
            if (c.Rolled) TryPlace(c, fromFloor: false);
        }

        // Then each biome's floor in this tile, from its best remaining karst sites: a dry or high region still gets its caves,
        // in its most limestone-rich, highest-relief places, and none where there is no limestone.
        foreach ((MapBiome biome, double area) in karstAreaKm2.OrderBy(p => p.Key))
        {
            int floor = Math.Min(FloorAtMostPerBiome, (int)Math.Floor(area / FloorKarstAreaPerSystemKm2));
            int have = sites.Count(s => s.Candidate.Biome == biome);
            foreach (Candidate c in candidates)
            {
                if (have >= floor) break;
                if (!c.InTile || c.Biome != biome || c.Rolled) continue;
                if (TryPlace(c, fromFloor: true)) have++;
            }
        }

        UndergroundTileGrid? fieldGrid = coarseness.IncludeFieldGrid
            ? new UndergroundTileGrid(cells, spacing, gridSolubility!, gridWaterTable!, gridDepthBand!)
            : null;

        return new UndergroundSkeleton(tileX, tileZ, coarseness.Name, sites, fieldGrid);
    }

    /// <summary>Whether one candidate ranks before another: more limestone and relief first, then by cell.</summary>
    internal static int ByRank(Candidate a, Candidate b)
    {
        int cmp = b.Priority.CompareTo(a.Priority);
        if (cmp != 0) return cmp;
        cmp = a.CellX.CompareTo(b.CellX);
        return cmp != 0 ? cmp : a.CellZ.CompareTo(b.CellZ);
    }

    /// <summary>
    /// A system's geometry cut back against higher-ranked neighbours (#11219): the boxes that come within
    /// <see cref="BoxApartMetres"/> of a neighbour's (uncut) boxes go, then any box no longer joined to the top level's first
    /// box. Null when that box itself goes. Links, mouths and big spaces of a box that went go with it.
    /// </summary>
    internal static UndergroundSystem? CutBack(UndergroundSystem system, IEnumerable<UndergroundBox> taken, out bool cut)
    {
        UndergroundBox[] others = [.. taken];
        HashSet<int> gone = [.. system.Boxes.Where(b => others.Any(o => Overlaps(b, o))).Select(b => b.Index)];
        cut = gone.Count > 0;
        if (!cut) return system;
        int topLevel = system.Boxes.Max(b => b.GridY);
        UndergroundBox head = system.Boxes.Where(b => b.GridY == topLevel).OrderBy(b => Math.Abs(b.GridX) + Math.Abs(b.GridZ)).First();
        if (gone.Contains(head.Index)) return null;

        // What stays joined to the head through links between boxes that stay.
        HashSet<int> joined = [head.Index];
        Queue<int> frontier = new([head.Index]);
        while (frontier.TryDequeue(out int at))
        {
            foreach (UndergroundLink l in system.Links)
            {
                int other = l.FromBox == at ? l.ToBox : l.ToBox == at ? l.FromBox : -1;
                if (other >= 0 && !gone.Contains(other) && joined.Add(other)) frontier.Enqueue(other);
            }
        }

        int[] map = new int[system.Boxes.Count];
        List<UndergroundBox> boxes = [];
        foreach (UndergroundBox b in system.Boxes)
        {
            map[b.Index] = joined.Contains(b.Index) ? boxes.Count : -1;
            if (map[b.Index] >= 0) boxes.Add(b with { Index = boxes.Count });
        }

        // The spring stays while the system still reaches its base level (#11330); its way in goes with its box.
        bool reaches = system.ReachesBaseLevel && boxes.Any(b => b.GridY == 0);
        UndergroundSpring? spring = reaches ? system.Spring : null;
        if (spring is { Mouth: >= 0 })
        {
            int kept = map[system.Mouths[spring.Mouth].BoxIndex] >= 0 ? system.Mouths.Take(spring.Mouth).Count(m => map[m.BoxIndex] >= 0) : -1;
            spring = spring with { Mouth = kept };
        }

        return system with
        {
            Boxes = boxes,
            Links = [.. system.Links.Where(l => map[l.FromBox] >= 0 && map[l.ToBox] >= 0).Select(l => l with { FromBox = map[l.FromBox], ToBox = map[l.ToBox] })],
            Mouths = [.. system.Mouths.Where(m => map[m.BoxIndex] >= 0).Select(m => m with { BoxIndex = map[m.BoxIndex] })],
            Spring = spring,
            BigSpaces = [.. system.BigSpaces.Where(b => map[b.BoxIndex] >= 0).Select(b => b with { BoxIndex = map[b.BoxIndex] })],
            MaxDepthMetres = boxes.Max(b => b.GroundElevation - (float)b.OriginY),
            Levels = boxes.Select(b => b.GridY).Distinct().Count(),
            ReachesBaseLevel = reaches,
            CutForOverlap = true,
        };
    }

    /// <summary>
    /// A ruin canyon gate's passage from a box (#11249): a port on the face toward the gate, as high as its opening clears the
    /// canyon's floor; straight toward the gate until the ground falls below the opening's floor, which is where it comes out
    /// in the wall; covered all the way until the wall. Null where the box stands too low, or the ground opens too soon or never.
    /// </summary>
    internal static UndergroundMouth? GatePassage(CanyonGate gate, UndergroundBox box, Func<double, double, double> ground)
    {
        float radius = UndergroundPlanner.PlannedGateRadius, sx = box.ChunksX * 16f, sy = box.ChunksY * 16f, sz = box.ChunksZ * 16f;
        double cx = box.OriginX + (sx * 0.5), cz = box.OriginZ + (sz * 0.5);
        bool alongX = Math.Abs(gate.X - cx) >= Math.Abs(gate.Z - cz);
        int nx = alongX ? Math.Sign(gate.X - cx) : 0, nz = alongX ? 0 : Math.Sign(gate.Z - cz);
        if (nx == 0 && nz == 0) return null;
        UndergroundFace face = nx > 0 ? UndergroundFace.PosX : nx < 0 ? UndergroundFace.NegX : nz > 0 ? UndergroundFace.PosZ : UndergroundFace.NegZ;
        float u = (float)Math.Round(alongX ? Math.Clamp(gate.Z - box.OriginZ, PortHorizontalMarginMetres + radius, sz - PortHorizontalMarginMetres - radius)
            : Math.Clamp(gate.X - box.OriginX, PortHorizontalMarginMetres + radius, sx - PortHorizontalMarginMetres - radius), 1);
        float least = radius + 2f, most = sy - radius - 2f;
        float v = MathF.Round(Math.Clamp((float)(gate.Floor + radius + 1 - box.OriginY), least, most), 1);
        float portY = (float)box.OriginY + v;
        if (portY - radius < gate.Floor) return null;
        double fx = nx > 0 ? box.OriginX + sx : nx < 0 ? box.OriginX : box.OriginX + u;
        double fz = nz > 0 ? box.OriginZ + sz : nz < 0 ? box.OriginZ : box.OriginZ + u;
        double run = Math.Sqrt(((gate.X - fx) * (gate.X - fx)) + ((gate.Z - fz) * (gate.Z - fz)));
        if (run < 1) return null;
        double ux = (gate.X - fx) / run, uz = (gate.Z - fz) / run;
        double reach = GatePassageMostMetres;
        for (double t = 0; t <= reach; t += TendrilStepMetres)
        {
            double x = fx + (ux * t), z = fz + (uz * t), g = ground(x, z);
            if (g < portY - radius)
            {
                // Out in the wall: it needs the rock it came through, a passage too short for its own wall is no passage.
                if (t < radius) return null;
                return new UndergroundMouth(box.Index, face, u, v, portY, Math.Round(x, 1), Math.Round(g, 1), Math.Round(z, 1), MathF.Round((float)t, 1),
                    MathF.Round((float)SlopeAt(ground, x, z), 2), box.GridY, UndergroundMouthKind.Cliff) { Canyon = gate.Canyon, Monumental = true };
            }

            // Short of the wall, the passage keeps its cover; the wall's last few metres fall away to the opening.
            if (g < portY + radius + FaceCoverMetres && ground(x + (ux * radius * 3), z + (uz * radius * 3)) >= portY - radius) return null;
        }

        return null;
    }

    /// <summary>The farthest a system's boxes can lie from its anchor: its whole box budget in a line, plus the gap kept.</summary>
    internal static double ReachMetres(UndergroundCoarseness coarseness) =>
        (coarseness.MaxBoxesPerSystem + 1) * Math.Max(coarseness.BoxMetresX, coarseness.BoxMetresZ) + BoxApartMetres;

    /// <summary>Builds one site's system, uncut (the planner caches it and cuts it back).</summary>
    internal static UndergroundSystem BuildSite(UndergroundSite site, WorldMap continent, FrontierBound? bound, Func<double, double, double> ground, UndergroundCoarseness coarseness,
        MapCanyons? canyons = null, UndergroundWater? water = null) =>
        BuildSystem(site.Id, site.TileX, site.TileZ, site.Seed, site.Candidate, continent, bound, ground, coarseness, canyons, water) with { FromRegionalFloor = site.FromFloor };

    internal static bool Overlaps(UndergroundBox a, UndergroundBox b) =>
        a.OriginX < b.OriginX + (b.ChunksX * 16) + BoxApartMetres && b.OriginX < a.OriginX + (a.ChunksX * 16) + BoxApartMetres
        && a.OriginZ < b.OriginZ + (b.ChunksZ * 16) + BoxApartMetres && b.OriginZ < a.OriginZ + (a.ChunksZ * 16) + BoxApartMetres
        && a.OriginY < b.TopY + BoxApartMetres && b.OriginY < a.TopY + BoxApartMetres;

    /// <summary>A base level found about an anchor: its height, where it lies, how far, and what it is.</summary>
    private readonly record struct BaseFound(double BaseY, double X, double Z, double Distance, int Reach, bool StandingWater);

    /// <summary>
    /// The local base level about an anchor: the lowest water or ground within reach, and where it lies. The ground is probed
    /// on rings; where the world's water is read (#11330) a probe under standing water counts at the water's surface, not its
    /// bed, and every walked river node within the farthest ring counts at the river's surface, so a valley the probes pass
    /// either side of is still found. Nearest first, and a farther place has to be lower by more than the slope a stream
    /// falls over the way to it, so the nearest valley wins over a far one a little lower.
    /// </summary>
    private static BaseFound BaseLevel(WorldMap continent, Func<double, double, double> ground, UndergroundWater? water, double x, double z, double here)
    {
        List<BaseFound> candidates = [];
        foreach (double radius in BaseProbeRadii)
        {
            for (int d = 0; d < BaseProbeDirections; d++)
            {
                double angle = d * (Math.PI * 2.0 / BaseProbeDirections);
                double px = x + (Math.Cos(angle) * radius), pz = z + (Math.Sin(angle) * radius);
                if (!continent.Contains(px, pz)) continue;
                double g = ground(px, pz), standing = water?.SurfaceAt(px, pz) ?? double.NegativeInfinity;
                candidates.Add(new BaseFound(Math.Max(g, standing), px, pz, radius, -1, standing > g));
            }
        }

        if (water?.RiversWithin is not null)
        {
            // In the lattice's order, so equal distances fall the same way whatever the drainage's index returns first.
            foreach (RiverNode node in water.RiversWithin(x, z, BaseProbeRadii[^1]).OrderBy(n => n.Node))
            {
                if (node.Distance > 0) candidates.Add(new BaseFound(node.Surface, node.X, node.Z, node.Distance, node.Reach, false));
            }
        }

        BaseFound lowest = new(here, x, z, 0, -1, false);
        // A stable sort: probes before river nodes at one distance, each in the order made.
        foreach (BaseFound candidate in candidates.OrderBy(c => c.Distance))
        {
            if (candidate.BaseY < lowest.BaseY - (candidate.Distance * BaseFallPerMetre)) lowest = candidate;
        }

        return lowest.BaseY < GenerationConstants.WaterLevel ? lowest with { BaseY = GenerationConstants.WaterLevel, StandingWater = true } : lowest;
    }

    private static UndergroundSystem BuildSystem(
        string id,
        int tileX,
        int tileZ,
        ulong systemSeed,
        Candidate site,
        WorldMap continent,
        FrontierBound? bound,
        Func<double, double, double> ground,
        UndergroundCoarseness coarseness,
        MapCanyons? canyons,
        UndergroundWater? water)
    {
        int bx = coarseness.BoxMetresX, by = coarseness.BoxMetresY, bz = coarseness.BoxMetresZ;
        MapCanyons? cut = canyons is { Any: true } ? canyons : null;
        MapSample anchorSample = site.Sample;
        double discharge = Math.Max(0.0, continent.Grid.Bilinear(continent.Fields.Discharge, site.X, site.Z));
        double hardness = Math.Clamp(continent.HardnessAt(site.X, site.Z), 0.0, 1.0);

        // The anchor box's footprint, centred on the site and snapped to whole metres.
        double origin0X = Math.Round(site.X - (bx * 0.5));
        double origin0Z = Math.Round(site.Z - (bz * 0.5));
        double CentreX(int gx) => origin0X + ((gx + 0.5) * bx);
        double CentreZ(int gz) => origin0Z + ((gz + 0.5) * bz);

        // The ground over a box's footprint (nine samples): the least of it, its centre, and the least on the face toward the
        // valley (frontDx, frontDz), which may stand lower; with no front given, the front is the least of all nine.
        Dictionary<(int, int, int, int), (double Min, double Centre, double Front)> footprints = [];
        (double Min, double Centre, double Front) Footprint(int gx, int gz, int frontDx, int frontDz)
        {
            if (footprints.TryGetValue((gx, gz, frontDx, frontDz), out var known)) return known;
            var result = FootprintAt(origin0X + (gx * bx), origin0Z + (gz * bz), frontDx, frontDz);
            footprints[(gx, gz, frontDx, frontDz)] = result;
            return result;
        }

        // The same over a footprint at any origin (a level moved up to a canyon's wall, #11249 R11249-1).
        (double Min, double Centre, double Front) FootprintAt(double ox, double oz, int frontDx, int frontDz)
        {
            double min = double.MaxValue, front = double.MaxValue;
            double centre = ground(ox + (bx * 0.5), oz + (bz * 0.5));
            for (int iz = 0; iz <= 2; iz++)
            for (int ix = 0; ix <= 2; ix++)
            {
                double px = ox + FootprintInsetMetres + (ix * (bx - (2 * FootprintInsetMetres)) * 0.5);
                double pz = oz + FootprintInsetMetres + (iz * (bz - (2 * FootprintInsetMetres)) * 0.5);
                double g = ix == 1 && iz == 1 ? centre : ground(px, pz);
                // The row of samples on the face toward the valley may stand lower: a level meets the slope there.
                bool onFront = (frontDx > 0 && ix == 2) || (frontDx < 0 && ix == 0) || (frontDz > 0 && iz == 2) || (frontDz < 0 && iz == 0);
                if (onFront) front = Math.Min(front, g);
                else min = Math.Min(min, g);
            }

            return (min, centre, front == double.MaxValue ? min : front);
        }

        bool Usable(int gx, int gz)
        {
            double cx = CentreX(gx), cz = CentreZ(gz);
            if (!continent.Contains(cx, cz)) return false;
            if (bound is not null && !bound.Open(cx, cz)) return false;
            return continent.Broad(cx, cz).Elevation >= GenerationConstants.WaterLevel + 3.0;
        }

        double g0 = Footprint(0, 0, 0, 0).Min;
        BaseFound found = BaseLevel(continent, ground, water, site.X, site.Z, Footprint(0, 0, 0, 0).Centre);
        double baseY = found.BaseY, baseX = found.X, baseZ = found.Z;
        (double dirX, double dirZ) = found.Distance > 0 ? ((found.X - site.X) / found.Distance, (found.Z - site.Z) / found.Distance) : (1.0, 0.0);
        int baseReach = found.Reach;
        bool baseStanding = found.StandingWater;
        // A canyon within reach whose floor lies lower is the base level (#11249): the system's water drains to its floor, and
        // its levels step down toward it. The probes may pass either side of a narrow canyon; its centreline does not miss.
        bool canyonBase = false;
        if (cut?.Nearest(site.X, site.Z, BaseProbeRadii[^1]) is CanyonInfluence canyon && canyon.Distance > 0)
        {
            double floor = Math.Max(GenerationConstants.WaterLevel, canyon.Floor);
            // The river on a canyon's floor is that canyon (#11330): a base level read from its reach is the canyon's floor where
            // its centreline passes nearest, so the levels step toward the wall and not along the canyon to a node downstream.
            bool itsRiver = baseReach >= 0 && cut!.Canyons[canyon.Canyon].Reach == baseReach;
            if (itsRiver || floor < baseY - (canyon.Distance * BaseFallPerMetre))
            {
                baseY = floor;
                dirX = (canyon.CentreX - site.X) / canyon.Distance;
                dirZ = (canyon.CentreZ - site.Z) / canyon.Distance;
                baseX = canyon.CentreX;
                baseZ = canyon.CentreZ;
                baseReach = cut!.Canyons[canyon.Canyon].Reach;
                baseStanding = false;
                canyonBase = true;
            }
        }

        // The main axis: the lattice axis nearest the way down to the base level. Levels step along it toward the valley.
        bool alongX = Math.Abs(dirX) >= Math.Abs(dirZ);
        int sx = alongX ? Math.Sign(dirX) : 0, sz = alongX ? 0 : Math.Sign(dirZ);
        if (sx == 0 && sz == 0) sx = 1;
        UndergroundFace forward = Neighbours.First(n => n.Dx == sx && n.Dz == sz).OutFace;
        UndergroundFace backward = Neighbours.First(n => n.Dx == sx && n.Dz == sz).InFace;

        // The lowest level runs at the base level (its stream a third up the box), as deep as the levels allowed reach.
        float level0Y = (float)(baseY - (by * BaseLevelShareOfBox));
        int levels = (int)Math.Floor((g0 - BoxCoverMetres - level0Y) / by);
        bool reachesBase = true;
        if (levels > coarseness.MaxLevels)
        {
            levels = coarseness.MaxLevels;
            level0Y = (float)(g0 - BoxCoverMetres - (levels * by));
            reachesBase = false;
        }

        if (levels < 1)
        {
            levels = 1;
            level0Y = (float)(g0 - BoxCoverMetres - by);
        }

        if (level0Y < MinimumBoxFloorY)
        {
            level0Y = MinimumBoxFloorY;
            levels = Math.Clamp((int)Math.Floor((g0 - BoxCoverMetres - level0Y) / by), 1, coarseness.MaxLevels);
        }

        // Whole metres, so stacked boxes meet on a voxel boundary: a fractional seam leaves a voxel layer in neither box (#11219).
        level0Y = MathF.Round(level0Y);
        float LevelY(int k) => level0Y + (k * by);

        // Whether a box at column c of level k is buried: its cover over the footprint, and a little over the face toward the valley.
        bool Buried(int c, int k)
        {
            int gx = c * sx, gz = c * sz;
            if (!Usable(gx, gz)) return false;
            (double min, _, double front) = Footprint(gx, gz, sx, sz);
            double top = LevelY(k) + by;
            return min >= top + BoxCoverMetres && front >= top + FaceCoverMetres && !BreaksWall(gx, gz, top);
        }

        // Whether a box near a canyon would break through its wall (#11249): the nine samples of the footprint can pass either
        // side of a cliff that curves across it, so where a canyon's cut reaches the footprint it is read every few metres, and
        // the ground anywhere over it must stand above the box's top by the face's cover. A mouth opens through the wall
        // instead, from a box that stays inside it.
        bool BreaksWall(int gx, int gz, double top) => BreaksWallAt(origin0X + (gx * bx), origin0Z + (gz * bz), top);

        bool BreaksWallAt(double ox, double oz, double top)
        {
            if (cut is null) return false;
            bool reached = false;
            for (int iz = 0; iz <= 2 && !reached; iz++)
            for (int ix = 0; ix <= 2 && !reached; ix++)
            {
                reached = cut.At(ox + (ix * bx * 0.5), oz + (iz * bz * 0.5)) is not null;
            }

            if (!reached) return false;
            for (double pz = oz; pz <= oz + bz; pz += WallReadMetres)
            for (double px = ox; px <= ox + bx; px += WallReadMetres)
            {
                if (cut.At(px, pz) is not null && ground(px, pz) < top + FaceCoverMetres) return true;
            }

            return false;
        }

        // The levels as a staircase down toward the valley (top first): each level starts under the front box of the level
        // above, where a shaft joins them, and runs toward the valley while it stays buried. The lower the level, the farther
        // it is buried, so the levels step down the slope and each can meet it. A single level on flat ground runs by chance
        // (the system share).
        double multiChance = Math.Clamp(coarseness.TargetMultiBoxShare * (0.65 + (0.85 * Math.Clamp((site.Solubility - KarstThreshold) / (1.0 - KarstThreshold), 0.0, 1.0))), 0.08, 0.65);
        int[] first = new int[levels], last = new int[levels];
        bool[] metSlope = new bool[levels];
        // The box budget is spent from the top down, so the levels near the surface keep their entrances; where it runs out
        // the lower levels are left off and the system stops above its base level.
        int spent = 0, lowest = levels - 1;
        for (int k = levels - 1; k >= 0; k--)
        {
            int from = k == levels - 1 ? 0 : last[k + 1];
            int cap = levels == 1
                ? (Unit(systemSeed, 10) < multiChance ? 1 + (int)Math.Floor(Unit(systemSeed, 11) * (MaxRunAlongAxis - 1)) : 0)
                : MaxReachColumns;
            int c = from;
            while (c - from < cap && Buried(c + 1, k)) c++;
            metSlope[k] = c - from < cap && Usable((c + 1) * sx, (c + 1) * sz) && !Buried(c + 1, k);
            // A level that never met the slope keeps a short run: its length bought nothing.
            if (!metSlope[k] && levels > 1) c = from + Math.Min(c - from, k == 0 ? MaxRunAlongAxis : MaxRunUpperLevels);
            if (spent + (c - from + 1) > coarseness.MaxBoxesPerSystem)
            {
                if (k < levels - 1) break;
                c = from + coarseness.MaxBoxesPerSystem - 1;
                metSlope[k] = false;
            }

            first[k] = from;
            last[k] = c;
            spent += c - from + 1;
            lowest = k;
        }

        if (lowest > 0)
        {
            levels -= lowest;
            level0Y += lowest * by;
            first = first[lowest..];
            last = last[lowest..];
            metSlope = metSlope[lowest..];
            reachesBase = false;
        }

        int top = levels - 1;
        List<(int GX, int GY, int GZ)> cellsList = [];
        Dictionary<(int, int, int), int> indexOf = [];
        List<(int From, int To, UndergroundFace OutFace, UndergroundFace InFace)> rawEdges = [];
        int Add(int gx, int gy, int gz)
        {
            int index = cellsList.Count;
            cellsList.Add((gx, gy, gz));
            indexOf[(gx, gy, gz)] = index;
            return index;
        }

        for (int k = 0; k < levels; k++)
        {
            int previous = -1;
            for (int c = first[k]; c <= last[k]; c++)
            {
                int index = Add(c * sx, k, c * sz);
                if (previous >= 0) rawEdges.Add((previous, index, forward, backward));
                previous = index;
            }
        }

        // A shaft joins each level to the one above, under the upper level's front box.
        for (int k = 0; k + 1 < levels; k++)
        {
            int c = first[k];
            rawEdges.Add((indexOf[(c * sx, k, c * sz)], indexOf[(c * sx, k + 1, c * sz)], UndergroundFace.PosY, UndergroundFace.NegY));
        }

        // A side branch or two off the main axis where the budget and the burial allow.
        for (int branch = 0; branch < MostLateralBranches && cellsList.Count < coarseness.MaxBoxesPerSystem; branch++)
        {
            if (Unit(systemSeed, (ulong)(50 + branch)) >= LateralBranchChance) continue;
            int k = (int)Math.Floor(Unit(systemSeed, (ulong)(60 + branch)) * levels);
            int c = first[k] + (int)Math.Floor(Unit(systemSeed, (ulong)(70 + branch)) * (last[k] - first[k] + 1));
            int side = Unit(systemSeed, (ulong)(80 + branch)) < 0.5 ? -1 : 1;
            int gx = (c * sx) + (sz * side), gz = (c * sz) + (sx * side);
            if (indexOf.ContainsKey((gx, k, gz)) || !Usable(gx, gz)) continue;
            (double min, _, _) = Footprint(gx, gz, 0, 0);
            if (min < LevelY(k) + by + BoxCoverMetres || BreaksWall(gx, gz, LevelY(k) + by)) continue;
            var step = Neighbours.First(n => n.Dx == sz * side && n.Dz == sx * side);
            int from = indexOf[(c * sx, k, c * sz)];
            rawEdges.Add((from, Add(gx, k, gz), step.OutFace, step.InFace));
        }

        int count = cellsList.Count;

        // A level whose mouth comes out on a canyon's wall is moved forward along the axis until its front face meets the wall
        // (#11249 R11249-1): as far as each of its boxes stays buried and clear of the wall, and its shafts still reach the
        // levels above and below. Its face then opens on the cliff through no more than the face's cover. Only such levels
        // move; every other level keeps the lattice.
        double[] levelShift = new double[levels];
        float[] levelPortV = new float[levels];
        Array.Fill(levelPortV, by - MouthPortBelowTop);
        double PortU(int k) => PortHorizontalMarginMetres + (Unit(Mix(systemSeed, (ulong)(0x500 + k)), 1) * ((alongX ? bz : bx) - (2f * PortHorizontalMarginMetres)));
        bool KeepsMouth(int k) => metSlope[k] && (k == 0 || Unit(systemSeed, (ulong)(90 + k)) < SideMouthKeepChance);
        if (cut is not null)
        {
            for (int k = levels - 1; k >= 0; k--)
            {
                if (!KeepsMouth(k) || k == 0 && reachesBase) continue;
                double fx = origin0X + (last[k] * sx * bx) + (sx > 0 ? bx : sx < 0 ? 0 : PortU(k));
                double fz = origin0Z + (last[k] * sz * bz) + (sz > 0 ? bz : sz < 0 ? 0 : PortU(k));
                (float reach, double wx, double wz, _, _) = Tendril(ground, fx, fz, sx, sz, LevelY(k) + by - MouthPortBelowTop, MaxTendrilMetres);
                if (reach <= CliffTendrilMetres || reach > MaxTendrilMetres || cut.At(wx, wz) is not CanyonInfluence wall || wall.Distance > CanyonProfile.WallEnd(wall)) continue;
                int[] members = [.. Enumerable.Range(0, count).Where(i => cellsList[i].GY == k)];
                bool Holds(double shift)
                {
                    foreach (int i in members)
                    {
                        double ox = origin0X + (cellsList[i].GX * bx) + (sx * shift), oz = origin0Z + (cellsList[i].GZ * bz) + (sz * shift);
                        (double min, _, double front) = FootprintAt(ox, oz, sx, sz);
                        double topY = LevelY(k) + by;
                        if (min < topY + BoxCoverMetres || front < topY + FaceCoverMetres || BreaksWallAt(ox, oz, topY)) return false;
                    }

                    return (k + 1 >= levels || Math.Abs(shift - levelShift[k + 1]) <= MostShaftOffsetMetres)
                        && (k == 0 || Math.Abs(shift - levelShift[k - 1]) <= MostShaftOffsetMetres);
                }

                // Of the places the level may stand, the face and the port height on it whose opening is shortest: a port in the
                // cliff band just below the face's cover opens straight onto the air, where a bench between them would not.
                double bestShift = 0, bestV = by - MouthPortBelowTop, shortest = reach;
                for (double shift = 0; shift < reach && (shift == 0 || Holds(shift)); shift += WallStepMetres)
                {
                    double sfx = fx + (sx * shift), sfz = fz + (sz * shift);
                    for (float v = by - PortVerticalMarginMetres; v >= PortVerticalMarginMetres; v -= (float)WallStepMetres)
                    {
                        float opening = Tendril(ground, sfx, sfz, sx, sz, LevelY(k) + v, MaxTendrilMetres).Metres;
                        if (opening < shortest - 0.5f)
                        {
                            (bestShift, bestV, shortest) = (shift, v, opening);
                        }
                    }
                }

                levelShift[k] = bestShift;
                levelPortV[k] = (float)bestV;
            }
        }

        double OriginXOf(int i) => origin0X + (cellsList[i].GX * bx) + (sx * levelShift[cellsList[i].GY]);
        double OriginZOf(int i) => origin0Z + (cellsList[i].GZ * bz) + (sz * levelShift[cellsList[i].GY]);
        UndergroundStyle style = StyleFor(anchorSample, reachesBase);
        // A stream that sinks into the system runs through it whatever the climate (#11330), unless the cold holds it as ice.
        if (site.AtSink && style != UndergroundStyle.Ice) style = UndergroundStyle.ActiveRiver;
        double[] boxGround = new double[count];
        double[] boxGroundMin = new double[count];
        float[] boxOriginY = new float[count];
        float[] boxDepth = new float[count];
        float[] boxWaterLocalY = new float[count];
        ulong[] boxSeeds = new ulong[count];
        float worldWater = style == UndergroundStyle.ActiveRiver
            ? (float)baseY + 1f
            : level0Y + (by * DrainedTableShare);
        for (int i = 0; i < count; i++)
        {
            (int gx, int gy, int gz) = cellsList[i];
            (double min, double centre, _) = levelShift[gy] == 0 ? Footprint(gx, gz, 0, 0) : FootprintAt(OriginXOf(i), OriginZOf(i), 0, 0);
            boxGround[i] = centre;
            boxGroundMin[i] = min;
            boxOriginY[i] = LevelY(gy);
            boxDepth[i] = (float)Math.Max(0.0, centre - (boxOriginY[i] + (by * 0.5)));
            float least = style is UndergroundStyle.Relict or UndergroundStyle.Hypogene ? DrainedTableMinRatio : WaterTableMinRatio;
            float localWaterY = Math.Clamp(worldWater - boxOriginY[i], by * least, by * WaterTableMaxRatio);
            boxWaterLocalY[i] = MathF.Round(localWaterY, 1);
            boxSeeds[i] = Mix(systemSeed, (ulong)(0x100 + i));
        }

        // Links with exact matching world coordinates strictly inside both boxes.
        List<UndergroundLink> links = new(rawEdges.Count);
        for (int e = 0; e < rawEdges.Count; e++)
        {
            var edge = rawEdges[e];
            ulong edgeSeed = Mix(systemSeed ^ LinkSalt, (ulong)(edge.From * 64 + edge.To));
            double fromOriginX = OriginXOf(edge.From);
            double fromOriginZ = OriginZOf(edge.From);
            float waterWorldY = MathF.Round((boxOriginY[edge.From] + boxWaterLocalY[edge.From] + boxOriginY[edge.To] + boxWaterLocalY[edge.To]) * 0.5f, 1);

            if (edge.OutFace is UndergroundFace.PosY)
            {
                // Inside both boxes' footprints: a level moved up to a wall overlaps the one above by less than a whole box.
                float dx = (float)(OriginXOf(edge.To) - fromOriginX), dz = (float)(OriginZOf(edge.To) - fromOriginZ);
                float ux0 = PortHorizontalMarginMetres + MathF.Max(0f, dx), ux1 = bx - PortHorizontalMarginMetres + MathF.Min(0f, dx);
                float vz0 = PortHorizontalMarginMetres + MathF.Max(0f, dz), vz1 = bz - PortHorizontalMarginMetres + MathF.Min(0f, dz);
                float u = MathF.Round(ux0 + ((float)Unit(edgeSeed, 1) * (ux1 - ux0)), 1);
                float v = MathF.Round(vz0 + ((float)Unit(edgeSeed, 2) * (vz1 - vz0)), 1);
                float radius = MathF.Round(ShaftRadiusMin + ((float)Unit(edgeSeed, 3) * (ShaftRadiusMax - ShaftRadiusMin)), 2);
                links.Add(new UndergroundLink(edge.From, edge.To, edge.OutFace, edge.InFace, u, v,
                    (float)(fromOriginX + u), boxOriginY[edge.From] + by, (float)(fromOriginZ + v), radius, waterWorldY, UndergroundLinkKind.Shaft, edgeSeed));
                continue;
            }

            float lowWorldY = boxOriginY[edge.From] + PortVerticalMarginMetres;
            float highWorldY = boxOriginY[edge.From] + by - PortVerticalMarginMetres;
            bool xFace = edge.OutFace is UndergroundFace.PosX or UndergroundFace.NegX;
            float faceSpan = xFace ? bz : bx;
            float fu = MathF.Round(PortHorizontalMarginMetres + ((float)Unit(edgeSeed, 1) * MathF.Max(4f, faceSpan - (2f * PortHorizontalMarginMetres))), 1);
            float worldY = MathF.Round(lowWorldY + ((float)Unit(edgeSeed, 2) * (highWorldY - lowWorldY)), 1);
            float faceV = MathF.Round(worldY - boxOriginY[edge.From], 1);
            float worldX = edge.OutFace switch
            {
                UndergroundFace.PosX => (float)(fromOriginX + bx),
                UndergroundFace.NegX => (float)fromOriginX,
                _ => (float)(fromOriginX + fu),
            };
            float worldZ = edge.OutFace switch
            {
                UndergroundFace.PosZ => (float)(fromOriginZ + bz),
                UndergroundFace.NegZ => (float)fromOriginZ,
                _ => (float)(fromOriginZ + fu),
            };
            float portRadius = MathF.Round(MinPortRadiusMetres + ((float)Unit(edgeSeed, 3) * (MaxPortRadiusMetres - MinPortRadiusMetres)), 2);
            UndergroundLinkKind kind = style is UndergroundStyle.ActiveRiver && worldY < waterWorldY - 1.5f
                ? UndergroundLinkKind.WetSump
                : style is UndergroundStyle.ActiveRiver && worldY < waterWorldY + 3.0f
                    ? UndergroundLinkKind.StreamTube
                    : Unit(edgeSeed, 4) < 0.22
                        ? UndergroundLinkKind.TallRift
                        : UndergroundLinkKind.DryPassage;
            links.Add(new UndergroundLink(edge.From, edge.To, edge.OutFace, edge.InFace, fu, faceV, worldX, worldY, worldZ, portRadius, waterWorldY, kind, edgeSeed));
        }

        // Mouths: where a level met the slope, a tendril from its last box's valley face to the hillside (the lowest level's is
        // the resurgence); a face that meets a cliff opens directly. A sinkhole on the top box where chance has one or no level
        // reached the slope.
        List<UndergroundMouth> mouths = [];
        for (int k = 0; k < levels; k++)
        {
            if (!metSlope[k]) continue;
            if (k > 0 && Unit(systemSeed, (ulong)(90 + k)) >= SideMouthKeepChance) continue;
            int box = indexOf[(last[k] * sx, k, last[k] * sz)];
            // Only the level at the base level carries the system's water out: a resurgence.
            bool resurgence = k == 0 && reachesBase;
            double ox = OriginXOf(box), oz = OriginZOf(box);
            ulong ms = Mix(systemSeed, (ulong)(0x500 + k));
            float faceSpan = alongX ? bz : bx;
            float u = MathF.Round(PortHorizontalMarginMetres + ((float)Unit(ms, 1) * (faceSpan - (2f * PortHorizontalMarginMetres))), 1);
            float v = resurgence ? MathF.Round(Math.Clamp((float)baseY - boxOriginY[box] + 2f, PortVerticalMarginMetres, by - MouthPortBelowTop), 1) : levelPortV[k];
            float portY = boxOriginY[box] + v;
            double faceX = sx > 0 ? ox + bx : sx < 0 ? ox : ox + u;
            double faceZ = sz > 0 ? oz + bz : sz < 0 ? oz : oz + u;
            float most = resurgence ? MaxResurgenceTendrilMetres : MaxTendrilMetres;
            (float tendril, double outX, double outZ, double outY, float slope) = Tendril(ground, faceX, faceZ, sx, sz, portY, most);
            if (tendril > most) continue;
            // A tendril that comes out on a canyon's wall is a cliff mouth (#11249): an opening in the cliff, as is one through a
            // few metres of any cliff. A resurgence stays the spring at the wall's foot.
            CanyonInfluence? wallAt = cut?.At(outX, outZ);
            bool onWall = wallAt is CanyonInfluence wall && wall.Distance <= CanyonProfile.WallEnd(wall) && SlopeAt(ground, outX, outZ) >= CliffSlope;
            UndergroundMouthKind kind = resurgence ? UndergroundMouthKind.Resurgence
                : (tendril <= CliffTendrilMetres && slope >= CliffSlope) || onWall ? UndergroundMouthKind.Cliff
                : UndergroundMouthKind.Hillside;
            mouths.Add(new UndergroundMouth(box, forward, u, v, portY, Math.Round(outX, 1), Math.Round(outY, 1), Math.Round(outZ, 1),
                MathF.Round(tendril, 1), MathF.Round(slope, 2), k, kind) { Canyon = kind == UndergroundMouthKind.Cliff && onWall ? wallAt!.Value.Canyon : -1 });
        }

        // A level with no mouth looks to its boxes' other faces (#11330; Patch, 2026-12-02: more side mouths): from each face
        // with no box of the level behind it, a passage out at the mouths' height, level or climbing no steeper than a trunk
        // does, to where the ground comes down to meet it within a hillside tendril's reach. The shortest on the level is its
        // mouth, a hillside's or a cliff's; it carries no water out, so it is never the resurgence.
        for (int k = 0; k < levels; k++)
        {
            if (mouths.Any(m => m.Level == k) || Unit(systemSeed, (ulong)(0x5A0 + k)) >= SideMouthKeepChance) continue;
            UndergroundMouth? best = null;
            for (int i = 0; i < count; i++)
            {
                if (cellsList[i].GY != k) continue;
                foreach ((int dx, int dz, UndergroundFace face, _) in Neighbours)
                {
                    if (indexOf.ContainsKey((cellsList[i].GX + dx, k, cellsList[i].GZ + dz))) continue;
                    double ox = OriginXOf(i), oz = OriginZOf(i);
                    float span = dx != 0 ? bz : bx;
                    float u = MathF.Round(PortHorizontalMarginMetres + ((float)Unit(Mix(boxSeeds[i], (ulong)(0x5B0 + (int)face)), 1) * (span - (2f * PortHorizontalMarginMetres))), 1);
                    float v = by - MouthPortBelowTop, portY = boxOriginY[i] + v;
                    double faceX = dx > 0 ? ox + bx : dx < 0 ? ox : ox + u;
                    double faceZ = dz > 0 ? oz + bz : dz < 0 ? oz : oz + u;
                    (float run, double outX, double outZ, double outY, float slope) = Tendril(ground, faceX, faceZ, dx, dz, portY, MaxTendrilMetres, SideMouthGrade);
                    if (run > MaxTendrilMetres || (best is not null && best.TendrilMetres <= run)) continue;
                    // Clear of the system's other boxes: the passage climbs past the levels above it.
                    double lowX = Math.Min(faceX, outX) - SideMouthClearMetres, highX = Math.Max(faceX, outX) + SideMouthClearMetres;
                    double lowZ = Math.Min(faceZ, outZ) - SideMouthClearMetres, highZ = Math.Max(faceZ, outZ) + SideMouthClearMetres;
                    double lowY = Math.Min(portY, outY) - SideMouthClearMetres, highY = Math.Max(portY, outY) + SideMouthClearMetres;
                    bool crosses = false;
                    for (int j = 0; j < count && !crosses; j++)
                    {
                        crosses = j != i && OriginXOf(j) < highX && OriginXOf(j) + bx > lowX && OriginZOf(j) < highZ && OriginZOf(j) + bz > lowZ
                            && boxOriginY[j] < highY && boxOriginY[j] + by > lowY;
                    }

                    if (crosses) continue;
                    CanyonInfluence? wallAt = cut?.At(outX, outZ);
                    bool onWall = wallAt is CanyonInfluence wall && wall.Distance <= CanyonProfile.WallEnd(wall) && SlopeAt(ground, outX, outZ) >= CliffSlope;
                    UndergroundMouthKind kind = (run <= CliffTendrilMetres && slope >= CliffSlope) || onWall ? UndergroundMouthKind.Cliff : UndergroundMouthKind.Hillside;
                    best = new UndergroundMouth(i, face, u, v, portY, Math.Round(outX, 1), Math.Round(outY, 1), Math.Round(outZ, 1),
                        MathF.Round(run, 1), MathF.Round(slope, 2), k, kind) { Canyon = kind == UndergroundMouthKind.Cliff && onWall ? wallAt!.Value.Canyon : -1 };
                }
            }

            if (best is not null) mouths.Add(best);
        }

        if (mouths.Count == 0 || site.AtSink || Unit(systemSeed, 30) < SinkholeChance)
        {
            int topBox = indexOf[(first[top] * sx, top, first[top] * sz)];
            ulong ms = Mix(systemSeed, 0x5FFUL);
            float u = MathF.Round(PortHorizontalMarginMetres + ((float)Unit(ms, 1) * (bx - (2f * PortHorizontalMarginMetres))), 1);
            float v = MathF.Round(PortHorizontalMarginMetres + ((float)Unit(ms, 2) * (bz - (2f * PortHorizontalMarginMetres))), 1);
            // A system seated at a sink has its sinkhole there (#11330): the stream runs into it. The site is the sink and the
            // top box is centred on the site, so the sink lies over the box unless its level moved to a canyon's wall.
            if (site.AtSink)
            {
                u = MathF.Round((float)Math.Clamp(site.X - OriginXOf(topBox), PortHorizontalMarginMetres, bx - PortHorizontalMarginMetres), 1);
                v = MathF.Round((float)Math.Clamp(site.Z - OriginZOf(topBox), PortHorizontalMarginMetres, bz - PortHorizontalMarginMetres), 1);
            }

            double wx = OriginXOf(topBox) + u, wz = OriginZOf(topBox) + v;
            double g = ground(wx, wz);
            float topY = boxOriginY[topBox] + by;
            mouths.Add(new UndergroundMouth(topBox, UndergroundFace.PosY, u, v, topY, Math.Round(wx, 1), Math.Round(g, 1), Math.Round(wz, 1),
                MathF.Round((float)(g - topY), 1), (float)Math.Round(SlopeAt(ground, wx, wz), 2), levels - 1, UndergroundMouthKind.Sinkhole) { Sink = site.Sink });
        }

        // The spring (#11330): a system that reaches its base level and still runs gives its water back to the surface there.
        // Where the lowest level comes out itself, that mouth is the spring; else it rises on the bank of the river the base
        // level was read from, on the system's side, or on the low ground where no mapped river runs. Under a lake or the
        // sea it rises unseen.
        UndergroundSpring? spring = null;
        if (reachesBase && style == UndergroundStyle.ActiveRiver)
        {
            UndergroundSpringKind springKind = canyonBase ? UndergroundSpringKind.CanyonFloor : baseReach >= 0 ? UndergroundSpringKind.RiverBank : UndergroundSpringKind.Ground;
            int walkIn = mouths.FindIndex(m => m.Kind == UndergroundMouthKind.Resurgence);
            if (walkIn >= 0)
            {
                spring = new UndergroundSpring(mouths[walkIn].WorldX, mouths[walkIn].WorldY, mouths[walkIn].WorldZ, springKind, baseReach, walkIn);
            }
            else if (baseReach >= 0 && water?.RunningWaterNear?.Invoke(baseReach, baseX, baseZ) is RiverChannelPoint channel)
            {
                // Where the base level's river has itself sunk, this is its rising downstream: the water comes back there.
                // Across the channel from its centreline, on the side the system lies.
                spring = BankSpring(continent, ground, water, channel, site.X, site.Z, springKind);
            }
            else if (!baseStanding && baseReach < 0)
            {
                spring = new UndergroundSpring(Math.Round(baseX, 1), Math.Round(baseY, 1), Math.Round(baseZ, 1), springKind, -1, -1);
            }
        }

        // Big-space markers (lakes, fog spaces, ruins inside natural caves, great halls).
        List<UndergroundBigSpace> bigSpaces = [];
        for (int i = 0; i < count; i++)
        {
            ulong s = Mix(boxSeeds[i], 0xB165UL);
            float lx = MathF.Round((bx * 0.28f) + ((float)Unit(s, 1) * bx * 0.44f), 1);
            float lz = MathF.Round((bz * 0.28f) + ((float)Unit(s, 2) * bz * 0.44f), 1);
            bool wet = style == UndergroundStyle.ActiveRiver;
            if (wet && Unit(s, 3) < LakeChanceBase * (0.6 + anchorSample.Moisture))
            {
                float ly = MathF.Round(Math.Clamp(boxWaterLocalY[i] + 1.5f, 6f, by - 10f), 1);
                bigSpaces.Add(new UndergroundBigSpace(i, UndergroundBigSpaceKind.UndergroundLake, lx, ly, lz, MathF.Round(8f + ((float)Unit(s, 4) * 10f), 1)));
            }
            else if (boxDepth[i] >= ShallowBandLimit && Unit(s, 5) < FogSpaceChanceBase)
            {
                float ly = MathF.Round((by * 0.35f) + ((float)Unit(s, 6) * by * 0.25f), 1);
                bigSpaces.Add(new UndergroundBigSpace(i, UndergroundBigSpaceKind.FogSpace, lx, ly, lz, MathF.Round(9f + ((float)Unit(s, 7) * 9f), 1)));
            }
            else if (Unit(s, 8) < RuinChanceBase)
            {
                float ly = MathF.Round(Math.Clamp(boxWaterLocalY[i] + 6f, 10f, by - 10f), 1);
                bigSpaces.Add(new UndergroundBigSpace(i, UndergroundBigSpaceKind.CaveRuin, lx, ly, lz, MathF.Round(7f + ((float)Unit(s, 9) * 6f), 1)));
            }
            else if (count >= 2 && (site.Solubility >= HighKarstThreshold || style == UndergroundStyle.Relict) && Unit(s, 10) < GreatHallChanceBase)
            {
                bigSpaces.Add(new UndergroundBigSpace(i, UndergroundBigSpaceKind.GreatHall, lx, MathF.Round(by * 0.5f, 1), lz, MathF.Round(12f + ((float)Unit(s, 11) * 10f), 1)));
            }
        }

        // Final boxes (with upfront rooms and conduits).
        List<UndergroundBox> boxes = new(count);
        float maxDepth = 0f;
        for (int i = 0; i < count; i++)
        {
            double ox = OriginXOf(i);
            double oz = OriginZOf(i);
            maxDepth = MathF.Max(maxDepth, (float)(boxGround[i] - boxOriginY[i]));
            (IReadOnlyList<UndergroundRoom> rooms, IReadOnlyList<UndergroundConduit> conduits) =
                coarseness.SubChambersPerBox > 0
                    ? BuildBoxInterior(i, bx, by, bz, boxWaterLocalY[i], boxSeeds[i], coarseness.SubChambersPerBox, mouths, bigSpaces)
                    : (Array.Empty<UndergroundRoom>(), Array.Empty<UndergroundConduit>());
            boxes.Add(new UndergroundBox(
                i, cellsList[i].GX, cellsList[i].GY, cellsList[i].GZ,
                ox, boxOriginY[i], oz,
                coarseness.BoxChunksX, coarseness.BoxChunksY, coarseness.BoxChunksZ,
                (float)Math.Round(boxGround[i], 1),
                (float)Math.Round(boxGroundMin[i], 1),
                (float)Math.Round(boxDepth[i], 1),
                boxWaterLocalY[i],
                ClassifyDepthBand(boxDepth[i]),
                boxSeeds[i],
                rooms,
                conduits));
        }

        // The ground along the main axis from a box behind the anchor to beyond the farthest box and its tendrils.
        float axisLength = alongX ? bx : bz;
        float start = -(axisLength * 0.5f) - SectionMarginMetres;
        float end = ((last.Take(levels).Max() + 0.5f) * axisLength) + SectionMarginMetres;
        List<float> profile = [];
        for (float s = start; s <= end; s += SectionStepMetres)
        {
            double px = site.X + (sx * s), pz = site.Z + (sz * s);
            profile.Add((float)Math.Round(continent.Contains(px, pz) ? ground(px, pz) : GenerationConstants.WaterLevel, 1));
        }

        // The anchor box is centred on the site to within the metre snap, so the section's metres count from the site.
        return new UndergroundSystem(
            id, tileX, tileZ, systemSeed,
            Math.Round(site.X, 1), Math.Round(site.Z, 1),
            (float)Math.Round(Footprint(0, 0, 0, 0).Centre, 1),
            site.Biome,
            (float)Math.Round(hardness, 3),
            (float)Math.Round(site.Solubility, 3),
            (float)Math.Round(discharge, 2),
            (float)Math.Round(anchorSample.Temperature, 3),
            (float)Math.Round(anchorSample.Moisture, 3),
            (float)Math.Round(maxDepth, 1),
            boxes,
            links,
            mouths,
            bigSpaces)
        {
            Style = style,
            CanyonBase = canyonBase,
            BaseLevelY = (float)Math.Round(baseY, 1),
            BaseReach = baseReach,
            BaseX = Math.Round(baseX, 1),
            BaseZ = Math.Round(baseZ, 1),
            BaseStandingWater = baseStanding,
            Spring = spring,
            ReliefMetres = (float)Math.Round(Math.Max(0.0, g0 - baseY), 1),
            Levels = levels,
            ReachesBaseLevel = reachesBase,
            Section = new UndergroundSection(forward, start, SectionStepMetres, profile),
        };
    }

    /// <summary>
    /// From a point on a box face, along the face's outward axis at a port's height: how far until the ground stands below the
    /// port (with headroom) - the tendril - where it comes out, and the mean slope the ground fell over it.
    /// </summary>
    /// <param name="grade">How steeply the passage may climb from the port to the ground (#11330): 0 for a level one, which comes out only where the ground stands below the port.</param>
    private static (float Metres, double X, double Z, double Y, float Slope) Tendril(Func<double, double, double> ground, double faceX, double faceZ, int sx, int sz, float portY, float most,
        float grade = 0f)
    {
        double atFace = ground(faceX, faceZ);
        for (float s = 0f; s <= most + TendrilStepMetres; s += TendrilStepMetres)
        {
            double px = faceX + (sx * s), pz = faceZ + (sz * s);
            double g = ground(px, pz);
            if (g <= portY + MouthHeadroomMetres || g + MouthStartAboveGround - portY <= s * grade)
            {
                float slope = (float)((atFace - g) / Math.Max(TendrilStepMetres, s));
                return (s, px, pz, g, slope);
            }
        }

        return (float.MaxValue, faceX, faceZ, atFace, 0f);
    }

    private static double SlopeAt(Func<double, double, double> ground, double x, double z)
    {
        const double probe = 8.0;
        double hx = ground(x + probe, z) - ground(x - probe, z);
        double hz = ground(x, z + probe) - ground(x, z - probe);
        return Math.Sqrt((hx * hx) + (hz * hz)) / (2.0 * probe);
    }

    private static (IReadOnlyList<UndergroundRoom> Rooms, IReadOnlyList<UndergroundConduit> Conduits) BuildBoxInterior(
        int boxIndex,
        int bx,
        int by,
        int bz,
        float waterLocalY,
        ulong boxSeed,
        int roomCount,
        IReadOnlyList<UndergroundMouth> mouths,
        IReadOnlyList<UndergroundBigSpace> bigSpaces)
    {
        List<UndergroundRoom> rooms = new(roomCount);
        List<UndergroundConduit> conduits = [];
        ulong seed = boxSeed ^ DetailSalt;

        // First room anchors at the box's mouth or first big space if present, else a chamber.
        UndergroundMouth? mouth = mouths.FirstOrDefault(m => m.BoxIndex == boxIndex);
        UndergroundBigSpace? big = bigSpaces.FirstOrDefault(b => b.BoxIndex == boxIndex);

        for (int r = 0; r < roomCount; r++)
        {
            ulong rs = Mix(seed, (ulong)(r + 1));
            float x, y, z, rx, ry, rz;
            UndergroundRoomKind kind;
            if (r == 0 && mouth is not null)
            {
                kind = UndergroundRoomKind.Shaft;
                (x, y, z) = mouth.Face switch
                {
                    UndergroundFace.PosY => (mouth.PortU, by * 0.72f, mouth.PortV),
                    UndergroundFace.PosX => (bx - 8f, mouth.PortV, mouth.PortU),
                    UndergroundFace.NegX => (8f, mouth.PortV, mouth.PortU),
                    UndergroundFace.PosZ => (mouth.PortU, mouth.PortV, bz - 8f),
                    _ => (mouth.PortU, mouth.PortV, 8f),
                };
                y = MathF.Round(y, 1);
                rx = 4.5f; ry = 5.5f; rz = 4.5f;
            }
            else if (r == 1 && big is not null)
            {
                kind = big.Kind == UndergroundBigSpaceKind.GreatHall ? UndergroundRoomKind.Hall
                    : big.Kind == UndergroundBigSpaceKind.UndergroundLake ? UndergroundRoomKind.Pool
                    : UndergroundRoomKind.Chamber;
                x = big.LocalX;
                y = big.LocalY;
                z = big.LocalZ;
                rx = big.RadiusMetres;
                ry = MathF.Round(Math.Clamp(big.RadiusMetres * 0.55f, 4f, by * 0.35f), 1);
                rz = big.RadiusMetres;
            }
            else
            {
                x = MathF.Round(12f + ((float)Unit(rs, 1) * MathF.Max(8f, bx - 24f)), 1);
                z = MathF.Round(12f + ((float)Unit(rs, 2) * MathF.Max(8f, bz - 24f)), 1);
                y = MathF.Round(10f + ((float)Unit(rs, 3) * MathF.Max(8f, by - 22f)), 1);
                double roleRoll = Unit(rs, 4);
                kind = y <= waterLocalY + 2f ? UndergroundRoomKind.Pool
                    : roleRoll < 0.35 ? UndergroundRoomKind.Chamber
                    : roleRoll < 0.70 ? UndergroundRoomKind.Junction
                    : UndergroundRoomKind.Pocket;
                rx = MathF.Round(3.5f + ((float)Unit(rs, 5) * 5.5f), 1);
                ry = MathF.Round(2.6f + ((float)Unit(rs, 6) * 3.8f), 1);
                rz = MathF.Round(3.5f + ((float)Unit(rs, 7) * 5.5f), 1);
            }

            rooms.Add(new UndergroundRoom(r, kind, x, y, z, rx, ry, rz, waterLocalY));
        }

        // Connect rooms via Prim's MST so the interior graph is fully connected.
        bool[] inTree = new bool[rooms.Count];
        inTree[0] = true;
        for (int added = 1; added < rooms.Count; added++)
        {
            int bestA = 0, bestB = 0;
            float bestDistSq = float.MaxValue;
            for (int a = 0; a < rooms.Count; a++)
            {
                if (!inTree[a]) continue;
                for (int b = 0; b < rooms.Count; b++)
                {
                    if (inTree[b]) continue;
                    float d2 = Vector3.DistanceSquared(new Vector3(rooms[a].X, rooms[a].Y, rooms[a].Z), new Vector3(rooms[b].X, rooms[b].Y, rooms[b].Z));
                    if (d2 < bestDistSq)
                    {
                        bestDistSq = d2;
                        bestA = a;
                        bestB = b;
                    }
                }
            }

            inTree[bestB] = true;
            float radius = MathF.Round(1.4f + ((float)Unit(Mix(seed, (ulong)(100 + added)), 1) * 1.4f), 2);
            conduits.Add(new UndergroundConduit(bestA, bestB, radius, waterLocalY, IsLoop: false));
        }

        // At finer/detailed levels (4+ rooms), add 1-2 anastomosing karst loop passages.
        if (rooms.Count >= 4)
        {
            int loops = rooms.Count >= 6 ? 2 : 1;
            for (int l = 0; l < loops; l++)
            {
                int a = (int)(Mix(seed, (ulong)(200 + l)) % (ulong)rooms.Count);
                int b = (a + 2 + l) % rooms.Count;
                if (a != b && !conduits.Any(c => (c.FromRoom == a && c.ToRoom == b) || (c.FromRoom == b && c.ToRoom == a)))
                {
                    float radius = MathF.Round(1.1f + ((float)Unit(Mix(seed, (ulong)(300 + l)), 1) * 1.1f), 2);
                    conduits.Add(new UndergroundConduit(a, b, radius, waterLocalY, IsLoop: true));
                }
            }
        }

        return (rooms, conduits);
    }

    private static UndergroundDepthBand ClassifyDepthBand(double depthMetres) =>
        depthMetres < ShallowBandLimit ? UndergroundDepthBand.Shallow
        : depthMetres < MidBandLimit ? UndergroundDepthBand.Mid
        : UndergroundDepthBand.Deep;

    /// <summary>Whether a system's discharge is a river's (for census and resurgence labelling).</summary>
    internal static bool HighDischarge(UndergroundSystem s) => s.Discharge >= HighDischargeThreshold;

    private static ulong Mix(ulong a, ulong b)
    {
        ulong x = a ^ (b * 0x9E3779B97F4A7C15UL);
        x ^= x >> 30;
        x *= 0xBF58476D1CE4E5B9UL;
        x ^= x >> 27;
        x *= 0x94D049BB133111EBUL;
        return x ^ (x >> 31);
    }

    private static double Unit(ulong seed, ulong stream) => TerrainRecipe.HashUnit(Mix(seed, stream));

    private static ulong HashString(string text)
    {
        ulong h = 0xCBF29CE484222325UL;
        foreach (char c in text)
        {
            h ^= c;
            h *= 0x100000001B3UL;
        }
        return h;
    }
}

/// <summary>A site chosen to hold a system (#11219): its id, tile, seed and rank, from a tile's skeleton.</summary>
internal sealed record UndergroundSite(string Id, int TileX, int TileZ, ulong Seed, UndergroundPlan.Candidate Candidate, bool FromFloor)
{
    internal double X => Candidate.X;
    internal double Z => Candidate.Z;
}

/// <summary>
/// The cave a sink's stream runs into (R11330-1): the system, and the passage that takes it there, or no passage where the
/// system is seated at the sink and takes it by its own sinkhole.
/// </summary>
internal sealed record SinkConnection(string SystemId, UndergroundMouth? Passage);

/// <summary>A region tile's sites, decided on the continent's smooth ground (#11219), and its optional field grid.</summary>
internal sealed record UndergroundSkeleton(int TileX, int TileZ, string CoarsenessName, IReadOnlyList<UndergroundSite> Sites, UndergroundTileGrid? FieldGrid);

/// <summary>
/// The underground plan built on demand (#11219), as the region tiles are: a tile's skeleton is cheap (the continent's smooth
/// ground) and kept; a system's geometry is built only when asked for, on the caller's ground, and cut back against its
/// higher-ranked neighbours' uncut geometry, so building one system needs only the ground about it and its neighbours, never
/// a whole tile and its ring. Deterministic: the same system whatever is asked first. Safe to share across threads.
/// </summary>
internal sealed class UndergroundPlanner
{
    private readonly WorldMap continent;
    private readonly FrontierBound? bound;
    private readonly Func<double, double, double> ground;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int X, int Z), Lazy<UndergroundSkeleton>> skeletons = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<UndergroundSystem>> uncut = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<(UndergroundSystem? System, bool Cut)>> built = new();

    /// <param name="waterAt">The walked world's water (#11330), read when a system is first built; null plans from the ground alone.</param>
    internal UndergroundPlanner(WorldMap continent, UndergroundCoarseness coarseness, Func<double, double, double>? groundAt = null, Func<MapCanyons>? canyonsAt = null,
        Func<UndergroundWater>? waterAt = null)
    {
        water = waterAt is null ? null : new Lazy<UndergroundWater>(waterAt, LazyThreadSafetyMode.ExecutionAndPublication);
        sinkSeats = water is null ? null : new Lazy<(IReadOnlyList<RiverChannelPoint> Sinks, bool[] Seated)>(() =>
        {
            IReadOnlyList<RiverChannelPoint> sinks = water.Value.Sinks?.Invoke() ?? [];
            double[] rank = [.. sinks.Select(sink => UndergroundPlan.SinkRank(UndergroundPlan.SolubilityAt(continent, sink.X, sink.Z), UndergroundPlan.ReliefAt(continent, sink.X, sink.Z)))];
            return (sinks, UndergroundPlan.SeatSinks(sinks, rank, coarseness.MinSystemSeparationMetres));
        }, LazyThreadSafetyMode.ExecutionAndPublication);
        this.continent = continent ?? throw new ArgumentNullException(nameof(continent));
        Coarseness = coarseness ?? throw new ArgumentNullException(nameof(coarseness));
        ground = groundAt ?? ((x, z) => continent.Broad(x, z).Elevation);
        bound = FrontierBound.For(continent);
        canyons = canyonsAt is null ? null : new Lazy<MapCanyons>(canyonsAt, LazyThreadSafetyMode.ExecutionAndPublication);
        drainPlan = new Lazy<DeepDrainPlan?>(() => water?.Value.Drainage is Func<MapDrainage> drainage
            ? DeepDrainPlan.Build(continent, drainage(), AllSites(), Coarseness, DeepDrainRecipe.Default)
            : null, LazyThreadSafetyMode.ExecutionAndPublication);
        gates = canyons is null ? null : new Lazy<IReadOnlyList<CanyonGate>>(() => CanyonGates.Of(canyons.Value), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The canyons' gate points (#11249); empty where the world has no canyons.</summary>
    internal IReadOnlyList<CanyonGate> Gates => gates?.Value ?? [];

    /// <summary>
    /// The world's deep drains (#11290), decided once for the whole world on first asking from the drainage and every tile's
    /// skeleton (a few seconds); null where the plan reads no drainage.
    /// </summary>
    internal DeepDrainPlan? Drains => drainPlan.Value;

    /// <summary>The world's deep drains if already decided, never deciding them (the update's readers); else null.</summary>
    internal DeepDrainPlan? DrainsIfBuilt => drainPlan.IsValueCreated ? drainPlan.Value : null;

    private readonly Lazy<DeepDrainPlan?> drainPlan;

    /// <summary>A deep drain's resurgence (#11290) with its look, made once on first asking; null where it rises unseen.</summary>
    internal UndergroundSpring? Resurgence(int drain) =>
        resurgences.GetOrAdd(drain, d => new Lazy<UndergroundSpring?>(() => Drains is DeepDrainPlan plan && water is not null
            ? DeepDrainResurgence.Of(plan, plan.Drains[d], continent, ground, water.Value)
            : null, LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Lazy<UndergroundSpring?>> resurgences = new();

    /// <summary>The deep drains' resurgences whose outlet lies within a square's reach of a point, by drain, in the drains' order.</summary>
    /// <param name="ifBuilt">Only those already made, never making the plan or a resurgence (the update's readers).</param>
    internal IEnumerable<(int Drain, UndergroundSpring Spring)> ResurgencesNear(double x, double z, double radius, bool ifBuilt = false)
    {
        if (ifBuilt && !drainPlan.IsValueCreated) yield break;
        if (Drains is not DeepDrainPlan plan) yield break;
        double reach = radius + DeepDrainResurgence.ReachMetres;
        foreach (DeepDrain drain in plan.Drains)
        {
            if (Math.Abs(drain.OutletX - x) > reach || Math.Abs(drain.OutletZ - z) > reach) continue;
            if (ifBuilt && !(resurgences.TryGetValue(drain.Id, out Lazy<UndergroundSpring?>? made) && made.IsValueCreated)) continue;
            if (Resurgence(drain.Id) is UndergroundSpring spring) yield return (drain.Id, spring);
        }
    }

    /// <summary>
    /// Whether the deep drains are decided and every resurgence within a square's reach of a point is made (#11390); asking
    /// makes nothing.
    /// </summary>
    internal bool ResurgencesBuiltNear(double x, double z, double radius)
    {
        if (!drainPlan.IsValueCreated) return false;
        if (drainPlan.Value is not DeepDrainPlan plan) return true;
        double reach = radius + DeepDrainResurgence.ReachMetres;
        foreach (DeepDrain drain in plan.Drains)
        {
            if (Math.Abs(drain.OutletX - x) > reach || Math.Abs(drain.OutletZ - z) > reach) continue;
            if (!(resurgences.TryGetValue(drain.Id, out Lazy<UndergroundSpring?>? made) && made.IsValueCreated)) return false;
        }

        return true;
    }

    /// <summary>How many resurgences have been asked for so far (#11390).</summary>
    internal int ResurgencesAsked => resurgences.Count;

    /// <summary>Every site of the world's skeletons, tile by tile over the continent.</summary>
    internal IEnumerable<UndergroundSite> AllSites()
    {
        int half = (int)Math.Ceiling((continent.Radius - (MapRegions.TileSpacing * 0.5)) / MapRegions.TileSpacing), side = (half * 2) + 1;
        UndergroundSkeleton[] all = new UndergroundSkeleton[side * side];
        Parallel.For(0, all.Length, i => all[i] = Skeleton((i % side) - half, (i / side) - half));
        return all.SelectMany(s => s.Sites);
    }

    /// <summary>The continent's canyons (#11249), which systems meet; null where the world has none.</summary>
    private readonly Lazy<MapCanyons>? canyons;

    /// <summary>The walked world's water (#11330), which base levels are read from; null where the plan has only the ground.</summary>
    private readonly Lazy<UndergroundWater>? water;

    /// <summary>The walked world's water the plan reads (#11330), or null.</summary>
    internal UndergroundWater? Water => water?.Value;

    /// <summary>
    /// The drainage's sinks and which of them seat a system (R11330-1), decided once for the whole world on first asking; null
    /// where the plan reads no water.
    /// </summary>
    private readonly Lazy<(IReadOnlyList<RiverChannelPoint> Sinks, bool[] Seated)>? sinkSeats;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Lazy<SinkConnection?>> sinkConnections = new();

    /// <summary>Every sink of the walked drainage as the plan holds it (#11330), in the drainage's order; empty where it reads no water.</summary>
    internal IReadOnlyList<RiverChannelPoint> Sinks => sinkSeats?.Value.Sinks ?? [];

    /// <summary>The seated sinks within a rectangle of the world, in the drainage's order.</summary>
    private IEnumerable<RiverChannelPoint> SeatsWithin(double minX, double minZ, double maxX, double maxZ)
    {
        (IReadOnlyList<RiverChannelPoint> sinks, bool[] seated) = sinkSeats!.Value;
        for (int i = 0; i < sinks.Count; i++)
        {
            if (seated[i] && sinks[i].X >= minX && sinks[i].X < maxX && sinks[i].Z >= minZ && sinks[i].Z < maxZ) yield return sinks[i];
        }
    }

    /// <summary>
    /// The cave a sink's stream runs into (R11330-1), so that no stream disappears without one: the system seated at it,
    /// by its sinkhole, where that system stands; else the nearest box within <see cref="UndergroundPlan.SinkPassageReachMetres"/>
    /// of any system, by a passage from the sink to a port on it. Null only where no box lies within reach, which the seating
    /// rules out: a sink left unseated has a seated one within the systems' separation, and a seated system cut away entirely
    /// was cut by a box that lies where its own would have.
    /// </summary>
    internal SinkConnection? ConnectionOf(int sink) =>
        sinkSeats is null || sink < 0 || sink >= sinkSeats.Value.Sinks.Count ? null
        : sinkConnections.GetOrAdd(sink, index => new Lazy<SinkConnection?>(() =>
        {
            RiverChannelPoint at = sinkSeats.Value.Sinks[index];
            List<(double Gap, UndergroundSystem System, UndergroundBox Box)> boxes = [];
            foreach (UndergroundSite site in SitesNear(at.X, at.Z, UndergroundPlan.SinkPassageReachMetres + UndergroundPlan.ReachMetres(Coarseness)).OrderBy(s => s.Id, StringComparer.Ordinal))
            {
                if (Build(site).System is not UndergroundSystem other) continue;
                // Its own seat's system takes it by its sinkhole.
                if (site.Candidate.Sink == index && other.Mouths.Any(m => m.Sink == index)) return new SinkConnection(other.Id, null);
                foreach (UndergroundBox b in other.Boxes)
                {
                    double dx = Math.Max(0, Math.Max(b.OriginX - at.X, at.X - (b.OriginX + (b.ChunksX * 16))));
                    double dz = Math.Max(0, Math.Max(b.OriginZ - at.Z, at.Z - (b.OriginZ + (b.ChunksZ * 16))));
                    double gap = Math.Sqrt((dx * dx) + (dz * dz));
                    if (gap <= UndergroundPlan.SinkPassageReachMetres) boxes.Add((gap, other, b));
                }
            }

            // The nearest box, and of boxes as near the higher: the stream falls the shorter way.
            foreach ((double _, UndergroundSystem other, UndergroundBox box) in boxes.OrderBy(b => b.Gap).ThenByDescending(b => b.Box.OriginY).ThenBy(b => b.System.Id, StringComparer.Ordinal).ThenBy(b => b.Box.Index))
            {
                if (UndergroundPlan.SinkPassage(at, other, box, ground) is UndergroundMouth mouth) return new SinkConnection(other.Id, mouth);
            }

            return null;
        })).Value;

    /// <summary>A system with the passages of the sinks that run into it (R11330-1): each a swallet mouth on one of its boxes.</summary>
    private UndergroundSystem? WithSinks(UndergroundSystem? system)
    {
        if (system is null || sinkSeats is null) return system;
        (IReadOnlyList<RiverChannelPoint> sinks, _) = sinkSeats.Value;
        double near = UndergroundPlan.SinkPassageReachMetres + UndergroundPlan.ReachMetres(Coarseness);
        List<UndergroundMouth>? mouths = null;
        for (int i = 0; i < sinks.Count; i++)
        {
            if (Math.Abs(sinks[i].X - system.AnchorX) > near || Math.Abs(sinks[i].Z - system.AnchorZ) > near) continue;
            if (ConnectionOf(i) is { Passage: UndergroundMouth passage } connection && connection.SystemId == system.Id) (mouths ??= [.. system.Mouths]).Add(passage);
        }

        return mouths is null ? system : system with { Mouths = [.. mouths] };
    }

    /// <summary>The canyons' gate points (#11249), and for each the system and mouth that took it (null for none).</summary>
    private readonly Lazy<IReadOnlyList<CanyonGate>>? gates;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Lazy<(string SystemId, int Mouth)?>> gateWinners = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<UndergroundSystem?>> gated = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<UndergroundSystem?>> networked = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int X, int Z), Lazy<UndergroundNetworkTile>> networks = new();

    /// <summary>A trunk's passage (#11260): its half-height, the tendril's scaled to the trunk's port.</summary>
    internal const float TrunkHalfHeight = UndergroundNetworks.TrunkPortRadius;

    /// <summary>A monumental mouth's port stands this far clear of its box's roof and floor, to take its opening (#11249).</summary>
    private const float GatePortClearMetres = PlannedGateRadius + 2f;

    /// <summary>A monumental entrance's opening, as a port's radius (#11249): 20 m across.</summary>
    internal const float PlannedGateRadius = 10f;

    internal UndergroundCoarseness Coarseness { get; }

    /// <summary>Skeletons and systems built so far (the cost readout).</summary>
    internal (int Skeletons, int Uncut, int Built) Counts => (skeletons.Count, uncut.Count, built.Count);

    internal UndergroundSkeleton Skeleton(int tileX, int tileZ) =>
        skeletons.GetOrAdd((tileX, tileZ), key => new Lazy<UndergroundSkeleton>(() => UndergroundPlan.Skeleton(continent, key.X, key.Z, Coarseness, sinkSeats is null ? null : SeatsWithin))).Value;

    /// <summary>The sites whose anchors lie within a reach of a point, over every tile the reach touches.</summary>
    internal IEnumerable<UndergroundSite> SitesNear(double x, double z, double reach)
    {
        (int x0, int z0) = MapRegions.TileAt(x - reach, z - reach);
        (int x1, int z1) = MapRegions.TileAt(x + reach, z + reach);
        for (int tz = z0; tz <= z1; tz++)
        for (int tx = x0; tx <= x1; tx++)
        {
            foreach (UndergroundSite site in Skeleton(tx, tz).Sites)
            {
                if (((site.X - x) * (site.X - x)) + ((site.Z - z) * (site.Z - z)) <= reach * reach) yield return site;
            }
        }
    }

    /// <summary>The sites near a point whose tiles' skeletons are built already (#11352), without building any.</summary>
    internal IEnumerable<UndergroundSite> SitesNearIfBuilt(double x, double z, double reach)
    {
        (int x0, int z0) = MapRegions.TileAt(x - reach, z - reach);
        (int x1, int z1) = MapRegions.TileAt(x + reach, z + reach);
        for (int tz = z0; tz <= z1; tz++)
        for (int tx = x0; tx <= x1; tx++)
        {
            if (!skeletons.TryGetValue((tx, tz), out Lazy<UndergroundSkeleton>? known) || !known.IsValueCreated) continue;
            foreach (UndergroundSite site in known.Value.Sites)
            {
                if (((site.X - x) * (site.X - x)) + ((site.Z - z) * (site.Z - z)) <= reach * reach) yield return site;
            }
        }
    }

    /// <summary>Whether the skeleton of every tile a reach of a point touches is built already (#11390), without building any.</summary>
    internal bool SkeletonsBuiltNear(double x, double z, double reach)
    {
        (int x0, int z0) = MapRegions.TileAt(x - reach, z - reach);
        (int x1, int z1) = MapRegions.TileAt(x + reach, z + reach);
        for (int tz = z0; tz <= z1; tz++)
        for (int tx = x0; tx <= x1; tx++)
        {
            if (!skeletons.TryGetValue((tx, tz), out Lazy<UndergroundSkeleton>? known) || !known.IsValueCreated) return false;
        }

        return true;
    }

    /// <summary>
    /// Builds a site's system as far as its tile's network is made from it, cut back and gated (#11390): what a preparation
    /// builds side by side for a tile's sites before any asks for the tile's network.
    /// </summary>
    internal void Gate(UndergroundSite site) => _ = GatedAt(site);

    /// <summary>A site by its system's id (ug:level:tx:tz:index), or null.</summary>
    internal UndergroundSite? Site(string id)
    {
        string[] parts = id.Split(':');
        if (parts.Length != 5 || parts[0] != "ug" || parts[1] != Coarseness.Name
            || !int.TryParse(parts[2], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int tx)
            || !int.TryParse(parts[3], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int tz))
        {
            return null;
        }

        return Skeleton(tx, tz).Sites.FirstOrDefault(s => s.Id == id);
    }

    private UndergroundSystem Uncut(UndergroundSite site) =>
        uncut.GetOrAdd(site.Id, _ => new Lazy<UndergroundSystem>(() => UndergroundPlan.BuildSite(site, continent, bound, ground, Coarseness, canyons?.Value, water?.Value))).Value;

    /// <summary>
    /// A site's system, cut back against its higher-ranked neighbours, with any canyon gate it took (#11249); null when its
    /// head box would overlap one.
    /// </summary>
    internal UndergroundSystem? SystemAt(UndergroundSite site) =>
        networked.GetOrAdd(site.Id, _ => new Lazy<UndergroundSystem?>(() => GatedAt(site) is UndergroundSystem system
            ? UndergroundPlan.WithSpringLook(UndergroundPlan.WithOpening(UndergroundPlan.WithDolines(WithDrain(Network(site.TileX, site.TileZ).Apply(system)), ground, canyons?.Value),
                ground, canyons?.Value, water?.Value), ground, water?.Value) : null)).Value;

    /// <summary>
    /// A system with its deep drain (#11290): where its site joined one, the feeder from its lowest level down to the drain, its
    /// drain's id, and no spring of its own; unchanged where it joined none.
    /// </summary>
    private UndergroundSystem WithDrain(UndergroundSystem system)
    {
        if (Drains is not DeepDrainPlan plan || plan.JoinOf(system.Id) is not DeepDrainJoin join) return system;
        // The drain takes its water (Patch, 2026-12-04): its resurgence is the one spring, so the system has none of its own.
        UndergroundSystem fed = system with { Drain = join.Drain, Spring = null };
        return DeepDrainPassages.Feeder(plan, join, system) is UndergroundTrunkEnd feeder ? fed with { Trunks = [.. system.Trunks, feeder] } : fed;
    }

    /// <summary>A site's system cut back against its neighbours only (no gates, no network): the cheapest whole system (#11260).</summary>
    internal UndergroundSystem? CutSystemAt(UndergroundSite site) => Build(site).System;

    /// <summary>A site's system cut back and gated, before its network (#11249): what the networks are made from.</summary>
    private UndergroundSystem? GatedAt(UndergroundSite site) =>
        gated.GetOrAdd(site.Id, _ => new Lazy<UndergroundSystem?>(() => WithSinks(Gated(Build(site).System)))).Value;

    /// <summary>A region tile's networks (#11260), from its sites' gated systems, made once.</summary>
    internal UndergroundNetworkTile Network(int tileX, int tileZ) =>
        networks.GetOrAdd((tileX, tileZ), key => new Lazy<UndergroundNetworkTile>(() =>
            UndergroundNetworks.Build(key.X, key.Z, [.. Skeleton(key.X, key.Z).Sites.Select(GatedAt).OfType<UndergroundSystem>()], continent, ground))).Value;

    /// <summary>
    /// A system with the monumental entrances it took (#11249): a cliff mouth on a canyon's wall is its canyon's gate where,
    /// of every system's cliff mouths on that canyon, it comes out nearest a gate point (within <see cref="CanyonGates.ReachMetres"/>).
    /// Its port moves clear of the box's roof and floor to take the opening.
    /// </summary>
    private UndergroundSystem? Gated(UndergroundSystem? system)
    {
        if (system is null || gates is null) return system;
        IReadOnlyList<CanyonGate> all = gates.Value;
        double near = CanyonGates.PassageReachMetres + UndergroundPlan.ReachMetres(Coarseness);
        int[] ruinNear = [.. Enumerable.Range(0, all.Count).Where(g => all[g].Source == CanyonSource.Ruin
            && Math.Abs(all[g].X - system.AnchorX) <= near && Math.Abs(all[g].Z - system.AnchorZ) <= near)];
        if (!system.Mouths.Any(m => m.Canyon >= 0) && ruinNear.Length == 0) return system;
        List<UndergroundMouth> mouths = [.. system.Mouths];
        bool changed = false;
        // A ruin canyon's gate with no cliff mouth to take it reaches the nearest box within reach by a passage (#11249).
        foreach (int g in ruinNear)
        {
            if (Winner(g) is null && Passage(g) is (string id, UndergroundMouth passage) && id == system.Id)
            {
                mouths.Add(passage);
                changed = true;
            }
        }

        for (int i = 0; i < system.Mouths.Count; i++)
        {
            UndergroundMouth m = mouths[i];
            if (m.Canyon < 0) continue;
            for (int g = 0; g < all.Count; g++)
            {
                CanyonGate gate = all[g];
                if (gate.Canyon != m.Canyon || Distance(gate, m) > CanyonGates.ReachMetres) continue;
                if (Winner(g) is not (string id, int mouth) || id != system.Id || mouth != i) continue;
                float by = system.Boxes[m.BoxIndex].ChunksY * 16f;
                float v = Math.Clamp(m.PortV, GatePortClearMetres, by - GatePortClearMetres);
                mouths[i] = m with { Monumental = true, PortV = v, PortWorldY = (float)system.Boxes[m.BoxIndex].OriginY + v };
                changed = true;
                break;
            }
        }

        return changed ? system with { Mouths = [.. mouths] } : system;
    }

    /// <summary>
    /// A ruin canyon gate's passage (#11249; Patch 2026-12-01, "3 both"), where no cliff mouth takes the gate: from a port on
    /// the nearest box within <see cref="CanyonGates.PassageReachMetres"/> (any level whose opening clears the canyon's floor),
    /// straight toward the gate to where it comes out in the wall, kept under cover until the wall. The mouth is monumental:
    /// the opening's size all the way, the box's ruin seated behind its port. Null where no box can be reached so.
    /// </summary>
    private (string SystemId, UndergroundMouth Mouth)? Passage(int gateIndex) =>
        passages.GetOrAdd(gateIndex, g => new Lazy<(string, UndergroundMouth)?>(() =>
        {
            CanyonGate gate = gates!.Value[g];
            List<(double Gap, UndergroundSystem System, UndergroundBox Box)> boxes = [];
            foreach (UndergroundSite site in SitesNear(gate.X, gate.Z, CanyonGates.PassageReachMetres + UndergroundPlan.ReachMetres(Coarseness)).OrderBy(s => s.Id, StringComparer.Ordinal))
            {
                if (Build(site).System is not UndergroundSystem other) continue;
                foreach (UndergroundBox b in other.Boxes)
                {
                    double dx = Math.Max(0, Math.Max(b.OriginX - gate.X, gate.X - (b.OriginX + (b.ChunksX * 16))));
                    double dz = Math.Max(0, Math.Max(b.OriginZ - gate.Z, gate.Z - (b.OriginZ + (b.ChunksZ * 16))));
                    double gap = Math.Sqrt((dx * dx) + (dz * dz));
                    if (gap > 0 && gap <= CanyonGates.PassageReachMetres) boxes.Add((gap, other, b));
                }
            }

            foreach ((double _, UndergroundSystem other, UndergroundBox box) in boxes.OrderBy(b => b.Gap).ThenBy(b => b.System.Id, StringComparer.Ordinal).ThenBy(b => b.Box.Index))
            {
                if (UndergroundPlan.GatePassage(gate, box, ground) is UndergroundMouth mouth) return (other.Id, mouth);
            }

            return null;
        })).Value;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Lazy<(string, UndergroundMouth)?>> passages = new();

    /// <summary>
    /// The cave system that takes a gate point (#11249), if any: the one whose cliff mouth on its canyon comes out nearest it,
    /// or, for a ruin canyon's gate none takes so, the one its passage reaches. Null where the gate opens onto no cave.
    /// </summary>
    internal string? GateCave(int gateIndex) =>
        Winner(gateIndex) is (string id, int _) ? id
        : gates is not null && gates.Value[gateIndex].Source == CanyonSource.Ruin && Passage(gateIndex) is (string passageId, UndergroundMouth _) ? passageId
        : null;

    /// <summary>Which system's cliff mouth on a gate's canyon comes out nearest it, within reach; ties go to the lower id and index.</summary>
    private (string SystemId, int Mouth)? Winner(int gateIndex) =>
        gateWinners.GetOrAdd(gateIndex, g => new Lazy<(string, int)?>(() =>
        {
            CanyonGate gate = gates!.Value[g];
            (string SystemId, int Mouth, double Distance)? best = null;
            foreach (UndergroundSite site in SitesNear(gate.X, gate.Z, CanyonGates.ReachMetres + UndergroundPlan.ReachMetres(Coarseness)).OrderBy(s => s.Id, StringComparer.Ordinal))
            {
                if (Build(site).System is not UndergroundSystem other) continue;
                for (int i = 0; i < other.Mouths.Count; i++)
                {
                    UndergroundMouth m = other.Mouths[i];
                    if (m.Canyon != gate.Canyon) continue;
                    double d = Distance(gate, m);
                    if (d <= CanyonGates.ReachMetres && (best is not { } known || d < known.Distance)) best = (other.Id, i, d);
                }
            }

            return best is { } won ? (won.SystemId, won.Mouth) : null;
        })).Value;

    private static double Distance(CanyonGate gate, UndergroundMouth m) => Math.Sqrt(((gate.X - m.WorldX) * (gate.X - m.WorldX)) + ((gate.Z - m.WorldZ) * (gate.Z - m.WorldZ)));

    private (UndergroundSystem? System, bool Cut) Build(UndergroundSite site) =>
        built.GetOrAdd(site.Id, _ => new Lazy<(UndergroundSystem?, bool)>(() =>
        {
            double reach = UndergroundPlan.ReachMetres(Coarseness) * 2;
            IEnumerable<UndergroundBox> taken = SitesNear(site.X, site.Z, reach)
                .Where(n => n.Id != site.Id && UndergroundPlan.ByRank(n.Candidate, site.Candidate) < 0)
                .SelectMany(n => Uncut(n).Boxes);
            UndergroundSystem? system = UndergroundPlan.CutBack(Uncut(site), taken, out bool cut);
            return (system, cut);
        })).Value;

    /// <summary>A tile's plan: every site's system, cut back, in id order.</summary>
    internal UndergroundTilePlan BuildTile(int tileX, int tileZ)
    {
        UndergroundSkeleton skeleton = Skeleton(tileX, tileZ);
        List<UndergroundSystem> systems = [];
        int dropped = 0, cut = 0;
        foreach (UndergroundSite site in skeleton.Sites)
        {
            (UndergroundSystem? built, bool wasCut) = Build(site);
            if (built is null) { dropped++; continue; }
            if (wasCut) cut++;
            systems.Add(SystemAt(site)!);
        }

        return new UndergroundTilePlan(tileX, tileZ, Coarseness.Name, systems, skeleton.FieldGrid) { RejectedForOverlap = dropped, CutForOverlap = cut };
    }
}

