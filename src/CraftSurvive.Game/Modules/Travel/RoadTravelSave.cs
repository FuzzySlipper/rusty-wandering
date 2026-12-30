using System.Numerics;
using RustyWorlds.Actors;
using RustyWorlds.Roads;
using RustyWorlds.Time;
using WorldsTravelState = RustyWorlds.Roads.TravelState;

namespace CraftSurvive.Game.Modules.Travel;

/// <summary>
/// Base travel pace along one constant-terrain stretch of a <see cref="Road"/> inside Wandering Years,
/// before dynamic multipliers (night, fatigue, weather, walk-only sled load) are applied (#13196).
/// </summary>
internal readonly record struct RoadSegmentPace(
    double StartMetres,
    double EndMetres,
    double BaseSpeedMetresPerSecond,
    LegMode Mode);

/// <summary>
/// Domain metadata bound to a named <see cref="Road"/> in Wandering's <see cref="RoadNetwork"/> (#13196):
/// preserves <see cref="LegMode"/> (walk, paddle, drift, line, portage), boat capabilities, segment base paces,
/// and continental head-refinement metadata alongside <see cref="RustyWorlds.Roads"/>.
/// </summary>
internal sealed record RoadProfile(
    string RoadName,
    LegMode PrimaryMode,
    bool RequiresBoat,
    bool RequiresUpstreamBoat,
    bool RequiresPortageBoat,
    IReadOnlyList<RoadSegmentPace> Segments,
    int RefinedLegs = 0,
    double LaunchEntryHours = 0d,
    bool IgnoresSledLoad = false)
{
    /// <summary>Finds the segment holding <paramref name="along"/> metres when travelling in <paramref name="direction"/>.</summary>
    internal int SegmentIndexAt(double along, RoadDirection direction)
    {
        if (Segments.Count == 0)
            throw new InvalidOperationException($"RoadProfile '{RoadName}' has no segments.");
        if (Segments.Count == 1)
            return 0;

        const double EdgeTolerance = 1e-7;
        if (direction == RoadDirection.Forward)
        {
            for (int i = 0; i < Segments.Count; i++)
            {
                if (along < Segments[i].EndMetres - EdgeTolerance || i == Segments.Count - 1)
                    return i;
            }
            return Segments.Count - 1;
        }

        for (int i = Segments.Count - 1; i >= 0; i--)
        {
            if (along > Segments[i].StartMetres + EdgeTolerance || i == 0)
                return i;
        }
        return 0;
    }

    /// <summary>
    /// Next metres mark strictly ahead in <paramref name="direction"/> where base speed or mode changes,
    /// or null when the remaining stretch up to the end of the road has constant base pace.
    /// </summary>
    internal double? NextBoundaryMetres(int segmentIndex, double along, double roadLength, RoadDirection direction)
    {
        const double EdgeTolerance = 1e-6;
        if (direction == RoadDirection.Forward)
        {
            double end = Segments[segmentIndex].EndMetres;
            return segmentIndex + 1 < Segments.Count && end > along + EdgeTolerance && end < roadLength - EdgeTolerance
                ? end
                : null;
        }

        double start = Segments[segmentIndex].StartMetres;
        return segmentIndex > 0 && start < along - EdgeTolerance && start > EdgeTolerance
            ? start
            : null;
    }
}

/// <summary>Plain serializable gate standing along a saved road (#13196).</summary>
internal readonly record struct SavedRoadGate(string Name, double Metres);

/// <summary>Plain serializable definition of one <see cref="Road"/> and its <see cref="RoadProfile"/> for save/restore (#13196).</summary>
internal sealed record SavedRoadDefinition(
    string Name,
    string Place,
    IReadOnlyList<Vector3> Points,
    IReadOnlyList<SavedRoadGate> Gates,
    RoadProfile Profile)
{
    /// <summary>Suffix appended to temporary reversed road copies generated for returning patrolling journeys (#13245 R13245-2).</summary>
    internal const string PatrolReverseSuffix = ":rev";

    /// <summary>Reconstructs the immutable <see cref="Road"/> from this saved definition.</summary>
    internal Road ToRoad() => new(Name, Place, Points, Gates.Select(g => new Gate(g.Name, g.Metres)));

    /// <summary>Captures an immutable <see cref="Road"/> and its <see cref="RoadProfile"/> for persistence.</summary>
    internal static SavedRoadDefinition FromRoad(Road road, RoadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(road);
        ArgumentNullException.ThrowIfNull(profile);
        return new SavedRoadDefinition(
            road.Name,
            road.Place,
            [.. road.Points],
            [.. road.Gates.Select(g => new SavedRoadGate(g.Name, g.Metres))],
            profile);
    }
}

/// <summary>
/// Plain serializable watch registration binding a watched road <see cref="Journey"/> to the travelling player so
/// reloads reconstruct active <see cref="RangeWatch"/>es and resume saved <see cref="RangePairState"/> intervals (#13196 R13196-1).
/// </summary>
internal sealed record SavedRangeWatch(
    string WatchId,
    string JourneyName,
    string OtherId,
    ActorId? OtherActor,
    double Range,
    double ExitRange,
    string? Kind,
    double CheckEveryMetres,
    bool Hostile,
    string DisplayName,
    bool PatrolLoop);

/// <summary>
/// Plain serializable registration for a directed <see cref="SightingWatch"/> so reloads reconstruct
/// terrain-gated sighting watches and resume saved <see cref="SightingWatchState"/>s without resetting
/// anchored ticks (#13149, #13245).
/// </summary>
internal sealed record SavedSightingWatch(
    string WatchId,
    string RangeWatchId,
    string ObserverId,
    string TargetId,
    double CheckEvery,
    string Matter,
    string ObserverHolder,
    string? ObserverJourneyName = null,
    string? TargetJourneyName = null,
    Spot? StandingTarget = null);

/// <summary>
/// Plain serializable registration for a <see cref="TraceWatch"/> and its underlying standing <see cref="RangeWatch"/>
/// so reloads keep road track inspection live without polling (#13149, #13245).
/// </summary>
internal sealed record SavedTraceWatch(
    string WatchId,
    string RangeWatchId,
    string ObserverId,
    double WithinMetres,
    string ObserverHolder,
    Spot TraceSpot,
    double Range,
    double ExitRange);

/// <summary>
/// Plain serializable persistent overland road obstruction (e.g. storm-felled timber or washout) tracked across
/// <see cref="Journeys.LiesAcross"/> / <see cref="Journeys.TryAgain"/> so active and returning journeys halt at the
/// exact metre whether near or far and resume cleanly when cleared (#13265).
/// </summary>
internal sealed record SavedRoadObstruction(string What, string Road, double Metres);

/// <summary>
/// Atomic persisted snapshot of Wandering Years' <see cref="RustyWorlds.Roads"/> travel state under
/// <see cref="World.SaveManifest.TravelRoads"/> (#13196, #13245, #13265): clock anchor, active <see cref="WorldsTravelState"/>,
/// <see cref="RangePairState"/> active intervals, open <see cref="MeetingOffer"/>, active road <see cref="JourneyState"/>s,
/// dynamic road definitions, saved open-ground <see cref="FieldRoadState"/>s (world points and gates only, zero grid cells),
/// persistent road obstructions, traveller gate/crossing/area knowledge, expedition fatigue/boat/sled flags, registered watches,
/// and <see cref="SightingWatchState"/> records.
/// </summary>
internal sealed record RoadTravelSaveSnapshot(
    ClockState Clock,
    WorldsTravelState? Travel,
    IReadOnlyList<RangePairState> Ranges,
    MeetingOffer? Meeting,
    IReadOnlyList<JourneyState> Journeys,
    IReadOnlyList<SavedRoadDefinition> Roads,
    IReadOnlyList<string> KnownClosedGates,
    double Fatigue,
    bool Afloat,
    bool SledWithParty,
    double WalkLoadMultiplier,
    int RefinedLegs,
    bool BoatWithParty = false,
    IReadOnlyList<SavedRangeWatch>? Watches = null,
    IReadOnlyList<SightingWatchState>? SightingStates = null,
    IReadOnlyList<SavedSightingWatch>? SightingWatches = null,
    IReadOnlyList<SavedTraceWatch>? TraceWatches = null,
    IReadOnlyList<FieldRoadState>? FieldRoads = null,
    IReadOnlyList<string>? KnownClosedCrossings = null,
    IReadOnlyList<ulong>? KnownClosedAreas = null,
    IReadOnlyList<SavedRoadDefinition>? PermanentRoads = null,
    IReadOnlyList<SavedRoadObstruction>? Obstructions = null)
{
    internal IReadOnlyList<SavedRangeWatch> SavedWatches => Watches ?? [];
    internal IReadOnlyList<SightingWatchState> SavedSightingStates => SightingStates ?? [];
    internal IReadOnlyList<SavedSightingWatch> SavedSightingWatches => SightingWatches ?? [];
    internal IReadOnlyList<SavedTraceWatch> SavedTraceWatches => TraceWatches ?? [];
    internal IReadOnlyList<FieldRoadState> SavedFieldRoads => FieldRoads ?? [];
    internal IReadOnlyList<string> SavedKnownClosedCrossings => KnownClosedCrossings ?? [];
    internal IReadOnlyList<ulong> SavedKnownClosedAreas => KnownClosedAreas ?? [];
    internal IReadOnlyList<SavedRoadDefinition> SavedPermanentRoads => PermanentRoads ?? [];
    internal IReadOnlyList<SavedRoadObstruction> SavedObstructions => Obstructions ?? [];

    internal static RoadTravelSaveSnapshot Empty { get; } = new(
        Clock: new ClockState(0d),
        Travel: null,
        Ranges: [],
        Meeting: null,
        Journeys: [],
        Roads: [],
        KnownClosedGates: [],
        Fatigue: 0d,
        Afloat: false,
        SledWithParty: false,
        WalkLoadMultiplier: 1d,
        RefinedLegs: 0,
        BoatWithParty: false,
        Watches: [],
        SightingStates: [],
        SightingWatches: [],
        TraceWatches: [],
        FieldRoads: [],
        KnownClosedCrossings: [],
        KnownClosedAreas: [],
        PermanentRoads: [],
        Obstructions: []);
}
