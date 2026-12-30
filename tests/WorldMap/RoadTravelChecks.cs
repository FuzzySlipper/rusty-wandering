using System.Buffers;
using System.Numerics;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Land;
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
