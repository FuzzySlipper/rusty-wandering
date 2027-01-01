using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Weather;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Elapsed in-game minutes since the onset of light rain and severe rain/cold conditions (#11639, #13422).</summary>
internal readonly record struct PeopleShelterElapsed(
    int RainElapsedMinutes,
    int SevereElapsedMinutes,
    long CurrentMinute = 0,
    ChannelOnsetPoint[]? PrecipitationOnsets = null,
    ChannelOnsetPoint[]? ColdOnsets = null,
    ChannelOnsetPoint[]? WindOnsets = null,
    double? SpellSinceSeconds = null,
    double? LastBadWeatherEndedSeconds = null)
{
    /// <summary>Initial load, arrival, or post-time-jump state: weather sheltering settles immediately.</summary>
    internal static PeopleShelterElapsed Settled { get; } = new(int.MaxValue, int.MaxValue);

    /// <summary>
    /// Continuous elapsed minutes for the specific weather condition(s) that actually make this resident shelter-eligible
    /// at <paramref name="weather"/>. Earlier light rain below this resident's threshold (or while covered) never satisfies
    /// the onset delay of a newly starting severe rain, cold, or wind event.
    /// </summary>
    internal int ElapsedMinutesFor(
        EnvironmentChannels weather,
        double rainThreshold,
        double coldThreshold,
        bool anchorCovered)
    {
        bool rainEligible = !anchorCovered && weather.Precipitation >= rainThreshold;
        bool severeRainEligible = weather.Precipitation >= PeopleWeatherShelterClock.SevereRainThreshold;
        bool coldEligible = weather.Cold >= coldThreshold;
        bool windEligible = weather.Wind >= PeopleWeatherShelterClock.SevereWindThreshold;

        if (!rainEligible && !severeRainEligible && !coldEligible && !windEligible)
            return 0;

        if (PrecipitationOnsets is not null || ColdOnsets is not null || WindOnsets is not null)
        {
            int elapsed = 0;
            if (rainEligible)
                elapsed = Math.Max(elapsed, PeopleWeatherShelterClock.ElapsedAtLeast(PrecipitationOnsets, rainThreshold, CurrentMinute));
            if (severeRainEligible)
                elapsed = Math.Max(elapsed, PeopleWeatherShelterClock.ElapsedAtLeast(PrecipitationOnsets, PeopleWeatherShelterClock.SevereRainThreshold, CurrentMinute));
            if (coldEligible)
                elapsed = Math.Max(elapsed, PeopleWeatherShelterClock.ElapsedAtLeast(ColdOnsets, coldThreshold, CurrentMinute));
            if (windEligible)
                elapsed = Math.Max(elapsed, PeopleWeatherShelterClock.ElapsedAtLeast(WindOnsets, PeopleWeatherShelterClock.SevereWindThreshold, CurrentMinute));
            return elapsed;
        }

        // Direct value construction (e.g. Settled or synthetic (rain, severe)): only credit RainElapsedMinutes when
        // light rain itself makes this resident eligible.
        int fallback = 0;
        if (rainEligible && rainThreshold < PeopleWeatherShelterClock.SevereRainThreshold)
            fallback = Math.Max(fallback, RainElapsedMinutes);
        if (severeRainEligible || coldEligible || windEligible)
            fallback = Math.Max(fallback, SevereElapsedMinutes);
        return fallback;
    }
}

/// <summary>
/// Tracks live onset of rain and severe rain/cold directly from <see cref="EnvironmentChannels"/> (never a weather enum),
/// porting the staggered shelter clock pattern from <c>rusty-dagger</c>'s <c>DaggerfallWeatherShelterClock</c> (#11639).
/// Maintains monotonic per-channel onset stacks so any profile threshold measures exact continuous duration since crossing
/// without cross-polluting light rain into a later severe rain, cold, or wind onset.
/// </summary>
internal sealed class PeopleWeatherShelterClock
{
    internal const double LightRainThreshold = 0.20;
    internal const double SevereRainThreshold = 0.50;
    internal const double SevereColdThreshold = 0.65;
    internal const double SevereWindThreshold = 0.70;

    internal const long SettledSentinel = WeatherShelterClockState.SettledSentinel;
    // Matches PeopleCatalog.MaxShelterDelayMinutes (60): any onset point at least this old already satisfies
    // every possible shelter delay and collapses into a single SettledSentinel prefix point (#13422 R13422-3).
    internal const int MaxOnsetWindowMinutes = 60;
    private bool initialized;
    private bool wasBadWeather;
    private double? spellSinceSeconds;
    private double? lastBadWeatherEndedSeconds;
    private long lastObservedMinute = SettledSentinel;
    private readonly List<ChannelOnsetPoint> precipitation = [];
    private readonly List<ChannelOnsetPoint> cold = [];
    private readonly List<ChannelOnsetPoint> wind = [];

    internal static bool IsRaining(EnvironmentChannels channels) => channels.Precipitation >= LightRainThreshold;

    internal static bool IsSevere(EnvironmentChannels channels) =>
        channels.Precipitation >= SevereRainThreshold
        || channels.Cold >= SevereColdThreshold
        || channels.Wind >= SevereWindThreshold;

    internal static bool IsBadWeather(EnvironmentChannels channels) => IsRaining(channels) || IsSevere(channels);

    /// <summary>Normalized severity feeding <see cref="RustyWorlds.Days.WeatherShelter"/> (>= <see cref="LightRainThreshold"/> whenever any rain/cold/wind channel is active).</summary>
    internal static double ShelterSeverity(EnvironmentChannels channels)
    {
        double severity = channels.Precipitation;
        if (channels.Cold >= SevereColdThreshold)
            severity = Math.Max(severity, channels.Cold);
        if (channels.Wind >= SevereWindThreshold)
            severity = Math.Max(severity, channels.Wind);
        return severity;
    }

    internal double? LastBadWeatherEndedSeconds => lastBadWeatherEndedSeconds;

    /// <summary>Restores the most recent bad-weather end timestamp from a save so post-rain linger survives reload (#13422).</summary>
    internal void RestoreLastBadWeatherEnded(double? endedSeconds) =>
        lastBadWeatherEndedSeconds = endedSeconds is double d && double.IsFinite(d) ? d : null;

    /// <summary>
    /// Captures active per-channel onset stacks, spell start, and last observed minute for <see cref="World.SaveManifest.TownRoutines"/>
    /// whenever bad weather or any non-settled onset point is live (#13422 R13422-2). Returns null when settled and clear.
    /// </summary>
    internal WeatherShelterClockState? ReadState()
    {
        if (!initialized || lastObservedMinute == SettledSentinel)
            return null;
        if (!wasBadWeather
            && spellSinceSeconds is null
            && !HasNonSettledPoint(precipitation)
            && !HasNonSettledPoint(cold)
            && !HasNonSettledPoint(wind))
        {
            return null;
        }

        return new WeatherShelterClockState(
            wasBadWeather,
            spellSinceSeconds,
            lastObservedMinute,
            [.. precipitation],
            [.. cold],
            [.. wind]);
    }

    /// <summary>True when a restored clock state can continue seamlessly at <paramref name="nowMinute"/> without a time-jump settle (#13422 R13422-2).</summary>
    internal bool CanContinueAt(long nowMinute, long maxJumpMinutes) =>
        initialized
        && lastObservedMinute != SettledSentinel
        && nowMinute >= lastObservedMinute
        && (nowMinute - lastObservedMinute) <= maxJumpMinutes;

    /// <summary>Restores saved per-channel onset stacks and last bad-weather end timestamp before reconciliation (#13422 R13422-2).</summary>
    internal void RestoreState(WeatherShelterClockState? state, double? endedSeconds)
    {
        RestoreLastBadWeatherEnded(endedSeconds);
        precipitation.Clear();
        cold.Clear();
        wind.Clear();

        if (state is null)
        {
            initialized = false;
            wasBadWeather = false;
            spellSinceSeconds = null;
            lastObservedMinute = SettledSentinel;
            return;
        }

        initialized = true;
        wasBadWeather = state.WasBadWeather;
        spellSinceSeconds = state.SpellSinceSeconds is double s && double.IsFinite(s) ? s : null;
        lastObservedMinute = state.LastObservedMinute;
        precipitation.AddRange(state.Precipitation);
        cold.AddRange(state.Cold);
        wind.AddRange(state.Wind);
        if (lastObservedMinute != SettledSentinel)
        {
            CollapseSettledHistory(precipitation, lastObservedMinute);
            CollapseSettledHistory(cold, lastObservedMinute);
            CollapseSettledHistory(wind, lastObservedMinute);
        }
    }

    internal void Reset()
    {
        initialized = false;
        wasBadWeather = false;
        spellSinceSeconds = null;
        lastBadWeatherEndedSeconds = null;
        lastObservedMinute = SettledSentinel;
        precipitation.Clear();
        cold.Clear();
        wind.Clear();
    }

    private static bool HasNonSettledPoint(List<ChannelOnsetPoint> stack)
    {
        for (int i = 0; i < stack.Count; i++)
        {
            if (stack[i].SinceMinute != SettledSentinel)
                return true;
        }

        return false;
    }

    internal PeopleShelterElapsed Observe(EnvironmentChannels channels, WorldTime time)
    {
        long currentMinute = TotalMinutes(time);
        bool badNow = IsBadWeather(channels);
        if (!initialized)
        {
            initialized = true;
            wasBadWeather = badNow;
            spellSinceSeconds = null; // Initial load / arrival / time jump settles immediately without enter delay.
            if (badNow || (lastBadWeatherEndedSeconds is double prevEnded && prevEnded > time.Seconds))
                lastBadWeatherEndedSeconds = null;
            precipitation.Clear();
            cold.Clear();
            wind.Clear();
            precipitation.Add(new(channels.Precipitation, SettledSentinel));
            cold.Add(new(channels.Cold, SettledSentinel));
            wind.Add(new(channels.Wind, SettledSentinel));
        }
        else
        {
            if (badNow && !wasBadWeather)
            {
                spellSinceSeconds = time.Seconds;
                lastBadWeatherEndedSeconds = null;
            }
            else if (!badNow && wasBadWeather)
            {
                spellSinceSeconds = null;
                lastBadWeatherEndedSeconds = time.Seconds;
            }
            wasBadWeather = badNow;

            UpdateStack(precipitation, channels.Precipitation, currentMinute);
            UpdateStack(cold, channels.Cold, currentMinute);
            UpdateStack(wind, channels.Wind, currentMinute);
        }

        lastObservedMinute = currentMinute;

        ChannelOnsetPoint[] precipSnapshot = [.. precipitation];
        ChannelOnsetPoint[] coldSnapshot = [.. cold];
        ChannelOnsetPoint[] windSnapshot = [.. wind];

        int rainElapsed = ElapsedAtLeast(precipSnapshot, LightRainThreshold, currentMinute);
        int severeElapsed = Math.Max(
            ElapsedAtLeast(precipSnapshot, SevereRainThreshold, currentMinute),
            Math.Max(
                ElapsedAtLeast(coldSnapshot, SevereColdThreshold, currentMinute),
                ElapsedAtLeast(windSnapshot, SevereWindThreshold, currentMinute)));

        return new(
            rainElapsed,
            severeElapsed,
            currentMinute,
            precipSnapshot,
            coldSnapshot,
            windSnapshot,
            spellSinceSeconds,
            lastBadWeatherEndedSeconds);
    }

    internal static int ElapsedAtLeast(ChannelOnsetPoint[]? stack, double threshold, long currentMinute)
    {
        if (stack is null) return 0;
        for (int i = 0; i < stack.Length; i++)
        {
            if (stack[i].Value >= threshold)
                return Elapsed(stack[i].SinceMinute, currentMinute);
        }

        return 0;
    }

    private static void UpdateStack(List<ChannelOnsetPoint> stack, double value, long currentMinute)
    {
        long since = currentMinute;
        while (stack.Count > 0 && stack[^1].Value > value)
        {
            since = stack[^1].SinceMinute;
            stack.RemoveAt(stack.Count - 1);
        }

        if (stack.Count == 0)
        {
            stack.Add(new(value, since));
        }
        else if (stack[^1].Value < value)
        {
            // Two rising points sharing the same SinceMinute are equivalent to keeping the higher value:
            // ElapsedAtLeast returns the first point >= threshold, so same-minute dominance loses zero precision (#13422 R13422-3).
            if (stack[^1].SinceMinute == since)
                stack[^1] = new(value, since);
            else
                stack.Add(new(value, since));
        }

        CollapseSettledHistory(stack, currentMinute);
    }

    private static void CollapseSettledHistory(List<ChannelOnsetPoint> stack, long currentMinute)
    {
        int settledCount = 0;
        while (settledCount < stack.Count)
        {
            long s = stack[settledCount].SinceMinute;
            if (s == SettledSentinel || (currentMinute - s) >= MaxOnsetWindowMinutes)
                settledCount++;
            else
                break;
        }

        if (settledCount > 1 || (settledCount == 1 && stack[0].SinceMinute != SettledSentinel))
        {
            double highestSettled = stack[settledCount - 1].Value;
            stack[0] = new(highestSettled, SettledSentinel);
            if (settledCount > 1)
                stack.RemoveRange(1, settledCount - 1);
        }
    }

    internal static long TotalMinutes(WorldTime time) =>
        checked((time.Day * PeopleSchedulePolicy.MinutesPerDay) + PeopleSchedulePolicy.MinuteOfDay(time));

    private static int Elapsed(long since, long currentMinute) => since == SettledSentinel
        ? int.MaxValue
        : (int)Math.Clamp(currentMinute - since, 0L, int.MaxValue);
}

/// <summary>Where a resident stands analytically at one moment (#11639).</summary>
internal enum PersonPresenceMode
{
    /// <summary>Inside a non-enterable building (sleeping or sheltering behind <see cref="ScheduledActivity.DoorAnchor"/>).</summary>
    IndoorsOffStage,

    /// <summary>Visible outdoors (or at a covered counter/porch) at <see cref="ScheduledActivity.Anchor"/>.</summary>
    Outdoors,
}

/// <summary>Deterministic analytical schedule outcome for one resident at one <see cref="WorldTime"/> and <see cref="EnvironmentChannels"/> (#11639).</summary>
internal sealed record ScheduledActivity(
    PersonId PersonId,
    PersonPresenceMode Presence,
    string Activity,
    TownAnchor Anchor,
    TownAnchor DoorAnchor,
    string ScheduleId,
    string Reason,
    int JitterMinutes,
    int ShelterDelayMinutes);

/// <summary>
/// Pure deterministic Ultima-7 daily schedule and continuous weather-channel shelter evaluator (#11639).
/// Computes <c>(WorldSeed, Person, TownAnchors, WorldTime, EnvironmentChannels, ShelterElapsed) -> ScheduledActivity</c>
/// with zero background simulation and zero save bytes for untouched residents.
/// </summary>
internal static class PeopleSchedulePolicy
{
    internal const int MinutesPerDay = 24 * 60;
    private const int StrollSlotMinutes = 90;
    private const double MinOutdoorSpacingMetres = 0.85;
    private const double MinOutdoorSpacingSq = MinOutdoorSpacingMetres * MinOutdoorSpacingMetres;
    private const double OutdoorSlotStepMetres = 1.15;

    private static readonly (double Right, double Forward)[] OutdoorSlotOffsets =
    [
        (1.0, 0.0), (-1.0, 0.0),
        (0.0, 1.0), (1.0, 1.0), (-1.0, 1.0),
        (2.0, 0.0), (-2.0, 0.0),
        (2.0, 1.0), (-2.0, 1.0),
        (0.0, 2.0), (1.0, 2.0), (-1.0, 2.0),
        (2.0, 2.0), (-2.0, 2.0),
        (3.0, 0.0), (-3.0, 0.0),
        (3.0, 1.0), (-3.0, 1.0),
    ];

    internal static int MinuteOfDay(WorldTime time)
    {
        double wrapped = time.DayFraction - Math.Floor(time.DayFraction);
        return Math.Clamp((int)Math.Floor(wrapped * MinutesPerDay), 0, MinutesPerDay - 1);
    }

    /// <summary>Evaluates every resident in a town at one instant through shared <see cref="WanderingPeopleDays"/> (<see cref="RustyWorlds.Days.Reasons"/> + <see cref="RustyWorlds.Towns.Towns"/>), enforcing inn capacity and outdoor spacing (#11639, #13114).</summary>
    internal static IReadOnlyList<ScheduledActivity> EvaluateTown(
        TownRoster roster,
        TownAnchorSet anchors,
        PeopleCatalog catalog,
        WorldTime time,
        EnvironmentChannels weather,
        PeopleShelterElapsed shelterElapsed)
    {
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(anchors);
        ArgumentNullException.ThrowIfNull(catalog);

        ScheduledActivity[] resolved = WanderingPeopleDays.EvaluateAnalyticalTown(
            roster, anchors, catalog, time, weather, shelterElapsed);

        // Arbitrate outdoor anchor occupancy so no two Outdoors residents ever resolve onto the same standing spot (#11639).
        ArbitrateOutdoorOccupancy(roster.WorldSeed, resolved, anchors);
        return resolved;
    }

    internal static void ArbitrateOutdoorOccupancy(ulong worldSeed, ScheduledActivity[] activities, TownAnchorSet anchors)
    {
        List<(double X, double Z)> claimed = [];
        int[] order = [.. Enumerable.Range(0, activities.Length)
            .Where(i => activities[i].Presence == PersonPresenceMode.Outdoors)
            .OrderBy(i => OutdoorPriority(activities[i].Anchor))
            .ThenBy(i => activities[i].PersonId)];

        foreach (int index in order)
        {
            ScheduledActivity current = activities[index];
            TownAnchor anchor = current.Anchor;
            if (!IsOccupied(claimed, anchor.WorldPos.X, anchor.WorldPos.Z))
            {
                claimed.Add((anchor.WorldPos.X, anchor.WorldPos.Z));
                continue;
            }

            // 1. For pooled outdoor anchor kinds, prefer another unoccupied anchor of the same kind (same cell first).
            TownAnchor? freePool = FindUnoccupiedPoolAnchor(worldSeed, current.PersonId, anchor, anchors, claimed);
            if (freePool is not null)
            {
                activities[index] = current with { Anchor = freePool };
                claimed.Add((freePool.WorldPos.X, freePool.WorldPos.Z));
                continue;
            }

            // 2. Otherwise assign a deterministic grounded standing slot around the anchor.
            TownAnchor slotted = FindGroundedStandingSlot(anchor, claimed);
            activities[index] = current with { Anchor = slotted };
            claimed.Add((slotted.WorldPos.X, slotted.WorldPos.Z));
        }
    }

    private static int OutdoorPriority(TownAnchor anchor) => anchor.Kind switch
    {
        TownAnchorKind.Counter when !anchor.Id.Contains('/', StringComparison.Ordinal) => 0,
        TownAnchorKind.WorkPost when !anchor.Id.Contains('/', StringComparison.Ordinal) => 1,
        TownAnchorKind.Counter or TownAnchorKind.WorkPost => 2,
        _ => 3,
    };

    private static bool IsOccupied(List<(double X, double Z)> claimed, double x, double z)
    {
        for (int i = 0; i < claimed.Count; i++)
        {
            double dx = claimed[i].X - x, dz = claimed[i].Z - z;
            if ((dx * dx) + (dz * dz) < MinOutdoorSpacingSq)
                return true;
        }

        return false;
    }

    private static TownAnchor? FindUnoccupiedPoolAnchor(
        ulong worldSeed,
        PersonId personId,
        TownAnchor anchor,
        TownAnchorSet anchors,
        List<(double X, double Z)> claimed)
    {
        IReadOnlyList<TownAnchor> pool;
        if (anchor.Kind is TownAnchorKind.MarketSpot or TownAnchorKind.Quay or TownAnchorKind.GardenSpot or TownAnchorKind.StreetStroll)
        {
            pool = anchors.ByKind(anchor.Kind);
        }
        else if (TownAnchorSet.IsOutdoorYardWorkPost(anchor))
        {
            pool = [.. anchors.ByKind(TownAnchorKind.WorkPost).Where(TownAnchorSet.IsOutdoorYardWorkPost)];
        }
        else
        {
            return null;
        }

        if (pool.Count <= 1) return null;

        int start = (int)(TownPopulation.Hash($"pool-arb|{worldSeed}|{personId.Value}|{anchor.Kind}") % (ulong)pool.Count);
        // Same-cell preference first (keeps dockhands/gardeners in their assigned block when space permits).
        for (int pass = 0; pass < 2; pass++)
        {
            for (int step = 0; step < pool.Count; step++)
            {
                TownAnchor candidate = pool[(start + step) % pool.Count];
                if (pass == 0 && (candidate.Column != anchor.Column || candidate.Row != anchor.Row))
                    continue;
                if (!IsOccupied(claimed, candidate.WorldPos.X, candidate.WorldPos.Z))
                    return candidate;
            }
        }

        return null;
    }

    private static TownAnchor FindGroundedStandingSlot(TownAnchor anchor, List<(double X, double Z)> claimed)
    {
        // Local +Z is forward along anchor yaw; +X is right. Keep Y identical to the grounded anchor floor.
        double cos = Math.Cos(anchor.YawRadians);
        double sin = Math.Sin(anchor.YawRadians);
        for (int slot = 0; slot < OutdoorSlotOffsets.Length; slot++)
        {
            (double right, double forward) = OutdoorSlotOffsets[slot];
            double lx = right * OutdoorSlotStepMetres;
            double lz = forward * OutdoorSlotStepMetres;
            double wx = anchor.WorldPos.X + (lx * cos) + (lz * sin);
            double wz = anchor.WorldPos.Z - (lx * sin) + (lz * cos);
            if (!IsOccupied(claimed, wx, wz))
            {
                return anchor with
                {
                    Id = $"{anchor.Id}#s{slot + 1}",
                    WorldPos = (wx, anchor.WorldPos.Y, wz),
                };
            }
        }

        // Deterministic expanding ring fallback if more than 18 residents crowd one spot.
        for (int ring = 4; ring <= 16; ring++)
        {
            double angle = (ring * 2.399963229728653) + anchor.YawRadians;
            double radius = ring * OutdoorSlotStepMetres;
            double wx = anchor.WorldPos.X + (Math.Cos(angle) * radius);
            double wz = anchor.WorldPos.Z + (Math.Sin(angle) * radius);
            if (!IsOccupied(claimed, wx, wz))
            {
                return anchor with
                {
                    Id = $"{anchor.Id}#r{ring}",
                    WorldPos = (wx, anchor.WorldPos.Y, wz),
                };
            }
        }

        return anchor;
    }

    /// <summary>Evaluates one resident's analytical placement at <paramref name="time"/> and <paramref name="weather"/>.</summary>
    internal static ScheduledActivity Evaluate(
        ulong worldSeed,
        PersonRecord person,
        TownAnchorSet anchors,
        PeopleCatalog catalog,
        WorldTime time,
        EnvironmentChannels weather,
        PeopleShelterElapsed shelterElapsed)
    {
        ScheduleEvaluationComponents components = EvaluateComponents(
            worldSeed, person, anchors, catalog, time, weather, shelterElapsed);
        return components.WeatherShelter ?? components.UsualDay;
    }

    /// <summary>
    /// Evaluates the separate usual-day schedule block (with exact block-end timestamp) and optional continuous-weather
    /// shelter override so <see cref="WanderingPeopleDays"/> exposes both as distinct <see cref="RustyWorlds.Days.Reason"/> lines (#13114).
    /// </summary>
    internal static ScheduleEvaluationComponents EvaluateComponents(
        ulong worldSeed,
        PersonRecord person,
        TownAnchorSet anchors,
        PeopleCatalog catalog,
        WorldTime time,
        EnvironmentChannels weather,
        PeopleShelterElapsed shelterElapsed)
    {
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(anchors);
        ArgumentNullException.ThrowIfNull(catalog);

        TownAnchor homeDoor = anchors.HomeDoorFor(person.Home);
        PeopleScheduleProfile profile = catalog.Schedules.Profiles[person.ScheduleId];
        (int jitter, int shelterDelay, double socialRoll, double devotionalRoll) = SlotRolls(worldSeed, person, profile, time.Day);

        // 1. Resolve the active daily block using the resident's deterministic minute jitter.
        int minuteOfDay = MinuteOfDay(time);
        int shiftedMinute = NormalizeMinute(minuteOfDay - jitter);
        ScheduleBlockSpec block = SelectBlock(profile, shiftedMinute);
        int remainingMinutes = block.EndMinute > shiftedMinute
            ? block.EndMinute - shiftedMinute
            : (MinutesPerDay - shiftedMinute) + block.EndMinute;
        if (remainingMinutes <= 0) remainingMinutes = MinutesPerDay;
        double blockEndSeconds = time.Seconds + (remainingMinutes * (WorldClock.DaySeconds / (double)MinutesPerDay));

        // 2. Resolve target anchor and whether this block is indoors/off-stage.
        bool indoors = block.Indoors;
        string activity = block.Activity;
        string reason = block.Activity;
        TownAnchor anchor = ResolveTargetAnchor(worldSeed, person, block, anchors, time, socialRoll, devotionalRoll,
            profile.EveningSocialShare, profile.DevotionalShare, ref indoors, ref activity, ref reason);

        // 3. Continuous weather-channel sheltering inputs for RustyWorlds.Days.WeatherShelter (#11639, #13422).
        bool weatherShelterNeeded = false;
        bool weatherShelterSevere = false;
        ScheduledActivity? weatherShelter = null;
        if (!indoors && block.SheltersInWeather)
        {
            bool rainExceeded = weather.Precipitation >= profile.ShelterRainThreshold && !anchor.Covered;
            bool severeExceeded = weather.Precipitation >= PeopleWeatherShelterClock.SevereRainThreshold
                || weather.Cold >= profile.ShelterColdThreshold
                || weather.Wind >= PeopleWeatherShelterClock.SevereWindThreshold;

            if (rainExceeded || severeExceeded)
            {
                int elapsed = shelterElapsed.ElapsedMinutesFor(
                    weather,
                    profile.ShelterRainThreshold,
                    profile.ShelterColdThreshold,
                    anchor.Covered);
                if (elapsed >= shelterDelay)
                {
                    weatherShelterNeeded = true;
                    weatherShelterSevere = severeExceeded;
                    weatherShelter = Sheltered(worldSeed, person, anchors, profile, severeExceeded ? "severe" : "rain", jitter, shelterDelay, socialRoll);
                }
                else
                {
                    reason += "-weather-linger";
                }
            }
        }

        bool isEveningSocial = string.Equals(block.Activity, "evening-social", StringComparison.Ordinal);
        double eveningSocialChance = Math.Clamp(profile.EveningSocialShare + person.EveningSocialNudge, 0, 1);

        PersonPresenceMode mode = indoors ? PersonPresenceMode.IndoorsOffStage : PersonPresenceMode.Outdoors;
        TownAnchor doorAnchor = indoors ? (anchor.Kind is TownAnchorKind.HomeDoor or TownAnchorKind.InnDoor ? anchor : homeDoor) : homeDoor;
        ScheduledActivity usualDay = new(
            person.Id,
            mode,
            activity,
            anchor,
            doorAnchor,
            profile.Id,
            reason,
            jitter,
            shelterDelay);
        return new ScheduleEvaluationComponents(
            usualDay,
            weatherShelter,
            blockEndSeconds,
            UsualBlockIndoors: block.Indoors,
            UsualBlockSheltersInWeather: block.SheltersInWeather,
            WeatherShelterNeeded: weatherShelterNeeded,
            WeatherShelterSevere: weatherShelterSevere,
            IsEveningSocialBlock: isEveningSocial,
            EveningSocialChance: eveningSocialChance,
            SocialRoll: socialRoll);
    }

    /// <summary>Builds a resident's deterministic shelter activity using <paramref name="why"/> (used by <see cref="WanderingPeopleDays"/> and <see cref="RustyWorlds.Days.WeatherShelter"/>).</summary>
    internal static ScheduledActivity ShelteredFor(
        ulong worldSeed,
        PersonRecord person,
        TownAnchorSet anchors,
        PeopleCatalog catalog,
        string why,
        int jitter,
        int shelterDelay,
        double socialRoll)
    {
        PeopleScheduleProfile profile = catalog.Schedules.Profiles[person.ScheduleId];
        return Sheltered(worldSeed, person, anchors, profile, why, jitter, shelterDelay, socialRoll);
    }

    /// <summary>Computes the work-shift <see cref="RustyWorlds.Days.OpeningHours"/> for a schedule profile (used by <see cref="RustyWorlds.Days.SocialVisits.IsOffDuty"/>).</summary>
    internal static RustyWorlds.Days.OpeningHours WorkHoursFor(PeopleScheduleProfile profile, int jitterMinutes = 0)
    {
        int? firstStart = null;
        int? lastEnd = null;
        foreach (ScheduleBlockSpec block in profile.Blocks)
        {
            if (!string.Equals(block.Activity, "work", StringComparison.Ordinal))
                continue;
            firstStart = firstStart is null ? block.StartMinute : Math.Min(firstStart.Value, block.StartMinute);
            lastEnd = lastEnd is null ? block.EndMinute : Math.Max(lastEnd.Value, block.EndMinute);
        }

        if (firstStart is null || lastEnd is null || firstStart.Value == lastEnd.Value)
            return RustyWorlds.Days.OpeningHours.Closed(WorldClock.DaySeconds);

        int shiftedStart = NormalizeMinute(firstStart.Value + jitterMinutes);
        int shiftedEnd = NormalizeMinute(lastEnd.Value + jitterMinutes);
        if (shiftedStart == shiftedEnd)
            return RustyWorlds.Days.OpeningHours.Closed(WorldClock.DaySeconds);

        return Towns.TownOpeningHours.FromMinutes(shiftedStart, shiftedEnd);
    }

    /// <summary>Has a resident go indoors now, where they would shelter from rain, whatever their day has for them.</summary>
    /// <param name="why">What drives them in.</param>
    internal static ScheduledActivity Sheltered(ulong worldSeed, PersonRecord person, TownAnchorSet anchors, PeopleCatalog catalog, WorldTime time, string why)
    {
        PeopleScheduleProfile profile = catalog.Schedules.Profiles[person.ScheduleId];
        (int jitter, int shelterDelay, double socialRoll, _) = SlotRolls(worldSeed, person, profile, time.Day);
        return Sheltered(worldSeed, person, anchors, profile, why, jitter, shelterDelay, socialRoll);
    }

    /// <summary>Residents with a strong evening-social affinity may shelter at an inn if one stands in town, and the others at home.</summary>
    private static ScheduledActivity Sheltered(ulong worldSeed, PersonRecord person, TownAnchorSet anchors, PeopleScheduleProfile profile, string why,
        int jitter, int shelterDelay, double socialRoll)
    {
        IReadOnlyList<TownAnchor> inns = anchors.ByKind(TownAnchorKind.InnDoor);
        bool atInn = inns.Count > 0 && socialRoll < Math.Clamp(profile.EveningSocialShare + person.EveningSocialNudge, 0, 1);
        TownAnchor door = atInn ? inns[(int)(TownPopulation.Hash($"shelter-inn|{worldSeed}|{person.Id.Value}") % (ulong)inns.Count)] : anchors.HomeDoorFor(person.Home);
        return new ScheduledActivity(person.Id, PersonPresenceMode.IndoorsOffStage, "shelter", door, door, profile.Id, $"{why}-shelter-{(atInn ? "inn" : "home")}", jitter, shelterDelay);
    }

    private static TownAnchor ResolveTargetAnchor(
        ulong worldSeed,
        PersonRecord person,
        ScheduleBlockSpec block,
        TownAnchorSet anchors,
        WorldTime time,
        double socialRoll,
        double devotionalRoll,
        double baseEveningShare,
        double baseDevotionalShare,
        ref bool indoors,
        ref string activity,
        ref string reason)
    {
        TownAnchor homeDoor = anchors.HomeDoorFor(person.Home);
        ulong strollBucket = (ulong)Math.Max(0, (time.Day * (MinutesPerDay / StrollSlotMinutes)) + (MinuteOfDay(time) / StrollSlotMinutes));
        ulong seed = TownPopulation.Hash($"anchor|{worldSeed}|{person.Id.Value}|{strollBucket}|{block.Activity}");

        switch (block.Target)
        {
            case ScheduleTargetKind.HomeIndoors:
                indoors = true;
                return homeDoor;

            case ScheduleTargetKind.HomeDoor:
                // Small cultural devotional pause at the town's shrine during morning-yard window.
                if (block.Activity == "morning-yard" && devotionalRoll < Math.Clamp(baseDevotionalShare + person.DevotionalNudge, 0, 1))
                {
                    IReadOnlyList<TownAnchor> shrines = anchors.ByKind(TownAnchorKind.Shrine);
                    if (shrines.Count > 0)
                    {
                        activity = "devotional";
                        reason = "morning-shrine";
                        return Pick(shrines, seed);
                    }
                }

                return homeDoor;

            case ScheduleTargetKind.WorkPost:
                if (anchors.WorkAnchorFor(person.Work, seed) is TownAnchor work)
                    return work;
                // Residents without a dedicated workplace anchor work at role-appropriate gardens, outdoor craft/yard posts, quays, or market (#11709).
                return PickUnassignedWorkAnchor(person, anchors, seed) ?? homeDoor;

            case ScheduleTargetKind.Inn:
            {
                // Evening social inn visits are owned by RustyWorlds.Days.SocialVisits in WanderingPeopleDays (#13422);
                // their usual-day fallback when not visiting is home indoors. Midday inn blocks remain in usual day.
                if (block.Activity == "evening-social")
                {
                    indoors = true;
                    reason = "evening-home";
                    return homeDoor;
                }

                IReadOnlyList<TownAnchor> inns = anchors.ByKind(TownAnchorKind.InnDoor);
                if (inns.Count > 0)
                {
                    indoors = true;
                    reason = "midday-inn";
                    return Pick(inns, seed);
                }

                indoors = true;
                reason = "midday-home";
                return homeDoor;
            }

            case ScheduleTargetKind.Market:
                return PickFallback(anchors, seed, TownAnchorKind.MarketSpot, TownAnchorKind.StreetStroll, TownAnchorKind.HomeDoor) ?? homeDoor;

            case ScheduleTargetKind.Quay:
                return PickFallback(anchors, seed, TownAnchorKind.Quay, TownAnchorKind.StreetStroll, TownAnchorKind.HomeDoor) ?? homeDoor;

            case ScheduleTargetKind.Garden:
                return PickFallback(anchors, seed, TownAnchorKind.GardenSpot, TownAnchorKind.StreetStroll, TownAnchorKind.HomeDoor) ?? homeDoor;

            case ScheduleTargetKind.Shrine:
                return PickFallback(anchors, seed, TownAnchorKind.Shrine, TownAnchorKind.StreetStroll, TownAnchorKind.HomeDoor) ?? homeDoor;

            case ScheduleTargetKind.StreetStroll:
            default:
                return PickFallback(anchors, seed, TownAnchorKind.StreetStroll, TownAnchorKind.MarketSpot, TownAnchorKind.HomeDoor) ?? homeDoor;
        }
    }

    private static TownAnchor? PickUnassignedWorkAnchor(PersonRecord person, TownAnchorSet anchors, ulong seed)
    {
        TownAnchor[] outdoorWork = [.. anchors.ByKind(TownAnchorKind.WorkPost).Where(TownAnchorSet.IsOutdoorYardWorkPost)];
        IReadOnlyList<TownAnchor> gardens = anchors.ByKind(TownAnchorKind.GardenSpot);
        IReadOnlyList<TownAnchor> quays = anchors.ByKind(TownAnchorKind.Quay);

        if (person.RoleId is "crofter" or "gardener")
        {
            if (gardens.Count > 0) return Pick(gardens, seed);
            if (outdoorWork.Length > 0) return Pick(outdoorWork, seed);
        }
        else if (string.Equals(person.RoleId, "dockhand", StringComparison.Ordinal))
        {
            if (quays.Count > 0) return Pick(quays, seed);
            if (outdoorWork.Length > 0) return Pick(outdoorWork, seed);
        }
        else
        {
            if (outdoorWork.Length > 0) return Pick(outdoorWork, seed);
            if (gardens.Count > 0) return Pick(gardens, seed);
            if (quays.Count > 0) return Pick(quays, seed);
        }

        return PickFallback(anchors, seed, TownAnchorKind.MarketSpot, TownAnchorKind.StreetStroll, TownAnchorKind.HomeDoor);
    }

    private static TownAnchor? PickFallback(TownAnchorSet anchors, ulong seed, params TownAnchorKind[] order)
    {
        foreach (TownAnchorKind kind in order)
        {
            IReadOnlyList<TownAnchor> list = anchors.ByKind(kind);
            if (list.Count > 0) return Pick(list, seed);
        }

        return null;
    }

    private static TownAnchor Pick(IReadOnlyList<TownAnchor> list, ulong seed) =>
        list[(int)(seed % (ulong)list.Count)];

    private static ScheduleBlockSpec SelectBlock(PeopleScheduleProfile profile, int minuteOfDay)
    {
        foreach (ScheduleBlockSpec block in profile.Blocks)
            if (IsInWindow(minuteOfDay, block.StartMinute, block.EndMinute))
                return block;
        return profile.Blocks[0];
    }

    internal static bool IsInWindow(int minuteOfDay, int startMinute, int endMinute)
    {
        if (startMinute < endMinute)
            return minuteOfDay >= startMinute && minuteOfDay < endMinute;
        return minuteOfDay >= startMinute || minuteOfDay < endMinute;
    }

    internal static int NormalizeMinute(int minute)
    {
        int m = minute % MinutesPerDay;
        return m < 0 ? m + MinutesPerDay : m;
    }

    private static (int JitterMinutes, int ShelterDelayMinutes, double SocialRoll, double DevotionalRoll) SlotRolls(
        ulong worldSeed,
        PersonRecord person,
        PeopleScheduleProfile profile,
        long day)
    {
        ulong baseHash = TownPopulation.Hash($"schedule|{worldSeed}|{person.SettlementKey}|{person.SlotKey}");
        int jitter = profile.JitterMinutes > 0
            ? (int)((baseHash & 0xFFFFUL) % (ulong)((2 * profile.JitterMinutes) + 1)) - profile.JitterMinutes
            : 0;
        int span = Math.Max(0, profile.ShelterDelayMaxMinutes - profile.ShelterDelayMinMinutes);
        int delay = span > 0
            ? profile.ShelterDelayMinMinutes + (int)(((baseHash >> 16) & 0xFFFFUL) % (ulong)(span + 1))
            : profile.ShelterDelayMinMinutes;
        // Social & devotional choices roll cleanly per day so the inn's crowd shifts subtly from evening to evening.
        double social = TownPopulation.Unit($"schedule-social|{worldSeed}|{person.Id.Value}|{day}");
        double devotional = TownPopulation.Unit($"schedule-devotional|{worldSeed}|{person.Id.Value}|{day}");
        return (jitter, delay, social, devotional);
    }
}
