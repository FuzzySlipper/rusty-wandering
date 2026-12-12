using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Weather;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Elapsed in-game minutes since the onset of light rain and severe rain/cold conditions (#11639).</summary>
internal readonly record struct PeopleShelterElapsed(int RainElapsedMinutes, int SevereElapsedMinutes)
{
    /// <summary>Initial load, arrival, or post-time-jump state: weather sheltering settles immediately.</summary>
    internal static PeopleShelterElapsed Settled { get; } = new(int.MaxValue, int.MaxValue);
}

/// <summary>
/// Tracks live onset of rain and severe rain/cold directly from <see cref="EnvironmentChannels"/> (never a weather enum),
/// porting the staggered shelter clock pattern from <c>rusty-dagger</c>'s <c>DaggerfallWeatherShelterClock</c> (#11639).
/// </summary>
internal sealed class PeopleWeatherShelterClock
{
    internal const double LightRainThreshold = 0.20;
    internal const double SevereRainThreshold = 0.50;
    internal const double SevereColdThreshold = 0.65;
    internal const double SevereWindThreshold = 0.70;

    private const long SettledSentinel = long.MinValue;
    private bool initialized;
    private bool prevRain;
    private bool prevSevere;
    private long? rainStartedMinute;
    private long? severeStartedMinute;

    internal static bool IsRaining(EnvironmentChannels channels) => channels.Precipitation >= LightRainThreshold;

    internal static bool IsSevere(EnvironmentChannels channels) =>
        channels.Precipitation >= SevereRainThreshold
        || channels.Cold >= SevereColdThreshold
        || channels.Wind >= SevereWindThreshold;

    internal void Reset()
    {
        initialized = false;
        prevRain = false;
        prevSevere = false;
        rainStartedMinute = null;
        severeStartedMinute = null;
    }

    internal PeopleShelterElapsed Observe(EnvironmentChannels channels, WorldTime time)
    {
        long currentMinute = TotalMinutes(time);
        bool rain = IsRaining(channels);
        bool severe = IsSevere(channels);

        if (!initialized)
        {
            initialized = true;
            prevRain = rain;
            prevSevere = severe;
            rainStartedMinute = rain ? SettledSentinel : null;
            severeStartedMinute = severe ? SettledSentinel : null;
            return new(rain ? int.MaxValue : 0, severe ? int.MaxValue : 0);
        }

        if (!rain) rainStartedMinute = null;
        else if (!prevRain) rainStartedMinute = currentMinute;

        if (!severe) severeStartedMinute = null;
        else if (!prevSevere) severeStartedMinute = currentMinute;

        prevRain = rain;
        prevSevere = severe;
        return new(Elapsed(rainStartedMinute, currentMinute), Elapsed(severeStartedMinute, currentMinute));
    }

    internal static long TotalMinutes(WorldTime time) =>
        checked((time.Day * PeopleSchedulePolicy.MinutesPerDay) + PeopleSchedulePolicy.MinuteOfDay(time));

    private static int Elapsed(long? started, long currentMinute) => started switch
    {
        null => 0,
        SettledSentinel => int.MaxValue,
        long s => (int)Math.Clamp(currentMinute - s, 0L, int.MaxValue),
    };
}

/// <summary>Where a resident stands analytically at one moment (#11639).</summary>
internal enum PersonPresenceMode
{
    /// <summary>Suppressed in <see cref="PeopleLedger"/> (dead, removed, travelling, off-stage, or relocated elsewhere).</summary>
    Suppressed,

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

    internal static int MinuteOfDay(WorldTime time)
    {
        double wrapped = time.DayFraction - Math.Floor(time.DayFraction);
        return Math.Clamp((int)Math.Floor(wrapped * MinutesPerDay), 0, MinutesPerDay - 1);
    }

    /// <summary>Evaluates every resident in a town at one instant, enforcing single-body ledger suppression and inn capacity.</summary>
    internal static IReadOnlyList<ScheduledActivity> EvaluateTown(
        TownRoster roster,
        TownAnchorSet anchors,
        PeopleCatalog catalog,
        PeopleLedger? ledger,
        WorldTime time,
        EnvironmentChannels weather,
        PeopleShelterElapsed shelterElapsed)
    {
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(anchors);
        ArgumentNullException.ThrowIfNull(catalog);

        ScheduledActivity[] raw = [.. roster.People.Select(person =>
            Evaluate(roster.WorldSeed, person, anchors, catalog, ledger, time, weather, shelterElapsed))];

        // Enforce per-inn capacity cap (deterministic priority by keyed hash; overflow returns to home indoors).
        int innCount = anchors.ByKind(TownAnchorKind.InnDoor).Count;
        int capacity = innCount * catalog.Schedules.InnCapacity;
        if (innCount == 0 || capacity <= 0) return raw;

        List<(int Index, ulong Priority)> innVisitors = [];
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i].Presence != PersonPresenceMode.Suppressed && raw[i].Anchor.Kind == TownAnchorKind.InnDoor)
                innVisitors.Add((i, TownPopulation.Hash($"inn-priority|{roster.WorldSeed}|{time.Day}|{raw[i].PersonId.Value}")));
        }

        if (innVisitors.Count <= capacity) return raw;

        HashSet<int> admitted = [.. innVisitors.OrderByDescending(v => v.Priority).Take(capacity).Select(v => v.Index)];
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i].Presence != PersonPresenceMode.Suppressed && raw[i].Anchor.Kind == TownAnchorKind.InnDoor && !admitted.Contains(i))
            {
                TownAnchor homeDoor = anchors.HomeDoorFor(roster.People[i].Home);
                raw[i] = raw[i] with
                {
                    Presence = PersonPresenceMode.IndoorsOffStage,
                    Anchor = homeDoor,
                    DoorAnchor = homeDoor,
                    Reason = raw[i].Reason + "-inn-overflow-home",
                };
            }
        }

        return raw;
    }

    /// <summary>Evaluates one resident's analytical placement at <paramref name="time"/> and <paramref name="weather"/>.</summary>
    internal static ScheduledActivity Evaluate(
        ulong worldSeed,
        PersonRecord person,
        TownAnchorSet anchors,
        PeopleCatalog catalog,
        PeopleLedger? ledger,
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

        // 1. Ledger single-body suppression: dead, removed, travelling, off-stage, or relocated residents never spawn at home.
        if (ledger is not null && ledger.IsHomeSlotSuppressed(person.Id, person.SettlementKey))
        {
            return new ScheduledActivity(
                person.Id,
                PersonPresenceMode.Suppressed,
                "suppressed",
                homeDoor,
                homeDoor,
                profile.Id,
                "ledger-suppressed",
                jitter,
                shelterDelay);
        }

        // 2. Resolve the active daily block using the resident's deterministic minute jitter.
        int minuteOfDay = MinuteOfDay(time);
        int shiftedMinute = NormalizeMinute(minuteOfDay - jitter);
        ScheduleBlockSpec block = SelectBlock(profile, shiftedMinute);

        // 3. Resolve target anchor and whether this block is indoors/off-stage.
        bool indoors = block.Indoors;
        string activity = block.Activity;
        string reason = block.Activity;
        TownAnchor anchor = ResolveTargetAnchor(worldSeed, person, block, anchors, time, socialRoll, devotionalRoll,
            profile.EveningSocialShare, profile.DevotionalShare, ref indoors, ref activity, ref reason);

        // 4. Continuous weather-channel sheltering (rain & cold — never a weather enum), staggered by per-person delay.
        if (!indoors && block.SheltersInWeather)
        {
            bool rainExceeded = weather.Precipitation >= profile.ShelterRainThreshold && !anchor.Covered;
            bool severeExceeded = weather.Precipitation >= PeopleWeatherShelterClock.SevereRainThreshold
                || weather.Cold >= profile.ShelterColdThreshold
                || weather.Wind >= PeopleWeatherShelterClock.SevereWindThreshold;

            if (rainExceeded || severeExceeded)
            {
                int elapsed = severeExceeded
                    ? Math.Max(shelterElapsed.SevereElapsedMinutes, shelterElapsed.RainElapsedMinutes)
                    : shelterElapsed.RainElapsedMinutes;
                if (elapsed >= shelterDelay)
                {
                    // Residents with a strong evening-social affinity may shelter at an inn if one stands in town; else home.
                    double innShelterChance = Math.Clamp(profile.EveningSocialShare + person.EveningSocialNudge, 0, 1);
                    IReadOnlyList<TownAnchor> inns = anchors.ByKind(TownAnchorKind.InnDoor);
                    if (inns.Count > 0 && socialRoll < innShelterChance)
                    {
                        TownAnchor innDoor = inns[(int)(TownPopulation.Hash($"shelter-inn|{worldSeed}|{person.Id.Value}") % (ulong)inns.Count)];
                        return new ScheduledActivity(
                            person.Id,
                            PersonPresenceMode.IndoorsOffStage,
                            "shelter",
                            innDoor,
                            innDoor,
                            profile.Id,
                            severeExceeded ? "severe-shelter-inn" : "rain-shelter-inn",
                            jitter,
                            shelterDelay);
                    }

                    return new ScheduledActivity(
                        person.Id,
                        PersonPresenceMode.IndoorsOffStage,
                        "shelter",
                        homeDoor,
                        homeDoor,
                        profile.Id,
                        severeExceeded ? "severe-shelter-home" : "rain-shelter-home",
                        jitter,
                        shelterDelay);
                }

                reason += "-weather-linger";
            }
        }

        PersonPresenceMode mode = indoors ? PersonPresenceMode.IndoorsOffStage : PersonPresenceMode.Outdoors;
        TownAnchor doorAnchor = indoors ? (anchor.Kind is TownAnchorKind.HomeDoor or TownAnchorKind.InnDoor ? anchor : homeDoor) : homeDoor;
        return new ScheduledActivity(
            person.Id,
            mode,
            activity,
            anchor,
            doorAnchor,
            profile.Id,
            reason,
            jitter,
            shelterDelay);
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
                // Residents without a dedicated workplace anchor work in gardens, quays, market, or streets.
                return PickFallback(anchors, seed, TownAnchorKind.MarketSpot, TownAnchorKind.StreetStroll, TownAnchorKind.HomeDoor) ?? homeDoor;

            case ScheduleTargetKind.Inn:
            {
                double effectiveShare = Math.Clamp(baseEveningShare + person.EveningSocialNudge, 0, 1);
                IReadOnlyList<TownAnchor> inns = anchors.ByKind(TownAnchorKind.InnDoor);
                if (inns.Count > 0 && (block.Activity != "evening-social" || socialRoll < effectiveShare))
                {
                    indoors = true;
                    reason = block.Activity == "evening-social" ? "evening-inn" : "midday-inn";
                    return Pick(inns, seed);
                }

                indoors = true;
                reason = "evening-home";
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
