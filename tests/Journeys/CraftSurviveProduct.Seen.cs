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
    internal PlayerController SeenPlayer => player;
    internal TerrainWorld SeenTerrain => terrain;
    internal ExpeditionRoads? SeenRoads => expeditionRoads;
    internal string SeenRoadRefusal => RoadRefusalReadout();
    internal string SeenRoadRoutes => RoadRoutesReadout();
    internal string SeenRoadMeeting(string action = "status") => RoadMeetingCommand(action);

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
