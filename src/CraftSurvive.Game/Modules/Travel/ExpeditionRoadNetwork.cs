using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Actors;
using RustyWorlds.Roads;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.Travel;

/// <summary>
/// Constants and pure piecewise condition math shared between read-only route previews (<see cref="WanderingRoutePolicy"/>)
/// and live road travel (<see cref="ExpeditionRoads"/>), ensuring forecasts and actual outcomes agree to the millisecond
/// under matching knowledge (#13140, #13196).
/// </summary>
internal static class TravelConditionModel
{
    /// <summary>World-clock seconds in one in-game hour (<see cref="WorldClock.DaySeconds"/> / 24 = 50 s/h).</summary>
    internal const double WorldSecondsPerGameHour = WorldClock.DaySeconds / 24d;

    /// <summary>In-game hours in one world-clock second (0.02 h/s).</summary>
    internal const double GameHoursPerWorldSecond = 24d / WorldClock.DaySeconds;

    /// <summary>World-clock seconds passing per real second at ×1 map playback (<see cref="PartyTravel.HoursPerSecond"/> * 50 = 37.5).</summary>
    internal const double MapTravelPlaybackBase = PartyTravel.HoursPerSecond * WorldSecondsPerGameHour;

    /// <summary>Open-ground walking speed in metres per world-clock second (500 m/h / 50 s/h = 10 m/s).</summary>
    internal const double OpenGroundSpeedMetresPerSecond = TravelCostModel.MetresPerHour / WorldSecondsPerGameHour;

    /// <summary>Minimum positive travel speed guard (metres per world-clock second).</summary>
    internal const double MinimumSpeedMetresPerSecond = 1e-4;

    /// <summary>Minimum positive forward time step for <see cref="TravelCondition.Until"/> rounding to <see cref="RoadCourse.TimeDigits"/>.</summary>
    internal const double MinimumConditionStepSeconds = 0.002;

    /// <summary>Default weather re-evaluation horizon during travel (0.5 game hours = 25 world-clock seconds).</summary>
    internal const double DefaultWeatherHorizonSeconds = 0.5d * WorldSecondsPerGameHour;

    /// <summary>Coarser weather horizon for very long continental previews so slices stay bounded and fast.</summary>
    internal const double LongWeatherHorizonSeconds = 2.0d * WorldSecondsPerGameHour;

    /// <summary>Day fraction threshold at which dusk (night starts) occurs under <see cref="WorldClock.IsNight"/>.</summary>
    internal static readonly double DuskFraction = FindNightBoundary(0.5d, 1.0d, enteringNight: true);

    /// <summary>Day fraction threshold at which dawn (night ends) occurs under <see cref="WorldClock.IsNight"/>.</summary>
    internal static readonly double DawnFraction = FindNightBoundary(0.0d, 0.5d, enteringNight: false);

    /// <summary>Named cost kind for expedition fatigue incurred along a trip.</summary>
    internal const string FatigueCostKind = "fatigue";

    /// <summary>Named cost kind for estimated/reported satiety burn along a trip (display/preview only; survival owns live hunger).</summary>
    internal const string SatietyCostKind = "satiety";

    /// <summary>Named cost kind for flat handling/launch hours along boat legs.</summary>
    internal const string HandlingCostKind = "handling-hours";

    /// <summary>Whether <paramref name="worldSeconds"/> falls in night according to <see cref="WorldClock"/>.</summary>
    internal static bool IsNightAt(double worldSeconds) => WorldClock.IsNight(DayFractionOf(worldSeconds));

    /// <summary>Normalized day fraction [0, 1) of a world-clock moment.</summary>
    internal static double DayFractionOf(double worldSeconds)
    {
        double days = worldSeconds / WorldClock.DaySeconds;
        double frac = days - Math.Floor(days);
        return frac < 0d ? frac + 1d : frac;
    }

    /// <summary>
    /// Next world-clock moment strictly after <paramref name="worldSeconds"/> when <see cref="WorldClock.IsNight"/> flips
    /// between day and night.
    /// </summary>
    internal static double NextNightBoundaryAfter(double worldSeconds)
    {
        double day = Math.Floor(worldSeconds / WorldClock.DaySeconds);
        double frac = (worldSeconds / WorldClock.DaySeconds) - day;
        bool nightNow = WorldClock.IsNight(frac);
        double targetFraction = nightNow ? DawnFraction : DuskFraction;
        double nextDay = frac < targetFraction - 1e-9 ? day : day + 1d;
        double candidate = (nextDay + targetFraction) * WorldClock.DaySeconds;
        // Ensure candidate rounds strictly above worldSeconds at RoadCourse.TimeDigits precision.
        double rounded = Math.Round(candidate, RoadCourse.TimeDigits);
        if (rounded <= worldSeconds + 1e-9)
            rounded = Math.Round(worldSeconds + MinimumConditionStepSeconds, RoadCourse.TimeDigits);
        return rounded;
    }

    /// <summary>
    /// Evaluates one constant-condition <see cref="TravelCondition"/> slice for both previews (<see cref="IRoutePolicy"/>)
    /// and live movement (<see cref="ITravelRules"/>).
    /// </summary>
    internal static TravelCondition Evaluate(
        Road road,
        RoadProfile profile,
        RoadDirection direction,
        double along,
        double moment,
        double walkLoadMultiplier,
        bool isExhausted,
        double? fatigueNow,
        Func<float, float, double, double>? weatherMultiplierAt,
        Func<float, float, double, double>? weatherSupplyUseAt = null,
        double hungerPerWorldSecond = 0d,
        double weatherHorizonSeconds = DefaultWeatherHorizonSeconds,
        bool allowNightMultiplier = true)
    {
        int segIdx = profile.SegmentIndexAt(along, direction);
        RoadSegmentPace segment = profile.Segments[segIdx];
        double? untilMetres = profile.NextBoundaryMetres(segIdx, along, road.Length, direction);

        bool night = allowNightMultiplier && IsNightAt(moment);
        double nightMult = night ? TravelCostModel.NightMultiplier : 1d;
        double fatigueMult = isExhausted ? PartyTravel.ExhaustedMultiplier : 1d;
        double loadMult = segment.Mode == LegMode.Walk && !profile.IgnoresSledLoad ? Math.Max(1d, walkLoadMultiplier) : 1d;

        Vector3 spotFeet = road.At(along, direction).Feet;
        double gameHours = moment * GameHoursPerWorldSecond;
        double weatherMult = weatherMultiplierAt is null ? 1d : Math.Max(1d, weatherMultiplierAt(spotFeet.X, spotFeet.Z, gameHours));
        double supplyUse = weatherSupplyUseAt is null ? 1d : Math.Max(1d, weatherSupplyUseAt(spotFeet.X, spotFeet.Z, gameHours));

        double totalMult = nightMult * fatigueMult * loadMult * weatherMult;
        double speed = Math.Max(MinimumSpeedMetresPerSecond, segment.BaseSpeedMetresPerSecond / totalMult);

        double fatigueRatePerSecond = PartyTravel.FatiguePerHour * GameHoursPerWorldSecond * PartyTravel.Exertion(segment.Mode);
        List<TravelCostRate> rates = [new TravelCostRate(FatigueCostKind, perMetre: 0d, perTime: fatigueRatePerSecond)];
        if (hungerPerWorldSecond > 0d)
            rates.Add(new TravelCostRate(SatietyCostKind, perMetre: 0d, perTime: hungerPerWorldSecond * supplyUse));

        double? until = null;
        if (allowNightMultiplier)
            until = NextNightBoundaryAfter(moment);

        if (weatherMultiplierAt is not null && weatherHorizonSeconds > 0d && double.IsFinite(weatherHorizonSeconds))
        {
            double weatherUntil = Math.Round(moment + weatherHorizonSeconds, RoadCourse.TimeDigits);
            if (weatherUntil <= moment) weatherUntil = moment + MinimumConditionStepSeconds;
            until = until is double u ? Math.Min(u, weatherUntil) : weatherUntil;
        }

        // When not yet exhausted and live fatigue is tracked, schedule an exact condition refresh at ExhaustedAt.
        if (!isExhausted && fatigueNow is double currentFatigue && currentFatigue < PartyTravel.ExhaustedAt && fatigueRatePerSecond > 0d)
        {
            double secondsToExhausted = (PartyTravel.ExhaustedAt - currentFatigue) / fatigueRatePerSecond;
            double exhaustedAt = Math.Round(moment + secondsToExhausted, RoadCourse.TimeDigits);
            if (exhaustedAt <= moment) exhaustedAt = moment + MinimumConditionStepSeconds;
            until = until is double u ? Math.Min(u, exhaustedAt) : exhaustedAt;
        }

        string modeLabel = segment.Mode.ToString().ToLowerInvariant();
        string weatherLabel = weatherMult > 1.05d ? ", weather" : "";
        string nightLabel = night ? ", night" : "";
        string tiredLabel = isExhausted ? ", exhausted" : "";
        string note = string.Concat(modeLabel, nightLabel, weatherLabel, tiredLabel);

        return new TravelCondition(speed, rates, until, untilMetres, note);
    }

    /// <summary>
    /// Evaluates one constant-condition <see cref="TravelCondition"/> slice over open ground (<see cref="FieldRoad"/>)
    /// using the exact same night, exhaustion, sled walk-load, weather, and cost-rate arithmetic shared between
    /// <see cref="WanderingFieldRoutePolicy.ExpectedFieldConditionAt"/> and live <see cref="ExpeditionRoads"/> (#13148, #13245).
    /// </summary>
    internal static TravelCondition EvaluateFieldPoint(
        in GroundPoint point,
        double surfaceCostFactor,
        double moment,
        double? nextBoundaryMetres,
        double walkLoadMultiplier,
        bool isExhausted,
        double? fatigueNow,
        Func<float, float, double, double>? weatherMultiplierAt,
        Func<float, float, double, double>? weatherSupplyUseAt = null,
        double hungerPerWorldSecond = 0d,
        double weatherHorizonSeconds = DefaultWeatherHorizonSeconds,
        bool allowNightMultiplier = true)
    {
        double baseSpeed = Math.Max(MinimumSpeedMetresPerSecond, OpenGroundSpeedMetresPerSecond / Math.Max(1.0d, surfaceCostFactor));
        bool night = allowNightMultiplier && IsNightAt(moment);
        double nightMult = night ? TravelCostModel.NightMultiplier : 1d;
        double fatigueMult = isExhausted ? PartyTravel.ExhaustedMultiplier : 1d;
        double loadMult = Math.Max(1d, walkLoadMultiplier);

        double gameHours = moment * GameHoursPerWorldSecond;
        double weatherMult = weatherMultiplierAt is null ? 1d : Math.Max(1d, weatherMultiplierAt(point.Feet.X, point.Feet.Z, gameHours));
        double supplyUse = weatherSupplyUseAt is null ? 1d : Math.Max(1d, weatherSupplyUseAt(point.Feet.X, point.Feet.Z, gameHours));

        double totalMult = nightMult * fatigueMult * loadMult * weatherMult;
        double speed = Math.Max(MinimumSpeedMetresPerSecond, baseSpeed / totalMult);

        double fatigueRatePerSecond = PartyTravel.FatiguePerHour * GameHoursPerWorldSecond * PartyTravel.Exertion(LegMode.Walk);
        List<TravelCostRate> rates = [new TravelCostRate(FatigueCostKind, perMetre: 0d, perTime: fatigueRatePerSecond)];
        if (hungerPerWorldSecond > 0d)
            rates.Add(new TravelCostRate(SatietyCostKind, perMetre: 0d, perTime: hungerPerWorldSecond * supplyUse));

        double? until = null;
        if (allowNightMultiplier)
            until = NextNightBoundaryAfter(moment);

        if (weatherMultiplierAt is not null && weatherHorizonSeconds > 0d && double.IsFinite(weatherHorizonSeconds))
        {
            double weatherUntil = Math.Round(moment + weatherHorizonSeconds, RoadCourse.TimeDigits);
            if (weatherUntil <= moment) weatherUntil = moment + MinimumConditionStepSeconds;
            until = until is double u ? Math.Min(u, weatherUntil) : weatherUntil;
        }

        if (!isExhausted && fatigueNow is double currentFatigue && currentFatigue < PartyTravel.ExhaustedAt && fatigueRatePerSecond > 0d)
        {
            double secondsToExhausted = (PartyTravel.ExhaustedAt - currentFatigue) / fatigueRatePerSecond;
            double exhaustedAt = Math.Round(moment + secondsToExhausted, RoadCourse.TimeDigits);
            if (exhaustedAt <= moment) exhaustedAt = moment + MinimumConditionStepSeconds;
            until = until is double u ? Math.Min(u, exhaustedAt) : exhaustedAt;
        }

        string weatherLabel = weatherMult > 1.05d ? ", weather" : "";
        string nightLabel = night ? ", night" : "";
        string tiredLabel = isExhausted ? ", exhausted" : "";
        string note = string.Concat(point.Kind, nightLabel, weatherLabel, tiredLabel);

        return new TravelCondition(speed, rates, until, nextBoundaryMetres, note);
    }

    private static double FindNightBoundary(double low, double high, bool enteringNight)
    {
        for (int i = 0; i < 48; i++)
        {
            double mid = (low + high) * 0.5d;
            bool night = WorldClock.IsNight(mid);
            if (enteringNight ? night : !night) high = mid;
            else low = mid;
        }
        return (low + high) * 0.5d;
    }
}

/// <summary>
/// What the traveller currently knows and expects when previewing routes over a <see cref="RoadNetwork"/> (#13140, #13196).
/// Strictly separates traveller belief from live physical world state in <see cref="ITravelRules"/>: undiscovered floods,
/// unknown closed crossings, or unforecast storms must never leak into <see cref="TravelKnowledge"/> until discovered.
/// </summary>
internal sealed class TravelKnowledge
{
    private readonly HashSet<string> closedGates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> gateReasons = new(StringComparer.Ordinal);
    private readonly HashSet<string> closedCrossings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> crossingReasons = new(StringComparer.Ordinal);
    private readonly HashSet<ulong> closedAreas = [];
    private ulong revision = 1;

    /// <summary>Monotonically bumps whenever any remembered gate, crossing, or area closure changes (drives <see cref="IFieldRoutePolicy.PolicyRevision"/>).</summary>
    internal ulong Revision => revision;

    /// <summary>Gates/crossings the traveller knows to be closed or impassable right now.</summary>
    internal IReadOnlyCollection<string> KnownClosedGates => closedGates;

    /// <summary>Open-ground <see cref="FieldCrossing"/> names the traveller knows to be out/closed right now.</summary>
    internal IReadOnlyCollection<string> KnownClosedCrossings => closedCrossings;

    /// <summary>Numbered <see cref="FieldArea"/> IDs the traveller knows to be closed right now.</summary>
    internal IReadOnlyCollection<ulong> KnownClosedAreas => closedAreas;

    /// <summary>Records that the traveller now knows <paramref name="gateName"/> is closed or impassable.</summary>
    internal void MarkGateClosed(string gateName, string? reason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gateName);
        bool added = closedGates.Add(gateName);
        if (!string.IsNullOrWhiteSpace(reason))
            gateReasons[gateName] = reason;
        if (added) revision++;
    }

    /// <summary>Records that the traveller now knows <paramref name="gateName"/> is open.</summary>
    internal void MarkGateOpen(string gateName)
    {
        bool removed = closedGates.Remove(gateName);
        gateReasons.Remove(gateName);
        if (removed) revision++;
    }

    /// <summary>Records that the traveller now knows open-ground crossing <paramref name="crossingName"/> is closed or washed out.</summary>
    internal void MarkCrossingClosed(string crossingName, string? reason = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(crossingName);
        bool added = closedCrossings.Add(crossingName);
        if (!string.IsNullOrWhiteSpace(reason))
            crossingReasons[crossingName] = reason;
        if (added) revision++;
    }

    /// <summary>Records that the traveller now knows open-ground crossing <paramref name="crossingName"/> is passable.</summary>
    internal void MarkCrossingOpen(string crossingName)
    {
        bool removed = closedCrossings.Remove(crossingName);
        crossingReasons.Remove(crossingName);
        if (removed) revision++;
    }

    /// <summary>Records that the traveller now knows hazard/closure area <paramref name="areaId"/> is closed.</summary>
    internal void MarkAreaClosed(ulong areaId)
    {
        if (areaId == 0) throw new ArgumentOutOfRangeException(nameof(areaId), "FieldArea ID must be non-zero.");
        if (closedAreas.Add(areaId)) revision++;
    }

    /// <summary>Records that the traveller now knows hazard/closure area <paramref name="areaId"/> is open.</summary>
    internal void MarkAreaOpen(ulong areaId)
    {
        if (closedAreas.Remove(areaId)) revision++;
    }

    /// <summary>Clears all remembered gate, crossing, and area closures.</summary>
    internal void Clear()
    {
        bool any = closedGates.Count > 0 || closedCrossings.Count > 0 || closedAreas.Count > 0;
        closedGates.Clear();
        gateReasons.Clear();
        closedCrossings.Clear();
        crossingReasons.Clear();
        closedAreas.Clear();
        if (any) revision++;
    }

    /// <summary>Restores saved known closed gates, crossings, and areas.</summary>
    internal void Restore(IEnumerable<string>? gates, IEnumerable<string>? crossings = null, IEnumerable<ulong>? areas = null)
    {
        closedGates.Clear();
        gateReasons.Clear();
        closedCrossings.Clear();
        crossingReasons.Clear();
        closedAreas.Clear();
        if (gates is not null)
        {
            foreach (string gate in gates)
                if (!string.IsNullOrWhiteSpace(gate)) closedGates.Add(gate);
        }
        if (crossings is not null)
        {
            foreach (string crossing in crossings)
                if (!string.IsNullOrWhiteSpace(crossing)) closedCrossings.Add(crossing);
        }
        if (areas is not null)
        {
            foreach (ulong areaId in areas)
                if (areaId != 0) closedAreas.Add(areaId);
        }
        revision++;
    }

    /// <summary>Whether the traveller believes <paramref name="gateName"/> is closed.</summary>
    internal bool KnowsClosed(string gateName, out string? whyNot)
    {
        if (closedGates.Contains(gateName))
        {
            whyNot = gateReasons.TryGetValue(gateName, out string? reason) ? reason : $"{gateName} is known to be closed.";
            return true;
        }
        whyNot = null;
        return false;
    }

    /// <summary>Whether the traveller believes open-ground crossing <paramref name="crossingName"/> is closed.</summary>
    internal bool KnowsCrossingClosed(string crossingName, out string? whyNot)
    {
        if (closedCrossings.Contains(crossingName))
        {
            whyNot = crossingReasons.TryGetValue(crossingName, out string? reason) ? reason : $"{crossingName} is known to be out.";
            return true;
        }
        whyNot = null;
        return false;
    }

    /// <summary>Whether the traveller knows closed area <paramref name="areaId"/>.</summary>
    internal bool KnowsAreaClosed(ulong areaId) => closedAreas.Contains(areaId);
}

/// <summary>
/// Read-only <see cref="IRoutePolicy"/> evaluating Wandering Years' permissions (boat capability, frontier bounds),
/// traveller gate knowledge (<see cref="TravelKnowledge"/>), and expected weather/night/fatigue/load conditions (#13140, #13196).
/// Never mutates clock, land, supplies, or travel state.
/// </summary>
internal sealed class WanderingRoutePolicy : IRoutePolicy
{
    private readonly IReadOnlyDictionary<string, RoadProfile> profiles;
    private readonly TravelKnowledge knowledge;
    private readonly BoatSpec? boat;
    private readonly bool hasBoat;
    private readonly double walkLoadMultiplier;
    private readonly double startingFatigue;
    private readonly bool startingExhausted;
    private readonly Func<float, float, double, double>? forecastWeatherMultiplier;
    private readonly Func<float, float, double, double>? forecastSupplyUse;
    private readonly double hungerPerWorldSecond;
    private readonly Func<Vector2, string?>? boundRefusal;
    private readonly Func<string, double, string?>? knownGateRefusal;
    private readonly Func<double, double, IReadOnlyList<TravelCost>, double>? customScore;
    private readonly double weatherHorizonSeconds;
    private readonly bool allowNightMultiplier;

    internal WanderingRoutePolicy(
        IReadOnlyDictionary<string, RoadProfile> profiles,
        TravelKnowledge knowledge,
        BoatSpec? boat = null,
        bool hasBoat = false,
        double walkLoadMultiplier = 1d,
        double startingFatigue = 0d,
        Func<float, float, double, double>? forecastWeatherMultiplier = null,
        Func<float, float, double, double>? forecastSupplyUse = null,
        double hungerPerWorldSecond = 0d,
        Func<Vector2, string?>? boundRefusal = null,
        Func<string, double, string?>? knownGateRefusal = null,
        Func<double, double, IReadOnlyList<TravelCost>, double>? customScore = null,
        double weatherHorizonSeconds = TravelConditionModel.DefaultWeatherHorizonSeconds,
        bool allowNightMultiplier = true)
    {
        this.profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        this.knowledge = knowledge ?? throw new ArgumentNullException(nameof(knowledge));
        this.boat = boat;
        this.hasBoat = hasBoat && boat is not null;
        this.walkLoadMultiplier = Math.Max(1d, walkLoadMultiplier);
        this.startingFatigue = Math.Clamp(startingFatigue, 0d, PartyTravel.MaximumFatigue);
        startingExhausted = this.startingFatigue >= PartyTravel.ExhaustedAt;
        this.forecastWeatherMultiplier = forecastWeatherMultiplier;
        this.forecastSupplyUse = forecastSupplyUse;
        this.hungerPerWorldSecond = Math.Max(0d, hungerPerWorldSecond);
        this.boundRefusal = boundRefusal;
        this.knownGateRefusal = knownGateRefusal;
        this.customScore = customScore;
        this.weatherHorizonSeconds = weatherHorizonSeconds;
        this.allowNightMultiplier = allowNightMultiplier;
    }

    public bool MayUse(RouteLeg leg, out string? whyNot)
    {
        if (profiles.TryGetValue(leg.Road.Name, out RoadProfile? profile))
        {
            if (profile.RequiresBoat && !hasBoat)
            {
                whyNot = $"'{leg.Road.Name}' requires a boat.";
                return false;
            }
            if (profile.RequiresUpstreamBoat && boat is { Upstream: false })
            {
                whyNot = $"A {boat.Name} cannot go upstream along '{leg.Road.Name}'.";
                return false;
            }
            if (profile.RequiresPortageBoat && boat is { Portages: false })
            {
                whyNot = $"A {boat.Name} cannot be portaged along '{leg.Road.Name}'.";
                return false;
            }
        }

        if (boundRefusal is not null)
        {
            Vector3 end = leg.Road.At(leg.ToMetres, leg.Direction).Feet;
            if (boundRefusal(new Vector2(end.X, end.Z)) is string refused)
            {
                whyNot = refused;
                return false;
            }
        }

        whyNot = null;
        return true;
    }

    public bool KnownMayPass(Road road, Gate gate, double moment, out string? whyNot)
    {
        if (knowledge.KnowsClosed(gate.Name, out whyNot))
            return false;
        if (knownGateRefusal?.Invoke(gate.Name, moment) is string refused)
        {
            whyNot = refused;
            return false;
        }
        whyNot = null;
        return true;
    }

    public TravelCondition ExpectedConditionAt(Road road, RoadDirection direction, double along, double moment)
    {
        RoadProfile profile = profiles.TryGetValue(road.Name, out RoadProfile? found)
            ? found
            : DefaultWalkProfile(road);
        return TravelConditionModel.Evaluate(
            road,
            profile,
            direction,
            along,
            moment,
            walkLoadMultiplier,
            startingExhausted,
            fatigueNow: null,
            forecastWeatherMultiplier,
            forecastSupplyUse,
            hungerPerWorldSecond,
            weatherHorizonSeconds,
            allowNightMultiplier);
    }

    public IReadOnlyList<TravelCost>? ExpectedEntryCosts(RouteLeg leg, double moment)
    {
        if (!profiles.TryGetValue(leg.Road.Name, out RoadProfile? profile) || !(profile.LaunchEntryHours > 0d))
            return null;
        return [new TravelCost(TravelConditionModel.HandlingCostKind, profile.LaunchEntryHours)];
    }

    public double Score(double duration, double distance, IReadOnlyList<TravelCost> costs) =>
        customScore is null ? duration : customScore(duration, distance, costs);

    private static RoadProfile DefaultWalkProfile(Road road) => new(
        road.Name,
        LegMode.Walk,
        RequiresBoat: false,
        RequiresUpstreamBoat: false,
        RequiresPortageBoat: false,
        Segments: [new RoadSegmentPace(0d, road.Length, TravelConditionModel.OpenGroundSpeedMetresPerSecond, LegMode.Walk)]);
}

/// <summary>Result of constructing an immutable <see cref="RoadNetwork"/> alongside its Wandering <see cref="RoadProfile"/> map (#13196).</summary>
internal sealed record ExpeditionRoadGraph(
    RoadNetwork Network,
    IReadOnlyDictionary<string, RoadProfile> Profiles,
    IReadOnlyDictionary<string, Road> RoadsByName,
    OnRoad? StartPoint = null,
    OnRoad? DestinationPoint = null)
{
    /// <summary>Whether <paramref name="preview"/> uses any boat-required or water leg in this graph (#13196 R13196-7).</summary>
    internal bool IsBoatPreview(RoutePreview? preview)
    {
        if (preview is null) return false;
        for (int i = 0; i < preview.Legs.Count; i++)
        {
            string roadName = preview.Legs[i].Leg.Road.Name;
            if (Profiles.TryGetValue(roadName, out RoadProfile? profile)
                && (profile.RequiresBoat || profile.PrimaryMode != LegMode.Walk))
            {
                return true;
            }
        }
        return false;
    }
}

/// <summary>
/// Converts Wandering Years' overland routes (<see cref="TravelRoute"/>), river/boat plans (<see cref="RiverRouter"/>),
/// and continental <see cref="TrailPaths"/> into immutable <see cref="RoadNetwork"/> graphs for <see cref="RustyWorlds.Roads"/>
/// without mutating land, clock, or supplies (#13140, #13196).
/// </summary>
internal static class ExpeditionRoadNetwork
{
    internal const string DefaultPlace = "land";
    internal const string StartPlaceName = "start";
    private const double MinSegmentMetres = 1e-4;
    private const double SameSpeedTolerance = 1e-5;
    private const double JunctionSnapMetres = 0.05;

    /// <summary>
    /// Converts one <see cref="TravelRoute"/> (walk-only or mixed walk/boat) into connected <see cref="Road"/>s
    /// split by contiguous <see cref="LegMode"/> stretches, preserving exact 3D ground heights and segment speeds.
    /// </summary>
    internal static (IReadOnlyList<Road> Roads, IReadOnlyDictionary<string, RoadProfile> Profiles, IReadOnlyList<RouteLeg> Legs) BuildLegsFromRoute(
        TravelRoute route,
        string roadPrefix,
        Func<double, double, double>? heightAt = null,
        string place = DefaultPlace,
        IReadOnlyDictionary<int, IReadOnlyList<Gate>>? gatesByModeRun = null,
        bool ignoresSledLoad = false)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentException.ThrowIfNullOrWhiteSpace(roadPrefix);
        if (route.Points.Length < 2 || route.LegHours.Length == 0)
            return ([], new Dictionary<string, RoadProfile>(StringComparer.Ordinal), []);

        List<Road> roads = [];
        Dictionary<string, RoadProfile> profiles = new(StringComparer.Ordinal);
        List<RouteLeg> legs = [];

        // Group consecutive segments sharing the same LegMode into one Road per contiguous stretch.
        int segCount = Math.Min(route.Points.Length - 1, route.LegHours.Length);
        int runIndex = 0;
        int i = 0;
        double carriedZeroLengthHours = 0d;

        while (i < segCount)
        {
            LegMode mode = route.Mode(i);
            List<Vector3> runPoints = [];
            List<RoadSegmentPace> paces = [];
            double accMetres = 0d;
            int refinedInRun = 0;

            int runStart = i;
            while (i < segCount && route.Mode(i) == mode)
            {
                Vector2 a2 = route.Points[i];
                Vector2 b2 = route.Points[i + 1];
                double flatDist = Vector2.Distance(a2, b2);
                double legHours = Math.Max(0d, route.LegHours[i]);

                if (flatDist <= MinSegmentMetres)
                {
                    carriedZeroLengthHours += legHours;
                    i++;
                    continue;
                }

                double totalHours = legHours + carriedZeroLengthHours;
                carriedZeroLengthHours = 0d;
                double worldSeconds = Math.Max(totalHours * TravelConditionModel.WorldSecondsPerGameHour, 1e-6);
                double baseSpeed = Math.Max(TravelConditionModel.MinimumSpeedMetresPerSecond, flatDist / worldSeconds);

                Vector3 a3 = Lift(a2, heightAt);
                Vector3 b3 = Lift(b2, heightAt);
                if (runPoints.Count == 0)
                    runPoints.Add(a3);
                else if (RoadFlat(runPoints[^1], a3) > MinSegmentMetres)
                    runPoints.Add(a3);
                runPoints.Add(b3);

                double segStart = accMetres;
                double segEnd = accMetres + flatDist;
                accMetres = segEnd;
                if (i < route.RefinedLegs) refinedInRun++;

                if (paces.Count > 0
                    && paces[^1].Mode == mode
                    && Math.Abs(paces[^1].BaseSpeedMetresPerSecond - baseSpeed) <= SameSpeedTolerance)
                {
                    paces[^1] = paces[^1] with { EndMetres = segEnd };
                }
                else
                {
                    paces.Add(new RoadSegmentPace(segStart, segEnd, baseSpeed, mode));
                }

                i++;
            }

            if (runPoints.Count < 2 || accMetres <= MinSegmentMetres)
                continue;

            string roadName = string.Create(CultureInfo.InvariantCulture, $"{roadPrefix}:leg-{runIndex}:{mode.ToString().ToLowerInvariant()}");
            IEnumerable<Gate> gates = gatesByModeRun is not null && gatesByModeRun.TryGetValue(runIndex, out IReadOnlyList<Gate>? runGates)
                ? runGates
                : [];
            Road road = new(roadName, place, runPoints, gates);

            // Clamp final pace segment to road.Length so rounding never mismatches Road.Length.
            if (paces.Count > 0)
                paces[^1] = paces[^1] with { EndMetres = road.Length };

            bool requiresBoat = mode is LegMode.Paddle or LegMode.Drift or LegMode.Line or LegMode.Portage;
            bool requiresUpstream = mode is LegMode.Paddle or LegMode.Line;
            bool requiresPortage = mode == LegMode.Portage;

            RoadProfile profile = new(
                roadName,
                mode,
                requiresBoat,
                requiresUpstream,
                requiresPortage,
                paces,
                RefinedLegs: refinedInRun,
                IgnoresSledLoad: ignoresSledLoad);

            roads.Add(road);
            profiles[roadName] = profile;
            string? viaJunction = i < segCount
                ? string.Create(CultureInfo.InvariantCulture, $"{roadPrefix}:j-{runIndex}")
                : null;
            legs.Add(new RouteLeg(road, 0d, road.Length, RoadDirection.Forward, viaJunction));
            runIndex++;
        }

        // Remove dangling ViaJunction on the last emitted leg if trailing segments were degenerate.
        if (legs.Count > 0 && legs[^1].ViaJunction is not null)
        {
            RouteLeg last = legs[^1];
            legs[^1] = new RouteLeg(last.Road, last.FromMetres, last.ToMetres, last.Direction, viaJunction: null);
        }

        return (roads, profiles, legs);
    }

    /// <summary>
    /// Builds an immutable <see cref="RoadNetwork"/> containing Wandering's candidate route(s) between start and destination:
    /// an overland walking route and an optional mixed walk/water boat route sharing start and destination junctions, so
    /// <see cref="RoadNetwork.Routes(OnRoad, string, double, IRoutePolicy, int)"/> prices and ranks both with one sum (#13140).
    /// </summary>
    internal static ExpeditionRoadGraph BuildForTrip(
        string destinationName,
        TravelRoute? walkRoute,
        TravelRoute? boatRoute = null,
        Func<double, double, double>? heightAt = null,
        string place = DefaultPlace,
        string prefix = "trip",
        IReadOnlyDictionary<int, IReadOnlyList<Gate>>? walkGates = null,
        IReadOnlyDictionary<int, IReadOnlyList<Gate>>? boatGates = null,
        bool boatIgnoresSledLoad = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationName);

        List<Road> allRoads = [];
        Dictionary<string, RoadProfile> allProfiles = new(StringComparer.Ordinal);
        Dictionary<string, Road> roadsByName = new(StringComparer.Ordinal);
        List<RoadJunction> junctions = [];
        List<OnRoad> startLinks = [];
        List<OnRoad> endLinks = [];

        void AddRouteBranch(TravelRoute? route, string branchPrefix, IReadOnlyDictionary<int, IReadOnlyList<Gate>>? gates, bool ignoresSledLoad)
        {
            if (route is null) return;
            var built = BuildLegsFromRoute(route, branchPrefix, heightAt, place, gates, ignoresSledLoad);
            if (built.Roads.Count == 0) return;

            for (int r = 0; r < built.Roads.Count; r++)
            {
                Road road = built.Roads[r];
                allRoads.Add(road);
                roadsByName[road.Name] = road;
                allProfiles[road.Name] = built.Profiles[road.Name];

                if (r > 0)
                {
                    Road prev = built.Roads[r - 1];
                    string jName = string.Create(CultureInfo.InvariantCulture, $"{branchPrefix}:j-{r - 1}");
                    junctions.Add(new RoadJunction(jName, [new OnRoad(prev, prev.Length), new OnRoad(road, 0d)]));
                }
            }

            startLinks.Add(new OnRoad(built.Roads[0], 0d));
            endLinks.Add(new OnRoad(built.Roads[^1], built.Roads[^1].Length));
        }

        AddRouteBranch(walkRoute, $"{prefix}:walk", walkGates, ignoresSledLoad: false);
        AddRouteBranch(boatRoute, $"{prefix}:boat", boatGates, ignoresSledLoad: boatIgnoresSledLoad);

        if (allRoads.Count == 0)
        {
            return new ExpeditionRoadGraph(new RoadNetwork([]), allProfiles, roadsByName);
        }

        if (startLinks.Count >= 2)
            junctions.Add(new RoadJunction($"{prefix}:start-fork", startLinks));
        if (endLinks.Count >= 2)
            junctions.Add(new RoadJunction($"{prefix}:goal-merge", endLinks));

        OnRoad startPos = startLinks[0];
        OnRoad destPos = endLinks[0];
        List<RoadPlace> places =
        [
            new RoadPlace(StartPlaceName, startPos),
        ];
        if (!string.Equals(destinationName, StartPlaceName, StringComparison.Ordinal))
            places.Add(new RoadPlace(destinationName, destPos));

        RoadNetwork network = new(allRoads, junctions, places);
        return new ExpeditionRoadGraph(network, allProfiles, roadsByName, startPos, destPos);
    }

    /// <summary>
    /// Builds an immutable <see cref="RoadNetwork"/> directly from a generated continent's <see cref="TrailPaths"/>:
    /// each merged trail stretch becomes a <see cref="Road"/> with ground heights and terrain-weighted segment speeds,
    /// every shared crossroads/settlement node becomes a <see cref="RoadJunction"/>, every anchored settlement becomes a
    /// named <see cref="RoadPlace"/>, and optional river crossings become <see cref="Gate"/>s (#13140, #13196).
    /// </summary>
    internal static ExpeditionRoadGraph FromTrails(
        WorldMap map,
        TrailPaths trails,
        TravelCostModel cost,
        Func<double, double, double>? heightAt = null,
        Func<double, double, string?>? gateAt = null,
        string place = DefaultPlace)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(trails);
        ArgumentNullException.ThrowIfNull(cost);

        Func<double, double, double> lift = heightAt ?? ((x, z) => map.Sample(x, z).Elevation);

        List<Road> roads = [];
        Dictionary<string, RoadProfile> profiles = new(StringComparer.Ordinal);
        Dictionary<string, Road> roadsByName = new(StringComparer.Ordinal);

        // Track endpoints grouped by quantized coordinates so meeting trail stretches form RoadJunctions.
        Dictionary<(long Qx, long Qz), List<OnRoad>> endpointGroups = [];

        static (long Qx, long Qz) Quantize(Vector3 p) =>
            ((long)Math.Round(p.X / JunctionSnapMetres), (long)Math.Round(p.Z / JunctionSnapMetres));

        void AddEndpoint(Vector3 p, OnRoad link)
        {
            (long Qx, long Qz) key = Quantize(p);
            if (!endpointGroups.TryGetValue(key, out List<OnRoad>? list))
                endpointGroups[key] = list = [];
            if (!list.Any(existing => existing.Road == link.Road && Math.Abs(existing.Metres - link.Metres) <= 1e-6))
                list.Add(link);
        }

        IReadOnlyList<TrailPath> paths = trails.Paths;
        for (int pIdx = 0; pIdx < paths.Count; pIdx++)
        {
            (double X, double Z)[] pts = paths[pIdx].Points;
            if (pts.Length < 2) continue;

            List<Vector3> vertices = [];
            List<RoadSegmentPace> paces = [];
            List<Gate> gates = [];
            HashSet<string> usedGateNames = new(StringComparer.Ordinal);
            double accMetres = 0d;

            for (int k = 0; k < pts.Length; k++)
            {
                Vector3 v = new((float)pts[k].X, (float)lift(pts[k].X, pts[k].Z), (float)pts[k].Z);
                if (vertices.Count == 0)
                {
                    vertices.Add(v);
                    continue;
                }

                double seg = RoadFlat(vertices[^1], v);
                if (seg <= MinSegmentMetres) continue;

                double midX = (vertices[^1].X + v.X) * 0.5d;
                double midZ = (vertices[^1].Z + v.Z) * 0.5d;
                double mult = Math.Max(1d, cost.MultiplierAt(new Vector2((float)midX, (float)midZ)));
                double baseSpeed = Math.Max(TravelConditionModel.MinimumSpeedMetresPerSecond,
                    TravelConditionModel.OpenGroundSpeedMetresPerSecond / mult);

                double segStart = accMetres;
                double segEnd = accMetres + seg;
                accMetres = segEnd;
                vertices.Add(v);

                if (paces.Count > 0 && Math.Abs(paces[^1].BaseSpeedMetresPerSecond - baseSpeed) <= SameSpeedTolerance)
                    paces[^1] = paces[^1] with { EndMetres = segEnd };
                else
                    paces.Add(new RoadSegmentPace(segStart, segEnd, baseSpeed, LegMode.Walk));

                if (gateAt is not null && gateAt(midX, midZ) is string gateName && !string.IsNullOrWhiteSpace(gateName)
                    && usedGateNames.Add(gateName))
                {
                    gates.Add(new Gate(gateName, (segStart + segEnd) * 0.5d));
                }
            }

            if (vertices.Count < 2 || accMetres <= MinSegmentMetres) continue;

            string roadName = string.Create(CultureInfo.InvariantCulture, $"trail:{pIdx}");
            Road road = new(roadName, place, vertices, gates);
            if (paces.Count > 0) paces[^1] = paces[^1] with { EndMetres = road.Length };

            RoadProfile profile = new(
                roadName,
                LegMode.Walk,
                RequiresBoat: false,
                RequiresUpstreamBoat: false,
                RequiresPortageBoat: false,
                Segments: paces);

            roads.Add(road);
            roadsByName[roadName] = road;
            profiles[roadName] = profile;

            AddEndpoint(road.Points[0], new OnRoad(road, 0d));
            AddEndpoint(road.Points[^1], new OnRoad(road, road.Length));
        }

        List<RoadJunction> junctions = [];
        int junctionOrdinal = 0;
        foreach (var pair in endpointGroups.OrderBy(e => e.Key.Qx).ThenBy(e => e.Key.Qz))
        {
            if (pair.Value.Count < 2) continue;
            string jName = string.Create(CultureInfo.InvariantCulture, $"trail-junction:{junctionOrdinal++}");
            junctions.Add(new RoadJunction(jName, pair.Value));
        }

        // Build temporary network without places to resolve nearest road positions for every settlement anchor cleanly.
        RoadNetwork baseNet = new(roads, junctions);
        List<RoadPlace> roadPlaces = [];
        LandGrid grid = trails.Network.Grid;
        foreach ((string settlementKey, int node) in trails.Network.Places.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            double sx = grid.X(node);
            double sz = grid.Z(node);
            Spot spot = new(place, new Vector3((float)sx, (float)lift(sx, sz), (float)sz));
            if (baseNet.Nearest(spot) is OnRoad nearest)
                roadPlaces.Add(new RoadPlace(settlementKey, nearest));
        }

        RoadNetwork full = new(roads, junctions, roadPlaces);
        return new ExpeditionRoadGraph(full, profiles, roadsByName);
    }

    /// <summary>
    /// Projects any <see cref="RoutePreview"/> (including mixed <see cref="FieldRoad"/> open-ground legs and permanent
    /// <see cref="RoadNetwork"/> legs) into a <see cref="TravelRoute"/> for <see cref="PartyTravel"/> and map drawing (#13148, #13245).
    /// </summary>
    internal static TravelRoute? ToTravelRoute(
        RoutePreview preview,
        string destination,
        IReadOnlyDictionary<string, RoadProfile>? profiles = null,
        IOpenGround? openGround = null,
        int refinedLegs = 0,
        bool haulingSled = false)
    {
        ArgumentNullException.ThrowIfNull(preview);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        if (preview.Legs.Count == 0) return null;

        List<Vector2> pts = [];
        List<double> hours = [];
        List<LegMode> modes = [];

        for (int i = 0; i < preview.Legs.Count; i++)
        {
            RouteLeg leg = preview.Legs[i].Leg;
            Road road = leg.Road;
            double startM = leg.FromMetres;
            double endM = leg.ToMetres;
            if (Math.Abs(endM - startM) <= 1e-4) continue;

            RoadProfile? profile = profiles is not null && profiles.TryGetValue(road.Name, out RoadProfile? p) ? p : null;
            double lowM = Math.Min(startM, endM);
            double highM = Math.Max(startM, endM);
            List<double> marks = [startM, endM];

            IReadOnlyList<Vector3> roadPts = road.Points;
            double cumulative = 0d;
            for (int k = 1; k < roadPts.Count; k++)
            {
                cumulative += RoadFlat(roadPts[k - 1], roadPts[k]);
                if (cumulative > lowM + 1e-4 && cumulative < highM - 1e-4)
                    marks.Add(cumulative);
            }
            if (profile is { Segments.Count: > 0 })
            {
                for (int s = 0; s < profile.Segments.Count; s++)
                {
                    if (profile.Segments[s].StartMetres > lowM + 1e-4 && profile.Segments[s].StartMetres < highM - 1e-4)
                        marks.Add(profile.Segments[s].StartMetres);
                    if (profile.Segments[s].EndMetres > lowM + 1e-4 && profile.Segments[s].EndMetres < highM - 1e-4)
                        marks.Add(profile.Segments[s].EndMetres);
                }
            }

            if (leg.Direction == RoadDirection.Forward) marks.Sort();
            else marks.Sort((a, b) => b.CompareTo(a));

            double prevM = marks[0];
            for (int m = 1; m < marks.Count; m++)
            {
                double nextM = marks[m];
                double dist = Math.Abs(nextM - prevM);
                if (dist <= 1e-4) continue;

                Spot aSpot = road.At(prevM, leg.Direction);
                Spot bSpot = road.At(nextM, leg.Direction);
                Vector2 a = new(aSpot.Feet.X, aSpot.Feet.Z);
                Vector2 b = new(bSpot.Feet.X, bSpot.Feet.Z);

                double midM = (prevM + nextM) * 0.5d;
                LegMode segMode = LegMode.Walk;
                double baseSpeed;
                if (profile is { Segments.Count: > 0 })
                {
                    RoadSegmentPace pace = profile.Segments[profile.SegmentIndexAt(midM, leg.Direction)];
                    segMode = pace.Mode;
                    baseSpeed = pace.BaseSpeedMetresPerSecond;
                }
                else if (FieldRoad.IsFieldRoad(road) && openGround is not null)
                {
                    Spot midSpot = road.At(midM, leg.Direction);
                    double costFactor = SampleFieldCostFactor(openGround, midSpot.Feet, haulingSled);
                    baseSpeed = Math.Max(TravelConditionModel.MinimumSpeedMetresPerSecond,
                        TravelConditionModel.OpenGroundSpeedMetresPerSecond / costFactor);
                }
                else
                {
                    baseSpeed = TravelConditionModel.OpenGroundSpeedMetresPerSecond;
                }

                if (pts.Count == 0)
                {
                    pts.Add(a);
                }
                else if (Vector2.Distance(pts[^1], a) > 0.1f)
                {
                    double gap = Vector2.Distance(pts[^1], a);
                    pts.Add(a);
                    hours.Add((gap / Math.Max(baseSpeed, TravelConditionModel.MinimumSpeedMetresPerSecond)) * TravelConditionModel.GameHoursPerWorldSecond);
                    modes.Add(segMode);
                }

                pts.Add(b);
                hours.Add((dist / Math.Max(baseSpeed, TravelConditionModel.MinimumSpeedMetresPerSecond)) * TravelConditionModel.GameHoursPerWorldSecond);
                modes.Add(segMode);
                prevM = nextM;
            }
        }

        if (pts.Count < 2 || hours.Count == 0) return null;
        return new TravelRoute(destination, [.. pts], [.. hours], refinedLegs, [.. modes]);
    }

    internal static double SampleFieldCostFactor(IOpenGround ground, Vector3 feet, bool haulingSled = false)
    {
        WanderingOpenGround.SurfaceSampleBuffer buf = default;
        int count = ground.SurfacesAt(feet.X, feet.Z, buf);
        if (count == 0) return 1.0;
        int best = 0;
        float bestDiff = MathF.Abs(buf[0].Elevation - feet.Y);
        for (int i = 1; i < count; i++)
        {
            float diff = MathF.Abs(buf[i].Elevation - feet.Y);
            if (diff < bestDiff) { bestDiff = diff; best = i; }
        }
        return WanderingOpenGround.CostFactorForKind(buf[best].Kind, ground, feet, haulingSled);
    }

    private static Vector3 Lift(Vector2 p, Func<double, double, double>? heightAt) =>
        new(p.X, heightAt is null ? 0f : (float)heightAt(p.X, p.Y), p.Y);

    private static double RoadFlat(Vector3 a, Vector3 b)
    {
        double dx = (double)b.X - a.X;
        double dz = (double)b.Z - a.Z;
        return Math.Sqrt((dx * dx) + (dz * dz));
    }
}
