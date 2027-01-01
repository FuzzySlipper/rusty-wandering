using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Weather;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Days;
using RustyWorlds.Developing;
using RustyWorlds.Settling;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Live state of one resident inside the currently active stood town (#11640).</summary>
internal enum TownPersonState
{
    IndoorsOffStage,
    Anchored,
    Walking,

    /// <summary>Struck down, falling or lying where they fell (#12612).</summary>
    Down,

    /// <summary>Getting up from there.</summary>
    Rising,
}

/// <summary>Read-only pose and activity snapshot of one live town resident, ready for Phase 5 parahuman presentation (#11640, #11641).</summary>
internal readonly record struct ActiveTownPersonSnapshot(
    PersonRecord Person,
    TownPersonState State,
    Vector3 WorldPos,
    float YawRadians,
    float Stride,
    string Activity,
    string Reason,
    TownAnchor TargetAnchor,
    TownAnchor DoorAnchor)
{
    /// <summary>How far down they are: 0 on their feet, 1 lying (#12612).</summary>
    internal float Fallen { get; init; }

    /// <summary>How much is still to come of a start at a blow: 1 as it lands, 0 when it is over.</summary>
    internal float Flinch { get; init; }

    /// <summary>Live <see cref="RustyWorlds.Settling.Settles"/> stage for workpost or anchored routine (#13422).</summary>
    internal Settles SettlingStage { get; init; }

    /// <summary>Progress (0..1) inside the active <see cref="RustyWorlds.Settling"/> stage or work move (#13422).</summary>
    internal float SettlingInto { get; init; }

    /// <summary>Active <see cref="RustyWorlds.Settling.AtWork.Does"/> move ID while working, or 0 (#13422).</summary>
    internal int WorkMove { get; init; }

    /// <summary>Whether <see cref="RustyWorlds.Settling.AtWork"/> is paused at a safe stop point (for example while spoken to, #13422).</summary>
    internal bool WorkPaused { get; init; }

    /// <summary>Outdoor neighbour conversation turn from <see cref="RustyWorlds.Settling.Exchange"/> (#13422).</summary>
    internal SocialExchangeTurn SocialTurn { get; init; }

    /// <summary>Neighbour resident id paired in the active outdoor social <see cref="RustyWorlds.Settling.Exchange"/>, if any (#13422).</summary>
    internal PersonId? SocialPartnerId { get; init; }
}

/// <summary>Read-only live walking route snapshot for one resident in transit (#11668).</summary>
internal readonly record struct ActiveWalkRouteSnapshot(
    PersonRecord Person,
    Vector3 WorldPos,
    Vector3[] RemainingWaypoints,
    TownAnchor TargetAnchor,
    string Activity,
    bool EnteringIndoors);

/// <summary>Read-only live simulation and doorway state for one active resident in debug inspection (#11668).</summary>
internal readonly record struct ActivePersonDebugSnapshot(
    ActiveTownPersonSnapshot Snapshot,
    TownAnchor? OccupiedDoorAnchor,
    bool EnteringIndoors,
    int WaypointIndex,
    int WaypointCount);

/// <summary>
/// Live active-town human simulation for the single stood town (#11640).
/// Evaluates <see cref="PeopleSchedulePolicy"/> over <see cref="WorldTime"/> and continuous <see cref="EnvironmentChannels"/>,
/// dispatches Engine-backed routes via <see cref="TownPeopleNavigation"/> on schedule/weather transitions, reconciles arrival
/// and time jumps analytically, and models non-enterable buildings as doorway off-stage containers. The people are actors
/// while they are here (<see cref="TownFolk"/>, #12611); this decides where they go and moves them.
/// </summary>
internal sealed class TownPeopleSim
{
    /// <summary>Extra margin past a town's pad reach within which live residents activate so terrain chunks are resident.</summary>
    internal const double ActiveRangeMarginMetres = 96.0;

    /// <summary>In-game minute jump larger than this triggers instant analytical reconciliation (sleep, rest, fast travel).</summary>
    internal const long TimeJumpThresholdMinutes = 5;

    internal const float WalkSpeedMetresPerSecond = 1.45f;
    private const float ShelterWalkSpeedMetresPerSecond = 1.95f;

    /// <summary>Someone afraid runs: as fast as the running clip can be slowed to.</summary>
    internal const float RunSpeedMetresPerSecond = 3.9f;

    /// <summary>Whoever is out of doors this near someone who is struck is afraid (#12612).</summary>
    internal const float AfraidWithinMetres = 20f;

    /// <summary>They stay indoors for an hour of the day.</summary>
    internal const double AfraidForSeconds = WorldClock.DaySeconds / 24;

    /// <summary>How long the clips of falling, of getting up by the same way, and of starting at a blow last.</summary>
    internal const float FallSeconds = 2.4f, FlinchSeconds = 0.33f;

    private const float TurnRadiansPerSecond = 4.5f;
    private const float EaseSeconds = 0.35f;
    private const float WaypointArrivalMetres = 0.50f;
    private const float GoalArrivalMetres = 0.60f;
    private const float SeparationRadiusMetres = 0.90f;
    private const float MinPersonalAnchorSpacingMetres = 0.75f;
    private const int PersonalAnchorFreeRingCells = 2;
    private const float FallbackAnchorRingRadiusMetres = 0.80f;
    private const float PlayerYieldRadiusMetres = 1.35f;
    private const float MaxYieldPushSpeed = 0.65f;
    private const double StuckCheckSeconds = 3.5;
    private const float MinProgressMetres = 0.35f;
    private const int MaxRouteFailures = 2;
    private const double MaxStepSeconds = 0.25;
    internal const int DefaultMaxRoutePlansPerUpdate = 2;
    private const int NavWorkBudgetPerRoutePlan = 12;
    private const int MaxFacingChecksPerUpdate = 1;

    private readonly TownContent townContent;
    private readonly PeopleCatalog peopleCatalog;
    private readonly TownPeopleNavigation navigation;
    private readonly Func<double, double, double> groundAt;
    private readonly TownFolk folk;
    private readonly int maxRoutePlansPerUpdate;
    private readonly PeopleWeatherShelterClock shelterClock = new();
    private readonly List<Townsperson> people = [];
    private readonly List<ActorId> actorIdScratch = [];
    private readonly List<IDayOverride> pendingOverrides = [];

    private TownSite? activeSite;
    private TownRoster? activeRoster;
    private TownRoster? baseRoster;
    private TownAnchorSet? activeAnchors;
    private WanderingPeopleDays? days;
    private TownRoutinesSnapshot? pendingRoutinesRestore;
    private double? nextShelterChangeAt;
    private long visitorsDay = long.MinValue;
    private int? trailChanges;
    private long lastObservedMinute = long.MinValue;
    private bool lastRainFlag;
    private bool lastSevereFlag;
    private bool reconciled;
    private bool stirred;
    private bool wasNavPublished;
    private double nowSeconds;
    private PersonId? talkingTo;
    private ScheduledActivity[]? pendingSchedule;
    private int pendingScheduleCursor;
    private ulong attendanceSignature;

    internal TownPeopleSim(
        TownContent townContent,
        PeopleCatalog peopleCatalog,
        TownPeopleNavigation navigation,
        Func<double, double, double> groundAt,
        TownFolk folk,
        int maxRoutePlansPerUpdate = DefaultMaxRoutePlansPerUpdate)
    {
        this.townContent = townContent ?? throw new ArgumentNullException(nameof(townContent));
        this.peopleCatalog = peopleCatalog ?? throw new ArgumentNullException(nameof(peopleCatalog));
        this.navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        this.groundAt = groundAt ?? throw new ArgumentNullException(nameof(groundAt));
        this.folk = folk ?? throw new ArgumentNullException(nameof(folk));
        this.maxRoutePlansPerUpdate = Math.Max(1, maxRoutePlansPerUpdate);
    }

    internal TownSite? ActiveSite => activeSite;
    internal TownRoster? ActiveRoster => activeRoster;
    internal TownAnchorSet? ActiveAnchors => activeAnchors;
    internal TownPeopleNavigation Navigation => navigation;
    internal WanderingPeopleDays? Days => days;
    internal int TotalCount => people.Count;
    internal int OutdoorsCount => people.Count(p => p.State != TownPersonState.IndoorsOffStage);
    internal int WalkingCount => people.Count(p => p.State == TownPersonState.Walking);
    internal int AnchoredCount => people.Count(p => p.State == TownPersonState.Anchored);
    internal int IndoorsCount => people.Count(p => p.State == TownPersonState.IndoorsOffStage);
    internal int Reconciliations { get; private set; }
    internal int RoutesDispatched { get; private set; }
    internal int RoutesCompleted { get; private set; }
    internal int StuckRecoveries { get; private set; }
    internal PersonId? TalkingTo => talkingTo;
    internal int PendingScheduleCount => pendingSchedule is null ? 0 : Math.Max(0, people.Count - pendingScheduleCursor);

    /// <summary>Increments whenever any resident's live workpost attendance state changes (#13114 R13114-1).</summary>
    internal int AttendanceRevision { get; private set; }

    /// <summary>Snapshot of every currently visible (outdoors) resident for rendering or inspection.</summary>
    internal IReadOnlyList<ActiveTownPersonSnapshot> VisiblePeople()
    {
        if (people.Count == 0) return [];
        List<ActiveTownPersonSnapshot> visible = new(people.Count);
        foreach (Townsperson p in people)
        {
            if (p.State != TownPersonState.IndoorsOffStage)
                visible.Add(ToSnapshot(p, nowSeconds));
        }

        return visible;
    }

    /// <summary>Snapshot of every resident in the active town (including those indoors).</summary>
    internal IReadOnlyList<ActiveTownPersonSnapshot> AllPeople() =>
        people.Count == 0 ? [] : [.. people.Select(one => ToSnapshot(one, nowSeconds))];

    /// <summary>Looks up one resident's live simulation, doorway, and route state in the active town (#11668).</summary>
    internal bool TryGetDebugSnapshot(PersonId personId, out ActivePersonDebugSnapshot debug)
    {
        foreach (Townsperson p in people)
        {
            if (p.Person.Id == personId)
            {
                debug = new ActivePersonDebugSnapshot(
                    ToSnapshot(p, nowSeconds),
                    p.OccupiedDoorAnchor,
                    p.EnteringIndoors,
                    p.WaypointIndex,
                    p.Waypoints.Length);
                return true;
            }
        }

        debug = default;
        return false;
    }

    /// <summary>Someone of the active town by their number, slot or name.</summary>
    internal Townsperson? Find(string who) => activeRoster?.FindByQuery(who) is PersonRecord person ? people.Find(one => one.Person.Id == person.Id) : null;

    /// <summary>Someone of the active town by their shared <see cref="ActorId"/> (#13114).</summary>
    internal Townsperson? FindByActor(ActorId actorId) => people.Find(one => one.Who == actorId);

    /// <summary>Returns the governing <see cref="Being"/> from shared <see cref="RustyWorlds.Days.Reasons"/> for one active resident (#13114).</summary>
    internal Being? BeingOf(PersonId personId)
    {
        if (days is null) return null;
        Townsperson? live = people.Find(one => one.Person.Id == personId);
        if (live is null) return null;
        ActorId who = live.Who.Value != 0 ? live.Who : new ActorId(live.Person.Id.Value);
        return days.Now(who, nowSeconds);
    }

    /// <summary>
    /// True when <paramref name="personId"/> has physically arrived at and is currently attending their counter/workpost
    /// in the active town (anchored on duty at their workpost — not awaiting dispatch in the morning yard, walking to work,
    /// asleep indoors, sheltering, recovering, downed, or away on an errand, #13114 R13114-1).
    /// </summary>
    internal bool IsKeeperAttending(PersonId personId)
    {
        Townsperson? live = people.Find(one => one.Person.Id == personId);
        return live is not null && IsLivePersonAtWorkpost(live);
    }

    private bool IsLivePersonAtWorkpost(Townsperson live)
    {
        if (live.State != TownPersonState.Anchored || live.Arrives || live.EnteringIndoors)
            return false;
        if (live.KeepsToTheHouse || nowSeconds < live.AfraidUntil)
            return false;
        if (!string.Equals(live.Activity, "work", StringComparison.Ordinal))
            return false;
        if (!IsAtAssignedWorkpost(live))
            return false;
        if (days is not null)
        {
            ActorId who = live.Who.Value != 0 ? live.Who : new ActorId(live.Person.Id.Value);
            Being? being = days.Now(who, nowSeconds);
            if (being is not null)
            {
                if (string.Equals(being.Reason, WanderingPeopleDays.ReasonWhatBecame, StringComparison.Ordinal)
                    || string.Equals(being.Reason, WanderingPeopleDays.ReasonErrand, StringComparison.Ordinal)
                    || string.Equals(being.Reason, WanderingPeopleDays.ReasonAfraid, StringComparison.Ordinal)
                    || string.Equals(being.Reason, WanderingPeopleDays.ReasonHurt, StringComparison.Ordinal)
                    || string.Equals(being.Reason, WanderingPeopleDays.ReasonSpecialDay, StringComparison.Ordinal)
                    || string.Equals(being.Reason, WanderingPeopleDays.ReasonWeather, StringComparison.Ordinal)
                    || string.Equals(being.Reason, WanderingPeopleDays.ReasonSocialVisit, StringComparison.Ordinal))
                    return false;
                if (!string.Equals(being.Stay.Does, "work", StringComparison.Ordinal))
                    return false;
            }
        }

        return true;
    }

    private bool IsAtAssignedWorkpost(Townsperson live)
    {
        if (live.Person.Work is not PersonAnchorRef work)
            return live.TargetAnchor.Kind is TownAnchorKind.Counter or TownAnchorKind.WorkPost
                or TownAnchorKind.GardenSpot or TownAnchorKind.Quay or TownAnchorKind.MarketSpot;

        TownAnchor? expected = activeAnchors?.WorkAnchorFor(work, live.Person.Id.Value);
        if (expected is not null)
        {
            if (live.TargetAnchor.Kind != expected.Kind)
                return false;
            if (work.Service is not null)
            {
                return string.Equals(live.TargetAnchor.Id, expected.Id, StringComparison.Ordinal)
                    || live.TargetAnchor.Id.StartsWith(expected.Id + "#", StringComparison.Ordinal);
            }

            return true;
        }

        return live.TargetAnchor.Kind is TownAnchorKind.Counter or TownAnchorKind.WorkPost;
    }

    private void RefreshAttendanceRevision()
    {
        const ulong FnvOffset = 14695981039346656037UL;
        const ulong FnvPrime = 1099511628211UL;
        ulong sig = FnvOffset;
        for (int i = 0; i < people.Count; i++)
        {
            Townsperson one = people[i];
            if (!IsLivePersonAtWorkpost(one)) continue;
            sig ^= one.Person.Id.Value;
            sig *= FnvPrime;
            sig ^= (ulong)one.TargetAnchor.Kind;
            sig *= FnvPrime;
        }

        if (sig != attendanceSignature)
        {
            attendanceSignature = sig;
            AttendanceRevision++;
        }
    }

    /// <summary>Starts a live <see cref="SetOut"/> errand for one resident and queues their live walk (#13114).</summary>
    internal bool BeginErrand(
        PersonId personId,
        string what,
        string activity,
        TownAnchor destination,
        bool indoors,
        double durationSeconds,
        string? reasonTag = null)
    {
        if (days is null) return false;
        Townsperson? live = people.Find(one => one.Person.Id == personId);
        if (live is null || live.State is TownPersonState.Down or TownPersonState.Rising) return false;
        ActorId who = live.Who.Value != 0 ? live.Who : new ActorId(live.Person.Id.Value);
        days.BeginErrand(who, what, activity, destination, indoors, nowSeconds + Math.Max(1d, durationSeconds), nowSeconds, reasonTag);
        stirred = true;
        RefreshAttendanceRevision();
        return true;
    }

    /// <summary>Ends a live <see cref="SetOut"/> errand early and returns the resident to their schedule (#13114).</summary>
    internal bool EndErrand(PersonId personId, string what)
    {
        if (days is null) return false;
        Townsperson? live = people.Find(one => one.Person.Id == personId);
        if (live is null) return false;
        ActorId who = live.Who.Value != 0 ? live.Who : new ActorId(live.Person.Id.Value);
        if (!days.EndErrand(who, what, nowSeconds)) return false;
        stirred = true;
        RefreshAttendanceRevision();
        return true;
    }

    /// <summary>
    /// Formats <see cref="RustyWorlds.Days.Reasons.Explain"/> (and <see cref="RustyWorlds.Towns.Towns.Explain"/> plus
    /// any extra explainers) via shared <see cref="RustyWorlds.Developing.Inspector"/> for one resident (#13114).
    /// </summary>
    internal string ExplainPerson(
        PersonId personId,
        Func<ActorId>? playerActor = null,
        IReadOnlyList<IExplains>? extraExplainers = null)
    {
        if (days is null) return "days=inactive";
        Townsperson? live = people.Find(one => one.Person.Id == personId);
        if (live is null) return "days=not-in-active-town";
        ActorId who = live.Who.Value != 0 ? live.Who : new ActorId(live.Person.Id.Value);
        return days.ExplainActor(
            who,
            folk.RosterSource(),
            folk.Ledger,
            NameOfActor,
            playerActor ?? (() => ActorId.Nobody),
            extraExplainers);
    }

    /// <summary>Concise multi-line summary of the active town's <see cref="RustyWorlds.Days.Reasons"/> breakdown and errands (#13114).</summary>
    internal string DaysSummary() =>
        days is not null && activeSite is not null
            ? days.Summary(people, nowSeconds)
            : "No active town (People's Days idle).";

    /// <summary>Adds or replaces a composable <see cref="IDayOverride"/> (holiday, market day, curfew) on the active town and marks schedules dirty (#13422).</summary>
    internal void AddDayOverride(IDayOverride dayOverride)
    {
        ArgumentNullException.ThrowIfNull(dayOverride);
        pendingOverrides.RemoveAll(o => string.Equals(o.Name, dayOverride.Name, StringComparison.Ordinal));
        pendingOverrides.Add(dayOverride);
        if (days is not null)
        {
            days.Overrides.Add(dayOverride);
            stirred = true;
        }
    }

    /// <summary>Removes a named <see cref="IDayOverride"/> from the active town and marks schedules dirty (#13422).</summary>
    internal bool RemoveDayOverride(string name)
    {
        bool removed = pendingOverrides.RemoveAll(o => string.Equals(o.Name, name, StringComparison.Ordinal)) > 0;
        if (days is not null && days.Overrides.Remove(name))
        {
            removed = true;
            stirred = true;
        }
        return removed;
    }

    /// <summary>Reads the active town's persistable <see cref="TownRoutinesSnapshot"/> (or any deferred unactivated snapshot, #13422).</summary>
    internal TownRoutinesSnapshot ReadRoutinesSnapshot()
    {
        if (days is not null && activeSite is not null)
            return days.ReadSnapshot(shelterClock.LastBadWeatherEndedSeconds, shelterClock.ReadState());
        return pendingRoutinesRestore ?? TownRoutinesSnapshot.Empty;
    }

    /// <summary>Restores a persisted <see cref="TownRoutinesSnapshot"/> into the active town (or defers until that town activates, #13422).</summary>
    internal void RestoreRoutinesSnapshot(TownRoutinesSnapshot snapshot, double atSeconds = 0d)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.IsEmpty)
        {
            pendingRoutinesRestore = null;
            return;
        }

        if (days is not null && activeSite is not null && string.Equals(snapshot.TownKey, activeSite.Key, StringComparison.Ordinal))
        {
            double restoreAt = nowSeconds > 0d ? nowSeconds : atSeconds;
            days.RestoreSnapshot(snapshot, restoreAt);
            shelterClock.RestoreState(snapshot.WeatherClock, snapshot.LastBadWeatherEndedSeconds);
            pendingRoutinesRestore = null;
            stirred = true;
        }
        else
        {
            pendingRoutinesRestore = snapshot;
        }
    }

    private string NameOfActor(ActorId id)
    {
        for (int i = 0; i < people.Count; i++)
        {
            if (people[i].Who == id) return people[i].Person.FullName;
        }
        return id.ToString();
    }

    /// <summary>Active walking routes with remaining Engine nav waypoints for debug observation (#11668).</summary>
    internal IReadOnlyList<ActiveWalkRouteSnapshot> ActiveWalkRoutes()
    {
        if (people.Count == 0) return [];
        List<ActiveWalkRouteSnapshot> routes = [];
        foreach (Townsperson p in people)
        {
            if (p.State != TownPersonState.Walking) continue;
            int start = Math.Clamp(p.WaypointIndex, 0, p.Waypoints.Length);
            Vector3[] remaining = start < p.Waypoints.Length ? p.Waypoints[start..] : [p.GoalWorldPos];
            routes.Add(new ActiveWalkRouteSnapshot(p.Person, p.WorldPos, remaining, p.TargetAnchor, p.Activity, p.EnteringIndoors));
        }

        return routes;
    }

    /// <summary>Determines whether the player is close enough to a stood town for live Engine-backed people simulation.</summary>
    internal static bool IsWithinActiveRange(TownSite site, Vector3 playerWorldPos)
    {
        double reach = site.Settlement.Ground.ReachMetres + ActiveRangeMarginMetres;
        double dx = site.Frame.X - playerWorldPos.X;
        double dz = site.Frame.Z - playerWorldPos.Z;
        return (dx * dx) + (dz * dz) <= reach * reach;
    }

    /// <summary>Shared Rusty Worlds Noticing owner (#13112): routes town blows, gunshots, blasts, and witness knowledge through Barriers.</summary>
    internal WanderingNoticingModule? Noticing { get; set; }

    /// <summary>Maps world coordinates into the walking session's local coordinates when <see cref="Noticing"/> is bound.</summary>
    internal Func<Vector3, Vector3>? WorldToLocal { get; set; }

    /// <summary>Gathers active town residents for shared <see cref="WanderingNoticingModule"/> (#13112).</summary>
    internal void GatherNoticingEntries(List<NoticingPersonEntry> into, Func<Vector3, Vector3> toLocal)
    {
        if (activeSite is null || people.Count == 0) return;
        for (int i = 0; i < people.Count; i++)
        {
            Townsperson p = people[i];
            bool indoors = p.State == TownPersonState.IndoorsOffStage;
            bool down = p.State is TownPersonState.Down or TownPersonState.Rising;
            Vector3 worldFeet = indoors
                ? new Vector3((float)p.DoorAnchor.WorldPos.X, (float)p.DoorAnchor.WorldPos.Y, (float)p.DoorAnchor.WorldPos.Z)
                : p.WorldPos;
            Vector3 forward = new(MathF.Sin(p.YawRadians), 0f, MathF.Cos(p.YawRadians));
            bool isKeeper = p.Person.Work is not null && p.TargetAnchor.Kind == TownAnchorKind.Counter;
            into.Add(new NoticingPersonEntry(
                PersonId: p.Person.Id,
                FullName: p.Person.FullName,
                ActorId: p.Who,
                LocalFeet: toLocal(worldFeet),
                WorldFeet: worldFeet,
                Forward: forward,
                Body: new BodySize(TownPeopleNavigation.HumanCapsuleRadius, (float)p.Person.Look.HeightMetres),
                Indoors: indoors,
                Down: down,
                IsKeeper: isKeeper,
                IsAfraid: nowSeconds < p.AfraidUntil));
        }
    }

    /// <summary>Marks one resident afraid after witnessing or hearing a blow, gunshot, or blast via shared Noticing (#13112).</summary>
    internal void FrightenFromNoticing(string shortHex)
    {
        Townsperson? live = people.Find(one => string.Equals(one.Person.Id.ShortHex, shortHex, StringComparison.OrdinalIgnoreCase));
        if (live is null || live.State is not (TownPersonState.Anchored or TownPersonState.Walking)) return;
        live.AfraidUntil = Math.Max(live.AfraidUntil, nowSeconds + AfraidForSeconds);
        stirred = true;
    }

    /// <summary>
    /// The player has struck at one of them, and landed or not (#12612): when shared <see cref="Noticing"/> is bound (#13112),
    /// eyewitness sight and wall/door-attenuated hearing through <see cref="Things.WorldBarriers"/> decide who takes fright and
    /// what each witness knows; without Noticing (offline unit tests), falls back to the 20 m open-air circle.
    /// </summary>
    internal void Struck(Townsperson struck, bool landed)
    {
        if (landed && struck.State is TownPersonState.Anchored or TownPersonState.Walking) struck.Flinch = 1f;
        if (Noticing is WanderingNoticingModule noticing)
        {
            Vector3 local = WorldToLocal?.Invoke(struck.WorldPos) ?? struck.WorldPos;
            noticing.ReportTownBlow(struck.Person.Id, struck.Person.FullName, local, struck.WorldPos, landed);
            stirred = true;
            return;
        }

        foreach (Townsperson one in people)
        {
            if (one.State is TownPersonState.Anchored or TownPersonState.Walking && HorizontalDistance(one.WorldPos, struck.WorldPos) <= AfraidWithinMetres)
                one.AfraidUntil = nowSeconds + AfraidForSeconds;
        }

        stirred = true;
    }

    /// <summary>
    /// Begins a conversation with <paramref name="personId"/>, snapping them to face <paramref name="playerWorldPos"/>
    /// immediately — including while the conversation holds the world (#12804).
    /// </summary>
    internal bool BeginTalk(PersonId personId, Vector3 playerWorldPos)
    {
        talkingTo = personId;
        Townsperson? live = people.Find(one => one.Person.Id == personId);
        if (live is null || live.State is TownPersonState.IndoorsOffStage or TownPersonState.Down or TownPersonState.Rising)
            return false;

        if (TryYawToward(live.WorldPos, playerWorldPos, out float towardPlayer))
            live.YawRadians = towardPlayer;
        live.IdleLookOffset = 0f;
        live.IdleLookTimer = NextIdlePauseSeconds(live.Person.Id, live.IdlePhase);
        return true;
    }

    /// <summary>Ends any active conversation so the resident turns smoothly back toward their place at the usual speed (#12804).</summary>
    internal void EndTalk() => talkingTo = null;

    /// <summary>Everyone goes home, and the Engine's town navigation grid is cleared.</summary>
    internal void Release()
    {
        folk.OnFateChanged -= OnFolkFateChanged;
        if (days is not null)
        {
            days.ErrandsEnded -= OnDaysErrandsEnded;
            days = null;
        }
        folk.SendHome(people);
        people.Clear();
        activeSite = null;
        activeRoster = null;
        baseRoster = null;
        activeAnchors = null;
        visitorsDay = long.MinValue;
        lastObservedMinute = long.MinValue;
        reconciled = false;
        wasNavPublished = false;
        talkingTo = null;
        pendingSchedule = null;
        pendingScheduleCursor = 0;
        nextShelterChangeAt = null;
        attendanceSignature = 0;
        AttendanceRevision++;
        shelterClock.Reset();
        navigation.Clear();
    }

    /// <summary>
    /// Advances the single active stood town's human simulation by <paramref name="deltaSeconds"/>.
    /// Pass <paramref name="site"/> = null (or outside active range when <paramref name="enforceRange"/> is true) to release cleanly.
    /// </summary>
    internal void Update(
        TownSite? site,
        Func<TownSite, TownRoster> resolveRoster,
        WorldTime time,
        EnvironmentChannels weather,
        Vector3 playerWorldPos,
        object collisionRevision,
        double deltaSeconds,
        bool enforceRange = true,
        IReadOnlyList<ResolvedNotable>? notables = null,
        long residencyRevision = 0,
        int pendingResidencyAdmissions = 0,
        TrailFolk? trail = null,
        long waterRevision = 0)
    {
        ArgumentNullException.ThrowIfNull(resolveRoster);

        if (site is null || (enforceRange && !IsWithinActiveRange(site, playerWorldPos)))
        {
            if (activeSite is not null) Release();
            return;
        }

        // Activate or re-activate when entering a town or after a TownDevelopment block swap.
        if (!ReferenceEquals(site, activeSite)) Activate(site, resolveRoster(site), time.Seconds);
        // An explorer who has just walked in is the town's now, and one who sets out is the trail's.
        trail?.HandOver(this, site.Key, baseRoster!.WorldSeed, time);
        if (time.Day != visitorsDay || trail?.Changes != trailChanges) ChangeVisitors(notables, time.Day, trail);

        double dt = Math.Clamp(deltaSeconds, 0.0, MaxStepSeconds);
        Vector3 navFocus = enforceRange
            ? playerWorldPos
            : new Vector3((float)site.Arrival.X, (float)groundAt(site.Arrival.X, site.Arrival.Z), (float)site.Arrival.Z);

        int applies0 = navigation.TraversalApplies;
        long pubRev0 = navigation.PublishRevision;

        bool navInstalledThisTick = navigation.EnsurePublished(
            activeAnchors!,
            navFocus,
            collisionRevision,
            residencyRevision: residencyRevision,
            pendingResidencyAdmissions: pendingResidencyAdmissions,
            waterRevision: waterRevision);

        bool navPublishedNow = navigation.Published;
        if (navPublishedNow && !wasNavPublished)
            stirred = true;
        wasNavPublished = navPublishedNow;

        nowSeconds = time.Seconds;
        long nowMinute = PeopleWeatherShelterClock.TotalMinutes(time);
        bool timeJumped = !reconciled
            || lastObservedMinute == long.MinValue
            || Math.Abs(nowMinute - lastObservedMinute) > TimeJumpThresholdMinutes;

        if (timeJumped)
        {
            pendingSchedule = null;
            pendingScheduleCursor = 0;
            bool hadPendingRestore = !reconciled
                && pendingRoutinesRestore is not null
                && string.Equals(pendingRoutinesRestore.TownKey, site.Key, StringComparison.Ordinal);
            if (hadPendingRestore)
            {
                pendingRoutinesRestore = null;
                if (!shelterClock.CanContinueAt(nowMinute, TimeJumpThresholdMinutes))
                {
                    double? preservedEnded = shelterClock.LastBadWeatherEndedSeconds;
                    shelterClock.Reset();
                    if (preservedEnded is double restoredEnded)
                        shelterClock.RestoreLastBadWeatherEnded(restoredEnded);
                }
            }
            else
            {
                shelterClock.Reset();
                days?.WeatherShelter.Clear();
            }
            PeopleShelterElapsed settled = shelterClock.Observe(weather, time);
            ReconcileAnalytical(time, weather, settled);
            UpdateNextShelterChange(nowSeconds);
            lastObservedMinute = nowMinute;
            lastRainFlag = PeopleWeatherShelterClock.IsRaining(weather);
            lastSevereFlag = PeopleWeatherShelterClock.IsSevere(weather);
            reconciled = true;
            FollowPeople();
            RefreshAttendanceRevision();
            return;
        }

        PeopleShelterElapsed elapsed = shelterClock.Observe(weather, time);
        if (days is not null && days.StepErrands(nowSeconds))
            stirred = true;
        if (nextShelterChangeAt is double shelterWake && nowSeconds >= shelterWake)
        {
            nextShelterChangeAt = null;
            stirred = true;
        }
        for (int i = 0; i < people.Count; i++)
        {
            if (people[i].AfraidUntil > double.NegativeInfinity && nowSeconds >= people[i].AfraidUntil)
            {
                people[i].AfraidUntil = double.NegativeInfinity;
                stirred = true;
            }
        }
        bool rainNow = PeopleWeatherShelterClock.IsRaining(weather);
        bool severeNow = PeopleWeatherShelterClock.IsSevere(weather);
        if (nowMinute != lastObservedMinute || rainNow != lastRainFlag || severeNow != lastSevereFlag || stirred)
        {
            stirred = false;
            QueueLiveScheduleTransitions(time, weather, elapsed);
            UpdateNextShelterChange(nowSeconds);
            lastObservedMinute = nowMinute;
            lastRainFlag = rainNow;
            lastSevereFlag = severeNow;
        }

        bool navDidHeavyWork = navInstalledThisTick || navigation.TraversalApplies != applies0 || navigation.PublishRevision != pubRev0;
        int routeBudget = navDidHeavyWork ? 0 : maxRoutePlansPerUpdate;
        int navWorkBudget = navDidHeavyWork ? 0 : maxRoutePlansPerUpdate * NavWorkBudgetPerRoutePlan;
        int facingBudget = navDidHeavyWork ? 0 : MaxFacingChecksPerUpdate;
        // Prioritize active walkers invalidated by floods/walls ahead of new schedule dispatches (#12696 R12696-2).
        ReplanInvalidatedWalkers(ref routeBudget, ref navWorkBudget);
        DrainPendingScheduleTransitions(time, ref routeBudget, ref navWorkBudget);

        if (dt > 0.0)
            StepPeople(playerWorldPos, (float)dt, ref routeBudget, ref navWorkBudget, ref facingBudget);
        FollowPeople();
        RefreshAttendanceRevision();
    }

    internal string LiveReadout(string filter = "")
    {
        if (activeSite is null || activeRoster is null)
            return $"active=none | {navigation.Readout()}";

        StringBuilder sb = new();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"active={activeRoster.SettlementKey} total={TotalCount} outdoors={OutdoorsCount} (walking={WalkingCount}, anchored={AnchoredCount}) " +
            $"indoors={IndoorsCount} reconciles={Reconciliations} routes={RoutesCompleted}/{RoutesDispatched} stuck={StuckRecoveries}"));
        sb.AppendLine($"nav: {navigation.Readout()}");

        string norm = (filter ?? "").Trim().ToLowerInvariant();
        if (norm == "nav") return sb.ToString().TrimEnd();

        foreach (Townsperson p in people)
        {
            bool show = norm switch
            {
                "walking" => p.State == TownPersonState.Walking,
                "anchored" => p.State == TownPersonState.Anchored,
                "indoors" => p.State == TownPersonState.IndoorsOffStage,
                "all" => true,
                _ => p.State != TownPersonState.IndoorsOffStage,
            };
            if (!show) continue;

            string routeInfo = p.State == TownPersonState.Walking
                ? $" wp={p.WaypointIndex}/{p.Waypoints.Length} -> {p.TargetAnchor.Id}{(p.EnteringIndoors ? "(in)" : "")}"
                : $" anchor={p.TargetAnchor.Id}";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"  {p.Person.Id.ShortHex[..8]} {p.Person.FullName} ({p.Person.RoleId}) {p.State} [{p.Activity}/{p.Reason}] " +
                $"pos={p.WorldPos.X:F1},{p.WorldPos.Y:F1},{p.WorldPos.Z:F1} stride={p.Stride:F2}{routeInfo}"));
        }

        return sb.ToString().TrimEnd();
    }

    private void Activate(TownSite site, TownRoster roster, double atSeconds)
    {
        Release();
        activeSite = site;
        baseRoster = roster;
        activeRoster = roster;
        activeAnchors = TownAnchors.Build(site, townContent, TownStanding.Drawn(site.Settlement.Ground, groundAt));
        days = new WanderingPeopleDays(roster.WorldSeed, activeAnchors, peopleCatalog, folk.Ledger);
        for (int i = 0; i < pendingOverrides.Count; i++)
            days.Overrides.Add(pendingOverrides[i]);
        if (pendingRoutinesRestore is TownRoutinesSnapshot saved && string.Equals(saved.TownKey, site.Key, StringComparison.Ordinal))
        {
            days.RestoreSnapshot(saved, atSeconds);
            shelterClock.RestoreState(saved.WeatherClock, saved.LastBadWeatherEndedSeconds);
        }
        days.ErrandsEnded += OnDaysErrandsEnded;
        folk.OnFateChanged += OnFolkFateChanged;
        people.AddRange(Come(roster.People));
    }

    private void UpdateNextShelterChange(double atSeconds)
    {
        if (days is null || people.Count == 0)
        {
            nextShelterChangeAt = null;
            return;
        }

        actorIdScratch.Clear();
        for (int i = 0; i < people.Count; i++)
        {
            ActorId who = people[i].Who.Value != 0 ? people[i].Who : new ActorId(people[i].Person.Id.Value);
            actorIdScratch.Add(who);
        }

        nextShelterChangeAt = days.NextShelterChangeAt(actorIdScratch, atSeconds);
    }

    private void OnDaysErrandsEnded(IReadOnlyList<SetOutOver> _) => stirred = true;

    private void OnFolkFateChanged(Townsperson one, Fate fate)
    {
        if (fate == Fate.Down)
            days?.EndAllErrands(one.Who, nowSeconds);
        stirred = true;
        RefreshAttendanceRevision();
    }

    private ScheduledActivity[] EvaluateTownViaDays(WorldTime time, EnvironmentChannels weather, PeopleShelterElapsed elapsed)
    {
        ScheduledActivity[] resolved = days is not null
            ? days.EvaluateLiveTown(people, time, weather, elapsed)
            : [.. PeopleSchedulePolicy.EvaluateTown(activeRoster!, activeAnchors!, peopleCatalog, time, weather, elapsed)];
        PeopleSchedulePolicy.ArbitrateOutdoorOccupancy(activeRoster!.WorldSeed, resolved, activeAnchors!);
        return resolved;
    }

    /// <summary>
    /// A new day brings and takes the named visitors, and nobody else: whoever stays is left to what they were doing (#12611).
    /// One who is still on the trail near the player isn't here yet, whatever the day says (#12613).
    /// </summary>
    private void ChangeVisitors(IReadOnlyList<ResolvedNotable>? notables, long day, TrailFolk? trail)
    {
        visitorsDay = day;
        trailChanges = trail?.Changes;
        IReadOnlyList<PersonRecord> visitors = notables is { Count: > 0 }
            ? [.. WorldNotables.VisitorsAt(activeSite!, activeAnchors!, notables, baseRoster!.WorldSeed, day, peopleCatalog).Where(visitor => trail?.Has(visitor.Id) != true)]
            : [];
        int residents = baseRoster!.People.Count;
        Townsperson[] were = [.. people.Skip(residents)];
        folk.SendHome([.. were.Where(one => visitors.All(visitor => visitor.Id != one.Person.Id))]);
        people.RemoveRange(residents, were.Length);
        Townsperson[] are = [.. were, .. Come([.. visitors.Where(visitor => Array.TrueForAll(were, one => one.Person.Id != visitor.Id))], trail)];
        people.AddRange(visitors.Select(visitor => are.First(one => one.Person.Id == visitor.Id)));
        activeRoster = visitors.Count == 0 ? baseRoster : baseRoster with { People = [.. people.Select(one => one.Person)] };
        if (pendingSchedule is not null)
        {
            pendingSchedule = null;
            pendingScheduleCursor = 0;
            stirred = true;
        }
    }

    /// <summary>These come to their doors, where their day finds them, or on foot from the trail.</summary>
    private Townsperson[] Come(IReadOnlyList<PersonRecord> those, TrailFolk? trail = null)
    {
        Townsperson[] coming = [.. those.Select(person =>
        {
            TownAnchor door = activeAnchors!.HomeDoorFor(person.Home);
            Townsperson one = new(person, door)
            {
                WorldPos = Grounded((float)door.WorldPos.X, (float)door.WorldPos.Z),
                YawRadians = door.YawRadians,
                IdleLookTimer = NextIdlePauseSeconds(person.Id, 0),
            };
            if (trail?.Arrived(person.Id) is Townsperson there)
            {
                one.ComeOnFootAs(there);
                stirred = true;
            }

            return one;
        })];
        folk.Call(coming);
        return coming;
    }

    private void FollowPeople()
    {
        foreach (Townsperson one in people) folk.Follow(one);
    }

    private void ReconcileAnalytical(WorldTime time, EnvironmentChannels weather, PeopleShelterElapsed elapsed)
    {
        ScheduledActivity[] activities = EvaluateTownViaDays(time, weather, elapsed);
        List<Vector3> claimedSpots = new(people.Count);

        for (int i = 0; i < people.Count; i++)
        {
            // Whoever is still down after a leap in time lies where they fell.
            if (people[i].State == TownPersonState.Down) continue;
            Place(people[i], activities[i], candidate => HasNearbySpot(claimedSpots, candidate));
            if (people[i].State == TownPersonState.Anchored) claimedSpots.Add(people[i].WorldPos);
        }

        Reconciliations++;
    }

    /// <summary>Puts someone where their day has them, at once: after a leap in time, or as they come.</summary>
    private void Place(Townsperson live, ScheduledActivity act, Func<Vector3, bool> isOccupied)
    {
        live.Arrives = false;
        live.Activity = act.Activity;
        live.Reason = act.Reason;
        live.TargetAnchor = act.Anchor;
        live.DoorAnchor = act.DoorAnchor;
        live.EnteringIndoors = false;
        live.Waypoints = [];
        live.WaypointIndex = 0;
        live.Stride = 0f;
        live.Fallen = 0f;
        live.Flinch = 0f;
        live.ConsecutiveFailures = 0;
        live.ProgressTimer = 0;

        if (act.Presence == PersonPresenceMode.IndoorsOffStage)
        {
            live.State = TownPersonState.IndoorsOffStage;
            live.OccupiedDoorAnchor = act.DoorAnchor;
            live.WorldPos = Grounded((float)act.DoorAnchor.WorldPos.X, (float)act.DoorAnchor.WorldPos.Z);
            live.YawRadians = act.DoorAnchor.YawRadians;
            live.WorkRoutine.Put(isThere: false);
            live.SettledRoutine.Put(Settles.Out);
            live.SocialTurn = SocialExchangeTurn.None;
            live.SocialPartnerId = null;
            return;
        }

        Vector3 anchorPos = ResolvePersonalAnchorPosition(live.Person, act.Anchor, isOccupied);
        // Before incremental water closures finish, never spawn a resident standing in deep water (#12696 R12696-1).
        if (!navigation.Published && navigation.IsWaterClosedAt(anchorPos))
        {
            live.State = TownPersonState.IndoorsOffStage;
            live.OccupiedDoorAnchor = act.DoorAnchor;
            live.WorldPos = Grounded((float)act.DoorAnchor.WorldPos.X, (float)act.DoorAnchor.WorldPos.Z);
            live.YawRadians = act.DoorAnchor.YawRadians;
            live.SnappedToNav = false;
            live.WorkRoutine.Put(isThere: false);
            live.SettledRoutine.Put(Settles.Out);
            live.SocialTurn = SocialExchangeTurn.None;
            live.SocialPartnerId = null;
            return;
        }

        live.State = TownPersonState.Anchored;
        live.OccupiedDoorAnchor = null;
        live.WorldPos = anchorPos;
        live.GoalWorldPos = anchorPos;
        live.SnappedToNav = navigation.Published;
        bool isWorkAnchored = WanderingSettling.WorkFor(act.Activity, act.Anchor.Kind) is not null;
        live.WorkRoutine.Put(isThere: isWorkAnchored);
        live.SettledRoutine.Put(isWorkAnchored ? Settles.Out : Settles.In);
        live.SocialTurn = SocialExchangeTurn.None;
        live.SocialPartnerId = null;
        if (act.Anchor.Kind == TownAnchorKind.Counter)
        {
            live.YawRadians = act.Anchor.YawRadians;
            live.FacingPublishRevision = navigation.Published ? navigation.SolidGraphRevision : -1;
        }
        else if (navigation.TryGetCachedOpenFacing(anchorPos, act.Anchor.YawRadians, out float cachedYaw))
        {
            live.TargetAnchor = cachedYaw == act.Anchor.YawRadians ? act.Anchor : act.Anchor with { YawRadians = cachedYaw };
            live.YawRadians = cachedYaw;
            live.FacingPublishRevision = navigation.Published ? navigation.SolidGraphRevision : -1;
        }
        else if (navigation.DeferredPublishEnabled)
        {
            live.YawRadians = act.Anchor.YawRadians;
            live.FacingPublishRevision = -1;
        }
        else
        {
            float openYaw = ResolveStandingYaw(act.Anchor, anchorPos);
            live.TargetAnchor = openYaw == act.Anchor.YawRadians ? act.Anchor : act.Anchor with { YawRadians = openYaw };
            live.YawRadians = openYaw;
            live.FacingPublishRevision = navigation.Published ? navigation.SolidGraphRevision : -1;
        }

        live.IdleLookTimer = NextIdlePauseSeconds(live.Person.Id, live.IdlePhase);
    }

    private void QueueLiveScheduleTransitions(WorldTime time, EnvironmentChannels weather, PeopleShelterElapsed elapsed)
    {
        ScheduledActivity[] activities = EvaluateTownViaDays(time, weather, elapsed);
        pendingSchedule = activities;
        pendingScheduleCursor = 0;

        // Update immediate fate/fear/errand activity labels right away even if the resident's route dispatches on a subsequent update (#12612, #12696, #13114).
        for (int i = 0; i < people.Count && i < pendingSchedule.Length; i++)
        {
            Townsperson live = people[i];
            if (live.State is TownPersonState.Down or TownPersonState.Rising) continue;
            bool afraidNow = nowSeconds < live.AfraidUntil;
            bool fearExpired = !afraidNow && live.Reason.StartsWith("afraid", StringComparison.Ordinal);
            bool onErrand = days?.SetOut.Of(live.Who, nowSeconds) is not null;
            if ((afraidNow && (live.State != TownPersonState.IndoorsOffStage || live.Arrives))
                || fearExpired
                || live.KeepsToTheHouse
                || onErrand)
            {
                ScheduledActivity immediate = pendingSchedule[i];
                live.Activity = immediate.Activity;
                live.Reason = immediate.Reason;
            }
        }
    }

    private void DrainPendingScheduleTransitions(WorldTime time, ref int routeBudget, ref int navWorkBudget)
    {
        if (pendingSchedule is null || !navigation.Published) return;

        while (pendingScheduleCursor < people.Count && pendingScheduleCursor < pendingSchedule.Length)
        {
            int i = pendingScheduleCursor;
            Townsperson live = people[i];
            if (live.State is TownPersonState.Down or TownPersonState.Rising)
            {
                pendingScheduleCursor++;
                continue;
            }

            // Whoever has run in from fear stays there until it is over, unless an errand calls them out (#12612, #13114).
            if (live.State == TownPersonState.IndoorsOffStage
                && !live.Arrives
                && nowSeconds < live.AfraidUntil
                && days?.SetOut.Of(live.Who, nowSeconds) is null)
            {
                pendingScheduleCursor++;
                continue;
            }

            ScheduledActivity next = pendingSchedule[i];

            if (live.Arrives)
            {
                if (routeBudget <= 0 || navWorkBudget <= 0) break;
                if (next.Presence != PersonPresenceMode.IndoorsOffStage)
                {
                    if (!TryResolvePersonalAnchorPosition(live.Person, next.Anchor, candidate => IsSpotClaimedByOther(i, candidate), ref navWorkBudget, out Vector3 arrivedPos))
                        break;
                    routeBudget--;
                    PlaceAt(live, next, arrivedPos);
                }
                else
                {
                    routeBudget--;
                    Place(live, next, candidate => IsSpotClaimedByOther(i, candidate));
                }

                pendingScheduleCursor++;
                continue;
            }

            if (next.Presence == PersonPresenceMode.IndoorsOffStage)
            {
                if (live.State == TownPersonState.IndoorsOffStage)
                {
                    // Stay off-stage only when already inside the SAME building doorway; when transitioning between
                    // distinct indoor doorways (e.g. sheltering/socializing at an inn -> sleeping at home), emerge from
                    // the occupied doorway and walk to the destination doorway (#11640 review R11640-1).
                    TownAnchor occupied = live.OccupiedDoorAnchor ?? live.DoorAnchor;
                    if (string.Equals(occupied.Id, next.DoorAnchor.Id, StringComparison.Ordinal))
                    {
                        live.Activity = next.Activity;
                        live.Reason = next.Reason;
                        live.OccupiedDoorAnchor = occupied;
                        live.DoorAnchor = occupied;
                        live.TargetAnchor = occupied;
                        pendingScheduleCursor++;
                        continue;
                    }

                    if (routeBudget <= 0 || navWorkBudget <= 0) break;
                    if (!navigation.TryResolveWalkableAnchor(occupied, ref navWorkBudget, out Vector3 emergePos)) break;
                    if (!navigation.TryResolveWalkableAnchor(next.DoorAnchor, ref navWorkBudget, out Vector3 nextDoorPos)) break;
                    if (!TryPlanOrImmediateRoute(emergePos, nextDoorPos, ref navWorkBudget, out TownNavRoute route, out bool immediate)) break;
                    routeBudget--;
                    live.Activity = next.Activity;
                    live.Reason = next.Reason;
                    live.WorldPos = emergePos;
                    live.YawRadians = occupied.YawRadians;
                    live.OccupiedDoorAnchor = null;
                    live.DoorAnchor = next.DoorAnchor;
                    live.TargetAnchor = next.DoorAnchor;
                    ApplyDispatchedRoute(live, nextDoorPos, enteringIndoors: true, route, immediate);
                    pendingScheduleCursor++;
                    continue;
                }

                // Walk to the target doorway and enter indoors upon arrival.
                bool alreadyHeadingToDoor = live.State == TownPersonState.Walking
                    && live.EnteringIndoors
                    && string.Equals(live.TargetAnchor.Id, next.DoorAnchor.Id, StringComparison.Ordinal);
                if (!alreadyHeadingToDoor)
                {
                    if (routeBudget <= 0 || navWorkBudget <= 0) break;
                    if (!navigation.TryResolveWalkableAnchor(next.DoorAnchor, ref navWorkBudget, out Vector3 doorPos)) break;
                    if (!TryPlanOrImmediateRoute(live.WorldPos, doorPos, ref navWorkBudget, out TownNavRoute route, out bool immediate)) break;
                    routeBudget--;
                    live.Activity = next.Activity;
                    live.Reason = next.Reason;
                    live.DoorAnchor = next.DoorAnchor;
                    live.TargetAnchor = next.DoorAnchor;
                    ApplyDispatchedRoute(live, doorPos, enteringIndoors: true, route, immediate);
                }
                else
                {
                    live.Activity = next.Activity;
                    live.Reason = next.Reason;
                    live.DoorAnchor = next.DoorAnchor;
                }

                pendingScheduleCursor++;
                continue;
            }

            // Target is Outdoors.
            if (live.State == TownPersonState.IndoorsOffStage)
            {
                if (routeBudget <= 0 || navWorkBudget <= 0) break;
                // Emerge from the doorway the resident actually occupied (e.g. InnDoor after rain shelter), NOT
                // next.DoorAnchor (which is always HomeDoor for outdoor activities) (#11640 review R11640-1).
                TownAnchor occupied = live.OccupiedDoorAnchor ?? live.DoorAnchor;
                if (!navigation.TryResolveWalkableAnchor(occupied, ref navWorkBudget, out Vector3 emergePos)) break;
                if (!TryResolvePersonalAnchorPosition(live.Person, next.Anchor, candidate => IsSpotClaimedByOther(i, candidate), ref navWorkBudget, out Vector3 outdoorGoal)) break;
                if (!TryPlanOrImmediateRoute(emergePos, outdoorGoal, ref navWorkBudget, out TownNavRoute route, out bool immediate)) break;
                routeBudget--;
                live.Activity = next.Activity;
                live.Reason = next.Reason;
                live.WorldPos = emergePos;
                live.YawRadians = occupied.YawRadians;
                live.OccupiedDoorAnchor = null;
                live.DoorAnchor = next.DoorAnchor;
                live.TargetAnchor = next.Anchor;
                ApplyDispatchedRoute(live, outdoorGoal, enteringIndoors: false, route, immediate);
                pendingScheduleCursor++;
                continue;
            }

            bool targetChanged = live.EnteringIndoors
                || !string.Equals(live.TargetAnchor.Id, next.Anchor.Id, StringComparison.Ordinal);
            if (targetChanged)
            {
                if (routeBudget <= 0 || navWorkBudget <= 0) break;
                if (!TryResolvePersonalAnchorPosition(live.Person, next.Anchor, candidate => IsSpotClaimedByOther(i, candidate), ref navWorkBudget, out Vector3 nextGoal)) break;
                if (!TryPlanOrImmediateRoute(live.WorldPos, nextGoal, ref navWorkBudget, out TownNavRoute route, out bool immediate)) break;
                routeBudget--;
                live.Activity = next.Activity;
                live.Reason = next.Reason;
                live.DoorAnchor = next.DoorAnchor;
                live.TargetAnchor = next.Anchor;
                ApplyDispatchedRoute(live, nextGoal, enteringIndoors: false, route, immediate);
            }
            else
            {
                live.Activity = next.Activity;
                live.Reason = next.Reason;
                live.DoorAnchor = next.DoorAnchor;
            }

            pendingScheduleCursor++;
        }

        if (pendingScheduleCursor >= people.Count || pendingScheduleCursor >= pendingSchedule.Length)
            pendingSchedule = null;
    }

    private void PlaceAt(Townsperson live, ScheduledActivity act, Vector3 anchorPos)
    {
        live.Arrives = false;
        live.Activity = act.Activity;
        live.Reason = act.Reason;
        live.TargetAnchor = act.Anchor;
        live.DoorAnchor = act.DoorAnchor;
        live.EnteringIndoors = false;
        live.Waypoints = [];
        live.WaypointIndex = 0;
        live.Stride = 0f;
        live.Fallen = 0f;
        live.Flinch = 0f;
        live.ConsecutiveFailures = 0;
        live.ProgressTimer = 0;

        live.State = TownPersonState.Anchored;
        live.OccupiedDoorAnchor = null;
        live.WorldPos = anchorPos;
        live.GoalWorldPos = anchorPos;
        live.SnappedToNav = navigation.Published;
        bool isWorkAnchored = WanderingSettling.WorkFor(act.Activity, act.Anchor.Kind) is not null;
        live.WorkRoutine.Put(isThere: isWorkAnchored);
        live.SettledRoutine.Put(isWorkAnchored ? Settles.Out : Settles.In);
        live.SocialTurn = SocialExchangeTurn.None;
        live.SocialPartnerId = null;
        if (act.Anchor.Kind == TownAnchorKind.Counter)
        {
            live.YawRadians = act.Anchor.YawRadians;
            live.FacingPublishRevision = navigation.Published ? navigation.SolidGraphRevision : -1;
        }
        else if (navigation.TryGetCachedOpenFacing(anchorPos, act.Anchor.YawRadians, out float cachedYaw))
        {
            live.TargetAnchor = cachedYaw == act.Anchor.YawRadians ? act.Anchor : act.Anchor with { YawRadians = cachedYaw };
            live.YawRadians = cachedYaw;
            live.FacingPublishRevision = navigation.Published ? navigation.SolidGraphRevision : -1;
        }
        else if (navigation.DeferredPublishEnabled)
        {
            live.YawRadians = act.Anchor.YawRadians;
            live.FacingPublishRevision = -1;
        }
        else
        {
            float openYaw = ResolveStandingYaw(act.Anchor, anchorPos);
            live.TargetAnchor = openYaw == act.Anchor.YawRadians ? act.Anchor : act.Anchor with { YawRadians = openYaw };
            live.YawRadians = openYaw;
            live.FacingPublishRevision = navigation.Published ? navigation.SolidGraphRevision : -1;
        }

        live.IdleLookTimer = NextIdlePauseSeconds(live.Person.Id, live.IdlePhase);
    }

    private bool TryPlanOrImmediateRoute(Vector3 fromWorld, Vector3 goalWorld, ref int navWorkBudget, out TownNavRoute route, out bool immediate)
    {
        float dist = Vector2.Distance(new(fromWorld.X, fromWorld.Z), new(goalWorld.X, goalWorld.Z));
        if (dist <= GoalArrivalMetres)
        {
            route = default;
            immediate = true;
            return true;
        }

        immediate = false;
        return navigation.TryPlanRoute(fromWorld, goalWorld, ref navWorkBudget, out route);
    }

    private void ApplyDispatchedRoute(Townsperson live, Vector3 goalWorld, bool enteringIndoors, TownNavRoute route, bool immediate)
    {
        live.GoalWorldPos = goalWorld;
        live.EnteringIndoors = enteringIndoors;
        live.ProgressTimer = 0;
        live.ProgressOrigin = new Vector2(live.WorldPos.X, live.WorldPos.Z);
        live.ConsecutiveFailures = 0;

        if (immediate)
        {
            CompleteRoute(live);
            return;
        }

        RoutesDispatched++;
        if (route.Outcome == NavigationPathOutcome.Reached && route.Waypoints.Length > 0)
        {
            live.Waypoints = route.Waypoints;
            live.WaypointIndex = 0;
            live.RoutePublishRevision = navigation.GraphRevision;
            live.RouteSolidRevision = navigation.SolidGraphRevision;
            live.State = TownPersonState.Walking;
            live.WorkRoutine.Put(isThere: false);
            live.SettledRoutine.Put(Settles.Out);
            live.SocialTurn = SocialExchangeTurn.None;
            live.SocialPartnerId = null;
            return;
        }

        // Engine could not route between current position and goal: settle cleanly so resident never freezes.
        live.ConsecutiveFailures++;
        StuckRecoveries++;
        SettleAtGoal(live);
    }

    private void StepPeople(Vector3 playerWorldPos, float dt, ref int routeBudget, ref int navWorkBudget, ref int facingBudget)
    {
        for (int i = 0; i < people.Count; i++)
        {
            Townsperson live = people[i];
            if (live.StepBody(dt)) continue;
            if (talkingTo == live.Person.Id && live.State is TownPersonState.Anchored or TownPersonState.Walking)
            {
                live.Stride = MathF.Max(0f, live.Stride - (dt / EaseSeconds));
                if (TryYawToward(live.WorldPos, playerWorldPos, out float towardPlayer))
                    live.YawRadians = towardPlayer;
                live.WorldPos = Grounded(live.WorldPos.X, live.WorldPos.Z);
                if (live.State == TownPersonState.Anchored && WanderingSettling.WorkFor(live.Activity, live.TargetAnchor.Kind) is Work talkedWork)
                {
                    ulong whoId = live.Who.Value != 0 ? live.Who.Value : live.Person.Id.Value;
                    live.WorkRoutine.Step(talkedWork, wants: true, ready: true, kept: true, whoId, dt);
                }
                live.SocialTurn = SocialExchangeTurn.None;
                live.SocialPartnerId = null;
                continue;
            }

            switch (live.State)
            {
                case TownPersonState.Walking:
                    StepWalking(live, i, playerWorldPos, dt, ref routeBudget, ref navWorkBudget);
                    break;
                case TownPersonState.Anchored:
                    StepAnchored(live, i, dt, ref routeBudget, ref navWorkBudget, ref facingBudget);
                    break;
                case TownPersonState.Rising:
                    // On their feet again, and their day says at once where they go.
                    live.State = TownPersonState.Anchored;
                    live.GoalWorldPos = live.WorldPos;
                    live.FacingPublishRevision = -1;
                    stirred = true;
                    break;
            }
        }
    }

    private void ReplanInvalidatedWalkers(ref int routeBudget, ref int navWorkBudget)
    {
        if (!navigation.Published) return;

        for (int i = 0; i < people.Count; i++)
        {
            Townsperson live = people[i];
            if (live.State != TownPersonState.Walking || live.RoutePublishRevision == navigation.GraphRevision)
                continue;

            bool solidChanged = live.RouteSolidRevision != navigation.SolidGraphRevision;
            bool waterBlocksPath = !solidChanged && navigation.IntersectsClosedWater(live.Waypoints, live.WaypointIndex, live.GoalWorldPos);
            if (!solidChanged && !waterBlocksPath)
            {
                live.RoutePublishRevision = navigation.GraphRevision;
                continue;
            }

            if (routeBudget <= 0 || navWorkBudget <= 0)
                continue;

            TryReplanInvalidatedWalker(live, ref routeBudget, ref navWorkBudget);
        }
    }

    private void TryReplanInvalidatedWalker(Townsperson live, ref int routeBudget, ref int navWorkBudget)
    {
        if (!navigation.TryPlanRoute(live.WorldPos, live.GoalWorldPos, ref navWorkBudget, out TownNavRoute refreshed))
            return;

        routeBudget--;
        if (refreshed.Outcome == NavigationPathOutcome.Reached && refreshed.Waypoints.Length > 0)
        {
            live.Waypoints = refreshed.Waypoints;
            live.WaypointIndex = 0;
            live.RoutePublishRevision = navigation.GraphRevision;
            live.RouteSolidRevision = navigation.SolidGraphRevision;
            live.ConsecutiveFailures = 0;
            return;
        }

        // Avoid running a second PlanRoute for the same walker on the same update (#12696): retry on the next tick.
        live.ConsecutiveFailures++;
        if (live.ConsecutiveFailures >= MaxRouteFailures)
        {
            StuckRecoveries++;
            SettleAtGoal(live);
        }
    }

    private void HoldWalker(Townsperson live, float dt)
    {
        live.Stride = MathF.Max(0f, live.Stride - (dt / EaseSeconds));
        live.WorldPos = Grounded(live.WorldPos.X, live.WorldPos.Z);
    }

    private void StepWalking(Townsperson live, int selfIndex, Vector3 playerWorldPos, float dt, ref int routeBudget, ref int navWorkBudget)
    {
        // Hold walkers safely while navigation is rebuilding or waiting on initial water closure (#12696 R12696-1/R12696-2).
        if (!navigation.Published)
        {
            HoldWalker(live, dt);
            return;
        }

        // Re-plan if the navigable graph actually changed: always on solid changes, and on water-only changes only when
        // the resident's remaining waypoints actually touch a closed water cell, budgeted per update (#12696).
        // If replanning cannot complete on this update, hold the affected walker in place so they never step into water or stale walls (#12696 R12696-2).
        if (live.RoutePublishRevision != navigation.GraphRevision)
        {
            bool solidChanged = live.RouteSolidRevision != navigation.SolidGraphRevision;
            bool waterBlocksPath = !solidChanged && navigation.IntersectsClosedWater(live.Waypoints, live.WaypointIndex, live.GoalWorldPos);
            if (!solidChanged && !waterBlocksPath)
            {
                live.RoutePublishRevision = navigation.GraphRevision;
            }
            else
            {
                if (routeBudget > 0 && navWorkBudget > 0)
                    TryReplanInvalidatedWalker(live, ref routeBudget, ref navWorkBudget);

                if (live.State != TownPersonState.Walking)
                    return;
                if (live.RoutePublishRevision != navigation.GraphRevision)
                {
                    HoldWalker(live, dt);
                    return;
                }
            }
        }

        while (live.WaypointIndex < live.Waypoints.Length - 1
            && HorizontalDistance(live.WorldPos, live.Waypoints[live.WaypointIndex]) <= WaypointArrivalMetres)
        {
            live.WaypointIndex++;
        }

        Vector3 target = live.WaypointIndex < live.Waypoints.Length ? live.Waypoints[live.WaypointIndex] : live.GoalWorldPos;
        float distToGoal = HorizontalDistance(live.WorldPos, live.GoalWorldPos);
        if (distToGoal <= GoalArrivalMetres)
        {
            CompleteRoute(live);
            return;
        }

        Vector2 toWaypoint = new(target.X - live.WorldPos.X, target.Z - live.WorldPos.Z);
        float toWaypointLen = toWaypoint.Length();
        if (toWaypointLen <= 0.001f)
        {
            if (live.WaypointIndex < live.Waypoints.Length - 1)
            {
                live.WaypointIndex++;
                return;
            }

            CompleteRoute(live);
            return;
        }

        float courseYaw = YawOf(toWaypoint);
        float speed = Speed(live);
        float turnedYaw = TurnToward(live.YawRadians, courseYaw, TurnRadiansPerSecond * dt);
        float facing = MathF.Cos(AngleBetween(turnedYaw, courseYaw));
        float stride = ComputeStride(live.Stride, facing, MathF.Max(0f, distToGoal - GoalArrivalMetres), speed, EaseSeconds, dt);

        live.YawRadians = turnedYaw;
        live.Stride = stride;

        if (stride > 0f)
        {
            Vector2 dir = toWaypoint / toWaypointLen;
            float moveDist = MathF.Min(speed * stride * dt, toWaypointLen);
            float goalFade = Math.Clamp((distToGoal - GoalArrivalMetres) / 1.8f, 0f, 1f);
            Vector2 yield = goalFade > 0f
                ? ComputeSeparationOffset(selfIndex, live.WorldPos, playerWorldPos, dt) * (goalFade * stride)
                : Vector2.Zero;
            float nextX = live.WorldPos.X + (dir.X * moveDist) + yield.X;
            float nextZ = live.WorldPos.Z + (dir.Y * moveDist) + yield.Y;
            live.WorldPos = Grounded(nextX, nextZ);
        }

        if (HorizontalDistance(live.WorldPos, live.GoalWorldPos) <= GoalArrivalMetres)
        {
            CompleteRoute(live);
            return;
        }

        // Stuck watchdog: if horizontal progress stalls over StuckCheckSeconds, re-plan via Engine navigation within routeBudget or settle cleanly.
        live.ProgressTimer += dt;
        if (live.ProgressTimer >= StuckCheckSeconds)
        {
            float moved = Vector2.Distance(new(live.WorldPos.X, live.WorldPos.Z), live.ProgressOrigin);
            if (moved >= MinProgressMetres)
            {
                live.ProgressTimer = 0;
                live.ProgressOrigin = new Vector2(live.WorldPos.X, live.WorldPos.Z);
                live.ConsecutiveFailures = 0;
            }
            else if (routeBudget > 0 && navWorkBudget > 0)
            {
                if (TryHandleBlockedWalker(live, ref navWorkBudget))
                {
                    routeBudget--;
                    live.ProgressTimer = 0;
                    live.ProgressOrigin = new Vector2(live.WorldPos.X, live.WorldPos.Z);
                }
            }
        }
    }

    private bool TryHandleBlockedWalker(Townsperson live, ref int navWorkBudget)
    {
        if (live.ConsecutiveFailures + 1 < MaxRouteFailures)
        {
            if (!navigation.TryPlanRoute(live.WorldPos, live.GoalWorldPos, ref navWorkBudget, out TownNavRoute retry))
                return false;

            live.ConsecutiveFailures++;
            if (retry.Outcome == NavigationPathOutcome.Reached && retry.Waypoints.Length > 0)
            {
                if (HorizontalDistance(live.WorldPos, retry.Waypoints[0]) <= 2.5f)
                    live.WorldPos = retry.Waypoints[0];
                live.Waypoints = retry.Waypoints;
                live.WaypointIndex = 0;
                live.RoutePublishRevision = navigation.GraphRevision;
                live.RouteSolidRevision = navigation.SolidGraphRevision;
                return true;
            }
        }
        else
        {
            live.ConsecutiveFailures++;
        }

        StuckRecoveries++;
        SettleAtGoal(live);
        return true;
    }

    private void CompleteRoute(Townsperson live)
    {
        RoutesCompleted++;
        SettleAtGoal(live);
    }

    private void SettleAtGoal(Townsperson live)
    {
        live.Waypoints = [];
        live.WaypointIndex = 0;
        live.Stride = 0f;
        live.ProgressTimer = 0;
        live.ConsecutiveFailures = 0;

        if (live.EnteringIndoors)
        {
            live.State = TownPersonState.IndoorsOffStage;
            live.EnteringIndoors = false;
            live.OccupiedDoorAnchor = live.TargetAnchor;
            live.DoorAnchor = live.TargetAnchor;
            live.WorldPos = Grounded((float)live.TargetAnchor.WorldPos.X, (float)live.TargetAnchor.WorldPos.Z);
            live.YawRadians = live.TargetAnchor.YawRadians;
            live.WorkRoutine.Put(isThere: false);
            live.SettledRoutine.Put(Settles.Out);
            live.SocialTurn = SocialExchangeTurn.None;
            live.SocialPartnerId = null;
        }
        else
        {
            live.State = TownPersonState.Anchored;
            live.OccupiedDoorAnchor = null;
            // Arrival starts settling smoothly into work or anchored rest via RustyWorlds.Settling (#13422).
            live.WorkRoutine.Put(isThere: false);
            live.SettledRoutine.Put(Settles.Out);
            live.SocialTurn = SocialExchangeTurn.None;
            live.SocialPartnerId = null;
            // If an unreachable goal became flooded, settle dry where the resident stands rather than snapping into water (#12696 R12696-2).
            Vector3 settlePos = navigation.IsWaterClosedAt(live.GoalWorldPos)
                ? Grounded(live.WorldPos.X, live.WorldPos.Z)
                : Grounded(live.GoalWorldPos.X, live.GoalWorldPos.Z);
            live.WorldPos = settlePos;
            live.GoalWorldPos = settlePos;
            live.SnappedToNav = navigation.Published;
            if (live.TargetAnchor.Kind == TownAnchorKind.Counter)
            {
                live.YawRadians = live.TargetAnchor.YawRadians;
                live.FacingPublishRevision = navigation.Published ? navigation.SolidGraphRevision : -1;
            }
            else if (navigation.TryGetCachedOpenFacing(live.WorldPos, live.TargetAnchor.YawRadians, out float cachedYaw))
            {
                if (cachedYaw != live.TargetAnchor.YawRadians)
                    live.TargetAnchor = live.TargetAnchor with { YawRadians = cachedYaw };
                live.YawRadians = cachedYaw;
                live.FacingPublishRevision = navigation.Published ? navigation.SolidGraphRevision : -1;
            }
            else if (navigation.DeferredPublishEnabled)
            {
                // In live play, defer uncached wall-facing raycasts to StepAnchored's per-frame budget (#12696).
                live.FacingPublishRevision = -1;
            }
            else
            {
                float openYaw = ResolveStandingYaw(live.TargetAnchor, live.WorldPos);
                if (openYaw != live.TargetAnchor.YawRadians)
                    live.TargetAnchor = live.TargetAnchor with { YawRadians = openYaw };
                live.YawRadians = openYaw;
                live.FacingPublishRevision = navigation.Published ? navigation.SolidGraphRevision : -1;
            }

            live.IdleLookTimer = NextIdlePauseSeconds(live.Person.Id, live.IdlePhase);
        }
    }

    private void StepAnchored(Townsperson live, int selfIndex, float dt, ref int routeBudget, ref int navWorkBudget, ref int facingBudget)
    {
        live.Stride = MathF.Max(0f, live.Stride - (dt / EaseSeconds));

        if (!live.SnappedToNav && navigation.Published && routeBudget > 0 && navWorkBudget > 0)
        {
            if (TryResolvePersonalAnchorPosition(live.Person, live.TargetAnchor, candidate => IsSpotClaimedByOther(selfIndex, candidate), ref navWorkBudget, out Vector3 snapped))
            {
                routeBudget--;
                live.WorldPos = snapped;
                live.GoalWorldPos = snapped;
                live.SnappedToNav = true;
                live.FacingPublishRevision = -1;
            }
        }

        if (navigation.Published && live.FacingPublishRevision != navigation.SolidGraphRevision && facingBudget > 0)
        {
            if (live.TargetAnchor.Kind == TownAnchorKind.Counter)
            {
                live.FacingPublishRevision = navigation.SolidGraphRevision;
            }
            else if (navigation.TryResolveOpenFacing(live.WorldPos, live.TargetAnchor.YawRadians, ref navWorkBudget, out float openYaw))
            {
                facingBudget--;
                if (openYaw != live.TargetAnchor.YawRadians)
                    live.TargetAnchor = live.TargetAnchor with { YawRadians = openYaw };
                live.FacingPublishRevision = navigation.SolidGraphRevision;
            }
        }

        live.IdleLookTimer -= dt;
        if (live.IdleLookTimer <= 0)
        {
            live.IdlePhase++;
            live.IdleLookTimer = NextIdlePauseSeconds(live.Person.Id, live.IdlePhase);
            double u = TownPopulation.Unit($"idle-look|{live.Person.Id.Value}|{live.IdlePhase}");
            live.IdleLookOffset = (float)((u - 0.5) * 0.9);
        }

        float desiredYaw = NormalizeRadians(live.TargetAnchor.YawRadians + live.IdleLookOffset);
        live.YawRadians = TurnToward(live.YawRadians, desiredYaw, TurnRadiansPerSecond * 0.5f * dt);
        live.WorldPos = Grounded(live.WorldPos.X, live.WorldPos.Z);

        // Step RustyWorlds.Settling work repertoire, anchored rest, and symmetric outdoor social Exchange (#13422).
        ulong whoId = live.Who.Value != 0 ? live.Who.Value : live.Person.Id.Value;
        bool ready = live.Stride <= 0.05f;
        if (WanderingSettling.WorkFor(live.Activity, live.TargetAnchor.Kind) is Work work)
        {
            live.WorkRoutine.Step(work, wants: true, ready: ready, kept: false, whoId, dt);
            live.SettledRoutine.Step(wants: false, ready: false, WanderingSettling.AnchorRestPassage, dt);
            live.SocialTurn = SocialExchangeTurn.None;
            live.SocialPartnerId = null;
        }
        else
        {
            if (live.WorkRoutine.IsAt)
                live.WorkRoutine.Step(WanderingSettling.CraftWork, wants: false, ready: false, kept: false, whoId, dt);
            live.SettledRoutine.Step(wants: true, ready: ready, WanderingSettling.AnchorRestPassage, dt);
            UpdateOutdoorSocialExchange(live, selfIndex);
        }
    }

    private void UpdateOutdoorSocialExchange(Townsperson live, int selfIndex)
    {
        if (!WanderingSettling.IsSociableActivity(live.Activity))
        {
            live.SocialTurn = SocialExchangeTurn.None;
            live.SocialPartnerId = null;
            return;
        }

        int nearest = FindNearestSociableNeighbour(live, selfIndex);
        if (nearest < 0)
        {
            live.SocialTurn = SocialExchangeTurn.None;
            live.SocialPartnerId = null;
            return;
        }

        Townsperson partner = people[nearest];
        // Mutual nearest-neighbour pairing so nobody talks to someone already conversing with a third person.
        if (FindNearestSociableNeighbour(partner, nearest) != selfIndex)
        {
            live.SocialTurn = SocialExchangeTurn.None;
            live.SocialPartnerId = null;
            return;
        }

        ulong selfId = live.Who.Value != 0 ? live.Who.Value : live.Person.Id.Value;
        ulong partnerId = partner.Who.Value != 0 ? partner.Who.Value : partner.Person.Id.Value;
        (bool speaks, bool listens) = WanderingSettling.SocialExchange.At(selfId, partnerId, nowSeconds);
        live.SocialTurn = speaks ? SocialExchangeTurn.Speaking
            : listens ? SocialExchangeTurn.Listening
            : SocialExchangeTurn.None;
        live.SocialPartnerId = partner.Person.Id;
    }

    private int FindNearestSociableNeighbour(Townsperson live, int selfIndex)
    {
        int best = -1;
        float bestDistSq = WanderingSettling.SocialExchangeRangeSq;
        for (int j = 0; j < people.Count; j++)
        {
            if (j == selfIndex) continue;
            Townsperson other = people[j];
            if (other.State != TownPersonState.Anchored || talkingTo == other.Person.Id)
                continue;
            if (!WanderingSettling.IsSociableActivity(other.Activity))
                continue;

            float dx = other.WorldPos.X - live.WorldPos.X;
            float dz = other.WorldPos.Z - live.WorldPos.Z;
            float distSq = (dx * dx) + (dz * dz);
            if (distSq <= bestDistSq)
            {
                bestDistSq = distSq;
                best = j;
            }
        }

        return best;
    }

    private float ResolveStandingYaw(TownAnchor anchor, Vector3 standWorldPos) =>
        anchor.Kind == TownAnchorKind.Counter
            ? anchor.YawRadians
            : navigation.ResolveOpenFacing(standWorldPos, anchor.YawRadians);

    private Vector2 ComputeSeparationOffset(int selfIndex, Vector3 selfPos, Vector3 playerWorldPos, float dt)
    {
        Vector2 push = Vector2.Zero;

        // Gentle yield away from the player so residents don't walk through the camera/body.
        Vector2 fromPlayer = new(selfPos.X - playerWorldPos.X, selfPos.Z - playerWorldPos.Z);
        float playerDist = fromPlayer.Length();
        if (playerDist > 0.001f && playerDist < PlayerYieldRadiusMetres)
            push += (fromPlayer / playerDist) * ((PlayerYieldRadiusMetres - playerDist) / PlayerYieldRadiusMetres);

        // Gentle separation from other visible residents.
        for (int i = 0; i < people.Count; i++)
        {
            if (i == selfIndex) continue;
            Townsperson other = people[i];
            if (other.State == TownPersonState.IndoorsOffStage) continue;
            Vector2 delta = new(selfPos.X - other.WorldPos.X, selfPos.Z - other.WorldPos.Z);
            float dist = delta.Length();
            if (dist > 0.001f && dist < SeparationRadiusMetres)
                push += (delta / dist) * ((SeparationRadiusMetres - dist) / SeparationRadiusMetres) * 0.7f;
        }

        float len = push.Length();
        if (len <= 0.001f) return Vector2.Zero;
        float clamped = MathF.Min(len, 1f) * MaxYieldPushSpeed * dt;
        return (push / len) * clamped;
    }

    private Vector3 ResolvePersonalAnchorPosition(PersonRecord person, TownAnchor anchor, Func<Vector3, bool> isOccupied)
    {
        int unlimited = int.MaxValue;
        TryResolvePersonalAnchorPosition(person, anchor, isOccupied, ref unlimited, out Vector3 resolved);
        return resolved;
    }

    private bool TryResolvePersonalAnchorPosition(
        PersonRecord person,
        TownAnchor anchor,
        Func<Vector3, bool> isOccupied,
        ref int navWorkBudget,
        out Vector3 resolved)
    {
        if (!navigation.TryResolveWalkableAnchor(anchor, ref navWorkBudget, out Vector3 basePos))
        {
            resolved = default;
            return false;
        }

        // Counter keepers stay pinned behind their authored counter box (separated from street walkability).
        if (anchor.Kind == TownAnchorKind.Counter)
        {
            resolved = basePos;
            return true;
        }

        // Open communal spots (market, street, quay, garden) fan out slightly per person even when alone.
        Vector3 preferred = basePos;
        if (anchor.Kind is TownAnchorKind.MarketSpot or TownAnchorKind.StreetStroll or TownAnchorKind.Quay or TownAnchorKind.GardenSpot)
        {
            double angle = TownPopulation.Unit($"spot-angle|{person.Id.Value}|{anchor.Id}") * Math.PI * 2.0;
            double radius = 0.25 + (TownPopulation.Unit($"spot-rad|{person.Id.Value}|{anchor.Id}") * 0.55);
            Vector3 candidate = Grounded(basePos.X + (float)(Math.Cos(angle) * radius), basePos.Z + (float)(Math.Sin(angle) * radius));
            if (navigation.CoversWorld(candidate))
            {
                if (!navigation.TryNearestSupport(candidate, ringCells: 1, ref navWorkBudget, out Vector3? nearby))
                {
                    resolved = default;
                    return false;
                }

                preferred = nearby ?? basePos;
            }
        }

        if (!isOccupied(preferred))
        {
            resolved = preferred;
            return true;
        }

        // Co-located WorkPost, Shrine, HomeDoor, or crowded communal anchors fan out onto the nearest unoccupied
        // Engine-certified, street-connected support cell so two residents never collapse onto one 1 m cell centre (#11707).
        if (!navigation.TryFindNearestFreeSupport(basePos, PersonalAnchorFreeRingCells, isOccupied, person.Id.Value, ref navWorkBudget, out Vector3? freeCell))
        {
            resolved = default;
            return false;
        }

        if (freeCell is Vector3 free)
        {
            resolved = free;
            return true;
        }

        // Fallback when ground chunks have not finished streaming or all nearby cells are claimed: deterministic ring offset.
        double startAngle = TownPopulation.Unit($"spot-fallback|{person.Id.Value}") * Math.PI * 2.0;
        for (int step = 0; step < 6; step++)
        {
            double theta = startAngle + (step * (Math.PI / 3.0));
            Vector3 offset = Grounded(
                basePos.X + (float)(Math.Cos(theta) * FallbackAnchorRingRadiusMetres),
                basePos.Z + (float)(Math.Sin(theta) * FallbackAnchorRingRadiusMetres));
            if (!isOccupied(offset))
            {
                resolved = offset;
                return true;
            }
        }

        resolved = preferred;
        return true;
    }

    private bool IsSpotClaimedByOther(int selfIndex, Vector3 candidate)
    {
        for (int j = 0; j < people.Count; j++)
        {
            if (j == selfIndex) continue;
            Townsperson other = people[j];
            if (other.State is TownPersonState.Anchored or TownPersonState.Down or TownPersonState.Rising)
            {
                if (HorizontalDistance(other.WorldPos, candidate) < MinPersonalAnchorSpacingMetres)
                    return true;
            }
            else if (other.State == TownPersonState.Walking && !other.EnteringIndoors)
            {
                if (HorizontalDistance(other.GoalWorldPos, candidate) < MinPersonalAnchorSpacingMetres)
                    return true;
            }
        }

        return false;
    }

    private static bool HasNearbySpot(List<Vector3> claimed, Vector3 candidate)
    {
        for (int i = 0; i < claimed.Count; i++)
        {
            if (HorizontalDistance(claimed[i], candidate) < MinPersonalAnchorSpacingMetres)
                return true;
        }

        return false;
    }

    private Vector3 Grounded(float x, float z) => new(x, (float)groundAt(x, z), z);

    private float Speed(Townsperson live) => nowSeconds < live.AfraidUntil ? RunSpeedMetresPerSecond
        : live.Activity == "shelter" ? ShelterWalkSpeedMetresPerSecond
        : live.Person.Look.Childhood?.WalkSpeed ?? WalkSpeedMetresPerSecond;

    /// <summary>Someone as they are shown. A stride of 1 is a walk, and a run is as much more as it is faster.</summary>
    internal static ActiveTownPersonSnapshot ToSnapshot(Townsperson p, double nowSeconds)
    {
        bool workActive = p.WorkRoutine.IsAt;
        return new ActiveTownPersonSnapshot(
            p.Person, p.State, p.WorldPos, p.YawRadians, nowSeconds < p.AfraidUntil ? p.Stride * (RunSpeedMetresPerSecond / WalkSpeedMetresPerSecond) : p.Stride,
            p.Activity, p.Reason, p.TargetAnchor, p.OccupiedDoorAnchor ?? p.DoorAnchor)
        {
            Fallen = p.Fallen,
            Flinch = p.Flinch,
            SettlingStage = workActive ? p.WorkRoutine.Stage : p.SettledRoutine.Stage,
            SettlingInto = workActive ? p.WorkRoutine.Into : p.SettledRoutine.Into,
            WorkMove = workActive && p.WorkRoutine.Stage == Settles.In && !p.WorkRoutine.Pauses ? p.WorkRoutine.Does : SettlingWorkMoves.None,
            WorkPaused = workActive && p.WorkRoutine.Pauses,
            SocialTurn = p.SocialTurn,
            SocialPartnerId = p.SocialPartnerId,
        };
    }

    private static double NextIdlePauseSeconds(PersonId id, int phase) =>
        4.0 + (TownPopulation.Unit($"idle-pause|{id.Value}|{phase}") * 5.0);

    private static float HorizontalDistance(Vector3 a, Vector3 b) =>
        Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    private static float YawOf(Vector2 xz) => NormalizeRadians(MathF.Atan2(xz.X, xz.Y));

    private static bool TryYawToward(Vector3 from, Vector3 to, out float yaw)
    {
        Vector2 delta = new(to.X - from.X, to.Z - from.Z);
        if (delta.LengthSquared() <= 1e-4f)
        {
            yaw = 0f;
            return false;
        }

        yaw = YawOf(delta);
        return true;
    }

    private static float NormalizeRadians(float radians)
    {
        float twoPi = MathF.PI * 2f;
        float wrapped = radians % twoPi;
        return wrapped < 0f ? wrapped + twoPi : wrapped;
    }

    private static float AngleBetween(float from, float to)
    {
        float diff = (to - from + MathF.PI) % (MathF.PI * 2f);
        if (diff < 0f) diff += MathF.PI * 2f;
        return diff - MathF.PI;
    }

    private static float TurnToward(float current, float target, float maxStepRadians)
    {
        float delta = AngleBetween(current, target);
        if (MathF.Abs(delta) <= maxStepRadians) return NormalizeRadians(target);
        return NormalizeRadians(current + (MathF.Sign(delta) * maxStepRadians));
    }

    /// <summary>Ported from rusty-dagger's WanderCoordinator.Stride: eases acceleration, deceleration, and turns smoothly.</summary>
    internal static float ComputeStride(float stride, float facingCosine, float remaining, float speed, float easeSeconds, float dt)
    {
        float wanted = Math.Clamp(facingCosine, 0f, 1f);
        if (easeSeconds <= 0f) return wanted;
        float ease = dt / easeSeconds;
        float stopping = MathF.Sqrt(2f * MathF.Max(remaining, 0f) / (speed * easeSeconds));
        return MathF.Min(wanted, MathF.Max(ease, MathF.Min(stopping, stride + ease)));
    }
}
