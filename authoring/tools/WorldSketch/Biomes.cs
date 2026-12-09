namespace WorldSketch;

internal enum Biome
{
    Sea,
    SeaIce,
    IceCap,
    PolarDesert,
    Tundra,
    Alpine,
    BorealForest,
    ColdSteppe,
    TemperateRainforest,
    TemperateForest,
    DryWoodland,
    Grassland,
    ColdDesert,
    HotDesert,
    ThornScrub,
    Savanna,
    SeasonalForest,
    TropicalRainforest,
}

/// <summary>Biomes from annual temperature and rain against potential evaporation, Whittaker-fashion.</summary>
internal static class Biomes
{
    private const double AlpineMetres = 2600;

    internal static Biome Classify(bool land, double temperature, double rain, double elevation)
    {
        if (!land) return temperature < Climate.SeaIceC ? Biome.SeaIce : Biome.Sea;
        double wet = rain / Climate.PotentialEvaporation(temperature);
        if (temperature < -17) return Biome.IceCap;
        if (elevation > AlpineMetres && temperature < 0) return Biome.Alpine;
        if (temperature < -7) return rain < 150 ? Biome.PolarDesert : Biome.Tundra;
        if (temperature < 4) return wet > 0.5 ? Biome.BorealForest : wet > 0.2 ? Biome.ColdSteppe : Biome.ColdDesert;
        if (temperature < 18)
        {
            if (wet > 1.5 && rain > 1700) return Biome.TemperateRainforest;
            if (wet > 0.85) return Biome.TemperateForest;
            if (wet > 0.55) return Biome.DryWoodland;
            if (wet > 0.25) return Biome.Grassland;
            return temperature < 12 ? Biome.ColdDesert : Biome.HotDesert;
        }

        if (wet > 1.25) return Biome.TropicalRainforest;
        if (wet > 0.85) return Biome.SeasonalForest;
        if (wet > 0.45) return Biome.Savanna;
        if (wet > 0.2) return Biome.ThornScrub;
        return Biome.HotDesert;
    }

    internal static (double R, double G, double B) Colour(Biome biome) => biome switch
    {
        Biome.Sea => (0.16, 0.32, 0.52),
        Biome.SeaIce => (0.82, 0.88, 0.93),
        Biome.IceCap => (0.94, 0.96, 0.98),
        Biome.PolarDesert => (0.76, 0.75, 0.71),
        Biome.Tundra => (0.60, 0.62, 0.52),
        Biome.Alpine => (0.58, 0.55, 0.51),
        Biome.BorealForest => (0.22, 0.36, 0.28),
        Biome.ColdSteppe => (0.63, 0.62, 0.46),
        Biome.TemperateRainforest => (0.11, 0.34, 0.22),
        Biome.TemperateForest => (0.24, 0.45, 0.22),
        Biome.DryWoodland => (0.47, 0.53, 0.29),
        Biome.Grassland => (0.67, 0.67, 0.39),
        Biome.ColdDesert => (0.72, 0.66, 0.50),
        Biome.HotDesert => (0.87, 0.77, 0.53),
        Biome.ThornScrub => (0.73, 0.63, 0.36),
        Biome.Savanna => (0.62, 0.62, 0.29),
        Biome.SeasonalForest => (0.27, 0.46, 0.16),
        Biome.TropicalRainforest => (0.06, 0.33, 0.13),
        _ => (1, 0, 1),
    };

    internal static string Name(Biome biome) => biome switch
    {
        Biome.SeaIce => "sea ice",
        Biome.IceCap => "ice cap",
        Biome.PolarDesert => "polar desert",
        Biome.Tundra => "tundra",
        Biome.Alpine => "alpine",
        Biome.BorealForest => "boreal forest",
        Biome.ColdSteppe => "cold steppe",
        Biome.TemperateRainforest => "temperate rainforest",
        Biome.TemperateForest => "temperate forest",
        Biome.DryWoodland => "dry woodland",
        Biome.Grassland => "grassland",
        Biome.ColdDesert => "cold desert",
        Biome.HotDesert => "hot desert",
        Biome.ThornScrub => "thorn scrub",
        Biome.Savanna => "savanna",
        Biome.SeasonalForest => "seasonal forest",
        Biome.TropicalRainforest => "tropical rainforest",
        _ => "sea",
    };
}
