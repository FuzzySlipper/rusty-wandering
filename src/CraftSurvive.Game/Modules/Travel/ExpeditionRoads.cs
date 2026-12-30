using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Sky;
using RustyWorlds.Actors;
using RustyWorlds.Developing;
using RustyWorlds.Places;
using RustyWorlds.Roads;
using RustyWorlds.Time;
using RustyWorlds.Walking;
using WorldsTravelState = RustyWorlds.Roads.TravelState;
using WorldsTravelStop = RustyWorlds.Roads.TravelStop;

namespace CraftSurvive.Game.Modules.Travel;

/// <summary>
/// Live environment, refusal, ground-readiness, and notification callbacks binding <see cref="ExpeditionRoads"/>
/// to either the full <c>CraftSurviveProduct</c> runtime or focused headless tests (#13196).
/// </summary>
internal sealed class ExpeditionRoadsHooks
{
    /// <summary>Actual live weather travel-cost multiplier at (worldX, worldZ, gameHours).</summary>
    internal Func<float, float, double, double>? ActualWeatherMultiplier { get; init; }

    /// <summary>Actual live weather supply-use multiplier at (worldX, worldZ, gameHours).</summary>
    internal Func<float, float, double, double>? ActualWeatherSupplyUse { get; init; }

    /// <summary>Forecast weather travel-cost multiplier used by read-only <see cref="IRoutePolicy"/> previews (must not leak unforecast storms).</summary>
    internal Func<float, float, double, double>? ForecastWeatherMultiplier { get; init; }

    /// <summary>Forecast supply-use multiplier for read-only previews.</summary>
    internal Func<float, float, double, double>? ForecastWeatherSupplyUse { get; init; }

    /// <summary>World-second hunger burn rate for preview/incurred satiety cost reporting.</summary>
    internal Func<double>? HungerPerWorldSecond { get; init; }

    /// <summary>Ground height lookup (worldX, worldZ) -> worldY.</summary>
    internal Func<double, double, double>? HeightAt { get; init; }

    /// <summary>Frontier bound refusal message for a world point, or null when inside bounds.</summary>
    internal Func<Vector2, string?>? BoundRefusal { get; init; }

    /// <summary>
    /// Live refusal check when attempting to set out from live play onto the road (<see cref="ITravelRules.RefusesToGo"/>
    /// with <c>settingOut == true</c>): checks active <see cref="Strikes"/> blows/shots, burning <see cref="Blasts"/> fuses,
    /// down state, or separate space.
    /// </summary>
    internal Func<string?>? RefusesSettingOut { get; init; }

    /// <summary>Optional extra refusal check when going on while already travelling (in addition to <see cref="RoadMeetings.WhyNotGo"/>).</summary>
    internal Func<string?>? RefusesGoingOn { get; init; }

    /// <summary>Live physical gate check (<see cref="ITravelRules.MayPass"/>); defaults to checking the registered gate map.</summary>
    internal Func<RoadCourse, Gate, double, bool>? IsGateActuallyOpen { get; init; }

    /// <summary>Whether the destination ground around (worldX, worldZ) is prepared for a step-down landing (starts async prep if not).</summary>
    internal Func<double, double, bool>? ArrivalReady { get; init; }

    /// <summary>Finds a clear standing spot for a traveller during <see cref="ICrossingRules.Room"/>; null signals <see cref="TripOutcome.NoRoom"/>.</summary>
    internal Func<Traveller, Spot, IReadOnlyList<Arrival>, Spot?>? FindLandingRoom { get; init; }

    /// <summary>Checks whether a non-player road journey driver has room at <c>spot</c> for <see cref="Journeys.CouldCome"/>.</summary>
    internal Func<ActorId, Spot, BodySize, Spot?>? FindJourneyRoom { get; init; }

    /// <summary>Optional barrier check for <see cref="IRangeRules.MayMeet"/> (for instance opposite river banks or cliffs).</summary>
    internal Func<RangeWatch, double, Spot, Spot, bool>? MayMeet { get; init; }

    /// <summary>Decides how to react when a watched road pair enters contact (<see cref="IMeetingRules.OnContact"/>).</summary>
    internal Func<RangeEvent, MeetingDecision>? DecideContact { get; init; }

    /// <summary>Optional <see cref="IJourneyRules.MayPass"/> override for non-player road journeys.</summary>
    internal Func<Journey, Gate, double, bool>? JourneyMayPass { get; init; }

    /// <summary>Called when the player sets out from live play onto the road.</summary>
    internal Action<RoadCourse>? OnLeftScene { get; init; }

    /// <summary>Called when stepping down places the player onto live ground.</summary>
    internal Action<Spot>? OnSteppedDown { get; init; }

    /// <summary>Called when a step-down landing fails (e.g., <see cref="TripOutcome.NoRoom"/>).</summary>
    internal Action<TripEnd>? OnLandingFailed { get; init; }

    /// <summary>Called when a road meeting offer opens.</summary>
    internal Action<MeetingOffer>? OnMeetingOffered { get; init; }

    /// <summary>Called when an open road meeting offer is passed.</summary>
    internal Action<MeetingOffer>? OnMeetingPassed { get; init; }

    /// <summary>Called after a meeting landing completes on live ground.</summary>
    internal Action<MeetingOffer, Spot>? OnMeetingMet { get; init; }

    /// <summary>Called when a multi-leg trip switches legs at a junction.</summary>
    internal Action<RouteLeg, RouteLeg, double>? OnChangedLeg { get; init; }

    /// <summary>Called when travel is blocked at a shut gate.</summary>
    internal Action<RoadCourse, Gate, double>? OnBlocked { get; init; }

    /// <summary>Called when travel reaches the end of the planned route.</summary>
    internal Action<RoadCourse, double>? OnArrived { get; init; }

    /// <summary>Called when a range transition fires (for telemetry and tests).</summary>
    internal Action<RangeEvent>? OnRangeEvent { get; init; }

    /// <summary>Called when a non-player road journey comes into play.</summary>
    internal Action<Journey>? OnJourneyCame { get; init; }

    /// <summary>Called when a non-player road journey returns to the road.</summary>
    internal Action<Journey>? OnJourneyWent { get; init; }

    /// <summary>Called when a non-player road journey reaches its destination.</summary>
    internal Action<Journey, double>? OnJourneyArrived { get; init; }
}

/// <summary>
/// Wandering Years' unified <see cref="RustyWorlds.Roads"/> travel owner (#13140, #13141, #13143, #13196):
/// wires <see cref="Clock"/>, <see cref="Atlas"/>, <see cref="Edges"/>, <see cref="Crossings"/>, <see cref="Journeys"/>,
/// <see cref="RoadTravel"/>, <see cref="RoadRanges"/>, and <see cref="RoadMeetings"/> together over <see cref="Roster"/>
/// while preserving Wandering's boat/river legs, fatigue, sled load, weather/night multipliers, and atomic save/restore.
/// </summary>
internal sealed class ExpeditionRoads : ITravelRules, IRangeRules, IMeetingRules, ICrossingRules, IJourneyRules, ITimeRules, IExplains
{
    /// <summary>Radius around a step-down landing spot whose ground counts as Loading/Ready during a crossing.</summary>
    internal const float LandingReadyRadiusMetres = 96f;

    /// <summary>Default horizontal separation required between landing player and a met journey driver.</summary>
    internal const float DefaultDriverClearanceMetres = 0.8f;

    /// <summary>Default contact watch distance for meeting road travellers.</summary>
    internal const double DefaultContactRangeMetres = 16d;

    /// <summary>Default sighting watch distance for spotting road travellers ahead.</summary>
    internal const double DefaultSightingRangeMetres = 80d;

    private readonly ActorId player;
    private readonly Ledger ledger;
    private readonly Roster roster;
    private readonly ExpeditionRoadsHooks hooks;
    private readonly string place;
    private readonly Dictionary<string, Road> roadsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RoadProfile> profiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> gateOpenState = new(StringComparer.Ordinal);
    private readonly List<TravelCost> costsReported = [];
    private readonly List<RangeEvent> rangeHistory = [];
    private readonly List<string> legTransitions = [];

    private LandingPreparation? activeLanding;
    private Spot? pendingPlayerLandingSpot;
    private Action<Spot>? onNextSteppedDown;
    private double committedFatigue;
    private double committedTravelFatigueApplied;
    private double walkLoadMultiplier = 1d;
    private BoatSpec? activeBoat;
    private bool hasBoat;
    private bool sledWithParty;
    private bool afloat;
    private int refinedLegs;
    private bool allowNightMultiplier = true;
    private double weatherHorizonSeconds = TravelConditionModel.DefaultWeatherHorizonSeconds;

    private sealed class LandingPreparation
    {
        internal Spot Target;
        internal bool Ready;
    }

    internal ExpeditionRoads(
        ActorId player,
        Ledger ledger,
        Roster roster,
        double initialClockSeconds,
        ExpeditionRoadsHooks? hooks = null,
        ClockState? savedClock = null,
        string place = ExpeditionRoadNetwork.DefaultPlace)
    {
        this.player = player;
        this.ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        this.roster = roster ?? throw new ArgumentNullException(nameof(roster));
        this.hooks = hooks ?? new ExpeditionRoadsHooks();
        this.place = string.IsNullOrWhiteSpace(place) ? ExpeditionRoadNetwork.DefaultPlace : place;

        Knowledge = new TravelKnowledge();
        Play = new PlayTime();
        Atlas = new Atlas();
        Atlas.Outermost(this.place);
        Edges = new Edges(Atlas, roster);
        Crossings = new Crossings(player, Atlas, roster, Edges, this);
        Journeys = new Journeys(ledger, roster, this);

        ClockState clockState = savedClock ?? new ClockState(initialClockSeconds);
        Clock = new Clock(this,
        [
            new Steady("people", stretch =>
            {
                if (stretch.To <= this.roster.Now) return;
                if (stretch.Doing is null) this.roster.Lived(stretch.To);
                else this.roster.Pass(stretch.To);
            }),
            new Due("travel", () => Travel?.NextAt, at => Travel!.SettleAt(at)),
            new Due("journeys", () => Journeys.NextAt, Journeys.SettleAt),
            new Due("ranges", () => Ranges?.NextAt, at => Ranges!.SettleAt(at)),
            new AtAStop("everyone", _ =>
            {
                if (Travel?.IsActive == true) return;
                this.roster.Place();
                Journeys.Step(0);
            }),
        ], clockState) { Pace = 1d };

        Travel = new RoadTravel(player, roster, Clock, Crossings, this, Journeys)
        {
            Playback = TravelConditionModel.MapTravelPlaybackBase,
        };
        Ranges = new RoadRanges(Clock, this);
        Meetings = new RoadMeetings(Travel, Clock, this, Journeys);

        Play.Holds("the way there", () => Travel.HoldsLoading);
        Play.Holds("travelling", () => Travel.HoldsPlay);
    }

    internal PlayTime Play { get; }
    internal Clock Clock { get; }
    internal Atlas Atlas { get; }
    internal Edges Edges { get; }
    internal Crossings Crossings { get; }
    internal Journeys Journeys { get; }
    internal RoadTravel Travel { get; }
    internal RoadRanges Ranges { get; }
    internal RoadMeetings Meetings { get; }
    internal TravelKnowledge Knowledge { get; }

    /// <summary>Current immutable <see cref="RoadNetwork"/> built for route previews or active travel, if any.</summary>
    internal RoadNetwork? Network { get; private set; }

    /// <summary>Most recent read-only <see cref="RoutePreview"/> chosen for travel, if any.</summary>
    internal RoutePreview? ActivePreview { get; private set; }

    /// <summary>Cumulative travel costs committed through <see cref="ITravelRules.CostsIncurred"/>.</summary>
    internal IReadOnlyList<TravelCost> ReportedCosts => costsReported;

    /// <summary>Recorded range enter/exit transitions.</summary>
    internal IReadOnlyList<RangeEvent> RangeEvents => rangeHistory;

    /// <summary>Recorded multi-leg junction transitions.</summary>
    internal IReadOnlyList<string> LegTransitions => legTransitions;

    /// <summary>Whether the player has an active road trip record (including paused, blocked, arrived, or stepping down).</summary>
    internal bool IsActive => Travel.IsActive;

    /// <summary>Whether the player is actively advancing along a road or waiting in place.</summary>
    internal bool IsTravelMoving => Travel.IsActive && Travel.Phase is TravelPhase.Moving or TravelPhase.Waiting;

    /// <summary>Whether ground loading for a step-down crossing holds world time.</summary>
    internal bool HoldsLoading => Travel.HoldsLoading;

    /// <summary>Whether the active leg is on the water (afloat).</summary>
    internal bool Afloat => Travel.IsActive && Travel.Course is RoadCourse course && profiles.TryGetValue(course.Road.Name, out RoadProfile? p)
        ? p.PrimaryMode != LegMode.Walk
        : afloat;

    /// <summary>Current leg's <see cref="LegMode"/>.</summary>
    internal LegMode CurrentMode => Travel.IsActive && Travel.Course is RoadCourse course && profiles.TryGetValue(course.Road.Name, out RoadProfile? p)
        ? p.Segments[p.SegmentIndexAt(Travel.At(Clock.Now), course.Direction)].Mode
        : LegMode.Walk;

    /// <summary>Current sled walk-load multiplier applied only on <see cref="LegMode.Walk"/> legs.</summary>
    internal double WalkLoadMultiplier => walkLoadMultiplier;

    /// <summary>Whether the sled currently travels with the party.</summary>
    internal bool SledWithParty => sledWithParty;

    /// <summary>Current live expedition fatigue including the uncommitted moving slice, bounded to [0, <see cref="PartyTravel.MaximumFatigue"/>].</summary>
    internal double Fatigue
    {
        get
        {
            double uncommitted = Travel.IsActive ? Math.Max(0d, Travel.CostOf(TravelConditionModel.FatigueCostKind) - committedTravelFatigueApplied) : 0d;
            return Math.Clamp(committedFatigue + uncommitted, 0d, PartyTravel.MaximumFatigue);
        }
    }

    internal bool Exhausted => Fatigue >= PartyTravel.ExhaustedAt;

    /// <summary>Whether night multiplier applies in condition evaluation (true by default; tests may disable for pure daylight checks).</summary>
    internal bool AllowNightMultiplier
    {
        get => allowNightMultiplier;
        set => allowNightMultiplier = value;
    }

    /// <summary>Weather re-sampling horizon in world-clock seconds.</summary>
    internal double WeatherHorizonSeconds
    {
        get => weatherHorizonSeconds;
        set => weatherHorizonSeconds = value;
    }

    /// <summary>Authoritative world XZ position: trip record while active, or player's roster spot when on foot.</summary>
    internal Vector2 CurrentPosition2D
    {
        get
        {
            Spot spot = Travel.Where();
            return new Vector2(spot.Feet.X, spot.Feet.Z);
        }
    }

    /// <summary>Updates party gear/transport facts (boat, sled, load multiplier) and refreshes live conditions if moving.</summary>
    internal void ConfigureTransport(BoatSpec? boat, bool boatWithParty, bool sledWithParty, double walkLoadMultiplier)
    {
        bool changed = activeBoat != boat || hasBoat != (boatWithParty && boat is not null)
            || this.sledWithParty != sledWithParty || Math.Abs(this.walkLoadMultiplier - Math.Max(1d, walkLoadMultiplier)) > 1e-9;
        activeBoat = boat;
        hasBoat = boatWithParty && boat is not null;
        this.sledWithParty = sledWithParty;
        this.walkLoadMultiplier = Math.Max(1d, walkLoadMultiplier);
        if (changed && Travel.IsActive && !Travel.IsSteppingDown && Travel.Phase is TravelPhase.Moving or TravelPhase.Waiting)
            Travel.RefreshCondition();
    }

    /// <summary>Sets expedition fatigue directly (for example after walking on foot, resting, or camping) and refreshes live travel speed if exhaustion flipped.</summary>
    internal void SetFatigue(double value)
    {
        bool wasExhausted = Exhausted;
        double clamped = Math.Clamp(value, 0d, PartyTravel.MaximumFatigue);
        if (Travel.IsActive && Travel.Phase is TravelPhase.Moving or TravelPhase.Waiting)
        {
            double uncommitted = Math.Max(0d, Travel.CostOf(TravelConditionModel.FatigueCostKind) - committedTravelFatigueApplied);
            committedFatigue = Math.Max(0d, clamped - uncommitted);
        }
        else
        {
            committedFatigue = clamped;
        }
        if (wasExhausted != Exhausted && Travel.IsActive && !Travel.IsSteppingDown && Travel.Phase is TravelPhase.Moving or TravelPhase.Waiting)
            Travel.RefreshCondition();
    }

    /// <summary>Applies a rest/camp fatigue recovery (matching <see cref="PartyTravel.Rest"/>).</summary>
    internal void Rest(double hours)
    {
        bool full = hours >= PartyTravel.FullRestHours;
        double next = full ? 0d : Math.Max(0d, Fatigue - (hours * PartyTravel.RecoveryPerHour));
        SetFatigue(next);
    }

    /// <summary>Sets the map playback speed multiplier (1, 2, or 4) without touching <see cref="Clock.Pace"/>.</summary>
    internal void SetTravelSpeed(int speedMultiplier)
    {
        if (speedMultiplier <= 0)
            throw new ArgumentOutOfRangeException(nameof(speedMultiplier), "Travel speed multiplier must be positive.");
        Travel.Playback = speedMultiplier * TravelConditionModel.MapTravelPlaybackBase;
    }

    /// <summary>Registers a named road and its <see cref="RoadProfile"/> so saves and journeys can resolve it.</summary>
    internal void RegisterRoad(Road road, RoadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(road);
        ArgumentNullException.ThrowIfNull(profile);
        roadsByName[road.Name] = road;
        profiles[road.Name] = profile;
    }

    /// <summary>Loads an immutable <see cref="ExpeditionRoadGraph"/> as the active <see cref="RoadNetwork"/>.</summary>
    internal void UseGraph(ExpeditionRoadGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        Network = graph.Network;
        foreach ((string name, Road road) in graph.RoadsByName)
            roadsByName[name] = road;
        foreach ((string name, RoadProfile profile) in graph.Profiles)
            profiles[name] = profile;
    }

    /// <summary>Sets the physical live open/closed state of a named gate and refreshes <see cref="RoadRanges"/> / <see cref="RoadTravel"/> / <see cref="Journeys"/>.</summary>
    internal void SetGateOpen(string gateName, bool open, bool alsoUpdateKnowledge = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gateName);
        bool wasOpen = gateOpenState.GetValueOrDefault(gateName, true);
        gateOpenState[gateName] = open;
        if (alsoUpdateKnowledge)
        {
            if (open) Knowledge.MarkGateOpen(gateName);
            else Knowledge.MarkGateClosed(gateName);
        }
        if (wasOpen == open) return;
        Ranges.Refresh();
        if (open)
        {
            Journeys.TryAgain(gateName);
            Travel.TryAgain(gateName);
        }
    }

    /// <summary>Builds a read-only <see cref="WanderingRoutePolicy"/> reflecting traveller knowledge and forecast (never live hidden world state).</summary>
    internal WanderingRoutePolicy BuildRoutePolicy(Func<double, double, IReadOnlyList<TravelCost>, double>? customScore = null) => new(
        profiles,
        Knowledge,
        boat: activeBoat,
        hasBoat: hasBoat,
        walkLoadMultiplier: walkLoadMultiplier,
        startingFatigue: Fatigue,
        forecastWeatherMultiplier: hooks.ForecastWeatherMultiplier,
        forecastSupplyUse: hooks.ForecastWeatherSupplyUse,
        hungerPerWorldSecond: hooks.HungerPerWorldSecond?.Invoke() ?? 0d,
        boundRefusal: hooks.BoundRefusal,
        customScore: customScore,
        weatherHorizonSeconds: weatherHorizonSeconds,
        allowNightMultiplier: allowNightMultiplier);

    /// <summary>Read-only route preview over <see cref="Network"/> from <paramref name="from"/> to <paramref name="destination"/>.</summary>
    internal RouteChoices PreviewRoutes(
        OnRoad from,
        OnRoad to,
        double? startTime = null,
        int maxRoutes = 4,
        Func<double, double, IReadOnlyList<TravelCost>, double>? customScore = null)
    {
        if (Network is null)
            return new RouteChoices([], [], "No road network is available.");
        return Network.Routes(from, to, startTime ?? Clock.Now, BuildRoutePolicy(customScore), maxRoutes);
    }

    /// <summary>Read-only route preview over <see cref="Network"/> to a named <see cref="RoadPlace"/>.</summary>
    internal RouteChoices PreviewRoutes(
        string destinationPlace,
        OnRoad? from = null,
        double? startTime = null,
        int maxRoutes = 4,
        Func<double, double, IReadOnlyList<TravelCost>, double>? customScore = null)
    {
        if (Network is null)
            return new RouteChoices([], [], "No road network is available.");
        if (!Network.TryGetPlace(destinationPlace, out OnRoad to))
            return new RouteChoices([], [], $"Unknown destination '{destinationPlace}'.");
        OnRoad origin = from ?? Travel.CurrentPoint ?? Network.Nearest(Travel.Where())
            ?? (Network.TryGetPlace(ExpeditionRoadNetwork.StartPlaceName, out OnRoad start) ? start : default);
        if (origin.Road is null)
            return new RouteChoices([], [], "No starting road position is available.");
        return Network.Routes(origin, to, startTime ?? Clock.Now, BuildRoutePolicy(customScore), maxRoutes);
    }

    /// <summary>Sets out on a previewed route (or reroutes an active trip without losing elapsed time, distance, or costs).</summary>
    internal string? GoByPreview(RoutePreview preview, string? destination = null, bool paused = false, int refinedLegs = 0)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (preview.Legs.Count == 0)
            return "Already at the destination.";

        ActivePreview = preview;
        this.refinedLegs = refinedLegs;
        if (Travel.IsActive)
            return Travel.Reroute(preview, resume: !paused, destination: destination);

        committedTravelFatigueApplied = 0d;
        costsReported.Clear();
        legTransitions.Clear();
        string? refused = Travel.SetOut(preview, paused: paused, playback: Travel.Playback, destination: destination);
        if (refused is null)
            afloat = CurrentMode != LegMode.Walk;
        return refused;
    }

    /// <summary>Refreshes live travel conditions immediately (e.g. after unexpected weather, load, or fatigue change).</summary>
    internal void RefreshCondition() => Travel.RefreshCondition();

    /// <summary>Advances the active trip by <paramref name="realSeconds"/> using <see cref="RoadTravel.Step"/>.</summary>
    internal TravelStep StepTravel(double realSeconds) => Travel.Step(realSeconds);

    /// <summary>Advances the active trip by <paramref name="worldSeconds"/> using <see cref="RoadTravel.Advance"/>.</summary>
    internal TravelStep AdvanceTravel(double worldSeconds) => Travel.Advance(worldSeconds);

    /// <summary>
    /// Synchronizes <see cref="Clock"/> forward to <paramref name="worldSeconds"/> when on foot (not inside <see cref="RoadTravel"/>),
    /// stepping active <see cref="Journeys"/> and <see cref="RoadRanges"/> across live play time.
    /// </summary>
    internal void SyncClockTo(double worldSeconds)
    {
        if (Travel.IsActive || Clock.Passage is not null) return;
        double delta = worldSeconds - Clock.Now;
        if (!(delta > 1e-9) || !double.IsFinite(delta)) return;
        Journeys.Step(delta, Clock.Pace);
        Clock.Step(delta);
    }

    /// <summary>
    /// Requests a step-down landing onto live ground through <see cref="Crossings"/> (<see cref="Trip.HoldsWorld"/> = true),
    /// running <paramref name="afterLanded"/> once placement completes.
    /// </summary>
    internal string? StepDown(Spot? to = null, string? why = null, Action<Spot>? afterLanded = null)
    {
        onNextSteppedDown = afterLanded;
        string? refused = Travel.StepDown(to, why);
        if (refused is not null)
            onNextSteppedDown = null;
        return refused;
    }

    /// <summary>Accepts the currently open <see cref="RoadMeetings"/> offer and steps down onto live ground.</summary>
    internal string? AcceptMeeting(Spot? to = null, Action<Spot>? afterLanded = null)
    {
        onNextSteppedDown = afterLanded;
        string? refused = Meetings.Meet(to);
        if (refused is not null)
            onNextSteppedDown = null;
        return refused;
    }

    /// <summary>Pumps any in-flight step-down crossing (<see cref="RoadTravel.ContinueLanding"/> + <see cref="Crossings.Step"/>).</summary>
    internal void StepLanding()
    {
        Travel.ContinueLanding();
        Crossings.Step();
    }

    /// <summary>Cancels an in-flight step-down crossing cleanly and clears any pending step-down callback.</summary>
    internal void CancelLanding(string? why = null)
    {
        onNextSteppedDown = null;
        if (Travel.IsSteppingDown)
            Travel.CancelLanding(why ?? "cancelled");
    }

    /// <summary>
    /// Computes <see cref="IRosterRules.GroundAt"/> override while <see cref="RoadTravel"/> is active:
    /// abandoned old ground returns <see cref="Ground.Elsewhere"/>; only the step-down landing destination
    /// becomes <see cref="Ground.Loading"/> and <see cref="Ground.Ready"/> (<c>docs/travel.md</c>).
    /// Returns null when on foot so <c>GameActors</c> uses its normal walking rule.
    /// </summary>
    internal Ground? ResolveGroundOverride(in Spot spot)
    {
        if (!Travel.IsActive) return null;
        if (activeLanding is not { } landing || !string.Equals(spot.Place, landing.Target.Place, StringComparison.Ordinal))
            return Ground.Elsewhere;
        float dx = spot.Feet.X - landing.Target.Feet.X;
        float dz = spot.Feet.Z - landing.Target.Feet.Z;
        if ((dx * dx) + (dz * dz) > LandingReadyRadiusMetres * LandingReadyRadiusMetres)
            return Ground.Elsewhere;
        return landing.Ready ? Ground.Ready : Ground.Loading;
    }

    /// <summary>
    /// Computes <see cref="IRosterRules.Room"/> for non-player <see cref="Journeys"/> actors (used by
    /// <see cref="Journeys.CouldCome"/> and <see cref="ICrossingRules.AlsoFits"/> before anyone moves).
    /// Non-journey actors (wildlife, townsfolk, separate-space debug room actors) are returned untouched at <paramref name="near"/>.
    /// </summary>
    internal Spot? ResolveJourneyRoom(ActorId who, in Spot near, BodySize body)
    {
        if (who == player || !string.Equals(near.Place, place, StringComparison.Ordinal))
            return near;
        bool onJourney = false;
        IReadOnlyList<Journey> active = Journeys.All;
        for (int i = 0; i < active.Count; i++)
        {
            if (active[i].People.Contains(who))
            {
                onJourney = true;
                break;
            }
        }
        if (!onJourney) return near;

        if (pendingPlayerLandingSpot is Spot playerSpot
            && string.Equals(playerSpot.Place, near.Place, StringComparison.Ordinal))
        {
            float dx = near.Feet.X - playerSpot.Feet.X;
            float dz = near.Feet.Z - playerSpot.Feet.Z;
            float minGap = Math.Max(DefaultDriverClearanceMetres, body.Radius + 0.35f);
            if ((dx * dx) + (dz * dz) < minGap * minGap)
                return null;
        }
        if (hooks.FindJourneyRoom is not null)
            return hooks.FindJourneyRoom(who, near, body);
        return near;
    }

    /// <summary>Builds a complete atomic <see cref="RoadTravelSaveSnapshot"/> for <see cref="World.SaveManifest.TravelRoads"/>.</summary>
    internal RoadTravelSaveSnapshot SaveSnapshot()
    {
        WorldsTravelState? travelState = Travel.Read();
        IReadOnlyList<JourneyState> journeyStates = Journeys.Read();
        IReadOnlyList<RangePairState> rangeStates = Ranges.Read();
        // When invoked inside ITravelRules.SteppedDown, RoadTravel has already ended the trip (travelState == null)
        // just before RoadMeetings.HandleSteppedDown clears its offer on the next line.
        MeetingOffer? meeting = travelState is null ? null : Meetings.Read();

        // Collect every road referenced by active travel, its multi-leg route, or any active journey.
        HashSet<string> neededRoadNames = new(StringComparer.Ordinal);
        if (travelState is not null)
        {
            neededRoadNames.Add(travelState.Road);
            if (travelState.Legs is not null)
            {
                foreach (RouteLegState leg in travelState.Legs)
                    neededRoadNames.Add(leg.Road);
            }
        }
        foreach (JourneyState j in journeyStates)
            neededRoadNames.Add(j.Road);

        List<SavedRoadDefinition> savedRoads = [];
        foreach (string roadName in neededRoadNames.OrderBy(n => n, StringComparer.Ordinal))
        {
            if (roadsByName.TryGetValue(roadName, out Road? road))
            {
                RoadProfile profile = profiles.TryGetValue(roadName, out RoadProfile? p)
                    ? p
                    : new RoadProfile(roadName, LegMode.Walk, false, false, false,
                        [new RoadSegmentPace(0d, road.Length, TravelConditionModel.OpenGroundSpeedMetresPerSecond, LegMode.Walk)]);
                savedRoads.Add(SavedRoadDefinition.FromRoad(road, profile));
            }
        }

        // Persist committedFatigue so mid-slice uncommitted fatigue is recomputed cleanly from TravelState on reload without double-charging.
        return new RoadTravelSaveSnapshot(
            Clock: Clock.Read(),
            Travel: travelState,
            Ranges: rangeStates,
            Meeting: meeting,
            Journeys: journeyStates,
            Roads: savedRoads,
            KnownClosedGates: [.. Knowledge.KnownClosedGates.OrderBy(g => g, StringComparer.Ordinal)],
            Fatigue: committedFatigue,
            Afloat: Afloat,
            SledWithParty: sledWithParty,
            WalkLoadMultiplier: walkLoadMultiplier,
            RefinedLegs: refinedLegs);
    }

    /// <summary>
    /// Restores a saved <see cref="RoadTravelSaveSnapshot"/> in the documented <c>docs/travel.md</c> order:
    /// roads &amp; knowledge -> journeys -> travel -> ranges -> meetings, without firing duplicate costs or arrivals.
    /// </summary>
    internal void RestoreSnapshot(RoadTravelSaveSnapshot saved)
    {
        ArgumentNullException.ThrowIfNull(saved);

        roadsByName.Clear();
        profiles.Clear();
        foreach (SavedRoadDefinition def in saved.Roads)
        {
            Road road = def.ToRoad();
            roadsByName[road.Name] = road;
            profiles[road.Name] = def.Profile;
        }

        Knowledge.Restore(saved.KnownClosedGates);
        committedFatigue = Math.Clamp(saved.Fatigue, 0d, PartyTravel.MaximumFatigue);
        afloat = saved.Afloat;
        sledWithParty = saved.SledWithParty;
        walkLoadMultiplier = Math.Max(1d, saved.WalkLoadMultiplier);
        refinedLegs = saved.RefinedLegs;

        Road ResolveRoad(string name) => roadsByName.TryGetValue(name, out Road? road)
            ? road
            : throw new InvalidOperationException($"Saved road '{name}' is missing from RoadTravelSaveSnapshot.");

        if (saved.Journeys.Count > 0)
            Journeys.Restore(saved.Journeys, ResolveRoad);

        Travel.Restore(saved.Travel, ResolveRoad);
        committedTravelFatigueApplied = saved.Travel?.Costs is { Count: > 0 } savedCosts
            ? SumCost(savedCosts, TravelConditionModel.FatigueCostKind)
            : 0d;

        Ranges.Restore(saved.Ranges);
        Meetings.Restore(saved.Meeting);

        if (!Travel.IsActive && Journeys.All.Count > 0)
            Journeys.Step(0);
    }

    /// <summary>Creates an <see cref="Inspector"/> whose <see cref="Inspector.Where"/> resolves to <see cref="RoadTravel.Where()"/> while active.</summary>
    internal Inspector CreateInspector(Func<ActorId, string> nameOf, Func<double, string>? clockFormat = null) =>
        new(roster, ledger, nameOf, clockFormat ?? (s => WorldClock.Describe(WorldClock.Advance(new WorldTime(0, 0), Math.Max(0d, s)))),
            () => player, [this, Journeys, Travel, Meetings])
        {
            Where = who => who == player && Travel.IsActive ? Travel.Where() : null,
        };

    /// <summary>Rebuilds a <see cref="TravelRoute"/> view of the remaining active <see cref="RoadTravel"/> legs after reload (#13196).</summary>
    internal TravelRoute? RebuildPartyRoute()
    {
        if (!Travel.IsActive || Travel.Legs.Count == 0) return null;
        List<Vector2> pts = [];
        List<double> hours = [];
        List<LegMode> modes = [];

        for (int i = Travel.LegIndex; i < Travel.Legs.Count; i++)
        {
            RouteLeg leg = Travel.Legs[i];
            Road road = leg.Road;
            double startM = i == Travel.LegIndex ? Travel.At(Clock.Now) : leg.FromMetres;
            double endM = leg.ToMetres;
            if (Math.Abs(endM - startM) <= 1e-4) continue;
            RoadProfile? profile = profiles.GetValueOrDefault(road.Name);

            Spot aSpot = road.At(startM, leg.Direction);
            Spot bSpot = road.At(endM, leg.Direction);
            Vector2 a = new(aSpot.Feet.X, aSpot.Feet.Z);
            Vector2 b = new(bSpot.Feet.X, bSpot.Feet.Z);
            if (pts.Count == 0) pts.Add(a);
            else if (Vector2.Distance(pts[^1], a) > 0.1f)
            {
                double gap = Vector2.Distance(pts[^1], a);
                pts.Add(a);
                hours.Add(gap / TravelCostModel.MetresPerHour);
                modes.Add(profile?.PrimaryMode ?? LegMode.Walk);
            }

            pts.Add(b);
            double dist = Math.Abs(endM - startM);
            double speed = profile is { Segments.Count: > 0 }
                ? profile.Segments[profile.SegmentIndexAt(startM, leg.Direction)].BaseSpeedMetresPerSecond
                : TravelConditionModel.OpenGroundSpeedMetresPerSecond;
            hours.Add((dist / Math.Max(speed, TravelConditionModel.MinimumSpeedMetresPerSecond)) * TravelConditionModel.GameHoursPerWorldSecond);
            modes.Add(profile?.PrimaryMode ?? LegMode.Walk);
        }

        if (pts.Count < 2 || hours.Count == 0) return null;
        return new TravelRoute(Travel.Destination ?? "destination", [.. pts], [.. hours], refinedLegs, [.. modes]);
    }

    /// <summary>Explains active road travel and meeting state for the developer inspector.</summary>
    public void Explain(Inspected of)
    {
        ArgumentNullException.ThrowIfNull(of);
        if (of.Who != player) return;
        if (Travel.WhyNotGo() is string refusal)
            of.Add(About.Why, $"cannot go: {refusal}");
        if (Travel.IsActive)
            of.Add(About.Why, string.Create(CultureInfo.InvariantCulture, $"mode={CurrentMode.ToString().ToLowerInvariant()}, fatigue={Fatigue:F2}, load={walkLoadMultiplier:F2}x"));
    }

    /// <summary>Concise diagnostic readout for <c>craft.travel.readout</c>.</summary>
    internal string Readout()
    {
        string phase = Travel.IsActive ? Travel.Phase.ToString().ToLowerInvariant() : "on-foot";
        string meeting = Meetings.Phase == MeetingPhase.None
            ? "none"
            : $"{Meetings.Phase.ToString().ToLowerInvariant()}:{Meetings.Offer?.OtherId ?? "?"}{(Meetings.Offer?.Forced == true ? "(forced)" : "")}";
        string refusal = Travel.WhyNotGo() ?? "none";
        return string.Create(CultureInfo.InvariantCulture,
            $"roadPhase={phase} roadLegs={Travel.Legs.Count} legIdx={Travel.LegIndex} roadDist={Travel.Distance:F0}m roadFatigue={Travel.CostOf(TravelConditionModel.FatigueCostKind):F2} meeting={meeting} watches={Ranges.Watches.Count} journeys={Journeys.All.Count} refusal={refusal}");
    }

    // --- ITimeRules ---

    string? ITimeRules.HeldBy => Play.HeldBy;

    // --- ITravelRules ---

    string? ITravelRules.RefusesToGo(bool settingOut) => settingOut
        ? hooks.RefusesSettingOut?.Invoke()
        : Meetings.WhyNotGo ?? hooks.RefusesGoingOn?.Invoke();

    bool ITravelRules.MayPass(RoadCourse course, Gate gate, double moment)
    {
        if (hooks.IsGateActuallyOpen is not null)
            return hooks.IsGateActuallyOpen(course, gate, moment);
        return gateOpenState.GetValueOrDefault(gate.Name, true);
    }

    void ITravelRules.LeftScene(RoadCourse course)
    {
        foreach (ActorId who in roster.Here.ToArray())
        {
            if (who != player) roster.Leave(who);
        }
        roster.Step(roster.Now);
        hooks.OnLeftScene?.Invoke(course);
    }

    void ITravelRules.Blocked(RoadCourse course, Gate gate, double moment)
    {
        Knowledge.MarkGateClosed(gate.Name, $"{gate.Name} is closed.");
        hooks.OnBlocked?.Invoke(course, gate, moment);
    }

    void ITravelRules.Arrived(RoadCourse course, double moment) => hooks.OnArrived?.Invoke(course, moment);

    TravelCondition? ITravelRules.ActualConditionAt(Road road, RoadDirection direction, double along, double moment)
    {
        if (!profiles.TryGetValue(road.Name, out RoadProfile? profile))
            return null;
        return TravelConditionModel.Evaluate(
            road,
            profile,
            direction,
            along,
            moment,
            walkLoadMultiplier,
            Exhausted,
            fatigueNow: Fatigue,
            hooks.ActualWeatherMultiplier,
            hooks.ActualWeatherSupplyUse,
            hooks.HungerPerWorldSecond?.Invoke() ?? 0d,
            weatherHorizonSeconds,
            allowNightMultiplier);
    }

    IReadOnlyList<TravelCost>? ITravelRules.ActualEntryCosts(RouteLeg leg, double moment)
    {
        if (!profiles.TryGetValue(leg.Road.Name, out RoadProfile? profile) || !(profile.LaunchEntryHours > 0d))
            return null;
        return [new TravelCost(TravelConditionModel.HandlingCostKind, profile.LaunchEntryHours)];
    }

    TravelCondition? ITravelRules.ActualWaitingConditionAt(RoadCourse course, double moment)
    {
        double hunger = hooks.HungerPerWorldSecond?.Invoke() ?? 0d;
        IReadOnlyList<TravelCostRate>? rates = hunger > 0d
            ? [new TravelCostRate(TravelConditionModel.SatietyCostKind, perMetre: 0d, perTime: hunger)]
            : null;
        double? until = allowNightMultiplier ? TravelConditionModel.NextNightBoundaryAfter(moment) : null;
        return new TravelCondition(Math.Max(course.Speed, TravelConditionModel.MinimumSpeedMetresPerSecond), rates, until, null, "waiting");
    }

    void ITravelRules.CostsIncurred(IReadOnlyList<TravelCost> added, double moment)
    {
        for (int i = 0; i < added.Count; i++)
        {
            TravelCost item = added[i];
            int idx = costsReported.FindIndex(one => string.Equals(one.Kind, item.Kind, StringComparison.Ordinal));
            if (idx >= 0) costsReported[idx] = new TravelCost(item.Kind, costsReported[idx].Amount + item.Amount);
            else costsReported.Add(item);

            if (string.Equals(item.Kind, TravelConditionModel.FatigueCostKind, StringComparison.Ordinal))
            {
                committedTravelFatigueApplied += item.Amount;
                committedFatigue = Math.Clamp(committedFatigue + item.Amount, 0d, PartyTravel.MaximumFatigue);
            }
        }
    }

    void ITravelRules.ChangedLeg(RouteLeg completed, RouteLeg next, double moment)
    {
        afloat = profiles.TryGetValue(next.Road.Name, out RoadProfile? p) && p.PrimaryMode != LegMode.Walk;
        legTransitions.Add($"{completed.Road.Name}->{next.Road.Name}@{moment:F3}");
        hooks.OnChangedLeg?.Invoke(completed, next, moment);
    }

    void ITravelRules.ConditionChanged(RoadCourse course, TravelCondition condition, double moment)
    {
        // Hook point for condition change telemetry; RoadTravel handles all timing and speed transitions.
    }

    void ITravelRules.SteppedDown(in Spot landed)
    {
        activeLanding = null;
        Journeys.Step(0);
        roster.Step(Clock.Now);
        hooks.OnSteppedDown?.Invoke(landed);
        Action<Spot>? callback = onNextSteppedDown;
        onNextSteppedDown = null;
        callback?.Invoke(landed);
    }

    void ITravelRules.LandingFailed(in TripEnd end)
    {
        activeLanding = null;
        onNextSteppedDown = null;
        hooks.OnLandingFailed?.Invoke(end);
    }

    // --- IRangeRules ---

    bool IRangeRules.MayMeet(RangeWatch watch, double moment, in Spot first, in Spot second) =>
        hooks.MayMeet is null || hooks.MayMeet(watch, moment, first, second);

    void IRangeRules.Entered(RangeEvent entered)
    {
        rangeHistory.Add(entered);
        hooks.OnRangeEvent?.Invoke(entered);
        Meetings.ContactEntered(entered);
    }

    void IRangeRules.Exited(RangeEvent exited)
    {
        rangeHistory.Add(exited);
        hooks.OnRangeEvent?.Invoke(exited);
        Meetings.ContactExited(exited);
    }

    // --- IMeetingRules ---

    MeetingDecision IMeetingRules.OnContact(RangeEvent entered)
    {
        if (hooks.DecideContact is not null)
            return hooks.DecideContact(entered);
        if (!string.Equals(entered.Kind, "contact", StringComparison.Ordinal))
            return MeetingDecision.Pass;
        string other = entered.First.Actor == player ? entered.Second.Id : entered.First.Id;
        return MeetingDecision.Offer($"You meet {other} on the way.");
    }

    void IMeetingRules.Offered(MeetingOffer offer) => hooks.OnMeetingOffered?.Invoke(offer);

    void IMeetingRules.Passed(MeetingOffer offer) => hooks.OnMeetingPassed?.Invoke(offer);

    void IMeetingRules.Met(MeetingOffer offer, in Spot landed) => hooks.OnMeetingMet?.Invoke(offer, landed);

    void IMeetingRules.LandingFailed(MeetingOffer offer, in TripEnd end) => hooks.OnLandingFailed?.Invoke(end);

    // --- ICrossingRules ---

    string? ICrossingRules.Refuses(Trip trip)
    {
        if (ledger.FateOf(player) == Fate.Down) return "You are down.";
        if (trip.To is Spot to && hooks.BoundRefusal?.Invoke(new Vector2(to.Feet.X, to.Feet.Z)) is string boundRefusal)
            return boundRefusal;
        return null;
    }

    IGetsReady ICrossingRules.MakeReady(Trip trip)
    {
        Spot target = trip.To ?? Travel.Where();
        bool readyNow = hooks.ArrivalReady is null || hooks.ArrivalReady(target.Feet.X, target.Feet.Z);
        LandingPreparation prep = new() { Target = target, Ready = readyNow };
        activeLanding = prep;
        return new GroundLandingReady(this, prep);
    }

    Spot? ICrossingRules.Room(in Traveller who, in Spot near, IReadOnlyList<Arrival> taken)
    {
        Spot? candidate = hooks.FindLandingRoom is not null
            ? hooks.FindLandingRoom(who, near, taken)
            : near with { Feet = near.Feet with { Y = hooks.HeightAt is null ? near.Feet.Y : (float)hooks.HeightAt(near.Feet.X, near.Feet.Z) } };
        if (candidate is not Spot spot)
            return null;
        if (who.Who == player && Meetings.IsLanding && !Meetings.IsOnApproachSide(spot))
            return null;
        return spot;
    }

    ActorId? ICrossingRules.AlsoFits(Trip trip, IReadOnlyList<Arrival> taken)
    {
        pendingPlayerLandingSpot = taken.Count > 0 ? taken[0].At : null;
        try
        {
            return Meetings.AlsoFits(trip);
        }
        finally
        {
            pendingPlayerLandingSpot = null;
        }
    }

    // --- IJourneyRules ---

    bool IJourneyRules.MayPass(Journey journey, Gate gate, double moment)
    {
        if (hooks.JourneyMayPass is not null)
            return hooks.JourneyMayPass(journey, gate, moment);
        return gateOpenState.GetValueOrDefault(gate.Name, true);
    }

    Rolled IJourneyRules.Roll(Journey journey, double from, double to)
    {
        Spot at = journey.SpotAt(to);
        if (journey.People.Count > 0 && roster.PresenceOf(journey.People[0]) == Presence.Awake)
            roster.Walk(journey.People[0], at.Feet, at.Yaw);
        return Rolled.There;
    }

    bool IJourneyRules.StaysInTheWay(Journey journey, string what) => false;

    IReadOnlyList<Vector3>? IJourneyRules.WayBack(Journey journey, Vector3 from, Vector3 to) => [];

    Takeover? IJourneyRules.TakesOver(Journey journey, double moment) =>
        journey.People.Count > 0 ? new Takeover(journey.People[0], 0d) : null;

    void IJourneyRules.Came(Journey journey) => hooks.OnJourneyCame?.Invoke(journey);

    void IJourneyRules.Went(Journey journey) => hooks.OnJourneyWent?.Invoke(journey);

    void IJourneyRules.Arrived(Journey journey, double moment) => hooks.OnJourneyArrived?.Invoke(journey, moment);

    void IJourneyRules.Ended(Journey journey, in Spot stands, double moment) { }

    private sealed class GroundLandingReady(ExpeditionRoads owner, LandingPreparation prep) : IGetsReady
    {
        public Readiness Look()
        {
            if (!ReferenceEquals(owner.activeLanding, prep))
                return Readiness.Never("Replaced.");
            if (!prep.Ready && (owner.hooks.ArrivalReady is null || owner.hooks.ArrivalReady(prep.Target.Feet.X, prep.Target.Feet.Z)))
                prep.Ready = true;
            return prep.Ready ? Readiness.Ready : Readiness.NotYet;
        }

        public void Arrived()
        {
            if (ReferenceEquals(owner.activeLanding, prep))
                owner.activeLanding = null;
        }

        public void LetGo()
        {
            if (ReferenceEquals(owner.activeLanding, prep))
                owner.activeLanding = null;
        }
    }

    private static double SumCost(IReadOnlyList<TravelCost> costs, string kind)
    {
        double total = 0d;
        for (int i = 0; i < costs.Count; i++)
            if (string.Equals(costs[i].Kind, kind, StringComparison.Ordinal))
                total += costs[i].Amount;
        return total;
    }
}
