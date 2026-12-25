using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// This game's numbers for the steps that make land, which are Rusty Worlds' (its package RustyWorlds.Land and its page
/// docs/land.md). A recipe's lengths are metres on a regional world, and a continent scales them by <see cref="MapScale.Lengths"/>.
/// </summary>
internal static class MapSteps
{
    /// <summary>Metres kept free below the map's ceiling, so filling and rounding never cross it.</summary>
    private const double CeilingHeadroom = 8;
    /// <summary>The peak stays this far under the headroom, so summits above it have room to be pressed together.</summary>
    private const double SummitRoom = 16;
    private const double CoastLift = 0.6;

    /// <summary>The weather's numbers that other parts of the game read as well.</summary>
    internal static ClimateSettings Weather { get; } = new() { AllSnow = ValleyRules.AllSnowTemperature, NoSnow = ValleyRules.NoSnowTemperature };

    /// <summary>The same grid, as the package numbers it: node for node like the game's.</summary>
    internal static LandGrid Of(MapGrid grid) => new(grid.Segments, grid.Spacing, grid.Radius);

    internal static MapGrid Of(LandGrid grid) => new(grid.Segments, grid.Spacing, grid.Radius);

    internal static LandFields Of(MapFields f) => new(Of(f.Grid), f.Elevation, f.Temperature, f.Moisture, f.Hardness, f.Discharge, f.Sinks);

    internal static MapFields Of(LandFields f) => new(Of(f.Grid), f.Elevation, f.Temperature, f.Moisture, f.Hardness, f.Discharge, f.Sinks);

    /// <summary>
    /// A world's weather. A continent's lengths stretch it (#9549). A designed continent has the wind and the cold side of its design,
    /// and weather that goes by real metres and not by how the land compares with itself (#9815).
    /// </summary>
    internal static Climate Climate(ulong seed, MapScale scale, DesignClimate? drawn = null) => new(seed, Weather with
    {
        NoiseWavelength = Weather.NoiseWavelength * scale.Lengths,
        DampMetres = Weather.DampMetres * scale.Lengths,
        RainSpread = Weather.RainSpread * scale.Lengths,
        ColdToward = drawn is null ? null : DesignClimate.Angle(drawn.ColdToward),
        WindToward = drawn is null ? null : DesignClimate.Angle(drawn.WindToward),
        Real = drawn is null ? null : new(),
    });

    /// <summary>How much colder it gets over a rise in metres in weather by real metres: for ground that the horizon's filter lifts (#9813).</summary>
    internal static double Cooling(double metres) => Weather.PeakCooling * metres / RealMetres.CoolingMetres;

    private static readonly RealWeather RealMetres = new();

    internal static ReliefSettings Relief(ReliefRecipe r, double lengths) => new()
    {
        StartRelief = r.InitialRelief,
        StartTexture = r.InitialTexture,
        FinerTexture = r.RefinedTexture,
        TextureWavelength = r.TextureWavelength * lengths,
        TextureOctaves = r.TextureOctaves,
        Persistence = r.FractalPersistence,
        InlandRise = r.InlandRise,
        InlandMetres = 1000 * lengths,
        SeaFloor = r.SeaFloorDepth,
    };

    internal static RockSettings Rock(ReliefRecipe r, double lengths) => new()
    {
        Wavelength = r.HardnessWavelength * lengths,
        Contrast = r.HardnessContrast,
        WarpWavelength = r.WarpWavelength * lengths,
        WarpDistance = r.WarpDistance * lengths,
        Persistence = r.FractalPersistence,
    };

    /// <summary>Where land is and what lifts it, on a world that nobody drew.</summary>
    internal static SeededLandSettings Shape(ReliefRecipe r, double lengths) => new()
    {
        LandWavelength = r.ContinentWavelength * lengths,
        LandOctaves = r.ContinentOctaves,
        WarpWavelength = r.WarpWavelength * lengths,
        WarpDistance = r.WarpDistance * lengths,
        Persistence = r.FractalPersistence,
        LeastSea = r.MinimumSeaFraction,
        MoreSea = r.SeaFractionRange,
        CoastRamp = r.CoastRamp,
        SeaSideChance = r.SeaSideChance,
        SeaReach = r.MaximumSeaReach * lengths,
        SeaReachShare = r.SeaReachFraction,
        SeaStrength = r.SeaBorderStrength,
        RimReach = r.MaximumRangeReach * lengths,
        RimReachShare = r.RangeReachFraction,
        RimLand = r.RangeBorderLand,
        RimUplift = r.RangeBorderUplift,
        BorderWobble = r.BorderWobble,
        PlainUplift = r.PlainUplift,
        HillUplift = r.UplandUplift,
        HillWavelength = r.UplandWavelength * lengths,
        RangeUplift = r.BeltUplift,
        RangeWavelength = r.BeltWavelength * lengths,
        RangeOctaves = r.BeltOctaves,
        RangePersistence = r.BeltPersistence,
        RangeSharpness = r.BeltSharpness,
        RangeCountryWavelength = r.ActivityWavelength * lengths,
        RangesFrom = r.ActivityFloor,
        RangesInFull = r.ActivityCeiling,
        MiddleRadius = r.CentreReserveRadius * lengths,
        MiddleLand = r.CentreLandBias,
        MiddleCalm = r.CentreCalm,
    };

    /// <summary>A continent's hard rock gives way along its great rivers (#11271).</summary>
    internal static ErosionSettings Erosion(MapRecipe recipe, MapScale scale) => new()
    {
        RiversSoften = scale.Continental ? recipe.Valleys.ValleyRock : 0,
        SoftensFrom = ValleyRules.SoftFromKm2,
        SoftensInFull = ValleyRules.SoftFullKm2,
    };

    /// <param name="peak">Metres the land's highest hundredth or so is brought to. Summits above it are pressed together below the scale's ceiling.</param>
    internal static HeightSettings Heights(MapRecipe recipe, MapScale scale, double peak) => new()
    {
        WaterLevel = GenerationConstants.WaterLevel,
        Shore = CoastLift,
        Peak = peak,
        PeakShare = recipe.Simulation.PeakQuantile,
        Ceiling = scale.MaximumElevation,
        Headroom = CeilingHeadroom,
        SummitRoom = SummitRoom,
        Lowest = GenerationConstants.MinimumTerrainHeight,
    };

    /// <summary>The lakes' lengths are metres as they stand: they are a continent's, and a regional world seldom has room for them.</summary>
    internal static LakeSettings Lakes(LakesRecipe k) => new()
    {
        Valleys = k.ValleyLakes,
        ValleyCatchment = k.ValleyCatchment,
        ValleyHardness = k.ValleyHardness,
        ValleyLowest = k.ValleyLowest,
        ValleyLength = k.ValleyLength,
        ValleyHalfWidth = k.ValleyHalfWidth,
        ValleyRise = k.ValleyRise,
        ValleyDepth = k.ValleyDepth,
        Basins = k.ClosedBasins,
        BasinRain = k.ClosedRain,
        BasinCatchment = k.ClosedCatchment,
        BasinRadius = k.ClosedRadius,
        BasinDepth = k.ClosedDepth,
        FromSea = k.SeaDistance,
        Apart = k.Spacing,
    };

    /// <summary>Its rivers and lakes. A continent draws only its greater rivers on its own map.</summary>
    internal static WaterSettings Water(MapScale scale) => RiverShaping.Water with { RiverFrom = scale.SourceCatchment };

    /// <summary>
    /// The ground between the map's nodes. Steep slopes shed their soil, and resistant rock shows sooner. Rugged country carries local
    /// relief, and flood plains do not.
    /// </summary>
    internal static GroundSettings Ground { get; } = new()
    {
        BareFrom = 0.45,
        Bare = 0.95,
        HardRock = 0.45,
        HardRockSlope = 0.2,
        LeastUneven = 0.2,
        UnevenFrom = 0.02,
        Uneven = 0.35,
        FloodPlainFrom = 0.5,
        FloodPlain = 6,
    };
}
