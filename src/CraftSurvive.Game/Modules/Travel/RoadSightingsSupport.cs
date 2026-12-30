using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Actors;
using RustyWorlds.Noticing;
using RustyWorlds.Roads;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Travel;

/// <summary>
/// Named constants and pure terrain/visibility/formatting helpers for Wandering Years'
/// <see cref="RoadSightings"/> integration (#13149, #13245).
/// </summary>
internal static class RoadSightingRules
{
    /// <summary>Canonical <see cref="Knowledge"/> holder ID for the player.</summary>
    internal const string PlayerHolder = "player";

    /// <summary>Canonical <see cref="Knowledge"/> holder ID for posted roadside dispatches.</summary>
    internal const string DispatchHolder = "dispatch";

    /// <summary>Default scout source name for dated dispatches.</summary>
    internal const string ScoutSource = "scout";

    /// <summary>Account "what" token stored in <see cref="Knowledge"/> for direct road sightings.</summary>
    internal const string SpottedWhat = "road-spotted";

    /// <summary>Account "what" token stored in <see cref="Knowledge"/> for road track traces.</summary>
    internal const string TracksWhat = "road-tracks";

    /// <summary>Account "what" token stored in <see cref="Knowledge"/> for dated road dispatches.</summary>
    internal const string DispatchWhat = "road-dispatch";

    /// <summary>Trace kind stored in <see cref="Traces"/> matching <c>WanderingNoticingIds.TraceTracks</c>.</summary>
    internal const string TraceTracksKind = "tracks";

    /// <summary>Explicit world-clock sampling interval for road sighting watches (2 s = 2.4 game minutes).</summary>
    internal const double DefaultCheckEverySeconds = 2.0d;

    /// <summary>Default geometric sighting range for road travellers (metres).</summary>
    internal const double DefaultSightingRangeMetres = 140d;

    /// <summary>Default hysteresis exit distance for road sighting watches (metres).</summary>
    internal const double DefaultSightingExitRangeMetres = 160d;

    /// <summary>Default geometric trigger radius for road track <see cref="TraceWatch"/>es (metres).</summary>
    internal const double DefaultTraceRangeMetres = 18d;

    /// <summary>Default hysteresis exit distance for road track <see cref="TraceWatch"/>es (metres).</summary>
    internal const double DefaultTraceExitRangeMetres = 24d;

    /// <summary>Small inset applied to a trace's geometric <see cref="RangeWatch"/> trigger radius so float32 <see cref="Vector3"/> interpolation never lands just outside <see cref="TraceWatch.WithinMetres"/>.</summary>
    internal const double TraceTriggerInsetMetres = 0.05d;

    /// <summary>Default lifetime of standalone road track traces (3 game hours = 150 world seconds).</summary>
    internal const double DefaultTraceLifetimeSeconds = WorldClock.DaySeconds / 8d;

    /// <summary>Minimum remaining trace strength required for <see cref="ISightingRules.OnTrace"/> to find tracks.</summary>
    internal const float MinTraceFoundStrength = 0.15f;

    /// <summary>Trace strength above which found tracks report <see cref="Sure.Fairly"/> rather than <see cref="Sure.Hardly"/>.</summary>
    internal const float FairlySureTraceStrength = 0.50f;

    /// <summary>Initial spatial uncertainty for found road track traces (metres).</summary>
    internal const float TrackFoundWithinMetres = 4f;

    /// <summary>Memory duration for direct road sightings and tracks when using standalone <see cref="DefaultRoadKnowingRules"/>.</summary>
    internal const double DefaultMemorySeconds = WorldClock.DaySeconds;

    /// <summary>Memory duration for dated dispatches when using standalone <see cref="DefaultRoadKnowingRules"/>.</summary>
    internal const double DefaultDispatchMemorySeconds = 2d * WorldClock.DaySeconds;

    /// <summary>Uncertainty drift speed (metres per world-clock second) once sight of a moving road party is lost.</summary>
    internal const float MovingDriftMetresPerSecond = 4.0f;

    /// <summary>Spatial blur radius (metres) for remembered moving road sightings.</summary>
    internal const float MovingBlurMetres = 24f;

    /// <summary>Observer eye elevation above ground for coarse terrain line-of-sight checks.</summary>
    internal const float ObserverEyeHeightMetres = 1.65f;

    /// <summary>Target crown elevation above ground for coarse terrain line-of-sight checks.</summary>
    internal const float TargetHeightMetres = 1.60f;

    /// <summary>Horizontal probe stride for terrain ridge occlusion checks (metres).</summary>
    internal const double TerrainLosStepMetres = 8d;

    /// <summary>Upper bound on intermediate ridge probes per line-of-sight check.</summary>
    internal const int TerrainLosMaxSamples = 32;

    /// <summary>Vertical clearance margin before terrain counts as occluding line of sight (metres).</summary>
    internal const float TerrainLosClearanceMetres = 0.30f;

    /// <summary>Minimum night visibility multiplier relative to full daylight.</summary>
    internal const double NightVisibilityFloor = 0.35d;

    /// <summary>Minimum weather visibility multiplier in heavy storm/fog.</summary>
    internal const double WeatherVisibilityFloor = 0.20d;

    /// <summary>Share of effective sight range inside which direct spotting is <see cref="Sure.Certain"/>.</summary>
    internal const double CertainSightShare = 0.65d;

    /// <summary>Initial spatial uncertainty when sighting near the outer edge of visibility or in poor weather/night.</summary>
    internal const float MarginalSightWithinMetres = 6f;

    /// <summary>Biome canopy/cover multiplier applied to direct map sighting range.</summary>
    internal static double BiomeSightFactor(MapBiome biome) => biome switch
    {
        MapBiome.Rainforest => 0.40d,
        MapBiome.TemperateForest or MapBiome.BorealForest => 0.55d,
        MapBiome.Shrubland => 0.75d,
        MapBiome.Alpine => 0.90d,
        _ => 1.0d,
    };

    /// <summary>Daylight visibility factor at world-clock <paramref name="moment"/>.</summary>
    internal static double DaylightFactor(double moment, bool allowNightPenalty)
    {
        if (!allowNightPenalty) return 1.0d;
        double daylight = WorldClock.Daylight(TravelConditionModel.DayFractionOf(moment));
        return NightVisibilityFloor + ((1d - NightVisibilityFloor) * Math.Clamp(daylight, 0d, 1d));
    }

    /// <summary>
    /// Evaluates terrain- and visibility-gated line of sight between <paramref name="observer"/> and <paramref name="target"/>
    /// without requiring fine terrain chunks to be resident (#13149, #13245).
    /// </summary>
    internal static SightingCheck EvaluateVisibility(
        in Spot observer,
        in Spot target,
        double moment,
        double baseVisualRange,
        Func<double, double, double>? heightAt,
        Func<double, double, MapBiome>? biomeAt,
        Func<float, float, double, double>? weatherSightAt,
        bool allowNightPenalty,
        double observerRangeFactor = 1.0d)
    {
        if (!string.Equals(observer.Place, target.Place, StringComparison.Ordinal))
            return SightingCheck.None;

        double flat = double.Hypot((double)observer.Feet.X - target.Feet.X, (double)observer.Feet.Z - target.Feet.Z);
        double midX = ((double)observer.Feet.X + target.Feet.X) * 0.5d;
        double midZ = ((double)observer.Feet.Z + target.Feet.Z) * 0.5d;

        double biomeFactor = 1.0d;
        if (biomeAt is not null)
        {
            // Dense canopy at either end or the midpoint restricts visibility cleanly.
            double bObs = BiomeSightFactor(biomeAt(observer.Feet.X, observer.Feet.Z));
            double bMid = BiomeSightFactor(biomeAt(midX, midZ));
            double bTgt = BiomeSightFactor(biomeAt(target.Feet.X, target.Feet.Z));
            biomeFactor = Math.Min(bMid, Math.Min(bObs, bTgt));
        }

        double daylightFactor = DaylightFactor(moment, allowNightPenalty);
        double weatherFactor = weatherSightAt is null
            ? 1.0d
            : Math.Clamp(weatherSightAt((float)midX, (float)midZ, moment * TravelConditionModel.GameHoursPerWorldSecond), WeatherVisibilityFloor, 1.0d);

        double effectiveRange = Math.Max(4d, baseVisualRange * biomeFactor * daylightFactor * weatherFactor * Math.Max(0.1d, observerRangeFactor));
        if (flat > effectiveRange)
            return SightingCheck.None;

        if (heightAt is not null && flat > TerrainLosStepMetres * 0.5d && IsTerrainBlocked(observer.Feet, target.Feet, flat, heightAt))
            return SightingCheck.None;

        bool crisp = flat <= effectiveRange * CertainSightShare && weatherFactor >= 0.7d && daylightFactor >= 0.7d;
        Sure sure = crisp ? Sure.Certain : Sure.Fairly;
        float within = crisp ? 0f : MarginalSightWithinMetres;
        return SightingCheck.Clear(target, How.Saw, sure, SpottedWhat, within);
    }

    /// <summary>Checks whether coarse map elevation rises above the observer-to-target sightline.</summary>
    internal static bool IsTerrainBlocked(Vector3 observerFeet, Vector3 targetFeet, double flatDistance, Func<double, double, double> heightAt)
    {
        int samples = Math.Clamp((int)Math.Ceiling(flatDistance / TerrainLosStepMetres), 2, TerrainLosMaxSamples);
        float eyeY = observerFeet.Y + ObserverEyeHeightMetres;
        float targetY = targetFeet.Y + TargetHeightMetres;

        for (int i = 1; i < samples; i++)
        {
            double t = (double)i / samples;
            double x = observerFeet.X + (((double)targetFeet.X - observerFeet.X) * t);
            double z = observerFeet.Z + (((double)targetFeet.Z - observerFeet.Z) * t);
            float rayY = eyeY + ((targetY - eyeY) * (float)t);
            float groundY = (float)heightAt(x, z);
            if (groundY > rayY + TerrainLosClearanceMetres)
                return true;
        }
        return false;
    }

    /// <summary>Plain compass heading name derived strictly from a <see cref="Spot.Yaw"/> (0 = north / -Z, +PI/2 = east / +X).</summary>
    internal static string HeadingName(float yaw)
    {
        Vector3 forward = Facing.Forward(yaw);
        return MathF.Abs(forward.X) >= MathF.Abs(forward.Z)
            ? (forward.X >= 0f ? "east" : "west")
            : (forward.Z <= 0f ? "north" : "south");
    }

    /// <summary>Formats a world-clock timestamp using Wandering's <see cref="WorldClock"/> day/hour display.</summary>
    internal static string ClockText(double worldSeconds)
    {
        if (!double.IsFinite(worldSeconds) || worldSeconds < 0d) return "Day 1, 00:00";
        return WorldClock.Describe(WorldClock.Advance(new WorldTime(0, 0), worldSeconds));
    }

    /// <summary>Formats elapsed game time since a past sighting, track, or report.</summary>
    internal static string AgeText(double worldSecondsElapsed)
    {
        double clamped = Math.Max(0d, worldSecondsElapsed);
        double gameMinutes = clamped * TravelConditionModel.GameHoursPerWorldSecond * 60d;
        long wholeMins = (long)Math.Round(gameMinutes);
        if (wholeMins < 1) return "just now";
        if (wholeMins < 60) return string.Create(CultureInfo.InvariantCulture, $"{wholeMins} m ago");
        long hrs = wholeMins / 60;
        long remM = wholeMins % 60;
        return remM == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hrs} h ago")
            : string.Create(CultureInfo.InvariantCulture, $"{hrs} h {remM} m ago");
    }

    /// <summary>
    /// Formats a player-facing wording line strictly from <see cref="SightingRecord"/> (<see cref="Knowledge"/>) —
    /// NEVER reads live hidden journey coordinates or metres (#13149, #13245).
    /// </summary>
    internal static string FormatPlayerLine(SightingRecord record, string displayName, double now)
    {
        ArgumentNullException.ThrowIfNull(record);
        string label = string.IsNullOrWhiteSpace(displayName) ? record.Matter : displayName;
        string heading = record.Where is Spot where ? $" heading {HeadingName(where.Yaw)}" : "";
        string withinText = record.Within > 0.5f
            ? string.Create(CultureInfo.InvariantCulture, $"within {MathF.Round(record.Within):0} m")
            : "";
        string within = withinText.Length > 0 ? $" ({withinText})" : "";
        string trailWithin = withinText.Length > 0 ? $", {withinText}" : "";
        string sure = record.Sure switch
        {
            Sure.Certain => "certain",
            Sure.Fairly => "fairly sure",
            _ => "hardly sure",
        };
        string age = AgeText(now - record.EventAt);
        string eventClock = ClockText(record.EventAt);
        string learnedClock = ClockText(record.LearnedAt);

        return record.Kind switch
        {
            SightingKind.Live => $"You see {label}{heading}.",
            SightingKind.LastSeen => $"Last saw {label} {age} ({eventClock}){heading}{within}.",
            SightingKind.Trail => $"Found tracks of {label} from {age} ({eventClock}){heading} (found {learnedClock}{trailWithin}).",
            SightingKind.Report => $"Old report from {record.Began} ({age}, {eventClock}, {(record.How == How.Read ? "read" : "heard")} {learnedClock}): {label}{heading}, {sure}{within}.",
            _ => $"No word of {label}.",
        };
    }
}

/// <summary>
/// Standalone <see cref="IKnowingRules"/> used when <see cref="ExpeditionRoads"/> is constructed without
/// <c>WanderingNoticingModule</c> (for example in focused headless tests).
/// </summary>
internal sealed class DefaultRoadKnowingRules(Func<string, string>? nameResolver = null) : IKnowingRules
{
    public double Lasts(string holder, Learned learned)
    {
        if (string.Equals(holder, RoadSightingRules.DispatchHolder, StringComparison.Ordinal))
            return double.PositiveInfinity;
        return learned.Account.What switch
        {
            RoadSightingRules.DispatchWhat => RoadSightingRules.DefaultDispatchMemorySeconds,
            _ => RoadSightingRules.DefaultMemorySeconds,
        };
    }

    public Sure Trusts(string holder, string from, Account account, How how) => how switch
    {
        How.Read => Sure.Certain,
        How.Told => Sure.Fairly,
        _ => Sure.Certain,
    };

    public float Moves(Account account) => account.What switch
    {
        RoadSightingRules.SpottedWhat
            or RoadSightingRules.TracksWhat
            or RoadSightingRules.DispatchWhat => RoadSightingRules.MovingDriftMetresPerSecond,
        _ => 0f,
    };

    public float Blurs(Account account) => RoadSightingRules.MovingBlurMetres;

    public string Name(string id)
    {
        if (string.IsNullOrEmpty(id)) return "someone";
        if (string.Equals(id, RoadSightingRules.PlayerHolder, StringComparison.Ordinal)) return "the player";
        return nameResolver?.Invoke(id) is { Length: > 0 } resolved ? resolved : id;
    }

    public string Time(double at) => RoadSightingRules.ClockText(at);

    public string Say(Account account)
    {
        string way = account.Where is Spot where ? $" heading {RoadSightingRules.HeadingName(where.Yaw)}" : "";
        return account.What switch
        {
            RoadSightingRules.TracksWhat => $"tracks of {Name(account.Matter)}{way}",
            RoadSightingRules.SpottedWhat => $"{Name(account.Matter)} spotted{way}",
            RoadSightingRules.DispatchWhat => $"dispatch about {Name(account.Matter)}{way}",
            _ => $"{Name(account.Matter)}: {account.What}{way}",
        };
    }
}
