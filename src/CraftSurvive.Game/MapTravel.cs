using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.People;
using CraftSurvive.Game.Modules.Places;
using CraftSurvive.Game.Modules.Sky;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Land;
using RustyWorlds.Places;
using RustyWorlds.Roads;
using PartyTravelState = CraftSurvive.Game.Modules.Travel.TravelState;
using WorldsTravelPhase = RustyWorlds.Roads.TravelPhase;

namespace CraftSurvive.Game;

/// <summary>
/// Overland travel on the map (#9467, Den design/overland-travel-mode): the party token plans
/// terrain-costed routes and travels them while the map is open, fast-forwarding the world clock.
/// Closing the map explores wherever the token stands.
/// </summary>
public sealed partial class CraftSurviveProduct
{
    private const float PartyRelocateMetres = 4;
    private const double PlayHoursPerSecond = 24d / WorldClock.DaySeconds;
    /// <summary>Travel status republishes each time this many game hours have passed, not every update.</summary>
    private const double TravelPublishHours = 0.1;
    /// <summary>A daytime camp halts the expedition this many game hours.</summary>
    private const double DayCampHours = 2;
    /// <summary>The expedition eats a ration once a whole one fits in the stomach.</summary>
    private static readonly double EatRationBelowSatiety = SurvivalRules.MaximumSatiety - ItemCatalog.Ration.Value;

    /// <summary>The travel speeds offered (#9552): game time passes this many times faster while the party moves.</summary>
    private static readonly int[] TravelSpeeds = [1, 2, 4];
    private int travelSpeed = 1;
    private TravelCostModel? travelCost;
    private PartyTravel? party;
    private double unpublishedTravelHours;
    private ExpeditionRoads? expeditionRoads;
    private RoadTravelStore? roadTravelStore;
    private RouteChoices? plannedRoadChoices;
    private RoutePreview? plannedRoadPreview;
    private string? plannedRoadDestination;
    private const string HaltLandingWhy = "halt";
    private bool plannedRoadIsNew;
    private bool pendingHaltOnStepDown;
    private MeetingOffer? pendingMeetingOffer;

    /// <summary>Optional test/diagnostic hooks for overriding forecast weather, landing room, driver room, or road sightings (#13196, #13245).</summary>
    internal Func<float, float, double, double>? TravelForecastWeatherOverride { get; set; }
    internal Func<Traveller, Spot, IReadOnlyList<Arrival>, Spot?>? TravelLandingRoomOverride { get; set; }
    internal Func<ActorId, Spot, RustyWorlds.Walking.BodySize, Spot?>? TravelJourneyRoomOverride { get; set; }
    internal Func<RangeEvent, MeetingDecision>? TravelMeetingPolicyOverride { get; set; }
    internal Action<MeetingOffer, Spot>? OnRoadMeetingLanded { get; set; }
    internal Func<SightingWatch, double, Spot, Spot, SightingCheck>? TravelSightingCheckOverride { get; set; }
    internal Func<SightingWatch, RustyWorlds.Noticing.Taking>? TravelSightingTakingOverride { get; set; }
    internal Func<SightingEvent, SightingReaction>? TravelSightingReactOverride { get; set; }
    internal Action<SightingEvent, string>? OnRoadSightingWarned { get; set; }

    /// <summary>Live <see cref="ExpeditionRoads"/> owner wiring <see cref="RustyWorlds.Roads"/> over Wandering's map travel (#13196).</summary>
    internal ExpeditionRoads? Roads => expeditionRoads;

    private TravelCostModel TravelCost => travelCost ??= new TravelCostModel(worlds.Current.Map) { Flooded = riverStage.Flooded };

    /// <summary>Initializes <see cref="ExpeditionRoads"/> and restores any saved <see cref="SaveManifest.TravelRoads"/> state (#13196).</summary>
    private void StartExpeditionRoads()
    {
        roadTravelStore = new RoadTravelStore(context.Engine, store, terrain.SaveIdentity);
        roadTravelStore.Start();
        RoadTravelSaveSnapshot? saved = roadTravelStore.Restored;
        bool hasSavedClock = saved is { Travel: not null } || saved is { Journeys.Count: > 0 };

        ExpeditionRoadsHooks hooks = new()
        {
            ActualWeatherMultiplier = (x, z, hours) => weather.Field.Sample(x, z, hours).Effects.TravelCost,
            ActualWeatherSupplyUse = (x, z, hours) => weather.Field.Sample(x, z, hours).Effects.SupplyUse,
            ActualWeatherSight = (x, z, hours) => weather.Field.Sample(x, z, hours).Effects.Sight,
            ForecastWeatherMultiplier = (x, z, hours) =>
                TravelForecastWeatherOverride?.Invoke(x, z, hours) ?? weather.Field.Sample(x, z, hours).Effects.TravelCost,
            ForecastWeatherSupplyUse = (x, z, hours) => weather.Field.Sample(x, z, hours).Effects.SupplyUse,
            HungerPerWorldSecond = () => SurvivalRules.Tuning(conditions.Difficulty).HungerPerSecond,
            HeightAt = (x, z) => worlds.Current.Map.Sample(x, z).Elevation,
            BiomeAt = (x, z) => WorldMap.Biome(worlds.Current.Map.Sample(x, z)),
            BoundRefusal = at => BoundRefusal(at.X, at.Y),
            RefusesSettingOut = TravelRefusalWhenSettingOut,
            ArrivalReady = (x, z) => player.ArrivalReady(x, z),
            FindLandingRoom = FindTravelLandingRoom,
            FindJourneyRoom = FindJourneyDriverRoom,
            DecideContact = entered => TravelMeetingPolicyOverride is not null
                ? TravelMeetingPolicyOverride(entered)
                : DefaultRoadContactDecision(entered),
            CheckSighting = (watch, moment, obs, tgt) => TravelSightingCheckOverride is not null
                ? TravelSightingCheckOverride(watch, moment, obs, tgt)
                : expeditionRoads!.EvaluateDefaultSighting(watch, moment, obs, tgt),
            SightingTaking = watch => TravelSightingTakingOverride is not null
                ? TravelSightingTakingOverride(watch)
                : new RustyWorlds.Noticing.Taking { Warns = 0, Follows = 0, Chance = 0 },
            ReactSighting = happened => TravelSightingReactOverride?.Invoke(happened),
            OnSightingWarned = HandleRoadSightingWarned,
            OnKnowledgeOrTraceMutated = () => noticing?.MarkUnsaved(),
            OnSteppedDown = HandleRoadSteppedDown,
            OnLandingFailed = end =>
            {
                pendingHaltOnStepDown = false;
                worldMessage = end.Why ?? $"Cannot land here ({end.How}).";
                PublishWorld();
            },
            OnMeetingOffered = HandleRoadMeetingOffered,
            OnMeetingPassed = HandleRoadMeetingPassed,
            OnMeetingMet = HandleRoadMeetingMet,
            OnChangedLeg = (_, _, _) => FollowBoat(),
            OnBlocked = (_, gate, _) => { worldMessage = $"Stopped at {gate.Name}."; },
            OnRoadObstructionChanged = () => autosave?.Ask(ExpeditionAutosave.Journey),
        };

        expeditionRoads = new ExpeditionRoads(
            actors.Player,
            actors.Ledger,
            actors.Roster,
            conditions.Time.Seconds,
            hooks,
            savedClock: hasSavedClock ? saved!.Clock : null,
            place: GameActors.Land,
            sightingKnowledge: noticing?.Knowledge,
            roadTraces: noticing?.Traces,
            sharedLocations: worldLocations);

        actors.GroundOverride = spot => expeditionRoads?.ResolveGroundOverride(spot);
        actors.DirectedLookup = (who, director, moment) => expeditionRoads?.Journeys.Where(who, moment);
        actors.RoomLookup = (who, near, body) => expeditionRoads?.ResolveJourneyRoom(who, near, body);
        actors.SuppressPlayerFollow = () => expeditionRoads?.IsActive == true;

        if (!worlds.Current.Map.Scale.Continental)
            AttachRegionalFieldNetwork(permanentRoads: null, permanentProfiles: null);

        if (saved is not null)
        {
            if (!worlds.Current.Map.Scale.Continental && saved.SavedPermanentRoads.Count > 0)
            {
                List<Road> restoredPermanent = [];
                Dictionary<string, RoadProfile> restoredProfiles = new(StringComparer.Ordinal);
                foreach (SavedRoadDefinition def in saved.SavedPermanentRoads)
                {
                    if (def.Name.EndsWith(ExpeditionRoads.PatrolReverseSuffix, StringComparison.Ordinal))
                        continue;
                    Road road = def.ToRoad();
                    restoredPermanent.Add(road);
                    restoredProfiles[road.Name] = def.Profile;
                }
                if (restoredPermanent.Count > 0)
                    AttachRegionalFieldNetwork(restoredPermanent, restoredProfiles);
            }
            expeditionRoads.RestoreSnapshot(saved);
            if (saved.Travel is not null)
            {
                boatWithParty = saved.BoatWithParty && boat.Boat is not null;
                sledWithParty = saved.SledWithParty;
                party = new PartyTravel(expeditionRoads.CurrentPosition2D);
                ApplySledLoad();
                expeditionRoads.ConfigureTransport(boat.Boat?.Spec, boatWithParty, sledWithParty, party.LoadMultiplier);
                if (encounter.Now.Stop is null && expeditionRoads.RebuildPartyRoute() is TravelRoute restoredRoute)
                {
                    PartyTravelState initialState = expeditionRoads.Travel.Phase == WorldsTravelPhase.Arrived
                        ? PartyTravelState.Arrived
                        : PartyTravelState.Paused;
                    party.Take(restoredRoute, initialState);
                }
                SyncPartyFromExpeditionRoads(expeditionRoads.Travel.Phase);
                if (expeditionRoads.Meetings.Offer is MeetingOffer openOffer)
                    pendingMeetingOffer = openOffer;
            }
            else if (saved.Fatigue > 0d)
            {
                party ??= new PartyTravel(PlayerGround);
                party.SetFatigue(saved.Fatigue);
            }
        }

        if (saved is null || (saved.Journeys.Count == 0 && saved.Travel is null))
            SeedGameplayRoadTraffic();
    }

    private void AttachRegionalFieldNetwork(IReadOnlyList<Road>? permanentRoads, IReadOnlyDictionary<string, RoadProfile>? permanentProfiles)
    {
        if (expeditionRoads is null || worlds.Current.Map.Scale.Continental) return;
        WanderingOpenGround ground = WanderingOpenGround.ForMap(
            worlds.Current.Map,
            TravelCost,
            flooded: riverStage.Flooded,
            place: GameActors.Land);
        RoadNetwork? roadNetwork = permanentRoads is { Count: > 0 } ? new RoadNetwork(permanentRoads) : null;
        expeditionRoads.AttachFieldNetwork(engine.Spatial, ground, roadNetwork, permanentProfiles);
    }

    private void HandleRoadSightingWarned(SightingEvent happened, string why)
    {
        OnRoadSightingWarned?.Invoke(happened, why);
        if (!string.Equals(happened.Observer, RoadSightingRules.PlayerHolder, StringComparison.Ordinal))
            return;
        // Player-facing warnings are built strictly from SightingEvent/Knowledge, never live hidden journey positions (#13149, #13245).
        if (pendingEvent is null && expeditionRoads?.Meetings.Offer is null)
            worldMessage = why;
    }

    /// <summary>
    /// Populates live gameplay road travellers (<see cref="Journeys.SetOut"/> + <see cref="RoadRanges.Watch"/>) on fresh worlds:
    /// itinerant <see cref="WorldNotables"/> explorers and frontier raiders on continents, or deterministic site-to-site
    /// road traders and raider patrols on regional maps (#13141, #13143, #13196 R13196-1).
    /// </summary>
    private void SeedGameplayRoadTraffic()
    {
        if (expeditionRoads is null) return;
        const double WayfarerSpeed = 4.0d;
        const double RaiderSpeed = 4.5d;
        const double ExplorerSpeed = 6.0d;
        const double MinRoadLengthMetres = 200d;
        const float MinHomeClearanceMetres = 180f;

        Vector2 homeAt = new((float)home.Home.X, (float)home.Home.Z);
        bool spawnedAny = false;

        List<Vector3> LiftPoints(IEnumerable<Vector2> pts)
        {
            List<Vector3> lifted = [];
            foreach (Vector2 p in pts)
            {
                Vector3 v = new(p.X, (float)worlds.Current.Map.Sample(p.X, p.Y).Elevation, p.Y);
                if (lifted.Count == 0 || Vector2.DistanceSquared(new(lifted[^1].X, lifted[^1].Z), p) > 0.01f)
                    lifted.Add(v);
            }
            return lifted;
        }

        if (worlds.Current.Map.Scale.Continental)
        {
            ulong worldSeed = unchecked((ulong)worlds.Current.Map.Configuration.Seed);
            foreach (ResolvedNotable entry in ResolveWorldNotables())
            {
                if (!entry.Spec.Itinerant || entry.CircuitLegs.Length == 0) continue;
                TrailLeg leg = WorldNotables.JourneyOf(entry, worldSeed, conditions.Time)?.Leg ?? entry.CircuitLegs[0];
                List<Vector3> pts = LiftPoints(leg.Waypoints.Select(w => new Vector2((float)w.X, (float)w.Z)));
                if (pts.Count < 2) continue;
                Road road = new($"explorer-road:{entry.Notable.NotableId}", GameActors.Land, pts);
                if (road.Length < MinRoadLengthMetres) continue;

                ActorId driver = actors.Ledger.Know(ActorOrigin.Named($"road:explorer:{entry.Notable.NotableId}"));
                expeditionRoads.LaunchRoadTraveller(
                    name: $"explorer:{entry.Notable.NotableId}",
                    displayName: entry.Notable.FullName,
                    road: road,
                    speed: ExplorerSpeed,
                    driver: driver,
                    hostile: false,
                    patrolLoop: true);
                spawnedAny = true;
            }

            TrailPaths? trails = SettledLand.Country(worlds.Current.Map).Paths;
            if (trails is not null)
            {
                TrailPath? remoteStretch = trails.Paths
                    .Where(p => p.Points.Length >= 2)
                    .OrderByDescending(p =>
                    {
                        var mid = p.Points[p.Points.Length / 2];
                        return Vector2.Distance(new Vector2((float)mid.X, (float)mid.Z), homeAt);
                    })
                    .FirstOrDefault(p =>
                    {
                        var mid = p.Points[p.Points.Length / 2];
                        return creatures.Sanctuary?.Invoke(mid.X, mid.Z) != true;
                    });
                if (remoteStretch is TrailPath stretch)
                {
                    List<Vector3> pts = LiftPoints(stretch.Points.Select(w => new Vector2((float)w.X, (float)w.Z)));
                    if (pts.Count >= 2)
                    {
                        Road raiderRoad = new("raider-road:frontier-0", GameActors.Land, pts);
                        if (raiderRoad.Length >= MinRoadLengthMetres)
                        {
                            ActorId raider = actors.Ledger.Know(ActorOrigin.Named("road:raiders:frontier-0"));
                            expeditionRoads.LaunchRoadTraveller(
                                name: "raiders:frontier-0",
                                displayName: "Frontier raiders",
                                road: raiderRoad,
                                speed: RaiderSpeed,
                                driver: raider,
                                hostile: true,
                                patrolLoop: true);
                            spawnedAny = true;
                        }
                    }
                }
            }
        }
        else
        {
            // Regional map: build deterministic overland roads from outer MapSites (and passable perimeter fallbacks),
            // staying clear of the starting home camp so fresh games have both friendly and hostile road traffic.
            float radius = (float)worlds.Current.Map.Radius;
            List<Vector2> candidates = [.. worlds.Current.Map.Sites
                .Select(s => new Vector2((float)s.X, (float)s.Z))
                .Where(p => Vector2.Distance(p, homeAt) >= MinHomeClearanceMetres)
                .OrderBy(p =>
                {
                    double a = Math.Atan2(p.Y - homeAt.Y, p.X - homeAt.X);
                    return a < 0d ? a + (2d * Math.PI) : a;
                })];

            // Supplement with deterministic passable outer-ring anchors in east/south/north sectors if few sites exist.
            foreach (double deg in new[] { 15d, 65d, 115d, -35d, -80d })
            {
                double rad = deg * Math.PI / 180d;
                Vector2 probe = homeAt + new Vector2((float)(Math.Cos(rad) * radius * 0.55f), (float)(Math.Sin(rad) * radius * 0.55f));
                if (TravelRouter.Nearest(TravelCost, probe) is int node and >= 0)
                {
                    Vector2 snapped = new((float)worlds.Current.Map.Grid.X(node), (float)worlds.Current.Map.Grid.Z(node));
                    if (Vector2.Distance(snapped, homeAt) >= MinHomeClearanceMetres
                        && candidates.All(c => Vector2.Distance(c, snapped) >= 160f))
                    {
                        candidates.Add(snapped);
                    }
                }
            }

            List<TravelRoute> chosenRoutes = [];
            for (int i = 0; i < candidates.Count && chosenRoutes.Count < 2; i++)
            {
                for (int j = i + 1; j < candidates.Count && chosenRoutes.Count < 2; j++)
                {
                    Vector2 a = candidates[i];
                    Vector2 b = candidates[j];
                    if (Vector2.Distance(a, b) < MinRoadLengthMetres) continue;
                    // Keep regional patrols in distinct sectors from the west spawn-to-tundra corridor when possible.
                    if (chosenRoutes.Count > 0 && Vector2.Distance(a, chosenRoutes[0].Points[0]) < 120f) continue;
                    if (TravelRouter.Plan(TravelCost, a, b, $"road-{chosenRoutes.Count}") is not TravelRoute route) continue;
                    if (route.Metres < MinRoadLengthMetres) continue;
                    if (route.Points.Any(pt => Vector2.Distance(pt, homeAt) < MinHomeClearanceMetres)) continue;
                    if (route.Points.Any(pt => pt.X < -100f && pt.Y < 0f)) continue;
                    chosenRoutes.Add(route);
                    break;
                }
            }

            // Relax sector filter only if a watery/unusual map couldn't form 2 routes outside the west quadrant.
            for (int i = 0; i < candidates.Count && chosenRoutes.Count < 2; i++)
            {
                for (int j = i + 1; j < candidates.Count && chosenRoutes.Count < 2; j++)
                {
                    Vector2 a = candidates[i];
                    Vector2 b = candidates[j];
                    if (Vector2.Distance(a, b) < MinRoadLengthMetres) continue;
                    if (chosenRoutes.Any(r => Vector2.Distance(r.Points[0], a) < 80f && Vector2.Distance(r.Points[^1], b) < 80f)) continue;
                    if (TravelRouter.Plan(TravelCost, a, b, $"road-{chosenRoutes.Count}") is not TravelRoute route) continue;
                    if (route.Metres < MinRoadLengthMetres) continue;
                    if (route.Points.Any(pt => Vector2.Distance(pt, homeAt) < 100f)) continue;
                    chosenRoutes.Add(route);
                    break;
                }
            }

            List<Road> regionalPermanentRoads = [];
            Dictionary<string, RoadProfile> regionalPermanentProfiles = new(StringComparer.Ordinal);

            // Permanent regional roads are cleared beaten tracks: give them clear-road walking speed so FieldNetwork
            // prefers joining and following established roads over bushwhacking across surrounding terrain (#13148, #13245).
            static RoadProfile BuildClearedRoadProfile(string roadName, double roadLength) => new(
                roadName,
                LegMode.Walk,
                RequiresBoat: false,
                RequiresUpstreamBoat: false,
                RequiresPortageBoat: false,
                Segments: [new RoadSegmentPace(0d, roadLength, TravelConditionModel.OpenGroundSpeedMetresPerSecond, LegMode.Walk)]);

            if (chosenRoutes.Count >= 1)
            {
                List<Vector3> pts = LiftPoints(chosenRoutes[0].Points);
                if (pts.Count >= 2)
                {
                    Road traderRoad = new("wayfarer-road:0", GameActors.Land, pts);
                    RoadProfile traderProfile = BuildClearedRoadProfile(traderRoad.Name, traderRoad.Length);
                    expeditionRoads.RegisterRoad(traderRoad, traderProfile);
                    regionalPermanentRoads.Add(traderRoad);
                    regionalPermanentProfiles[traderRoad.Name] = traderProfile;

                    ActorId trader = actors.Ledger.Know(ActorOrigin.Named("road:wayfarer:0"));
                    expeditionRoads.LaunchRoadTraveller(
                        name: "wayfarer:0",
                        displayName: "a road trader",
                        road: traderRoad,
                        speed: WayfarerSpeed,
                        driver: trader,
                        hostile: false,
                        patrolLoop: true);
                    spawnedAny = true;
                }
            }

            if (chosenRoutes.Count >= 2)
            {
                List<Vector3> pts = LiftPoints(chosenRoutes[1].Points);
                if (pts.Count >= 2)
                {
                    Road raiderRoad = new("raider-road:0", GameActors.Land, pts);
                    RoadProfile raiderProfile = BuildClearedRoadProfile(raiderRoad.Name, raiderRoad.Length);
                    expeditionRoads.RegisterRoad(raiderRoad, raiderProfile);
                    regionalPermanentRoads.Add(raiderRoad);
                    regionalPermanentProfiles[raiderRoad.Name] = raiderProfile;

                    ActorId raider = actors.Ledger.Know(ActorOrigin.Named("road:raiders:0"));
                    expeditionRoads.LaunchRoadTraveller(
                        name: "raiders:0",
                        displayName: "Road raiders",
                        road: raiderRoad,
                        speed: RaiderSpeed,
                        driver: raider,
                        hostile: true,
                        patrolLoop: true);
                    spawnedAny = true;
                }
            }

            if (regionalPermanentRoads.Count > 0)
                AttachRegionalFieldNetwork(regionalPermanentRoads, regionalPermanentProfiles);
        }

        if (spawnedAny)
        {
            actors.Changed();
            actors.Save();
        }
    }

    private void StepExpeditionLanding()
    {
        if (expeditionRoads is null) return;
        if (!expeditionRoads.IsActive)
            expeditionRoads.SyncClockTo(conditions.Time.Seconds);
        // Note: incremental PrepareFieldStep while mapOpen is deferred until rusty-worlds #13260 fixes
        // CoarseEngineGrid.PrepareStep int32 overflow when FieldNetwork.Routes runs after a partial PrepareStep.
        expeditionRoads.StepLanding();
    }

    private bool SaveExpeditionRoads()
    {
        if (expeditionRoads is null || roadTravelStore is null) return true;
        if (party is not null && !expeditionRoads.IsTravelMoving)
            expeditionRoads.SetFatigue(party.Fatigue);
        return roadTravelStore.Save(expeditionRoads.SaveSnapshot());
    }

    private void ResetExpeditionRoads(bool clearSave = false)
    {
        plannedRoadChoices = null;
        plannedRoadPreview = null;
        plannedRoadDestination = null;
        plannedRoadIsNew = false;
        pendingHaltOnStepDown = false;
        pendingMeetingOffer = null;
        if (actors is not null)
        {
            actors.GroundOverride = null;
            actors.DirectedLookup = null;
            actors.RoomLookup = null;
            actors.SuppressPlayerFollow = null;
        }
        expeditionRoads?.Dispose();
        expeditionRoads = null;
        worldLocations?.BindTravel(null, null);
        if (clearSave)
            roadTravelStore?.Clear();
        roadTravelStore = null;
    }

    /// <summary>
    /// Live refusal guard backing <see cref="ITravelRules.RefusesToGo"/> when <c>settingOut == true</c> (#13143, #13196, #13244):
    /// refuses leaving live play while submerged (<see cref="Modules.Survival.SurvivalModule.RefusesUnseen"/>),
    /// while a combat blow/swing or shot is active in <see cref="Strikes"/> / <see cref="Modules.Combat.BallisticsModule"/>,
    /// while lit powder fuses burn in <see cref="Blasts"/> / <see cref="Modules.Manipulation.BlastModule"/>, while down, or inside a separate space.
    /// </summary>
    private string? TravelRefusalWhenSettingOut()
    {
        if (player.InSeparateSpace) return "Leave this place before setting out.";
        if (player.Vitals.IsDown) return "You are down.";
        if (survival.RefusesUnseen() is string underWater) return underWater;
        if (combat.Fighting.LiveStrikes is Strikes liveStrikes && liveStrikes.Shots.Length > 0)
            return "Cannot set out while a shot is still in flight.";
        if (ballistics.HasActiveShots)
            return "Cannot set out while a shot is still in flight.";
        if (combat.Fighting.LiveBlasts is Blasts liveBlasts && liveBlasts.Lit.Length > 0)
            return "Cannot set out while a lit powder fuse is burning.";
        if (blast.LitCount > 0)
            return "Cannot set out while a lit powder fuse is burning.";
        if (HasActiveStrikeBlow())
            return "Cannot set out while a blow is under way.";
        return null;
    }

    private bool HasActiveStrikeBlow()
    {
        if (combat.IsSwinging) return true;
        if (!actors.Started) return false;
        foreach (ActorId who in actors.Roster.Awake)
        {
            if (!actors.Roster.TryGet(who, out Actor? actor) || !actor.TryGet(out Doing? doing)) continue;
            if (who == actors.Player && doing.IsActing) return true;
            if (IsActiveBlowHand(doing.Of(RustyWorlds.Actors.Hands.Right))
                || IsActiveBlowHand(doing.Of(RustyWorlds.Actors.Hands.Left))
                || IsActiveBlowHand(doing.Of(RustyWorlds.Actors.Hands.None)))
                return true;
        }
        return false;

        static bool IsActiveBlowHand(in HandState hand) =>
            hand.Is is DoingIs.Warning or DoingIs.Committed or DoingIs.Strike;
    }

    private Spot? FindTravelLandingRoom(Traveller who, Spot near, IReadOnlyList<Arrival> taken)
    {
        if (TravelLandingRoomOverride is not null)
            return TravelLandingRoomOverride(who, near, taken);

        Vector2 at2 = new(near.Feet.X, near.Feet.Z);
        if (BoundRefusal(at2.X, at2.Y) is not null && TravelRouter.Nearest(TravelCost, at2) is int inside and >= 0)
            at2 = new((float)worlds.Current.Map.Grid.X(inside), (float)worlds.Current.Map.Grid.Z(inside));

        if (StopsAfloat && boat.Boat is Boat craft)
        {
            if (FloatingNear(at2, craft.Spec) is not Vector2 afloatAt) return null;
            if (boat.SeatAt(afloatAt) is not Vector3 deck) return null;
            if (!player.CanTeleport(deck.X, deck.Y, deck.Z)) return null;
            return near with { Feet = new Vector3(afloatAt.X, deck.Y, afloatAt.Y) };
        }

        float groundY = (float)terrain.GroundAt(at2.X, at2.Y);
        Vector3 feet = player.WorldFeetPosition;
        bool relocating = Vector2.Distance(at2, new(feet.X, feet.Z)) > PartyRelocateMetres;
        if (relocating && !player.CanTeleport(at2.X, groundY + ArrivalClearance, at2.Y))
            return null;
        return near with { Feet = new Vector3(at2.X, groundY, at2.Y) };
    }

    private Spot? FindJourneyDriverRoom(ActorId who, Spot near, RustyWorlds.Walking.BodySize body)
    {
        if (TravelJourneyRoomOverride is not null)
            return TravelJourneyRoomOverride(who, near, body);
        if (!string.Equals(near.Place, GameActors.Land, StringComparison.Ordinal))
            return near;
        float groundY = (float)terrain.GroundAt(near.Feet.X, near.Feet.Z);
        return near with { Feet = new Vector3(near.Feet.X, groundY, near.Feet.Z) };
    }

    private MeetingDecision DefaultRoadContactDecision(RangeEvent entered)
    {
        if (!string.Equals(entered.Kind, "contact", StringComparison.Ordinal))
            return MeetingDecision.Pass;
        string other = entered.First.Actor == actors.Player ? entered.Second.Id : entered.First.Id;
        if (expeditionRoads is not null && expeditionRoads.TryGetTravellerMeta(other, out SavedRangeWatch meta))
        {
            if (meta.Hostile)
            {
                if (PartyInSanctuary || StopsAfloat || expeditionRoads.Afloat)
                    return MeetingDecision.Pass;
                return MeetingDecision.MeetNow($"{meta.DisplayName} bar the road!");
            }
            return MeetingDecision.Offer($"You meet {meta.DisplayName} on the road.");
        }
        return MeetingDecision.Offer($"You meet {other} on the road.");
    }

    private void ClearPlannedRoadPreview()
    {
        plannedRoadChoices = null;
        plannedRoadPreview = null;
        plannedRoadDestination = null;
        plannedRoadIsNew = false;
    }

    private void HandleRoadSteppedDown(Spot landed, string? why)
    {
        bool halting = pendingHaltOnStepDown || string.Equals(why, HaltLandingWhy, StringComparison.Ordinal);
        pendingHaltOnStepDown = false;

        conditions.Pass(0, save: true);
        // Invalidate the consumed preview so reopening the map without walking away rebuilds only the remaining route (#13196 R13196-6).
        ClearPlannedRoadPreview();
        Vector2 landed2 = new(landed.Feet.X, landed.Feet.Z);
        if (party is not null)
            party.SyncFromRoad(landed2, party.State == PartyTravelState.Arrived ? PartyTravelState.Arrived : PartyTravelState.Paused, expeditionRoads?.Fatigue ?? party.Fatigue);

        bool settledAfloat = SettleAfloat();
        if (!settledAfloat)
        {
            Vector3 feet = player.WorldFeetPosition;
            bool relocating = Vector2.Distance(landed2, new(feet.X, feet.Z)) > PartyRelocateMetres;
            if (relocating)
                _ = player.Teleport(landed2.X, terrain.GroundAt(landed2.X, landed2.Y) + ArrivalClearance, landed2.Y);
            SettleSled();
        }

        if (halting && party is not null)
        {
            if (settledAfloat && boat.Boat is Boat craft)
                party.Relocate(craft.Position);
            party.Stop();
            mapView?.ShowRoute(null);
            mapView?.MoveParty(party.Position);
            worldMessage = party.Last;
        }

        player.SaveContinuationNow();
        encounter.Settled();
        SaveJourney();
        if (halting)
            PublishWorld();
    }

    private void HandleRoadMeetingOffered(MeetingOffer offer)
    {
        pendingMeetingOffer = offer;
        party?.Pause();
        pendingEvent = TravelEvents.RoadMeeting(offer.OtherId, offer.Why, offer.Forced);
        worldMessage = offer.Why;
        PublishWorld();
    }

    private void HandleRoadMeetingPassed(MeetingOffer offer)
    {
        if (pendingMeetingOffer?.WatchId == offer.WatchId)
        {
            pendingMeetingOffer = null;
            if (pendingEvent?.Choices.Any(c => c.Id == TravelEvents.Meet) == true)
                pendingEvent = null;
        }
    }

    private void HandleRoadMeetingMet(MeetingOffer offer, Spot landed)
    {
        pendingMeetingOffer = null;
        if (pendingEvent?.Choices.Any(c => c.Id == TravelEvents.Meet) == true)
            pendingEvent = null;
        if (mapOpen) CloseMap();
        if (offer.Forced)
        {
            creatures.Ambush(TravelEvents.AmbushSize);
            encounter.Set(TravelEncounter.None with { Hunters = TravelEvents.AmbushSize });
            worldMessage = offer.Why;
        }
        else
        {
            worldMessage = $"Met {offer.OtherId} on the road.";
        }
        OnRoadMeetingLanded?.Invoke(offer, landed);
        SaveJourney();
        PublishWorld();
    }

    /// <summary>
    /// Builds a read-only <see cref="RoadNetwork"/> and <see cref="RoutePreview"/> from Wandering's candidate walk and boat routes
    /// before confirmation, returning the priced <see cref="RouteChoices"/> and graph so <see cref="PlanForParty"/> derives
    /// party route and sled/boat transport decisions from <see cref="RouteChoices.Best"/> (#13140, #13196 R13196-7).
    /// </summary>
    private (RouteChoices? Choices, ExpeditionRoadGraph? Graph) BuildAndPreviewRoadPlan(
        TravelRoute? walkRoute,
        TravelRoute? boatRoute,
        string destinationName,
        bool boatIgnoresSledLoad = false)
    {
        if (expeditionRoads is null || party is null) return (null, null);
        if ((walkRoute is null || walkRoute.Points.Length < 2) && (boatRoute is null || boatRoute.Points.Length < 2))
        {
            ClearPlannedRoadPreview();
            return (null, null);
        }

        expeditionRoads.ConfigureTransport(boat.Boat?.Spec, boatWithParty, sledWithParty, party.LoadMultiplier);
        expeditionRoads.SetFatigue(party.Fatigue);

        string prefix = string.Create(CultureInfo.InvariantCulture, $"trip-{conditions.Time.Seconds:F2}");
        ExpeditionRoadGraph graph = ExpeditionRoadNetwork.BuildForTrip(
            destinationName,
            walkRoute,
            boatRoute,
            heightAt: (x, z) => worlds.Current.Map.Sample(x, z).Elevation,
            place: GameActors.Land,
            prefix: prefix,
            boatIgnoresSledLoad: boatIgnoresSledLoad);
        expeditionRoads.UseGraph(graph);

        if (graph.StartPoint is OnRoad start)
        {
            RouteChoices choices = expeditionRoads.PreviewRoutes(destinationName, from: start, startTime: conditions.Time.Seconds);
            plannedRoadChoices = choices;
            plannedRoadPreview = choices.Best;
            plannedRoadDestination = destinationName;
            plannedRoadIsNew = true;
            return (choices, graph);
        }

        ClearPlannedRoadPreview();
        return (null, graph);
    }

    /// <summary>
    /// Rebuilds the paused route and <see cref="plannedRoadPreview"/> from the current landing spot using only the
    /// unspent fraction of the active segment so resuming after Explore here stays continuous (#13196 R13196-6).
    /// </summary>
    private void RebuildRemainingRoadPlan()
    {
        if (party is null || party.Route is null || expeditionRoads is null || expeditionRoads.IsActive) return;
        if (party.State is not (PartyTravelState.Paused or PartyTravelState.Planned)) return;
        if (party.RemainingRoute() is not TravelRoute remaining || remaining.Points.Length < 2) return;

        party.Take(remaining, party.State == PartyTravelState.Paused ? PartyTravelState.Paused : PartyTravelState.Planned);
        _ = BuildAndPreviewRoadPlan(
            remaining.ByBoat ? null : remaining,
            remaining.ByBoat ? remaining : null,
            remaining.Destination,
            boatIgnoresSledLoad: boat.Boat is { Spec.CarriesSled: false });
    }

    /// <summary>
    /// Plans a mixed open-ground + road-join overland route on regional maps using <see cref="FieldNetwork"/> (#13148, #13245),
    /// returning the projected <see cref="TravelRoute"/> and staging the real <see cref="FieldRoad"/> + permanent road
    /// <see cref="RoutePreview"/> in <see cref="plannedRoadPreview"/>; returns null to fall back cleanly to <see cref="TravelRouter"/>.
    /// </summary>
    private TravelRoute? TryPlanRegionalFieldRoute(Vector2 origin, Vector2 destination, string destinationName)
    {
        if (expeditionRoads is not { HasFieldNetwork: true, OpenGround: WanderingOpenGround ground } || party is null)
            return null;
        if (worlds.Current.Map.Scale.Continental) return null;

        // Preserve Wandering's existing map-click snapping for points clicked offshore or beyond bounds.
        Vector2 start2 = origin;
        Vector2 goal2 = destination;
        MapGrid grid = worlds.Current.Map.Grid;
        if (TravelRouter.Nearest(PartyCost, start2) is int sn and >= 0)
        {
            Vector2 nearestStart = new((float)grid.X(sn), (float)grid.Z(sn));
            if (Vector2.Distance(start2, nearestStart) > grid.Spacing || !PartyCost.Allows(start2))
                start2 = nearestStart;
        }
        if (TravelRouter.Nearest(PartyCost, goal2) is int gn and >= 0)
        {
            Vector2 nearestGoal = new((float)grid.X(gn), (float)grid.Z(gn));
            if (Vector2.Distance(goal2, nearestGoal) > grid.Spacing || !PartyCost.Allows(goal2))
                goal2 = nearestGoal;
        }
        if (!ground.Contains(start2) || !ground.Contains(goal2))
            return null;

        expeditionRoads.ConfigureTransport(boat.Boat?.Spec, boatWithParty, sledWithParty, party.LoadMultiplier);
        expeditionRoads.SetFatigue(party.Fatigue);

        Spot fromSpot = new(GameActors.Land, new Vector3(start2.X, (float)worlds.Current.Map.Sample(start2.X, start2.Y).Elevation, start2.Y));
        Spot toSpot = new(GameActors.Land, new Vector3(goal2.X, (float)worlds.Current.Map.Sample(goal2.X, goal2.Y).Elevation, goal2.Y));
        TravelPoint fromPoint = expeditionRoads.IsActive
            ? expeditionRoads.CurrentTravelPoint(layer: 0)
            : TravelPoint.Field(fromSpot, layer: 0);
        TravelPoint toPoint = TravelPoint.Field(toSpot, layer: 0);

        RouteChoices choices = expeditionRoads.PreviewFieldRoutes(fromPoint, toPoint, conditions.Time.Seconds);
        if (!choices.HasRoute || choices.Best is not RoutePreview best || best.Legs.Count == 0)
            return null;

        TravelRoute? projected = ExpeditionRoadNetwork.ToTravelRoute(best, destinationName, expeditionRoads.Profiles, ground, haulingSled: sledWithParty);
        if (projected is null || projected.Points.Length < 2)
            return null;

        plannedRoadChoices = choices;
        plannedRoadPreview = best;
        plannedRoadDestination = destinationName;
        plannedRoadIsNew = true;
        return projected;
    }

    /// <summary>Player-facing road sightings readout strictly from <see cref="RoadSightings"/> / <see cref="Knowledge"/> (never leaks hidden live positions, #13149, #13245).</summary>
    internal string RoadSightingsReadout() => expeditionRoads?.PlayerSightingsSummary(conditions.Time.Seconds) ?? "no road travel";

    /// <summary>Places a persistent overland road obstruction on <paramref name="roadName"/> via <see cref="Journeys.LiesAcross"/> (#13265).</summary>
    internal bool PlaceRoadObstruction(string what, string roadName, double metres) =>
        expeditionRoads is not null && expeditionRoads.PlaceRoadObstruction(what, roadName, metres);

    /// <summary>Clears a persistent overland road obstruction via <see cref="Journeys.TryAgain"/> (#13265).</summary>
    internal bool ClearRoadObstruction(string what) =>
        expeditionRoads is not null && expeditionRoads.ClearRoadObstruction(what);

    /// <summary>Read-only preview summary for <c>craft.travel.routes</c> (#13196).</summary>
    internal string RoadRoutesReadout()
    {
        if (expeditionRoads is null) return "no road travel";
        if (plannedRoadChoices is RouteChoices choices)
        {
            string options = choices.HasRoute
                ? string.Join(" | ", choices.Options.Select((o, idx) => $"#{idx}:{o.Describe()}"))
                : $"none ({choices.WhyNot ?? "no route"})";
            string incurred = expeditionRoads.IsActive
                ? string.Join(", ", expeditionRoads.Travel.IncurredCosts.Select(c => FormattableString.Invariant($"{c.Kind}={c.Amount:F3}")))
                : "none";
            return $"options=[{options}] incurred=[{incurred}]";
        }
        return expeditionRoads.Readout();
    }

    /// <summary>Live refusal readout for <c>craft.travel.refusal</c> (#13196).</summary>
    internal string RoadRefusalReadout() => expeditionRoads?.Travel.WhyNotGo() ?? "none";

    /// <summary>Inspects or acts on an open <see cref="RoadMeetings"/> offer for <c>craft.travel.meeting</c> (#13196).</summary>
    internal string RoadMeetingCommand(string action)
    {
        if (expeditionRoads is null) return "no road travel";
        string trimmed = (action ?? "status").Trim().ToLowerInvariant();
        if (trimmed == "status")
        {
            return expeditionRoads.Meetings.Offer is MeetingOffer offer
                ? $"phase={expeditionRoads.Meetings.Phase} other={offer.OtherId} forced={offer.Forced} at={offer.At:F3} why={offer.Why}"
                : $"phase={expeditionRoads.Meetings.Phase}";
        }
        if (trimmed == "meet")
        {
            if (expeditionRoads.Meetings.Offer is null) return "no meeting offer open";
            string? refused = expeditionRoads.AcceptMeeting();
            expeditionRoads.StepLanding();
            return refused is null ? $"landing phase={expeditionRoads.Meetings.Phase}" : $"refused: {refused}";
        }
        if (trimmed == "pass")
        {
            return expeditionRoads.Meetings.Pass() ? "passed" : "refused: cannot pass";
        }
        return "refused: expected status, meet, or pass";
    }


    /// <summary>
    /// When the map opens, the party stands where the player stands. A journey left paused or planned
    /// keeps its destination and is planned again from there, for however the party now travels.
    /// </summary>
    private void SyncPartyToPlayer()
    {
        // Where it stopped for an encounter or active RoadTravel, the party stays on the road (#12752, #13196).
        if (party is not null && encounter.Now.Stop is not null) return;
        if (party is not null && expeditionRoads is { IsActive: true })
        {
            mapView?.MoveParty(party.Position);
            return;
        }
        Vector3 feet = player.WorldFeetPosition;
        Vector2 here = new(feet.X, feet.Z);
        TravelRoute? resumed = null;
        if (party is null) party = new PartyTravel(here);
        else if (party.State != PartyTravelState.Travelling && Vector2.Distance(party.Position, here) > PartyRelocateMetres)
        {
            resumed = party.State is PartyTravelState.Planned or PartyTravelState.Paused ? party.Route : null;
            party.Relocate(here);
        }
        // Who travels is settled first - the boat, then the sled - so a resumed journey is planned for them,
        // by water too when the boat is beside the party (#9879 review).
        TakeBoatIfNear();
        HitchSledIfNear();
        if (resumed is not null)
        {
            (bool planned, string? byBoat) = PlanForParty(resumed.Points[^1], resumed.Destination);
            if (planned && party.Route is TravelRoute route) worldMessage = byBoat is null ? RoutePreview(route) : $"{byBoat} {RoutePreview(route)}";
        }
        else if (party.Route is not null && expeditionRoads is { IsActive: false } && plannedRoadPreview is null)
        {
            RebuildRemainingRoadPlan();
        }
        mapView?.MoveParty(party.Position);
        mapView?.ShowRoute(party.Route?.Points);
    }

    /// <summary>Plan a route to a destination; travel happens on the map.</summary>
    private void PlanTravel(Vector2 destination, string name)
    {
        if (player.InSeparateSpace) throw new FormatException("Leave this place before planning overland travel.");
        ShowMapView();
        party ??= new PartyTravel(destination);
        ApplySledLoad();
        (bool planned, string? byBoat) = PlanForParty(destination, name);
        mapView?.ShowRoute(party.Route?.Points);
        worldMessage = planned && party.Route is TravelRoute route ? RoutePreview(route) : party.Last;
        if (byBoat is not null) worldMessage = $"{byBoat} {worldMessage}";
        if (RouteBoundNote(destination) is string bounded) worldMessage = $"{bounded} {worldMessage}";
    }

    /// <summary>
    /// The plan as the player confirms it (#9472): distance and daylight hours, the rations the
    /// march should eat beyond the food in hand, and how dangerous the country at the far end is.
    /// Night travel lengthens the journey, so the rations are a floor.
    /// </summary>
    private string RoutePreview(TravelRoute route)
    {
        double hungerPerHour = SurvivalRules.Tuning(conditions.Difficulty).HungerPerSecond / PlayHoursPerSecond;
        double beyondInHand = route.Hours * hungerPerHour - Math.Max(0, survival.State.Satiety - EatRationBelowSatiety);
        int rations = (int)Math.Ceiling(Math.Max(0, beyondInHand) / ItemCatalog.Ration.Value);
        double homeKilometres = Vector2.Distance(route.Points[^1], new((float)home.Home.X, (float)home.Home.Z)) / 1000;
        string danger = TravelEventDirector.DangerName(TravelEventDirector.Danger(homeKilometres));
        return string.Create(CultureInfo.InvariantCulture,
            $"{party!.Last} At least {rations} ration{(rations == 1 ? "" : "s")} (carrying {inventory.Count(ItemCatalog.Ration) + (sledWithParty ? holdings.OnSled(ItemCatalog.Ration) : 0)}); danger {danger}; {(sledWithParty ? "hauling the sled" : "the sled stays behind")}. {WeatherOnRoute(route)} Set out to confirm.");
    }

    /// <summary>
    /// The forecast along a route (#9739): each front the party would meet, and about when, reading the
    /// weather where the party would be at the hour it would get there - rehearsing the march at the
    /// pace it will really keep (night, fatigue, load, weather) - so the player can wait, detour or prepare.
    /// </summary>
    private string WeatherOnRoute(TravelRoute route)
    {
        WorldTime start = conditions.Time;
        IReadOnlyList<(WeatherFront Front, double After)> met = party is null ? [] : RouteForecast.Encounters(party, weather.Field, weather.Hours,
            hours => WorldClock.IsNight(WorldClock.Advance(start, hours / PlayHoursPerSecond).DayFraction));
        if (met.Count == 0) return "Clear skies forecast.";
        return "Weather on the way: " + string.Join(", ", met.Select(seen => seen.After < 1
            ? $"{seen.Front.Kind.Name.ToLowerInvariant()} now"
            : string.Create(CultureInfo.InvariantCulture, $"{seen.Front.Kind.Name.ToLowerInvariant()} in about {seen.After:F0} h"))) + ".";
    }

    /// <summary>
    /// The map shows fronts within this many map radii of the party, but no further than the weather a party
    /// could meet in a few days on the road (#9813), and where each will be over this many hours.
    /// </summary>
    private const double WeatherShownRadii = 1.5, WeatherShownMetres = 100_000;
    private const double WeatherTrackHours = 24, WeatherTrackStepHours = 6;
    /// <summary>The map's fronts are redrawn once the clock has moved this many game hours.</summary>
    private const double WeatherRedrawHours = 0.1;
    private double weatherDrawnHours = double.NaN;
    private object? weatherDrawnOn;
    private int weatherDrawnRevision;
    /// <summary>
    /// The map shows where weather is without burying the land (#9813): fronts weaker than this are left
    /// off, and only this many nearest the party draw the trail of where they are heading.
    /// </summary>
    private const double WeatherShownStrength = 0.15;
    private const int WeatherTrailFronts = 6;

    /// <summary>Draws the fronts near the party on the map (#9739), again whenever the clock has moved on.</summary>
    private void ShowWeatherOnMap()
    {
        if (mapView is null) return;
        double hours = weather.Hours;
        if (ReferenceEquals(weatherDrawnOn, mapView) && weatherDrawnRevision == weather.Field.Revision && Math.Abs(hours - weatherDrawnHours) < WeatherRedrawHours) return;
        Vector2 at = party?.Position ?? new(player.WorldFeetPosition.X, player.WorldFeetPosition.Z);
        List<WeatherMarker> fronts = [];
        double edge = worlds.Current.Map.Radius;
        // Fronts that touch the world, nearest the party first; those still beyond its edge are not drawn.
        foreach (WeatherFront front in weather.Field.Alive(at.X, at.Y, hours, Math.Min(edge * WeatherShownRadii, WeatherShownMetres))
            .Where(front => Math.Abs(front.Centre(hours).X) <= edge + front.RadiusMetres && Math.Abs(front.Centre(hours).Y) <= edge + front.RadiusMetres)
            .Where(front => front.Strength(hours) >= WeatherShownStrength)
            .OrderBy(front => Vector2.Distance(front.Centre(hours), at)))
        {
            List<Vector2> track = [];
            for (double ahead = WeatherTrackStepHours; fronts.Count < WeatherTrailFronts && ahead <= WeatherTrackHours && hours + ahead <= front.EndHours; ahead += WeatherTrackStepHours)
                track.Add(front.Centre(hours + ahead));
            fronts.Add(new WeatherMarker(front.Kind.Id, front.Centre(hours), (float)front.RadiusMetres, (float)front.Strength(hours), [.. track]));
        }

        mapView.ShowWeather(fronts);
        weatherDrawnHours = hours;
        weatherDrawnOn = mapView;
        weatherDrawnRevision = weather.Field.Revision;
    }

    /// <summary>Choose how fast the journey runs; events still stop it whatever the speed.</summary>
    private void SetTravelSpeed(int speed)
    {
        if (!TravelSpeeds.Contains(speed)) throw new FormatException("Choose one of the offered travel speeds.");
        travelSpeed = speed;
        expeditionRoads?.SetTravelSpeed(speed);
        worldMessage = FormattableString.Invariant($"Travelling at ×{speed}.");
    }

    private bool IsRoadTravelInterrupted() =>
        pendingEvent is not null
        || expeditionRoads is { Meetings.Offer: not null }
        || expeditionRoads is { Travel.IsSteppingDown: true }
        || expeditionRoads is { Travel.Phase: WorldsTravelPhase.Blocked };

    private void TravelAction(string action)
    {
        if (party is null) throw new FormatException("Plan a route first.");
        switch (action)
        {
            case "go":
                if (pendingEvent is not null) throw new FormatException("Answer the event first.");
                if (party.Route is null || party.State is not (PartyTravelState.Planned or PartyTravelState.Paused))
                    throw new FormatException("Plan a route first.");
                bool escapingPursuit = StillAfterPlayer;
                if (expeditionRoads is not null)
                {
                    if (expeditionRoads.Travel.IsSteppingDown)
                        throw new FormatException(expeditionRoads.Meetings.Offer?.Why ?? "The expedition is making ready to stop here...");

                    expeditionRoads.ConfigureTransport(boat.Boat?.Spec, boatWithParty, sledWithParty, party.LoadMultiplier);
                    expeditionRoads.SetFatigue(party.Fatigue);
                    expeditionRoads.SetTravelSpeed(travelSpeed);

                    if (!expeditionRoads.IsActive)
                    {
                        expeditionRoads.SyncClockTo(conditions.Time.Seconds);
                        if (plannedRoadPreview is null && party.Route is not null)
                            RebuildRemainingRoadPlan();

                        TravelRoute? currentRoute = party.Route;
                        string? refusal = plannedRoadPreview is { Legs.Count: > 0 } preview && currentRoute is not null
                            ? expeditionRoads.GoByPreview(preview, destination: currentRoute.Destination, paused: escapingPursuit, refinedLegs: currentRoute.RefinedLegs)
                            : expeditionRoads.Travel.WhyNotGo();
                        if (refusal is not null) throw new FormatException(refusal);
                        plannedRoadIsNew = false;
                    }
                    else if (plannedRoadIsNew && plannedRoadPreview is { Legs.Count: > 0 } reroutePreview)
                    {
                        string? refusal = expeditionRoads.GoByPreview(reroutePreview, destination: party.Route.Destination, paused: escapingPursuit, refinedLegs: party.Route.RefinedLegs);
                        if (refusal is not null) throw new FormatException(refusal);
                        plannedRoadIsNew = false;
                    }
                    else if (escapingPursuit)
                    {
                        if (expeditionRoads.Travel.WhyNotGo() is string refused)
                            throw new FormatException(refused);
                    }
                    else if (!expeditionRoads.Travel.Resume(out string? resumeRefusal))
                    {
                        throw new FormatException(resumeRefusal ?? "Plan a route first.");
                    }
                    ClearThingsWhenAway();
                }
                else if (TravelRefusalWhenSettingOut() is string fallbackRefusal)
                {
                    throw new FormatException(fallbackRefusal);
                }
                if (escapingPursuit)
                {
                    encounter.Settled();
                    string escaped = SlipAway();
                    if (expeditionRoads is not null)
                    {
                        if (!expeditionRoads.IsActive)
                        {
                            // A road meeting landed synchronously during the escape wait and already closed the map / set worldMessage.
                            party.Pause();
                            return;
                        }
                        if (IsRoadTravelInterrupted())
                        {
                            SyncPartyFromExpeditionRoads(expeditionRoads.Travel.Phase);
                            string? reason = expeditionRoads.Meetings.Offer?.Why ?? pendingEvent?.Title;
                            worldMessage = reason is not null ? $"{escaped} {reason}" : escaped;
                            SaveJourney();
                            return;
                        }
                        if (expeditionRoads.Travel.Phase == WorldsTravelPhase.Paused
                            && !expeditionRoads.Travel.Resume(out string? resumeRefusal))
                        {
                            SyncPartyFromExpeditionRoads(expeditionRoads.Travel.Phase);
                            worldMessage = resumeRefusal is not null ? $"{escaped} {resumeRefusal}" : escaped;
                            SaveJourney();
                            return;
                        }
                    }
                    if (!party.Begin()) throw new FormatException("Plan a route first.");
                    worldMessage = $"{escaped} {party.Last}";
                    SaveJourney();
                    return;
                }
                if (!party.Begin()) throw new FormatException("Plan a route first.");
                encounter.Settled();

                break;
            case "pause":
                if (expeditionRoads is { IsActive: true } && !expeditionRoads.Travel.IsSteppingDown)
                    expeditionRoads.Travel.Halt("Paused.");
                party.Pause();
                if (expeditionRoads is { IsActive: true })
                {
                    conditions.Pass(0, save: true);
                    SaveJourney();
                }
                else
                {
                    SettleParty();
                }
                break;
            case "halt":
                if (expeditionRoads is { IsActive: true })
                {
                    if (expeditionRoads.Meetings.Offer is { Forced: true } forced)
                    {
                        worldMessage = forced.Why;
                        return;
                    }
                    if (expeditionRoads.Meetings.IsLanding)
                    {
                        worldMessage = "The expedition is making ready to meet on the road...";
                        return;
                    }
                    SyncPartyFromExpeditionRoads(party.State == PartyTravelState.Arrived ? WorldsTravelPhase.Arrived : WorldsTravelPhase.Paused);
                    party.Pause();
                    Vector2 haltPos = party.Position;
                    Spot haltTarget = new(GameActors.Land, new Vector3(haltPos.X, (float)worlds.Current.Map.Sample(haltPos.X, haltPos.Y).Elevation, haltPos.Y));
                    pendingHaltOnStepDown = true;
                    string? refused = expeditionRoads.StepDown(haltTarget, HaltLandingWhy);
                    if (refused is not null)
                    {
                        pendingHaltOnStepDown = false;
                        worldMessage = refused;
                        return;
                    }
                    expeditionRoads.StepLanding();
                    if (expeditionRoads.Travel.IsSteppingDown)
                    {
                        worldMessage = "The expedition is making ready to stop here...";
                        SaveJourney();
                    }
                    return;
                }
                // On the water the player is seated in the boat first, while the route still says so (#9879 review);
                // the token then stands at the boat.
                if (party.Afloat)
                {
                    // Paused while the boat's water is made ready (#11390), then stopped at the boat.
                    party.Pause();
                    _ = SettleParty(() =>
                    {
                        if (boat.Boat is Boat craft) party.Relocate(craft.Position);
                        party.Stop();
                        mapView?.MoveParty(party.Position);
                    });
                }
                else
                {
                    party.Stop();
                    _ = SettleParty();
                }

                ClearPlannedRoadPreview();
                mapView?.ShowRoute(null);
                mapView?.MoveParty(party.Position);
                break;
            case "camp":
                Camp();
                return;
        }
        worldMessage = party.Last;
    }

    /// <summary>A step longer than this between updates is a teleport, a rebase or a dungeon's door, not walking.</summary>
    private const float WalkStepLimitMetres = 25;
    /// <summary>Beyond this from the sled, first person prompts the player to bring the expedition by map (#9553).</summary>
    private const float SledLeashMetres = 1000;
    private Vector2? lastWalked;

    /// <summary>
    /// First person carries the journey's fatigue (#9553): ground walked tires the expedition at the
    /// map's rate for the country under the player, so walking is no way around the expedition's costs.
    /// </summary>
    private void AccrueWalkingFatigue()
    {
        if (mapOpen || player.InSeparateSpace) { lastWalked = null; return; }
        Vector2 here = new(player.WorldFeetPosition.X, player.WorldFeetPosition.Z);
        if (lastWalked is Vector2 before && Vector2.Distance(before, here) is float metres and > 0 and < WalkStepLimitMetres)
        {
            party ??= new PartyTravel(here);
            party.Walk(metres, TravelCost.MultiplierAt(here));
        }
        lastWalked = here;
    }

    /// <summary>The first-person reminders of the expedition: a turn-back at the world's bounds, a sled left far behind, and exhaustion.</summary>
    private string ExpeditionPrompt()
    {
        List<string> parts = [];
        if (TurnedBackPrompt() is string turnedBack) parts.Add(turnedBack);
        float fromSled = Vector2.Distance(new(player.WorldFeetPosition.X, player.WorldFeetPosition.Z), sled.Sled.Position);
        if (!player.InSeparateSpace && fromSled > SledLeashMetres)
            parts.Add(FormattableString.Invariant($"The sled is {fromSled / 1000:F1} km back: open the map to bring the expedition"));
        if (party is { Exhausted: true }) parts.Add("Exhausted: camp or rest to recover");
        // Weather that wounds anyone in the open (#9741) says so while the player stands in it.
        if (weather.Exposure is { Harm: > 0, Sheltered: false })
            parts.Add($"Take cover: the {weather.Here.Dominant?.Front.Kind.Name.ToLowerInvariant() ?? "weather"} wounds anyone in the open");
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Advance a travelling party by this update's time; the world clock follows it. The weather where
    /// the party walks (#9739) slows each leg, makes the march hungrier, and may wound.
    /// </summary>
    private void AdvanceTravel(double elapsedSeconds)
    {
        if (party is not { State: PartyTravelState.Travelling }) return;
        double spent;
        bool arrived;
        if (expeditionRoads is { IsActive: true })
        {
            if (!expeditionRoads.IsTravelMoving)
            {
                SyncPartyFromExpeditionRoads(expeditionRoads.Travel.Phase);
                PublishWorld();
                return;
            }
            expeditionRoads.SetTravelSpeed(travelSpeed);
            TravelStep step = expeditionRoads.StepTravel(elapsedSeconds);
            double spentSeconds = step.Elapsed;
            spent = spentSeconds * TravelConditionModel.GameHoursPerWorldSecond;
            arrived = step.Phase == WorldsTravelPhase.Arrived;
            SyncPartyFromExpeditionRoads(step.Phase);
            conditions.Pass(spentSeconds, save: step.Phase != WorldsTravelPhase.Moving);
            if (step.Phase != WorldsTravelPhase.Moving)
                SaveJourney();
        }
        else if (expeditionRoads is null)
        {
            WorldTime start = conditions.Time;
            double startHours = WeatherModule.Of(start);
            spent = party.Advance(elapsedSeconds * PartyTravel.HoursPerSecond * travelSpeed,
                hours => WorldClock.IsNight(WorldClock.Advance(start, hours / PlayHoursPerSecond).DayFraction),
                hours => weather.Field.Sample(party.Position.X, party.Position.Y, startHours + hours).Effects.TravelCost);
            arrived = party.State != PartyTravelState.Travelling;
            conditions.Pass(spent / PlayHoursPerSecond, save: arrived);
        }
        else
        {
            party.Pause();
            PublishWorld();
            return;
        }

        EnvironmentSample sky = weather.Field.Sample(party.Position.X, party.Position.Y, weather.Hours);
        survival.Journey(spent / PlayHoursPerSecond, Meal, sky.Effects.SupplyUse);
        WoundInTheOpen(sky, spent);
        FollowBoat();
        mapView?.MoveParty(party.Position);
        // On a continent, the country ahead is refined before the party could stop in it (#9550), and
        // the route's head follows region ground as the party reaches it (#9552).
        if (worlds.Current.Map.Scale.Continental)
        {
            MapRegions.For(worlds.Current.Map).PrefetchAhead(party.Position, party.Route?.Points);
            if (party.Refine(PartyCost))
            {
                mapView?.ShowRoute(party.Route?.Points);
                RerouteExpeditionAfterRefine();
            }
        }

        // The ground where the journey ends is made ready on the way (#11390), so arriving does not wait on it.
        if (party.Route?.Points is { Length: > 0 } points) _ = player.ArrivalReady(points[^1].X, points[^1].Y);
        unpublishedTravelHours += spent;
        // RoadMeetings or a blocked gate already stopped travel; otherwise roll Wandering's overland events.
        if (expeditionRoads?.Meetings.Offer is null && expeditionRoads?.Travel.Phase != WorldsTravelPhase.Blocked)
            RollTravelEvent(spent, sky);
        bool stopped = party.State != PartyTravelState.Travelling;
        if (arrived)
        {
            worldMessage = party.Last;
            mapView?.ShowRoute(null);
            SettleParty();
        }
        if (stopped || unpublishedTravelHours >= TravelPublishHours)
        {
            unpublishedTravelHours = 0;
            PublishWorld();
        }
    }

    /// <summary>Projects <see cref="ExpeditionRoads"/>'s authoritative road spot, fatigue, and progress onto <see cref="PartyTravel"/> (#13196).</summary>
    private void SyncPartyFromExpeditionRoads(WorldsTravelPhase roadPhase)
    {
        if (party is null || expeditionRoads is null) return;
        Vector2 pos = expeditionRoads.CurrentPosition2D;
        PartyTravelState mappedState = roadPhase switch
        {
            WorldsTravelPhase.Moving => PartyTravelState.Travelling,
            WorldsTravelPhase.Arrived => PartyTravelState.Arrived,
            _ => PartyTravelState.Paused,
        };

        int? syncedLeg = null;
        double? syncedProgress = null;
        if (party.Route is TravelRoute route && route.LegHours.Length > 0)
        {
            if (roadPhase == WorldsTravelPhase.Arrived)
            {
                syncedLeg = route.LegHours.Length;
                syncedProgress = 0d;
            }
            else
            {
                double travelled = expeditionRoads.DistanceAlongBoundPartyRoute();
                LegMode activeMode = expeditionRoads.CurrentMode;
                double acc = 0d;
                int foundLeg = route.LegHours.Length - 1;
                double foundProg = 1d;
                for (int i = 0; i < route.LegHours.Length && i + 1 < route.Points.Length; i++)
                {
                    double segLen = Vector2.Distance(route.Points[i], route.Points[i + 1]);
                    bool isLast = i == route.LegHours.Length - 1;
                    if (segLen <= 1e-4 && !isLast)
                        continue;

                    double segEnd = acc + segLen;
                    if (isLast || travelled < segEnd - 1e-4)
                    {
                        foundLeg = i;
                        foundProg = segLen > 1e-6 ? Math.Clamp((travelled - acc) / segLen, 0d, 1d) : 0d;
                        break;
                    }
                    if (travelled <= segEnd + 1e-4)
                    {
                        // At an exact segment boundary, prefer advancing into the next segment when RoadTravel has already switched mode (or on same-mode bends).
                        if (route.Mode(i) == activeMode && route.Mode(i + 1) != activeMode)
                        {
                            foundLeg = i;
                            foundProg = 1d;
                            break;
                        }
                    }
                    acc = segEnd;
                }
                syncedLeg = foundLeg;
                syncedProgress = foundProg;
            }
        }

        party.SyncFromRoad(pos, mappedState, expeditionRoads.Fatigue, syncedLeg, syncedProgress);
    }

    /// <summary>Reroutes active <see cref="RoadTravel"/> when a continental route head is refined over 32 m region ground, preserving elapsed time and incurred costs.</summary>
    private void RerouteExpeditionAfterRefine()
    {
        if (expeditionRoads is not { IsActive: true } || party?.Route is not TravelRoute refined || expeditionRoads.Travel.IsSteppingDown)
            return;
        string prefix = string.Create(CultureInfo.InvariantCulture, $"refined-{conditions.Time.Seconds:F2}");
        var built = ExpeditionRoadNetwork.BuildLegsFromRoute(
            refined,
            prefix,
            heightAt: (x, z) => worlds.Current.Map.Sample(x, z).Elevation,
            place: GameActors.Land);
        if (built.Legs.Count == 0) return;
        for (int i = 0; i < built.Roads.Count; i++)
            expeditionRoads.RegisterRoad(built.Roads[i], built.Profiles[built.Roads[i].Name]);
        _ = expeditionRoads.Reroute(built.Legs, resume: expeditionRoads.Travel.Phase == WorldsTravelPhase.Moving, destination: refined.Destination, refinedLegs: refined.RefinedLegs);
    }

    /// <summary>Wounds a party travelling in the open owes the weather, carried between updates until whole.</summary>
    private double woundsOwed;

    /// <summary>Weather that harms (the glass storm, #9739) wounds a party travelling through it; a camp is shelter.</summary>
    private void WoundInTheOpen(EnvironmentSample sky, double hours)
    {
        if (sky.Effects.Harm <= 0 || hours <= 0) return;
        woundsOwed += sky.Effects.Harm * hours;
        int wounds = (int)woundsOwed;
        if (wounds <= 0) return;
        woundsOwed -= wounds;
        player.Vitals.TakeHit(wounds, "weather");
        worldMessage = string.Create(CultureInfo.InvariantCulture, $"The {sky.Dominant?.Front.Kind.Name.ToLowerInvariant() ?? "weather"} cuts at the party: {wounds} damage.");
    }

    /// <summary>The expedition eats a ration from its packs whenever one would not be wasted, marching or camped.</summary>
    private SurvivalState Meal(SurvivalState state) =>
        state.Satiety <= EatRationBelowSatiety && (inventory.Spend(ItemCatalog.Ration) || TakeSledRation()) ? SurvivalRules.Eat(state, ItemCatalog.Ration.Value) : state;

    /// <summary>
    /// Make camp where the token stands: at night the expedition sleeps until morning, fully rested
    /// after a long enough night; by day it halts a couple of hours and recovers part of its fatigue. Camping is never
    /// required; it is how fatigue and the slow night march are avoided.
    /// </summary>
    /// <param name="overNight">At night, sleep until morning; otherwise (sheltering from weather) rest exactly <paramref name="dayHours"/>.</param>
    private void Camp(double dayHours = DayCampHours, bool overNight = true)
    {
        if (party is null) throw new FormatException("Open the map to make camp.");
        if (expeditionRoads is { Travel.IsSteppingDown: true })
        {
            worldMessage = "The expedition is making ready to stop here...";
            return;
        }
        if (expeditionRoads is { IsActive: true, Travel.Phase: WorldsTravelPhase.Moving })
            expeditionRoads.Travel.Halt("Camp");
        party.Pause();
        // The camp is made where the party stands once it does: at a stop whose ground is still being made ready, later (#11390).
        _ = SettleParty(() => CampHere(dayHours, overNight));
    }

    /// <summary>The camp itself, the party settled where it stands.</summary>
    private void CampHere(double dayHours, bool overNight)
    {
        if (party is null) return;
        bool night = conditions.IsNight && overNight;
        long refused = survival.RestsRefused;
        // The rest itself restores the expedition, through the survival owner's Slept (#9553).
        string outcome = night ? survival.Rest(Meal) : survival.RestFor(dayHours / PlayHoursPerSecond, Meal);
        if (survival.RestsRefused != refused)
        {
            worldMessage = "Cannot camp: " + outcome;
            return;
        }
        SaveJourney();
        worldMessage = $"{party.Last} ({outcome})";
    }

    /// <summary>
    /// Leaving the map explores where the token stands; <paramref name="then"/> (closing the map, a fight) follows once the player
    /// stands there (#11390), or at once when the party cannot be settled.
    /// </summary>
    private void ExploreAtParty(Action then)
    {
        if (party is null || player.InSeparateSpace)
        {
            then();
            return;
        }

        bool arrived = party.State == PartyTravelState.Arrived;
        string? destination = party.Route?.Destination;
        if (expeditionRoads is { IsActive: true })
            SyncPartyFromExpeditionRoads(arrived ? WorldsTravelPhase.Arrived : WorldsTravelPhase.Paused);
        party.Pause();

        if (expeditionRoads is { IsActive: true })
        {
            if (expeditionRoads.Meetings.Offer is { Forced: true } forced)
            {
                worldMessage = forced.Why;
                return;
            }

            Vector2 pos = party.Position;
            Spot target = new(GameActors.Land, new Vector3(pos.X, (float)worlds.Current.Map.Sample(pos.X, pos.Y).Elevation, pos.Y));
            string? refused = expeditionRoads.StepDown(target, "explore", _ =>
            {
                if (arrived && destination is not null) worldMessage = $"Exploring {destination}";
                then();
            });
            if (refused is null)
            {
                expeditionRoads.StepLanding();
                if (expeditionRoads.Travel.IsSteppingDown)
                    worldMessage = "The expedition is making ready to stop here...";
                return;
            }
        }

        Settlement settled = SettleParty(() =>
        {
            if (arrived && destination is not null) worldMessage = $"Exploring {destination}";
            then();
        });
        if (settled == Settlement.Refused) then();
    }

    /// <summary>How a stop's settlement went: the player stands at the party, will once its ground is ready, or cannot.</summary>
    private enum Settlement
    {
        Settled,
        Pending,
        Refused,
    }

    /// <summary>
    /// Counts the settlements asked for, so a deferred one runs only while it is still the latest and the journey has not moved
    /// on (#11390).
    /// </summary>
    private long settlementsAsked;

    /// <summary>
    /// Whenever the journey stops, the player stands where the token stands and the continuation is
    /// saved at once: the existing player continuation is the one record of where the party is, so
    /// a restart restores it and reopening the map puts the token back there. The clock is saved too.
    /// </summary>
    /// <param name="then">What follows the settlement (a camp, a fight, leaving the map): run once the player stands at the
    /// party, now or, at a stop whose ground is still being made ready, from a later update; never when it is refused.</param>
    private Settlement SettleParty(Action? then = null)
    {
        long asked = ++settlementsAsked;
        conditions.Pass(0, save: true);
        if (party is null || player.InSeparateSpace) return Settlement.Refused;
        // The party settles inside the world's bounds (#9817, R9817-1): routes keep it there, and a token
        // found past them stands on the nearest ground the expedition may cross.
        if (BoundRefusal(party.Position.X, party.Position.Y) is not null && TravelRouter.Nearest(TravelCost, party.Position) is int inside and >= 0)
            party.Relocate(new((float)worlds.Current.Map.Grid.X(inside), (float)worlds.Current.Map.Grid.Z(inside)));
        Vector3 feet = player.WorldFeetPosition;
        bool relocating = Vector2.Distance(party.Position, new(feet.X, feet.Z)) > PartyRelocateMetres;
        // Ground the party stops on that is not made yet is made ready first, off the update (#11390), afloat too (the boat
        // looks for water within the ready reach); the party settles there once it is, unless the journey has moved on or
        // another stop has been asked for since.
        if ((relocating || StopsAfloat) && !player.ArrivalReady(party.Position.X, party.Position.Y))
        {
            player.ArriveWhenReady(party.Position.X, party.Position.Y, () =>
            {
                if (asked != settlementsAsked || party is not { State: not PartyTravelState.Travelling } stopped) return;
                _ = SettleParty(() =>
                {
                    // The journey's own word replaces the wait's, unless what follows has its own.
                    worldMessage = stopped.Last;
                    then?.Invoke();
                });
            });
            worldMessage = "The expedition is making ready to stop here...";
            return Settlement.Pending;
        }

        // Stopped on the water, the player sits aboard the boat where the party is (#9879).
        if (SettleAfloat())
        {
            player.SaveContinuationNow();
            encounter.Settled();
            SaveJourney();
            then?.Invoke();
            return Settlement.Settled;
        }

        if (relocating
            && player.Teleport(party.Position.X, terrain.GroundAt(party.Position.X, party.Position.Y) + ArrivalClearance, party.Position.Y) is null)
        {
            worldMessage = "No clear ground at the party's position; the expedition waits at its last camp.";
            encounter.Settled();
            return Settlement.Refused;
        }
        player.SaveContinuationNow();
        encounter.Settled();
        SettleSled();
        SaveJourney();
        then?.Invoke();
        return Settlement.Settled;
    }

    /// <summary>
    /// Map travel changes food and packs outside gameplay updates, so their saves follow the journey's:
    /// hunger and eaten rations (pack or sled) are persisted together in one atomic <see cref="Holdings"/> write (#12510).
    /// </summary>
    private void SaveJourney()
    {
        holdings.SaveIfUnsaved();
        worldThings.SaveIfUnsaved();
        noticing?.SaveIfUnsaved();
        actors.Save();
        if (sledWithParty) sled.Save();
        if (boatWithParty) boat.Save();
        _ = SaveExpeditionRoads();
        autosave?.NoteSaved();
    }

    private string TravelStatus()
    {
        WorldTime time = conditions.Time;
        string clock = WorldClock.Describe(time);
        if (party?.Route is not TravelRoute route) return clock;
        string phase = party.State switch
        {
            PartyTravelState.Planned => "route planned to",
            PartyTravelState.Travelling => "travelling to",
            PartyTravelState.Paused => "paused on the way to",
            PartyTravelState.Arrived => "arrived at",
            _ => "idle near",
        };
        bool night = WorldClock.IsNight(time.DayFraction);
        return string.Create(CultureInfo.InvariantCulture,
            $"{clock} · {phase} {route.Destination} · {TravelCalendar.Remaining(party.RemainingHours)} left{(night ? " · night: very slow, consider camping" : "")}");
    }

    /// <summary>What the expedition carries and how worn it is, for the journey panel.</summary>
    private string TravelSupplies()
    {
        int rations = inventory.Count(ItemCatalog.Ration);
        double fatigue = party?.Fatigue ?? 0;
        string worn = party?.Exhausted == true ? "exhausted: slow until camp" : fatigue >= PartyTravel.ExhaustedAt / 2 ? "tiring" : "fresh";
        return string.Create(CultureInfo.InvariantCulture,
            $"rations {rations} · food {survival.State.Satiety:F0}% · {worn} ({fatigue * 100:F0}% fatigue) · {SledSupplies()}");
    }

    private string TravelPhase => party?.State switch
    {
        PartyTravelState.Planned => "planned",
        PartyTravelState.Travelling => "travelling",
        PartyTravelState.Paused => "paused",
        PartyTravelState.Arrived => "arrived",
        _ => "idle",
    };
}
