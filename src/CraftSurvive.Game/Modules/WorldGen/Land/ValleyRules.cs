namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// This game's numbers for river valleys on a continent (#11271; Patch chose options A and D on board thread
/// den-01M8NHX29RKBT4426PJRGZGPPJ, 2026-11-30). The census before it (Den evidence/valleys-glacial-assessment) found river valleys a
/// median 51 m deep, ranges as smooth swells, and no valley 250 m deep running 15 km. Rusty Worlds opens the valleys
/// (<see cref="RegionLand.Numbers"/> hands it these):
/// <list type="bullet">
/// <item><b>Valley depth:</b> how far a river may stand below the continent, growing with the land's relief about it and its catchment.</item>
/// <item><b>Valley sides:</b> from each river the ground may stand no higher than the river's surface plus a side slope times the
/// distance, so a deep river lies in a valley, not a slot.</item>
/// <item><b>Softer valley rock:</b> hard rock's resistance is lifted where much water runs.</item>
/// <item><b>Snowmelt</b> (<see cref="MeltWeight"/>): a cold catchment's melt floods cut harder than rain over the year. This one is the game's own.</item>
/// </list>
/// </summary>
internal static class ValleyRules
{
    /// <summary>The land's relief about a river is read over this many metres either side of it.</summary>
    internal const double ReliefReachMetres = 3000;
    /// <summary>A river may stand this share of that relief below the continent once its catchment is large.</summary>
    internal const double ReliefShare = 0.45;
    /// <summary>The relief share grows from nothing at the first catchment (km²) to whole at the second.</summary>
    internal const double ReliefFromKm2 = 2, ReliefFullKm2 = 200;
    /// <summary>A large river cuts this deep into level land at the reference catchment (km²), growing by the exponent.</summary>
    internal const double RiverMetres = 25, RiverReferenceKm2 = 1000, RiverExponent = 0.4;
    /// <summary>No river stands deeper than this below the continent.</summary>
    internal const double DeepestMetres = 900;

    /// <summary>A valley side's slope (rise over run): from the gentlest, growing with the region's ruggedness (metres), to the steepest.</summary>
    internal const double GentlestSide = 0.12, SidePerRuggedMetre = 1.0 / 1200, SteepestSide = 0.5;

    /// <summary>
    /// The walked drainage opens its valleys on this share of the region tiles' side slope, so its rivers lie a little below
    /// the valley sides the tiles open, never on them.
    /// </summary>
    internal const double DrainageSideShare = 0.8;
    /// <summary>A region tile's valley side takes no node within this distance of a river (m) below the river's surface.</summary>
    internal const double BankGuardMetres = 64;
    /// <summary>A drainage node seeds the valley envelope where at least this catchment (km²) runs through it.</summary>
    internal const double SeedKm2 = 1;

    /// <summary>Hard rock gives way along rivers whose catchment (km²) passes the first, wholly by the second.</summary>
    internal const double SoftFromKm2 = 30, SoftFullKm2 = 3000;

    /// <summary>A catchment all of snow erodes this much more per unit of rain-weighted area (at <see cref="ValleyRecipe.Snowmelt"/> 1).</summary>
    internal const double MeltBoost = 0.6;
    /// <summary>Precipitation falls all as snow at or below the first mean temperature (0 polar .. 1 tropical), none at the second.</summary>
    internal const double AllSnowTemperature = 0.18, NoSnowTemperature = 0.42;

    /// <summary>The share of the year's precipitation that falls as snow at a mean temperature.</summary>
    internal static double SnowShare(double temperature) =>
        MapNoise.Smooth(Math.Clamp((NoSnowTemperature - temperature) / (NoSnowTemperature - AllSnowTemperature), 0, 1));

    /// <summary>The weight erosion gives a node's rain at a mean temperature: 1, more where it falls as snow.</summary>
    internal static double MeltWeight(double temperature, double strength) => 1 + (strength * MeltBoost * SnowShare(temperature));
}
