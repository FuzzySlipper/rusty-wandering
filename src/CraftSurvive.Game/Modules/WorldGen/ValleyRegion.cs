using System.Globalization;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Lightweight climate and landscape traits of a valley or region (#11726), shared by settlement naming
/// (<see cref="SettlementNames"/>), regional culture placement (<c>TownCulture</c>), and town population shading
/// (<c>TownPopulation</c>). <see cref="None"/> means unspecified / any landscape.
/// </summary>
[Flags]
internal enum ValleyGeography : uint
{
    None = 0,
    Dry = 1 << 0,
    Wet = 1 << 1,
    River = 1 << 2,
    Keld = 1 << 3,
    Coastal = 1 << 4,
    Frontier = 1 << 5,
    Upland = 1 << 6,
}

/// <summary>
/// Pure deterministic valley identity, geography classification, and settler cultural shading (#11726), shared across
/// world generation, regional culture placement, town population resolution, and Studio's offline previews so a valley's
/// settlement names, regional folk traditions, and residents' cultural shadings always agree.
/// </summary>
internal static class ValleyRegion
{
    /// <summary>The catchment at which a river is a trunk: a valley runs down to where it meets one.</summary>
    internal const double TrunkCatchmentKm2 = 4_000;

    /// <summary>The square of the map a settlement with no reach takes for its valley.</summary>
    internal const double NoReachCellMetres = 32_000;

    /// <summary>Minimum valley-reach catchment (km²) that counts as a substantial river valley.</summary>
    internal const double RiverCatchmentKm2 = 150;

    /// <summary>Valley elevation (m) at or above which a valley counts as upland country.</summary>
    internal const double UplandElevationMetres = 110;

    /// <summary>Moisture threshold separating dry country from humid forest (matching <see cref="MapBiomes"/>).</summary>
    internal const double DryMoistureThreshold = 0.55;

    /// <summary>Normalized peninsula coordinates past which a valley counts as frontier country toward the Divide or Dry Lee.</summary>
    internal const double FrontierNorthNormalizedZ = 0.05;
    internal const double FrontierEastNormalizedX = -0.05;

    /// <summary>Canonical geography/climate affinity tags accepted in culture catalogs and previews.</summary>
    internal static readonly string[] GeographyTags = ["dry", "wet", "river", "keld", "coastal", "frontier", "upland"];

    /// <summary>Concrete Leeward March settler cultural shadings.</summary>
    internal static readonly string[] ConcreteShadings = ["english", "french", "spanish"];

    internal const double DefaultEnglishWeight = 0.62;
    internal const double DefaultFrenchWeight = 0.22;
    internal const double DefaultSpanishWeight = 0.16;

    // Gentle geographic lean on valley primary shading: dry/upland pockets lean modestly Spanish, humid river valleys
    // lean modestly French, while English remains the dominant Leeward March core everywhere.
    private const double DrySpanishBoost = 1.8;
    private const double DryEnglishFactor = 0.85;
    private const double UplandSpanishBoost = 1.35;
    private const double RiverFrenchBoost = 1.30;

    // Share of households anchored to the valley's primary shading; the remainder draw from the cosmopolitan Lee-wide mix.
    private const double CapitalAnchorShare = 0.0;
    private const double PortAnchorShare = 0.50;
    private const double TownAnchorShare = 0.65;
    private const double HoldAnchorShare = 0.50;
    private const double TradingPostAnchorShare = 0.55;
    private const double VillageAnchorShare = 0.85;
    private const double HamletAnchorShare = 0.92;
    private const double FarmsteadAnchorShare = 0.92;

    private static readonly double[] CoastalProbeDistancesMetres = [8_000, 16_000, 24_000];
    private const int CoastalProbeDirections = 8;

    private const ulong FnvOffsetBasis = 14695981039346656037UL, FnvPrime = 1099511628211UL;
    private const ulong MixFirst = 0xBF58476D1CE4E5B9UL, MixSecond = 0x94D049BB133111EBUL;

    /// <summary>Parses one canonical geography affinity tag.</summary>
    internal static bool TryParseTag(string tag, out ValleyGeography flag)
    {
        flag = tag switch
        {
            "dry" => ValleyGeography.Dry,
            "wet" => ValleyGeography.Wet,
            "river" => ValleyGeography.River,
            "keld" => ValleyGeography.Keld,
            "coastal" => ValleyGeography.Coastal,
            "frontier" => ValleyGeography.Frontier,
            "upland" => ValleyGeography.Upland,
            _ => ValleyGeography.None,
        };
        return flag != ValleyGeography.None;
    }

    /// <summary>Parses a sequence of canonical geography affinity tags into a bitmask.</summary>
    internal static ValleyGeography ParseTags(IEnumerable<string> tags)
    {
        ValleyGeography result = ValleyGeography.None;
        foreach (string tag in tags)
            if (TryParseTag(tag, out ValleyGeography flag)) result |= flag;
        return result;
    }

    /// <summary>Returns the canonical tag names set in <paramref name="geography"/>.</summary>
    internal static string[] ToTagNames(ValleyGeography geography)
    {
        if (geography == ValleyGeography.None) return [];
        List<string> names = [];
        if (geography.HasFlag(ValleyGeography.Dry)) names.Add("dry");
        if (geography.HasFlag(ValleyGeography.Wet)) names.Add("wet");
        if (geography.HasFlag(ValleyGeography.River)) names.Add("river");
        if (geography.HasFlag(ValleyGeography.Keld)) names.Add("keld");
        if (geography.HasFlag(ValleyGeography.Coastal)) names.Add("coastal");
        if (geography.HasFlag(ValleyGeography.Frontier)) names.Add("frontier");
        if (geography.HasFlag(ValleyGeography.Upland)) names.Add("upland");
        return [.. names];
    }

    /// <summary>Counts how many geography affinity flags are set in <paramref name="geography"/>.</summary>
    internal static int CountTags(ValleyGeography geography) => System.Numerics.BitOperations.PopCount((uint)geography);

    /// <summary>
    /// Follows <paramref name="reach"/> downstream until it reaches a trunk river (<see cref="TrunkCatchmentKm2"/>) or its
    /// outlet, returning the reach id that anchors the valley (or -1 when <paramref name="reach"/> is outside the network).
    /// </summary>
    internal static int ValleyReach(int reach, Func<int, int> downstream, Func<int, double> catchmentKm2, int reachCount)
    {
        if (reach < 0 || reach >= reachCount) return -1;
        int at = reach;
        for (int guard = 0; guard < reachCount; guard++)
        {
            int next = downstream(at);
            if (next < 0 || next >= reachCount || catchmentKm2(next) >= TrunkCatchmentKm2) break;
            at = next;
        }

        return at;
    }

    /// <summary>Follows <paramref name="reach"/> all the way downstream to its mouth/outlet reach id (or -1 if invalid).</summary>
    internal static int MouthReach(int reach, Func<int, int> downstream, int reachCount)
    {
        if (reach < 0 || reach >= reachCount) return -1;
        int at = reach;
        for (int guard = 0; guard < reachCount; guard++)
        {
            int next = downstream(at);
            if (next < 0 || next >= reachCount) break;
            at = next;
        }

        return at;
    }

    /// <summary>
    /// A settlement's valley key: the reach where its water first meets a trunk, named by <paramref name="reachKey"/>, or
    /// its <see cref="NoReachCellMetres"/> square of the map when it has no reach.
    /// </summary>
    internal static string Key(int reach, Func<int, int> downstream, Func<int, double> catchmentKm2, Func<int, string> reachKey,
        int reachCount, double x, double z)
    {
        int at = ValleyReach(reach, downstream, catchmentKm2, reachCount);
        if (at < 0)
            return string.Create(CultureInfo.InvariantCulture, $"cell:{Math.Floor(x / NoReachCellMetres)}:{Math.Floor(z / NoReachCellMetres)}");
        return reachKey(at);
    }

    /// <summary>World-metre centre of the <see cref="NoReachCellMetres"/> grid cell containing (<paramref name="x"/>, <paramref name="z"/>).</summary>
    internal static (double X, double Z) CellCentre(double x, double z) =>
        ((Math.Floor(x / NoReachCellMetres) + 0.5) * NoReachCellMetres,
         (Math.Floor(z / NoReachCellMetres) + 0.5) * NoReachCellMetres);

    /// <summary>Returns whether any point on three compass rings up to 24 km from (<paramref name="x"/>, <paramref name="z"/>) is sea.</summary>
    internal static bool IsNearSea(double x, double z, Func<double, double, bool> isSea)
    {
        foreach (double distance in CoastalProbeDistancesMetres)
        {
            for (int direction = 0; direction < CoastalProbeDirections; direction++)
            {
                double angle = direction * (2 * Math.PI / CoastalProbeDirections);
                if (isSea(x + (Math.Cos(angle) * distance), z + (Math.Sin(angle) * distance)))
                    return true;
            }
        }

        return false;
    }

    /// <summary>Classifies a valley's geography/climate tags from its sampled biome, elevation, moisture, drainage, and position.</summary>
    internal static ValleyGeography Classify(
        MapBiome? biome,
        double? elevationMetres,
        double? moisture,
        bool onKeld,
        bool hasRiverReach,
        double catchmentKm2,
        bool isMouth,
        bool nearSea,
        double? normalizedX,
        double? normalizedZ)
    {
        ValleyGeography tags = ValleyGeography.None;

        bool isDryBiome = biome is MapBiome.Desert or MapBiome.Shrubland or MapBiome.Grassland or MapBiome.ColdSteppe;
        bool isWetBiome = biome is MapBiome.Rainforest or MapBiome.TemperateForest;
        bool isColdUplandBiome = biome is MapBiome.Alpine or MapBiome.Tundra or MapBiome.BorealForest or MapBiome.IceField;

        if (isDryBiome || ((biome is null or MapBiome.Sea) && moisture is <= DryMoistureThreshold))
            tags |= ValleyGeography.Dry;
        else if (isWetBiome || ((biome is null or MapBiome.Sea) && moisture is > DryMoistureThreshold))
            tags |= ValleyGeography.Wet;

        if (onKeld) tags |= ValleyGeography.Keld;
        if (onKeld || (hasRiverReach && catchmentKm2 >= RiverCatchmentKm2)) tags |= ValleyGeography.River;
        if (isMouth || nearSea) tags |= ValleyGeography.Coastal;
        if (elevationMetres is >= UplandElevationMetres || isColdUplandBiome) tags |= ValleyGeography.Upland;
        if (normalizedZ is < FrontierNorthNormalizedZ || normalizedX is > FrontierEastNormalizedX || isColdUplandBiome)
            tags |= ValleyGeography.Frontier;

        return tags;
    }

    /// <summary>
    /// Deterministic primary settler shading (<c>english</c>, <c>french</c>, or <c>spanish</c>) for a valley, derived from
    /// its key and geography rather than from any religious tradition.
    /// </summary>
    internal static string PrimaryShading(
        string valleyKey,
        ValleyGeography geography = ValleyGeography.None,
        IReadOnlyDictionary<string, double>? mixedWeights = null)
    {
        double english = ReadWeight(mixedWeights, "english", DefaultEnglishWeight);
        double french = ReadWeight(mixedWeights, "french", DefaultFrenchWeight);
        double spanish = ReadWeight(mixedWeights, "spanish", DefaultSpanishWeight);

        if (geography.HasFlag(ValleyGeography.Dry))
        {
            spanish *= DrySpanishBoost;
            english *= DryEnglishFactor;
        }

        if (geography.HasFlag(ValleyGeography.Upland))
            spanish *= UplandSpanishBoost;

        if (geography.HasFlag(ValleyGeography.River) && !geography.HasFlag(ValleyGeography.Dry))
            french *= RiverFrenchBoost;

        double total = english + french + spanish;
        if (total <= 0) return "english";
        double target = Unit($"{valleyKey}|valley-shading") * total;
        if (target < english) return "english";
        if (target < english + french) return "french";
        return "spanish";
    }

    /// <summary>Share of households in a settlement of <paramref name="kind"/> anchored to the valley's primary shading.</summary>
    internal static double ValleyAnchorShare(SettlementKind kind, bool capital)
    {
        if (capital) return CapitalAnchorShare;
        return kind switch
        {
            SettlementKind.Port => PortAnchorShare,
            SettlementKind.Town => TownAnchorShare,
            SettlementKind.Hold => HoldAnchorShare,
            SettlementKind.TradingPost => TradingPostAnchorShare,
            SettlementKind.Village => VillageAnchorShare,
            SettlementKind.Hamlet => HamletAnchorShare,
            _ => FarmsteadAnchorShare,
        };
    }

    /// <summary>
    /// Draws a concrete household or boarder cultural shading (<c>english</c>, <c>french</c>, or <c>spanish</c>) from the
    /// settlement's valley profile and cosmopolitan share—completely decoupled from religious tradition.
    /// </summary>
    internal static string DrawHouseholdShading(
        ulong worldSeed,
        string key,
        SettlementKind kind,
        bool capital,
        string valleyKey,
        ValleyGeography geography,
        IReadOnlyDictionary<string, double> mixedWeights)
    {
        double anchor = ValleyAnchorShare(kind, capital);
        if (anchor > 0 && Unit($"{worldSeed}|{key}|valley-anchor") < anchor)
            return PrimaryShading(valleyKey, geography, mixedWeights);

        return WeightedConcreteShading(mixedWeights, Unit($"{worldSeed}|{key}|cosmopolitan-shading"));
    }

    private static string WeightedConcreteShading(IReadOnlyDictionary<string, double> weights, double unit)
    {
        double total = 0;
        foreach (string shading in ConcreteShadings)
            if (weights.TryGetValue(shading, out double w) && w > 0) total += w;
        if (total <= 0) return "english";

        double target = unit * total;
        string last = "english";
        foreach (string shading in ConcreteShadings)
        {
            if (!weights.TryGetValue(shading, out double w) || w <= 0) continue;
            last = shading;
            target -= w;
            if (target < 0) return shading;
        }

        return last;
    }

    private static double ReadWeight(IReadOnlyDictionary<string, double>? weights, string key, double fallback) =>
        weights is not null && weights.TryGetValue(key, out double value) && value >= 0 ? value : fallback;

    /// <summary>Keyed draw in [0, 1): FNV-1a with SplitMix64 finish, matching <c>TownCulture.Unit</c> and <c>TownPopulation.Unit</c>.</summary>
    internal static double Unit(string key)
    {
        ulong hash = FnvOffsetBasis;
        foreach (char c in key) hash = (hash ^ c) * FnvPrime;
        hash = (hash ^ (hash >> 30)) * MixFirst;
        hash = (hash ^ (hash >> 27)) * MixSecond;
        hash ^= hash >> 31;
        return (hash >> 11) * (1.0 / (1UL << 53));
    }
}
