namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Where people are (#11425): the design's settlement field on a continent's walked drainage. At a lattice node it is the
/// density the design's areas give the point for a kind, times how fit the land there is to live on, times a broad seeded
/// clumping, each 0 to 1. The land is fit where it is dry, below the high country, flat, moist, warm and near a navigable river,
/// and never on a deep canyon's floor or walls. A pure function of the map, its design and its drainage.
/// </summary>
internal sealed class SettlementField
{
    /// <summary>Land is flat up to this gradient and too steep to live on from that one.</summary>
    private const double FlatGradient = 0.02, SteepGradient = 0.12;

    /// <summary>Moisture (0 to 1) from which land starts to be worth farming, and from which it is whole.</summary>
    private const double DryMoisture = 0.12, MoistMoisture = 0.4;

    /// <summary>Temperature (0 polar to 1 tropical) from which land is lived on, and from which it is whole.</summary>
    private const double FrozenTemperature = 0.12, MildTemperature = 0.3;

    /// <summary>Within the first distance of a navigable river (m) land is whole; past the second it keeps only the share left.</summary>
    private const double NearRiverMetres = 3_000, FarRiverMetres = 25_000, FarRiverShare = 0.25;

    /// <summary>The high country thins over this share of the highest ground below it.</summary>
    private const double HighCountryEase = 0.25;

    /// <summary>The clumping's noise: a pocket begins at the first value and is whole by the second.</summary>
    private const double PocketStart = -0.15, PocketWhole = 0.25;

    private const int ClumpOctaves = 2;
    private const double ClumpPersistence = 0.5;

    /// <summary>Land must stand this far over the sea to be lived on (m).</summary>
    private const double DryMetres = 1;

    /// <summary>The cells the nearest navigable river is measured on (m).</summary>
    private const double RiverCell = 2_000;

    private const ulong ClumpSalt = 0x5851F42D4C957F2DUL;

    private readonly WorldMap continent;
    private readonly DesignSettlements design;
    private readonly MapDrainage drainage;
    private readonly GreatRiverCourse? river;
    private readonly double radius;
    private readonly ulong seed;
    private readonly int riverSide;
    private readonly float[] riverDistance;

    private SettlementField(WorldMap continent, ContinentDesign design, DesignSettlements settled, MapDrainage drainage)
    {
        this.continent = continent;
        this.design = settled;
        this.drainage = drainage;
        radius = continent.Radius;
        seed = continent.Configuration.Contract.GeographyNoiseSeed ^ ClumpSalt;
        river = GreatRiverCourse.For(design, continent.Configuration.Contract.GeographyNoiseSeed);
        (riverSide, riverDistance) = RiverDistances(drainage.Network, radius);
    }

    /// <summary>The field on a designed continent's drainage, or none where the design asks for no settled land.</summary>
    internal static SettlementField? For(WorldMap continent, ContinentDesign? design, MapDrainage drainage) =>
        design?.Settlements is DesignSettlements settled ? new(continent, design, settled, drainage) : null;

    /// <summary>The design's settled land.</summary>
    internal DesignSettlements Design => design;

    /// <summary>The field for a kind at a lattice node (0 to 1).</summary>
    internal double At(int node, SettlementKind kind)
    {
        MapGrid grid = drainage.Grid;
        double x = grid.X(node), z = grid.Z(node);
        double density = Density(x, z, kind);
        return density <= 0 ? 0 : density * Clump(x, z) * Fitness(node);
    }

    /// <summary>The density the design's areas give a world point for a kind (0 to 1), before the land and the clumping.</summary>
    internal double Density(double x, double z, SettlementKind kind)
    {
        double u = x / radius, v = z / radius, density = design.Elsewhere;
        if (river is not null && design.GreatRiverWeight > 0) density = Math.Max(density, design.GreatRiverWeight * river.BasinWeight(u, v));
        foreach (DesignSettlementArea area in design.Areas)
            if (area.Weight > 0 && area.CountsFor(kind)) density = Math.Max(density, area.Weight * area.Cover(u, v));
        foreach (DesignSettlementArea area in design.Areas)
            if (area.Weight == 0 && area.CountsFor(kind)) density *= 1 - area.Cover(u, v);
        return density;
    }

    /// <summary>The clumping at a world point (the clump floor to 1): whole in a pocket of settled country, thin between.</summary>
    internal double Clump(double x, double z)
    {
        double noise = MapNoise.Fbm(seed, x / radius / design.ClumpWavelength, z / radius / design.ClumpWavelength, ClumpOctaves, ClumpPersistence);
        return design.ClumpFloor + ((1 - design.ClumpFloor) * Ease(PocketStart, PocketWhole, noise));
    }

    /// <summary>How fit the land at a lattice node is to live on (0 to 1).</summary>
    internal double Fitness(int node)
    {
        MapGrid grid = drainage.Grid;
        double elevation = drainage.ElevationAt(node);
        if (elevation < GenerationConstants.WaterLevel + DryMetres || drainage.Network.OnFloodplain(node)) return 0;
        double highest = design.HighestGroundMetres;
        double low = 1 - Ease(highest * (1 - HighCountryEase), highest, elevation);
        if (low <= 0) return 0;
        double x = grid.X(node), z = grid.Z(node);
        if (drainage.Canyons.At(x, z) is CanyonInfluence canyon && CrossingDistribution.WithinDeepCanyon(in canyon)) return 0;
        double steepest = 0;
        int column = node % grid.Side, row = node / grid.Side;
        foreach (int offset in grid.Offsets())
        {
            int other = node + offset, oc = other % grid.Side, or = other / grid.Side;
            if (other < 0 || other >= grid.Count || Math.Abs(oc - column) > 1 || Math.Abs(or - row) > 1) continue;
            double run = Math.Abs(oc - column) + Math.Abs(or - row) == 2 ? grid.Spacing * Math.Sqrt(2) : grid.Spacing;
            steepest = Math.Max(steepest, Math.Abs(drainage.ElevationAt(other) - elevation) / run);
        }

        MapSample climate = continent.Sample(x, z);
        double flat = 1 - Ease(FlatGradient, SteepGradient, steepest);
        double moist = Ease(DryMoisture, MoistMoisture, climate.Moisture);
        double warm = Ease(FrozenTemperature, MildTemperature, climate.Temperature);
        double near = 1 - ((1 - FarRiverShare) * Ease(NearRiverMetres, FarRiverMetres, RiverDistance(x, z)));
        return low * flat * moist * warm * near;
    }

    /// <summary>How far a world point lies from the nearest navigable river (m), to the nearest cell of the measure.</summary>
    internal double RiverDistance(double x, double z)
    {
        int cx = Math.Clamp((int)((x + radius) / RiverCell), 0, riverSide - 1), cz = Math.Clamp((int)((z + radius) / RiverCell), 0, riverSide - 1);
        return riverDistance[(cz * riverSide) + cx];
    }

    /// <summary>Each cell's distance to the nearest cell a navigable reach runs through (m), by a two-pass chamfer.</summary>
    private static (int Side, float[] Distance) RiverDistances(WaterNetwork network, double radius)
    {
        int side = (int)Math.Ceiling(2 * radius / RiverCell) + 1;
        float[] distance = new float[side * side];
        Array.Fill(distance, float.MaxValue);
        MapGrid grid = network.Grid;
        foreach (Reach reach in network.Reaches)
        {
            if (reach.Class < Navigability.Canoe) continue;
            foreach (int node in reach.Nodes)
            {
                int cx = Math.Clamp((int)((grid.X(node) + radius) / RiverCell), 0, side - 1), cz = Math.Clamp((int)((grid.Z(node) + radius) / RiverCell), 0, side - 1);
                distance[(cz * side) + cx] = 0;
            }
        }

        float straight = (float)RiverCell, diagonal = (float)(RiverCell * Math.Sqrt(2));
        for (int z = 0; z < side; z++)
        for (int x = 0; x < side; x++)
        {
            int i = (z * side) + x;
            if (x > 0) distance[i] = Math.Min(distance[i], distance[i - 1] + straight);
            if (z > 0) distance[i] = Math.Min(distance[i], distance[i - side] + straight);
            if (x > 0 && z > 0) distance[i] = Math.Min(distance[i], distance[i - side - 1] + diagonal);
            if (x + 1 < side && z > 0) distance[i] = Math.Min(distance[i], distance[i - side + 1] + diagonal);
        }

        for (int z = side - 1; z >= 0; z--)
        for (int x = side - 1; x >= 0; x--)
        {
            int i = (z * side) + x;
            if (x + 1 < side) distance[i] = Math.Min(distance[i], distance[i + 1] + straight);
            if (z + 1 < side) distance[i] = Math.Min(distance[i], distance[i + side] + straight);
            if (x + 1 < side && z + 1 < side) distance[i] = Math.Min(distance[i], distance[i + side + 1] + diagonal);
            if (x > 0 && z + 1 < side) distance[i] = Math.Min(distance[i], distance[i + side - 1] + diagonal);
        }

        return (side, distance);
    }

    private static double Ease(double start, double end, double value) => WorldMap.Smooth(Math.Clamp((value - start) / (end - start), 0, 1));
}
