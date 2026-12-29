using CraftSurvive.Game.Modules.Terrain;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Geography at one point. Rock is exposed bedrock (0 soil .. 1 bare stone); Detail is how much
/// local relief the place may carry; Protection is a policy core local relief must leave alone;
/// RiverSurface is the water level of a channel covering the point, or negative infinity;
/// LakeSurface the level of a lake whose basin covers it (#9877), or negative infinity - the
/// point is under that lake where its ground lies below the level. RiverReach is the walked network's
/// reach whose channel covers the point (#9878), or -1; RiverFlowX/Z which way and how strongly the
/// channel runs there (#9879): downstream, as a share of its reach's mean velocity - faster mid-stream
/// and slack at the banks. CanyonDepth is the depth of a canyon whose cut reaches the point (#11227), 0 where none
/// does; CanyonWall is 1 on its walls. RuinLayer is what a ruin canyon's wall shows there (#11248, <see cref="CanyonProfile.Layer"/>):
/// 0 rock or no ruin canyon, then the old ground's masonry band, then the burial fill's bands. CanyonRock is the rock a
/// canyon's wall is cut through (#11288), read only where CanyonWall is 1.
/// </summary>
internal readonly record struct MapSample(double Elevation, double Temperature, double Moisture,
    double Rock, double Detail, double Protection = 0, double RiverSurface = double.NegativeInfinity,
    double LakeSurface = double.NegativeInfinity, int RiverReach = -1, double RiverFlowX = 0, double RiverFlowZ = 0,
    double CanyonDepth = 0, double CanyonWall = 0, int RuinLayer = 0, RockKind CanyonRock = RockKind.Sandstone)
{
    internal bool InRiver => !double.IsNegativeInfinity(RiverSurface);
    internal bool InLake => !double.IsNegativeInfinity(LakeSurface);
}

/// <summary>
/// A region tile's place in its continent (#9550): the world position of its centre, the continent's
/// elevation scale, and the tile's own lattice, which is finer for its extent than a world's would be.
/// </summary>
internal sealed record MapRegionFrame(double X, double Z, MapScale Scale, MapGrid Grid);

internal readonly record struct MapSite(string Name, double X, double Z, MapSample Geography);

/// <summary>
/// A generated, immutable world map. X/Z are metres; north is -Z. Local terrain is always a
/// sample of it. The geography itself is Rusty Worlds' (<see cref="Land"/>): smooth between the nodes, with
/// rivers and lakes that are found again from the saved fields and never need saving. Here is what this game
/// adds: a quiet arrival, names for lakes, sites, and the fingerprint its saves are checked by.
/// </summary>
internal sealed class WorldMap
{
    /// <summary>A regional world's elevation ceiling; a continent's is its <see cref="Scale"/>'s.</summary>
    internal const double MaximumElevation = 320;
    internal const double LocalReliefLimit = 12;
    private const ulong FingerprintBasis = 0xCBF29CE484222325;
    private const ulong FingerprintPrime = 0x100000001B3;

    // The arrival area stays quiet and dry enough to stand in.
    private const double ReserveRadius = 140;
    private const double ReserveFade = 120;
    // A regional world's arrival is wet lowland (the design, den-wiki World and setting: a mild sea port in wet lowlands, #10041): near it the
    // land is at least this moist, easing back to the map's own climate across the fade, so dry country lies farther out.
    private const double ArrivalMoisture = 0.5;
    private const double ArrivalWetRadius = 600;
    private const double ArrivalWetFade = 1_400;
    /// <summary>
    /// From this far on nothing is left of the arrival's reserve and of its wet lowland, on a lattice of the usual spacing: the reach of both,
    /// and of the nodes that smoothing takes in.
    /// </summary>
    internal const double ArrivalReach = ArrivalWetRadius + ArrivalWetFade + (SmoothingNodes * MapGrid.TargetSpacing);
    /// <summary>A point's geography comes from nodes less than this many spacings away.</summary>
    private const double SmoothingNodes = 3;
    /// <summary>How far a bank stands above the water (m).</summary>
    internal static double BankFreeboard => RiverShaping.Water.BankHeight;
    // Sites: one representative interior place per environment present.
    private const int SiteEdgeMargin = 3;
    private const int SiteNeighbourhood = 8;
    private const int MinimumSiteNodes = 30;
    private const double SiteWaterClearance = 2;
    private const int MaximumSites = 8;

    // At each node, how much of the arrival's reserve lies there, and the moisture its wet lowland leaves. Null where the arrival is out of reach.
    private readonly double[]? protection, arrivalMoisture;
    private readonly MapFields fields;
    private readonly Lazy<ulong> fingerprint;

    /// <summary>How the world's size sets its simulation: regional, or continental (#9549).</summary>
    internal MapScale Scale { get; }

    /// <param name="namedLakes">The lakes a design asked for; null for those of the world's own.</param>
    /// <param name="excludeSite">Where no site may lie, in map units; null for past the frontier of the world's own design.</param>
    internal WorldMap(TerrainConfiguration configuration, MapFields fields, NamedLakeArea[]? namedLakes = null, Func<double, double, bool>? excludeSite = null)
        : this(configuration.Validate(), MapScale.For(configuration.Size), Checked(configuration, fields), fields, null)
    {
        ContinentDesign? design = ContinentDesign.For(configuration.Size);
        Lakes = MapLakes.Named(Land, namedLakes ?? MapLakes.NamedFrom(design));
        Sites = FindSites(excludeSite ?? (design is null ? null : design.BeyondFrontier));
    }

    /// <summary>
    /// The map of a region tile (#9550). A tile keeps the world's arrival reserve where the world has it, draws no rivers of its own (they
    /// are its continent's drainage, which the regions draw over every tile alike) and finds no representative sites.
    /// </summary>
    internal WorldMap(TerrainConfiguration configuration, LandMap land, MapRegionFrame region)
        : this(configuration, region.Scale, land, MapSteps.Of(land.Fields), region)
    {
    }

    private WorldMap(TerrainConfiguration configuration, MapScale scale, LandMap land, MapFields fields, MapRegionFrame? region)
    {
        (Configuration, Scale, Land, this.fields, RegionFrame) = (configuration, scale, land, fields, region);
        Grid = fields.Grid;
        Rivers = region is null ? land.Rivers : new([], land.Water);
        double regionX = region?.X ?? 0, regionZ = region?.Z ?? 0;
        // A continent designs its own arrival (the start's sea port, its great river) and its rain, so only a regional world is wetted here.
        if (Reaches(ReserveRadius + ReserveFade)) protection = AboutArrival((_, centre) => 1 - Ease(ReserveRadius, ReserveRadius + ReserveFade, centre));
        if (!scale.Continental && Reaches(ArrivalWetRadius + ArrivalWetFade))
            arrivalMoisture = AboutArrival((i, centre) =>
            {
                double moisture = fields.Moisture[i], wet = 1 - Ease(ArrivalWetRadius, ArrivalWetRadius + ArrivalWetFade, centre);
                return fields.Elevation[i] >= GenerationConstants.WaterLevel && moisture < ArrivalMoisture ? moisture + ((ArrivalMoisture - moisture) * wet) : moisture;
            });
        fingerprint = new(ComputeFingerprint);

        // Most region tiles lie far from the origin and need neither (#11184).
        bool Reaches(double metres)
        {
            double reach = metres + (Grid.Radius * Math.Sqrt(2));
            return region is null || (regionX * regionX) + (regionZ * regionZ) <= reach * reach;
        }

        double[] AboutArrival(Func<int, double, double> at)
        {
            double[] values = new double[Grid.Count];
            for (int i = 0; i < values.Length; i++)
            {
                double x = Grid.X(i) + regionX, z = Grid.Z(i) + regionZ;
                values[i] = at(i, Math.Sqrt((x * x) + (z * z)));
            }
            return values;
        }
    }

    /// <summary>A map's land, if its fields are a map's.</summary>
    private static LandMap Checked(TerrainConfiguration configuration, MapFields fields)
    {
        MapGrid grid = MapGrid.For(configuration.Size);
        MapScale scale = MapScale.For(configuration.Size);
        if (fields.Grid != grid) throw new ArgumentException("Map lattice does not match its extent.");
        foreach (Array field in (Array[])[fields.Elevation, fields.Temperature, fields.Moisture, fields.Hardness, fields.Discharge, fields.Sinks])
            if (field.Length != grid.Count) throw new ArgumentException("Map field count does not match its extent.");
        for (int i = 0; i < grid.Count; i++)
        {
            if (!float.IsFinite(fields.Elevation[i]) || fields.Elevation[i] < GenerationConstants.MinimumTerrainHeight || fields.Elevation[i] > scale.MaximumElevation
                || !Unit(fields.Temperature[i]) || !Unit(fields.Moisture[i]) || !Unit(fields.Hardness[i])
                || !float.IsFinite(fields.Discharge[i]) || fields.Discharge[i] < 0)
                throw new ArgumentException("Map contains an invalid geographic sample.");
        }
        return new(MapSteps.Of(fields), configuration.GeographyNoiseSeed, MapSteps.Heights(MapRecipe.Default, scale, scale.PeakElevation), MapSteps.Water(scale), MapSteps.Ground);
    }

    /// <summary>Where a region tile stands in its continent; null for a whole world's map.</summary>
    internal MapRegionFrame? RegionFrame { get; }

    internal TerrainConfiguration Configuration { get; }
    internal MapGrid Grid { get; }
    internal MapFields Fields => fields;
    /// <summary>The land alone, as Rusty Worlds holds it: without the arrival's reserve, and on a region tile with its middle at 0, 0.</summary>
    internal LandMap Land { get; }
    /// <summary>The map's own rivers. A reach's number in them is only its place there, and none in the water network.</summary>
    internal Rivers Rivers { get; }

    /// <summary>The map's lakes (#9876); none on a region tile, whose continent holds them.</summary>
    internal IReadOnlyList<Lake> Lakes { get; } = [];
    internal int Segments => Grid.Segments;
    internal int Side => Grid.Side;
    internal double Spacing => Grid.Spacing;
    internal double Radius => Grid.Radius;
    internal ulong Fingerprint => fingerprint.Value;
    internal IReadOnlyList<MapSite> Sites { get; } = [];
    internal double Coordinate(int index) => -Radius + index * Spacing;
    internal bool Contains(double x, double z) => double.IsFinite(x) && double.IsFinite(z) && Math.Abs(x) <= Radius && Math.Abs(z) <= Radius;

    /// <summary>A lattice node's land without its rivers and lakes, for overview presentation.</summary>
    internal MapSample Node(int index) => Of(Land.AtNode(index)) with
    {
        LakeSurface = double.NegativeInfinity,
        Moisture = arrivalMoisture?[index] ?? fields.Moisture[index],
        Protection = protection?[index] ?? 0,
    };

    /// <summary>
    /// Smooth geography at any point (clamped to the border for neighbour and normal sampling),
    /// with river channels and banks resolved in metres.
    /// </summary>
    internal MapSample Sample(double x, double z)
    {
        MapSample broad = Smoothed(x, z);
        // A world's own rivers are no reaches of a water network, so a place there has no reach.
        return Rivers.Nearest(Math.Clamp(x, -Radius, Radius), Math.Clamp(z, -Radius, Radius)) is NearRiver river ? Channel(broad, river with { Reach = -1 }) : broad;
    }

    /// <summary>
    /// The lake whose basin covers a point, if any: of the four lattice nodes about it in a basin, the one
    /// whose level stands highest - the lake <see cref="LakeLevelAt"/> takes the level from, so its shore is its own.
    /// </summary>
    internal Lake? LakeAt(double x, double z) => Lakes.Count > 0 && double.IsFinite(x) && double.IsFinite(z) && Land.LakeAt(x, z) is { } lake ? Lakes[lake.Id] : null;

    /// <summary>
    /// The level of the lake whose basin covers a point (#9877), or negative infinity. Where the ground lies
    /// below it, the point is under the lake.
    /// </summary>
    internal double LakeLevelAt(double x, double z) => LakeAt(x, z)?.Level ?? double.NegativeInfinity;

    /// <summary>The smooth geography at a point without river channels and lakes: what a region tile refines (#9550).</summary>
    internal MapSample Broad(double x, double z) => Smoothed(x, z) with { LakeSurface = double.NegativeInfinity };

    /// <summary>The smooth geography at a point without river channels, keeping lakes: for the sea's coast at river mouths (#12715).</summary>
    internal MapSample WithoutRiversSample(double x, double z) => Smoothed(x, z);

    private MapSample Smoothed(double x, double z)
    {
        MapSample broad = Of(Land.WithoutRivers(x, z));
        double worldX = Math.Clamp(x, -Radius, Radius) + (RegionFrame?.X ?? 0), worldZ = Math.Clamp(z, -Radius, Radius) + (RegionFrame?.Z ?? 0);
        double squared = (worldX * worldX) + (worldZ * worldZ), smoothing = SmoothingNodes * Spacing;
        // A field that is only something about the arrival is asked for only there.
        if (protection is not null && squared < Square(ReserveRadius + ReserveFade + smoothing)) broad = broad with { Protection = Land.Between(protection, x, z) };
        if (arrivalMoisture is not null && squared < Square(ArrivalWetRadius + ArrivalWetFade + smoothing)) broad = broad with { Moisture = Land.Between(arrivalMoisture, x, z) };
        return broad;
    }

    private static double Square(double v) => v * v;

    /// <summary>Rock resistance at a point (bilinear), for a region tile's erosion.</summary>
    internal double HardnessAt(double x, double z) => Grid.Bilinear(fields.Hardness, x, z);

    /// <summary>Land of Rusty Worlds as this game's geography.</summary>
    internal static MapSample Of(Ground land) => new(land.Elevation, land.Temperature, land.Moisture, land.Rock, land.Uneven,
        RiverSurface: land.RiverSurface, LakeSurface: land.LakeSurface, RiverReach: land.Reach, RiverFlowX: land.FlowX, RiverFlowZ: land.FlowZ);

    /// <summary>
    /// A parabolic channel below the water surface, low soil banks, and quiet ground beyond (<see cref="LandMap.Cut"/>), cut into
    /// geography that may already hold a canyon.
    /// </summary>
    internal MapSample Channel(MapSample broad, NearRiver river)
    {
        Ground cut = Land.Cut(new(broad.Elevation, broad.Temperature, broad.Moisture, broad.Rock, broad.Detail, LakeSurface: broad.LakeSurface), river);
        // A stream dwindling toward its sink (#11330) is still river from side to side here, though its water no longer reaches the sides
        // of its bed: the terrain's fingerprints and what stands beside a river go by that.
        if (!cut.InRiver && river is { InChannel: true, Full: > 0 })
        {
            double across = river.Distance / river.HalfWidth, current = CentreCurrent * (1 - (across * across));
            cut = cut with { RiverSurface = river.WaterSurface, Reach = river.Reach, FlowX = river.DownX * current, FlowZ = river.DownZ * current };
        }
        return broad with
        {
            Elevation = cut.Elevation, Rock = cut.Rock, Detail = cut.Uneven, RiverSurface = cut.RiverSurface, RiverReach = cut.Reach,
            RiverFlowX = cut.FlowX, RiverFlowZ = cut.FlowZ,
        };
    }

    /// <summary>A parabolic channel's current at its centre over its mean (the mean of 1 - x² across is two thirds).</summary>
    private const double CentreCurrent = 1.5;

    internal static MapBiome Biome(MapSample sample) => MapBiomes.Classify(sample);
    internal static string Region(MapSample sample) => MapBiomes.Name(Biome(sample));
    internal static bool Frozen(MapSample sample) => MapBiomes.Frozen(Biome(sample));
    internal static bool Arid(MapSample sample) => MapBiomes.Arid(Biome(sample));
    internal static double Smooth(double v) => MapNoise.Smooth(v);
    private static double Ease(double start, double end, double value) => Smooth(Math.Clamp((value - start) / (end - start), 0, 1));
    private static bool Unit(float v) => float.IsFinite(v) && v >= 0 && v <= 1;

    private List<MapSite> FindSites(Func<double, double, bool>? excludeSite)
    {
        Dictionary<MapBiome, (int Node, int Score, double Centre)> best = [];
        Dictionary<MapBiome, int> totals = [];
        MapBiome[] biomes = new MapBiome[Grid.Count];
        for (int i = 0; i < Grid.Count; i++)
        {
            biomes[i] = Biome(Node(i));
            totals[biomes[i]] = totals.GetValueOrDefault(biomes[i]) + 1;
        }
        for (int z = SiteEdgeMargin; z <= Segments - SiteEdgeMargin; z++)
        for (int x = SiteEdgeMargin; x <= Segments - SiteEdgeMargin; x++)
        {
            int i = z * Side + x;
            MapBiome biome = biomes[i];
            if (biome == MapBiome.Sea || fields.Elevation[i] < GenerationConstants.WaterLevel + SiteWaterClearance) continue;
            if (excludeSite is not null && excludeSite(Grid.X(i) / Radius, Grid.Z(i) / Radius)) continue;
            int score = 0;
            for (int dz = -SiteNeighbourhood; dz <= SiteNeighbourhood; dz++)
            for (int dx = -SiteNeighbourhood; dx <= SiteNeighbourhood; dx++)
            {
                int j = Math.Clamp(z + dz, 0, Segments) * Side + Math.Clamp(x + dx, 0, Segments);
                if (biomes[j] == biome) score++;
            }
            double centre = Math.Abs(Grid.X(i)) + Math.Abs(Grid.Z(i));
            if (best.TryGetValue(biome, out var current) && (score < current.Score || score == current.Score && centre >= current.Centre)) continue;
            best[biome] = (i, score, centre);
        }
        return best.Where(pair => totals[pair.Key] >= MinimumSiteNodes)
            .OrderBy(pair => pair.Key)
            .Take(MaximumSites)
            .Select(pair =>
            {
                double x = Grid.X(pair.Value.Node), z = Grid.Z(pair.Value.Node);
                return new MapSite(MapBiomes.Name(pair.Key), x, z, Sample(x, z));
            }).ToList();
    }

    private ulong ComputeFingerprint()
    {
        ulong hash = FingerprintBasis;
        void Mix(ulong v) => hash = unchecked((hash ^ v) * FingerprintPrime);
        // Keyed on GeographySeedVersion rather than feature GeneratorVersion (#11184), so POI/tree/crossing
        // bumps do not churn continent or region-tile map fingerprints when geography is unchanged.
        Mix(Configuration.Seed); Mix(TerrainConfiguration.GeographySeedVersion); Mix((ulong)Configuration.Size);
        foreach (float[] field in (float[][])[fields.Elevation, fields.Temperature, fields.Moisture, fields.Hardness, fields.Discharge])
            foreach (float value in field) Mix(BitConverter.SingleToUInt32Bits(value));
        foreach (bool sink in fields.Sinks) Mix(sink ? 1UL : 0UL);
        return hash;
    }
}

/// <summary>New-game map generation. Deterministic; a small cache spares repeated generation of one world.</summary>
internal static class WorldMapGenerator
{
    private const int CacheLimit = 4;
    private static readonly Lock CacheLock = new();
    private static readonly LinkedList<WorldMap> Cache = [];

    internal static WorldMap Generate(TerrainConfiguration configuration)
    {
        configuration.Validate();
        lock (CacheLock)
        {
            WorldMap? cached = Cache.FirstOrDefault(map => map.Configuration == configuration);
            if (cached is not null) return cached;
        }
        WorldMap map = new(configuration, MapSimulation.Run(configuration));
        lock (CacheLock)
        {
            Cache.AddFirst(map);
            while (Cache.Count > CacheLimit) Cache.RemoveLast();
        }
        return map;
    }
}
