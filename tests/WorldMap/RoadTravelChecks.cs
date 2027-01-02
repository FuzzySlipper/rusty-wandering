using System.Buffers;
using System.Numerics;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine.Entities;
using Rusty.Engine.Testing;
using RustyWorlds.Actors;
using RustyWorlds.Land;
using RustyWorlds.Places;
using RustyWorlds.Roads;
using RustyWorlds.Time;
using RustyWorlds.Walking;
using ActorGround = RustyWorlds.Actors.Ground;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Focused integration smoke checks proving Wandering Years' <see cref="ExpeditionRoads"/> and
/// <see cref="ExpeditionRoadNetwork"/> wire real settlements, boat/walk forecasts, and
/// <see cref="RoadTravelCodec"/> cleanly into <see cref="RustyWorlds.Roads"/> (#13196, #13457).
/// Pure <see cref="RustyWorlds.Roads"/> contract matrices live upstream in <c>RustyWorlds.Tests/Roads</c>.
/// </summary>
internal static class RoadTravelChecks
{
    private const string Land = "land";
    private static readonly SaveIdentity Identity = new(TerrainGeneratorContract.CurrentVersion, 0x13196UL);

    internal static void Run(WorldMap? continent = null)
    {
        CheckExpeditionRoadsProductSeamSmoke();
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

    /// <summary>
    /// Product seam smoke check: <see cref="ExpeditionRoadNetwork.BuildForTrip"/> forecast-driven walk vs canoe selection,
    /// winding river geometry + <see cref="RoadTravelCodec"/> reload, <see cref="ExpeditionRoads.Rest"/>, and live
    /// <see cref="ExpeditionRoads.LaunchRoadTraveller"/> watch reconstruction.
    /// </summary>
    private static void CheckExpeditionRoadsProductSeamSmoke()
    {
        bool stormOnRiver = false;
        int offered = 0;
        ExpeditionRoadsHooks MakeHooks() => new()
        {
            ActualWeatherMultiplier = (_, z, _) => stormOnRiver && z < -50f ? 4.0d : 1.0d,
            ForecastWeatherMultiplier = (_, z, _) => stormOnRiver && z < -50f ? 4.0d : 1.0d,
            DecideContact = entered => string.Equals(entered.Kind, "contact", StringComparison.Ordinal)
                ? MeetingDecision.Offer($"Meet {entered.Second.Id}?")
                : MeetingDecision.Pass,
            OnMeetingOffered = _ => offered++,
        };

        (ExpeditionRoads roads, _, Ledger<object, string> ledger, _, _) = CreateHarness(MakeHooks(), startWorldSeconds: 400d);
        using (roads)
        {
            roads.ConfigureTransport(Boats.Canoe, boatWithParty: true, sledWithParty: true, walkLoadMultiplier: 1.25d);

            TravelRoute walkRoute = new("Port", [new(0, 0), new(500, 100), new(1000, 0)], [1.0, 1.0]);
            TravelRoute boatRoute = new(
                "Port",
                [new(0, 0), new(300, -150), new(700, -150), new(1000, 0)],
                [0.2, 0.7, 0.2],
                RefinedLegs: 0,
                Modes: [LegMode.Walk, LegMode.Paddle, LegMode.Walk]);

            ExpeditionRoadGraph graph = ExpeditionRoadNetwork.BuildForTrip(
                "Port", walkRoute, boatRoute, place: Land, boatIgnoresSledLoad: !Boats.Canoe.CarriesSled);
            roads.UseGraph(graph);

            // Clear forecast chooses canoe; storm forecast along river flips Best to overland walk (R13196-7).
            RouteChoices clear = roads.PreviewRoutes("Port", from: graph.StartPoint!.Value, maxRoutes: 3);
            Check.That(clear.HasRoute && graph.IsBoatPreview(clear.Best), "clear forecast selects canoe route");
            stormOnRiver = true;
            RouteChoices stormy = roads.PreviewRoutes("Port", from: graph.StartPoint!.Value, maxRoutes: 3);
            Check.That(stormy.HasRoute && !graph.IsBoatPreview(stormy.Best), "storm forecast flips Best to overland walk");
            stormOnRiver = false;

            // Launch traveller on intersecting road, set out on boat route, advance onto paddle leg, and save/reload!
            Road traderRoad = new("trader-crossing", Land, [new(600, 0, -150), new(200, 0, -150)]);
            ActorId trader = ledger.Know(ActorOrigin.Named("road:wayfarer:smoke"));
            roads.LaunchRoadTraveller("wayfarer:smoke", "a river trader", traderRoad, speed: 4d, trader, hostile: false, patrolLoop: true, contactRange: 20d, contactExitRange: 34d);

            Check.That(roads.GoByPreview(clear.Best!, destination: "Port") is null, "boat trip sets out cleanly");
            roads.AdvanceTravel(20d);
            roads.Travel.Halt("Paused on river");
            Check.That(roads.BoatWithParty && roads.Afloat, "party is afloat with canoe on paddle leg");

            double clockBeforeRest = roads.Clock.Now;
            roads.Rest(hours: 2d);
            Check.That(roads.Clock.Now > clockBeforeRest, "ExpeditionRoads.Rest advances road clock cleanly");

            RoadTravelSaveSnapshot saved = RoundTrip(roads.SaveSnapshot());
            Check.That(saved.BoatWithParty && saved.SavedWatches.Any(w => w.WatchId == "contact:wayfarer:smoke"),
                "RoadTravelCodec round-trips BoatWithParty and SavedRangeWatch cleanly");

            (ExpeditionRoads restored, _, Ledger<object, string> ledger2, _, _) = CreateHarness(MakeHooks(), startWorldSeconds: saved.Clock.Now, savedClock: saved.Clock);
            using (restored)
            {
                _ = ledger2.Know(ActorOrigin.Named("road:wayfarer:smoke"));
                restored.RestoreSnapshot(saved);
                Check.That(restored.BoatWithParty && restored.Afloat, "restored trip preserves BoatWithParty and Afloat");
                Check.That(restored.Ranges.Watches.Any(w => w.Id == "contact:wayfarer:smoke"),
                    "RestoreSnapshot reconstructs live traveller contact watch automatically");
                TravelRoute? rebuilt = restored.RebuildPartyRoute();
                Check.That(rebuilt is not null && rebuilt.Points.Length >= 3 && rebuilt.Mode(0) == LegMode.Paddle,
                    "RebuildPartyRoute preserves remaining winding paddle geometry and mode");
            }
        }
    }

    /// <summary>Continental trail network smoke check: converts real generated trails and settlements into a <see cref="RoadNetwork"/>.</summary>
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
        using (roads)
        {
            roads.UseGraph(graph);
            RouteChoices choices = roads.PreviewRoutes(new OnRoad(first, 0), new OnRoad(first, first.Length));
            Check.That(choices.HasRoute && choices.Best!.Duration > 0d,
                $"real continent trail '{first.Name}' ({first.Length:F0}m) previews cleanly ({choices.Best?.Duration:F1}s)");
        }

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
            using (contRoads)
            {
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
            }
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
