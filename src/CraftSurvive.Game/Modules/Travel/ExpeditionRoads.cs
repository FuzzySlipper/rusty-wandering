using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Developing;
using RustyWorlds.Noticing;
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

    /// <summary>Called when stepping down places the player onto live ground, with the crossing reason (<c>why</c>).</summary>
    internal Action<Spot, string?>? OnSteppedDown { get; init; }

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

    /// <summary>Live weather visibility multiplier (0..1, e.g. <c>EnvironmentEffects.Sight</c>) at (worldX, worldZ, gameHours) for terrain-gated sightings (#13149, #13245).</summary>
    internal Func<float, float, double, double>? ActualWeatherSight { get; init; }

    /// <summary>Map biome lookup (worldX, worldZ) -> <see cref="MapBiome"/> for cover-gated road sightings (#13149, #13245).</summary>
    internal Func<double, double, MapBiome>? BiomeAt { get; init; }

    /// <summary>Optional <see cref="ISightingRules.Check"/> override for focused sighting, gap/glimpse, stealth, or hidden-party checks.</summary>
    internal Func<SightingWatch, double, Spot, Spot, SightingCheck>? CheckSighting { get; init; }

    /// <summary>Optional <see cref="ISightingRules.By"/> override for gradual <see cref="Taking"/> noticing accumulation.</summary>
    internal Func<SightingWatch, Taking>? SightingTaking { get; init; }

    /// <summary>Optional <see cref="ISightingRules.React"/> override controlling Note / Warn / Interrupt reactions (return null to use default rules).</summary>
    internal Func<SightingEvent, SightingReaction?>? ReactSighting { get; init; }

    /// <summary>Called whenever <see cref="RoadSightings"/> emits an actual sighting, loss of sight, trace discovery, or dispatch event (never on hidden range crossings).</summary>
    internal Action<SightingEvent>? OnSightingEvent { get; init; }

    /// <summary>Called whenever <see cref="ISightingRules.Warned"/> delivers a warning or interruption.</summary>
    internal Action<SightingEvent, string>? OnSightingWarned { get; init; }

    /// <summary>Optional remaining trace strength evaluator for standalone <see cref="Traces"/> stores.</summary>
    internal Func<Trace, double, float>? TraceRemaining { get; init; }

    /// <summary>Called whenever road sightings, traces, or dated dispatches mutate shared <see cref="Knowledge"/> or <see cref="Traces"/>.</summary>
    internal Action? OnKnowledgeOrTraceMutated { get; init; }

    /// <summary>Optional live physical open/closed check for open-ground <see cref="FieldCrossing"/> gates (<see cref="ITravelRules.MayPass"/>).</summary>
    internal Func<RoadCourse, Gate, double, bool>? IsCrossingActuallyOpen { get; init; }

    /// <summary>Called whenever a persistent road obstruction is placed or cleared via <see cref="Journeys.LiesAcross"/> / <see cref="Journeys.TryAgain"/> (#13265).</summary>
    internal Action? OnRoadObstructionChanged { get; init; }
}

/// <summary>
/// Wandering Years' unified <see cref="RustyWorlds.Roads"/> travel owner (#13140, #13141, #13143, #13148, #13149, #13196, #13245):
/// wires <see cref="Clock"/>, <see cref="Atlas"/>, <see cref="Edges"/>, <see cref="Crossings"/>, <see cref="Journeys"/>,
/// <see cref="RoadTravel"/>, <see cref="RoadRanges"/>, <see cref="RoadSightings"/>, <see cref="RoadMeetings"/>, and
/// <see cref="FieldNetwork"/> together over <see cref="Roster"/>, <see cref="Knowledge"/>, and <see cref="Traces"/>
/// while preserving Wandering's boat/river legs, fatigue, sled load, weather/night multipliers, and atomic save/restore.
/// </summary>
internal sealed class ExpeditionRoads : ITravelRules, IRangeRules, IMeetingRules, ISightingRules, ICrossingRules, IJourneyRules, ITimeRules, IExplains, IDisposable
{
    /// <summary>Radius around a step-down landing spot whose ground counts as Loading/Ready during a crossing.</summary>
    internal const float LandingReadyRadiusMetres = 96f;

    /// <summary>Default horizontal separation required between landing player and a met journey driver.</summary>
    internal const float DefaultDriverClearanceMetres = 0.8f;

    /// <summary>Default contact watch distance for meeting road travellers.</summary>
    internal const double DefaultContactRangeMetres = 22d;

    /// <summary>Default hysteresis exit distance for road contact watches.</summary>
    internal const double DefaultContactExitRangeMetres = 36d;

    /// <summary>Suffix appended to temporary reversed road copies generated for returning patrolling journeys (#13245 R13245-2).</summary>
    internal const string PatrolReverseSuffix = SavedRoadDefinition.PatrolReverseSuffix;

    /// <summary>Default sighting watch distance for spotting road travellers ahead.</summary>
    internal const double DefaultSightingRangeMetres = RoadSightingRules.DefaultSightingRangeMetres;

    /// <summary>Default hysteresis exit distance for road sighting watches.</summary>
    internal const double DefaultSightingExitRangeMetres = RoadSightingRules.DefaultSightingExitRangeMetres;

    private readonly ActorId player;
    private readonly Ledger ledger;
    private readonly Roster roster;
    private readonly ExpeditionRoadsHooks hooks;
    private readonly string place;
    private readonly Dictionary<string, Road> roadsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RoadProfile> profiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> gateOpenState = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> crossingOpenState = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SavedRoadObstruction> roadObstructions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SavedRangeWatch> registeredWatches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SavedRangeWatch> travellerByJourney = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SavedSightingWatch> registeredSightingWatches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SavedTraceWatch> registeredTraceWatches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> displayNames = new(StringComparer.Ordinal);
    private readonly List<TravelCost> costsReported = [];
    private readonly List<RangeEvent> rangeHistory = [];
    private readonly List<SightingEvent> sightingHistory = [];
    private readonly List<(SightingEvent Event, string Why)> sightingWarnings = [];
    private readonly List<string> legTransitions = [];

    private LandingPreparation? activeLanding;
    private string? activeLandingWhy;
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
    private bool restingWhileWaiting;
    private bool suppressContactsWhileWaiting;
    private IReadOnlyList<RouteLeg>? boundTravelLegs;
    private double partyRouteOriginAlongLegs;
    private FieldNetwork? fieldNetwork;
    private IOpenGround? openGround;
    private RoadNetwork? permanentNetwork;
    private readonly Dictionary<string, RoadProfile> permanentProfiles = new(StringComparer.Ordinal);
    private bool disposed;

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
        string place = ExpeditionRoadNetwork.DefaultPlace,
        Knowledge? sightingKnowledge = null,
        Traces? roadTraces = null,
        WorldLocations? sharedLocations = null)
    {
        this.player = player;
        this.ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
        this.roster = roster ?? throw new ArgumentNullException(nameof(roster));
        this.hooks = hooks ?? new ExpeditionRoadsHooks();
        this.place = string.IsNullOrWhiteSpace(place) ? ExpeditionRoadNetwork.DefaultPlace : place;

        Knowledge = new TravelKnowledge();
        SightingKnowledge = sightingKnowledge ?? new Knowledge(new DefaultRoadKnowingRules(ResolveDisplayName));
        RoadTraces = roadTraces ?? new Traces(DefaultTraceRemaining);
        Play = new PlayTime();
        if (sharedLocations is not null)
        {
            Atlas = sharedLocations.Atlas;
            Edges = sharedLocations.Edges;
            Crossings = sharedLocations.Crossings;
        }
        else
        {
            Atlas = new Atlas();
            Atlas.Outermost(this.place);
            Edges = new Edges(Atlas, roster);
            Crossings = new Crossings(player, Atlas, roster, Edges, this);
        }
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
            new Due("sightings", () => Sightings?.NextAt, at => Sightings!.SettleAt(at)),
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
        if (sharedLocations is not null)
        {
            sharedLocations.BindTravel(Travel, roadCrossingRules: this);
            Locations = sharedLocations.Authority;
        }
        else
        {
            Locations = new Locations(Atlas, ledger, roster, Crossings, Travel);
        }
        Ranges = new RoadRanges(Clock, this);
        Sightings = new RoadSightings(Clock, SightingKnowledge, this, Travel, RoadTraces);
        Meetings = new RoadMeetings(Travel, Clock, this, Journeys);

        Play.Holds("the way there", () => Travel.HoldsLoading);
        Play.Holds("travelling", () => Travel.HoldsPlay);
    }

    internal PlayTime Play { get; }
    internal Clock Clock { get; }
    internal Atlas Atlas { get; }
    internal Edges Edges { get; }
    internal Crossings Crossings { get; }
    internal Locations Locations { get; }
    internal Journeys Journeys { get; }
    internal RoadTravel Travel { get; }
    internal RoadRanges Ranges { get; }
    internal RoadSightings Sightings { get; }
    internal RoadMeetings Meetings { get; }
    internal TravelKnowledge Knowledge { get; }

    /// <summary>Single shared <see cref="RustyWorlds.Noticing.Knowledge"/> storing every road sighting, track trace, and dated dispatch (#13149, #13245).</summary>
    internal Knowledge SightingKnowledge { get; }

    /// <summary>Shared <see cref="Traces"/> storing road wheel/foot tracks inspected by <see cref="RoadSightings"/> (#13149, #13245).</summary>
    internal Traces RoadTraces { get; }

    /// <summary>Attached open-ground + road planner (<see cref="FieldNetwork"/>), when configured for this world (#13148, #13245).</summary>
    internal FieldNetwork? Field => fieldNetwork;

    /// <summary>Coarse open-ground contract backing <see cref="Field"/>, if attached.</summary>
    internal IOpenGround? OpenGround => openGround;

    /// <summary>Permanent regional/continental <see cref="RoadNetwork"/> joined with <see cref="Field"/>, if attached.</summary>
    internal RoadNetwork? PermanentNetwork => permanentNetwork;

    /// <summary>Whether open-ground <see cref="FieldNetwork"/> routing is attached.</summary>
    internal bool HasFieldNetwork => fieldNetwork is not null;

    /// <summary>Registered <see cref="RoadProfile"/> definitions by road name.</summary>
    internal IReadOnlyDictionary<string, RoadProfile> Profiles => profiles;

    /// <summary>Persistent overland road obstructions currently registered for <see cref="Journeys.LiesAcross"/> (#13265).</summary>
    internal IReadOnlyCollection<SavedRoadObstruction> Obstructions => roadObstructions.Values;

    /// <summary>Strips any <see cref="PatrolReverseSuffix"/> to return the canonical forward road name.</summary>
    internal static string CanonicalRoadName(string roadName) =>
        roadName.EndsWith(PatrolReverseSuffix, StringComparison.Ordinal)
            ? roadName[..^PatrolReverseSuffix.Length]
            : roadName;

    /// <summary>Current immutable <see cref="RoadNetwork"/> built for route previews or active travel, if any.</summary>
    internal RoadNetwork? Network { get; private set; }

    /// <summary>Most recent read-only <see cref="RoutePreview"/> chosen for travel, if any.</summary>
    internal RoutePreview? ActivePreview { get; private set; }

    /// <summary>Cumulative travel costs committed through <see cref="ITravelRules.CostsIncurred"/>.</summary>
    internal IReadOnlyList<TravelCost> ReportedCosts => costsReported;

    /// <summary>Recorded range enter/exit transitions.</summary>
    internal IReadOnlyList<RangeEvent> RangeEvents => rangeHistory;

    /// <summary>Recorded real sighting, loss-of-sight, trace, and dispatch events (never hidden range crossings).</summary>
    internal IReadOnlyList<SightingEvent> SightingEvents => sightingHistory;

    /// <summary>Recorded player/observer warnings emitted by <see cref="ISightingRules.Warned"/>.</summary>
    internal IReadOnlyList<(SightingEvent Event, string Why)> SightingWarnings => sightingWarnings;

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

    /// <summary>Whether the boat currently travels with the party (#13196 R13196-3).</summary>
    internal bool BoatWithParty => hasBoat;

    /// <summary>Looks up registered metadata (hostile flag, display name, patrol loop) for a watched road traveller (#13196 R13196-1).</summary>
    internal bool TryGetTravellerMeta(string otherId, out SavedRangeWatch meta) =>
        travellerByJourney.TryGetValue(otherId, out meta!);

    /// <summary>
    /// Launches a real gameplay road traveller (<see cref="Journeys.SetOut"/>) and registers its live
    /// <see cref="RoadRanges"/> contact (and optional sighting) watches so contacts work in production
    /// and survive save/reload cleanly (#13141, #13143, #13196 R13196-1).
    /// </summary>
    internal Journey LaunchRoadTraveller(
        string name,
        string displayName,
        Road road,
        double speed,
        ActorId driver,
        bool hostile,
        bool patrolLoop = true,
        double contactRange = DefaultContactRangeMetres,
        double? contactExitRange = null,
        double? sightingRange = DefaultSightingRangeMetres,
        double? sightingExitRange = DefaultSightingExitRangeMetres,
        double sightingCheckEvery = RoadSightingRules.DefaultCheckEverySeconds,
        bool watchReverseSighting = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(road);

        displayNames[name] = displayName;
        if (!roadsByName.ContainsKey(road.Name))
        {
            RegisterRoad(road, new RoadProfile(road.Name, LegMode.Walk, false, false, false,
                [new RoadSegmentPace(0d, road.Length, Math.Max(speed, TravelConditionModel.MinimumSpeedMetresPerSecond), LegMode.Walk)]));
        }

        Journey journey = Journeys.SetOut(name, road, speed, driver);
        ApplyRoadObstructionsToJourney(journey);
        double exitContact = contactExitRange ?? Math.Max(contactRange + 8d, DefaultContactExitRangeMetres);
        RegisterJourneyWatch(new SavedRangeWatch(
            WatchId: $"contact:{name}",
            JourneyName: name,
            OtherId: name,
            OtherActor: driver,
            Range: contactRange,
            ExitRange: exitContact,
            Kind: "contact",
            CheckEveryMetres: RangeWatch.DefaultCheckEveryMetres,
            Hostile: hostile,
            DisplayName: displayName,
            PatrolLoop: patrolLoop));

        if (sightingRange is double sRange && sRange > contactRange)
        {
            string sightRangeId = $"sight:{name}";
            double exitSight = sightingExitRange ?? Math.Max(sRange + 12d, DefaultSightingExitRangeMetres);
            RegisterJourneyWatch(new SavedRangeWatch(
                WatchId: sightRangeId,
                JourneyName: name,
                OtherId: name,
                OtherActor: driver,
                Range: sRange,
                ExitRange: exitSight,
                Kind: "sighting",
                CheckEveryMetres: RangeWatch.DefaultCheckEveryMetres,
                Hostile: hostile,
                DisplayName: displayName,
                PatrolLoop: patrolLoop));

            double stride = sightingCheckEvery > 0d && double.IsFinite(sightingCheckEvery)
                ? sightingCheckEvery
                : RoadSightingRules.DefaultCheckEverySeconds;
            RegisterSightingWatch(new SavedSightingWatch(
                WatchId: $"{RoadSightingRules.PlayerHolder}->{name}",
                RangeWatchId: sightRangeId,
                ObserverId: RoadSightingRules.PlayerHolder,
                TargetId: name,
                CheckEvery: stride,
                Matter: name,
                ObserverHolder: RoadSightingRules.PlayerHolder,
                ObserverJourneyName: null,
                TargetJourneyName: name));

            if (watchReverseSighting)
            {
                RegisterSightingWatch(new SavedSightingWatch(
                    WatchId: $"{name}->{RoadSightingRules.PlayerHolder}",
                    RangeWatchId: sightRangeId,
                    ObserverId: name,
                    TargetId: RoadSightingRules.PlayerHolder,
                    CheckEvery: stride,
                    Matter: RoadSightingRules.PlayerHolder,
                    ObserverHolder: name,
                    ObserverJourneyName: name,
                    TargetJourneyName: null));
            }
        }

        return journey;
    }

    private void RegisterJourneyWatch(SavedRangeWatch spec)
    {
        registeredWatches[spec.WatchId] = spec;
        if (!string.IsNullOrWhiteSpace(spec.DisplayName))
            displayNames[spec.OtherId] = spec.DisplayName;
        if (string.Equals(spec.Kind, "contact", StringComparison.Ordinal) || !travellerByJourney.ContainsKey(spec.JourneyName))
            travellerByJourney[spec.JourneyName] = spec;

        if (Ranges.Watches.Any(w => string.Equals(w.Id, spec.WatchId, StringComparison.Ordinal)))
            return;

        RoadSubject playerSub = RoadSubject.Of(RoadSightingRules.PlayerHolder, Travel, player);
        RoadSubject otherSub = RoadSubject.Of(spec.OtherId, Journeys, spec.JourneyName, spec.OtherActor);
        Ranges.Watch(new RangeWatch(spec.WatchId, playerSub, otherSub, spec.Range, spec.Kind, spec.ExitRange, spec.CheckEveryMetres));
    }

    /// <summary>Registers and persists a directed <see cref="SightingWatch"/> over an existing geometric <see cref="RangeWatch"/> (#13149, #13245).</summary>
    internal void RegisterSightingWatch(SavedSightingWatch spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        registeredSightingWatches[spec.WatchId] = spec;
        if (Sightings.Watches.Any(w => string.Equals(w.Id, spec.WatchId, StringComparison.Ordinal)))
            return;

        RoadSubject? observer = ResolveSubject(spec.ObserverId, spec.ObserverJourneyName, standing: null);
        RoadSubject? target = ResolveSubject(spec.TargetId, spec.TargetJourneyName, spec.StandingTarget);
        if (observer is null || target is null) return;

        Sightings.Watch(new SightingWatch(
            spec.WatchId,
            spec.RangeWatchId,
            observer,
            target,
            spec.CheckEvery,
            spec.Matter,
            spec.ObserverHolder));
    }

    /// <summary>Leaves a truthful road track trace in <see cref="RoadTraces"/> (recording when and heading, never live position, #13149, #13245).</summary>
    internal Trace LeaveRoadTrack(string matter, Spot where, double? at = null, string? what = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(matter);
        Trace trace = RoadTraces.Leaves(what ?? RoadSightingRules.TraceTracksKind, at ?? Clock.Now, where, on: matter);
        hooks.OnKnowledgeOrTraceMutated?.Invoke();
        return trace;
    }

    /// <summary>Registers a <see cref="TraceWatch"/> (and its standing geometric <see cref="RangeWatch"/>) to inspect <see cref="RoadTraces"/> at arrival without polling (#13149, #13245).</summary>
    internal void WatchRoadTracks(
        string watchId,
        Spot traceSpot,
        double withinMetres = RoadSightingRules.DefaultTraceRangeMetres,
        double? exitRange = null,
        string observerHolder = RoadSightingRules.PlayerHolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(watchId);
        double within = Math.Max(1d, withinMetres);
        double range = within > RoadSightingRules.TraceTriggerInsetMetres * 4d
            ? within - RoadSightingRules.TraceTriggerInsetMetres
            : within * 0.95d;
        double exit = Math.Max(within, exitRange ?? Math.Max(within + 4d, RoadSightingRules.DefaultTraceExitRangeMetres));
        SavedTraceWatch spec = new(
            WatchId: watchId,
            RangeWatchId: $"trace-range:{watchId}",
            ObserverId: RoadSightingRules.PlayerHolder,
            WithinMetres: within,
            ObserverHolder: observerHolder,
            TraceSpot: traceSpot,
            Range: range,
            ExitRange: exit);
        RegisterTraceWatch(spec);
    }

    private void RegisterTraceWatch(SavedTraceWatch spec)
    {
        registeredTraceWatches[spec.WatchId] = spec;
        RoadSubject playerSub = RoadSubject.Of(spec.ObserverId, Travel, player);
        if (!Ranges.Watches.Any(w => string.Equals(w.Id, spec.RangeWatchId, StringComparison.Ordinal)))
        {
            RoadSubject spotSub = RoadSubject.Standing($"trace-spot:{spec.WatchId}", spec.TraceSpot);
            Ranges.Watch(new RangeWatch(spec.RangeWatchId, playerSub, spotSub, spec.Range, kind: "trace", exitRange: spec.ExitRange));
        }
        if (!Sightings.TraceWatches.Any(w => string.Equals(w.Id, spec.WatchId, StringComparison.Ordinal)))
        {
            Sightings.WatchTraces(new TraceWatch(spec.WatchId, spec.RangeWatchId, playerSub, spec.WithinMetres, spec.ObserverHolder));
        }
    }

    /// <summary>Inspects remaining traces near the player's current authoritative spot (<see cref="RoadTravel.Where()"/>).</summary>
    internal IReadOnlyList<SightingEvent> CheckTracesHere(
        double withinMetres = RoadSightingRules.DefaultTraceRangeMetres,
        string observerHolder = RoadSightingRules.PlayerHolder)
    {
        IReadOnlyList<SightingEvent> found = Sightings.CheckTraces(observerHolder, Travel.Where(), withinMetres, RoadTraces, Clock.Now);
        if (found.Count > 0) hooks.OnKnowledgeOrTraceMutated?.Invoke();
        return found;
    }

    /// <summary>
    /// Records a truthful past scout observation at <paramref name="observedAt"/> and delivers it as a dated dispatch via
    /// <see cref="RoadSightings.ReceiveReport"/> at <paramref name="deliveredAt"/> without revealing where a moving party is now (#13149, #13245).
    /// </summary>
    internal SightingEvent? DeliverDatedDispatch(
        string recipient,
        string matter,
        Spot observedSpot,
        double observedAt,
        double? deliveredAt = null,
        string source = RoadSightingRules.ScoutSource,
        string via = RoadSightingRules.DispatchHolder,
        How how = How.Read,
        Sure sourceSure = Sure.Certain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipient);
        ArgumentException.ThrowIfNullOrWhiteSpace(matter);
        double deliverMoment = deliveredAt ?? Clock.Now;

        Account scoutAccount = SightingKnowledge.Learns(source, new Account(matter, RoadSightingRules.DispatchWhat)
        {
            At = observedAt,
            Where = observedSpot,
            Within = 0f,
            Sure = sourceSure,
        }, How.Saw, observedAt).Account;

        Account relayed = scoutAccount;
        if (!string.Equals(via, source, StringComparison.Ordinal)
            && SightingKnowledge.Hears(via, source, scoutAccount, How.Told, observedAt) is Learned posted)
        {
            relayed = posted.Account;
        }

        SightingEvent? ev = Sightings.ReceiveReport(recipient, via, relayed, how, deliverMoment);
        hooks.OnKnowledgeOrTraceMutated?.Invoke();
        return ev;
    }

    /// <summary>Delivers an existing <see cref="Account"/> secondhand via <see cref="RoadSightings.ReceiveReport"/>.</summary>
    internal SightingEvent? ReceiveReport(string observer, string from, Account account, How how, double? moment = null)
    {
        SightingEvent? ev = Sightings.ReceiveReport(observer, from, account, how, moment ?? Clock.Now);
        if (ev is not null) hooks.OnKnowledgeOrTraceMutated?.Invoke();
        return ev;
    }

    /// <summary>
    /// Formats what the player knows about <paramref name="matter"/> strictly from <see cref="Knowledge"/> / <see cref="RoadSightings"/> —
    /// NEVER reads live hidden journey coordinates or metres (#13149, #13245).
    /// </summary>
    internal string PlayerSightingLine(string matter, double? at = null)
    {
        double now = at ?? Clock.Now;
        SightingSummary summary = Sightings.Best(RoadSightingRules.PlayerHolder, matter, now);
        string label = ResolveDisplayName(matter);
        return summary.Goes is { } best
            ? RoadSightingRules.FormatPlayerLine(best, label, now)
            : $"No word of {label}.";
    }

    /// <summary>
    /// Summarizes everything the player currently knows about road travellers strictly from <see cref="RoadSightings.KnownBy"/> —
    /// hidden parties in sighting range leave this output completely unchanged (#13149, #13245).
    /// </summary>
    internal string PlayerSightingsSummary(double? at = null)
    {
        double now = at ?? Clock.Now;
        IReadOnlyList<SightingRecord> known = Sightings.KnownBy(RoadSightingRules.PlayerHolder, now);
        if (known.Count == 0) return "No road sightings.";

        HashSet<string> matters = new(StringComparer.Ordinal);
        List<string> lines = [];
        foreach (SightingRecord rec in known.OrderBy(r => r.Matter, StringComparer.Ordinal))
        {
            if (!matters.Add(rec.Matter)) continue;
            SightingSummary summary = Sightings.Best(RoadSightingRules.PlayerHolder, rec.Matter, now);
            if (summary.Goes is { } best)
                lines.Add(RoadSightingRules.FormatPlayerLine(best, ResolveDisplayName(rec.Matter), now));
        }
        return lines.Count == 0 ? "No road sightings." : string.Join(" | ", lines);
    }

    internal string ResolveDisplayName(string id)
    {
        if (string.IsNullOrEmpty(id)) return "traveller";
        if (string.Equals(id, RoadSightingRules.PlayerHolder, StringComparison.Ordinal)) return "the player";
        if (displayNames.TryGetValue(id, out string? name)) return name;
        if (travellerByJourney.TryGetValue(id, out SavedRangeWatch? meta) && !string.IsNullOrWhiteSpace(meta.DisplayName))
            return meta.DisplayName;
        return id;
    }

    private RoadSubject? ResolveSubject(string id, string? journeyName, Spot? standing)
    {
        if (string.Equals(id, RoadSightingRules.PlayerHolder, StringComparison.Ordinal))
            return RoadSubject.Of(RoadSightingRules.PlayerHolder, Travel, player);
        if (!string.IsNullOrWhiteSpace(journeyName))
        {
            ActorId? actor = Journeys.TryGet(journeyName, out Journey? j) && j.People.Count > 0
                ? j.People[0]
                : travellerByJourney.TryGetValue(journeyName, out SavedRangeWatch? meta) ? meta.OtherActor : null;
            return RoadSubject.Of(id, Journeys, journeyName, actor);
        }
        if (standing is Spot spot)
            return RoadSubject.Standing(id, spot);
        return null;
    }

    private float DefaultTraceRemaining(Trace trace, double now)
    {
        if (hooks.TraceRemaining is not null)
            return hooks.TraceRemaining(trace, now);
        double age = now - trace.At;
        if (age < 0d) return 1f;
        if (age >= RoadSightingRules.DefaultTraceLifetimeSeconds) return 0f;
        return Math.Clamp((float)(1d - (age / RoadSightingRules.DefaultTraceLifetimeSeconds)), 0f, 1f);
    }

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

    /// <summary>
    /// Applies a rest/camp fatigue recovery (matching <see cref="PartyTravel.Rest"/>) and advances the road clock
    /// through the actual rest interval without moving the player or incurring duplicate travel charges (#13196 R13196-4).
    /// </summary>
    internal void Rest(double hours, double? targetClockSeconds = null)
    {
        bool full = hours >= PartyTravel.FullRestHours;
        double next = full ? 0d : Math.Max(0d, Fatigue - (hours * PartyTravel.RecoveryPerHour));
        SetFatigue(next);

        double restSeconds = targetClockSeconds is double target && double.IsFinite(target) && target > Clock.Now
            ? target - Clock.Now
            : hours * TravelConditionModel.WorldSecondsPerGameHour;
        if (!(restSeconds > 1e-9) || !double.IsFinite(restSeconds)) return;

        if (Travel.IsActive)
            _ = AdvanceWhileStationary(restSeconds, suppressCosts: true, suppressContacts: true);
        else
            SyncClockTo(Clock.Now + restSeconds);
    }

    /// <summary>
    /// Advances an active road trip's clock in place by <paramref name="seconds"/> through <see cref="RoadTravel.Wait"/>
    /// without moving the player, optionally suppressing duplicate travel cost rates and passing contacts during camp (#13196 R13196-4).
    /// Returns the actual world seconds elapsed on <see cref="Clock"/> (less than <paramref name="seconds"/> if a contact interrupted the wait).
    /// </summary>
    internal double AdvanceWhileStationary(double seconds, bool suppressCosts, bool suppressContacts)
    {
        if (!(seconds > 1e-9) || !double.IsFinite(seconds)) return 0d;
        if (!Travel.IsActive || Travel.IsSteppingDown || Meetings.WhyNotGo is not null) return 0d;

        if (Travel.Phase == TravelPhase.Moving)
            Travel.Halt("Camp");

        double startNow = Clock.Now;
        double targetNow = startNow + seconds;
        bool prevResting = restingWhileWaiting;
        bool prevSuppress = suppressContactsWhileWaiting;
        restingWhileWaiting = suppressCosts;
        suppressContactsWhileWaiting = suppressContacts;
        try
        {
            if (Travel.Wait(seconds) is not null) return Math.Max(0d, Clock.Now - startNow);
            for (int guard = 0; guard < 256 && Travel.Phase == TravelPhase.Waiting && Clock.Now < targetNow - 1e-6; guard++)
            {
                double remaining = targetNow - Clock.Now;
                TravelStep step = Travel.Advance(remaining);
                if (step.Outcome == Passing.Held || step.Elapsed <= 1e-9)
                    break;
            }
        }
        finally
        {
            restingWhileWaiting = prevResting;
            suppressContactsWhileWaiting = prevSuppress;
        }
        return Math.Max(0d, Clock.Now - startNow);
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

    /// <summary>
    /// Attaches an open-ground <see cref="FieldNetwork"/> backed by Rusty Engine's <see cref="ISpatialService"/> over
    /// <paramref name="ground"/> and optional permanent <paramref name="permanentRoads"/> (#13148, #13245).
    /// </summary>
    internal void AttachFieldNetwork(
        ISpatialService spatial,
        IOpenGround ground,
        RoadNetwork? permanentRoads = null,
        IReadOnlyDictionary<string, RoadProfile>? permanentProfiles = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(spatial);
        ArgumentNullException.ThrowIfNull(ground);

        fieldNetwork?.Dispose();
        openGround = ground;
        permanentNetwork = permanentRoads;
        this.permanentProfiles.Clear();
        if (permanentRoads is not null)
        {
            Network ??= permanentRoads;
            foreach (Road road in permanentRoads.Roads)
            {
                if (road.Name.EndsWith(PatrolReverseSuffix, StringComparison.Ordinal))
                    throw new ArgumentException($"Permanent road network cannot contain patrol reversal '{road.Name}'.", nameof(permanentRoads));
                roadsByName[road.Name] = road;
                if (permanentProfiles is not null && permanentProfiles.TryGetValue(road.Name, out RoadProfile? supplied))
                {
                    this.permanentProfiles[road.Name] = supplied;
                    profiles[road.Name] = supplied;
                }
                else if (profiles.TryGetValue(road.Name, out RoadProfile? existing))
                {
                    this.permanentProfiles[road.Name] = existing;
                }
            }
        }
        if (permanentProfiles is not null)
        {
            foreach ((string name, RoadProfile profile) in permanentProfiles)
            {
                if (name.EndsWith(PatrolReverseSuffix, StringComparison.Ordinal)) continue;
                this.permanentProfiles[name] = profile;
                profiles[name] = profile;
            }
        }
        fieldNetwork = new FieldNetwork(spatial, ground, permanentRoads);
    }

    /// <summary>Sets the live physical open/closed state of an open-ground <see cref="FieldCrossing"/> gate (#13148, #13245).</summary>
    internal void SetCrossingOpen(string crossingName, bool open, bool alsoUpdateKnowledge = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(crossingName);
        bool wasOpen = crossingOpenState.GetValueOrDefault(crossingName, true);
        crossingOpenState[crossingName] = open;
        if (alsoUpdateKnowledge)
        {
            if (open) Knowledge.MarkCrossingOpen(crossingName);
            else Knowledge.MarkCrossingClosed(crossingName);
        }
        if (wasOpen == open) return;
        Ranges.Refresh();
        if (open)
        {
            Journeys.TryAgain(crossingName);
            Travel.TryAgain(crossingName);
        }
    }

    /// <summary>Marks a localized patch of <see cref="OpenGround"/> dirty on the cached <see cref="FieldNetwork"/> grid.</summary>
    internal void InvalidateFieldRegion(Vector2 min, Vector2 max) => fieldNetwork?.InvalidateRegion(min, max);

    /// <summary>Whether the attached <see cref="FieldNetwork"/> grid is already prepared for the current transport &amp; knowledge policy.</summary>
    internal bool IsFieldPrepared() => fieldNetwork is not null && fieldNetwork.IsPrepared(BuildFieldRoutePolicy());

    /// <summary>Builds (or finishes building) the attached <see cref="FieldNetwork"/> grid ahead of time.</summary>
    internal void PrepareField(double? startTime = null)
    {
        if (fieldNetwork is null) return;
        fieldNetwork.Prepare(BuildFieldRoutePolicy(), startTime ?? Clock.Now);
    }

    /// <summary>Advances incremental <see cref="FieldNetwork"/> preparation by up to <paramref name="maxCells"/> cells.</summary>
    internal bool PrepareFieldStep(int maxCells = 256, double? startTime = null) =>
        fieldNetwork is null || fieldNetwork.PrepareStep(BuildFieldRoutePolicy(), startTime ?? Clock.Now, maxCells);

    /// <summary>Resolves the player's current <see cref="TravelPoint"/> (permanent <see cref="OnRoad"/> or open-ground <see cref="Spot"/>).</summary>
    internal TravelPoint CurrentTravelPoint(int? layer = null) =>
        TravelPoint.FromTravel(Travel, permanentNetwork ?? Network, layer);

    /// <summary>Builds a unified read-only <see cref="WanderingFieldRoutePolicy"/> reflecting traveller belief, forecast, and transport mode (#13148, #13245).</summary>
    internal WanderingFieldRoutePolicy BuildFieldRoutePolicy(
        bool allowField = true,
        string? fieldRefusalReason = null,
        double? bodyWidth = null,
        double? maxSlopeRadians = null,
        double? maxStepUp = null,
        double? maxDrop = null,
        double? maxJoinElevationDiff = null,
        Func<FieldCrossing, double, string?>? knownCrossingRefusal = null,
        Func<FieldArea, bool>? knowsAreaOverride = null,
        Func<GroundSurface, (bool Allowed, string? WhyNot)>? surfaceRuleOverride = null,
        Func<double, double, IReadOnlyList<TravelCost>, double>? customScore = null,
        ulong? policyRevision = null)
    {
        if (openGround is null)
            throw new InvalidOperationException("No IOpenGround is attached to ExpeditionRoads.");
        return new WanderingFieldRoutePolicy(
            openGround,
            BuildRoutePolicy(customScore),
            Knowledge,
            allowField: allowField,
            fieldRefusalReason: fieldRefusalReason,
            haulingSled: sledWithParty,
            bodyWidth: bodyWidth,
            maxSlopeRadians: maxSlopeRadians,
            maxStepUp: maxStepUp,
            maxDrop: maxDrop,
            maxJoinElevationDiff: maxJoinElevationDiff,
            walkLoadMultiplier: walkLoadMultiplier,
            startingFatigue: Fatigue,
            forecastWeatherMultiplier: hooks.ForecastWeatherMultiplier,
            forecastSupplyUse: hooks.ForecastWeatherSupplyUse,
            hungerPerWorldSecond: hooks.HungerPerWorldSecond?.Invoke() ?? 0d,
            knownCrossingRefusal: knownCrossingRefusal,
            knowsAreaOverride: knowsAreaOverride,
            surfaceRuleOverride: surfaceRuleOverride,
            weatherHorizonSeconds: weatherHorizonSeconds,
            allowNightMultiplier: allowNightMultiplier,
            policyRevision: policyRevision);
    }

    /// <summary>Read-only mixed open-ground + road preview via <see cref="FieldNetwork.Routes(TravelPoint, TravelPoint, double, IFieldRoutePolicy, int)"/>.</summary>
    internal RouteChoices PreviewFieldRoutes(
        TravelPoint from,
        TravelPoint to,
        double? startTime = null,
        int maxRoutes = 4,
        WanderingFieldRoutePolicy? policy = null)
    {
        if (fieldNetwork is null)
            return new RouteChoices([], [], "No open-ground field network is attached.");
        return fieldNetwork.Routes(from, to, startTime ?? Clock.Now, policy ?? BuildFieldRoutePolicy(), maxRoutes);
    }

    /// <summary>Read-only mixed open-ground + road preview to a named <see cref="RoadPlace"/>.</summary>
    internal RouteChoices PreviewFieldRoutes(
        TravelPoint from,
        string destinationPlace,
        double? startTime = null,
        int maxRoutes = 4,
        WanderingFieldRoutePolicy? policy = null)
    {
        if (fieldNetwork is null)
            return new RouteChoices([], [], "No open-ground field network is attached.");
        return fieldNetwork.Routes(from, destinationPlace, startTime ?? Clock.Now, policy ?? BuildFieldRoutePolicy(), maxRoutes);
    }

    /// <summary>Read-only mixed open-ground + road preview visiting an intermediate waypoint (for example an underpass).</summary>
    internal RouteChoices PreviewFieldRoutesVia(
        TravelPoint from,
        TravelPoint waypoint,
        TravelPoint to,
        double? startTime = null,
        int maxRoutes = 4,
        WanderingFieldRoutePolicy? policy = null)
    {
        if (fieldNetwork is null)
            return new RouteChoices([], [], "No open-ground field network is attached.");
        return fieldNetwork.RoutesVia(from, waypoint, to, startTime ?? Clock.Now, policy ?? BuildFieldRoutePolicy(), maxRoutes);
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

    /// <summary>
    /// Places or updates a persistent overland road obstruction (such as storm-felled timber or a washout) along
    /// <paramref name="roadName"/> at <paramref name="metres"/> and wires <see cref="Journeys.LiesAcross"/> onto every
    /// active journey approaching it, whether near/in-play or off-screen (#13265).
    /// </summary>
    internal bool PlaceRoadObstruction(string what, string roadName, double metres)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(what);
        ArgumentException.ThrowIfNullOrWhiteSpace(roadName);
        if (!double.IsFinite(metres) || metres < 0d)
            throw new ArgumentOutOfRangeException(nameof(metres), metres, "Road obstruction metre must be finite and non-negative.");

        bool passedReversed = roadName.EndsWith(PatrolReverseSuffix, StringComparison.Ordinal);
        string canonicalRoad = CanonicalRoadName(roadName);
        double canonicalMetres = metres;
        if (roadsByName.TryGetValue(canonicalRoad, out Road? forwardRoad))
        {
            if (metres > forwardRoad.Length)
                throw new ArgumentOutOfRangeException(nameof(metres), metres, $"Road '{canonicalRoad}' goes from 0 to {forwardRoad.Length} m.");
            canonicalMetres = passedReversed ? forwardRoad.Length - metres : metres;
        }
        else if (roadsByName.TryGetValue(roadName, out Road? actualRoad))
        {
            if (metres > actualRoad.Length)
                throw new ArgumentOutOfRangeException(nameof(metres), metres, $"Road '{roadName}' goes from 0 to {actualRoad.Length} m.");
            canonicalMetres = passedReversed ? actualRoad.Length - metres : metres;
        }

        string? previousRoad = null;
        if (roadObstructions.TryGetValue(what, out SavedRoadObstruction? existing))
        {
            if (string.Equals(existing.Road, canonicalRoad, StringComparison.Ordinal) && Math.Abs(existing.Metres - canonicalMetres) <= 1e-9d)
            {
                SyncRoadObstructionsForRoad(canonicalRoad);
                return false;
            }
            previousRoad = existing.Road;
        }

        if (Clock.Now > roster.Now)
            roster.Lived(Clock.Now);

        if (previousRoad is not null && !string.Equals(previousRoad, canonicalRoad, StringComparison.Ordinal))
        {
            Journeys.TryAgain(what);
            roadObstructions[what] = new SavedRoadObstruction(what, canonicalRoad, canonicalMetres);
            SyncRoadObstructionsForRoad(previousRoad);
        }
        else
        {
            roadObstructions[what] = new SavedRoadObstruction(what, canonicalRoad, canonicalMetres);
        }

        SyncRoadObstructionsForRoad(canonicalRoad);
        Ranges.Refresh();
        hooks.OnRoadObstructionChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Places a persistent overland road obstruction at the nearest point along <paramref name="roadName"/> to
    /// <paramref name="worldXZ"/> and wires <see cref="Journeys.LiesAcross"/> onto approaching journeys (#13265).
    /// </summary>
    internal bool PlaceRoadObstructionAtWorldPoint(string what, string roadName, Vector2 worldXZ)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(what);
        ArgumentException.ThrowIfNullOrWhiteSpace(roadName);
        string canonicalRoad = CanonicalRoadName(roadName);
        if (!roadsByName.TryGetValue(canonicalRoad, out Road? road) && !roadsByName.TryGetValue(roadName, out road))
            return false;
        float y = (float)(hooks.HeightAt?.Invoke(worldXZ.X, worldXZ.Y) ?? 0d);
        double metres = road.Nearest(new Vector3(worldXZ.X, y, worldXZ.Y), 0d, 0d, road.Length);
        return PlaceRoadObstruction(what, road.Name, metres);
    }

    /// <summary>
    /// Clears a persistent overland road obstruction, frees any halted journey via <see cref="Journeys.TryAgain"/>
    /// (both off-screen and in play), and wires the next obstruction ahead on that road if another remains (#13265).
    /// </summary>
    internal bool ClearRoadObstruction(string what)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(what);
        bool removed = roadObstructions.Remove(what, out SavedRoadObstruction? existing);

        HashSet<string>? affectedRoads = null;
        IReadOnlyList<Journey> active = Journeys.All;
        for (int i = 0; i < active.Count; i++)
        {
            Journey j = active[i];
            if (string.Equals(j.Across?.What, what, StringComparison.Ordinal)
                || (j.Held is { } held && string.Equals(held.By, what, StringComparison.Ordinal)))
            {
                affectedRoads ??= new HashSet<string>(StringComparer.Ordinal);
                affectedRoads.Add(CanonicalRoadName(j.Road.Name));
            }
        }

        if (Clock.Now > roster.Now)
            roster.Lived(Clock.Now);

        Journeys.TryAgain(what);

        if (existing is not null)
            SyncRoadObstructionsForRoad(existing.Road);
        if (affectedRoads is not null)
        {
            foreach (string road in affectedRoads)
            {
                if (existing is null || !string.Equals(road, existing.Road, StringComparison.Ordinal))
                    SyncRoadObstructionsForRoad(road);
            }
        }

        Ranges.Refresh();
        if (removed || affectedRoads is not null)
        {
            hooks.OnRoadObstructionChanged?.Invoke();
            return true;
        }
        return false;
    }

    private void SyncRoadObstructionsForRoad(string canonicalRoad)
    {
        if (Journeys.All.Count == 0) return;
        foreach (Journey journey in Journeys.All.ToArray())
        {
            if (string.Equals(CanonicalRoadName(journey.Road.Name), canonicalRoad, StringComparison.Ordinal))
                ApplyRoadObstructionsToJourney(journey);
        }
    }

    private void ApplyRoadObstructionsToJourney(Journey journey)
    {
        if (roadObstructions.Count == 0 || !Journeys.All.Contains(journey)) return;
        string canonicalRoad = CanonicalRoadName(journey.Road.Name);
        bool reversed = journey.Road.Name.EndsWith(PatrolReverseSuffix, StringComparison.Ordinal);
        double now = Math.Max(Clock.Now, roster.Now);
        double currentMetres = journey.At(now);

        SavedRoadObstruction? first = null;
        double firstMetres = double.PositiveInfinity;
        foreach (SavedRoadObstruction obs in roadObstructions.Values)
        {
            if (!string.Equals(obs.Road, canonicalRoad, StringComparison.Ordinal))
                continue;
            double mapped = reversed
                ? Math.Clamp(journey.Road.Length - obs.Metres, 0d, journey.Road.Length)
                : Math.Clamp(obs.Metres, 0d, journey.Road.Length);
            bool alreadyMatched = string.Equals(journey.Across?.What, obs.What, StringComparison.Ordinal)
                || (journey.Held is { Kind: Halt.InTheWay } held && string.Equals(held.By, obs.What, StringComparison.Ordinal));
            if (!alreadyMatched && mapped < currentMetres - 1e-6d)
                continue;
            if (mapped < firstMetres - 1e-9d
                || (Math.Abs(mapped - firstMetres) <= 1e-9d && first is not null && string.CompareOrdinal(obs.What, first.What) < 0))
            {
                first = obs;
                firstMetres = mapped;
            }
        }

        if (first is not null && Journeys.All.Contains(journey))
            Journeys.LiesAcross(journey, first.What, firstMetres);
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
        {
            string? rerouteRefused = Travel.Reroute(preview, resume: !paused, destination: destination);
            if (rerouteRefused is null)
            {
                afloat = CurrentMode != LegMode.Walk;
                BindPartyRouteOrigin(fromStartOfCurrentLegs: true);
            }
            return rerouteRefused;
        }

        committedTravelFatigueApplied = 0d;
        costsReported.Clear();
        legTransitions.Clear();
        string? refused = Travel.SetOut(preview, paused: paused, playback: Travel.Playback, destination: destination);
        if (refused is null)
        {
            afloat = CurrentMode != LegMode.Walk;
            BindPartyRouteOrigin(fromStartOfCurrentLegs: true);
        }
        return refused;
    }

    /// <summary>
    /// Reroutes an active trip onto newly built legs (for example after continental head refinement), keeping
    /// elapsed time, cumulative distance, and incurred costs while rebinding party-route progress to 0 (#13196 R13196-5).
    /// </summary>
    internal string? Reroute(IReadOnlyList<RouteLeg> legs, bool resume, string? destination = null, int? refinedLegs = null)
    {
        ArgumentNullException.ThrowIfNull(legs);
        if (!Travel.IsActive || legs.Count == 0) return null;
        string? refused = Travel.Reroute(legs, resume: resume, destination: destination);
        if (refused is null)
        {
            if (refinedLegs is int count) this.refinedLegs = Math.Max(0, count);
            afloat = CurrentMode != LegMode.Walk;
            BindPartyRouteOrigin(fromStartOfCurrentLegs: true);
        }
        return refused;
    }

    /// <summary>Flat metres covered from the start of the active <see cref="RoadTravel.Legs"/> sequence up to <see cref="Clock.Now"/>.</summary>
    internal double DistanceAlongCurrentLegs()
    {
        if (!Travel.IsActive || Travel.Legs.Count == 0) return 0d;
        double along = 0d;
        int curIdx = Math.Clamp(Travel.LegIndex, 0, Travel.Legs.Count - 1);
        for (int i = 0; i < curIdx; i++)
            along += Math.Abs(Travel.Legs[i].ToMetres - Travel.Legs[i].FromMetres);
        RouteLeg cur = Travel.Legs[curIdx];
        along += Math.Abs(Travel.At(Clock.Now) - cur.FromMetres);
        return along;
    }

    /// <summary>Records the origin along <see cref="RoadTravel.Legs"/> that the current <see cref="PartyTravel.Route"/> starts from (#13196 R13196-5).</summary>
    internal void BindPartyRouteOrigin(bool fromStartOfCurrentLegs)
    {
        if (!Travel.IsActive)
        {
            boundTravelLegs = null;
            partyRouteOriginAlongLegs = 0d;
            return;
        }
        boundTravelLegs = Travel.Legs;
        partyRouteOriginAlongLegs = fromStartOfCurrentLegs ? 0d : DistanceAlongCurrentLegs();
    }

    /// <summary>
    /// Flat metres progressed along the currently bound <see cref="PartyTravel.Route"/> polyline (never polluted by
    /// cumulative distance travelled before a mid-trip refine, replan, or reload, #13196 R13196-5).
    /// </summary>
    internal double DistanceAlongBoundPartyRoute()
    {
        if (!Travel.IsActive || Travel.Legs.Count == 0) return 0d;
        double alongCurrent = DistanceAlongCurrentLegs();
        if (!ReferenceEquals(boundTravelLegs, Travel.Legs))
            return alongCurrent;
        return Math.Max(0d, alongCurrent - partyRouteOriginAlongLegs);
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
        bool alreadySteppingDown = Travel.IsSteppingDown;
        Action<Spot>? previous = onNextSteppedDown;
        if (afterLanded is not null)
            onNextSteppedDown = afterLanded;
        else if (!alreadySteppingDown)
            onNextSteppedDown = null;

        string? refused = Travel.StepDown(to, why);
        if (refused is not null)
            onNextSteppedDown = alreadySteppingDown ? previous : null;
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
        activeLandingWhy = null;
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
        IReadOnlyList<SightingWatchState> sightingStates = Sightings.Read();
        // When invoked inside ITravelRules.SteppedDown, RoadTravel has already ended the trip (travelState == null)
        // just before RoadMeetings.HandleSteppedDown clears its offer on the next line.
        MeetingOffer? meeting = travelState is null ? null : Meetings.Read();

        // Capture generated open-ground FieldRoad legs purely as world points and crossing gates (zero grid cell numbers, #13148, #13245).
        IReadOnlyList<FieldRoadState> fieldRoads = CaptureActiveFieldRoads();
        HashSet<string> fieldRoadNames = new(fieldRoads.Select(f => f.Name), StringComparer.Ordinal);

        // Collect every non-field road referenced by active travel, its multi-leg route, or any active journey.
        HashSet<string> neededRoadNames = new(StringComparer.Ordinal);
        if (travelState is not null)
        {
            if (!fieldRoadNames.Contains(travelState.Road))
                neededRoadNames.Add(travelState.Road);
            if (travelState.Legs is not null)
            {
                foreach (RouteLegState leg in travelState.Legs)
                {
                    if (!fieldRoadNames.Contains(leg.Road))
                        neededRoadNames.Add(leg.Road);
                }
            }
        }
        foreach (JourneyState j in journeyStates)
        {
            if (!fieldRoadNames.Contains(j.Road))
                neededRoadNames.Add(j.Road);
        }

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

        HashSet<string> activeJourneyNames = new(journeyStates.Select(j => j.Name), StringComparer.Ordinal);
        List<SavedRangeWatch> savedWatches =
        [
            .. registeredWatches.Values
                .Where(w => activeJourneyNames.Contains(w.JourneyName))
                .OrderBy(w => w.WatchId, StringComparer.Ordinal),
        ];

        List<SavedSightingWatch> savedSightingWatches =
        [
            .. registeredSightingWatches.Values
                .Where(sw => (sw.ObserverJourneyName is null || activeJourneyNames.Contains(sw.ObserverJourneyName))
                    && (sw.TargetJourneyName is null || activeJourneyNames.Contains(sw.TargetJourneyName)))
                .OrderBy(sw => sw.WatchId, StringComparer.Ordinal),
        ];

        List<SavedTraceWatch> savedTraceWatches =
        [
            .. registeredTraceWatches.Values.OrderBy(tw => tw.WatchId, StringComparer.Ordinal),
        ];

        List<SavedRoadDefinition> savedPermanentRoads = [];
        if (permanentNetwork is not null)
        {
            foreach (Road permanentRoad in permanentNetwork.Roads.OrderBy(r => r.Name, StringComparer.Ordinal))
            {
                if (permanentRoad.Name.EndsWith(PatrolReverseSuffix, StringComparison.Ordinal))
                    continue;
                RoadProfile profile = permanentProfiles.TryGetValue(permanentRoad.Name, out RoadProfile? pp)
                    ? pp
                    : profiles.TryGetValue(permanentRoad.Name, out RoadProfile? p)
                        ? p
                        : new RoadProfile(permanentRoad.Name, LegMode.Walk, false, false, false,
                            [new RoadSegmentPace(0d, permanentRoad.Length, TravelConditionModel.OpenGroundSpeedMetresPerSecond, LegMode.Walk)]);
                savedPermanentRoads.Add(SavedRoadDefinition.FromRoad(permanentRoad, profile));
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
            RefinedLegs: refinedLegs,
            BoatWithParty: hasBoat,
            Watches: savedWatches,
            SightingStates: sightingStates,
            SightingWatches: savedSightingWatches,
            TraceWatches: savedTraceWatches,
            FieldRoads: fieldRoads,
            KnownClosedCrossings: [.. Knowledge.KnownClosedCrossings.OrderBy(c => c, StringComparer.Ordinal)],
            KnownClosedAreas: [.. Knowledge.KnownClosedAreas.OrderBy(a => a)],
            PermanentRoads: savedPermanentRoads,
            Obstructions: [.. roadObstructions.Values.OrderBy(o => o.What, StringComparer.Ordinal)]);
    }

    private IReadOnlyList<FieldRoadState> CaptureActiveFieldRoads()
    {
        if (!Travel.IsActive) return [];
        List<FieldRoadState> captured = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (RouteLeg leg in Travel.Legs)
        {
            if (FieldRoad.IsFieldRoad(leg.Road) && seen.Add(leg.Road.Name))
                captured.Add(FieldRoadState.FromRoad(leg.Road));
        }
        if (Travel.Course is RoadCourse course && FieldRoad.IsFieldRoad(course.Road) && seen.Add(course.Road.Name))
            captured.Add(FieldRoadState.FromRoad(course.Road));
        return captured;
    }

    /// <summary>
    /// Restores a saved <see cref="RoadTravelSaveSnapshot"/> in the documented <c>docs/travel.md</c> order:
    /// roads &amp; field legs &amp; knowledge -> journeys -> travel -> ranges &amp; watches -> sightings &amp; trace watches -> meetings,
    /// without firing duplicate costs, sightings, or arrivals.
    /// </summary>
    internal void RestoreSnapshot(RoadTravelSaveSnapshot saved)
    {
        ArgumentNullException.ThrowIfNull(saved);

        roadsByName.Clear();
        profiles.Clear();
        roadObstructions.Clear();
        registeredWatches.Clear();
        travellerByJourney.Clear();
        registeredSightingWatches.Clear();
        registeredTraceWatches.Clear();

        foreach (SavedRoadObstruction obs in saved.SavedObstructions)
            roadObstructions[obs.What] = obs;

        if (permanentNetwork is not null)
        {
            foreach (Road permanentRoad in permanentNetwork.Roads)
            {
                roadsByName[permanentRoad.Name] = permanentRoad;
                if (permanentProfiles.TryGetValue(permanentRoad.Name, out RoadProfile? permProfile))
                    profiles[permanentRoad.Name] = permProfile;
            }
        }
        foreach (SavedRoadDefinition def in saved.SavedPermanentRoads)
        {
            if (def.Name.EndsWith(PatrolReverseSuffix, StringComparison.Ordinal))
                continue;
            Road road = roadsByName.TryGetValue(def.Name, out Road? existingPermanent) ? existingPermanent : def.ToRoad();
            roadsByName[road.Name] = road;
            permanentProfiles[road.Name] = def.Profile;
            profiles[road.Name] = def.Profile;
        }
        foreach (SavedRoadDefinition def in saved.Roads)
        {
            Road road = roadsByName.TryGetValue(def.Name, out Road? existingPermanent) ? existingPermanent : def.ToRoad();
            roadsByName[road.Name] = road;
            if (!permanentProfiles.ContainsKey(road.Name))
                profiles[road.Name] = def.Profile;
        }

        Func<string, Road> fieldLookup = FieldRoadState.Lookup(permanentNetwork, saved.SavedFieldRoads);

        Knowledge.Restore(saved.KnownClosedGates, saved.SavedKnownClosedCrossings, saved.SavedKnownClosedAreas);
        committedFatigue = Math.Clamp(saved.Fatigue, 0d, PartyTravel.MaximumFatigue);
        afloat = saved.Afloat;
        hasBoat = saved.BoatWithParty;
        sledWithParty = saved.SledWithParty;
        walkLoadMultiplier = Math.Max(1d, saved.WalkLoadMultiplier);
        refinedLegs = saved.RefinedLegs;

        Road ResolveRoad(string name)
        {
            if (roadsByName.TryGetValue(name, out Road? road)) return road;
            try { return fieldLookup(name); }
            catch (KeyNotFoundException)
            {
                throw new InvalidOperationException($"Saved road '{name}' is missing from RoadTravelSaveSnapshot.");
            }
        }

        if (saved.Journeys.Count > 0)
            Journeys.Restore(saved.Journeys, ResolveRoad);

        Travel.Restore(saved.Travel, ResolveRoad);
        committedTravelFatigueApplied = saved.Travel?.Costs is { Count: > 0 } savedCosts
            ? SumCost(savedCosts, TravelConditionModel.FatigueCostKind)
            : 0d;

        // Restore saved range interval states FIRST, then reconstruct active RangeWatch registrations so
        // RoadRanges.Watch pops each queued interval state and resumes live exit/re-entry detection (#13196 R13196-1).
        Ranges.Restore(saved.Ranges);
        foreach (SavedRangeWatch watch in saved.SavedWatches)
        {
            if (Journeys.TryGet(watch.JourneyName, out Journey? restoredJourney))
            {
                SavedRangeWatch resolved = watch.OtherActor.HasValue || restoredJourney.People.Count == 0
                    ? watch
                    : watch with { OtherActor = restoredJourney.People[0] };
                RegisterJourneyWatch(resolved);
            }
        }

        // Restore saved SightingWatchStates FIRST, then reconstruct directed SightingWatch & TraceWatch registrations
        // so anchored ticks, live sight, and Aware buildup resume identically without repeating events (#13149, #13245).
        Sightings.Restore(saved.SavedSightingStates);
        foreach (SavedSightingWatch sw in saved.SavedSightingWatches)
            RegisterSightingWatch(sw);
        foreach (SavedTraceWatch tw in saved.SavedTraceWatches)
            RegisterTraceWatch(tw);

        Meetings.Restore(saved.Meeting);

        if (!Travel.IsActive && Journeys.All.Count > 0)
            Journeys.Step(0);
    }

    /// <summary>Creates an <see cref="Inspector"/> wired with <see cref="Locations"/> so map travel and apart rooms report authoritative whereabouts without abandoned-body leaks (#13416).</summary>
    internal Inspector CreateInspector(Func<ActorId, string> nameOf, Func<double, string>? clockFormat = null) =>
        new(roster, ledger, nameOf, clockFormat ?? (s => WorldClock.Describe(WorldClock.Advance(new WorldTime(0, 0), Math.Max(0d, s)))),
            () => player, [this, Journeys, Travel, Meetings, Sightings])
        {
            Locations = Locations,
            Where = who => Locations.IsTravelling(who) ? Locations.SpotOf(who) : null,
        };

    /// <summary>
    /// Rebuilds a <see cref="TravelRoute"/> view of the remaining active <see cref="RoadTravel"/> legs after reload,
    /// preserving every intermediate polyline vertex and per-segment speed and <see cref="LegMode"/> (#13196 R13196-3, R13196-5).
    /// </summary>
    internal TravelRoute? RebuildPartyRoute()
    {
        if (!Travel.IsActive || Travel.Legs.Count == 0) return null;
        List<Vector2> pts = [];
        List<double> hours = [];
        List<LegMode> modes = [];
        int remainingRefined = 0;

        for (int i = Travel.LegIndex; i < Travel.Legs.Count; i++)
        {
            RouteLeg leg = Travel.Legs[i];
            Road road = leg.Road;
            double startM = i == Travel.LegIndex ? Travel.At(Clock.Now) : leg.FromMetres;
            double endM = leg.ToMetres;
            if (Math.Abs(endM - startM) <= 1e-4) continue;
            RoadProfile? profile = profiles.GetValueOrDefault(road.Name);

            double lowM = Math.Min(startM, endM);
            double highM = Math.Max(startM, endM);
            List<double> marks = [startM, endM];

            // Preserve every intermediate polyline vertex along the remaining portion of this road.
            IReadOnlyList<Vector3> roadPts = road.Points;
            double cumulative = 0d;
            double refinedEndMetres = -1d;
            if (i == Travel.LegIndex && profile is { PrimaryMode: LegMode.Walk, RefinedLegs: > 0 } && leg.Direction == RoadDirection.Forward)
                refinedEndMetres = 0d;
            for (int k = 1; k < roadPts.Count; k++)
            {
                double dx = (double)roadPts[k].X - roadPts[k - 1].X;
                double dz = (double)roadPts[k].Z - roadPts[k - 1].Z;
                cumulative += Math.Sqrt((dx * dx) + (dz * dz));
                if (refinedEndMetres >= 0d && k <= profile!.RefinedLegs)
                    refinedEndMetres = cumulative;
                if (cumulative > lowM + 1e-4 && cumulative < highM - 1e-4)
                    marks.Add(cumulative);
            }

            // Preserve every speed or mode boundary from the road's segment profile.
            if (profile is { Segments.Count: > 0 })
            {
                for (int s = 0; s < profile.Segments.Count; s++)
                {
                    double segStart = profile.Segments[s].StartMetres;
                    double segEnd = profile.Segments[s].EndMetres;
                    if (segStart > lowM + 1e-4 && segStart < highM - 1e-4)
                        marks.Add(segStart);
                    if (segEnd > lowM + 1e-4 && segEnd < highM - 1e-4)
                        marks.Add(segEnd);
                }
            }

            if (leg.Direction == RoadDirection.Forward)
                marks.Sort();
            else
                marks.Sort((a, b) => b.CompareTo(a));

            int refinedInFirstLeg = 0;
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
                RoadSegmentPace? pace = profile is { Segments.Count: > 0 }
                    ? profile.Segments[profile.SegmentIndexAt(midM, leg.Direction)]
                    : null;
                LegMode segMode = pace?.Mode ?? profile?.PrimaryMode ?? LegMode.Walk;
                double speed = pace?.BaseSpeedMetresPerSecond
                    ?? (FieldRoad.IsFieldRoad(road) && openGround is not null
                        ? Math.Max(TravelConditionModel.MinimumSpeedMetresPerSecond,
                            TravelConditionModel.OpenGroundSpeedMetresPerSecond / ExpeditionRoadNetwork.SampleFieldCostFactor(openGround, road.At(midM, leg.Direction).Feet, sledWithParty))
                        : TravelConditionModel.OpenGroundSpeedMetresPerSecond);

                if (pts.Count == 0)
                {
                    pts.Add(a);
                }
                else if (Vector2.Distance(pts[^1], a) > 0.1f)
                {
                    double gap = Vector2.Distance(pts[^1], a);
                    pts.Add(a);
                    hours.Add((gap / Math.Max(speed, TravelConditionModel.MinimumSpeedMetresPerSecond)) * TravelConditionModel.GameHoursPerWorldSecond);
                    modes.Add(segMode);
                }

                pts.Add(b);
                hours.Add((dist / Math.Max(speed, TravelConditionModel.MinimumSpeedMetresPerSecond)) * TravelConditionModel.GameHoursPerWorldSecond);
                modes.Add(segMode);
                if (refinedEndMetres > 0d && nextM <= refinedEndMetres + 1e-3)
                    refinedInFirstLeg++;
                prevM = nextM;
            }

            if (i == Travel.LegIndex && refinedInFirstLeg > 0)
                remainingRefined = refinedInFirstLeg;
        }

        if (pts.Count < 2 || hours.Count == 0) return null;
        BindPartyRouteOrigin(fromStartOfCurrentLegs: false);
        return new TravelRoute(Travel.Destination ?? "destination", [.. pts], [.. hours], remainingRefined, [.. modes]);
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
            $"roadPhase={phase} roadLegs={Travel.Legs.Count} legIdx={Travel.LegIndex} roadDist={Travel.Distance:F0}m roadFatigue={Travel.CostOf(TravelConditionModel.FatigueCostKind):F2} meeting={meeting} watches={Ranges.Watches.Count} sightingWatches={Sightings.Watches.Count} field={(HasFieldNetwork ? "on" : "off")} journeys={Journeys.All.Count} obstructions={roadObstructions.Count} refusal={refusal}");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        fieldNetwork?.Dispose();
        fieldNetwork = null;
    }

    // --- ITimeRules ---

    string? ITimeRules.HeldBy => Play.HeldBy;

    // --- ITravelRules ---

    string? ITravelRules.RefusesToGo(bool settingOut) => settingOut
        ? hooks.RefusesSettingOut?.Invoke()
        : Meetings.WhyNotGo ?? hooks.RefusesGoingOn?.Invoke();

    bool ITravelRules.MayPass(RoadCourse course, Gate gate, double moment)
    {
        if (openGround is not null)
        {
            if (!FieldRoad.MayPassArea(openGround, gate, out _))
                return false;
            if (HasCrossingNamed(gate.Name))
            {
                if (hooks.IsCrossingActuallyOpen is not null)
                    return hooks.IsCrossingActuallyOpen(course, gate, moment);
                return crossingOpenState.GetValueOrDefault(gate.Name, true);
            }
        }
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
        if (FieldRoad.TryParseAreaGate(gate.Name, out ulong areaId))
            Knowledge.MarkAreaClosed(areaId);
        else if (openGround is not null && HasCrossingNamed(gate.Name))
            Knowledge.MarkCrossingClosed(gate.Name, $"{gate.Name} is out.");
        else
            Knowledge.MarkGateClosed(gate.Name, $"{gate.Name} is closed.");
        hooks.OnBlocked?.Invoke(course, gate, moment);
    }

    void ITravelRules.Arrived(RoadCourse course, double moment) => hooks.OnArrived?.Invoke(course, moment);

    TravelCondition? ITravelRules.ActualConditionAt(Road road, RoadDirection direction, double along, double moment)
    {
        if (FieldRoad.IsFieldRoad(road) && openGround is not null)
        {
            return FieldRoad.ConditionAt(
                openGround,
                road,
                direction,
                along,
                moment,
                WanderingFieldRoutePolicy.DefaultMaxJoinElevationDiffMetres,
                (pt, _, m, nextBoundary) => TravelConditionModel.EvaluateFieldPoint(
                    pt,
                    WanderingOpenGround.CostFactorForKind(pt.Kind, openGround, pt.Feet, sledWithParty),
                    m,
                    nextBoundary,
                    walkLoadMultiplier,
                    Exhausted,
                    fatigueNow: Fatigue,
                    hooks.ActualWeatherMultiplier,
                    hooks.ActualWeatherSupplyUse,
                    hooks.HungerPerWorldSecond?.Invoke() ?? 0d,
                    weatherHorizonSeconds,
                    allowNightMultiplier));
        }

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
        double? until = allowNightMultiplier ? TravelConditionModel.NextNightBoundaryAfter(moment) : null;
        if (restingWhileWaiting)
        {
            return new TravelCondition(Math.Max(course.Speed, TravelConditionModel.MinimumSpeedMetresPerSecond), null, until, null, "camping");
        }
        double hunger = hooks.HungerPerWorldSecond?.Invoke() ?? 0d;
        IReadOnlyList<TravelCostRate>? rates = hunger > 0d
            ? [new TravelCostRate(TravelConditionModel.SatietyCostKind, perMetre: 0d, perTime: hunger)]
            : null;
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
        string? landingWhy = activeLandingWhy;
        activeLanding = null;
        activeLandingWhy = null;
        Journeys.Step(0);
        roster.Place();
        roster.Step(Math.Max(Clock.Now, roster.Now));
        hooks.OnSteppedDown?.Invoke(landed, landingWhy);
        Action<Spot>? callback = onNextSteppedDown;
        onNextSteppedDown = null;
        callback?.Invoke(landed);
    }

    void ITravelRules.LandingFailed(in TripEnd end)
    {
        activeLanding = null;
        activeLandingWhy = null;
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
        Sightings.RangeEntered(entered);
        Meetings.ContactEntered(entered);
    }

    void IRangeRules.Exited(RangeEvent exited)
    {
        rangeHistory.Add(exited);
        hooks.OnRangeEvent?.Invoke(exited);
        Sightings.RangeExited(exited);
        Meetings.ContactExited(exited);
    }

    // --- ISightingRules ---

    internal SightingCheck EvaluateDefaultSighting(SightingWatch watch, double moment, in Spot observer, in Spot target) =>
        RoadSightingRules.EvaluateVisibility(
            observer,
            target,
            moment,
            ResolveSightingVisualRange(watch),
            hooks.HeightAt,
            hooks.BiomeAt,
            hooks.ActualWeatherSight,
            allowNightMultiplier);

    SightingCheck ISightingRules.Check(SightingWatch watch, double moment, in Spot observer, in Spot target) =>
        hooks.CheckSighting is not null
            ? hooks.CheckSighting(watch, moment, observer, target)
            : EvaluateDefaultSighting(watch, moment, observer, target);

    Taking ISightingRules.By(SightingWatch watch) =>
        hooks.SightingTaking is not null
            ? hooks.SightingTaking(watch)
            : new Taking { Warns = 0, Follows = 0, Chance = 0 };

    Account? ISightingRules.OnTrace(string observer, Trace trace, float left, double moment)
    {
        if (!string.Equals(trace.What, RoadSightingRules.TraceTracksKind, StringComparison.Ordinal))
            return null;
        if (left < RoadSightingRules.MinTraceFoundStrength) return null;
        string matter = !string.IsNullOrWhiteSpace(trace.On) ? trace.On : trace.What;
        return new Account(matter, RoadSightingRules.TracksWhat)
        {
            At = trace.At,
            Where = trace.Where,
            Within = RoadSightingRules.TrackFoundWithinMetres,
            Sure = left >= RoadSightingRules.FairlySureTraceStrength ? Sure.Fairly : Sure.Hardly,
        };
    }

    SightingReaction ISightingRules.React(SightingEvent happened)
    {
        sightingHistory.Add(happened);
        hooks.OnSightingEvent?.Invoke(happened);
        hooks.OnKnowledgeOrTraceMutated?.Invoke();

        if (hooks.ReactSighting?.Invoke(happened) is SightingReaction overridden)
            return overridden;

        if (!string.Equals(happened.Observer, RoadSightingRules.PlayerHolder, StringComparison.Ordinal))
            return SightingReaction.Note;

        string label = ResolveDisplayName(happened.Matter);
        string heading = happened.Record?.Where is Spot where ? $" heading {RoadSightingRules.HeadingName(where.Yaw)}" : "";
        return happened.Kind switch
        {
            SightingEventKind.Spotted => SightingReaction.Warn(happened.Reacquired ? $"You spot {label} again{heading}." : $"You spot {label}{heading}."),
            SightingEventKind.LostSight => SightingReaction.Warn($"You lose sight of {label}."),
            SightingEventKind.FoundTrace => SightingReaction.Warn(happened.Record is { } rec
                ? $"Found tracks of {label} from {RoadSightingRules.ClockText(rec.EventAt)}{heading}."
                : $"Found tracks of {label}."),
            SightingEventKind.ReceivedReport => SightingReaction.Warn(happened.Record is { } rep
                ? $"Report from {rep.Began} ({RoadSightingRules.ClockText(rep.EventAt)}): {label}{heading}."
                : $"Old report received about {label}."),
            SightingEventKind.Uneasy => SightingReaction.Warn("Something stirs ahead."),
            _ => SightingReaction.Note,
        };
    }

    void ISightingRules.Warned(SightingEvent happened, string why)
    {
        sightingWarnings.Add((happened, why));
        hooks.OnSightingWarned?.Invoke(happened, why);
    }

    private double ResolveSightingVisualRange(SightingWatch watch)
    {
        if (registeredWatches.TryGetValue(watch.RangeWatchId, out SavedRangeWatch? spec))
            return spec.Range;
        foreach (RangeWatch rw in Ranges.Watches)
            if (string.Equals(rw.Id, watch.RangeWatchId, StringComparison.Ordinal))
                return rw.Range;
        return DefaultSightingRangeMetres;
    }

    private bool HasCrossingNamed(string name)
    {
        if (openGround is null) return false;
        IReadOnlyList<FieldCrossing> crossings = openGround.Crossings;
        for (int i = 0; i < crossings.Count; i++)
            if (string.Equals(crossings[i].Name, name, StringComparison.Ordinal))
                return true;
        return false;
    }

    // --- IMeetingRules ---

    MeetingDecision IMeetingRules.OnContact(RangeEvent entered)
    {
        if (suppressContactsWhileWaiting)
            return MeetingDecision.Pass;
        if (string.Equals(entered.Kind, "sighting", StringComparison.Ordinal)
            || string.Equals(entered.Kind, "trace", StringComparison.Ordinal))
            return MeetingDecision.Pass;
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
        activeLandingWhy = trip.Why;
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

    bool IJourneyRules.StaysInTheWay(Journey journey, string what) => roadObstructions.ContainsKey(what);

    IReadOnlyList<Vector3>? IJourneyRules.WayBack(Journey journey, Vector3 from, Vector3 to) => [];

    Takeover? IJourneyRules.TakesOver(Journey journey, double moment) =>
        journey.People.Count > 0 ? new Takeover(journey.People[0], 0d) : null;

    void IJourneyRules.Came(Journey journey) => hooks.OnJourneyCame?.Invoke(journey);

    void IJourneyRules.Went(Journey journey) => hooks.OnJourneyWent?.Invoke(journey);

    void IJourneyRules.Arrived(Journey journey, double moment)
    {
        hooks.OnJourneyArrived?.Invoke(journey, moment);

        // Patrolling road travellers reverse cleanly along their road so road traffic remains live across the world (#13196 R13196-1).
        if (travellerByJourney.TryGetValue(journey.Name, out SavedRangeWatch? meta)
            && meta.PatrolLoop
            && journey.People.Count > 0
            && ledger.FateIfKnown(journey.People[0]) is Fate.Alive or Fate.Down
            && !Journeys.TryGet(journey.Name, out _))
        {
            string revName = journey.Road.Name.EndsWith(PatrolReverseSuffix, StringComparison.Ordinal)
                ? journey.Road.Name[..^PatrolReverseSuffix.Length]
                : journey.Road.Name + PatrolReverseSuffix;
            if (!roadsByName.TryGetValue(revName, out Road? revRoad))
            {
                revRoad = new Road(revName, journey.Road.Place, journey.Road.Points.Reverse());
                RegisterRoad(revRoad, new RoadProfile(revName, LegMode.Walk, false, false, false,
                    [new RoadSegmentPace(0d, revRoad.Length, Math.Max(journey.Speed, TravelConditionModel.MinimumSpeedMetresPerSecond), LegMode.Walk)]));
            }
            Journey returning = Journeys.SetOut(journey.Name, revRoad, journey.Speed, journey.People);
            ApplyRoadObstructionsToJourney(returning);
        }
    }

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
