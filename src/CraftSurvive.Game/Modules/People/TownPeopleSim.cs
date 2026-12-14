using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Weather;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Live state of one resident inside the currently active stood town (#11640).</summary>
internal enum TownPersonState
{
    Suppressed,
    IndoorsOffStage,
    Anchored,
    Walking,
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
    TownAnchor DoorAnchor);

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
/// and time jumps analytically, models non-enterable buildings as doorway off-stage containers, and writes zero bytes to
/// <see cref="PeopleLedger"/> for ordinary town life.
/// </summary>
internal sealed class TownPeopleSim
{
    /// <summary>Extra margin past a town's pad reach within which live residents activate so terrain chunks are resident.</summary>
    internal const double ActiveRangeMarginMetres = 96.0;

    /// <summary>In-game minute jump larger than this triggers instant analytical reconciliation (sleep, rest, fast travel).</summary>
    internal const long TimeJumpThresholdMinutes = 5;

    private const float WalkSpeedMetresPerSecond = 1.45f;
    private const float ShelterWalkSpeedMetresPerSecond = 1.95f;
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
    private const float PlayerGreetRadiusMetres = 3.5f;
    private const double StuckCheckSeconds = 3.5;
    private const float MinProgressMetres = 0.35f;
    private const int MaxRouteFailures = 2;
    private const double MaxStepSeconds = 0.25;

    private sealed class LivePerson(PersonRecord person, TownAnchor door)
    {
        internal PersonRecord Person { get; } = person;
        internal TownPersonState State { get; set; } = TownPersonState.IndoorsOffStage;
        internal Vector3 WorldPos { get; set; }
        internal float YawRadians { get; set; }
        internal float Stride { get; set; }
        internal string Activity { get; set; } = "sleep";
        internal string Reason { get; set; } = "init";
        internal TownAnchor TargetAnchor { get; set; } = door;
        internal TownAnchor DoorAnchor { get; set; } = door;
        internal TownAnchor? OccupiedDoorAnchor { get; set; } = door;
        internal Vector3 GoalWorldPos { get; set; }
        internal bool EnteringIndoors { get; set; }
        internal Vector3[] Waypoints { get; set; } = [];
        internal int WaypointIndex { get; set; }
        internal long RoutePublishRevision { get; set; } = -1;
        internal double ProgressTimer { get; set; }
        internal Vector2 ProgressOrigin { get; set; }
        internal int ConsecutiveFailures { get; set; }
        internal double IdleLookTimer { get; set; }
        internal float IdleLookOffset { get; set; }
        internal int IdlePhase { get; set; }
    }

    private readonly TownContent townContent;
    private readonly PeopleCatalog peopleCatalog;
    private readonly TownPeopleNavigation navigation;
    private readonly Func<double, double, double> groundAt;
    private readonly PeopleWeatherShelterClock shelterClock = new();
    private readonly List<LivePerson> people = [];

    private TownSite? activeSite;
    private TownRoster? activeRoster;
    private TownRoster? baseRoster;
    private TownAnchorSet? activeAnchors;
    private long activeNotableDay = long.MinValue;
    private long lastObservedMinute = long.MinValue;
    private bool lastRainFlag;
    private bool lastSevereFlag;
    private bool reconciled;

    internal TownPeopleSim(
        TownContent townContent,
        PeopleCatalog peopleCatalog,
        TownPeopleNavigation navigation,
        Func<double, double, double> groundAt)
    {
        this.townContent = townContent ?? throw new ArgumentNullException(nameof(townContent));
        this.peopleCatalog = peopleCatalog ?? throw new ArgumentNullException(nameof(peopleCatalog));
        this.navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        this.groundAt = groundAt ?? throw new ArgumentNullException(nameof(groundAt));
    }

    internal TownSite? ActiveSite => activeSite;
    internal TownRoster? ActiveRoster => activeRoster;
    internal TownAnchorSet? ActiveAnchors => activeAnchors;
    internal TownPeopleNavigation Navigation => navigation;
    internal int TotalCount => people.Count;
    internal int OutdoorsCount => people.Count(p => p.State is TownPersonState.Anchored or TownPersonState.Walking);
    internal int WalkingCount => people.Count(p => p.State == TownPersonState.Walking);
    internal int AnchoredCount => people.Count(p => p.State == TownPersonState.Anchored);
    internal int IndoorsCount => people.Count(p => p.State == TownPersonState.IndoorsOffStage);
    internal int SuppressedCount => people.Count(p => p.State == TownPersonState.Suppressed);
    internal int Reconciliations { get; private set; }
    internal int RoutesDispatched { get; private set; }
    internal int RoutesCompleted { get; private set; }
    internal int StuckRecoveries { get; private set; }

    /// <summary>Snapshot of every currently visible (outdoors) resident for rendering or inspection.</summary>
    internal IReadOnlyList<ActiveTownPersonSnapshot> VisiblePeople()
    {
        if (people.Count == 0) return [];
        List<ActiveTownPersonSnapshot> visible = new(people.Count);
        foreach (LivePerson p in people)
        {
            if (p.State is TownPersonState.Anchored or TownPersonState.Walking)
                visible.Add(ToSnapshot(p));
        }

        return visible;
    }

    /// <summary>Snapshot of every resident in the active town (including indoors off-stage and suppressed).</summary>
    internal IReadOnlyList<ActiveTownPersonSnapshot> AllPeople() =>
        people.Count == 0 ? [] : [.. people.Select(ToSnapshot)];

    /// <summary>Looks up one resident's live simulation, doorway, and route state in the active town (#11668).</summary>
    internal bool TryGetDebugSnapshot(PersonId personId, out ActivePersonDebugSnapshot debug)
    {
        foreach (LivePerson p in people)
        {
            if (p.Person.Id == personId)
            {
                debug = new ActivePersonDebugSnapshot(
                    ToSnapshot(p),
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

    /// <summary>Active walking routes with remaining Engine nav waypoints for debug observation (#11668).</summary>
    internal IReadOnlyList<ActiveWalkRouteSnapshot> ActiveWalkRoutes()
    {
        if (people.Count == 0) return [];
        List<ActiveWalkRouteSnapshot> routes = [];
        foreach (LivePerson p in people)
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

    /// <summary>Releases all live resident state and clears the Engine town navigation grid, writing zero ledger bytes.</summary>
    internal void Release()
    {
        people.Clear();
        activeSite = null;
        activeRoster = null;
        baseRoster = null;
        activeAnchors = null;
        activeNotableDay = long.MinValue;
        lastObservedMinute = long.MinValue;
        reconciled = false;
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
        PeopleLedger? ledger,
        WorldTime time,
        EnvironmentChannels weather,
        Vector3 playerWorldPos,
        object collisionRevision,
        double deltaSeconds,
        bool enforceRange = true,
        IReadOnlyList<ResolvedNotable>? notables = null,
        long residencyRevision = 0,
        int pendingResidencyAdmissions = 0)
    {
        ArgumentNullException.ThrowIfNull(resolveRoster);

        if (site is null || (enforceRange && !IsWithinActiveRange(site, playerWorldPos)))
        {
            if (activeSite is not null) Release();
            return;
        }

        // Activate or re-activate when entering a town, after a TownDevelopment block swap, or when the day rolls over with notables.
        if (!ReferenceEquals(site, activeSite))
            Activate(site, resolveRoster(site), notables, time.Day, ledger);
        else if (notables is { Count: > 0 } && time.Day != activeNotableDay)
            Activate(site, baseRoster!, notables, time.Day, ledger);

        double dt = Math.Clamp(deltaSeconds, 0.0, MaxStepSeconds);
        Vector3 navFocus = enforceRange
            ? playerWorldPos
            : new Vector3((float)site.Arrival.X, (float)groundAt(site.Arrival.X, site.Arrival.Z), (float)site.Arrival.Z);

        navigation.EnsurePublished(
            activeAnchors!,
            navFocus,
            collisionRevision,
            residencyRevision: residencyRevision,
            pendingResidencyAdmissions: pendingResidencyAdmissions);

        long nowMinute = PeopleWeatherShelterClock.TotalMinutes(time);
        bool timeJumped = !reconciled
            || lastObservedMinute == long.MinValue
            || Math.Abs(nowMinute - lastObservedMinute) > TimeJumpThresholdMinutes;

        if (timeJumped)
        {
            shelterClock.Reset();
            PeopleShelterElapsed settled = shelterClock.Observe(weather, time);
            ReconcileAnalytical(ledger, time, weather, settled);
            lastObservedMinute = nowMinute;
            lastRainFlag = PeopleWeatherShelterClock.IsRaining(weather);
            lastSevereFlag = PeopleWeatherShelterClock.IsSevere(weather);
            reconciled = true;
            return;
        }

        PeopleShelterElapsed elapsed = shelterClock.Observe(weather, time);
        bool rainNow = PeopleWeatherShelterClock.IsRaining(weather);
        bool severeNow = PeopleWeatherShelterClock.IsSevere(weather);
        if (nowMinute != lastObservedMinute || rainNow != lastRainFlag || severeNow != lastSevereFlag)
        {
            ApplyLiveScheduleTransitions(ledger, time, weather, elapsed);
            lastObservedMinute = nowMinute;
            lastRainFlag = rainNow;
            lastSevereFlag = severeNow;
        }

        if (dt > 0.0)
            StepPeople(playerWorldPos, (float)dt);
    }

    internal string LiveReadout(string filter = "")
    {
        if (activeSite is null || activeRoster is null)
            return $"active=none | {navigation.Readout()}";

        StringBuilder sb = new();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"active={activeRoster.SettlementKey} total={TotalCount} outdoors={OutdoorsCount} (walking={WalkingCount}, anchored={AnchoredCount}) " +
            $"indoors={IndoorsCount} suppressed={SuppressedCount} reconciles={Reconciliations} routes={RoutesCompleted}/{RoutesDispatched} stuck={StuckRecoveries}"));
        sb.AppendLine($"nav: {navigation.Readout()}");

        string norm = (filter ?? "").Trim().ToLowerInvariant();
        if (norm == "nav") return sb.ToString().TrimEnd();

        foreach (LivePerson p in people)
        {
            bool show = norm switch
            {
                "walking" => p.State == TownPersonState.Walking,
                "anchored" => p.State == TownPersonState.Anchored,
                "indoors" => p.State == TownPersonState.IndoorsOffStage,
                "all" => true,
                _ => p.State is TownPersonState.Walking or TownPersonState.Anchored,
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

    private void Activate(TownSite site, TownRoster roster, IReadOnlyList<ResolvedNotable>? notables, long day, PeopleLedger? ledger)
    {
        Release();
        activeSite = site;
        baseRoster = roster;
        double drawn = TownStanding.Drawn(site.Settlement.Ground, groundAt);
        activeAnchors = TownAnchors.Build(site, townContent, drawn);
        activeNotableDay = day;

        IReadOnlyList<PersonRecord> visitors = notables is { Count: > 0 }
            ? WorldNotables.VisitorsAt(site, activeAnchors, notables, roster.WorldSeed, day, peopleCatalog, ledger)
            : [];
        activeRoster = visitors.Count == 0
            ? roster
            : roster with { People = [.. roster.People, .. visitors] };

        foreach (PersonRecord person in activeRoster.People)
        {
            TownAnchor homeDoor = activeAnchors.HomeDoorFor(person.Home);
            LivePerson live = new(person, homeDoor)
            {
                WorldPos = Grounded((float)homeDoor.WorldPos.X, (float)homeDoor.WorldPos.Z),
                YawRadians = homeDoor.YawRadians,
                IdleLookTimer = NextIdlePauseSeconds(person.Id, 0),
            };
            people.Add(live);
        }
    }

    private void ReconcileAnalytical(PeopleLedger? ledger, WorldTime time, EnvironmentChannels weather, PeopleShelterElapsed elapsed)
    {
        IReadOnlyList<ScheduledActivity> activities = PeopleSchedulePolicy.EvaluateTown(
            activeRoster!, activeAnchors!, peopleCatalog, ledger, time, weather, elapsed);
        List<Vector3> claimedSpots = new(people.Count);

        for (int i = 0; i < people.Count; i++)
        {
            LivePerson live = people[i];
            ScheduledActivity act = activities[i];
            live.Activity = act.Activity;
            live.Reason = act.Reason;
            live.TargetAnchor = act.Anchor;
            live.DoorAnchor = act.DoorAnchor;
            live.EnteringIndoors = false;
            live.Waypoints = [];
            live.WaypointIndex = 0;
            live.Stride = 0f;
            live.ConsecutiveFailures = 0;
            live.ProgressTimer = 0;

            if (act.Presence == PersonPresenceMode.Suppressed)
            {
                live.State = TownPersonState.Suppressed;
                live.OccupiedDoorAnchor = null;
                live.WorldPos = Grounded((float)act.DoorAnchor.WorldPos.X, (float)act.DoorAnchor.WorldPos.Z);
                live.YawRadians = act.DoorAnchor.YawRadians;
                continue;
            }

            if (act.Presence == PersonPresenceMode.IndoorsOffStage)
            {
                live.State = TownPersonState.IndoorsOffStage;
                live.OccupiedDoorAnchor = act.DoorAnchor;
                live.WorldPos = Grounded((float)act.DoorAnchor.WorldPos.X, (float)act.DoorAnchor.WorldPos.Z);
                live.YawRadians = act.DoorAnchor.YawRadians;
                continue;
            }

            Vector3 anchorPos = ResolvePersonalAnchorPosition(live.Person, act.Anchor, candidate => HasNearbySpot(claimedSpots, candidate));
            claimedSpots.Add(anchorPos);
            live.State = TownPersonState.Anchored;
            live.OccupiedDoorAnchor = null;
            live.WorldPos = anchorPos;
            live.GoalWorldPos = anchorPos;
            live.YawRadians = act.Anchor.YawRadians;
            live.IdleLookTimer = NextIdlePauseSeconds(live.Person.Id, live.IdlePhase);
        }

        Reconciliations++;
    }

    private void ApplyLiveScheduleTransitions(PeopleLedger? ledger, WorldTime time, EnvironmentChannels weather, PeopleShelterElapsed elapsed)
    {
        IReadOnlyList<ScheduledActivity> activities = PeopleSchedulePolicy.EvaluateTown(
            activeRoster!, activeAnchors!, peopleCatalog, ledger, time, weather, elapsed);

        for (int i = 0; i < people.Count; i++)
        {
            LivePerson live = people[i];
            ScheduledActivity next = activities[i];

            if (next.Presence == PersonPresenceMode.Suppressed)
            {
                live.State = TownPersonState.Suppressed;
                live.OccupiedDoorAnchor = null;
                live.Activity = next.Activity;
                live.Reason = next.Reason;
                live.TargetAnchor = next.Anchor;
                live.DoorAnchor = next.DoorAnchor;
                live.Waypoints = [];
                live.Stride = 0f;
                continue;
            }

            if (live.State == TownPersonState.Suppressed)
            {
                // Resident became unsuppressed (e.g. returned home via ledger clear): place cleanly.
                live.Activity = next.Activity;
                live.Reason = next.Reason;
                live.TargetAnchor = next.Anchor;
                live.DoorAnchor = next.DoorAnchor;
                if (next.Presence == PersonPresenceMode.IndoorsOffStage)
                {
                    live.State = TownPersonState.IndoorsOffStage;
                    live.OccupiedDoorAnchor = next.DoorAnchor;
                    live.WorldPos = Grounded((float)next.DoorAnchor.WorldPos.X, (float)next.DoorAnchor.WorldPos.Z);
                }
                else
                {
                    Vector3 spot = ResolvePersonalAnchorPosition(live.Person, next.Anchor, candidate => IsSpotClaimedByOther(i, candidate));
                    live.State = TownPersonState.Anchored;
                    live.OccupiedDoorAnchor = null;
                    live.WorldPos = spot;
                    live.GoalWorldPos = spot;
                    live.YawRadians = next.Anchor.YawRadians;
                }

                continue;
            }

            if (next.Presence == PersonPresenceMode.IndoorsOffStage)
            {
                live.Activity = next.Activity;
                live.Reason = next.Reason;

                if (live.State == TownPersonState.IndoorsOffStage)
                {
                    // Stay off-stage only when already inside the SAME building doorway; when transitioning between
                    // distinct indoor doorways (e.g. sheltering/socializing at an inn -> sleeping at home), emerge from
                    // the occupied doorway and walk to the destination doorway (#11640 review R11640-1).
                    TownAnchor occupied = live.OccupiedDoorAnchor ?? live.DoorAnchor;
                    if (string.Equals(occupied.Id, next.DoorAnchor.Id, StringComparison.Ordinal))
                    {
                        live.OccupiedDoorAnchor = occupied;
                        live.DoorAnchor = occupied;
                        live.TargetAnchor = occupied;
                        continue;
                    }

                    Vector3 emergePos = navigation.ResolveWalkableAnchor(occupied);
                    live.WorldPos = emergePos;
                    live.YawRadians = occupied.YawRadians;
                    live.OccupiedDoorAnchor = null;
                    live.DoorAnchor = next.DoorAnchor;
                    live.TargetAnchor = next.DoorAnchor;
                    DispatchRoute(live, navigation.ResolveWalkableAnchor(next.DoorAnchor), enteringIndoors: true);
                    continue;
                }

                // Walk to the target doorway and enter indoors upon arrival.
                live.DoorAnchor = next.DoorAnchor;
                bool alreadyHeadingToDoor = live.State == TownPersonState.Walking
                    && live.EnteringIndoors
                    && string.Equals(live.TargetAnchor.Id, next.DoorAnchor.Id, StringComparison.Ordinal);
                if (!alreadyHeadingToDoor)
                {
                    live.TargetAnchor = next.DoorAnchor;
                    DispatchRoute(live, navigation.ResolveWalkableAnchor(next.DoorAnchor), enteringIndoors: true);
                }

                continue;
            }

            // Target is Outdoors.
            live.Activity = next.Activity;
            live.Reason = next.Reason;

            if (live.State == TownPersonState.IndoorsOffStage)
            {
                // Emerge from the doorway the resident actually occupied (e.g. InnDoor after rain shelter), NOT
                // next.DoorAnchor (which is always HomeDoor for outdoor activities) (#11640 review R11640-1).
                TownAnchor occupied = live.OccupiedDoorAnchor ?? live.DoorAnchor;
                Vector3 emergePos = navigation.ResolveWalkableAnchor(occupied);
                live.WorldPos = emergePos;
                live.YawRadians = occupied.YawRadians;
                live.OccupiedDoorAnchor = null;
                live.DoorAnchor = next.DoorAnchor;
                live.TargetAnchor = next.Anchor;
                DispatchRoute(live, ResolvePersonalAnchorPosition(live.Person, next.Anchor, candidate => IsSpotClaimedByOther(i, candidate)), enteringIndoors: false);
                continue;
            }

            live.DoorAnchor = next.DoorAnchor;
            bool targetChanged = live.EnteringIndoors
                || !string.Equals(live.TargetAnchor.Id, next.Anchor.Id, StringComparison.Ordinal);
            if (targetChanged)
            {
                live.TargetAnchor = next.Anchor;
                DispatchRoute(live, ResolvePersonalAnchorPosition(live.Person, next.Anchor, candidate => IsSpotClaimedByOther(i, candidate)), enteringIndoors: false);
            }
        }
    }

    private void DispatchRoute(LivePerson live, Vector3 goalWorld, bool enteringIndoors)
    {
        live.GoalWorldPos = goalWorld;
        live.EnteringIndoors = enteringIndoors;
        live.ProgressTimer = 0;
        live.ProgressOrigin = new Vector2(live.WorldPos.X, live.WorldPos.Z);
        live.ConsecutiveFailures = 0;

        float dist = Vector2.Distance(new(live.WorldPos.X, live.WorldPos.Z), new(goalWorld.X, goalWorld.Z));
        if (dist <= GoalArrivalMetres)
        {
            CompleteRoute(live);
            return;
        }

        TownNavRoute route = navigation.PlanRoute(live.WorldPos, goalWorld);
        RoutesDispatched++;
        if (route.Outcome == NavigationPathOutcome.Reached && route.Waypoints.Length > 0)
        {
            live.Waypoints = route.Waypoints;
            live.WaypointIndex = 0;
            live.RoutePublishRevision = navigation.PublishRevision;
            live.State = TownPersonState.Walking;
            return;
        }

        // Engine could not route between current position and goal: settle cleanly so resident never freezes.
        live.ConsecutiveFailures++;
        StuckRecoveries++;
        SettleAtGoal(live);
    }

    private void StepPeople(Vector3 playerWorldPos, float dt)
    {
        for (int i = 0; i < people.Count; i++)
        {
            LivePerson live = people[i];
            if (live.State == TownPersonState.Walking)
                StepWalking(live, i, playerWorldPos, dt);
            else if (live.State == TownPersonState.Anchored)
                StepAnchored(live, playerWorldPos, dt);
        }
    }

    private void StepWalking(LivePerson live, int selfIndex, Vector3 playerWorldPos, float dt)
    {
        // Re-plan if navigation was republished (e.g. player placed a wall or town block swapped).
        if (live.RoutePublishRevision != navigation.PublishRevision)
        {
            TownNavRoute refreshed = navigation.PlanRoute(live.WorldPos, live.GoalWorldPos);
            if (refreshed.Outcome == NavigationPathOutcome.Reached && refreshed.Waypoints.Length > 0)
            {
                live.Waypoints = refreshed.Waypoints;
                live.WaypointIndex = 0;
                live.RoutePublishRevision = navigation.PublishRevision;
            }
            else
            {
                HandleBlockedWalker(live);
                return;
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
        float speed = live.Activity == "shelter" ? ShelterWalkSpeedMetresPerSecond : WalkSpeedMetresPerSecond;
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

        // Stuck watchdog: if horizontal progress stalls over StuckCheckSeconds, re-plan via Engine navigation or settle cleanly.
        live.ProgressTimer += dt;
        if (live.ProgressTimer >= StuckCheckSeconds)
        {
            float moved = Vector2.Distance(new(live.WorldPos.X, live.WorldPos.Z), live.ProgressOrigin);
            live.ProgressTimer = 0;
            live.ProgressOrigin = new Vector2(live.WorldPos.X, live.WorldPos.Z);
            if (moved < MinProgressMetres)
                HandleBlockedWalker(live);
        }
    }

    private void HandleBlockedWalker(LivePerson live)
    {
        live.ConsecutiveFailures++;
        if (live.ConsecutiveFailures < MaxRouteFailures)
        {
            Vector3 start = navigation.NearestSupport(live.WorldPos) ?? live.WorldPos;
            TownNavRoute retry = navigation.PlanRoute(start, live.GoalWorldPos);
            if (retry.Outcome == NavigationPathOutcome.Reached && retry.Waypoints.Length > 0)
            {
                live.WorldPos = start;
                live.Waypoints = retry.Waypoints;
                live.WaypointIndex = 0;
                live.RoutePublishRevision = navigation.PublishRevision;
                return;
            }
        }

        StuckRecoveries++;
        SettleAtGoal(live);
    }

    private void CompleteRoute(LivePerson live)
    {
        RoutesCompleted++;
        SettleAtGoal(live);
    }

    private void SettleAtGoal(LivePerson live)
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
        }
        else
        {
            live.State = TownPersonState.Anchored;
            live.OccupiedDoorAnchor = null;
            live.WorldPos = Grounded(live.GoalWorldPos.X, live.GoalWorldPos.Z);
            live.YawRadians = live.TargetAnchor.YawRadians;
            live.IdleLookTimer = NextIdlePauseSeconds(live.Person.Id, live.IdlePhase);
        }
    }

    private void StepAnchored(LivePerson live, Vector3 playerWorldPos, float dt)
    {
        live.Stride = MathF.Max(0f, live.Stride - (dt / EaseSeconds));

        // Gentle city-murmur facing: glance politely toward nearby player, else shift idle look periodically.
        float distToPlayer = HorizontalDistance(live.WorldPos, playerWorldPos);
        float desiredYaw;
        if (distToPlayer <= PlayerGreetRadiusMetres && distToPlayer > 0.1f)
        {
            desiredYaw = YawOf(new Vector2(playerWorldPos.X - live.WorldPos.X, playerWorldPos.Z - live.WorldPos.Z));
        }
        else
        {
            live.IdleLookTimer -= dt;
            if (live.IdleLookTimer <= 0)
            {
                live.IdlePhase++;
                live.IdleLookTimer = NextIdlePauseSeconds(live.Person.Id, live.IdlePhase);
                double u = TownPopulation.Unit($"idle-look|{live.Person.Id.Value}|{live.IdlePhase}");
                live.IdleLookOffset = (float)((u - 0.5) * 0.9);
            }

            desiredYaw = NormalizeRadians(live.TargetAnchor.YawRadians + live.IdleLookOffset);
        }

        live.YawRadians = TurnToward(live.YawRadians, desiredYaw, TurnRadiansPerSecond * 0.5f * dt);
        live.WorldPos = Grounded(live.WorldPos.X, live.WorldPos.Z);
    }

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
            LivePerson other = people[i];
            if (other.State is not (TownPersonState.Walking or TownPersonState.Anchored)) continue;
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
        Vector3 basePos = navigation.ResolveWalkableAnchor(anchor);

        // Counter keepers stay pinned behind their authored counter box (separated from street walkability).
        if (anchor.Kind == TownAnchorKind.Counter)
            return basePos;

        // Open communal spots (market, street, quay, garden) fan out slightly per person even when alone.
        Vector3 preferred = basePos;
        if (anchor.Kind is TownAnchorKind.MarketSpot or TownAnchorKind.StreetStroll or TownAnchorKind.Quay or TownAnchorKind.GardenSpot)
        {
            double angle = TownPopulation.Unit($"spot-angle|{person.Id.Value}|{anchor.Id}") * Math.PI * 2.0;
            double radius = 0.25 + (TownPopulation.Unit($"spot-rad|{person.Id.Value}|{anchor.Id}") * 0.55);
            Vector3 candidate = Grounded(basePos.X + (float)(Math.Cos(angle) * radius), basePos.Z + (float)(Math.Sin(angle) * radius));
            if (navigation.CoversWorld(candidate))
                preferred = navigation.NearestSupport(candidate, ringCells: 1) ?? basePos;
        }

        if (!isOccupied(preferred))
            return preferred;

        // Co-located WorkPost, Shrine, HomeDoor, or crowded communal anchors fan out onto the nearest unoccupied
        // Engine-certified, street-connected support cell so two residents never collapse onto one 1 m cell centre (#11707).
        if (navigation.FindNearestFreeSupport(basePos, PersonalAnchorFreeRingCells, isOccupied, person.Id.Value) is Vector3 freeCell)
            return freeCell;

        // Fallback when ground chunks have not finished streaming or all nearby cells are claimed: deterministic ring offset.
        double startAngle = TownPopulation.Unit($"spot-fallback|{person.Id.Value}") * Math.PI * 2.0;
        for (int step = 0; step < 6; step++)
        {
            double theta = startAngle + (step * (Math.PI / 3.0));
            Vector3 offset = Grounded(
                basePos.X + (float)(Math.Cos(theta) * FallbackAnchorRingRadiusMetres),
                basePos.Z + (float)(Math.Sin(theta) * FallbackAnchorRingRadiusMetres));
            if (!isOccupied(offset))
                return offset;
        }

        return preferred;
    }

    private bool IsSpotClaimedByOther(int selfIndex, Vector3 candidate)
    {
        for (int j = 0; j < people.Count; j++)
        {
            if (j == selfIndex) continue;
            LivePerson other = people[j];
            if (other.State == TownPersonState.Anchored)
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

    private static ActiveTownPersonSnapshot ToSnapshot(LivePerson p) => new(
        p.Person, p.State, p.WorldPos, p.YawRadians, p.Stride, p.Activity, p.Reason, p.TargetAnchor, p.OccupiedDoorAnchor ?? p.DoorAnchor);

    private static double NextIdlePauseSeconds(PersonId id, int phase) =>
        4.0 + (TownPopulation.Unit($"idle-pause|{id.Value}|{phase}") * 5.0);

    private static float HorizontalDistance(Vector3 a, Vector3 b) =>
        Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    private static float YawOf(Vector2 xz) => NormalizeRadians(MathF.Atan2(xz.X, xz.Y));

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
