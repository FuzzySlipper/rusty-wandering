using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Weather;
using RustyWorlds.Actors;
using RustyWorlds.Days;
using RustyWorlds.Developing;
using RustyWorlds.Towns;
using WorldsBuilding = RustyWorlds.Towns.Building;
using WorldsTowns = RustyWorlds.Towns.Towns;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// Per-resident analytical breakdown of usual day vs weather shelter produced by <see cref="PeopleSchedulePolicy"/>
/// and arbitrated by <see cref="WanderingPeopleDays"/> through <see cref="RustyWorlds.Days.Reasons"/> (#13114).
/// </summary>
internal readonly record struct ScheduleEvaluationComponents(
    ScheduledActivity UsualDay,
    ScheduledActivity? WeatherShelter,
    double BlockEndSeconds);

/// <summary>
/// Owns Rusty Worlds' shared People's Days (<see cref="RustyWorlds.Days.Reasons"/>, <see cref="SetOut"/>,
/// <see cref="Stay"/>, <see cref="Being"/>, <see cref="InTown"/>) and town seating (<see cref="WorldsTowns"/>)
/// for one settlement (#13114, <c>docs/people.md</c>).
/// <para>
/// Resolves priority order cleanly through one shared <see cref="Reasons"/> stack:
/// <list type="number">
/// <item><c>what became of them</c> (<see cref="Reason.WhatBecame"/> — dead or down in <see cref="Ledger"/>)</item>
/// <item><c>with somebody or on the way</c> (<see cref="Reason.WithSomebody"/> — in company or journeying)</item>
/// <item><c>something they have set out to do</c> (<see cref="SetOut.AsReason"/> — live errands &amp; quests)</item>
/// <item><c>afraid</c> — sheltering indoors until fright passes (<see cref="Townsperson.AfraidUntil"/>)</item>
/// <item><c>hurt</c> — recovering at home while below half health (<see cref="Townsperson.KeepsToTheHouse"/>)</item>
/// <item><c>weather</c> (<c>IsUsual = true</c>) — continuous <see cref="EnvironmentChannels"/> staggered sheltering</item>
/// <item><c>their day</c> (<c>IsUsual = true</c>) — deterministic Ultima-7 daily schedule blocks</item>
/// </list>
/// </para>
/// </summary>
internal sealed class WanderingPeopleDays : ITownSource, ITownRules
{
    internal static readonly GoodFor InnSeat = new("inn");
    internal static readonly GoodFor HomeSeat = new("home");

    internal const string ReasonWhatBecame = "what became of them";
    internal const string ReasonWithSomebody = "with somebody or on the way";
    internal const string ReasonErrand = "something they have set out to do";
    internal const string ReasonAfraid = "afraid";
    internal const string ReasonHurt = "hurt";
    internal const string ReasonWeather = "weather";
    internal const string ReasonUsualDay = "their day";

    private const int HomeBuildingCapacity = 64;
    private const double MinBlockRemainingSeconds = 1.0;
    private const string LandPlace = "land";

    private readonly ulong worldSeed;
    private readonly string townKey;
    private readonly TownAnchorSet anchors;
    private readonly PeopleCatalog catalog;
    private readonly Ledger? ledger;

    private readonly List<WorldsBuilding> buildings = [];
    private readonly Dictionary<int, TownAnchor> buildingAnchors = [];
    private readonly Dictionary<int, GoodFor> buildingSeats = [];
    private readonly Dictionary<string, int> doorIdToBuilding = new(StringComparer.Ordinal);

    private readonly WorldsTowns worldsTowns;
    private readonly SetOut setOut;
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
        Ledger? ledger = null)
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

        List<Reason> lines = [];
        if (ledger is not null)
        {
            lines.Add(Reason.WhatBecame(ledger, ReasonWhatBecame));
            lines.Add(Reason.WithSomebody(ledger, ReasonWithSomebody));
        }

        lines.Add(setOut.AsReason(ReasonErrand));
        lines.Add(new Reason(ReasonAfraid, AskAfraid));
        lines.Add(new Reason(ReasonHurt, AskHurt));
        lines.Add(new Reason(ReasonWeather, AskWeather) { IsUsual = true });
        lines.Add(new Reason(ReasonUsualDay, AskUsualDay) { IsUsual = true });

        reasons = new Reasons(worldsTowns, lines);
    }

    internal WorldsTowns Towns => worldsTowns;
    internal SetOut SetOut => setOut;
    internal Reasons Reasons => reasons;
    internal double? NextErrandAt => setOut.NextAt;

    /// <summary>Raised when one or more <see cref="SetOut"/> errands complete or expire.</summary>
    internal event Action<IReadOnlyList<SetOutOver>>? ErrandsEnded;

    /// <summary>
    /// Evaluates every resident in an analytical town through shared <see cref="RustyWorlds.Days.Reasons"/>
    /// and <see cref="RustyWorlds.Towns.Towns"/> (enforcing per-inn capacity natively via <see cref="Town.Share"/>, #13114).
    /// </summary>
    internal static ScheduledActivity[] EvaluateAnalyticalTown(
        TownRoster roster,
        TownAnchorSet anchors,
        PeopleCatalog catalog,
        WorldTime time,
        EnvironmentChannels weather,
        PeopleShelterElapsed shelterElapsed)
    {
        WanderingPeopleDays days = new(roster.WorldSeed, anchors, catalog, ledger: null);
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
    /// <see cref="SetOut"/>, and <see cref="WorldsTowns"/> seating (#13114).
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

    /// <summary>Multi-line summary of the active town's <see cref="Reasons"/> distribution, active errands, and inn seating.</summary>
    internal string Summary(IReadOnlyList<Townsperson> people, double atSeconds)
    {
        Dictionary<string, int> byReason = new(StringComparer.Ordinal);
        int innSeated = 0;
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
        }

        StringBuilder sb = new();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"Town: {townKey} ({people.Count} residents) · Clock: {FormatWorldClockTime(atSeconds)}"));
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

    public TownPlan Plan(string town) => TownPlan.Empty;

    public Site SiteOf(string town, BuildingChange change, TownPlan plan) => null!;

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

    private Stay? AskWeather(ActorId who, double at)
    {
        if (!componentsByActor.TryGetValue(who, out ScheduleEvaluationComponents comp) || comp.WeatherShelter is not ScheduledActivity shelter)
            return null;
        recordByActor.TryGetValue(who, out PersonRecord? person);
        return BuildStayForAnchor(shelter.Activity, Ends.When("the weather clears"), shelter.DoorAnchor, indoors: true, allowInnOverflowToHome: true, person: person);
    }

    private Stay? AskUsualDay(ActorId who, double at)
    {
        if (!componentsByActor.TryGetValue(who, out ScheduleEvaluationComponents comp))
            return null;
        recordByActor.TryGetValue(who, out PersonRecord? person);
        ScheduledActivity usual = comp.UsualDay;
        double safeUntil = Math.Max(comp.BlockEndSeconds, at + MinBlockRemainingSeconds);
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

    private Stay BuildStayForAnchor(
        string activity,
        Ends until,
        TownAnchor anchor,
        bool indoors,
        bool allowInnOverflowToHome,
        PersonRecord? person = null)
    {
        if (indoors)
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

            if (choices.Count > 0)
                return new Stay(activity, until) { InTown = new InTown(townKey, choices) };
        }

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

        // 5. Weather sheltering (inn capacity enforced by Towns!).
        if (string.Equals(being.Reason, ReasonWeather, StringComparison.Ordinal) && comp.WeatherShelter is ScheduledActivity weatherShelter)
        {
            return ApplySeatChoice(weatherShelter, being, homeDoor);
        }

        // 6. Usual day (evening/midday inn capacity enforced by Towns!).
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
        int nextNumber = 1;
        int innCapacity = Math.Max(0, catalog.Schedules.InnCapacity);

        foreach (TownAnchor inn in anchors.ByKind(TownAnchorKind.InnDoor))
        {
            if (doorIdToBuilding.ContainsKey(inn.Id)) continue;
            int id = nextNumber++;
            buildings.Add(new WorldsBuilding(id, inn.Id, "inn", [new RoomFor(InnSeat, innCapacity)]));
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
    }

    private static Spot SpotOf(TownAnchor anchor) => new(
        LandPlace,
        new Vector3((float)anchor.WorldPos.X, (float)anchor.WorldPos.Y, (float)anchor.WorldPos.Z),
        MathF.PI - anchor.YawRadians);
}
