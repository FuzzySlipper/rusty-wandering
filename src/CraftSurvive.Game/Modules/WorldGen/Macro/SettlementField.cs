using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Where people are (#11425): the design's settlement field on a continent's walked drainage. At a lattice node it is the
/// density the design's areas give the point for a kind, times how fit the land there is to live on, times a broad seeded
/// clumping, each 0 to 1. The land is fit where it is dry, below the high country, flat, moist, warm and near a navigable river,
/// and never on a deep canyon's floor or walls. A pure function of the map, its design and its drainage.
/// </summary>
internal sealed class SettlementField
{
    private const ulong ClumpSalt = 0x5851F42D4C957F2DUL;

    private readonly DesignSettlements design;
    private readonly MapDrainage drainage;
    private readonly GreatRiverCourse? river;
    private readonly double radius;
    private readonly Pockets pockets;

    private SettlementField(WorldMap continent, ContinentDesign design, DesignSettlements settled, MapDrainage drainage)
    {
        this.design = settled;
        this.drainage = drainage;
        radius = continent.Radius;
        pockets = new(continent.Configuration.GeographyNoiseSeed ^ ClumpSalt) { Between = settled.ClumpFloor, Begins = -0.15, Whole = 0.25, Octaves = 2, Persistence = 0.5 };
        river = GreatRiverCourse.For(design, continent.Configuration.GeographyNoiseSeed);
        Land = LandOf(continent, design, drainage);
    }

    /// <summary>The field on a designed continent's drainage, or none where the design asks for no settled land.</summary>
    internal static SettlementField? For(WorldMap continent, ContinentDesign? design, MapDrainage drainage) =>
        design?.Settlements is DesignSettlements settled ? new(continent, design, settled, drainage) : null;

    /// <summary>
    /// How good a continent's land is to live on, by Rusty Worlds: dry, below the high country, flat, moist, warm and near a navigable
    /// river. The climate is the walked map's, which knows the arrival's damper country.
    /// </summary>
    internal static LivingLand LandOf(WorldMap continent, ContinentDesign? design, MapDrainage drainage) => new(drainage.Network, new()
    {
        // Settlements were never kept out of lakes, and some stand on one's nodes. Keeping them out moves places, and so takes a new
        // generator version.
        InLakes = true,
        AboveSea = 1, Highest = design?.Settlements?.HighestGroundMetres ?? new DesignSettlements().HighestGroundMetres, HighEases = 0.25,
        Flat = 0.02, Steep = 0.12, Dry = 0.12, Moist = 0.4, Frozen = 0.12, Mild = 0.3,
        NearRiver = 3_000, FarFromRiver = 25_000, FarShare = 0.25, RiverSquare = 2_000,
    }, (x, z) =>
    {
        MapSample here = continent.Sample(x, z);
        return (here.Temperature, here.Moisture);
    });

    /// <summary>How good the land is, before the design has its say.</summary>
    internal LivingLand Land { get; }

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
    internal double Clump(double x, double z) => pockets.At(x / radius / design.ClumpWavelength, z / radius / design.ClumpWavelength);

    /// <summary>How fit the land at a lattice node is to live on (0 to 1): nobody lives on a deep canyon's floor or walls.</summary>
    internal double Fitness(int node) =>
        drainage.Canyons.At(drainage.Grid.X(node), drainage.Grid.Z(node)) is CanyonInfluence canyon && CanyonProfile.WithinDeepCanyon(in canyon) ? 0 : Land.At(node);
}
