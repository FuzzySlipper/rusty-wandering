using System.Numerics;
using CraftSurvive.Game.Modules.Chemistry;
using CraftSurvive.Game.Modules.Combat;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Debugging;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Weather;
using CraftSurvive.Game.Modules.World;

namespace CraftSurvive.Game;

/// <summary>What a run can see of the game, and the few things it does without a button. It is the one place in this lane that knows how the root keeps them.</summary>
public sealed partial class CraftSurviveProduct
{
    /// <summary>The contract of what the UI sends the map.</summary>
    internal const string SeenWorldContract = WorldActionContract;

    internal PowderSmokeModule SeenPowderSmoke => powderSmoke;
    internal IndoorSmokeModule SeenIndoorSmoke => indoorSmoke;
    internal CombatModule SeenCombat => combat;
    internal BlastModule SeenBlast => blast;
    internal Modules.Actors.GameActors SeenActors => actors;
    internal Modules.Places.WorldLocations? SeenLocations => worldLocations;
    internal Modules.Things.WorldThingsModule SeenThings => worldThings;
    internal RustyWorlds.Developing.Inspector? SeenInspector() => CurrentInspector();
    internal PlayerController SeenPlayer => player;
    internal Modules.Survival.SurvivalModule SeenSurvival => survival;
    internal TerrainWorld SeenTerrain => terrain;
    internal ExpeditionRoads? SeenRoads => expeditionRoads;
    internal void SetExpeditionRoadsForTest(ExpeditionRoads? roads) => expeditionRoads = roads;
    internal void AdvanceWorldClockAndSaveRoads(double seconds)
    {
        conditions.Pass(seconds, save: true);
        expeditionRoads?.SyncClockTo(conditions.Time.Seconds);
        SaveJourney();
    }
    internal double AdvanceOffscreenRoadsAndWorldClock(double seconds)
    {
        double elapsed = expeditionRoads?.AdvanceWhileStationary(seconds, suppressCosts: true, suppressContacts: true) ?? 0d;
        if (elapsed > 1e-9)
            conditions.Pass(elapsed, save: true);
        SaveJourney();
        return elapsed;
    }
    internal PartyTravel? SeenPartyTravel => party;
    internal RustyWorlds.Roads.RoutePreview? SeenPlannedRoadPreview => plannedRoadPreview;
    internal bool SeenBoatWithParty => boatWithParty;
    internal bool SeenSledWithParty => sledWithParty;
    internal string SeenBoatReadout => BoatReadout();
    internal string SeenRoadRefusal => RoadRefusalReadout();
    internal string SeenRoadRoutes => RoadRoutesReadout();
    internal string SeenRoadMeeting(string action = "status") => RoadMeetingCommand(action);
    internal string SeenRoadSightings => RoadSightingsReadout();

    internal Vector2 FindAnyWater() => AnyWater();

    internal void PutBoatAt(BoatKind kind, Vector2 at)
    {
        boat.Put(Boats.For(kind), at, 0);
        boat.Save();
    }

    /// <summary>Starts a real winding river route through production <see cref="BuildAndPreviewRoadPlan"/> + <see cref="TravelAction"/> ("go") on regional test maps (#13196 R13196-3).</summary>
    internal void BeginWindingRiverTrip(TravelRoute riverRoute)
    {
        party ??= new PartyTravel(riverRoute.Points[0]);
        party.Relocate(riverRoute.Points[0]);
        boatWithParty = true;
        party.Take(riverRoute);
        _ = BuildAndPreviewRoadPlan(null, riverRoute, riverRoute.Destination, boatIgnoresSledLoad: boat.Boat is { Spec.CarriesSled: false });
        TravelAction("go");
    }

    /// <summary>Places a 3x3 column of solid stone voxels through the entire ground-search band, obstructing both on-ground and arrival-clearance spots (#13196 R13196-2).</summary>
    internal bool PlaceSolidColumn(double x, double z, int heightAboveSurface = 24)
    {
        long cx = (long)Math.Floor(x);
        long cz = (long)Math.Floor(z);
        long baseY = terrain.Recipe.SurfaceAt(cx, cz);
        List<VoxelAddress> cells = [];
        for (long dx = -1; dx <= 1; dx++)
            for (long dz = -1; dz <= 1; dz++)
                for (long y = baseY; y <= baseY + heightAboveSurface; y++)
                    cells.Add(new VoxelAddress(cx + dx, y, cz + dz));
        return terrain.TryEditCells(cells, TerrainEditKind.Set, TerrainConstants.StoneMaterial) is TerrainWorldEditApplied;
    }

    /// <summary>Clears the 3x3 stone column placed by <see cref="PlaceSolidColumn"/> (#13196 R13196-2).</summary>
    internal string ClearSolidColumn(double x, double z, int heightAboveSurface = 24)
    {
        long cx = (long)Math.Floor(x);
        long cz = (long)Math.Floor(z);
        long baseY = terrain.Recipe.SurfaceAt(cx, cz);
        List<VoxelAddress> cells = [];
        for (long dx = -1; dx <= 1; dx++)
            for (long dz = -1; dz <= 1; dz++)
                for (long y = baseY; y <= baseY + heightAboveSurface; y++)
                    cells.Add(new VoxelAddress(cx + dx, y, cz + dz));
        return TerrainWorldEditResult.Format(terrain.TryEditCells(cells, TerrainEditKind.Clear, TerrainConstants.EmptyMaterial));
    }

    /// <summary>Finds a 5-point winding path lying on real floating water for live river reload checks (#13196 R13196-3).</summary>
    internal Vector2[] FindWindingWaterPath(Vector2 start)
    {
        BoatFloat canoe = new(Boats.Canoe, start.X, start.Y, 0);
        bool Floats(Vector2 p) => canoe.Floats(boat.WaterAt(p.X, p.Y));
        bool SegmentFloats(Vector2 a, Vector2 b)
        {
            for (int i = 0; i <= 8; i++)
                if (!Floats(Vector2.Lerp(a, b, i / 8f))) return false;
            return true;
        }

        Vector2[][] patterns =
        [
            [new(0, 0), new(48, 0), new(48, 48), new(96, 48), new(96, 96)],
            [new(0, 0), new(-48, 0), new(-48, 48), new(-96, 48), new(-96, 96)],
            [new(0, 0), new(48, 0), new(48, -48), new(96, -48), new(96, -96)],
            [new(0, 0), new(-48, 0), new(-48, -48), new(-96, -48), new(-96, -96)],
            [new(0, 0), new(32, 0), new(32, 32), new(64, 32), new(64, 64)],
            [new(0, 0), new(-32, 0), new(-32, -32), new(-64, -32), new(-64, -64)],
        ];

        // Try around the supplied water seed and nearby sea offsets so every bend lies strictly on deep floating water.
        for (int radius = 0; radius <= 320; radius += 32)
        {
            for (int dx = -radius; dx <= radius; dx += 32)
            for (int dz = -radius; dz <= radius; dz += 32)
            {
                if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != radius) continue;
                Vector2 origin = start + new Vector2(dx, dz);
                if (!Floats(origin)) continue;
                foreach (Vector2[] pattern in patterns)
                {
                    Vector2[] pts = [.. pattern.Select(o => origin + o)];
                    bool ok = true;
                    for (int i = 0; i + 1 < pts.Length; i++)
                        if (!SegmentFloats(pts[i], pts[i + 1])) { ok = false; break; }
                    if (ok) return pts;
                }
            }
        }
        throw new InvalidOperationException("Could not find a 5-point winding floating water path on the test world.");
    }

    internal bool SeenMap => mapOpen;

    /// <summary>True while closing the map keeps the view covered until the Engine draws the destination weather map (#12358 R12358-1).</summary>
    internal bool SeenWeatherPreparing => awaitingWeatherReveal;

    /// <summary>Whether the Engine weather map is currently drawn in the scene (#12358 R12358-1).</summary>
    internal bool SeenWeatherMapDrawn => weather.Bridge.ReadStatus().Drawn;

    /// <summary>What the map says to the player.</summary>
    internal string SeenMessage => worldMessage;

    /// <summary>What the journey panel says setting out costs, empty where it costs nothing.</summary>
    internal string SeenWarning => TravelWarning();

    /// <summary>The kind of event the journey waits on, as the map shows it, or nothing.</summary>
    internal string SeenEvent => TravelEventFacts().Split('|')[0];

    /// <summary>Where the party's token stands, and what it does.</summary>
    internal (Vector2 At, string Does) SeenParty => (party!.Position, party.State.ToString());

    internal Vector2 SeenSled => sled.Sled.Position;

    internal Vector3 SeenFeet => player.WorldFeetPosition;

    internal WorldFrame SeenFrame => frame;

    internal bool SeenGrounded => player.Grounded;

    internal int SeenHealth => player.Vitals.State.Health;

    /// <summary>The hours of the world so far, which the journey and the weather count by.</summary>
    internal double SeenHours => weather.Hours;

    /// <summary>Everyone about who hunts, and the last thing that was said of them.</summary>
    internal IReadOnlyList<CreatureModule.SeenCreature> SeenCreatures => creatures.Seen();

    internal string SeenOfCreatures => creatures.Readout().Split(';').Last(part => part.Contains("last=", StringComparison.Ordinal)).Trim();

    /// <summary>A route to a column of the world, as a waypoint set there asks for one.</summary>
    internal string Plan(double x, double z) => PlanReadout(x, z);

    /// <summary>Leaves the startup title screen so walking updates run.</summary>
    internal void BeginPlay() => EnterPlay();

    /// <summary>Teleports the player to a world column, standing over its ground.</summary>
    internal bool TeleportTo(double x, double z) => player.Teleport(x, terrain.GroundAt(x, z) + 2, z) is not null;

    /// <summary>Places a lit lamp block entity at a world cell so LampLights burns its fire there.</summary>
    internal void PlaceLitLamp(long x, long y, long z) => entities.Place(BlockEntityKind.Light, new VoxelAddress(x, y, z), 1);

    internal double GroundAt(double x, double z) => terrain.GroundAt(x, z);

    /// <summary>Sets the world clock to an hour of the day (0 = midnight) and moves home to a world point.</summary>
    internal void SetNightAndHome(double hour, Vector2 homeAt)
    {
        conditions.SetHour(hour);
        home.Set(homeAt);
    }

    /// <summary>Summons a distant glass storm at a world point so HorizonWeather draws its glowing backdrop cloud body (#12358).</summary>
    internal void SummonHorizonStorm(double x, double z) => weather.Field.Summon(WeatherKinds.GlassStorm, x, z, weather.Hours);

    /// <summary>Summons a rain front at a world point at the current clock hour (#12358 R12358-1).</summary>
    internal void SummonRainFrontAt(double x, double z) => weather.Field.Summon(WeatherKinds.RainFront, x, z, weather.Hours);

    /// <summary>Marks live pursuit from an ambush at the current location for <see cref="RoadTravelLiveChecks"/> (#13196 R13196-9).</summary>
    internal void StartPursuit()
    {
        creatures.Ambush(TravelEvents.AmbushSize);
        encounter.Set(TravelEncounter.None with { Hunters = TravelEvents.AmbushSize });
    }

    /// <summary>The player kills whoever is about.</summary>
    internal void KillAll()
    {
        foreach (CreatureModule.SeenCreature one in creatures.Seen()) creatures.Hurt(one, one.Health);
    }

    /// <summary>
    /// The party is stopped by an encounter in its canoe, as on a journey by river, and the player is still at their last camp. The
    /// lane's world is too small for journeys by water, so the canoe is put on the sea here.
    /// </summary>
    internal Vector2 MeetAfloat()
    {
        Vector2 at = AnyWater();
        boat.Put(Boats.Canoe, at, 0);
        boat.Save();
        encounter.Set(new TravelEncounter(Asked: true, TravelWater.Lake, Hunters: 0, new TravelStop(at, Afloat: true, Sled: false)));
        return at;
    }

    /// <summary>Whether the player sits in the boat, and where that lies.</summary>
    internal (bool Seated, Vector2 At) SeenBoat => (boat.Seated && player.Aboard, boat.Boat!.Position);

    private Vector2 AnyWater()
    {
        const int Step = 32, Near = 300, Far = 1000;
        BoatFloat canoe = new(Boats.Canoe, 0, 0, 0);
        for (int x = -Far; x <= Far; x += Step)
            for (int z = -Far; z <= Far; z += Step)
                if (Math.Abs(x) + Math.Abs(z) > Near && canoe.Floats(boat.WaterAt(x, z))) return new(x, z);
        throw new InvalidOperationException("The world has no water for a canoe.");
    }

    /// <summary>Nothing sees the player for a while, wherever they stand.</summary>
    internal void Hide(double seconds) => creatures.Unseen(seconds);

    /// <summary>The player falls.</summary>
    internal void Fall() => player.Vitals.TakeHit(player.Vitals.State.Health, "a test");

    /// <summary>A place's surroundings are as a town's are, where no creature may come.</summary>
    internal void MakeTown(Vector2 at) => creatures.Sanctuary = (x, z) => Vector2.Distance(new((float)x, (float)z), at) < SanctuaryMetres;
}
