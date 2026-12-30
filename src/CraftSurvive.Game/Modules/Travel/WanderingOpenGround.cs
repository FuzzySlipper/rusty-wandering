using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Actors;
using RustyWorlds.Roads;

namespace CraftSurvive.Game.Modules.Travel;

/// <summary>
/// Read-only <see cref="IOpenGround"/> adapter projecting Wandering Years' <see cref="WorldMap"/> and
/// <see cref="TravelCostModel"/> (plus optional <see cref="FieldCrossing"/>s and <see cref="FieldArea"/>s)
/// onto <see cref="FieldNetwork"/> without loading fine voxel chunks (#13148, #13245).
/// </summary>
internal sealed class WanderingOpenGround : IOpenGround
{
    /// <summary>Default maximum cells per side for full-map regional <see cref="FieldNetwork"/> grids.</summary>
    internal const int DefaultMaxCellsPerSide = 80;

    /// <summary>Slope penalty tiers quantized to match <see cref="TravelCostModel"/> (<c>1 + 3 * Smooth(slope / 0.84)</c>) so previews and live travel match bit-for-bit.</summary>
    private const double SlopeTier1Threshold = 0.15;
    private const double SlopeTier2Threshold = 0.30;
    private const double SlopeTier3Threshold = 0.45;
    private const double SlopeTier4Threshold = 0.60;
    private const double SlopeTier5Threshold = 0.72;
    private const double SlopeTier1Multiplier = 1.25;
    private const double SlopeTier2Multiplier = 1.85;
    private const double SlopeTier3Multiplier = 2.65;
    private const double SlopeTier4Multiplier = 3.35;
    private const double SlopeTier5Multiplier = 3.80;
    private const double FordSurfaceMultiplier = 3.0;
    private const double FloodSurfaceMultiplier = TravelCostModel.FloodMultiplier;
    private const double OffRoadBushwhackFactor = 1.25;

    private readonly WorldMap map;
    private readonly TravelCostModel cost;
    private readonly string place;
    private readonly Vector2 min;
    private readonly Vector2 max;
    private readonly double cellSize;
    private readonly double localCheckStep;
    private readonly List<FieldCrossing> crossings;
    private readonly List<FieldArea> areas;
    private readonly Func<double, double, bool>? flooded;
    private readonly Func<double, double, double>? heightAt;
    private ulong revision;

    internal WanderingOpenGround(
        WorldMap map,
        TravelCostModel cost,
        Vector2 min,
        Vector2 max,
        double cellSize,
        double? localCheckStep = null,
        IEnumerable<FieldCrossing>? crossings = null,
        IEnumerable<FieldArea>? areas = null,
        Func<double, double, bool>? flooded = null,
        Func<double, double, double>? heightAt = null,
        string place = ExpeditionRoadNetwork.DefaultPlace)
    {
        this.map = map ?? throw new ArgumentNullException(nameof(map));
        this.cost = cost ?? throw new ArgumentNullException(nameof(cost));
        this.min = Vector2.Min(min, max);
        this.max = Vector2.Max(min, max);
        this.cellSize = Math.Max(4.0, cellSize);
        this.localCheckStep = localCheckStep is double s && s > 0d && double.IsFinite(s)
            ? s
            : Math.Clamp(this.cellSize * 0.25d, 2.0d, 32.0d);
        this.crossings = crossings is null ? [] : [.. crossings];
        this.areas = areas is null ? [] : [.. areas];
        this.flooded = flooded ?? cost.Flooded;
        this.heightAt = heightAt;
        this.place = string.IsNullOrWhiteSpace(place) ? ExpeditionRoadNetwork.DefaultPlace : place;
    }

    /// <summary>Creates a <see cref="WanderingOpenGround"/> spanning a full regional <see cref="WorldMap"/> capped at <paramref name="maxCellsPerSide"/>.</summary>
    internal static WanderingOpenGround ForMap(
        WorldMap map,
        TravelCostModel cost,
        int maxCellsPerSide = DefaultMaxCellsPerSide,
        IEnumerable<FieldCrossing>? crossings = null,
        IEnumerable<FieldArea>? areas = null,
        Func<double, double, bool>? flooded = null,
        string place = ExpeditionRoadNetwork.DefaultPlace)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(cost);
        double extent = map.Radius * 2d;
        int cap = Math.Clamp(maxCellsPerSide, 8, 128);
        double chosenCell = Math.Max(map.Grid.Spacing, extent / cap);
        float r = (float)map.Radius;
        return new WanderingOpenGround(
            map,
            cost,
            new Vector2(-r, -r),
            new Vector2(r, r),
            chosenCell,
            crossings: crossings,
            areas: areas,
            flooded: flooded,
            place: place);
    }

    /// <summary>Creates a bounded corridor <see cref="WanderingOpenGround"/> covering two points plus <paramref name="marginMetres"/> (useful on continents).</summary>
    internal static WanderingOpenGround ForWindow(
        WorldMap map,
        TravelCostModel cost,
        Vector2 a,
        Vector2 b,
        double marginMetres = 2000d,
        int maxCellsPerSide = 64,
        IEnumerable<FieldCrossing>? crossings = null,
        IEnumerable<FieldArea>? areas = null,
        Func<double, double, bool>? flooded = null,
        string place = ExpeditionRoadNetwork.DefaultPlace)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(cost);
        float r = (float)map.Radius;
        float pad = (float)Math.Max(map.Grid.Spacing * 2d, marginMetres);
        Vector2 lo = new(Math.Clamp(MathF.Min(a.X, b.X) - pad, -r, r), Math.Clamp(MathF.Min(a.Y, b.Y) - pad, -r, r));
        Vector2 hi = new(Math.Clamp(MathF.Max(a.X, b.X) + pad, -r, r), Math.Clamp(MathF.Max(a.Y, b.Y) + pad, -r, r));
        double span = Math.Max(hi.X - lo.X, hi.Y - lo.Y);
        int cap = Math.Clamp(maxCellsPerSide, 8, 128);
        double chosenCell = Math.Max(map.Grid.Spacing, span / cap);
        return new WanderingOpenGround(
            map,
            cost,
            lo,
            hi,
            chosenCell,
            crossings: crossings,
            areas: areas,
            flooded: flooded,
            place: place);
    }

    public string Place => place;
    public Vector2 Min => min;
    public Vector2 Max => max;
    public double CellSize => cellSize;
    public double LocalCheckStep => localCheckStep;
    public ulong Revision => revision;
    public IReadOnlyList<FieldCrossing> Crossings => crossings;
    public IReadOnlyList<FieldArea> Areas => areas;

    internal bool Contains(Vector2 pt) =>
        pt.X >= min.X && pt.X <= max.X && pt.Y >= min.Y && pt.Y <= max.Y;

    internal void AddCrossing(FieldCrossing crossing)
    {
        ArgumentNullException.ThrowIfNull(crossing);
        crossings.Add(crossing);
        revision++;
    }

    internal void UpsertArea(FieldArea area)
    {
        ArgumentNullException.ThrowIfNull(area);
        int idx = areas.FindIndex(a => a.Id == area.Id);
        if (idx >= 0) areas[idx] = area;
        else areas.Add(area);
        revision++;
    }

    internal bool SetAreaClosed(ulong id, bool closed, string? reason = null)
    {
        int idx = areas.FindIndex(a => a.Id == id);
        if (idx < 0) return false;
        FieldArea existing = areas[idx];
        if (existing.Closed == closed && (reason is null || string.Equals(existing.Reason, reason, StringComparison.Ordinal)))
            return false;
        areas[idx] = new FieldArea(existing.Id, existing.Min, existing.Max, closed, existing.CostFactor, reason ?? existing.Reason, existing.Layer);
        revision++;
        return true;
    }

    public int SurfacesAt(double x, double z, Span<GroundSurface> buffer)
    {
        if (buffer.Length == 0) return 0;

        double offsetX = map.RegionFrame?.X ?? 0d;
        double offsetZ = map.RegionFrame?.Z ?? 0d;
        double worldX = x;
        double worldZ = z;
        double localX = worldX - offsetX;
        double localZ = worldZ - offsetZ;

        if (cost.Bound is FrontierBound bound && !bound.Open(worldX, worldZ))
        {
            buffer[0] = new GroundSurface(0, (float)SampleHeight(localX, localZ), "frontier", Passable: false, WhyNot: "beyond the frontier");
            return 1;
        }

        MapSample sample = map.Sample(localX, localZ);
        double elev = heightAt is null ? sample.Elevation : heightAt(worldX, worldZ);
        if (elev < GenerationConstants.WaterLevel)
        {
            buffer[0] = new GroundSurface(0, (float)elev, "water", Passable: false, WhyNot: "deep water");
            return 1;
        }

        int nearest = map.Grid.Nearest(localX, localZ);
        if (!cost.Passable(nearest))
        {
            float nodeElev = map.Fields.Elevation[nearest];
            if (nodeElev < GenerationConstants.WaterLevel)
            {
                buffer[0] = new GroundSurface(0, (float)elev, "water", Passable: false, WhyNot: "deep water");
                return 1;
            }
            buffer[0] = new GroundSurface(0, (float)elev, "cliff", Passable: false, WhyNot: "too steep");
            return 1;
        }

        double slope = EstimateSlope(localX, localZ);
        if (slope > TravelCostModel.ImpassableSlope)
        {
            buffer[0] = new GroundSurface(0, (float)elev, "cliff", Passable: false, WhyNot: "too steep");
            return 1;
        }

        MapBiome biome = WorldMap.Biome(sample);
        bool isFord = WaterBudget.CatchmentSquareKilometres(map.Grid, map.Fields.Discharge[nearest]) >= map.Scale.SourceCatchment;
        bool isFlooded = flooded is not null && flooded(worldX, worldZ);
        string kind = ClassifyKind(biome, slope, isFord, isFlooded);
        double factor = CostFactorForKind(kind);

        buffer[0] = new GroundSurface(0, (float)elev, kind, Passable: true, CostFactor: factor);
        return 1;
    }

    private double SampleHeight(double localX, double localZ) =>
        heightAt is null ? map.Sample(localX, localZ).Elevation : heightAt(localX + (map.RegionFrame?.X ?? 0d), localZ + (map.RegionFrame?.Z ?? 0d));

    private double EstimateSlope(double localX, double localZ)
    {
        double h = Math.Max(4d, map.Grid.Spacing * 0.5d);
        double hE = map.Grid.Bilinear(map.Fields.Elevation, localX + h, localZ);
        double hW = map.Grid.Bilinear(map.Fields.Elevation, localX - h, localZ);
        double hS = map.Grid.Bilinear(map.Fields.Elevation, localX, localZ + h);
        double hN = map.Grid.Bilinear(map.Fields.Elevation, localX, localZ - h);
        double dx = (hE - hW) / (2d * h);
        double dz = (hS - hN) / (2d * h);
        return Math.Sqrt((dx * dx) + (dz * dz));
    }

    /// <summary>Encodes biome, slope tier, ford, and flood into a discrete surface label so <see cref="FieldRoad.ConditionAt"/> detects every speed transition.</summary>
    internal static string ClassifyKind(MapBiome biome, double slope, bool isFord, bool isFlooded)
    {
        string baseKind = biome switch
        {
            MapBiome.TemperateForest or MapBiome.BorealForest => "forest",
            MapBiome.Rainforest => "rainforest",
            MapBiome.Desert => "desert",
            MapBiome.Shrubland => "shrubland",
            MapBiome.IceField => "ice",
            MapBiome.Tundra => "tundra",
            MapBiome.Alpine => "alpine",
            _ => "grassland",
        };
        string slopeTag = slope >= SlopeTier5Threshold ? ":s5"
            : slope >= SlopeTier4Threshold ? ":s4"
            : slope >= SlopeTier3Threshold ? ":s3"
            : slope >= SlopeTier2Threshold ? ":s2"
            : slope >= SlopeTier1Threshold ? ":s1"
            : "";
        string waterTag = isFlooded ? ":flood" : isFord ? ":ford" : "";
        return string.Concat(baseKind, slopeTag, waterTag);
    }

    /// <summary>Sled runner biome factor (<see cref="SledTravel.Terrain"/>) for a surface <paramref name="kind"/>.</summary>
    internal static double SledTerrainFactorForKind(string kind, bool haulingSled)
    {
        if (!haulingSled || string.IsNullOrEmpty(kind)) return 1.0;
        ReadOnlySpan<char> span = kind.AsSpan();
        int colon = span.IndexOf(':');
        ReadOnlySpan<char> root = colon >= 0 ? span[..colon] : span;
        return root switch
        {
            "ice" => SledTravel.Terrain(MapBiome.IceField),
            "tundra" => SledTravel.Terrain(MapBiome.Tundra),
            "alpine" => SledTravel.Terrain(MapBiome.Alpine),
            "desert" => SledTravel.Terrain(MapBiome.Desert),
            "forest" => SledTravel.Terrain(MapBiome.TemperateForest),
            "rainforest" => SledTravel.Terrain(MapBiome.Rainforest),
            _ => 1.0,
        };
    }

    /// <summary>Deterministic open-ground cost multiplier for a surface <paramref name="kind"/> (shared identically between preview and live travel).</summary>
    internal static double CostFactorForKind(string kind, IOpenGround? fallbackGround = null, Vector3? at = null, bool haulingSled = false)
    {
        if (string.IsNullOrEmpty(kind)) return OffRoadBushwhackFactor;
        ReadOnlySpan<char> span = kind.AsSpan();
        int colon = span.IndexOf(':');
        ReadOnlySpan<char> root = colon >= 0 ? span[..colon] : span;

        double baseMult = root switch
        {
            "grassland" => 1.0,
            "forest" => 1.5,
            "rainforest" => 2.0,
            "desert" or "shrubland" => 1.4,
            "ice" or "tundra" => 1.8,
            "alpine" => 2.5,
            "mud" => 3.0,
            "field" or "underpass" or "bridge" or "crossing" or "narrow-path" => 1.0,
            "ramp" => 1.2,
            _ => LookupFallbackCost(fallbackGround, kind, at),
        };

        double extra = 1.0;
        if (colon >= 0)
        {
            ReadOnlySpan<char> rest = span[(colon + 1)..];
            if (rest.Contains("s5", StringComparison.Ordinal)) extra *= SlopeTier5Multiplier;
            else if (rest.Contains("s4", StringComparison.Ordinal)) extra *= SlopeTier4Multiplier;
            else if (rest.Contains("s3", StringComparison.Ordinal)) extra *= SlopeTier3Multiplier;
            else if (rest.Contains("s2", StringComparison.Ordinal)) extra *= SlopeTier2Multiplier;
            else if (rest.Contains("s1", StringComparison.Ordinal)) extra *= SlopeTier1Multiplier;

            if (rest.Contains("flood", StringComparison.Ordinal)) extra *= FloodSurfaceMultiplier;
            else if (rest.Contains("ford", StringComparison.Ordinal)) extra *= FordSurfaceMultiplier;
        }

        // Apply slight bushwhack premium only to Wandering biome surfaces so permanent roads/trails stay preferred over cutting across brush.
        bool isBiomeSurface = root is "grassland" or "forest" or "rainforest" or "desert" or "shrubland" or "ice" or "tundra" or "alpine";
        double sledFactor = isBiomeSurface ? SledTerrainFactorForKind(kind, haulingSled) : 1.0;
        return Math.Max(1.0, baseMult * extra * sledFactor * (isBiomeSurface ? OffRoadBushwhackFactor : 1.0));
    }

    private static double LookupFallbackCost(IOpenGround? ground, string kind, Vector3? at)
    {
        if (ground is null) return 1.0;
        for (int i = 0; i < ground.Crossings.Count; i++)
        {
            if (string.Equals(ground.Crossings[i].Kind, kind, StringComparison.Ordinal))
                return Math.Max(1.0, ground.Crossings[i].CostFactor);
        }
        if (at is Vector3 p)
        {
            SurfaceSampleBuffer buf = default;
            int count = ground.SurfacesAt(p.X, p.Z, buf);
            for (int i = 0; i < count; i++)
            {
                if (string.Equals(buf[i].Kind, kind, StringComparison.Ordinal))
                    return Math.Max(1.0, buf[i].CostFactor);
            }
        }
        return 1.0;
    }

    [InlineArray(8)]
    internal struct SurfaceSampleBuffer
    {
        private GroundSurface first;
    }
}

/// <summary>
/// Unified read-only <see cref="IFieldRoutePolicy"/> pricing both permanent <see cref="RoadNetwork"/> roads and
/// <see cref="FieldNetwork"/> open-ground legs with Wandering's exact weather, night, fatigue, sled load, boat,
/// and belief-vs-reality rules (#13140, #13148, #13245).
/// <para>
/// Respects the documented Engine gap (<c>rusty-engine #13209</c>): until directed edges are exposed on
/// <c>ReplaceNavigation</c>, <see cref="MaxDrop"/> is symmetric with <see cref="MaxStepUp"/> so steep drops
/// are refused both ways with <c>"too steep to come down"</c>.
/// </para>
/// </summary>
internal sealed class WanderingFieldRoutePolicy : IFieldRoutePolicy
{
    /// <summary>Walker crossing clearance width (metres).</summary>
    internal const double WalkerBodyWidthMetres = 0.6d;

    /// <summary>Hauled sled crossing clearance width (metres); refuses narrow footbridges &lt; 1.6 m.</summary>
    internal const double SledBodyWidthMetres = 1.6d;

    /// <summary>Default maximum climb/drop step (metres; symmetric per <c>rusty-engine #13209</c>).</summary>
    internal const double DefaultMaxStepMetres = 0.65d;

    /// <summary>Default vertical tolerance when joining a road from open ground (isolates underpasses from bridges).</summary>
    internal const double DefaultMaxJoinElevationDiffMetres = 0.75d;

    /// <summary>Steepest traversable ground slope matching <see cref="TravelCostModel.ImpassableSlope"/> (~40 degrees).</summary>
    internal static readonly double DefaultMaxSlopeRadians = Math.Atan(TravelCostModel.ImpassableSlope);

    private readonly IOpenGround openGround;
    private readonly WanderingRoutePolicy roadPolicy;
    private readonly TravelKnowledge knowledge;
    private readonly bool allowField;
    private readonly string? fieldRefusalReason;
    private readonly bool haulingSled;
    private readonly double walkLoadMultiplier;
    private readonly bool startingExhausted;
    private readonly Func<float, float, double, double>? forecastWeatherMultiplier;
    private readonly Func<float, float, double, double>? forecastSupplyUse;
    private readonly double hungerPerWorldSecond;
    private readonly Func<FieldCrossing, double, string?>? knownCrossingRefusal;
    private readonly Func<FieldArea, bool>? knowsAreaOverride;
    private readonly Func<GroundSurface, (bool Allowed, string? WhyNot)>? surfaceRuleOverride;
    private readonly double weatherHorizonSeconds;
    private readonly bool allowNightMultiplier;
    private readonly ulong policyRevision;

    internal WanderingFieldRoutePolicy(
        IOpenGround openGround,
        WanderingRoutePolicy roadPolicy,
        TravelKnowledge knowledge,
        bool allowField = true,
        string? fieldRefusalReason = null,
        bool haulingSled = false,
        double? bodyWidth = null,
        double? maxSlopeRadians = null,
        double? maxStepUp = null,
        double? maxDrop = null,
        double? maxJoinElevationDiff = null,
        double walkLoadMultiplier = 1d,
        double startingFatigue = 0d,
        Func<float, float, double, double>? forecastWeatherMultiplier = null,
        Func<float, float, double, double>? forecastSupplyUse = null,
        double hungerPerWorldSecond = 0d,
        Func<FieldCrossing, double, string?>? knownCrossingRefusal = null,
        Func<FieldArea, bool>? knowsAreaOverride = null,
        Func<GroundSurface, (bool Allowed, string? WhyNot)>? surfaceRuleOverride = null,
        double weatherHorizonSeconds = TravelConditionModel.DefaultWeatherHorizonSeconds,
        bool allowNightMultiplier = true,
        ulong? policyRevision = null)
    {
        this.openGround = openGround ?? throw new ArgumentNullException(nameof(openGround));
        this.roadPolicy = roadPolicy ?? throw new ArgumentNullException(nameof(roadPolicy));
        this.knowledge = knowledge ?? throw new ArgumentNullException(nameof(knowledge));
        this.allowField = allowField;
        this.fieldRefusalReason = fieldRefusalReason;
        this.haulingSled = haulingSled;
        BodyWidth = bodyWidth ?? (haulingSled ? SledBodyWidthMetres : WalkerBodyWidthMetres);
        MaxSlopeRadians = maxSlopeRadians ?? DefaultMaxSlopeRadians;
        double step = maxStepUp ?? DefaultMaxStepMetres;
        MaxStepUp = step;
        // Respect rusty-engine #13209: keep MaxDrop symmetric with MaxStepUp until directed ReplaceNavigation edges land.
        MaxDrop = Math.Min(maxDrop ?? step, step);
        MaxJoinElevationDiff = maxJoinElevationDiff ?? DefaultMaxJoinElevationDiffMetres;
        this.walkLoadMultiplier = Math.Max(1d, walkLoadMultiplier);
        startingExhausted = Math.Clamp(startingFatigue, 0d, PartyTravel.MaximumFatigue) >= PartyTravel.ExhaustedAt;
        this.forecastWeatherMultiplier = forecastWeatherMultiplier;
        this.forecastSupplyUse = forecastSupplyUse;
        this.hungerPerWorldSecond = Math.Max(0d, hungerPerWorldSecond);
        this.knownCrossingRefusal = knownCrossingRefusal;
        this.knowsAreaOverride = knowsAreaOverride;
        this.surfaceRuleOverride = surfaceRuleOverride;
        this.weatherHorizonSeconds = weatherHorizonSeconds;
        this.allowNightMultiplier = allowNightMultiplier;
        this.policyRevision = policyRevision ?? knowledge.Revision;
    }

    public string ModeKey => string.Create(CultureInfo.InvariantCulture,
        $"{(haulingSled ? "sled" : "walker")}:{BodyWidth:0.##}:{MaxSlopeRadians:0.##}:{MaxStepUp:0.##}");

    public ulong PolicyRevision => policyRevision;
    public double BodyWidth { get; }
    public double MaxSlopeRadians { get; }
    public double MaxStepUp { get; }
    public double MaxDrop { get; }
    public double MaxJoinElevationDiff { get; }

    public bool MayUseField(out string? whyNot)
    {
        if (!allowField)
        {
            whyNot = string.IsNullOrWhiteSpace(fieldRefusalReason)
                ? "this travel mode cannot leave the road"
                : fieldRefusalReason;
            return false;
        }
        whyNot = null;
        return true;
    }

    public bool MayCrossSurface(in GroundSurface surface, out string? whyNot)
    {
        if (surfaceRuleOverride is not null)
        {
            (bool allowed, string? reason) = surfaceRuleOverride(surface);
            whyNot = reason;
            return allowed;
        }
        if (!surface.Passable)
        {
            whyNot = string.IsNullOrWhiteSpace(surface.WhyNot) ? $"{surface.Kind} is impassable" : surface.WhyNot;
            return false;
        }
        if (haulingSled && string.Equals(surface.Kind, "mud", StringComparison.Ordinal))
        {
            whyNot = "mud is too soft for the sled";
            return false;
        }
        whyNot = null;
        return true;
    }

    public bool MayUse(RouteLeg leg, out string? whyNot) => roadPolicy.MayUse(leg, out whyNot);

    public bool KnownMayPass(Road road, Gate gate, double moment, out string? whyNot) =>
        roadPolicy.KnownMayPass(road, gate, moment, out whyNot);

    public bool KnownMayCross(FieldCrossing crossing, double moment, out string? whyNot)
    {
        if (knowledge.KnowsCrossingClosed(crossing.Name, out whyNot))
            return false;
        if (knownCrossingRefusal?.Invoke(crossing, moment) is string refused)
        {
            whyNot = refused;
            return false;
        }
        whyNot = null;
        return true;
    }

    public bool KnowsArea(FieldArea area)
    {
        if (knowsAreaOverride is not null) return knowsAreaOverride(area);
        if (!area.Closed) return true;
        return knowledge.KnowsAreaClosed(area.Id);
    }

    public double FieldCostWeight(in GroundSurface surface) =>
        Math.Max(1.0, surface.CostFactor * WanderingOpenGround.SledTerrainFactorForKind(surface.Kind, haulingSled));

    public TravelCondition ExpectedConditionAt(Road road, RoadDirection direction, double along, double moment) =>
        roadPolicy.ExpectedConditionAt(road, direction, along, moment);

    public TravelCondition ExpectedFieldConditionAt(in GroundPoint point, double along, double moment, double? nextBoundaryMetres)
    {
        double costFactor = WanderingOpenGround.CostFactorForKind(point.Kind, openGround, point.Feet, haulingSled);
        return TravelConditionModel.EvaluateFieldPoint(
            point,
            costFactor,
            moment,
            nextBoundaryMetres,
            walkLoadMultiplier,
            startingExhausted,
            fatigueNow: null,
            forecastWeatherMultiplier,
            forecastSupplyUse,
            hungerPerWorldSecond,
            weatherHorizonSeconds,
            allowNightMultiplier);
    }

    public IReadOnlyList<TravelCost>? ExpectedEntryCosts(RouteLeg leg, double moment) =>
        roadPolicy.ExpectedEntryCosts(leg, moment);

    public double Score(double duration, double distance, IReadOnlyList<TravelCost> costs) =>
        roadPolicy.Score(duration, distance, costs);
}
