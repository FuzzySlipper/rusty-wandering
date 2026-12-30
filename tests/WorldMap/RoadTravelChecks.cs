using System.Buffers;
using System.Numerics;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Persistence;
using Rusty.Engine.Testing;
using RustyWorlds.Actors;
using RustyWorlds.Land;
using RustyWorlds.Noticing;
using RustyWorlds.Places;
using RustyWorlds.Roads;
using RustyWorlds.Time;
using RustyWorlds.Walking;
using ActorGround = RustyWorlds.Actors.Ground;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Focused verification of Wandering Years' <see cref="RustyWorlds.Roads"/> adoption (#13140, #13141, #13143, #13196):
/// multi-leg routing &amp; pricing, belief-vs-reality separation, mid-leg refreshes &amp; slice invariance, boat/river legs,
/// <see cref="RoadRanges"/> continuous contact &amp; hysteresis, <see cref="RoadMeetings"/> voluntary/forced offers &amp; persistence,
/// <see cref="Journeys.CouldCome"/> / <see cref="ICrossingRules.AlsoFits"/> room guards, and <see cref="ITravelRules.RefusesToGo"/>.
/// </summary>
internal static class RoadTravelChecks
{
    private const string Land = "land";
    private static readonly SaveIdentity Identity = new(TerrainGeneratorContract.CurrentVersion, 0x13196UL);

    internal static void Run(WorldMap? continent = null)
    {
        CheckMultiLegRoutingAndBoatModes();
        CheckBeliefVsPhysicalRealityAndReroute();
        CheckMidLegConditionRefreshAndSliceInvariance();
        CheckRoadRangesContinuousAndBarrierAndSave();
        CheckRoadMeetingsOfferPassAmbushAndPersistence();
        CheckCouldComeAndAlsoFitsRoomGuards();
        CheckRefusesToGoGuards();
        CheckWatchReconstructionAndPostLoadExitReentry();
        CheckWindingRiverReloadAndGeometryPreservation();
        CheckCampRestAdvancesRoadClockAndPricing();
        CheckMidTripRerouteAndReloadProgressTracking();
        CheckForecastFlipBranchSelection();
        CheckRoadSightingsTerrainVisibilityGapGlimpseAndLossFreeze();
        CheckRoadSightingsHiddenPartyNonLeakage();
        CheckRoadSightingsTracesAndWashedOutTrail();
        CheckRoadSightingsDatedDispatchAndSupersession();
        CheckFieldNetworkOpenGroundRoadJoinsCrossingsAndSave();
        CheckRoadObstructionsLiesAcrossTryAgainAndSave();
        if (continent is not null)
            CheckContinentalTrailsGraph(continent);
    }

    private static (ExpeditionRoads Roads, ActorId Player, Ledger<object, string> Ledger, Roster Roster, TestRosterRules RosterRules) CreateHarness(
        ExpeditionRoadsHooks hooks,
        double startWorldSeconds = 400d,
        ClockState? savedClock = null)
    {
        EntityStore store = new();
        store.Register(EngineComponentTypes.Transform);
        Ledger<object, string> ledger = new(new TestActorMaker());
        ActorId player = ledger.Know(ActorOrigin.Named("player"));
        TestRosterRules rosterRules = new();
        Roster roster = new(store, ledger, rosterRules);
        roster.Lived(startWorldSeconds);
        roster.Send(player, Whereabouts.At(new Spot(Land, Vector3.Zero)));
        roster.Place();
        ExpeditionRoads roads = new(player, ledger, roster, startWorldSeconds, hooks, savedClock, place: Land);
        rosterRules.GroundOverride = spot => roads.ResolveGroundOverride(spot);
        rosterRules.DirectedLookup = (who, _, moment) => roads.Journeys.Where(who, moment);
        rosterRules.RoomLookup = (who, near, body) => roads.ResolveJourneyRoom(who, near, body);
        return (roads, player, ledger, roster, rosterRules);
    }

    private static RoadTravelSaveSnapshot RoundTrip(RoadTravelSaveSnapshot snap)
    {
        RoadTravelCodec codec = new(Identity);
        ArrayBufferWriter<byte> writer = new();
        codec.Encode(in snap, writer);
        return codec.Decode(writer.WrittenSpan);
    }

    private static ExpeditionRoadGraph MakeGraph(
        Road[] roads,
        RoadJunction[] junctions,
        Dictionary<string, RoadProfile> profiles)
    {
        Dictionary<string, Road> byName = roads.ToDictionary(r => r.Name, StringComparer.Ordinal);
        return new ExpeditionRoadGraph(new RoadNetwork(roads, junctions), profiles, byName);
    }

    /// <summary>
    /// Multi-leg <see cref="RoadNetwork"/> routing &amp; pricing (#13140): read-only previews leave world/clock/fatigue untouched,
    /// rank primary + alternatives, and respect boat vs foot <see cref="LegMode"/> capabilities &amp; entry costs.
    /// </summary>
    private static void CheckMultiLegRoutingAndBoatModes()
    {
        ExpeditionRoadsHooks hooks = new()
        {
            ActualWeatherMultiplier = (_, _, _) => 1d,
            ForecastWeatherMultiplier = (_, _, _) => 1d,
            HungerPerWorldSecond = () => 0.02d,
        };
        (ExpeditionRoads roads, _, _, _, _) = CreateHarness(hooks, startWorldSeconds: 400d);

        // Diamond network:
        //   start (0,0) --[walk-east, 1000m]--> fork (1000,0)
        //   fork (1000,0) --[walk-high, ~1442m, slow 5 m/s]--> goal (2200,0)
        //   fork (1000,0) --[river-run, ~1216m, fast paddle 16 m/s, RequiresBoat, launch entry 0.25h]--> goal (2200,0)
        Road leg0 = new("walk-east", Land, [new(0, 0, 0), new(1000, 0, 0)]);
        Road walkHigh = new("walk-high", Land, [new(1000, 0, 0), new(1600, 0, 400), new(2200, 0, 0)]);
        Road riverRun = new("river-run", Land, [new(1000, 0, 0), new(1600, 0, -100), new(2200, 0, 0)]);

        Dictionary<string, RoadProfile> profiles = new(StringComparer.Ordinal)
        {
            [leg0.Name] = new(leg0.Name, LegMode.Walk, false, false, false, [new(0, leg0.Length, 8d, LegMode.Walk)]),
            [walkHigh.Name] = new(walkHigh.Name, LegMode.Walk, false, false, false, [new(0, walkHigh.Length, 5d, LegMode.Walk)]),
            [riverRun.Name] = new(riverRun.Name, LegMode.Paddle, RequiresBoat: true, RequiresUpstreamBoat: false, RequiresPortageBoat: false,
                [new(0, riverRun.Length, 16d, LegMode.Paddle)], LaunchEntryHours: 0.25d),
        };

        RoadJunction[] junctions =
        [
            new RoadJunction("fork", [new OnRoad(leg0, leg0.Length), new OnRoad(walkHigh, 0), new OnRoad(riverRun, 0)]),
            new RoadJunction("goal", [new OnRoad(walkHigh, walkHigh.Length), new OnRoad(riverRun, riverRun.Length)]),
        ];
        roads.UseGraph(MakeGraph([leg0, walkHigh, riverRun], junctions, profiles));

        OnRoad from = new(leg0, 0);
        OnRoad to = new(walkHigh, walkHigh.Length);

        // 1. On foot (no boat): only the walking path is traversable; preview is strictly read-only.
        double clockBefore = roads.Clock.Now;
        double fatigueBefore = roads.Fatigue;
        roads.ConfigureTransport(boat: null, boatWithParty: false, sledWithParty: false, walkLoadMultiplier: 1d);
        RouteChoices onFoot = roads.PreviewRoutes(from, to, maxRoutes: 3);
        Check.That(onFoot.HasRoute && onFoot.Best is not null, "on-foot multi-leg route exists");
        Check.Equal(1, onFoot.Options.Count, "boat-only leg is excluded without a boat");
        Check.That(onFoot.Best!.Legs.Select(l => l.Leg.Road.Name).SequenceEqual(["walk-east", "walk-high"]),
            "on-foot route picks walk-east -> walk-high");
        Check.Equal(clockBefore, roads.Clock.Now, "read-only route preview leaves clock untouched");
        Check.Equal(fatigueBefore, roads.Fatigue, "read-only route preview leaves fatigue untouched");
        Check.That(!roads.IsActive, "read-only route preview does not start travel");

        // 2. With a canoe: both paths are available; river-run wins as primary despite launch entry cost, walk-high is alternative.
        roads.ConfigureTransport(boat: Boats.Canoe, boatWithParty: true, sledWithParty: true, walkLoadMultiplier: 1.4d);
        RouteChoices withBoat = roads.PreviewRoutes(from, to, maxRoutes: 3);
        Check.Equal(2, withBoat.Options.Count, "with canoe both river and walking routes are offered");
        Check.That(withBoat.Best!.Legs.Select(l => l.Leg.Road.Name).SequenceEqual(["walk-east", "river-run"]),
            "faster river route ranks first when carrying a canoe");
        Check.That(withBoat.Options[1].Legs.Select(l => l.Leg.Road.Name).SequenceEqual(["walk-east", "walk-high"]),
            "walking high road remains offered as alternative");
        Check.That(withBoat.Best.Duration < withBoat.Options[1].Duration,
            $"boat primary ({withBoat.Best.Duration:F1}s) is faster than loaded walking alternative ({withBoat.Options[1].Duration:F1}s)");
        Check.That(withBoat.Best.CostOf(TravelConditionModel.FatigueCostKind) > 0d,
            "preview reports named fatigue cost");
        Check.That(withBoat.Best.CostOf(TravelConditionModel.HandlingCostKind) > 0d,
            "boat preview includes launch handling entry cost");

        // 3. Actually travel the multi-leg mixed walk+boat preview and verify junction transition & incurred costs.
        Check.That(roads.GoByPreview(withBoat.Best, destination: "Goal") is null, "setting out on mixed walk+boat preview succeeds");
        Check.That(roads.CurrentMode == LegMode.Walk, "trip starts on walking leg");
        TravelStep step = roads.AdvanceTravel(withBoat.Best.Duration + 10d);
        Check.Equal(TravelPhase.Arrived, step.Phase, "mixed walk+boat multi-leg trip arrives");
        Check.Equal(1, roads.LegTransitions.Count, "changed-leg hook fires once at the fork junction");
        Check.That(roads.LegTransitions[0].Contains("river-run", StringComparison.Ordinal),
            $"second leg transitioned onto river-run ({roads.LegTransitions[0]})");
        Check.That(roads.Travel.CostOf(TravelConditionModel.HandlingCostKind) > 0d, "incurred costs include boat handling entry cost");
        Check.That(roads.Travel.CostOf(TravelConditionModel.FatigueCostKind) > 0d, "incurred costs report fatigue");
        Check.That(roads.Travel.CostOf(TravelConditionModel.SatietyCostKind) > 0d, "incurred costs report satiety");

        // 4. BuildForTrip with real TravelRoute (mixed Walk + Paddle) produces valid previews.
        TravelRoute walkRoute = new("Port", [new(0, 0), new(500, 0), new(1000, 0)], [1.0, 1.0]);
        TravelRoute boatRoute = new("Port", [new(0, 0), new(200, 0), new(800, 0), new(1000, 0)], [0.4, 0.5, 0.4], 0,
            [LegMode.Walk, LegMode.Paddle, LegMode.Walk]);
        ExpeditionRoadGraph tripGraph = ExpeditionRoadNetwork.BuildForTrip(
            "Port", walkRoute, boatRoute, heightAt: (_, _) => 10d, place: Land);
        Check.That(tripGraph.StartPoint is not null && tripGraph.DestinationPoint is not null, "BuildForTrip provides start and goal OnRoad points");
        roads.UseGraph(tripGraph);
        RouteChoices tripChoices = roads.PreviewRoutes(tripGraph.StartPoint!.Value, tripGraph.DestinationPoint!.Value, maxRoutes: 3);
        Check.That(tripChoices.HasRoute && tripChoices.Options.Count >= 2,
            $"BuildForTrip offers both boat and walk alternatives ({tripChoices.Options.Count})");
    }

    /// <summary>
    /// Belief vs physical reality (#13140): unforecast storms and unknown closed crossings never leak into
    /// <see cref="WanderingRoutePolicy"/> previews; hitting a closed gate stops in <see cref="TravelPhase.Blocked"/>,
    /// updates <see cref="TravelKnowledge"/>, and reroutes around it while preserving elapsed time, distance, and incurred costs.
    /// </summary>
    private static void CheckBeliefVsPhysicalRealityAndReroute()
    {
        bool gateActuallyOpen = false;
        double actualWeather = 2.0d;
        double forecastWeather = 1.0d;
        int blockedCount = 0;

        ExpeditionRoadsHooks hooks = new()
        {
            ActualWeatherMultiplier = (_, _, _) => actualWeather,
            ForecastWeatherMultiplier = (_, _, _) => forecastWeather,
            IsGateActuallyOpen = (_, gate, _) => gate.Name != "bridge-gate" || gateActuallyOpen,
            OnBlocked = (_, _, _) => blockedCount++,
        };
        (ExpeditionRoads roads, _, _, _, _) = CreateHarness(hooks, startWorldSeconds: 400d);

        // Shortest route passes through bridge-gate at 400m on direct-road; detour branches off at 400m around the gate.
        Road direct = new("direct-road", Land, [new(0, 0, 0), new(400, 0, 0), new(1000, 0, 0)], [new Gate("bridge-gate", 400d)]);
        Road approach = new("detour-south", Land, [new(400, 0, 0), new(700, 0, 350), new(1000, 0, 0)]);
        Road bypass = new("detour-full", Land, [new(0, 0, 0), new(500, 0, 500), new(1000, 0, 0)]);

        Dictionary<string, RoadProfile> profiles = new(StringComparer.Ordinal)
        {
            [direct.Name] = new(direct.Name, LegMode.Walk, false, false, false, [new(0, direct.Length, 10d, LegMode.Walk)]),
            [approach.Name] = new(approach.Name, LegMode.Walk, false, false, false, [new(0, approach.Length, 10d, LegMode.Walk)]),
            [bypass.Name] = new(bypass.Name, LegMode.Walk, false, false, false, [new(0, bypass.Length, 10d, LegMode.Walk)]),
        };
        RoadJunction[] junctions =
        [
            new RoadJunction("origin", [new OnRoad(direct, 0), new OnRoad(bypass, 0)]),
            new RoadJunction("bridge-turn", [new OnRoad(direct, 400d), new OnRoad(approach, 0)]),
            new RoadJunction("town", [new OnRoad(direct, direct.Length), new OnRoad(approach, approach.Length), new OnRoad(bypass, bypass.Length)]),
        ];
        roads.UseGraph(MakeGraph([direct, approach, bypass], junctions, profiles));

        OnRoad start = new(direct, 0);
        OnRoad dest = new(direct, direct.Length);

        // Preview MUST reflect player belief (clear forecast weather, unknown bridge gate assumed open).
        RouteChoices blindPreview = roads.PreviewRoutes(start, dest, maxRoutes: 2);
        Check.That(blindPreview.HasRoute && blindPreview.Best!.Legs[0].Leg.Road.Name == "direct-road",
            "blind preview routes straight through unknown closed gate");
        Check.That(Math.Abs(blindPreview.Best!.Duration - 100d) < 1e-3,
            $"preview uses forecast weather (100s at 10 m/s), not unforecast storm ({blindPreview.Best.Duration:F2}s)");

        // Travelling actually encounters 2x storm slowness AND stops at the shut gate at 400m.
        Check.That(roads.GoByPreview(blindPreview.Best, destination: "Town") is null, "setting out succeeds");
        TravelStep hitGate = roads.AdvanceTravel(500d);
        Check.Equal(TravelPhase.Blocked, hitGate.Phase, "actual travel stops at unknown closed gate");
        Check.Equal(1, blockedCount, "OnBlocked fires once");
        Check.That(Math.Abs(roads.Travel.Distance - 400d) < 1e-3, $"stopped right at gate 400m ({roads.Travel.Distance:F2})");
        // Under 2x storm slowness, 400m at 5 m/s takes 80s (vs 40s forecast)!
        Check.That(Math.Abs(roads.Travel.Elapsed - 80d) < 1e-2, $"unforecast 2x storm doubled actual travel time to 80s ({roads.Travel.Elapsed:F2}s)");
        Check.That(roads.Knowledge.KnowsClosed("bridge-gate", out _), "hitting the gate teaches TravelKnowledge it is closed");

        double elapsedBeforeReroute = roads.Travel.Elapsed;
        double distanceBeforeReroute = roads.Travel.Distance;
        double fatigueBeforeReroute = roads.Travel.CostOf(TravelConditionModel.FatigueCostKind);

        // Now re-plan from CurrentPoint: TravelKnowledge avoids bridge-gate and takes detour-south!
        OnRoad blockedAt = roads.Travel.CurrentPoint!.Value;
        RouteChoices rerouted = roads.PreviewRoutes(blockedAt, dest, maxRoutes: 2);
        Check.That(rerouted.HasRoute, "detour route found from blocked gate");
        Check.That(rerouted.Best!.Legs.All(l => l.Leg.Road.Name != "direct-road"),
            $"reroute avoids known closed bridge-gate ({string.Join("->", rerouted.Best.Legs.Select(l => l.Leg.Road.Name))})");

        Check.That(roads.Travel.Reroute(rerouted.Best, resume: true, destination: "Town") is null, "Reroute succeeds");
        TravelStep finished = roads.AdvanceTravel(1000d);
        Check.Equal(TravelPhase.Arrived, finished.Phase, "rerouted trip arrives at town");
        Check.That(roads.Travel.Elapsed > elapsedBeforeReroute + 100d, "elapsed time accumulated continuously across reroute");
        Check.That(roads.Travel.Distance > distanceBeforeReroute + 600d, "distance accumulated continuously across reroute");
        Check.That(roads.Travel.CostOf(TravelConditionModel.FatigueCostKind) > fatigueBeforeReroute,
            "incurred costs accumulated continuously across reroute");
    }

    /// <summary>
    /// Mid-leg condition refreshes (#13140): crossing nightfall, weather shifts, and fatigue exhaustion produces
    /// identical outcomes whether advanced in one big step, many tiny slices, varied playback, or save/reloaded mid-stretch.
    /// </summary>
    private static void CheckMidLegConditionRefreshAndSliceInvariance()
    {
        // Day is 1200s (0..1200): Night begins at hour 21 (dayFrac 0.875 = 1050s) and ends at hour 5 (dayFrac 0.20833 = 250s).
        // Start at 1000s (hour 20, daytime) with fatigue 0.90 so BOTH nightfall (1050s) AND exhaustion (1050s) hit mid-leg!
        const double StartSec = 1000d;
        Road highway = new("highway", Land, [new(0, 0, 0), new(2000, 0, 0)]);
        RoadProfile profile = new("highway", LegMode.Walk, false, false, false, [new(0, highway.Length, 10d, LegMode.Walk)]);

        ExpeditionRoads MakeRun()
        {
            ExpeditionRoadsHooks hooks = new()
            {
                ActualWeatherMultiplier = (_, _, hours) => hours >= 21.5d ? 1.5d : 1.0d,
                ForecastWeatherMultiplier = (_, _, hours) => hours >= 21.5d ? 1.5d : 1.0d,
                HungerPerWorldSecond = () => 0.025d,
            };
            (ExpeditionRoads r, _, _, _, _) = CreateHarness(hooks, startWorldSeconds: StartSec);
            r.UseGraph(MakeGraph([highway], [], new Dictionary<string, RoadProfile>(StringComparer.Ordinal) { [highway.Name] = profile }));
            r.SetFatigue(0.90d);
            RoutePreview preview = r.PreviewRoutes(new OnRoad(highway, 0), new OnRoad(highway, highway.Length)).Best!;
            Check.That(r.GoByPreview(preview, destination: "Far") is null, "mid-leg run sets out");
            return r;
        }

        // Run A: one single large Advance.
        ExpeditionRoads big = MakeRun();
        TravelStep bigStep = big.AdvanceTravel(5000d);
        Check.Equal(TravelPhase.Arrived, bigStep.Phase, "single-advance run arrives");

        // Run B: many small 7.3s slices.
        ExpeditionRoads sliced = MakeRun();
        int guard = 0;
        while (sliced.Travel.Phase == TravelPhase.Moving && ++guard < 2000)
            sliced.AdvanceTravel(7.3d);
        Check.Equal(TravelPhase.Arrived, sliced.Travel.Phase, "small-slice run arrives");

        // Run C: variable playback speeds via Step().
        ExpeditionRoads stepped = MakeRun();
        double[] playbacks = [12.5d, 37.5d, 75d, 25d];
        guard = 0;
        while (stepped.Travel.Phase == TravelPhase.Moving && ++guard < 2000)
        {
            stepped.Travel.Playback = playbacks[guard % playbacks.Length];
            stepped.StepTravel(0.25d);
        }
        Check.Equal(TravelPhase.Arrived, stepped.Travel.Phase, "variable-playback Step run arrives");

        // Run D: save + codec round-trip + restore mid-stretch, then finish.
        ExpeditionRoads reloaded = MakeRun();
        reloaded.AdvanceTravel(110d); // past nightfall & exhaustion, mid-stretch!
        Check.Equal(TravelPhase.Moving, reloaded.Travel.Phase, "save occurs strictly mid-stretch");
        RoadTravelSaveSnapshot saved = RoundTrip(reloaded.SaveSnapshot());
        ExpeditionRoadsHooks reloadHooks = new()
        {
            ActualWeatherMultiplier = (_, _, hours) => hours >= 21.5d ? 1.5d : 1.0d,
            ForecastWeatherMultiplier = (_, _, hours) => hours >= 21.5d ? 1.5d : 1.0d,
            HungerPerWorldSecond = () => 0.025d,
        };
        (ExpeditionRoads resumed, _, _, _, _) = CreateHarness(reloadHooks, startWorldSeconds: saved.Clock.Now, savedClock: saved.Clock);
        resumed.RestoreSnapshot(saved);
        resumed.AdvanceTravel(5000d);
        Check.Equal(TravelPhase.Arrived, resumed.Travel.Phase, "reloaded mid-stretch run arrives");

        // All 4 runs must match in Elapsed, Distance, Fatigue, and IncurredCosts!
        const double Tol = 1e-2;
        foreach ((string name, ExpeditionRoads other) in new[] { ("sliced", sliced), ("stepped", stepped), ("reloaded", resumed) })
        {
            Check.That(Math.Abs(big.Travel.Elapsed - other.Travel.Elapsed) < Tol,
                $"{name} elapsed matches single-advance ({big.Travel.Elapsed:F4} vs {other.Travel.Elapsed:F4})");
            Check.That(Math.Abs(big.Travel.Distance - other.Travel.Distance) < Tol,
                $"{name} distance matches single-advance ({big.Travel.Distance:F4} vs {other.Travel.Distance:F4})");
            Check.That(Math.Abs(big.Fatigue - other.Fatigue) < Tol,
                $"{name} fatigue matches single-advance ({big.Fatigue:F4} vs {other.Fatigue:F4})");
            Check.That(Math.Abs(big.Travel.CostOf(TravelConditionModel.SatietyCostKind) - other.Travel.CostOf(TravelConditionModel.SatietyCostKind)) < Tol,
                $"{name} satiety cost matches single-advance");
        }

        // Dynamic live RefreshCondition() when unexpected weather strikes mid-leg slows immediately.
        double liveWeather = 1.0d;
        ExpeditionRoadsHooks refreshHooks = new()
        {
            ActualWeatherMultiplier = (_, _, _) => liveWeather,
            ForecastWeatherMultiplier = (_, _, _) => 1.0d,
        };
        (ExpeditionRoads dynamicRun, _, _, _, _) = CreateHarness(refreshHooks, startWorldSeconds: 400d);
        dynamicRun.UseGraph(MakeGraph([highway], [], new Dictionary<string, RoadProfile>(StringComparer.Ordinal) { [highway.Name] = profile }));
        Check.That(dynamicRun.GoByPreview(dynamicRun.PreviewRoutes(new(highway, 0), new(highway, highway.Length)).Best!) is null,
            "dynamic refresh trip sets out");
        dynamicRun.AdvanceTravel(50d);
        double speedBefore = dynamicRun.Travel.Course!.Value.Speed;
        liveWeather = 2.5d;
        dynamicRun.RefreshCondition();
        double speedAfter = dynamicRun.Travel.Course!.Value.Speed;
        Check.That(speedAfter < speedBefore * 0.5d, $"RefreshCondition slowed live speed immediately ({speedBefore:F2} -> {speedAfter:F2})");
    }

    /// <summary>
    /// <see cref="RoadRanges"/> continuous pairwise tracking (#13141): detects entry/exit across bends &amp; single long jumps,
    /// honours <see cref="RangeWatch.ExitRange"/> hysteresis, respects <see cref="IRangeRules.MayMeet"/> barriers,
    /// and restores inside an active interval without firing a duplicate Enter.
    /// </summary>
    private static void CheckRoadRangesContinuousAndBarrierAndSave()
    {
        bool barrierBlocks = false;
        ExpeditionRoadsHooks hooks = new()
        {
            MayMeet = (_, _, _, _) => !barrierBlocks,
            DecideContact = _ => MeetingDecision.Pass,
        };
        (ExpeditionRoads roads, ActorId player, Ledger<object, string> ledger, Roster roster, _) = CreateHarness(hooks, startWorldSeconds: 400d);

        // Bent road: east 500m, then north 500m.
        Road bent = new("bent-road", Land, [new(0, 0, 0), new(500, 0, 0), new(500, 0, 500)]);
        RoadProfile bentProfile = new("bent-road", LegMode.Walk, false, false, false, [new(0, bent.Length, 10d, LegMode.Walk)]);
        roads.RegisterRoad(bent, bentProfile);

        // Caravan travels forward along the same bent road at 2 m/s starting ahead at 100m (player overtakes at 10 m/s!).
        ActorId driver = ledger.Know(ActorOrigin.Named("caravan-driver"));
        roster.Send(driver, Whereabouts.At(new Spot(Land, new Vector3(100, 0, 0))));
        roster.Place();
        Road caravanRoad = new("caravan-road", Land, [new(100, 0, 0), new(500, 0, 0), new(500, 0, 500)]);
        RoadProfile caravanProfile = new("caravan-road", LegMode.Walk, false, false, false, [new(0, caravanRoad.Length, 2d, LegMode.Walk)]);
        roads.RegisterRoad(caravanRoad, caravanProfile);
        Journey caravan = roads.Journeys.SetOut("caravan-1", caravanRoad, speed: 2d, driver);

        roads.Ranges.Watch(new RangeWatch("sight-1",
            RoadSubject.Of("player", roads.Travel, player),
            RoadSubject.Of(caravan.Name, roads.Journeys, caravan.Name, driver),
            range: 20d, kind: "sight", exitRange: 30d));

        // 1. Single long jump leaps completely past both entry (around 10s) and exit (around 16.25s)!
        Check.That(roads.Travel.SetOut(bent, RoadDirection.Forward, speed: 10d, startMetres: 0) is null, "player sets out to overtake");
        roads.AdvanceTravel(40d);
        Check.Equal(2, roads.RangeEvents.Count, "single long advance detects both Entered and Exited transitions");
        Check.That(roads.RangeEvents[0].Event == RangeEventKind.Enter && roads.RangeEvents[1].Event == RangeEventKind.Exit, "transitions occur in Enter -> Exit order");
        Check.That(roads.RangeEvents[0].At < roads.RangeEvents[1].At, "Enter timestamp strictly precedes Exit");
        // Verify hysteresis: exit happened at ~30m (ExitRange), not 20m (Range): delta t ~ (20+30)/8 = 6.25s.
        double insideSpan = roads.RangeEvents[1].At - roads.RangeEvents[0].At;
        Check.That(insideSpan > 5.5d && insideSpan < 7.0d, $"hysteresis keeps contact until ExitRange 30m (span={insideSpan:F2}s)");

        // 2. Barrier blocks contact: MayMeet = false produces zero range events.
        (ExpeditionRoads blockedRoads, ActorId player2, Ledger<object, string> ledger2, Roster roster2, _) = CreateHarness(hooks, startWorldSeconds: 400d);
        barrierBlocks = true;
        blockedRoads.RegisterRoad(bent, bentProfile);
        blockedRoads.RegisterRoad(caravanRoad, caravanProfile);
        ActorId driver2 = ledger2.Know(ActorOrigin.Named("caravan-driver-2"));
        roster2.Send(driver2, Whereabouts.At(new Spot(Land, new Vector3(100, 0, 0))));
        roster2.Place();
        Journey caravan2 = blockedRoads.Journeys.SetOut("caravan-2", caravanRoad, speed: 2d, driver2);
        blockedRoads.Ranges.Watch(new RangeWatch("sight-blocked",
            RoadSubject.Of("player", blockedRoads.Travel, player2),
            RoadSubject.Of(caravan2.Name, blockedRoads.Journeys, caravan2.Name, driver2),
            range: 20d, kind: "sight", exitRange: 30d));
        blockedRoads.Travel.SetOut(bent, RoadDirection.Forward, speed: 10d, startMetres: 0);
        blockedRoads.AdvanceTravel(40d);
        Check.Equal(0, blockedRoads.RangeEvents.Count, "MayMeet barrier prevents range contact events");
        barrierBlocks = false;

        // 3. Save & restore while INSIDE active range interval: no duplicate Enter, Exit fires cleanly afterward.
        (ExpeditionRoads saveRoads, ActorId player3, Ledger<object, string> ledger3, Roster roster3, _) = CreateHarness(hooks, startWorldSeconds: 400d);
        saveRoads.RegisterRoad(bent, bentProfile);
        saveRoads.RegisterRoad(caravanRoad, caravanProfile);
        ActorId driver3 = ledger3.Know(ActorOrigin.Named("caravan-driver-3"));
        roster3.Send(driver3, Whereabouts.At(new Spot(Land, new Vector3(100, 0, 0))));
        roster3.Place();
        Journey caravan3 = saveRoads.Journeys.SetOut("caravan-3", caravanRoad, speed: 2d, driver3);
        saveRoads.Ranges.Watch(new RangeWatch("sight-save",
            RoadSubject.Of("player", saveRoads.Travel, player3),
            RoadSubject.Of(caravan3.Name, saveRoads.Journeys, caravan3.Name, driver3),
            range: 20d, kind: "sight", exitRange: 30d));
        saveRoads.Travel.SetOut(bent, RoadDirection.Forward, speed: 10d, startMetres: 0);
        saveRoads.AdvanceTravel(12.5d); // right at overtaking point (inside 20m!)
        Check.Equal(1, saveRoads.RangeEvents.Count, "entered range before save");
        Check.That(saveRoads.Ranges.IsInRange("sight-save"), "watch reports in-range before save");

        RoadTravelSaveSnapshot snap = RoundTrip(saveRoads.SaveSnapshot());
        (ExpeditionRoads restored, ActorId player4, Ledger<object, string> ledger4, Roster roster4, _) = CreateHarness(hooks, startWorldSeconds: snap.Clock.Now, savedClock: snap.Clock);
        ActorId driver4 = ledger4.Know(ActorOrigin.Named("caravan-driver-3"));
        Check.Equal(driver3, driver4, "deterministic ActorId matches across fresh harness");
        roster4.Send(driver4, Whereabouts.At(new Spot(Land, new Vector3(100, 0, 0))));
        roster4.Place();
        restored.RestoreSnapshot(snap);
        restored.Ranges.Watch(new RangeWatch("sight-save",
            RoadSubject.Of("player", restored.Travel, player4),
            RoadSubject.Of("caravan-3", restored.Journeys, "caravan-3", driver4),
            range: 20d, kind: "sight", exitRange: 30d));
        restored.Ranges.Restore(snap.Ranges);
        Check.That(restored.Ranges.IsInRange("sight-save"), "restored watch stays in-range");
        restored.AdvanceTravel(20d);
        Check.Equal(1, restored.RangeEvents.Count, "resuming inside range emits ONLY the Exit event (no duplicate Enter)");
        Check.That(restored.RangeEvents[0].Event == RangeEventKind.Exit, "single post-reload event is Exit");
    }

    /// <summary>
    /// <see cref="RoadMeetings"/> voluntary offer, pass, forced ambush, and save/reload across choice, mid-load, and after parting (#13143).
    /// </summary>
    private static void CheckRoadMeetingsOfferPassAmbushAndPersistence()
    {
        bool groundReady = true;
        bool forcedMode = false;
        int offeredCount = 0;
        int passedCount = 0;
        int metCount = 0;

        ExpeditionRoadsHooks MakeHooks() => new()
        {
            ArrivalReady = (_, _) => groundReady,
            DecideContact = e => forcedMode
                ? MeetingDecision.MeetNow("Raiders block the trail!")
                : MeetingDecision.Offer($"Meet {e.Second.Id}?"),
            OnMeetingOffered = _ => offeredCount++,
            OnMeetingPassed = _ => passedCount++,
            OnMeetingMet = (_, _) => metCount++,
        };

        Road straight = new("trade-road", Land, [new(0, 0, 0), new(1000, 0, 0)]);
        RoadProfile straightProfile = new("trade-road", LegMode.Walk, false, false, false, [new(0, straight.Length, 10d, LegMode.Walk)]);
        Road oncomingRoad = new("oncoming-road", Land, [new(400, 0, 0), new(0, 0, 0)]);
        RoadProfile oncomingProfile = new("oncoming-road", LegMode.Walk, false, false, false, [new(0, oncomingRoad.Length, 10d, LegMode.Walk)]);

        // 1. Voluntary Offer -> Pass -> resume through same contact without re-offering.
        (ExpeditionRoads roads, ActorId player, Ledger<object, string> ledger, Roster roster, _) = CreateHarness(MakeHooks(), startWorldSeconds: 400d);
        roads.RegisterRoad(straight, straightProfile);
        roads.RegisterRoad(oncomingRoad, oncomingProfile);
        ActorId trader = ledger.Know(ActorOrigin.Named("trader"));
        roster.Send(trader, Whereabouts.At(new Spot(Land, new Vector3(400, 0, 0))));
        roster.Place();
        Journey caravan = roads.Journeys.SetOut("trader-wagon", oncomingRoad, speed: 10d, trader);
        roads.Ranges.Watch(new RangeWatch("meet-trader",
            RoadSubject.Of("player", roads.Travel, player),
            RoadSubject.Of(caravan.Name, roads.Journeys, caravan.Name, trader),
            range: 16d, kind: "contact", exitRange: 24d));

        roads.Travel.SetOut(straight, RoadDirection.Forward, speed: 10d, startMetres: 0);
        roads.AdvanceTravel(40d);
        Check.Equal(1, offeredCount, "voluntary contact raises MeetingOffer");
        Check.That(roads.Meetings.Offer is { Forced: false }, "offer is open and voluntary");
        Check.Equal(TravelPhase.Paused, roads.Travel.Phase, "contact pauses road travel");
        Check.That(roads.Meetings.WhyNotGo is null, "voluntary offer does not refuse going on");

        // Save/restore while choice is open!
        RoadTravelSaveSnapshot openSnap = RoundTrip(roads.SaveSnapshot());
        Check.That(openSnap.Meeting is { Forced: false, OtherId: "trader-wagon" }, "open MeetingOffer survives codec round-trip");

        // Passing clears the offer and resuming continues through the remaining contact without re-offering.
        Check.That(roads.Meetings.Pass(), "Pass() succeeds on voluntary offer");
        Check.Equal(1, passedCount, "OnMeetingPassed fires once");
        Check.That(roads.Travel.Resume(out string? resumeWhy) && resumeWhy is null, "Resume succeeds after Pass()");
        roads.AdvanceTravel(40d);
        Check.Equal(1, offeredCount, "no duplicate offer fires during the same contact after passing");

        // 2. Forced ambush (MeetNow): immediately initiates step-down; when blocked by NoRoom, blocks Pass, Resume, Wait,
        //    Reverse, Reroute, and plain StepDown via WhyNotGo until met; and mid-load crossing persists across reload!
        forcedMode = true;
        groundReady = true;
        bool ambushDriverRoom = false;
        offeredCount = 0;
        metCount = 0;
        ExpeditionRoadsHooks MakeAmbushHooks() => new()
        {
            ArrivalReady = (_, _) => groundReady,
            FindJourneyRoom = (_, near, _) => ambushDriverRoom ? near : null,
            DecideContact = _ => MeetingDecision.MeetNow("Raiders block the trail!"),
            OnMeetingOffered = _ => offeredCount++,
            OnMeetingMet = (_, _) => metCount++,
        };

        (ExpeditionRoads ambush, ActorId p2, Ledger<object, string> l2, Roster r2, _) = CreateHarness(MakeAmbushHooks(), startWorldSeconds: 400d);
        ambush.RegisterRoad(straight, straightProfile);
        ambush.RegisterRoad(oncomingRoad, oncomingProfile);
        ActorId raider = l2.Know(ActorOrigin.Named("raider"));
        r2.Send(raider, Whereabouts.At(new Spot(Land, new Vector3(400, 0, 0))));
        r2.Place();
        Journey raiders = ambush.Journeys.SetOut("raider-band", oncomingRoad, speed: 10d, raider);
        ambush.Ranges.Watch(new RangeWatch("meet-raiders",
            RoadSubject.Of("player", ambush.Travel, p2),
            RoadSubject.Of(raiders.Name, ambush.Journeys, raiders.Name, raider),
            range: 16d, kind: "contact", exitRange: 24d));

        ambush.Travel.SetOut(straight, RoadDirection.Forward, speed: 10d, startMetres: 0);
        ambush.AdvanceTravel(40d);
        ambush.StepLanding(); // fails with NoRoom because ambushDriverRoom == false, keeping Forced offer open!
        Check.That(ambush.Meetings.Offer is { Forced: true }, "forced ambush keeps forced MeetingOffer open after NoRoom");
        Check.That(!ambush.Travel.IsSteppingDown, "failed NoRoom ended the landing attempt while keeping offer forced");
        Check.That(ambush.Meetings.WhyNotGo is not null, "forced ambush populates WhyNotGo");
        Check.That(!ambush.Meetings.Pass(), "Pass() is refused for forced ambush");
        Check.That(!ambush.Travel.Resume(out string? whyResume) && whyResume is not null, "Resume() is refused during forced ambush");
        Check.That(ambush.Travel.Wait(10d) is not null, "Wait() is refused during forced ambush");
        Check.That(ambush.Travel.Reverse(resume: true) is not null, "Reverse() is refused during forced ambush");
        Check.That(ambush.Travel.Reroute([new RouteLeg(straight, 0, 1000, RoadDirection.Forward)], resume: true) is not null, "Reroute() is refused during forced ambush");
        Check.That(ambush.Travel.StepDown() is not null, "plain StepDown() is refused during forced ambush");

        // Now clear driver room but make ground unready so AcceptMeeting enters mid-load, then save & reload!
        ambushDriverRoom = true;
        groundReady = false;
        Check.That(ambush.AcceptMeeting() is null, "AcceptMeeting starts step-down landing for forced ambush");
        ambush.StepLanding();
        Check.That(ambush.Travel.IsSteppingDown && ambush.Travel.HoldsLoading, "landing waits while ground is not ready");

        RoadTravelSaveSnapshot midLoadSnap = RoundTrip(ambush.SaveSnapshot());
        Check.That(midLoadSnap.Travel?.Landing is not null && midLoadSnap.Meeting is { Forced: true },
            "mid-load interrupted landing and forced MeetingOffer both persist cleanly");

        // Restore mid-load into a fresh ExpeditionRoads, re-register watch, and finish once groundReady flips true!
        (ExpeditionRoads restoredAmbush, ActorId p3, Ledger<object, string> l3, Roster r3, _) = CreateHarness(MakeAmbushHooks(), startWorldSeconds: midLoadSnap.Clock.Now, savedClock: midLoadSnap.Clock);
        ActorId raider3 = l3.Know(ActorOrigin.Named("raider"));
        r3.Send(raider3, Whereabouts.At(new Spot(Land, new Vector3(400, 0, 0))));
        r3.Place();
        restoredAmbush.RestoreSnapshot(midLoadSnap);
        restoredAmbush.Ranges.Watch(new RangeWatch("meet-raiders",
            RoadSubject.Of("player", restoredAmbush.Travel, p3),
            RoadSubject.Of("raider-band", restoredAmbush.Journeys, "raider-band", raider3),
            range: 16d, kind: "contact", exitRange: 24d));
        restoredAmbush.Ranges.Restore(midLoadSnap.Ranges);
        Check.That(restoredAmbush.Travel.IsSteppingDown, "restored travel remembers pending landing");
        groundReady = true;
        restoredAmbush.StepLanding();
        Check.Equal(1, metCount, "resumed mid-load crossing completes and fires OnMeetingMet");
        Check.That(!restoredAmbush.IsActive, "player has stepped down off the road");
        Check.That(restoredAmbush.Meetings.Offer is null, "meeting offer cleared upon landing");
        Check.Equal(Presence.Awake, r3.PresenceOf(raider3), "met journey driver is awake in live play");
    }

    /// <summary>
    /// <see cref="Journeys.CouldCome"/> + <see cref="ICrossingRules.AlsoFits"/> room guards (#13143):
    /// blocks landing with <see cref="TripOutcome.NoRoom"/> before moving anyone when driver room is blocked or landing
    /// spot violates approach side, then succeeds once room clears.
    /// </summary>
    private static void CheckCouldComeAndAlsoFitsRoomGuards()
    {
        bool driverRoomAvailable = false;
        bool wrongApproachSide = false;
        TripEnd? lastFailure = null;
        int metCount = 0;

        ExpeditionRoadsHooks hooks = new()
        {
            ArrivalReady = (_, _) => true,
            FindLandingRoom = (_, near, _) => wrongApproachSide
                ? near with { Feet = new Vector3(near.Feet.X + 400f, near.Feet.Y, near.Feet.Z) } // past the other traveller!
                : near,
            FindJourneyRoom = (_, near, _) => driverRoomAvailable ? near : null,
            DecideContact = _ => MeetingDecision.Offer("Meet courier?"),
            OnLandingFailed = end => lastFailure = end,
            OnMeetingMet = (_, _) => metCount++,
        };

        (ExpeditionRoads roads, ActorId player, Ledger<object, string> ledger, Roster roster, _) = CreateHarness(hooks, startWorldSeconds: 400d);
        Road road = new("post-road", Land, [new(0, 0, 0), new(1000, 0, 0)]);
        RoadProfile prof = new("post-road", LegMode.Walk, false, false, false, [new(0, road.Length, 10d, LegMode.Walk)]);
        Road otherRoad = new("courier-road", Land, [new(400, 0, 0), new(0, 0, 0)]);
        RoadProfile otherProf = new("courier-road", LegMode.Walk, false, false, false, [new(0, otherRoad.Length, 10d, LegMode.Walk)]);
        roads.RegisterRoad(road, prof);
        roads.RegisterRoad(otherRoad, otherProf);

        ActorId courier = ledger.Know(ActorOrigin.Named("courier"));
        roster.Send(courier, Whereabouts.At(new Spot(Land, new Vector3(400, 0, 0))));
        roster.Place();
        Journey journey = roads.Journeys.SetOut("courier-1", otherRoad, speed: 10d, courier);
        roads.Ranges.Watch(new RangeWatch("meet-courier",
            RoadSubject.Of("player", roads.Travel, player),
            RoadSubject.Of(journey.Name, roads.Journeys, journey.Name, courier),
            range: 16d, kind: "contact", exitRange: 24d));

        roads.Travel.SetOut(road, RoadDirection.Forward, speed: 10d, startMetres: 0);
        roads.AdvanceTravel(40d);
        Check.That(roads.Meetings.Offer is not null, "courier meeting offer opened");

        // 1. Driver room blocked -> CouldCome == false -> AlsoFits returns courier -> TripOutcome.NoRoom before anyone moves!
        Check.That(!roads.Journeys.CouldCome(journey), "Journeys.CouldCome returns false when driver has no room");
        double metresBefore = roads.Travel.At(roads.Clock.Now);
        Check.That(roads.AcceptMeeting() is null, "AcceptMeeting initiates crossing check");
        roads.StepLanding();
        Check.That(lastFailure is { How: TripOutcome.NoRoom } && lastFailure.Value.Who == courier,
            $"blocked driver room fails landing with NoRoom attributing driver ({lastFailure})");
        Check.That(roads.IsActive && Math.Abs(roads.Travel.At(roads.Clock.Now) - metresBefore) < 1e-6,
            "failed NoRoom leaves player on road at exact same metres");
        Check.That(roads.Meetings.Offer is not null, "failed NoRoom keeps meeting offer open for retry");
        Check.That(!journey.InPlay, "failed NoRoom leaves journey off live ground");
        Check.Equal(0, metCount, "OnMeetingMet did not fire on NoRoom");

        // 2. Wrong approach side -> Room returns null via IsOnApproachSide -> TripOutcome.NoRoom before anyone moves!
        driverRoomAvailable = true;
        wrongApproachSide = true;
        lastFailure = null;
        Check.That(roads.AcceptMeeting() is null, "AcceptMeeting initiates approach-side check");
        roads.StepLanding();
        Check.That(lastFailure is { How: TripOutcome.NoRoom }, $"wrong approach side rejected with NoRoom ({lastFailure})");
        Check.That(roads.IsActive && !journey.InPlay, "wrong approach side leaves player and courier unmoved");

        // 3. Once both clear, retry succeeds and places player + courier cleanly!
        wrongApproachSide = false;
        lastFailure = null;
        Check.That(roads.AcceptMeeting() is null, "retry AcceptMeeting begins cleanly");
        roads.StepLanding();
        Check.Equal(1, metCount, "cleared landing succeeds and fires OnMeetingMet");
        Check.That(!roads.IsActive && journey.InPlay, "player stepped down and courier came into live play");
    }

    /// <summary>
    /// <see cref="ITravelRules.RefusesToGo"/> (#13143): refuses setting out while a threat (strike/shot/fuse) is active
    /// without mutating clock, roster, or travel state, then allows setting out once clear.
    /// </summary>
    private static void CheckRefusesToGoGuards()
    {
        string? threatReason = "Cannot set out while a blow is under way.";
        ExpeditionRoadsHooks hooks = new()
        {
            RefusesSettingOut = () => threatReason,
        };
        (ExpeditionRoads roads, _, _, _, _) = CreateHarness(hooks, startWorldSeconds: 500d);
        Road road = new("guard-road", Land, [new(0, 0, 0), new(600, 0, 0)]);
        RoadProfile prof = new(road.Name, LegMode.Walk, false, false, false, [new(0, road.Length, 10d, LegMode.Walk)]);
        roads.UseGraph(MakeGraph([road], [], new Dictionary<string, RoadProfile>(StringComparer.Ordinal) { [road.Name] = prof }));
        RoutePreview preview = roads.PreviewRoutes(new(road, 0), new(road, 600)).Best!;

        Check.Equal(threatReason, roads.Travel.WhyNotGo(), "WhyNotGo reports live setting-out threat");
        string? refused = roads.GoByPreview(preview);
        Check.Equal(threatReason, refused, "GoByPreview refuses setting out with exact message");
        Check.That(!roads.IsActive && Math.Abs(roads.Clock.Now - 500d) < 1e-9,
            "refused SetOut leaves travel inactive and clock unchanged");

        threatReason = "Cannot set out while a lit powder fuse is burning.";
        Check.Equal(threatReason, roads.GoByPreview(preview), "lit powder fuse refuses setting out");

        threatReason = null;
        Check.That(roads.Travel.WhyNotGo() is null, "WhyNotGo clears once blow/fuse finishes");
        Check.That(roads.GoByPreview(preview) is null && roads.IsActive, "setting out succeeds once threat clears");
    }

    /// <summary>
    /// R13196-1: <see cref="ExpeditionRoads.LaunchRoadTraveller"/> registers live watches that persist across save/reload
    /// and automatically resume on <see cref="ExpeditionRoads.RestoreSnapshot"/> without re-registering watches in test code,
    /// firing post-load Exit and post-load re-Enter cleanly.
    /// </summary>
    private static void CheckWatchReconstructionAndPostLoadExitReentry()
    {
        int offered = 0;
        ExpeditionRoadsHooks MakeHooks() => new()
        {
            DecideContact = entered =>
                string.Equals(entered.Kind, "contact", StringComparison.Ordinal)
                    ? MeetingDecision.Offer($"Meet {entered.Second.Id}?")
                    : MeetingDecision.Pass,
            OnMeetingOffered = _ => offered++,
        };

        Road playerRoad = new("east-road", Land, [new(0, 0, 0), new(1200, 0, 0)]);
        RoadProfile playerProfile = new(playerRoad.Name, LegMode.Walk, false, false, false, [new(0, playerRoad.Length, 10d, LegMode.Walk)]);
        Road traderRoad = new("trader-road", Land, [new(400, 0, 0), new(0, 0, 0)]);

        (ExpeditionRoads roads, _, Ledger<object, string> ledger, _, _) = CreateHarness(MakeHooks(), startWorldSeconds: 400d);
        roads.RegisterRoad(playerRoad, playerProfile);
        ActorId trader = ledger.Know(ActorOrigin.Named("road:wayfarer:unit"));
        roads.LaunchRoadTraveller("wayfarer:unit", "a road trader", traderRoad, speed: 4d, trader, hostile: false, patrolLoop: true, contactRange: 20d, contactExitRange: 34d);
        Check.That(roads.Ranges.Watches.Count >= 1 && roads.Journeys.All.Count == 1, "LaunchRoadTraveller registers journey and live watch");

        roads.Travel.SetOut(playerRoad, RoadDirection.Forward, speed: 10d, startMetres: 0d);
        roads.AdvanceTravel(40d);
        Check.Equal(1, offered, "initial contact opens voluntary MeetingOffer");
        Check.That(roads.Meetings.Offer is { WatchId: "contact:wayfarer:unit", Forced: false }, "contact watch triggered offer");
        Check.That(roads.Ranges.IsInRange("contact:wayfarer:unit"), "contact watch is in range before save");

        RoadTravelSaveSnapshot saved = RoundTrip(roads.SaveSnapshot());
        Check.That(saved.SavedWatches.Any(w => w.WatchId == "contact:wayfarer:unit"), "SavedRangeWatch persisted in snapshot");

        // Restore into a brand-new harness WITHOUT calling Ranges.Watch manually!
        (ExpeditionRoads restored, _, Ledger<object, string> ledger2, _, _) = CreateHarness(MakeHooks(), startWorldSeconds: saved.Clock.Now, savedClock: saved.Clock);
        _ = ledger2.Know(ActorOrigin.Named("road:wayfarer:unit"));
        restored.RestoreSnapshot(saved);
        Check.That(restored.Ranges.Watches.Any(w => w.Id == "contact:wayfarer:unit"), "RestoreSnapshot reconstructs saved RangeWatch automatically");
        Check.That(restored.Ranges.IsInRange("contact:wayfarer:unit"), "reconstructed watch resumes active InRange interval");
        Check.That(restored.Meetings.Offer is { WatchId: "contact:wayfarer:unit" }, "restored offer stays open");

        // Pass and move past ExitRange -> NO duplicate Enter, followed by a real post-load Exit!
        Check.That(restored.Meetings.Pass(), "Pass declines restored offer");
        Check.That(restored.Travel.Resume(), "Resume continues moving past trader");
        restored.AdvanceTravel(12d);
        Check.That(!restored.Ranges.IsInRange("contact:wayfarer:unit"), "post-load Exit clears InRange once beyond ExitRange");
        Check.That(restored.RangeEvents.Any(e => e.WatchId == "contact:wayfarer:unit" && e.Event == RangeEventKind.Exit),
            "post-load Exit event emitted on reconstructed watch");
        Check.Equal(1, offered, "no duplicate Enter or offer emitted while parting");

        // Reverse at 10 m/s to catch the 4 m/s trader -> real post-load re-Enter opens a fresh offer!
        Check.That(restored.Travel.Reverse(resume: true) is null, "Reverse succeeds after exiting contact");
        restored.AdvanceTravel(40d);
        Check.That(restored.RangeEvents.Any(e => e.WatchId == "contact:wayfarer:unit" && e.Event == RangeEventKind.Enter),
            "post-load re-Enter event emitted on reconstructed watch");
        Check.Equal(2, offered, "post-load re-entry opens a fresh MeetingOffer");
    }

    /// <summary>
    /// R13196-3: Restoring a paused winding river journey preserves <see cref="ExpeditionRoads.BoatWithParty"/>,
    /// intermediate polyline vertices, and per-segment speeds/modes in <see cref="ExpeditionRoads.RebuildPartyRoute"/>.
    /// </summary>
    private static void CheckWindingRiverReloadAndGeometryPreservation()
    {
        ExpeditionRoadsHooks hooks = new() { ActualWeatherMultiplier = (_, _, _) => 1d, ForecastWeatherMultiplier = (_, _, _) => 1d };
        (ExpeditionRoads roads, _, _, _, _) = CreateHarness(hooks, startWorldSeconds: 400d);
        roads.ConfigureTransport(Boats.Canoe, boatWithParty: true, sledWithParty: false, walkLoadMultiplier: 1d);

        // 5-segment winding river (4 bends, distinct speeds per bend) + shore walk leg.
        TravelRoute winding = new(
            "RiverMouth",
            [new(0, 0), new(300, 0), new(300, 400), new(700, 400), new(700, 800), new(1000, 800)],
            [0.30, 0.80, 0.40, 1.00, 0.60],
            RefinedLegs: 0,
            Modes: [LegMode.Paddle, LegMode.Paddle, LegMode.Paddle, LegMode.Paddle, LegMode.Walk]);

        ExpeditionRoadGraph graph = ExpeditionRoadNetwork.BuildForTrip("RiverMouth", walkRoute: null, boatRoute: winding, place: Land);
        roads.UseGraph(graph);
        RoutePreview preview = roads.PreviewRoutes("RiverMouth", from: graph.StartPoint!.Value).Best!;
        Check.That(roads.GoByPreview(preview, destination: "RiverMouth") is null, "winding river trip sets out");
        // Advance 150 m (halfway through first 300 m paddle segment: 0.15 h = 7.5 s).
        roads.AdvanceTravel(7.5d);
        roads.Travel.Halt("Paused on river");
        Check.That(roads.BoatWithParty && roads.Afloat, "party is afloat with boat before save");

        RoadTravelSaveSnapshot saved = RoundTrip(roads.SaveSnapshot());
        Check.That(saved.BoatWithParty, "BoatWithParty persisted in RoadTravelSaveSnapshot");

        (ExpeditionRoads restored, _, _, _, _) = CreateHarness(hooks, startWorldSeconds: saved.Clock.Now, savedClock: saved.Clock);
        restored.RestoreSnapshot(saved);
        Check.That(restored.BoatWithParty, "BoatWithParty restored on fresh load");
        Check.That(restored.Afloat, "Afloat state preserved on reload");

        TravelRoute? rebuilt = restored.RebuildPartyRoute();
        Check.That(rebuilt is not null, "RebuildPartyRoute returns remaining winding route");
        // Remaining vertices: (150,0) -> (300,0) -> (300,400) -> (700,400) -> (700,800) -> (1000,800) = 6 points!
        Check.Equal(6, rebuilt!.Points.Length, $"RebuildPartyRoute preserves all intermediate river bends (got {rebuilt.Points.Length} points)");
        Check.That(Vector2.Distance(rebuilt.Points[1], new(300, 0)) < 1f && Vector2.Distance(rebuilt.Points[2], new(300, 400)) < 1f
            && Vector2.Distance(rebuilt.Points[3], new(700, 400)) < 1f && Vector2.Distance(rebuilt.Points[4], new(700, 800)) < 1f,
            "every intermediate river bend coordinate is preserved");
        // Remaining base hours: 0.15 + 0.80 + 0.40 + 1.00 + 0.60 = 2.95 h (NOT priced uniformly at segment 0's fast speed!).
        Check.That(Math.Abs(rebuilt.Hours - 2.95d) < 0.02d, $"per-segment speeds preserved accurately (expected 2.95h, got {rebuilt.Hours:F3}h)");
        Check.That(rebuilt.Mode(0) == LegMode.Paddle && rebuilt.Mode(3) == LegMode.Paddle && rebuilt.Mode(4) == LegMode.Walk,
            "per-segment LegModes preserved across paddle and shore legs");
        Check.That(Math.Abs(restored.DistanceAlongBoundPartyRoute()) < 1e-4, "rebuilt route origin starts at 0 m on reload");
    }

    /// <summary>
    /// R13196-4: Resting/camping during an active road trip advances <see cref="ExpeditionRoads.Clock"/> through the actual
    /// rest interval without moving the player or incurring duplicate charges, so resumed travel uses post-rest daylight &amp; weather.
    /// </summary>
    private static void CheckCampRestAdvancesRoadClockAndPricing()
    {
        // Start at hour 22 (night: 1100 s) with a storm active until hour 26 (1300 s).
        const double NightStartSec = 22d * TravelConditionModel.WorldSecondsPerGameHour; // 1100 s
        const double StormEndHour = 26d;
        ExpeditionRoadsHooks hooks = new()
        {
            ActualWeatherMultiplier = (_, _, hours) => hours < StormEndHour ? 2.0d : 1.0d,
            ForecastWeatherMultiplier = (_, _, hours) => hours < StormEndHour ? 2.0d : 1.0d,
            HungerPerWorldSecond = () => 0.02d,
        };
        (ExpeditionRoads roads, _, _, _, _) = CreateHarness(hooks, startWorldSeconds: NightStartSec);
        Road road = new("camp-road", Land, [new(0, 0, 0), new(2000, 0, 0)]);
        RoadProfile prof = new(road.Name, LegMode.Walk, false, false, false, [new(0, road.Length, 10d, LegMode.Walk)]);
        roads.UseGraph(MakeGraph([road], [], new Dictionary<string, RoadProfile>(StringComparer.Ordinal) { [road.Name] = prof }));
        RoutePreview preview = roads.PreviewRoutes(new(road, 0), new(road, road.Length)).Best!;
        Check.That(roads.GoByPreview(preview, destination: "Outpost") is null, "night trip sets out");

        roads.AdvanceTravel(20d); // moves in night + 2x storm (speed = 10 / (2 * 2) = 2.5 m/s -> 50 m)
        double nightStormSpeed = roads.Travel.Course!.Value.Speed;
        Check.That(nightStormSpeed < 3.0d, $"night + storm slows speed ({nightStormSpeed:F2} m/s)");
        roads.Travel.Halt("Making camp");

        double clockBefore = roads.Clock.Now;
        double distBefore = roads.Travel.Distance;
        double satietyBefore = roads.Travel.CostOf(TravelConditionModel.SatietyCostKind);
        double fatigueCostBefore = roads.Travel.CostOf(TravelConditionModel.FatigueCostKind);

        // Camp 8 hours (until morning hour 6.4 = 1520 s, after both night and storm have ended!).
        roads.Rest(hours: 8d);
        double expectedClock = clockBefore + (8d * TravelConditionModel.WorldSecondsPerGameHour);
        Check.That(Math.Abs(roads.Clock.Now - expectedClock) < 1e-3, $"camp advanced road clock by 8 hours ({clockBefore:F1} -> {roads.Clock.Now:F1})");
        Check.That(!TravelConditionModel.IsNightAt(roads.Clock.Now), "post-camp road clock is daylight");
        Check.That(Math.Abs(roads.Travel.Distance - distBefore) < 1e-6, "camping caused zero movement");
        Check.That(Math.Abs(roads.Travel.CostOf(TravelConditionModel.SatietyCostKind) - satietyBefore) < 1e-6,
            "camping incurred zero duplicate satiety charges on RoadTravel");
        Check.That(Math.Abs(roads.Travel.CostOf(TravelConditionModel.FatigueCostKind) - fatigueCostBefore) < 1e-6,
            "camping incurred zero duplicate fatigue charges on RoadTravel");
        Check.Equal(0d, roads.Fatigue, "full 8-hour camp recovered fatigue to 0");

        Check.That(roads.Travel.Resume(), "resuming after camp succeeds");
        double postRestSpeed = roads.Travel.Course!.Value.Speed;
        Check.That(postRestSpeed > 9.5d, $"resumed travel immediately samples post-rest daylight + clear weather ({postRestSpeed:F2} m/s vs {nightStormSpeed:F2} m/s)");
    }

    /// <summary>
    /// R13196-5: Mid-trip reroute/refinement and reload track progress relative to the current route origin rather than
    /// cumulative <see cref="RoadTravel.Distance"/>, so a shorter remaining route never projects straight to its final segment.
    /// </summary>
    private static void CheckMidTripRerouteAndReloadProgressTracking()
    {
        ExpeditionRoadsHooks hooks = new() { ActualWeatherMultiplier = (_, _, _) => 1d, ForecastWeatherMultiplier = (_, _, _) => 1d };
        (ExpeditionRoads roads, _, _, _, _) = CreateHarness(hooks, startWorldSeconds: 400d);
        roads.ConfigureTransport(Boats.Canoe, boatWithParty: true, sledWithParty: false, walkLoadMultiplier: 1d);

        // Travel 2000 m on first route so Travel.Distance == 2000 m.
        TravelRoute initial = new("Mid", [new(0, 0), new(2500, 0)], [5.0]);
        ExpeditionRoadGraph g1 = ExpeditionRoadNetwork.BuildForTrip("Mid", initial, null, place: Land, prefix: "leg1");
        roads.UseGraph(g1);
        Check.That(roads.GoByPreview(roads.PreviewRoutes("Mid", g1.StartPoint!.Value).Best!, destination: "Mid") is null, "initial leg sets out");
        roads.AdvanceTravel(200d); // 2000 m at 10 m/s
        Check.That(Math.Abs(roads.Travel.Distance - 2000d) < 1d, $"covered 2000 m before reroute ({roads.Travel.Distance:F1}m)");

        // Reroute mid-trip onto a shorter 1000 m mixed walk (400 m) + paddle (600 m) route starting at (2000, 0).
        TravelRoute nextRoute = new(
            "End",
            [new(2000, 0), new(2400, 0), new(3000, 0)],
            [0.8, 0.6],
            RefinedLegs: 1,
            Modes: [LegMode.Walk, LegMode.Paddle]);
        var built = ExpeditionRoadNetwork.BuildLegsFromRoute(nextRoute, "rerouted", place: Land);
        foreach (Road r in built.Roads) roads.RegisterRoad(r, built.Profiles[r.Name]);
        Check.That(roads.Reroute(built.Legs, resume: true, destination: "End", refinedLegs: 1) is null, "mid-trip reroute succeeds");

        // Immediately after reroute: Travel.Distance is still 2000 m, but bound route progress MUST be 0 m on Walk!
        Check.That(roads.Travel.Distance >= 1999d, "cumulative Travel.Distance is preserved across reroute");
        Check.That(Math.Abs(roads.DistanceAlongBoundPartyRoute()) < 1e-4, "bound party-route progress resets to 0 m after reroute");
        Check.Equal(LegMode.Walk, roads.CurrentMode, "remains on Walk leg right after reroute");

        // Advance 200 m (20 s at 10 m/s): still halfway through 400 m Walk leg, NOT skipped to Paddle!
        roads.AdvanceTravel(20d);
        Check.That(Math.Abs(roads.DistanceAlongBoundPartyRoute() - 200d) < 1d,
            $"bound route progress is 200 m ({roads.DistanceAlongBoundPartyRoute():F1}m) while cumulative distance is {roads.Travel.Distance:F1}m");
        Check.Equal(LegMode.Walk, roads.CurrentMode, "still on Walk leg at 200 m of 400 m");

        // Advance 300 m further (total 500 m on rerouted route): crosses into Paddle leg!
        roads.AdvanceTravel(25d); // 20 s finishes remaining 200 m Walk, 5 s covers 100 m Paddle (20 m/s)
        Check.That(roads.DistanceAlongBoundPartyRoute() > 450d && roads.DistanceAlongBoundPartyRoute() < 550d,
            $"bound progress tracks accurately across junction ({roads.DistanceAlongBoundPartyRoute():F1}m)");
        Check.Equal(LegMode.Paddle, roads.CurrentMode, "crossed into Paddle leg cleanly");
    }

    /// <summary>
    /// R13196-7: Forecast weather can flip <see cref="RouteChoices.Best"/> from boat to walking; canoe walk-legs ignore sled
    /// load while overland walking carries sled load, and <see cref="ExpeditionRoadGraph.IsBoatPreview"/> identifies the winner.
    /// </summary>
    private static void CheckForecastFlipBranchSelection()
    {
        bool stormOnRiver = false;
        ExpeditionRoadsHooks hooks = new()
        {
            ActualWeatherMultiplier = (_, z, _) => stormOnRiver && z < -50f ? 4.0d : 1.0d,
            ForecastWeatherMultiplier = (_, z, _) => stormOnRiver && z < -50f ? 4.0d : 1.0d,
        };
        (ExpeditionRoads roads, _, _, _, _) = CreateHarness(hooks, startWorldSeconds: 400d);
        roads.ConfigureTransport(Boats.Canoe, boatWithParty: true, sledWithParty: true, walkLoadMultiplier: 1.25d);

        // Overland walk runs north (z >= 0) at 2.0h base; canoe river runs south (z = -200) at 1.2h base.
        TravelRoute walkRoute = new("Port", [new(0, 0), new(500, 100), new(1000, 0)], [1.0, 1.0]);
        TravelRoute boatRoute = new("Port", [new(0, 0), new(100, -200), new(900, -200), new(1000, 0)], [0.2, 0.8, 0.2], 0,
            [LegMode.Walk, LegMode.Paddle, LegMode.Walk]);

        ExpeditionRoadGraph graph = ExpeditionRoadNetwork.BuildForTrip(
            "Port", walkRoute, boatRoute, place: Land, boatIgnoresSledLoad: !Boats.Canoe.CarriesSled);
        roads.UseGraph(graph);

        // Clear forecast: canoe wins!
        RouteChoices clear = roads.PreviewRoutes("Port", from: graph.StartPoint!.Value, maxRoutes: 3);
        Check.That(clear.HasRoute && graph.IsBoatPreview(clear.Best), "under clear forecast, canoe route wins choices.Best");

        // Storm forecast along the river (z < -50): walking now beats the stormy river!
        stormOnRiver = true;
        RouteChoices stormy = roads.PreviewRoutes("Port", from: graph.StartPoint!.Value, maxRoutes: 3);
        Check.That(stormy.HasRoute && !graph.IsBoatPreview(stormy.Best), "under river storm forecast, walking wins choices.Best");
        Check.Equal(2, stormy.Options.Count, "both walk and boat alternatives remain priced under storm forecast");
    }

    /// <summary>Continental trail network smoke check: converts real generated trails into a <see cref="RoadNetwork"/>.</summary>
    private static void CheckContinentalTrailsGraph(WorldMap continent)
    {
        TrailPaths? paths = SettledLand.Country(continent).Paths;
        Check.That(paths is not null, "continent has generated TrailPaths");
        if (paths is null) return;
        ExpeditionRoadGraph graph = ExpeditionRoadNetwork.FromTrails(continent, paths, new TravelCostModel(continent), place: Land);
        Check.That(graph.Network.Roads.Count > 0, $"FromTrails built graph cleanly (roads={graph.Network.Roads.Count}, junctions={graph.Network.Junctions.Count})");
        Road first = graph.Network.Roads[0];
        ExpeditionRoadsHooks hooks = new();
        (ExpeditionRoads roads, _, _, _, _) = CreateHarness(hooks, startWorldSeconds: 400d);
        roads.UseGraph(graph);
        RouteChoices choices = roads.PreviewRoutes(new OnRoad(first, 0), new OnRoad(first, first.Length));
        Check.That(choices.HasRoute && choices.Best!.Duration > 0d,
            $"real continent trail '{first.Name}' ({first.Length:F0}m) previews cleanly ({choices.Best?.Duration:F1}s)");

        // R13196-7 on real continent: verify a real RiverRouter canoe plan flips to walking when forecast storm hits water legs.
        Waterways water = MapRegions.For(continent).Drainage.Network;
        TravelCostModel land = new(continent);
        IReadOnlyList<Settlement> settlements = Settlements.For(continent);
        Settlement port = settlements.First(s => s.Kind == SettlementKind.Port);
        Vector2 harbour = new((float)port.X, (float)port.Z);
        foreach (Settlement town in settlements.Where(s => s.Kind == SettlementKind.Town))
        {
            Vector2 at = new((float)town.X, (float)town.Z);
            Vector2 boatAt = RiverRouter.NearestOpenWater(land, water, Boats.Canoe, null, at, 3000d) ?? at;
            RiverPlan river = RiverRouter.Plan(land, water, Boats.Canoe, boatAt, null, at, harbour, port.Name);
            if (river.Route is not TravelRoute boatRoute) continue;
            TravelRoute? walkRoute = TravelRouter.Plan(land, at, harbour, port.Name);
            if (walkRoute is null) continue;

            bool stormNearRiver = false;
            HashSet<(long, long)> riverCells = [.. boatRoute.Points.Skip(1).SkipLast(1).Select(p => ((long)Math.Floor(p.X / 500f), (long)Math.Floor(p.Y / 500f)))];
            ExpeditionRoadsHooks contHooks = new()
            {
                ForecastWeatherMultiplier = (x, z, _) => stormNearRiver && riverCells.Contains(((long)Math.Floor(x / 500f), (long)Math.Floor(z / 500f))) ? 8.0d : 1.0d,
            };
            (ExpeditionRoads contRoads, _, _, _, _) = CreateHarness(contHooks, startWorldSeconds: 400d);
            contRoads.ConfigureTransport(Boats.Canoe, boatWithParty: true, sledWithParty: false, walkLoadMultiplier: 1d);
            ExpeditionRoadGraph tripGraph = ExpeditionRoadNetwork.BuildForTrip(port.Name, walkRoute, boatRoute, place: Land, boatIgnoresSledLoad: true);
            contRoads.UseGraph(tripGraph);
            RouteChoices clearChoice = contRoads.PreviewRoutes(port.Name, from: tripGraph.StartPoint!.Value, maxRoutes: 3);
            Check.That(clearChoice.HasRoute && tripGraph.IsBoatPreview(clearChoice.Best),
                $"real continent river plan from {town.Name} to {port.Name} chooses canoe under clear forecast");
            stormNearRiver = true;
            RouteChoices stormChoice = contRoads.PreviewRoutes(port.Name, from: tripGraph.StartPoint!.Value, maxRoutes: 3);
            Check.That(stormChoice.HasRoute && !tripGraph.IsBoatPreview(stormChoice.Best),
                $"real continent river plan from {town.Name} to {port.Name} flips to walking under river storm forecast");
            break;
        }

        // #13245: Continental open-ground join onto generated TrailPaths via bounded WanderingOpenGround window + FieldNetwork.
        using EngineTestHost contHost = EngineTestHost.Create();
        contHost.Call(engine =>
        {
            Road sampleTrail = graph.Network.Roads[0];
            Spot midTrail = sampleTrail.At(sampleTrail.Length * 0.5d);
            Vector2 mid2 = new(midTrail.Feet.X, midTrail.Feet.Z);
            TravelCostModel contCost = new(continent);
            WanderingOpenGround window = WanderingOpenGround.ForWindow(continent, contCost, mid2, mid2 + new Vector2(800f, 0f), marginMetres: 2000d, maxCellsPerSide: 48, place: Land);
            (ExpeditionRoads contFieldRoads, _, _, _, _) = CreateHarness(new ExpeditionRoadsHooks(), startWorldSeconds: 400d);
            using (contFieldRoads)
            {
                contFieldRoads.AttachFieldNetwork(engine.Spatial, window, graph.Network, graph.Profiles);
                contFieldRoads.PrepareField();
                RouteChoices localChoices = contFieldRoads.PreviewFieldRoutes(
                    TravelPoint.Road(new OnRoad(sampleTrail, 0)),
                    TravelPoint.Road(new OnRoad(sampleTrail, Math.Min(sampleTrail.Length, 1200d))));
                Check.That(localChoices.HasRoute && localChoices.Best!.Duration > 0d,
                    $"continental FieldNetwork over TrailPaths previews cleanly ({localChoices.Best?.Duration:F1}s)");
            }
        });
    }

    /// <summary>
    /// #13149 / #13245: Terrain ridge occlusion, biome/weather visibility, anchored CheckEvery gap vs shorter glimpse,
    /// loss-of-sight freezing Knowledge &amp; player words (never leaking live positions), asymmetric spotting before contact,
    /// and playback/save-reload invariance.
    /// </summary>
    private static void CheckRoadSightingsTerrainVisibilityGapGlimpseAndLossFreeze()
    {
        // 1. Direct terrain ridge occlusion + biome cover + weather sight factor + loss of sight behind ridge.
        //    Observer stands on road at (0, 0, 0) while caravan rides east (0..400m) then turns north at x=200 behind a 18m ridge at x=120..160, z=-50..-10!
        double weatherSight = 1.0d;
        MapBiome biome = MapBiome.Grassland;
        double RidgeHeight(double x, double z) => x >= 110d && x <= 165d && z <= -15d ? 18d : 0d;

        ExpeditionRoadsHooks terrainHooks = new()
        {
            HeightAt = RidgeHeight,
            BiomeAt = (_, _) => biome,
            ActualWeatherSight = (_, _, _) => weatherSight,
        };
        (ExpeditionRoads roads, _, Ledger<object, string> ledger, _, _) = CreateHarness(terrainHooks, startWorldSeconds: 400d);
        using (roads)
        {
            roads.AllowNightMultiplier = false;
            ActorId driver = ledger.Know(ActorOrigin.Named("road:caravan:terrain"));
            Road caravanRoad = new("caravan-bend", Land, [new(20, 0, 0), new(180, 0, 0), new(180, 0, -240)]);
            roads.RegisterRoad(caravanRoad, new RoadProfile(caravanRoad.Name, LegMode.Walk, false, false, false, [new(0, caravanRoad.Length, 4d, LegMode.Walk)]));
            roads.LaunchRoadTraveller("caravan", "a merchant caravan", caravanRoad, speed: 4d, driver, hostile: false, patrolLoop: false,
                contactRange: 8d, sightingRange: 220d, sightingExitRange: 240d, sightingCheckEvery: 5d);

            // Stand on a road at (0, 0, 0) and wait while the caravan moves east in clear view (t=400..440) then rounds the bend behind the ridge (t=440..490).
            Road watchRoad = new("watch-post", Land, [new(0, 0, 0), new(10, 0, 0)]);
            roads.RegisterRoad(watchRoad, new RoadProfile(watchRoad.Name, LegMode.Walk, false, false, false, [new(0, watchRoad.Length, 5d, LegMode.Walk)]));
            Check.That(roads.Travel.SetOut(watchRoad, RoadDirection.Forward, 5d, startMetres: 0d, paused: true) is null, "watcher sets out paused");
            Check.That(roads.Travel.Wait(90d) is null, "watcher waits 90 s");

            // Advance 20 s (t=420): caravan is at x=100, z=0 heading east in clear view -> spotted live!
            roads.AdvanceTravel(20d);
            Check.That(roads.Sightings.IsInSight("player->caravan"), "caravan is in live direct sight on open east leg");
            SightingRecord live = roads.Sightings.Best("player", "caravan").Goes!;
            Check.Equal(SightingKind.Live, live.Kind, "live sighting has SightingKind.Live");
            Check.That(roads.PlayerSightingLine("caravan").Contains("You see a merchant caravan heading east", StringComparison.Ordinal),
                $"live wording states live eastbound sight ({roads.PlayerSightingLine("caravan")})");

            // Advance another 55 s (t=475): caravan turned north at t=440 and is now far north behind the 18m ridge at (180, 0, -140)!
            roads.AdvanceTravel(55d);
            Check.That(!roads.Sightings.IsInSight("player->caravan"), "ridge occlusion immediately drops live sight");
            SightingRecord frozen = roads.Sightings.Best("player", "caravan").Goes!;
            Check.Equal(SightingKind.LastSeen, frozen.Kind, "loss of sight flips SightingKind from Live to LastSeen");
            Check.That(frozen.EventAt < 455d, $"frozen EventAt stopped updating after ridge cover ({frozen.EventAt:F1})");
            Check.That(frozen.Within > 40f, $"spatial uncertainty Within widened naturally after loss of sight ({frozen.Within:F1}m)");
            string staleLine = roads.PlayerSightingLine("caravan");
            Check.That(staleLine.Contains("Last saw a merchant caravan", StringComparison.Ordinal)
                && !staleLine.Contains("140", StringComparison.Ordinal),
                $"player wording stays frozen at last-seen spot without leaking live hidden metres ({staleLine})");

            // Verify biome & weather visibility gating directly via RoadSightingRules.EvaluateVisibility.
            Spot obs = new(Land, new Vector3(0, 0, 0));
            Spot tgt80 = new(Land, new Vector3(80, 0, 0));
            SightingCheck clearGrass = RoadSightingRules.EvaluateVisibility(obs, tgt80, 400d, 140d, (_, _) => 0d, (_, _) => MapBiome.Grassland, (_, _, _) => 1.0d, allowNightPenalty: false);
            SightingCheck denseJungle = RoadSightingRules.EvaluateVisibility(obs, tgt80, 400d, 140d, (_, _) => 0d, (_, _) => MapBiome.Rainforest, (_, _, _) => 1.0d, allowNightPenalty: false);
            SightingCheck thickStorm = RoadSightingRules.EvaluateVisibility(obs, tgt80, 400d, 140d, (_, _) => 0d, (_, _) => MapBiome.Grassland, (_, _, _) => 0.30d, allowNightPenalty: false);
            SightingCheck behindHill = RoadSightingRules.EvaluateVisibility(obs, tgt80, 400d, 140d, (x, _) => x > 30 && x < 50 ? 12d : 0d, (_, _) => MapBiome.Grassland, (_, _, _) => 1.0d, allowNightPenalty: false);
            Check.That(clearGrass.Brings > 0f, "clear grassland sees 80m within 140m range");
            Check.Equal(0f, denseJungle.Brings, "rainforest canopy blocks 80m sight (140 * 0.4 = 56m)");
            Check.Equal(0f, thickStorm.Brings, "heavy storm weather blocks 80m sight (140 * 0.3 = 42m)");
            Check.Equal(0f, behindHill.Brings, "terrain hill blocks 80m line of sight");
        }

        // 2. Anchored CheckEvery gap (> 10s) spots identically across long jump, short steps, playback speeds, and mid-sighting save/reload;
        //    shorter glimpse (6s strictly between ticks 420 and 430) misses identically!
        string baselineGap = RunGapCase(424d, 436d, "long");
        Check.Equal(baselineGap, RunGapCase(424d, 436d, "short"), "gap sighting matches across long jump and short steps");
        Check.Equal(baselineGap, RunGapCase(424d, 436d, "playback-1"), "gap sighting matches at Playback=1");
        Check.Equal(baselineGap, RunGapCase(424d, 436d, "playback-8"), "gap sighting matches at Playback=8");
        Check.Equal(baselineGap, RunGapCase(424d, 436d, "save-mid"), "gap sighting matches across mid-sighting save/reload");
        Check.That(baselineGap.Contains("Spotted@430", StringComparison.Ordinal) && baselineGap.Contains("LostSight@440", StringComparison.Ordinal),
            $"12s gap across anchored tick 430 spots at 430 and loses sight at 440 ({baselineGap})");

        string glimpseLong = RunGapCase(422d, 428d, "long");
        Check.Equal("KNOWN:none", glimpseLong, "6s glimpse strictly between 420 and 430 misses cleanly");
        Check.Equal(glimpseLong, RunGapCase(422d, 428d, "playback-8"), "glimpse miss is playback-invariant");

        // 3. Asymmetric spotting (player spots caravan at 90m, caravan driver spots player at 45m, physical contact at 12m).
        (ExpeditionRoads asym, _, Ledger<object, string> asymLedger, _, _) = CreateHarness(new ExpeditionRoadsHooks
        {
            CheckSighting = (watch, _, obs, tgt) =>
            {
                double d = double.Hypot((double)obs.Feet.X - tgt.Feet.X, (double)obs.Feet.Z - tgt.Feet.Z);
                if (watch.Id == "player->patrol" && d <= 90d) return SightingCheck.Clear(tgt, How.Saw, Sure.Certain, RoadSightingRules.SpottedWhat);
                if (watch.Id == "patrol->player" && d <= 45d) return SightingCheck.Clear(tgt, How.Saw, Sure.Certain, RoadSightingRules.SpottedWhat);
                return SightingCheck.None;
            },
            DecideContact = _ => MeetingDecision.Pass,
        }, startWorldSeconds: 400d);
        using (asym)
        {
            asym.AllowNightMultiplier = false;
            ActorId patrolActor = asymLedger.Know(ActorOrigin.Named("road:patrol:asym"));
            Road pRoad = new("asym-road", Land, [new(0, 0, 0), new(300, 0, 0)]);
            Road revRoad = new("asym-road-rev", Land, [new(300, 0, 0), new(0, 0, 0)]);
            asym.RegisterRoad(pRoad, new RoadProfile(pRoad.Name, LegMode.Walk, false, false, false, [new(0, pRoad.Length, 5d, LegMode.Walk)]));
            asym.RegisterRoad(revRoad, new RoadProfile(revRoad.Name, LegMode.Walk, false, false, false, [new(0, revRoad.Length, 5d, LegMode.Walk)]));
            asym.LaunchRoadTraveller("patrol", "a road patrol", revRoad, speed: 5d, patrolActor, hostile: false, patrolLoop: false,
                contactRange: 12d, sightingRange: 100d, sightingExitRange: 110d, sightingCheckEvery: 2d, watchReverseSighting: true);
            Check.That(asym.Travel.SetOut(pRoad, RoadDirection.Forward, 5d) is null, "asymmetric player sets out");
            asym.AdvanceTravel(40d);

            SightingEvent playerSpot = asym.SightingEvents.First(e => e.Kind == SightingEventKind.Spotted && e.Observer == "player");
            SightingEvent patrolSpot = asym.SightingEvents.First(e => e.Kind == SightingEventKind.Spotted && e.Observer == "patrol");
            RangeEvent contactEnter = asym.RangeEvents.First(e => e.WatchId == "contact:patrol" && e.Event == RangeEventKind.Enter);
            Check.That(playerSpot.At < patrolSpot.At && patrolSpot.At < contactEnter.At,
                $"asymmetric spotting order holds: player({playerSpot.At:F1}) < patrol({patrolSpot.At:F1}) < contact({contactEnter.At:F1})");
        }

        static string RunGapCase(double openAt, double closeAt, string mode)
        {
            List<string> events = [];
            ExpeditionRoadsHooks MakeHooks() => new()
            {
                CheckSighting = (_, at, _, tgt) => at >= openAt && at <= closeAt
                    ? SightingCheck.Clear(tgt, How.Saw, Sure.Certain, RoadSightingRules.SpottedWhat)
                    : SightingCheck.None,
                OnSightingEvent = ev =>
                {
                    if (ev.Kind is SightingEventKind.Spotted or SightingEventKind.LostSight)
                        events.Add($"{ev.Kind}@{ev.At:0.###}");
                },
            };

            (ExpeditionRoads r, _, Ledger<object, string> led, _, _) = CreateHarness(MakeHooks(), startWorldSeconds: 400d);
            r.AllowNightMultiplier = false;
            ActorId drv = led.Know(ActorOrigin.Named("road:gap:wagon"));
            Road pRoad = new("gap-p", Land, [new(0, 0, 0), new(20, 0, 0)]);
            Road wRoad = new("gap-w", Land, [new(60, 0, 0), new(40, 0, 0)]);
            r.RegisterRoad(pRoad, new RoadProfile(pRoad.Name, LegMode.Walk, false, false, false, [new(0, pRoad.Length, 1d, LegMode.Walk)]));
            r.RegisterRoad(wRoad, new RoadProfile(wRoad.Name, LegMode.Walk, false, false, false, [new(0, wRoad.Length, 0.25d, LegMode.Walk)]));
            r.LaunchRoadTraveller("gap-wagon", "a wagon", wRoad, speed: 0.25d, drv, hostile: false, patrolLoop: false,
                contactRange: 4d, sightingRange: 100d, sightingExitRange: 110d, sightingCheckEvery: 10d, watchReverseSighting: false);
            Check.That(r.Travel.SetOut(pRoad, RoadDirection.Forward, 1d, paused: true) is null, "gap watcher sets out");
            Check.That(r.Travel.Wait(60d) is null, "gap watcher waits 60s");
            if (mode == "playback-1") r.Travel.Playback = 1d;
            if (mode == "playback-8") r.Travel.Playback = 8d;

            bool saved = false;
            int guard = 0;
            while (r.Clock.Now < 460d - 1e-6 && ++guard < 20_000)
            {
                switch (mode)
                {
                    case "long": r.AdvanceTravel(60d); break;
                    case "short": r.AdvanceTravel(3d); break;
                    case "playback-1" or "playback-8": r.StepTravel(1d / 60d); break;
                    case "save-mid":
                        r.AdvanceTravel(3d);
                        if (!saved && r.Clock.Now >= 433d && r.Sightings.IsInSight("player->gap-wagon"))
                        {
                            saved = true;
                            RoadTravelSaveSnapshot snap = RoundTrip(r.SaveSnapshot());
                            KnowledgeState ks = r.SightingKnowledge.Read(r.Clock.Now);
                            TracesState ts = r.RoadTraces.Read();
                            r.Dispose();

                            Knowledge restoredKnow = new(new DefaultRoadKnowingRules());
                            restoredKnow.Restore(ks);
                            Traces restoredTraces = new((_, _) => 1f);
                            restoredTraces.Restore(ts);
                            EntityStore e2 = new();
                            e2.Register(EngineComponentTypes.Transform);
                            Ledger<object, string> l2 = new(new TestActorMaker());
                            ActorId p2 = l2.Know(ActorOrigin.Named("player"));
                            _ = l2.Know(ActorOrigin.Named("road:gap:wagon"));
                            TestRosterRules rr2 = new();
                            Roster ros2 = new(e2, l2, rr2);
                            ros2.Lived(snap.Clock.Now);
                            ros2.Send(p2, Whereabouts.At(new Spot(Land, Vector3.Zero)));
                            ros2.Place();
                            r = new ExpeditionRoads(p2, l2, ros2, snap.Clock.Now, MakeHooks(), snap.Clock, Land, restoredKnow, restoredTraces);
                            r.AllowNightMultiplier = false;
                            r.RestoreSnapshot(snap);
                            Check.That(r.Sightings.IsInSight("player->gap-wagon"), "mid-sighting reload preserves IsInSight=true");
                        }
                        break;
                }
            }

            SightingRecord? best = r.Sightings.Best("player", "gap-wagon").Goes;
            r.Dispose();
            string known = best is null ? "KNOWN:none" : $"KNOWN:{best.Kind}@{best.EventAt:0.###}/{best.LearnedAt:0.###}";
            return events.Count == 0 ? known : $"{string.Join(',', events)}|{known}";
        }
    }

    /// <summary>
    /// #13149 / #13245: A hidden party right inside geometric sighting range gives nothing away — stops, clock,
    /// metres, warnings, sighting events, and <see cref="ExpeditionRoads.PlayerSightingsSummary"/> stay identical.
    /// </summary>
    private static void CheckRoadSightingsHiddenPartyNonLeakage()
    {
        string alone = RunTrip(withHidden: false);
        string hidden = RunTrip(withHidden: true);
        Check.Equal(alone, hidden, $"hidden party in sighting range leaks nothing ({hidden})");

        static string RunTrip(bool withHidden)
        {
            ExpeditionRoadsHooks hooks = new()
            {
                CheckSighting = (_, _, _, _) => SightingCheck.None,
                ReactSighting = ev => SightingReaction.Interrupt($"interrupted:{ev.Kind}"),
            };
            (ExpeditionRoads roads, _, Ledger<object, string> ledger, _, _) = CreateHarness(hooks, startWorldSeconds: 400d);
            using (roads)
            {
                roads.AllowNightMultiplier = false;
                Road road = new("quiet-road", Land, [new(0, 0, 0), new(400, 0, 0)]);
                roads.RegisterRoad(road, new RoadProfile(road.Name, LegMode.Walk, false, false, false, [new(0, road.Length, 10d, LegMode.Walk)]));
                if (withHidden)
                {
                    ActorId scout = ledger.Know(ActorOrigin.Named("road:hidden:scout"));
                    Road hRoad = new("hidden-road", Land, [new(200, 0, 15), new(210, 0, 15)]);
                    roads.RegisterRoad(hRoad, new RoadProfile(hRoad.Name, LegMode.Walk, false, false, false, [new(0, hRoad.Length, 0.1d, LegMode.Walk)]));
                    roads.LaunchRoadTraveller("hidden-scout", "Hidden scout", hRoad, speed: 0.1d, scout, hostile: true, patrolLoop: false,
                        contactRange: 5d, sightingRange: 100d, sightingExitRange: 120d, sightingCheckEvery: 2d, watchReverseSighting: false);
                }
                Check.That(roads.Travel.SetOut(road, RoadDirection.Forward, 10d) is null, "hidden test sets out");
                TravelStep step = roads.AdvanceTravel(60d);
                return $"{step.Outcome}|{step.Phase}|{roads.Clock.Now:F3}|{roads.Travel.Distance:F2}|{roads.SightingEvents.Count}|{roads.SightingWarnings.Count}|{roads.PlayerSightingsSummary()}";
            }
        }
    }

    /// <summary>
    /// #13149 / #13245: Empty road with tracks records when and which way from the trace itself (never where the party
    /// went later), persists <see cref="SavedTraceWatch"/> across reload, and washed-out tracks leave a lost trail.
    /// </summary>
    private static void CheckRoadSightingsTracesAndWashedOutTrail()
    {
        // 1. Fresh tracks on empty road found via TraceWatch (including after save/reload of SavedTraceWatch!).
        (ExpeditionRoads roads, _, _, _, _) = CreateHarness(new ExpeditionRoadsHooks(), startWorldSeconds: 400d);
        using (roads)
        {
            roads.AllowNightMultiplier = false;
            Road road = new("bend-road", Land, [new(0, 0, 0), new(200, 0, 0)]);
            roads.RegisterRoad(road, new RoadProfile(road.Name, LegMode.Walk, false, false, false, [new(0, road.Length, 10d, LegMode.Walk)]));

            // Wagon passed bend (120, 0, 0) heading north (Yaw = 0) at t=410 and is now long gone!
            Spot bendSpot = new(Land, new Vector3(120f, 0f, 0f), 0f);
            roads.LeaveRoadTrack("wagon-1", bendSpot, at: 410d);
            roads.WatchRoadTracks("bend-tracks", bendSpot, withinMetres: 15d);

            // Round-trip save/reload BEFORE reaching the bend to prove SavedTraceWatch persists cleanly.
            Check.That(roads.Travel.SetOut(road, RoadDirection.Forward, 10d) is null, "trace test sets out");
            roads.AdvanceTravel(5d); // at 50m (well before 120m bend)
            RoadTravelSaveSnapshot snap = RoundTrip(roads.SaveSnapshot());
            KnowledgeState ks = roads.SightingKnowledge.Read(roads.Clock.Now);
            TracesState ts = roads.RoadTraces.Read();

            Knowledge k2 = new(new DefaultRoadKnowingRules());
            k2.Restore(ks);
            Traces t2 = new((_, _) => 0.8f);
            t2.Restore(ts);
            EntityStore e2 = new();
            e2.Register(EngineComponentTypes.Transform);
            Ledger<object, string> l2 = new(new TestActorMaker());
            ActorId p2 = l2.Know(ActorOrigin.Named("player"));
            TestRosterRules rr2 = new();
            Roster r2 = new(e2, l2, rr2);
            r2.Lived(snap.Clock.Now);
            r2.Send(p2, Whereabouts.At(new Spot(Land, Vector3.Zero)));
            r2.Place();

            using ExpeditionRoads reloaded = new(p2, l2, r2, snap.Clock.Now, new ExpeditionRoadsHooks(), snap.Clock, Land, k2, t2);
            reloaded.AllowNightMultiplier = false;
            reloaded.RestoreSnapshot(snap);
            Check.Equal(1, reloaded.Sightings.TraceWatches.Count, "SavedTraceWatch reconstructed on reload");

            // Continue past 120m bend -> TraceWatch discovers tracks at geometric arrival without polling!
            reloaded.AdvanceTravel(20d);
            SightingRecord? trail = reloaded.Sightings.Best("player", "wagon-1").Goes;
            Check.That(trail is not null, "TraceWatch discovered tracks on empty road after reload");
            if (trail is null) return;
            Check.Equal(SightingKind.Trail, trail!.Kind, "found tracks carry SightingKind.Trail");
            Check.Equal(How.Found, trail.How, "found tracks carry How.Found");
            Check.Equal(410d, trail.EventAt, "track EventAt preserves when wagon passed");
            Check.That(trail.LearnedAt >= 410.5d, $"track LearnedAt is later arrival time ({trail.LearnedAt:F2})");
            Check.Equal("north", RoadSightingRules.HeadingName(trail.Where!.Value.Yaw), "track heading comes from trace Yaw (north)");
            string line = reloaded.PlayerSightingLine("wagon-1");
            Check.That(line.Contains("Found tracks of wagon-1", StringComparison.Ordinal) && line.Contains("north", StringComparison.Ordinal),
                $"player wording describes found tracks heading north ({line})");
        }

        // 2. Washed-out trail leaves nothing found.
        (ExpeditionRoads washed, _, _, _, _) = CreateHarness(new ExpeditionRoadsHooks { TraceRemaining = (_, _) => 0f }, startWorldSeconds: 400d);
        using (washed)
        {
            washed.AllowNightMultiplier = false;
            Road road = new("wet-road", Land, [new(0, 0, 0), new(200, 0, 0)]);
            washed.RegisterRoad(road, new RoadProfile(road.Name, LegMode.Walk, false, false, false, [new(0, road.Length, 10d, LegMode.Walk)]));
            Spot bendSpot = new(Land, new Vector3(100f, 0f, 0f), 0f);
            washed.LeaveRoadTrack("wagon-wet", bendSpot, at: 400d);
            washed.WatchRoadTracks("wet-tracks", bendSpot, withinMetres: 15d);
            Check.That(washed.Travel.SetOut(road, RoadDirection.Forward, 10d) is null, "washed-trail test sets out");
            washed.AdvanceTravel(25d);
            Check.That(washed.Sightings.Best("player", "wagon-wet").Goes is null, "washed-out tracks are never found");
            Check.Equal("No road sightings.", washed.PlayerSightingsSummary(), "washed-out trail produces no sightings");
        }

        // 3. R13245-1: Shared Traces store containing gunshot, blast crater, spores, and missing-goods traces at the
        //    same watched bend alongside actual tracks -> ONLY real "tracks" produce a trail sighting and warning!
        (ExpeditionRoads filtered, _, _, _, _) = CreateHarness(new ExpeditionRoadsHooks(), startWorldSeconds: 500d);
        using (filtered)
        {
            filtered.AllowNightMultiplier = false;
            Road road = new("shared-trace-road", Land, [new(0, 0, 0), new(260, 0, 0)]);
            filtered.RegisterRoad(road, new RoadProfile(road.Name, LegMode.Walk, false, false, false, [new(0, road.Length, 10d, LegMode.Walk)]));

            // Bend 1 (x=80): gunshot only (no tracks) -> zero sightings, zero warnings!
            Spot shotOnlySpot = new(Land, new Vector3(80f, 0f, 0f), 0f);
            filtered.RoadTraces.Leaves("shot", 502d, shotOnlySpot, on: "flintlock-musket");
            filtered.RoadTraces.Leaves("blast-crater", 502d, shotOnlySpot, on: "powder-keg");
            filtered.WatchRoadTracks("shot-only-bend", shotOnlySpot, withinMetres: 15d);

            // Bend 2 (x=180): gunshot + blast + spores + missing-goods + actual "tracks" at the EXACT same spot!
            Spot mixedSpot = new(Land, new Vector3(180f, 0f, 0f), 0f);
            filtered.RoadTraces.Leaves("shot", 504d, mixedSpot, on: "flintlock-pistol");
            filtered.RoadTraces.Leaves("blast-crater", 504d, mixedSpot, on: "keg-blast");
            filtered.RoadTraces.Leaves("spores", 504d, mixedSpot, on: "spore-vent");
            filtered.RoadTraces.Leaves("missing-goods", 504d, mixedSpot, on: "stolen-crate");
            filtered.LeaveRoadTrack("freight-cart", mixedSpot, at: 504d);
            filtered.WatchRoadTracks("mixed-bend", mixedSpot, withinMetres: 15d);

            Check.That(filtered.Travel.SetOut(road, RoadDirection.Forward, 10d) is null, "R13245-1: shared trace test sets out");
            filtered.AdvanceTravel(30d);

            Check.That(filtered.Sightings.Best("player", "freight-cart").Goes is { Kind: SightingKind.Trail },
                "R13245-1: real road tracks at shared bend produce SightingKind.Trail");
            foreach (string unrelated in new[] { "flintlock-musket", "flintlock-pistol", "powder-keg", "keg-blast", "spore-vent", "stolen-crate", "shot", "blast-crater", "spores", "missing-goods" })
            {
                Check.That(filtered.Sightings.Best("player", unrelated).Goes is null,
                    $"R13245-1: unrelated shared trace '{unrelated}' must not produce a road track sighting");
            }
            Check.Equal(1, filtered.SightingEvents.Count(e => e.Kind == SightingEventKind.FoundTrace),
                $"R13245-1: exactly one FoundTrace event emitted across shot-only + mixed bends (got {filtered.SightingEvents.Count(e => e.Kind == SightingEventKind.FoundTrace)})");
            Check.Equal(1, filtered.SightingWarnings.Count,
                $"R13245-1: only real tracks produce a player warning (got {filtered.SightingWarnings.Count})");
            Check.That(filtered.SightingWarnings[0].Why.Contains("freight-cart", StringComparison.Ordinal)
                && !filtered.SightingWarnings[0].Why.Contains("flintlock", StringComparison.Ordinal),
                $"R13245-1: warning names only freight-cart tracks ({filtered.SightingWarnings[0].Why})");
        }
    }

    /// <summary>
    /// #13149 / #13245: Dated dispatch records past event time, later learning time, source, confidence, and frozen spot
    /// without leaking where the moving party went next; a newer direct sighting supersedes the old report.
    /// </summary>
    private static void CheckRoadSightingsDatedDispatchAndSupersession()
    {
        (ExpeditionRoads roads, _, Ledger<object, string> ledger, _, _) = CreateHarness(new ExpeditionRoadsHooks(), startWorldSeconds: 400d);
        using (roads)
        {
            roads.AllowNightMultiplier = false;
            ActorId drv = ledger.Know(ActorOrigin.Named("road:caravan:disp"));
            Road caravanRoad = new("disp-road", Land, [new(0, 0, 0), new(100, 0, 0), new(100, 0, -200)]);
            roads.RegisterRoad(caravanRoad, new RoadProfile(caravanRoad.Name, LegMode.Walk, false, false, false, [new(0, caravanRoad.Length, 5d, LegMode.Walk)]));
            Journey caravan = roads.LaunchRoadTraveller("caravan-d", "the salt caravan", caravanRoad, speed: 5d, drv, hostile: false, patrolLoop: false,
                contactRange: 5d, sightingRange: null);

            // Scout sees caravan at t=410 heading east at x=50; caravan rounds bend at t=420 and is at (100, -150) heading north by t=450!
            Spot pastEastSpot = caravan.Road.At(50d);
            roads.SyncClockTo(450d);
            Check.That(Math.Abs(caravan.At(450d) - 250d) < 0.5d, "caravan moved to 250m northbound by t=450");

            SightingEvent? reportEv = roads.DeliverDatedDispatch("player", "caravan-d", pastEastSpot, observedAt: 410d, deliveredAt: 450d);
            Check.That(reportEv is not null && reportEv.Kind == SightingEventKind.ReceivedReport, "DeliverDatedDispatch emits ReceivedReport");

            SightingRecord report = roads.Sightings.Best("player", "caravan-d", 450d).Goes!;
            Check.Equal(SightingKind.Report, report.Kind, "dispatch has SightingKind.Report");
            Check.Equal(410d, report.EventAt, "dispatch EventAt is past observation time 410");
            Check.Equal(450d, report.LearnedAt, "dispatch LearnedAt is later reading time 450");
            Check.Equal(How.Read, report.How, "dispatch How is Read");
            Check.Equal(RoadSightingRules.ScoutSource, report.Began, "dispatch Began names scout");
            Check.Equal(RoadSightingRules.DispatchHolder, report.From, "dispatch From names dispatch post");
            Check.Equal("east", RoadSightingRules.HeadingName(report.Where!.Value.Yaw), "dispatch keeps past eastbound heading");
            Check.That(report.Within >= 4.0f * 40f - 1f, $"dispatch uncertainty widened over 40s elapsed ({report.Within:F1}m)");
            string reportLine = roads.PlayerSightingLine("caravan-d", 450d);
            Check.That(reportLine.Contains("Old report from scout", StringComparison.Ordinal)
                && reportLine.Contains("east", StringComparison.Ordinal)
                && !reportLine.Contains("north", StringComparison.Ordinal)
                && !reportLine.Contains("250", StringComparison.Ordinal),
                $"dispatch wording stays frozen on past eastbound spot ({reportLine})");

            // A newer direct sighting at t=455 supersedes the older report in GoesBy while keeping the report in Others!
            Spot freshSpot = new(Land, new Vector3(100f, 0f, -175f), 0f);
            roads.SightingKnowledge.Learns("player", new Account("caravan-d", RoadSightingRules.SpottedWhat)
            {
                At = 455d,
                Where = freshSpot,
                Within = 0f,
                Sure = Sure.Certain,
            }, How.Saw, 455d);
            SightingSummary afterDirect = roads.Sightings.Best("player", "caravan-d", 455d);
            Check.Equal(SightingKind.LastSeen, afterDirect.Goes!.Kind, "newer direct sighting supersedes older dispatch");
            Check.Equal(455d, afterDirect.Goes.EventAt, "direct sighting carries newer EventAt");
            Check.That(afterDirect.Others.Any(o => o.Kind == SightingKind.Report && o.EventAt == 410d),
                "older dated dispatch remains remembered in Others");
        }
    }

    /// <summary>
    /// #13148 / #13245: <see cref="FieldNetwork"/> open-ground routing, road joins, narrow crossing width gating
    /// (walker vs sled), river bisecting coarse cell (no false shortcut), bridge-over-underpass elevation isolation,
    /// steep bluff drop refusal (<c>rusty-engine #13209</c> symmetric drops), hidden footbridge washout &amp;
    /// <see cref="FieldArea"/> closure replanning, <c>v0.1.114-dev</c> <c>R13148-12</c> scheduled-crossing rescan,
    /// incremental <c>PrepareStep</c> / <c>InvalidateRegion</c>, mid-field <see cref="FieldRoadState"/> save/reload parity,
    /// and real <see cref="WanderingOpenGround"/> over generated <see cref="WorldMap"/>.
    /// </summary>
    private static void CheckFieldNetworkOpenGroundRoadJoinsCrossingsAndSave()
    {
        using EngineTestHost host = EngineTestHost.Create();
        host.Call(engine =>
        {
            // 1. Valley proof over real Engine ISpatialService: road fork, 2m river inside coarse column cx=10 [40..44],
            //    walker-only 1.0m footbridge at z=4, stone road bridge at y=3.5m over y=0m underpass, east branch,
            //    steep 2.6m bluff, and unreachable moat island.
            Road westRoad = new("west-road", Land,
                [new(4, 0, 8), new(28, 0, 8), new(28, 0, -20), new(36, 3.5f, -20), new(56, 3.5f, -20), new(64, 0, -20), new(76, 0, -20)],
                [new Gate("bridge-gate", 52)]);
            Road eastBranch = new("east-branch", Land, [new(64, 0, 12), new(64, 0, -20), new(64, 0, -40)]);
            RoadNetwork valleyRoads = new(
                [westRoad, eastBranch],
                [new RoadJunction("east-junc", [new OnRoad(westRoad, 88), new OnRoad(eastBranch, 32)])],
                [
                    new RoadPlace("fork", new OnRoad(westRoad, 24)),
                    new RoadPlace("store", new OnRoad(westRoad, westRoad.Length)),
                    new RoadPlace("south-branch", new OnRoad(eastBranch, 0)),
                ]);
            Dictionary<string, RoadProfile> valleyProfiles = new(StringComparer.Ordinal)
            {
                [westRoad.Name] = new(westRoad.Name, LegMode.Walk, false, false, false, [new(0, westRoad.Length, 10d, LegMode.Walk)]),
                [eastBranch.Name] = new(eastBranch.Name, LegMode.Walk, false, false, false, [new(0, eastBranch.Length, 10d, LegMode.Walk)]),
            };
            TestValleyOpenGround valley = new();

            (ExpeditionRoads roads, _, _, _, _) = CreateHarness(new ExpeditionRoadsHooks(), startWorldSeconds: 400d);
            using (roads)
            {
                roads.AllowNightMultiplier = false;
                roads.AttachFieldNetwork(engine.Spatial, valley, valleyRoads, valleyProfiles);

                // Incremental PrepareStep completes cleanly across bounded steps.
                int prepSteps = 0;
                while (!roads.PrepareFieldStep(maxCells: 128) && ++prepSteps < 128) { }
                Check.That(roads.IsFieldPrepared(), $"incremental PrepareFieldStep completed in {prepSteps} step(s)");

                // (a) Walker (no sled) leaves west road at fork, crosses open meadow + 1.0m footbridge to join east branch when bridge-gate is shut.
                roads.SetGateOpen("bridge-gate", open: false, alsoUpdateKnowledge: true);
                roads.ConfigureTransport(null, boatWithParty: false, sledWithParty: false, walkLoadMultiplier: 1d);
                RouteChoices walkerChoices = roads.PreviewFieldRoutes(TravelPoint.Place("fork"), "south-branch");
                Check.That(walkerChoices.HasRoute && walkerChoices.Best is not null,
                    $"walker leaves road via field & footbridge ({walkerChoices.WhyNot})");
                Check.That(walkerChoices.Best!.Legs.Any(l => FieldRoad.IsFieldRoad(l.Leg.Road)), "walker route uses FieldRoad leg");
                Check.That(walkerChoices.Best.Legs.Any(l => l.Leg.Road.Gates.Any(g => g.Name == "footbridge")), "walker route uses footbridge crossing");

                // (b) Sled (BodyWidth 1.6m > 1.0m footbridge) is refused at footbridge when bridge-gate is shut!
                roads.ConfigureTransport(null, boatWithParty: false, sledWithParty: true, walkLoadMultiplier: 1.2d);
                RouteChoices sledChoices = roads.PreviewFieldRoutes(TravelPoint.Place("fork"), "store");
                Check.That(!sledChoices.HasRoute, "sled cannot cross 1.0m footbridge when bridge-gate is shut");
                Check.That(sledChoices.WhyNot is not null && sledChoices.WhyNot.Contains("footbridge", StringComparison.OrdinalIgnoreCase)
                    && sledChoices.WhyNot.Contains("narrow", StringComparison.OrdinalIgnoreCase),
                    $"sled refusal names narrow footbridge ({sledChoices.WhyNot})");

                // (c) River bisecting coarse cell cx=10 [40..44]: shutting both crossings blocks false shortcuts across water!
                roads.ConfigureTransport(null, boatWithParty: false, sledWithParty: false, walkLoadMultiplier: 1d);
                roads.SetCrossingOpen("footbridge", open: false, alsoUpdateKnowledge: true);
                valley.SetFootbridgeAreaClosed(true);
                roads.InvalidateFieldRegion(new Vector2(39f, 3f), new Vector2(45f, 5f));
                Spot westBank = new(Land, new Vector3(40.3f, 0f, -6f), Quaternion.Identity);
                Spot eastBank = new(Land, new Vector3(43.7f, 0f, -6f), Quaternion.Identity);
                RouteChoices blockedRiver = roads.PreviewFieldRoutes(TravelPoint.Field(westBank, 0), TravelPoint.Field(eastBank, 0));
                Check.That(!blockedRiver.HasRoute, "no false shortcut across river bisecting one coarse cell");

                // Re-open footbridge with InvalidateRegion -> detours south around river via z=4 footbridge (> 20m)!
                roads.SetCrossingOpen("footbridge", open: true, alsoUpdateKnowledge: true);
                valley.SetFootbridgeAreaClosed(false);
                roads.InvalidateFieldRegion(new Vector2(39f, 3f), new Vector2(45f, 5f));
                RouteChoices viaFootbridge = roads.PreviewFieldRoutes(TravelPoint.Field(westBank, 0), TravelPoint.Field(eastBank, 0));
                Check.That(viaFootbridge.HasRoute && viaFootbridge.Best!.Distance > 20d,
                    $"re-opened footbridge detours across river cleanly ({viaFootbridge.Best?.Distance:F1}m)");

                // (d) Underpass at y=0 beneath y=3.5m stone bridge preserves elevation and never jumps onto bridge deck.
                Spot startMeadow = new(Land, new Vector3(18f, 0f, 12f), Quaternion.Identity);
                Spot underpass = new(Land, new Vector3(52f, 0f, -20f), Quaternion.Identity);
                RouteChoices viaUnderpass = roads.PreviewFieldRoutesVia(
                    TravelPoint.Field(startMeadow, 0),
                    TravelPoint.Field(underpass, 0),
                    TravelPoint.Place("store"));
                Check.That(viaUnderpass.HasRoute && viaUnderpass.Best is not null,
                    $"waypoint route via y=0 underpass succeeds ({viaUnderpass.WhyNot})");
                foreach (RouteLegPreview leg in viaUnderpass.Best!.Legs)
                {
                    if (!FieldRoad.IsFieldRoad(leg.Leg.Road))
                    {
                        Spot joinSpot = leg.Leg.Road.At(leg.Leg.FromMetres, leg.Leg.Direction);
                        Check.That(joinSpot.Feet.Y <= 0.75f, $"underpass route never joined elevated y=3.5 bridge deck (y={joinSpot.Feet.Y:F2})");
                    }
                }

                // (e) Steep 2.6m bluff refuses symmetrically with "too steep to come down" (rusty-engine #13209).
                Spot bluffTop = new(Land, new Vector3(76f, 2.6f, 1f), Quaternion.Identity);
                RouteChoices toBluff = roads.PreviewFieldRoutes(TravelPoint.Field(startMeadow, 0), TravelPoint.Field(bluffTop, 0));
                Check.That(!toBluff.HasRoute && toBluff.WhyNot is not null
                    && toBluff.WhyNot.Contains("too steep to come down", StringComparison.OrdinalIgnoreCase),
                    $"steep bluff respects #13209 symmetric drop refusal ({toBluff.WhyNot})");

                // (f) v0.1.114-dev R13148-12 scheduled-crossing rescan: open bridge-gate, close footbridge at arrival time t >= 401 ->
                //     FieldNetwork rescans road joins/exits and routes cleanly over the stone road bridge!
                roads.SetGateOpen("bridge-gate", open: true, alsoUpdateKnowledge: true);
                WanderingFieldRoutePolicy scheduledPolicy = roads.BuildFieldRoutePolicy(
                    knownCrossingRefusal: (c, moment) => c.Name == "footbridge" && moment >= 401d ? "footbridge closes at high tide" : null);
                RouteChoices scheduled = roads.PreviewFieldRoutes(TravelPoint.Field(startMeadow, 0), "south-branch", startTime: 400d, policy: scheduledPolicy);
                Check.That(scheduled.HasRoute && scheduled.Best!.Legs.Any(l => l.Leg.Road.Name == westRoad.Name),
                    $"R13148-12 scheduled crossing closure rescans joins and discovers stone bridge ({scheduled.WhyNot})");

                // (g) Hidden footbridge washout (unknown closed FieldArea + crossing) does not leak into preview, stops on dry west bank,
                //     learns closure, replans remaining trip via stone bridge, AND mid-field save/reload matches continuous travel!
                roads.SetCrossingOpen("footbridge", open: false, alsoUpdateKnowledge: false);
                valley.SetFootbridgeAreaClosed(true);
                RouteChoices unaware = roads.PreviewFieldRoutes(TravelPoint.Field(startMeadow, 0), "south-branch");
                Check.That(unaware.HasRoute && unaware.Best!.Legs.Any(l => l.Leg.Road.Gates.Any(g => g.Name == "footbridge")),
                    "hidden footbridge washout does not leak into unaware preview");
                Check.That(roads.GoByPreview(unaware.Best!, destination: "south-branch") is null, "setting out on unaware field route succeeds");
                TravelStep hitWashout = roads.AdvanceTravel(60d);
                Check.Equal(TravelPhase.Blocked, hitWashout.Phase, "actual travel stops at hidden washed-out footbridge");
                Check.That(roads.Travel.Where().Feet.X < 40.5f, $"stopped on dry west approach bank (x={roads.Travel.Where().Feet.X:F2})");
                Check.That(roads.Knowledge.KnowsCrossingClosed("footbridge", out _), "hitting washout teaches TravelKnowledge");

                double elapsedBefore = roads.Travel.Elapsed;
                double distBefore = roads.Travel.Distance;
                double fatigueBefore = roads.Travel.CostOf(TravelConditionModel.FatigueCostKind);

                RouteChoices detour = roads.PreviewFieldRoutes(roads.CurrentTravelPoint(0), "south-branch");
                Check.That(detour.HasRoute && detour.Best!.Legs.Any(l => l.Leg.Road.Name == westRoad.Name),
                    "after discovering washout, FieldNetwork replans via stone road bridge");
                Check.That(roads.GoByPreview(detour.Best!, destination: "south-branch") is null, "reroute onto stone bridge succeeds");
                Check.That(Math.Abs(roads.Travel.Elapsed - elapsedBefore) < 1e-6
                    && Math.Abs(roads.Travel.Distance - distBefore) < 1e-6
                    && Math.Abs(roads.Travel.CostOf(TravelConditionModel.FatigueCostKind) - fatigueBefore) < 1e-6,
                    "field reroute preserves prior elapsed time, distance, and fatigue");

                // Save mid-trip across a FieldRoad leg through RoadTravelCodec and verify exact parity on arrival!
                roads.AdvanceTravel(2d);
                RoadTravelSaveSnapshot midSnap = RoundTrip(roads.SaveSnapshot());
                Check.That(midSnap.SavedFieldRoads.Count > 0, $"mid-field save persisted {midSnap.SavedFieldRoads.Count} FieldRoadState(s)");

                // Finish continuous baseline.
                roads.AdvanceTravel(120d);
                Check.Equal(TravelPhase.Arrived, roads.Travel.Phase, "continuous rerouted trip arrived");
                double expectedClock = roads.Clock.Now;
                double expectedDist = roads.Travel.Distance;
                double expectedFatigue = roads.Travel.CostOf(TravelConditionModel.FatigueCostKind);
                Vector3 expectedPos = roads.Travel.Where().Feet;

                // Restore mid-field snapshot into a fresh ExpeditionRoads + same OpenGround and finish!
                EntityStore e2 = new();
                e2.Register(EngineComponentTypes.Transform);
                Ledger<object, string> l2 = new(new TestActorMaker());
                ActorId p2 = l2.Know(ActorOrigin.Named("player"));
                TestRosterRules rr2 = new();
                Roster ros2 = new(e2, l2, rr2);
                ros2.Lived(midSnap.Clock.Now);
                ros2.Send(p2, Whereabouts.At(new Spot(Land, Vector3.Zero)));
                ros2.Place();
                using ExpeditionRoads restored = new(p2, l2, ros2, midSnap.Clock.Now, new ExpeditionRoadsHooks(), midSnap.Clock, Land);
                restored.AllowNightMultiplier = false;
                restored.AttachFieldNetwork(engine.Spatial, valley, valleyRoads, valleyProfiles);
                restored.RestoreSnapshot(midSnap);
                restored.AdvanceTravel(120d);
                Check.Equal(TravelPhase.Arrived, restored.Travel.Phase, "reloaded mid-field trip arrived");
                Check.That(Math.Abs(restored.Clock.Now - expectedClock) < 1e-3
                    && Math.Abs(restored.Travel.Distance - expectedDist) < 1e-3
                    && Math.Abs(restored.Travel.CostOf(TravelConditionModel.FatigueCostKind) - expectedFatigue) < 1e-4
                    && Vector3.Distance(restored.Travel.Where().Feet, expectedPos) < 0.05f,
                    $"mid-field save/reload parity matches continuous travel (clock {restored.Clock.Now:F3} vs {expectedClock:F3}, dist {restored.Travel.Distance:F2} vs {expectedDist:F2})");
            }

            // 2. Real generated regional WorldMap wrapped in WanderingOpenGround.ForMap:
            //    verify preview and live FieldRoad movement match exact arrival time & fatigue!
            WorldMap regional = WorldMapGenerator.Generate(new TerrainConfiguration(95UL, 2048));
            TravelCostModel regCost = new(regional);
            WanderingOpenGround regGround = WanderingOpenGround.ForMap(regional, regCost, place: Land);
            (ExpeditionRoads regRoads, _, _, _, _) = CreateHarness(new ExpeditionRoadsHooks(), startWorldSeconds: 400d);
            using (regRoads)
            {
                regRoads.AllowNightMultiplier = false;
                regRoads.AttachFieldNetwork(engine.Spatial, regGround);
                int nStart = TravelRouter.Nearest(regCost, Vector2.Zero);
                int nGoal = TravelRouter.Nearest(regCost, new Vector2(-449.5f, -249.5f));
                Vector2 s2 = new((float)regional.Grid.X(nStart), (float)regional.Grid.Z(nStart));
                Vector2 g2 = new((float)regional.Grid.X(nGoal), (float)regional.Grid.Z(nGoal));
                Spot sSpot = new(Land, new Vector3(s2.X, (float)regional.Sample(s2.X, s2.Y).Elevation, s2.Y));
                Spot gSpot = new(Land, new Vector3(g2.X, (float)regional.Sample(g2.X, g2.Y).Elevation, g2.Y));

                RouteChoices regChoices = regRoads.PreviewFieldRoutes(TravelPoint.Field(sSpot, 0), TravelPoint.Field(gSpot, 0));
                Check.That(regChoices.HasRoute && regChoices.Best is not null, $"regional WanderingOpenGround routes cleanly ({regChoices.WhyNot})");
                RoutePreview best = regChoices.Best!;
                Check.That(best.Legs.Any(l => FieldRoad.IsFieldRoad(l.Leg.Road)), "regional WanderingOpenGround emits FieldRoad leg");
                Check.That(regRoads.GoByPreview(best, destination: "Tundra") is null, "regional FieldRoad trip starts");
                regRoads.AdvanceTravel(best.Duration + 10d);
                Check.Equal(TravelPhase.Arrived, regRoads.Travel.Phase, "regional FieldRoad trip arrives");
                Check.That(Math.Abs(regRoads.Clock.Now - best.ArrivalTime) < 1e-2,
                    $"regional FieldRoad live arrival ({regRoads.Clock.Now:F3}) matches preview ({best.ArrivalTime:F3})");
                Check.That(Math.Abs(regRoads.Travel.CostOf(TravelConditionModel.FatigueCostKind) - best.CostOf(TravelConditionModel.FatigueCostKind)) < 1e-3,
                    "regional FieldRoad live fatigue matches preview");
            }
        });
    }

    /// <summary>
    /// Verifies <see cref="Journeys.LiesAcross"/> + <see cref="Journeys.TryAgain"/> via <see cref="ExpeditionRoads"/> (#13265):
    /// identical obstruction halt and post-clear arrival moments whether near (InPlay), far (off-screen), or alternating
    /// with save/reload; sequential obstructions on one road; zero delay when cleared early; patrol turnaround (<c>:rev</c>)
    /// mapping; and <see cref="RoadRanges"/> refresh on halt/clear.
    /// </summary>
    private static void CheckRoadObstructionsLiesAcrossTryAgainAndSave()
    {
        // Place the road at Z = 500 so the player's own feet at (0, 0, 0) stay on Ground.Ready while the
        // road itself can independently be near (Ground.Ready -> InPlay=true) or far (Ground.Elsewhere -> InPlay=false).
        Road lane = new("timber-lane", Land, [new(0, 0, 500), new(300, 0, 500)]);
        const double Start = 400d;
        const double Speed = 5d;
        const double FirstObstacleM = 90d;
        const double SecondObstacleM = 180d;

        // 1. Near (InPlay=true), Far (InPlay=false), and Alternating + save/reload MUST agree on halt metre, halt moment, and arrival moment!
        foreach (string mode in (string[])["far", "near", "alternating-save"])
        {
            double arrivedAt = double.NaN;
            ExpeditionRoadsHooks hooks = new()
            {
                OnJourneyArrived = (j, at) => { if (j.Name == "cart-1") arrivedAt = at; },
            };
            (ExpeditionRoads roads, _, Ledger<object, string> ledger, Roster roster, TestRosterRules rosterRules) = CreateHarness(hooks, startWorldSeconds: Start);
            roster.Step(Start);
            using (roads)
            {
                bool roadReady = mode == "near";
                ActorGround RoadGround(Spot spot) => spot.Feet.Z < 50f ? ActorGround.Ready : (roadReady ? ActorGround.Ready : ActorGround.Elsewhere);
                rosterRules.GroundOverride = spot => roads.ResolveGroundOverride(spot) ?? RoadGround(spot);

                ActorId driver = ledger.Know(ActorOrigin.Named("road:cart-1"));
                Journey cart = roads.LaunchRoadTraveller("cart-1", "Timber cart", lane, Speed, driver, hostile: false, patrolLoop: false);
                Check.That(roads.PlaceRoadObstruction("storm-timber", lane.Name, FirstObstacleM),
                    $"[{mode}] PlaceRoadObstruction wires LiesAcross");
                Check.Equal(new Across("storm-timber", FirstObstacleM), cart.Across, $"[{mode}] cart.Across records obstruction");
                Check.Equal(Start + (FirstObstacleM / Speed), cart.Next, $"[{mode}] cart.Next targets obstruction metre");

                ExpeditionRoads active = roads;
                double t = Start;
                bool reloadedOnce = false;
                void AdvanceTo(double target)
                {
                    while (t < target - 1e-9)
                    {
                        double step = Math.Min(target - t, 1.5d);
                        if (mode == "alternating-save")
                            roadReady = ((int)((t - Start) / 3d) % 2) == 0;
                        t += step;
                        active.SyncClockTo(t);
                        if (mode == "alternating-save" && !reloadedOnce && t >= Start + 24d && active.Journeys.All.Count > 0)
                        {
                            reloadedOnce = true;
                            RoadTravelSaveSnapshot snap = RoundTrip(active.SaveSnapshot());
                            Check.Equal(1, snap.SavedObstructions.Count, "[alternating-save] snapshot persisted SavedRoadObstruction");
                            Check.Equal(new Across("storm-timber", FirstObstacleM), snap.Journeys[0].Across, "[alternating-save] snapshot persisted JourneyState.Across");

                            EntityStore s2 = new();
                            s2.Register(EngineComponentTypes.Transform);
                            Ledger<object, string> l2 = new(new TestActorMaker());
                            ActorId p2 = l2.Know(ActorOrigin.Named("player"));
                            _ = l2.Know(ActorOrigin.Named("road:cart-1"));
                            TestRosterRules rr2 = new();
                            Roster ros2 = new(s2, l2, rr2);
                            ros2.Lived(snap.Clock.Now);
                            ros2.Send(p2, Whereabouts.At(new Spot(Land, Vector3.Zero)));
                            ros2.Step(snap.Clock.Now);
                            ExpeditionRoads nextRoads = new(p2, l2, ros2, snap.Clock.Now, hooks, snap.Clock, Land);
                            rr2.GroundOverride = spot => nextRoads.ResolveGroundOverride(spot) ?? RoadGround(spot);
                            rr2.DirectedLookup = (who, _, moment) => nextRoads.Journeys.Where(who, moment);
                            rr2.RoomLookup = (who, near, body) => nextRoads.ResolveJourneyRoom(who, near, body);
                            nextRoads.RestoreSnapshot(snap);
                            active.Dispose();
                            active = nextRoads;
                            rosterRules = rr2;
                        }
                    }
                }

                // Advance past obstruction arrival (Start + 18s -> Start + 30s): halted cleanly at 90 m in all modes!
                AdvanceTo(Start + 30d);
                Journey currentCart = active.Journeys.All.Single(j => j.Name == "cart-1");
                if (mode == "near") Check.That(currentCart.InPlay, "[near] cart is actively in play while halted");
                if (mode == "far") Check.That(!currentCart.InPlay, "[far] cart stays off-screen while halted");
                Check.Equal(new Held(Halt.InTheWay, "storm-timber", Stays: true), currentCart.Held,
                    $"[{mode}] cart halted deterministically by storm-timber");
                Check.That(Math.Abs(currentCart.At(active.Clock.Now) - FirstObstacleM) < 1e-6,
                    $"[{mode}] cart stopped at exact obstruction metre ({currentCart.At(active.Clock.Now):F3})");
                Check.Equal(null, currentCart.Next, $"[{mode}] halted cart has null Next");

                // Clear obstruction at Start + 30s -> resumes immediately near or far and arrives at Start + 30 + (300-90)/5 = Start + 72s!
                Check.That(active.ClearRoadObstruction("storm-timber"), $"[{mode}] ClearRoadObstruction clears storm-timber");
                Check.Equal(null, currentCart.Across, $"[{mode}] cart.Across cleared");
                Check.Equal(null, currentCart.Held, $"[{mode}] cart.Held cleared (even while InPlay={currentCart.InPlay})");
                Check.That(currentCart.Next is double nextAt && Math.Abs(nextAt - (Start + 72d)) < 1e-6,
                    $"[{mode}] resumed cart targets exact arrival time ({currentCart.Next})");

                AdvanceTo(Start + 80d);
                Check.That(Math.Abs(arrivedAt - (Start + 72d)) < 1e-3,
                    $"[{mode}] cart arrived at identical moment Start+72s (got {arrivedAt:F3})");
                if (!ReferenceEquals(active, roads)) active.Dispose();
            }
        }

        // 2. Two sequential obstructions on one road + save/reload + early clear zero-delay + patrol turnaround (:rev) mapping!
        {
            double secondArrived = double.NaN;
            ExpeditionRoadsHooks hooks = new()
            {
                OnJourneyArrived = (j, at) => secondArrived = at,
            };
            (ExpeditionRoads roads, _, Ledger<object, string> ledger, Roster roster, TestRosterRules rosterRules) = CreateHarness(hooks, startWorldSeconds: Start);
            roster.Step(Start);
            using (roads)
            {
                ActorGround FarRoad(Spot spot) => spot.Feet.Z < 50f ? ActorGround.Ready : ActorGround.Elsewhere;
                rosterRules.GroundOverride = spot => roads.ResolveGroundOverride(spot) ?? FarRoad(spot);
                ActorId driver = ledger.Know(ActorOrigin.Named("road:patrol-1"));
                Journey patrol = roads.LaunchRoadTraveller("patrol-1", "Frontier patrol", lane, Speed, driver, hostile: false, patrolLoop: true);

                // Place two obstructions: 90 m and 180 m -> picks first (90 m).
                roads.PlaceRoadObstruction("washout-1", lane.Name, FirstObstacleM);
                roads.PlaceRoadObstruction("timber-2", lane.Name, SecondObstacleM);
                Check.Equal(new Across("washout-1", FirstObstacleM), patrol.Across, "first of two obstructions wins");

                roads.SyncClockTo(Start + 25d);
                Check.Equal(new Held(Halt.InTheWay, "washout-1", Stays: true), patrol.Held, "patrol halted at washout-1");

                // Save and reload right while held at washout-1 with timber-2 waiting behind it!
                RoadTravelSaveSnapshot snap = RoundTrip(roads.SaveSnapshot());
                Check.Equal(2, snap.SavedObstructions.Count, "both obstructions persisted in snapshot");

                EntityStore s2 = new();
                s2.Register(EngineComponentTypes.Transform);
                Ledger<object, string> l2 = new(new TestActorMaker());
                ActorId p2 = l2.Know(ActorOrigin.Named("player"));
                _ = l2.Know(ActorOrigin.Named("road:patrol-1"));
                TestRosterRules rr2 = new();
                Roster ros2 = new(s2, l2, rr2);
                ros2.Lived(snap.Clock.Now);
                ros2.Send(p2, Whereabouts.At(new Spot(Land, Vector3.Zero)));
                ros2.Step(snap.Clock.Now);
                using ExpeditionRoads reloaded = new(p2, l2, ros2, snap.Clock.Now, hooks, snap.Clock, Land);
                rr2.GroundOverride = spot => reloaded.ResolveGroundOverride(spot) ?? FarRoad(spot);
                rr2.DirectedLookup = (who, _, moment) => reloaded.Journeys.Where(who, moment);
                rr2.RoomLookup = (who, near, body) => reloaded.ResolveJourneyRoom(who, near, body);
                reloaded.RestoreSnapshot(snap);

                // Clear washout-1 -> automatically re-wires timber-2 at 180 m!
                Journey pReload = reloaded.Journeys.All.Single(j => j.Name == "patrol-1");
                Check.That(reloaded.ClearRoadObstruction("washout-1"), "cleared first obstruction after reload");
                Check.Equal(new Across("timber-2", SecondObstacleM), pReload.Across,
                    "clearing first obstruction automatically wires second obstruction ahead via LiesAcross");

                // Clear timber-2 BEFORE patrol reaches 180 m (at Start + 35s -> 90 + 50 = 140 m) -> zero extra delay!
                reloaded.SyncClockTo(Start + 35d);
                Check.That(pReload.Held is null && Math.Abs(pReload.At(reloaded.Clock.Now) - 140d) < 1e-3,
                    "patrol is moving at 140 m before reaching timber-2");
                Check.That(reloaded.ClearRoadObstruction("timber-2"), "cleared timber-2 before arrival");
                Check.Equal(null, pReload.Across, "no obstruction remains on road");

                // Place a new obstruction BEHIND the patrol at 100 m -> does NOT stop outbound leg,
                // instead stops the returning :rev patrol at 300 - 100 = 200 m along :rev!
                reloaded.PlaceRoadObstruction("back-washout", lane.Name, 100d);
                Check.Equal(null, pReload.Across, "obstruction placed behind patrol does not stop outbound leg");

                // Finish outbound leg (arrives at Start + 25 + (300 - 90)/5 = Start + 67s) and advance 50s into return leg (250 m > 200 m)!
                reloaded.SyncClockTo(Start + 120d);
                Check.That(Math.Abs(secondArrived - (Start + 67d)) < 1e-3, $"outbound leg finished uninterrupted at Start+67s ({secondArrived:F3})");
                Journey returning = reloaded.Journeys.All.Single(j => j.Name == "patrol-1");
                Check.Equal(lane.Name + ExpeditionRoads.PatrolReverseSuffix, returning.Road.Name, "patrol reversed onto :rev road");
                Check.Equal(new Held(Halt.InTheWay, "back-washout", Stays: true), returning.Held,
                    "returning :rev patrol halted automatically at mirrored obstruction metre");
                Check.That(Math.Abs(returning.At(reloaded.Clock.Now) - 200d) < 1e-6,
                    $"returning patrol halted at 300 - 100 = 200 m along :rev ({returning.At(reloaded.Clock.Now):F3})");

                Check.That(reloaded.ClearRoadObstruction("back-washout"), "cleared back-washout");
                Check.That(returning.Held is null && returning.Across is null, "returning patrol resumed after clearing back-washout");
            }
        }
    }

    private sealed class TestValleyOpenGround : IOpenGround
    {
        private readonly FieldCrossing[] crossings =
        [
            new FieldCrossing("footbridge", new(39.5f, 0f, 4f), new(44.5f, 0f, 4f), width: 1.0, layerA: 0, layerB: 0,
                midpoint: new(42f, 0.15f, 4f), crossingLayer: 0, kind: "narrow-path", costFactor: 1.05, areaId: 101),
        ];
        private readonly FieldArea[] areas = [new FieldArea(101, new(40.2f, -0.5f, 3.4f), new(43.8f, 1.5f, 4.6f), closed: false, reason: "footbridge washed out")];
        private ulong revision;

        public string Place => Land;
        public Vector2 Min => new(0, -48);
        public Vector2 Max => new(84, 24);
        public double CellSize => 4.0;
        public double LocalCheckStep => 0.5;
        public ulong Revision => revision;
        public IReadOnlyList<FieldCrossing> Crossings => crossings;
        public IReadOnlyList<FieldArea> Areas => areas;

        internal void SetFootbridgeAreaClosed(bool closed)
        {
            if (areas[0].Closed == closed) return;
            areas[0] = new FieldArea(101, new(40.2f, -0.5f, 3.4f), new(43.8f, 1.5f, 4.6f), closed: closed, reason: "footbridge washed out");
            revision++;
        }

        public int SurfacesAt(double x, double z, Span<GroundSurface> buffer)
        {
            bool inBridgeZ = z >= -21.6 && z <= -18.4;
            bool inPier = inBridgeZ && ((x >= 36.0 && x <= 38.5) || (x >= 45.5 && x <= 48.0) || (x >= 56.0 && x <= 58.0));
            bool onBridgeDeck = inBridgeZ && x >= 36.0 && x <= 56.0;
            bool inUnderpass = inBridgeZ && x > 48.0 && x < 56.0;
            bool inWestRamp = inBridgeZ && x >= 28.0 && x < 36.0;
            bool inEastRamp = inBridgeZ && x > 58.0 && x <= 64.0;
            bool inRiver = x >= 41.0 && x <= 43.0;
            bool inMoatOuter = x >= 64.0 && x <= 80.0 && z >= -46.0 && z <= -30.0;
            bool onIsland = x >= 68.0 && x <= 76.0 && z >= -42.0 && z <= -34.0;
            bool inMoat = inMoatOuter && !onIsland;

            int written = 0;
            if (inPier) buffer[written++] = new GroundSurface(0, 0f, "pier", Passable: false, WhyNot: "bridge pier");
            else if (inRiver || inMoat) buffer[written++] = new GroundSurface(0, -0.5f, "water", Passable: false, WhyNot: "deep water");
            else if (inUnderpass) buffer[written++] = new GroundSurface(0, 0f, "underpass", Passable: true, CostFactor: 1.0);
            else if (inWestRamp) buffer[written++] = new GroundSurface(0, (float)(3.5 * (x - 28.0) / 8.0), "ramp", Passable: true, CostFactor: 1.2);
            else if (inEastRamp) buffer[written++] = new GroundSurface(0, (float)(3.5 * (64.0 - x) / 6.0), "ramp", Passable: true, CostFactor: 1.2);
            else if (x >= 72.0 && x <= 80.0 && z >= -4.0 && z <= 6.0) buffer[written++] = new GroundSurface(0, 2.6f, "bluff", Passable: true, CostFactor: 1.2);
            else if (x >= 49.0 && x <= 57.0 && z >= 4.0 && z <= 10.0) buffer[written++] = new GroundSurface(0, 0f, "mud", Passable: true, CostFactor: 3.0);
            else buffer[written++] = new GroundSurface(0, 0f, "field", Passable: true, CostFactor: 1.0);

            if (onBridgeDeck) buffer[written++] = new GroundSurface(1, 3.5f, "bridge", Passable: true, CostFactor: 1.0);
            return written;
        }

        public bool AllowsLocalStep(in GroundPoint from, in GroundPoint to, out string? whyNot)
        {
            if ((from.Layer == 1 || to.Layer == 1) && from.Layer != to.Layer && MathF.Abs(from.Feet.Y - to.Feet.Y) > 0.75f)
            {
                whyNot = "bridge parapet blocks stepping off the deck";
                return false;
            }
            whyNot = null;
            return true;
        }
    }

    private sealed class TestActorMaker : IActorMaker<object, string>
    {
        public void Make(ActorId who, Actor actor, ActorOrigin origin, object? kept, string? notes)
        {
            actor.Add(new Body(new BodySize(0.4f, 1.8f)));
        }

        public object? Read(ActorId who, Actor actor, ActorOrigin origin) => null;
    }

    private sealed class TestRosterRules : IRosterRules
    {
        internal Func<Spot, ActorGround?>? GroundOverride { get; set; }
        internal Func<ActorId, string, double, Spot?>? DirectedLookup { get; set; }
        internal Func<ActorId, Spot, BodySize, Spot?>? RoomLookup { get; set; }

        public ActorGround GroundAt(in Spot spot) => GroundOverride?.Invoke(spot) ?? ActorGround.Ready;

        public Spot? Room(ActorId who, in Spot near, BodySize body) =>
            RoomLookup is not null ? RoomLookup(who, near, body) : near;

        public void CatchUp(ActorId who, Actor actor, in Lapse lapse) { }

        public Spot? Directed(ActorId who, string director, double moment) => DirectedLookup?.Invoke(who, director, moment);
    }
}
