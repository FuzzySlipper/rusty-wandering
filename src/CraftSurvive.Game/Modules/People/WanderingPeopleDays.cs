using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Weather;
using RustyWorlds.Actors;
using RustyWorlds.Days;
using RustyWorlds.Developing;
using RustyWorlds.Residents;
using RustyWorlds.Towns;
using WorldsBuilding = RustyWorlds.Towns.Building;
using WorldsTownPlan = RustyWorlds.Towns.TownPlan;
using WorldsTowns = RustyWorlds.Towns.Towns;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// Per-resident analytical breakdown of usual day, weather shelter eligibility, and evening social eligibility
/// produced by <see cref="PeopleSchedulePolicy"/> and arbitrated by <see cref="WanderingPeopleDays"/> through
/// <see cref="RustyWorlds.Days.Reasons"/>, <see cref="WeatherShelter"/>, and <see cref="SocialVisits"/> (#13114, #13422).
/// </summary>
internal readonly record struct ScheduleEvaluationComponents(
    ScheduledActivity UsualDay,
    ScheduledActivity? WeatherShelter,
    double BlockEndSeconds,
    bool UsualBlockIndoors = false,
    bool UsualBlockSheltersInWeather = false,
    bool WeatherShelterNeeded = false,
    bool WeatherShelterSevere = false,
    bool IsEveningSocialBlock = false,
    double EveningSocialChance = 0.0,
    double SocialRoll = 1.0);

/// <summary>
/// Owns Rusty Worlds' shared living-world Days (<see cref="RustyWorlds.Days.Reasons"/>, <see cref="SetOut"/>,
/// <see cref="DayOverrides"/>, <see cref="WeatherShelter"/>, <see cref="SocialVisits"/>, <see cref="OpeningHours"/>,
/// <see cref="Stay"/>, <see cref="Being"/>, <see cref="InTown"/>) and town seating (<see cref="WorldsTowns"/>)
/// for one settlement (#13114, #13422).
/// <para>
/// Resolves priority order cleanly through one shared <see cref="Reasons"/> stack:
/// <list type="number">
/// <item><c>what became of them</c> (<see cref="Reason.WhatBecame"/> — dead or down in <see cref="Ledger"/>)</item>
/// <item><c>with somebody or on the way</c> (<see cref="Reason.WithSomebody"/> — in company or journeying)</item>
/// <item><c>something they have set out to do</c> (<see cref="SetOut.AsReason"/> — live errands &amp; quests)</item>
/// <item><c>afraid</c> — sheltering indoors until fright passes (<see cref="Townsperson.AfraidUntil"/>)</item>
/// <item><c>hurt</c> — recovering at home while below half health (<see cref="Townsperson.KeepsToTheHouse"/>)</item>
/// <item><c>special day</c> (<see cref="DayOverrides.AsReason"/> — holidays, market days, and curfews)</item>
/// <item><c>weather</c> (<see cref="RustyWorlds.Days.WeatherShelter.AsReason"/> — continuous weather sheltering with active-spell retention &amp; leave linger)</item>
/// <item><c>evening social visit</c> (<see cref="RustyWorlds.Days.SocialVisits.AsReason"/> — off-duty tavern/inn gatherings with deterministic attendance, jitter, &amp; capacity sharing)</item>
/// <item><c>their day</c> (<c>IsUsual = true</c>) — deterministic daily schedule blocks coordinated with <see cref="TownOpeningHours"/></item>
/// </list>
/// </para>
/// </summary>
internal sealed class WanderingPeopleDays : ITownSource, ITownRules, IWeatherShelterRules, ISocialVisitRules
{
    internal static readonly GoodFor InnSeat = new("inn");
    internal static readonly GoodFor HomeSeat = new("home");

    internal const string ReasonWhatBecame = "what became of them";
    internal const string ReasonWithSomebody = "with somebody or on the way";
    internal const string ReasonErrand = "something they have set out to do";
    internal const string ReasonAfraid = "afraid";
    internal const string ReasonHurt = "hurt";
    internal const string ReasonSpecialDay = "special day";
    internal const string ReasonWeather = "weather";
    internal const string ReasonSocialVisit = "evening social visit";
    internal const string ReasonUsualDay = "their day";

    private const int HomeBuildingCapacity = 64;
    private const double MinBlockRemainingSeconds = 1.0;
    private const string LandPlace = "land";

    // Post-rain indoor linger and social visit stagger in world clock seconds (1 in-game minute = 5/6 real seconds).
    internal const double WeatherLeaveLingerSeconds = 3.0 * TownOpeningHours.SecondsPerMinute;
    internal const double SocialArrivalJitterSeconds = 10.0 * TownOpeningHours.SecondsPerMinute;
    internal const double SocialDepartureJitterSeconds = 10.0 * TownOpeningHours.SecondsPerMinute;

    private readonly ulong worldSeed;
    private readonly string townKey;
    private readonly TownAnchorSet anchors;
    private readonly PeopleCatalog catalog;
    private readonly Ledger? ledger;

    private readonly List<WorldsBuilding> buildings = [];
    private readonly Dictionary<int, TownAnchor> buildingAnchors = [];
    private readonly Dictionary<int, GoodFor> buildingSeats = [];
    private readonly Dictionary<string, int> doorIdToBuilding = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TownAnchor> anchorById = new(StringComparer.Ordinal);

    private readonly WorldsTowns worldsTowns;
    private readonly SetOut setOut;
    private readonly DayOverrides dayOverrides;
    private readonly WeatherShelter weatherShelter;
    private readonly SocialVisits socialVisits;
    private readonly Reasons reasons;

    private readonly Dictionary<ActorId, PersonRecord> recordByActor = [];
    private readonly Dictionary<ActorId, Townsperson> liveByActor = [];
    private readonly Dictionary<ActorId, ScheduleEvaluationComponents> componentsByActor = [];
    private readonly Dictionary<(ActorId Who, string What), (TownAnchor Anchor, bool Indoors, string ReasonTag)> errandTargets = [];

    private WorldTime currentTime;
    private EnvironmentChannels currentWeather = EnvironmentChannels.Clear;
    private PeopleShelterElapsed currentElapsed = PeopleShelterElapsed.Settled;
    private double currentAtSeconds;
    private bool settledOnce;

    internal WanderingPeopleDays(
        ulong worldSeed,
        TownAnchorSet anchors,
        PeopleCatalog catalog,
        Ledger? ledger = null,
        DayOverrides? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(anchors);
        ArgumentNullException.ThrowIfNull(catalog);

        this.worldSeed = worldSeed;
        townKey = anchors.SettlementKey;
        this.anchors = anchors;
        this.catalog = catalog;
        this.ledger = ledger;

        BuildTownBuildings();

        worldsTowns = new WorldsTowns(this, this);
        setOut = new SetOut(OnSetOutOver);
        dayOverrides = overrides ?? new DayOverrides { Name = ReasonSpecialDay };

        weatherShelter = new WeatherShelter(this, ReadWeather)
        {
            Threshold = PeopleWeatherShelterClock.LightRainThreshold,
            MaxEnterJitter = 0, // per-channel continuous onset delay is enforced in NeedsShelter
            MaxLeaveJitter = WeatherLeaveLingerSeconds,
            DayLength = WorldClock.DaySeconds,
            UntilCleared = "the weather clears",
            IsUsual = true,
        };

        socialVisits = new SocialVisits(TownOpeningHours.EveningSocialWindow, this)
        {
            Overrides = dayOverrides,
            HubId = TownOpeningHours.InnService,
            MaxArrivalJitter = SocialArrivalJitterSeconds,
            MaxDepartureJitter = SocialDepartureJitterSeconds,
            IsUsual = true,
        };

        List<Reason> lines = [];
        if (ledger is not null)
        {
            lines.Add(Reason.WhatBecame(ledger, ReasonWhatBecame));
            lines.Add(Reason.WithSomebody(ledger, ReasonWithSomebody));
        }

        lines.Add(setOut.AsReason(ReasonErrand));
        lines.Add(new Reason(ReasonAfraid, AskAfraid));
        lines.Add(new Reason(ReasonHurt, AskHurt));
        lines.Add(dayOverrides.AsReason(ReasonSpecialDay, WorldClock.DaySeconds, isUsual: true));
        lines.Add(weatherShelter.AsReason(ReasonWeather));
        lines.Add(socialVisits.AsReason(ReasonSocialVisit));
        lines.Add(new Reason(ReasonUsualDay, AskUsualDay) { IsUsual = true });

        reasons = new Reasons(worldsTowns, lines);
    }

    internal WorldsTowns Towns => worldsTowns;
    internal SetOut SetOut => setOut;
    internal DayOverrides Overrides => dayOverrides;
    internal WeatherShelter WeatherShelter => weatherShelter;
    internal SocialVisits SocialVisits => socialVisits;
    internal Reasons Reasons => reasons;
    internal double? NextErrandAt => setOut.NextAt;
    internal IReadOnlyList<WorldsBuilding> TownBuildings => buildings;

    /// <summary>Matches generated residents to this settlement's live <see cref="RustyWorlds.Towns.Building"/> workplaces via <see cref="WorkplaceMatcher"/> (#13442).</summary>
    internal WorkplaceReport MatchWorkplaces(IReadOnlyList<DrawnPerson> people, WardrobeCatalog wardrobeCatalog) =>
        TownWorkplaces.Match(people, wardrobeCatalog, buildings);

    /// <summary>Raised when one or more <see cref="SetOut"/> errands complete or expire.</summary>
    internal event Action<IReadOnlyList<SetOutOver>>? ErrandsEnded;

    /// <summary>Returns whether <paramref name="service"/> is open at <paramref name="atSeconds"/> under <see cref="TownOpeningHours"/> and <see cref="Overrides"/> (#13422).</summary>
    internal bool IsServiceOpen(string service, double atSeconds, out string? whyClosed)
    {
        bool open = TownOpeningHours.IsServiceOpen(service, atSeconds, dayOverrides, out OpeningHours effective, out string? overrideWhy);
        if (open)
        {
            whyClosed = null;
            return true;
        }

        whyClosed = !string.IsNullOrWhiteSpace(overrideWhy)
            ? overrideWhy
            : effective.IsAlwaysClosed
                ? TownOpeningHours.ClosedAllDayMessage
                : $"Closed — opens at {OpeningHours.FormatTime(effective.Opens, effective.DayLength)}.";
        return false;
    }

    /// <summary>Returns the closure message for <paramref name="service"/> at <paramref name="atSeconds"/>, or null if open (#13422).</summary>
    internal string? DescribeServiceClosed(string service, double atSeconds) =>
        TownOpeningHours.DescribeClosed(service, atSeconds, dayOverrides);

    /// <summary>Earliest pending weather-shelter leave/enter transition strictly after <paramref name="atSeconds"/> across <paramref name="people"/> (#13422).</summary>
    internal double? NextShelterChangeAt(IReadOnlyList<ActorId> people, double atSeconds) =>
        weatherShelter.NextChange(people, atSeconds);

    /// <summary>
    /// Evaluates every resident in an analytical town through shared <see cref="RustyWorlds.Days.Reasons"/>,
    /// <see cref="RustyWorlds.Days.WeatherShelter"/>, <see cref="RustyWorlds.Days.SocialVisits"/>,
    /// and <see cref="RustyWorlds.Towns.Towns"/> (enforcing per-inn capacity natively via <see cref="Town.Share"/>, #13114, #13422).
    /// </summary>
    internal static ScheduledActivity[] EvaluateAnalyticalTown(
        TownRoster roster,
        TownAnchorSet anchors,
        PeopleCatalog catalog,
        WorldTime time,
        EnvironmentChannels weather,
        PeopleShelterElapsed shelterElapsed,
        DayOverrides? overrides = null)
    {
        WanderingPeopleDays days = new(roster.WorldSeed, anchors, catalog, ledger: null, overrides: overrides);
        return days.EvaluateRecords(roster.People, time, weather, shelterElapsed);
    }

    /// <summary>Evaluates a pure list of <see cref="PersonRecord"/>s through <see cref="Reasons.Begin"/> and <see cref="Reasons.Now"/>.</summary>
    internal ScheduledActivity[] EvaluateRecords(
        IReadOnlyList<PersonRecord> records,
        WorldTime time,
        EnvironmentChannels weather,
        PeopleShelterElapsed shelterElapsed)
    {
        currentTime = time;
        currentWeather = weather;
        currentElapsed = shelterElapsed;
        currentAtSeconds = time.Seconds;

        recordByActor.Clear();
        liveByActor.Clear();
        componentsByActor.Clear();

        ActorId[] ids = new ActorId[records.Count];
        for (int i = 0; i < records.Count; i++)
        {
            ActorId who = new(records[i].Id.Value);
            ids[i] = who;
            recordByActor[who] = records[i];
            componentsByActor[who] = PeopleSchedulePolicy.EvaluateComponents(
                worldSeed, records[i], anchors, catalog, time, weather, shelterElapsed);
        }

        reasons.Begin(townKey, ids, time.Seconds, time.Day);
        settledOnce = true;

        ScheduledActivity[] resolved = new ScheduledActivity[records.Count];
        for (int i = 0; i < records.Count; i++)
        {
            ActorId who = ids[i];
            Being? being = reasons.Now(who, time.Seconds);
            resolved[i] = ResolveScheduledActivity(who, records[i], componentsByActor[who], being);
        }

        return resolved;
    }

    /// <summary>
    /// Evaluates every live resident in the active town through shared <see cref="Reasons.Begin"/>,
    /// <see cref="SetOut"/>, <see cref="WeatherShelter"/>, <see cref="SocialVisits"/>, and <see cref="WorldsTowns"/> seating (#13114, #13422).
    /// </summary>
    internal ScheduledActivity[] EvaluateLiveTown(
        IReadOnlyList<Townsperson> people,
        WorldTime time,
        EnvironmentChannels weather,
        PeopleShelterElapsed shelterElapsed)
    {
        currentTime = time;
        currentWeather = weather;
        currentElapsed = shelterElapsed;
        currentAtSeconds = time.Seconds;

        StepErrands(time.Seconds);

        recordByActor.Clear();
        liveByActor.Clear();
        componentsByActor.Clear();

        ActorId[] ids = new ActorId[people.Count];
        for (int i = 0; i < people.Count; i++)
        {
            Townsperson live = people[i];
            ActorId who = live.Who.Value != 0 ? live.Who : new ActorId(live.Person.Id.Value);
            ids[i] = who;
            recordByActor[who] = live.Person;
            liveByActor[who] = live;
            componentsByActor[who] = PeopleSchedulePolicy.EvaluateComponents(
                worldSeed, live.Person, anchors, catalog, time, weather, shelterElapsed);
        }

        reasons.Begin(townKey, ids, time.Seconds, time.Day);
        settledOnce = true;

        ScheduledActivity[] resolved = new ScheduledActivity[people.Count];
        for (int i = 0; i < people.Count; i++)
        {
            ActorId who = ids[i];
            Being? being = reasons.Now(who, time.Seconds);
            resolved[i] = ResolveScheduledActivity(who, people[i].Person, componentsByActor[who], being);
        }

        return resolved;
    }

    /// <summary>Looks up a resident's current <see cref="Being"/> from <see cref="Reasons.Now"/> without mutating state.</summary>
    internal Being? Now(ActorId who, double atSeconds) =>
        settledOnce ? reasons.Now(who, atSeconds) : null;

    /// <summary>Captures active <see cref="WeatherShelterState"/>, per-channel weather clock onset state, and <see cref="SetOut"/> errands for <see cref="World.SaveManifest.TownRoutines"/> (#13422).</summary>
    internal TownRoutinesSnapshot ReadSnapshot(
        double? lastBadWeatherEndedSeconds,
        WeatherShelterClockState? weatherClock = null)
    {
        WeatherShelterState shelterState = weatherShelter.Read();
        IReadOnlyList<SetOutEntry> active = setOut.Read();
        List<SavedErrandEntry> savedErrands = new(active.Count);
        for (int i = 0; i < active.Count; i++)
        {
            SetOutEntry entry = active[i];
            if (entry.Stay.Until.At is not double until || !double.IsFinite(until) || until <= entry.Since)
                continue;
            if (!errandTargets.TryGetValue((entry.Who, entry.What), out var target))
                continue;
            savedErrands.Add(new SavedErrandEntry(
                entry.Who,
                entry.What,
                entry.Since,
                entry.Stay.Does,
                until,
                target.Anchor.Id,
                target.Indoors,
                target.ReasonTag));
        }

        if (shelterState.SpellSince is null
            && shelterState.Sheltering.Count == 0
            && lastBadWeatherEndedSeconds is null
            && savedErrands.Count == 0
            && weatherClock is null)
        {
            return TownRoutinesSnapshot.Empty;
        }

        return new TownRoutinesSnapshot(townKey, shelterState, lastBadWeatherEndedSeconds, savedErrands, weatherClock);
    }

    /// <summary>Restores saved <see cref="WeatherShelterState"/> and active <see cref="SetOut"/> errands for this settlement (#13422).</summary>
    internal void RestoreSnapshot(TownRoutinesSnapshot snapshot, double nowSeconds)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!string.Equals(snapshot.TownKey, townKey, StringComparison.Ordinal))
            return;

        currentAtSeconds = nowSeconds;
        weatherShelter.Restore(snapshot.WeatherShelter);

        errandTargets.Clear();
        List<SetOutEntry> restoredEntries = new(snapshot.Errands.Count);
        for (int i = 0; i < snapshot.Errands.Count; i++)
        {
            SavedErrandEntry saved = snapshot.Errands[i];
            if (saved.UntilSeconds <= nowSeconds) continue;
            TownAnchor destination = anchorById.TryGetValue(saved.DestinationAnchorId, out TownAnchor? found)
                ? found
                : anchors.FallbackArrival;
            Stay stay = BuildStayForAnchor(saved.Activity, Ends.On(saved.UntilSeconds), destination, saved.Indoors, allowInnOverflowToHome: false);
            errandTargets[(saved.Who, saved.What)] = (destination, saved.Indoors, saved.ReasonTag);
            restoredEntries.Add(new SetOutEntry(saved.Who, saved.What, saved.SinceSeconds, stay));
        }

        setOut.Restore(restoredEntries);
    }

    /// <summary>Starts a live <see cref="SetOut"/> errand for <paramref name="who"/> and settles their town seat (#13114).</summary>
    internal void BeginErrand(
        ActorId who,
        string what,
        string activity,
        TownAnchor destination,
        bool indoors,
        double untilSeconds,
        double nowSeconds,
        string? reasonTag = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(what);
        ArgumentException.ThrowIfNullOrWhiteSpace(activity);
        ArgumentNullException.ThrowIfNull(destination);

        currentAtSeconds = nowSeconds;
        double safeUntil = Math.Max(untilSeconds, nowSeconds + MinBlockRemainingSeconds);
        Stay stay = BuildStayForAnchor(activity, Ends.On(safeUntil), destination, indoors, allowInnOverflowToHome: false);
        errandTargets[(who, what)] = (destination, indoors, string.IsNullOrWhiteSpace(reasonTag) ? $"errand-{what}" : reasonTag);
        setOut.Begin(who, what, stay, nowSeconds);
        if (settledOnce)
            reasons.Settle(nowSeconds, [who]);
    }

    /// <summary>Ends one named <see cref="SetOut"/> errand early and settles the resident back into their day.</summary>
    internal bool EndErrand(ActorId who, string what, double nowSeconds)
    {
        currentAtSeconds = nowSeconds;
        bool ended = setOut.End(who, what);
        errandTargets.Remove((who, what));
        if (ended && settledOnce)
            reasons.Settle(nowSeconds, [who]);
        return ended;
    }

    /// <summary>Ends all active <see cref="SetOut"/> errands for <paramref name="who"/> (e.g. when downed or departing town).</summary>
    internal int EndAllErrands(ActorId who, double nowSeconds)
    {
        currentAtSeconds = nowSeconds;
        int ended = setOut.EndAll(who);
        List<(ActorId Who, string What)> toRemove = [.. errandTargets.Keys.Where(k => k.Who == who)];
        foreach ((ActorId w, string what) in toRemove)
            errandTargets.Remove((w, what));
        if (ended > 0 && settledOnce)
            reasons.Settle(nowSeconds, [who]);
        return ended;
    }

    /// <summary>Ends a named errand across everyone in town (e.g. when a quest or incident ends).</summary>
    internal int EndErrandsFor(string what, double nowSeconds)
    {
        currentAtSeconds = nowSeconds;
        int ended = setOut.EndFor(what);
        List<(ActorId Who, string What)> toRemove = [.. errandTargets.Keys.Where(k => string.Equals(k.What, what, StringComparison.Ordinal))];
        foreach ((ActorId w, string keyWhat) in toRemove)
            errandTargets.Remove((w, keyWhat));
        if (ended > 0 && settledOnce)
            reasons.SettleAll(nowSeconds);
        return ended;
    }

    /// <summary>Settles any <see cref="SetOut"/> errands whose deadline has passed at <paramref name="nowSeconds"/>.</summary>
    internal bool StepErrands(double nowSeconds)
    {
        currentAtSeconds = nowSeconds;
        bool any = false;
        while (setOut.NextAt is double due && due <= nowSeconds)
        {
            setOut.SettleAt(due);
            any = true;
        }
        return any;
    }

    /// <summary>Returns the current active <see cref="SetOutEntry"/>s (for save inspection and developer readouts).</summary>
    internal IReadOnlyList<SetOutEntry> ReadErrands() => setOut.Read();

    /// <summary>
    /// Formats <see cref="Reasons.Explain"/> (and <see cref="WorldsTowns.Explain"/> plus any extra explainers)
    /// for <paramref name="who"/> via shared <see cref="RustyWorlds.Developing.Inspector"/> (#13114).
    /// </summary>
    internal string ExplainActor(
        ActorId who,
        Roster roster,
        Ledger inspectorLedger,
        Func<ActorId, string> nameOf,
        Func<ActorId> playerActor,
        IReadOnlyList<IExplains>? extraExplainers = null)
    {
        List<IExplains> explainers = [reasons, worldsTowns];
        if (extraExplainers is not null)
        {
            for (int i = 0; i < extraExplainers.Count; i++)
                explainers.Add(extraExplainers[i]);
        }

        Inspector inspector = new(
            roster,
            inspectorLedger,
            nameOf,
            FormatWorldClockTime,
            playerActor,
            explainers);
        Inspected inspected = inspector.Of(who);
        return inspected.ToString();
    }

    /// <summary>Multi-line summary of the active town's <see cref="Reasons"/> distribution, opening hours, weather shelter, social visits, errands, and inn seating (#13114, #13422).</summary>
    internal string Summary(IReadOnlyList<Townsperson> people, double atSeconds)
    {
        Dictionary<string, int> byReason = new(StringComparer.Ordinal);
        int innSeated = 0;
        int sheltering = 0;
        int visiting = 0;
        int innCapacity = anchors.ByKind(TownAnchorKind.InnDoor).Count * catalog.Schedules.InnCapacity;
        int activeErrands = setOut.Read().Count;

        for (int i = 0; i < people.Count; i++)
        {
            ActorId who = people[i].Who.Value != 0 ? people[i].Who : new ActorId(people[i].Person.Id.Value);
            Being? being = Now(who, atSeconds);
            string key = being?.Reason ?? "unset";
            byReason[key] = byReason.TryGetValue(key, out int prev) ? prev + 1 : 1;
            if (being?.Seat is Seat seat && seat.For == InnSeat)
                innSeated++;
            if (string.Equals(key, ReasonWeather, StringComparison.Ordinal))
                sheltering++;
            if (string.Equals(key, ReasonSocialVisit, StringComparison.Ordinal))
                visiting++;
        }

        bool shopsOpen = IsServiceOpen(TownOpeningHours.ProvisionerService, atSeconds, out _);
        bool innOpen = IsServiceOpen(TownOpeningHours.InnService, atSeconds, out _);

        StringBuilder sb = new();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"Town: {townKey} ({people.Count} residents) · Clock: {FormatWorldClockTime(atSeconds)}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"OpeningHours: shops={(shopsOpen ? "open" : "closed")}, inn={(innOpen ? "open" : "closed")} · WeatherShelter={sheltering} · SocialVisits={visiting}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"Inn seats: {innSeated}/{innCapacity} · Active errands (SetOut): {activeErrands}"));
        string breakdown = byReason.Count == 0
            ? "none"
            : string.Join(", ", byReason.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => $"{kv.Key}={kv.Value}"));
        sb.AppendLine($"Governing reasons: {breakdown}");

        IReadOnlyList<SetOutEntry> errands = setOut.Read();
        if (errands.Count > 0)
        {
            sb.AppendLine("Active errands:");
            foreach (SetOutEntry entry in errands)
            {
                string whoName = recordByActor.TryGetValue(entry.Who, out PersonRecord? rec) ? rec.FullName : entry.Who.ToString();
                string until = entry.Stay.Until.At is double at ? FormatWorldClockTime(at) : (entry.Stay.Until.With ?? "done");
                sb.AppendLine($"  {whoName}: {entry.What} ({entry.Stay.Does}) until {until}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    internal static string FormatWorldClockTime(double seconds)
    {
        if (!double.IsFinite(seconds)) return "later";
        double dayHours = 24d;
        double totalDays = seconds / WorldClock.DaySeconds;
        long day = (long)Math.Floor(totalDays);
        double frac = totalDays - day;
        double hours = frac * dayHours;
        int h = Math.Clamp((int)Math.Floor(hours), 0, 23);
        int m = Math.Clamp((int)Math.Floor((hours - h) * 60d), 0, 59);
        return string.Create(CultureInfo.InvariantCulture, $"Day {day + 1} {h:D2}:{m:D2}");
    }

    // --- ITownSource & ITownRules ---

    public IReadOnlyList<WorldsBuilding> Buildings(string town) =>
        string.Equals(town, townKey, StringComparison.Ordinal) ? buildings : [];

    public WorldsTownPlan Plan(string town) => WorldsTownPlan.Empty;

    public Site SiteOf(string town, BuildingChange change, WorldsTownPlan plan) => null!;

    public IReadOnlyList<TownSpot> Spots(string town, int building)
    {
        if (!string.Equals(town, townKey, StringComparison.Ordinal)
            || !buildingAnchors.TryGetValue(building, out TownAnchor? anchor)
            || !buildingSeats.TryGetValue(building, out GoodFor seatKind))
            return [];

        return [new TownSpot(anchor.Id, seatKind, SpotOf(anchor), Cover.Indoors)];
    }

    public bool MayUse(ActorId who, Town town, WorldsBuilding building, GoodFor what, double at) => true;
    public void Changed(Town town, TownChange change) { }
    public void ReliedOn(ActorId who, Town town, TownChange change) { }
    public void Shared(Town town) { }
    public void Moved(ActorId who, Town town, Seat? was, Seat? now) { }

    // --- IWeatherShelterRules (owned by RustyWorlds.Days.WeatherShelter, #13422) ---

    public bool NeedsShelter(ActorId who, double at) =>
        componentsByActor.TryGetValue(who, out ScheduleEvaluationComponents comp) && comp.WeatherShelterNeeded;

    public bool RemainsSheltered(ActorId who, double at) =>
        componentsByActor.TryGetValue(who, out ScheduleEvaluationComponents comp)
        && !comp.UsualBlockIndoors
        && comp.UsualBlockSheltersInWeather;

    public InTown? ShelterFor(ActorId who, double at)
    {
        if (!recordByActor.TryGetValue(who, out PersonRecord? person))
            return null;

        componentsByActor.TryGetValue(who, out ScheduleEvaluationComponents comp);
        TownAnchor door = comp.WeatherShelter?.DoorAnchor
            ?? PeopleSchedulePolicy.ShelteredFor(
                worldSeed, person, anchors, catalog,
                comp.WeatherShelterSevere ? "severe" : "rain",
                comp.UsualDay.JitterMinutes,
                comp.UsualDay.ShelterDelayMinutes,
                comp.SocialRoll).DoorAnchor;
        return BuildInTownChoices(door, allowInnOverflowToHome: true, person);
    }

    public string Does(ActorId who, double at) => "shelter";

    private WeatherReading ReadWeather(double at)
    {
        double severity = PeopleWeatherShelterClock.ShelterSeverity(currentWeather);
        return severity >= PeopleWeatherShelterClock.LightRainThreshold
            ? new WeatherReading(severity, Since: currentElapsed.SpellSinceSeconds, Until: null, LastEnded: null)
            : new WeatherReading(0d, Since: null, Until: null, LastEnded: currentElapsed.LastBadWeatherEndedSeconds);
    }

    // --- ISocialVisitRules (owned by RustyWorlds.Days.SocialVisits, #13422) ---

    public bool MayVisit(ActorId who, double at)
    {
        if (anchors.ByKind(TownAnchorKind.InnDoor).Count == 0)
            return false;
        if (!componentsByActor.TryGetValue(who, out ScheduleEvaluationComponents comp) || !comp.IsEveningSocialBlock || comp.EveningSocialChance <= 0d)
            return false;
        if (!recordByActor.TryGetValue(who, out PersonRecord? person))
            return false;

        // Verify the resident is off-duty using RustyWorlds' shared OpeningHours + DayOverrides check (#13422).
        PeopleScheduleProfile profile = catalog.Schedules.Profiles[person.ScheduleId];
        OpeningHours workHours = PeopleSchedulePolicy.WorkHoursFor(profile, comp.UsualDay.JitterMinutes);
        return SocialVisits.IsOffDuty(workHours, at, dayOverrides, person.Work?.Service);
    }

    public InTown? HubFor(ActorId who, double at)
    {
        if (!recordByActor.TryGetValue(who, out PersonRecord? person))
            return null;
        IReadOnlyList<TownAnchor> inns = anchors.ByKind(TownAnchorKind.InnDoor);
        if (inns.Count == 0)
            return null;

        long sessionDay = OpeningHours.DayOf(at, WorldClock.DaySeconds);
        ulong pickSeed = TownPopulation.Hash($"social-inn|{worldSeed}|{person.Id.Value}|{sessionDay}");
        TownAnchor preferredInn = inns[(int)(pickSeed % (ulong)inns.Count)];
        return BuildInTownChoices(preferredInn, allowInnOverflowToHome: true, person);
    }

    public double ChanceOf(ActorId who, long sessionDay) =>
        componentsByActor.TryGetValue(who, out ScheduleEvaluationComponents comp) ? comp.EveningSocialChance : 0d;

    string ISocialVisitRules.Does(ActorId who, double at) => "evening-social";

    // --- Reason callbacks (asked by RustyWorlds.Days.Reasons in priority order) ---

    private Stay? AskAfraid(ActorId who, double at)
    {
        if (!liveByActor.TryGetValue(who, out Townsperson? live)) return null;
        if (live.StillAfraidUntil(at) is not double afraidUntil) return null;
        ScheduledActivity shelter = PeopleSchedulePolicy.Sheltered(worldSeed, live.Person, anchors, catalog, currentTime, "afraid");
        return BuildStayForAnchor(shelter.Activity, Ends.On(afraidUntil), shelter.DoorAnchor, indoors: true, allowInnOverflowToHome: true, person: live.Person);
    }

    private Stay? AskHurt(ActorId who, double at)
    {
        if (!liveByActor.TryGetValue(who, out Townsperson? live) || !live.KeepsToTheHouse) return null;
        TownAnchor home = anchors.HomeDoorFor(live.Person.Home);
        return BuildStayForAnchor("recover", Ends.When("healed enough"), home, indoors: true, allowInnOverflowToHome: false, person: live.Person);
    }

    private Stay? AskUsualDay(ActorId who, double at)
    {
        if (!componentsByActor.TryGetValue(who, out ScheduleEvaluationComponents comp))
            return null;
        recordByActor.TryGetValue(who, out PersonRecord? person);
        ScheduledActivity usual = comp.UsualDay;
        double safeUntil = Math.Max(comp.BlockEndSeconds, at + MinBlockRemainingSeconds);

        // Coordinate shopkeeper / service keeper work blocks with active DayOverrides on service OpeningHours (#13422).
        if (person?.Work?.Service is string service)
        {
            long day = OpeningHours.DayOf(at, WorldClock.DaySeconds);
            if (dayOverrides.HoursFor(service, at, day) is HoursOverride over)
            {
                bool openByOverride = over.Hours.IsOpen(at);
                if (!openByOverride && string.Equals(usual.Activity, "work", StringComparison.Ordinal))
                {
                    // Service closed by holiday/curfew override: keeper takes the time off instead of manning the counter.
                    TownAnchor offDutyAnchor = anchors.HomeDoorFor(person.Home);
                    return BuildStayForAnchor("off-duty", Ends.On(safeUntil), offDutyAnchor, indoors: false, allowInnOverflowToHome: false, person: person);
                }

                if (openByOverride
                    && !string.Equals(usual.Activity, "work", StringComparison.Ordinal)
                    && !string.Equals(usual.Activity, "sleep", StringComparison.Ordinal)
                    && anchors.WorkAnchorFor(person.Work, person.Id.Value) is TownAnchor workAnchor)
                {
                    // Service kept open by extended-hours override: keeper stays on duty at their post.
                    return BuildStayForAnchor("work", Ends.On(safeUntil), workAnchor, indoors: false, allowInnOverflowToHome: false, person: person);
                }
            }
        }

        bool indoors = usual.Presence == PersonPresenceMode.IndoorsOffStage;
        TownAnchor target = indoors ? usual.DoorAnchor : usual.Anchor;
        return BuildStayForAnchor(usual.Activity, Ends.On(safeUntil), target, indoors, allowInnOverflowToHome: target.Kind == TownAnchorKind.InnDoor, person: person);
    }

    private void OnSetOutOver(IReadOnlyList<SetOutOver> over)
    {
        if (over.Count == 0) return;
        for (int i = 0; i < over.Count; i++)
            errandTargets.Remove((over[i].Entry.Who, over[i].Entry.What));
        if (settledOnce)
            reasons.Settle(currentAtSeconds, over.Select(one => one.Entry.Who));
        ErrandsEnded?.Invoke(over);
    }

    private InTown? BuildInTownChoices(TownAnchor anchor, bool allowInnOverflowToHome, PersonRecord? person)
    {
        List<Choice> choices = [];
        if (anchor.Kind == TownAnchorKind.InnDoor && doorIdToBuilding.TryGetValue(anchor.Id, out int innBldg))
        {
            choices.Add(new Choice(InnSeat, In: innBldg));
            if (allowInnOverflowToHome)
            {
                // If their preferred inn is full, try another inn in town before overflowing home (#13114).
                choices.Add(new Choice(InnSeat));
                if (person is not null)
                {
                    TownAnchor home = anchors.HomeDoorFor(person.Home);
                    if (doorIdToBuilding.TryGetValue(home.Id, out int homeBldg))
                        choices.Add(new Choice(HomeSeat, In: homeBldg));
                }
            }
        }
        else if (doorIdToBuilding.TryGetValue(anchor.Id, out int doorBldg))
        {
            choices.Add(new Choice(buildingSeats[doorBldg], In: doorBldg));
        }
        else if (person is not null && doorIdToBuilding.TryGetValue(anchors.HomeDoorFor(person.Home).Id, out int fallbackHome))
        {
            choices.Add(new Choice(HomeSeat, In: fallbackHome));
        }

        return choices.Count > 0 ? new InTown(townKey, choices) : null;
    }

    private Stay BuildStayForAnchor(
        string activity,
        Ends until,
        TownAnchor anchor,
        bool indoors,
        bool allowInnOverflowToHome,
        PersonRecord? person = null)
    {
        if (indoors && BuildInTownChoices(anchor, allowInnOverflowToHome, person) is InTown inTown)
            return new Stay(activity, until) { InTown = inTown };

        return new Stay(activity, until)
        {
            Where = new Whereabouts(WhereKind.At, SpotOf(anchor), null, anchor.Id),
        };
    }

    private ScheduledActivity ResolveScheduledActivity(
        ActorId who,
        PersonRecord person,
        ScheduleEvaluationComponents comp,
        Being? being)
    {
        TownAnchor homeDoor = anchors.HomeDoorFor(person.Home);
        if (being is null)
            return comp.UsualDay;

        // 1. Dead or Down from Ledger: live Down residents stay lying where they fell (skipped in ReconcileAnalytical),
        //    while anyone left behind while down has been taken indoors to recover at home (#12612, #13114).
        if (string.Equals(being.Reason, ReasonWhatBecame, StringComparison.Ordinal))
        {
            return comp.UsualDay with
            {
                Presence = PersonPresenceMode.IndoorsOffStage,
                Activity = "recover",
                Reason = "hurt",
                Anchor = homeDoor,
                DoorAnchor = homeDoor,
            };
        }

        // 2. Live SetOut errand!
        if (string.Equals(being.Reason, ReasonErrand, StringComparison.Ordinal))
        {
            SetOutEntry? entry = setOut.Of(who, currentAtSeconds);
            if (entry is not null && errandTargets.TryGetValue((who, entry.What), out var target))
            {
                if (target.Indoors)
                {
                    TownAnchor resolvedDoor = being.Seat is Seat s && buildingAnchors.TryGetValue(s.Building, out TownAnchor? bAnchor)
                        ? bAnchor
                        : target.Anchor;
                    return comp.UsualDay with
                    {
                        Presence = PersonPresenceMode.IndoorsOffStage,
                        Activity = being.Stay.Does,
                        Reason = target.ReasonTag,
                        Anchor = resolvedDoor,
                        DoorAnchor = resolvedDoor,
                    };
                }

                return comp.UsualDay with
                {
                    Presence = PersonPresenceMode.Outdoors,
                    Activity = being.Stay.Does,
                    Reason = target.ReasonTag,
                    Anchor = target.Anchor,
                    DoorAnchor = homeDoor,
                };
            }
        }

        // 3. Afraid override (sheltering indoors, inn capacity enforced by Towns!).
        if (string.Equals(being.Reason, ReasonAfraid, StringComparison.Ordinal))
        {
            ScheduledActivity afraid = PeopleSchedulePolicy.Sheltered(worldSeed, person, anchors, catalog, currentTime, "afraid");
            return ApplySeatChoice(afraid, being, homeDoor);
        }

        // 4. Hurt recovery at home.
        if (string.Equals(being.Reason, ReasonHurt, StringComparison.Ordinal))
        {
            return comp.UsualDay with
            {
                Presence = PersonPresenceMode.IndoorsOffStage,
                Activity = "recover",
                Reason = "hurt",
                Anchor = homeDoor,
                DoorAnchor = homeDoor,
            };
        }

        // 5. Special day override (holiday, festival, market day, or curfew via DayOverrides, #13422).
        if (string.Equals(being.Reason, ReasonSpecialDay, StringComparison.Ordinal))
        {
            if (being.Stay.InTown is not null)
            {
                ScheduledActivity specialIndoors = comp.UsualDay with
                {
                    Presence = PersonPresenceMode.IndoorsOffStage,
                    Activity = being.Stay.Does,
                    Reason = "special-day",
                    Anchor = homeDoor,
                    DoorAnchor = homeDoor,
                };
                return ApplySeatChoice(specialIndoors, being, homeDoor);
            }

            TownAnchor outdoorTarget = being.Stay.Where?.Why is string anchorId && anchorById.TryGetValue(anchorId, out TownAnchor? resolved)
                ? resolved
                : homeDoor;
            return comp.UsualDay with
            {
                Presence = PersonPresenceMode.Outdoors,
                Activity = being.Stay.Does,
                Reason = "special-day",
                Anchor = outdoorTarget,
                DoorAnchor = homeDoor,
            };
        }

        // 6. Weather sheltering (owned by RustyWorlds.Days.WeatherShelter, including active-spell retention & post-rain linger, #13422).
        if (string.Equals(being.Reason, ReasonWeather, StringComparison.Ordinal))
        {
            ScheduledActivity shelter = comp.WeatherShelter
                ?? PeopleSchedulePolicy.ShelteredFor(
                    worldSeed,
                    person,
                    anchors,
                    catalog,
                    comp.WeatherShelterSevere ? "severe" : "rain",
                    comp.UsualDay.JitterMinutes,
                    comp.UsualDay.ShelterDelayMinutes,
                    comp.SocialRoll);
            return ApplySeatChoice(shelter, being, homeDoor);
        }

        // 7. Evening social visit (owned by RustyWorlds.Days.SocialVisits, inn capacity enforced by Towns, #13422).
        if (string.Equals(being.Reason, ReasonSocialVisit, StringComparison.Ordinal))
        {
            ScheduledActivity social = comp.UsualDay with
            {
                Presence = PersonPresenceMode.IndoorsOffStage,
                Activity = being.Stay.Does,
                Reason = "evening-inn",
                Anchor = homeDoor,
                DoorAnchor = homeDoor,
            };
            return ApplySeatChoice(social, being, homeDoor);
        }

        // 8. Usual day (honoring DayOverrides on shop/service OpeningHours, #13422).
        if (being.Stay.InTown is null && being.Stay.Where?.Why is string whereAnchorId)
        {
            if (string.Equals(being.Stay.Does, "off-duty", StringComparison.Ordinal))
            {
                TownAnchor target = anchorById.TryGetValue(whereAnchorId, out TownAnchor? a) ? a : homeDoor;
                return comp.UsualDay with
                {
                    Presence = PersonPresenceMode.Outdoors,
                    Activity = "off-duty",
                    Reason = "shop-closed-override",
                    Anchor = target,
                    DoorAnchor = homeDoor,
                };
            }

            if (string.Equals(being.Stay.Does, "work", StringComparison.Ordinal)
                && !string.Equals(comp.UsualDay.Activity, "work", StringComparison.Ordinal))
            {
                TownAnchor target = anchorById.TryGetValue(whereAnchorId, out TownAnchor? a)
                    ? a
                    : anchors.WorkAnchorFor(person.Work, person.Id.Value) ?? homeDoor;
                return comp.UsualDay with
                {
                    Presence = PersonPresenceMode.Outdoors,
                    Activity = "work",
                    Reason = "extended-hours",
                    Anchor = target,
                    DoorAnchor = homeDoor,
                };
            }
        }

        return ApplySeatChoice(comp.UsualDay, being, homeDoor);
    }

    private ScheduledActivity ApplySeatChoice(ScheduledActivity baseActivity, Being being, TownAnchor homeDoor)
    {
        if (being.Stay.InTown is null)
            return baseActivity;

        bool wantedInn = being.Stay.InTown.Choices.Count > 0 && being.Stay.InTown.Choices[0].For == InnSeat;
        if (being.Seat is Seat seat && buildingAnchors.TryGetValue(seat.Building, out TownAnchor? assigned))
        {
            if (wantedInn && seat.For != InnSeat)
            {
                return baseActivity with
                {
                    Presence = PersonPresenceMode.IndoorsOffStage,
                    Anchor = assigned,
                    DoorAnchor = assigned,
                    Reason = baseActivity.Reason + "-inn-overflow-home",
                };
            }

            return baseActivity with
            {
                Presence = PersonPresenceMode.IndoorsOffStage,
                Anchor = assigned,
                DoorAnchor = assigned,
            };
        }

        // If no inn seat was free and no home seat was registered, fall back cleanly to home door.
        if (wantedInn)
        {
            return baseActivity with
            {
                Presence = PersonPresenceMode.IndoorsOffStage,
                Anchor = homeDoor,
                DoorAnchor = homeDoor,
                Reason = baseActivity.Reason + "-inn-overflow-home",
            };
        }

        return baseActivity;
    }

    private void BuildTownBuildings()
    {
        foreach (TownAnchor anchor in anchors.All)
            anchorById.TryAdd(anchor.Id, anchor);
        anchorById.TryAdd(anchors.FallbackArrival.Id, anchors.FallbackArrival);

        int nextNumber = 1;
        int innCapacity = Math.Max(0, catalog.Schedules.InnCapacity);

        foreach (TownAnchor inn in anchors.ByKind(TownAnchorKind.InnDoor))
        {
            if (doorIdToBuilding.ContainsKey(inn.Id)) continue;
            int id = nextNumber++;
            List<RoomFor> rooms = [new RoomFor(InnSeat, innCapacity), .. TownWorkplaces.RoomsForContainer("service.inn")];
            buildings.Add(new WorldsBuilding(id, inn.Id, "service.inn", rooms));
            buildingAnchors[id] = inn;
            buildingSeats[id] = InnSeat;
            doorIdToBuilding[inn.Id] = id;
        }

        foreach (TownAnchor home in anchors.ByKind(TownAnchorKind.HomeDoor))
        {
            if (doorIdToBuilding.ContainsKey(home.Id)) continue;
            int id = nextNumber++;
            buildings.Add(new WorldsBuilding(id, home.Id, "home", [new RoomFor(HomeSeat, HomeBuildingCapacity)]));
            buildingAnchors[id] = home;
            buildingSeats[id] = HomeSeat;
            doorIdToBuilding[home.Id] = id;
        }

        if (!doorIdToBuilding.ContainsKey(anchors.FallbackArrival.Id))
        {
            int id = nextNumber++;
            buildings.Add(new WorldsBuilding(id, anchors.FallbackArrival.Id, "home", [new RoomFor(HomeSeat, HomeBuildingCapacity)]));
            buildingAnchors[id] = anchors.FallbackArrival;
            buildingSeats[id] = HomeSeat;
            doorIdToBuilding[anchors.FallbackArrival.Id] = id;
        }

        // Register dedicated workplace buildings from town work anchors so WorkplaceMatcher binds trades against this town (#13442).
        HashSet<string> addedWorkKeys = new(StringComparer.Ordinal);
        foreach (TownAnchor work in anchors.ByKind(TownAnchorKind.Counter).Concat(anchors.ByKind(TownAnchorKind.WorkPost)))
        {
            string cellSlot = string.Create(CultureInfo.InvariantCulture, $"{work.Column},{work.Row}/{work.Slot}");
            if (!addedWorkKeys.Add(cellSlot)) continue;

            string containerKey = ResolveAnchorWorkplaceKind(work);
            if (string.Equals(containerKey, "service.inn", StringComparison.Ordinal))
                continue; // Inn workplace capacity already lives on the InnDoor building above.
            RoomFor[] workRooms = TownWorkplaces.RoomsForContainer(containerKey);
            if (workRooms.Length == 0) continue;

            int id = nextNumber++;
            buildings.Add(new WorldsBuilding(id, work.Id, containerKey, workRooms));
            buildingAnchors[id] = work;
            buildingSeats[id] = workRooms[0].For;
        }

        foreach (TownAnchor quay in anchors.ByKind(TownAnchorKind.Quay))
        {
            string key = string.Create(CultureInfo.InvariantCulture, $"quay:{quay.Column},{quay.Row}");
            if (!addedWorkKeys.Add(key)) continue;
            RoomFor[] rooms = TownWorkplaces.RoomsForContainer("block.quay");
            int id = nextNumber++;
            buildings.Add(new WorldsBuilding(id, quay.Id, "block.quay", rooms));
            buildingAnchors[id] = quay;
            buildingSeats[id] = rooms[0].For;
        }

        foreach (TownAnchor garden in anchors.ByKind(TownAnchorKind.GardenSpot))
        {
            string key = string.Create(CultureInfo.InvariantCulture, $"garden:{garden.Column},{garden.Row}");
            if (!addedWorkKeys.Add(key)) continue;
            RoomFor[] rooms = TownWorkplaces.RoomsForContainer("block.garden");
            int id = nextNumber++;
            buildings.Add(new WorldsBuilding(id, garden.Id, "block.garden", rooms));
            buildingAnchors[id] = garden;
            buildingSeats[id] = rooms[0].For;
        }
    }

    private static string ResolveAnchorWorkplaceKind(TownAnchor anchor)
    {
        if (anchor.ContainerKey is { Length: > 0 } containerKey)
            return containerKey;

        if (anchor.Service is { Length: > 0 } service)
        {
            return service switch
            {
                TownOpeningHours.InnService => "service.inn",
                TownOpeningHours.ProvisionerService => "shop.provisioner",
                TownOpeningHours.ButcherService => "shop.butcher",
                TownOpeningHours.GoodsService => "shop.goods",
                _ => $"shop.{service}",
            };
        }

        string slot = anchor.Slot;
        if (slot.Contains("reckoning", StringComparison.OrdinalIgnoreCase)) return "office.reckoning-house";
        if (slot.Contains("signal", StringComparison.OrdinalIgnoreCase)) return "office.signal-house";
        if (slot.Contains("trading", StringComparison.OrdinalIgnoreCase)) return "shop.trading-house";
        if (slot.Contains("mill", StringComparison.OrdinalIgnoreCase)) return "mill";
        if (slot.Contains("barn", StringComparison.OrdinalIgnoreCase)) return "barn";
        if (slot.Contains("workshop", StringComparison.OrdinalIgnoreCase) || slot.Contains("smith", StringComparison.OrdinalIgnoreCase)) return "workshop";
        if (slot.Contains("chapel", StringComparison.OrdinalIgnoreCase) || slot.Contains("shrine", StringComparison.OrdinalIgnoreCase)) return "chapel";
        if (slot.Contains("office", StringComparison.OrdinalIgnoreCase)) return "office";
        if (slot.Contains("yard", StringComparison.OrdinalIgnoreCase)) return "block.yard";
        return "workshop";
    }

    private static Spot SpotOf(TownAnchor anchor) => new(
        LandPlace,
        new Vector3((float)anchor.WorldPos.X, (float)anchor.WorldPos.Y, (float)anchor.WorldPos.Z),
        MathF.PI - anchor.YawRadians);
}
