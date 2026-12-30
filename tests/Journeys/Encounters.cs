using System.Numerics;
using CraftSurvive.Game.Modules.Creatures;
using CraftSurvive.Game.Modules.Travel;

namespace CraftSurvive.Game.Tests;

/// <summary>What becomes of an encounter a journey comes to (#12752): the fight is neither lost nor fought twice, whichever way the player takes.</summary>
internal static class Encounters
{
    /// <summary>
    /// Flat ground in the tundra, which hunters live in. It is the middle of a block, so that who lands there and slides a hair
    /// still stands on the same one.
    /// </summary>
    private static readonly Vector2 Field = new(-449.5f, -249.5f);

    /// <summary>
    /// A journey's end so far beyond the field (along the same heading from home through <see cref="Field"/>) that the
    /// ground about it, which is made ready while the party is on its way, does not reach the field.
    /// </summary>
    private static readonly Vector2 Beyond = new(-900, -500);

    /// <summary>Longer than an ambush looks for its places.</summary>
    private const double LongOnTheMap = 12;

    private const string Asked = "encounter", Fight = $"\"choice\":\"{TravelEvents.Fight}\"", Evade = $"\"choice\":\"{TravelEvents.Evade}\"";

    /// <summary>The hours of the world that a button or two take by themselves.</summary>
    private const double AtOnceHours = 0.1;

    /// <summary>A creature near enough to bite.</summary>
    private const float BesideMetres = 5;

    internal static readonly (string Name, Action Play)[] All =
    [
        ("fight", Fought),
        ("fight on loaded ground", FoughtOnLoadedGround),
        ("fight and set out at once", FoughtAndSetOut),
        ("fight, then slip away", ThoughtBetter),
        ("slip away", SlippedAway),
        ("set out from the fight", SetOutFromTheFight),
        ("set out once it has given up", SetOutOnceGivenUp),
        ("set out after the fight", SetOutAfterTheFight),
        ("set out from a fight begun again", SetOutFromAFightBegunAgain),
        ("leave the map", LeftTheMap),
        ("close the game unanswered", ClosedUnanswered),
        ("close the game before the stop is ready", ClosedBeforeTheStop),
        ("answer afloat before the stop is ready", AnsweredAfloatBeforeTheStop),
        ("answer ashore before the stop is ready", AnsweredBeforeTheStop),
        ("close the game in the fight", ClosedInTheFight),
        ("begin afresh", BegunAfresh),
        ("fall", Fell),
        ("by a town", ByATown),
    ];

    /// <summary>They are set down round the player, come, and bite, however long the journey and the answer took.</summary>
    private static void Fought()
    {
        using Expedition trip = new();
        Meet(trip);
        trip.Wait(LongOnTheMap);
        trip.Press("event", Fight);
        Check.That(!trip.Game.SeenMap, "the fight is in first person");
        Come(trip);
        int whole = trip.Game.SeenHealth;
        Check.That(trip.Wait(15, until: () => Nearest(trip) < BesideMetres), $"it comes at the player: {How(trip)}");
        Check.That(trip.Wait(30, until: () => trip.Game.SeenHealth < whole), $"and bites: {How(trip)}");
    }

    /// <summary>
    /// The player arrives over their stop and falls the last metres. Where the ground is loaded already, the ambush looks for
    /// its places before they land.
    /// </summary>
    private static void FoughtOnLoadedGround()
    {
        using Expedition trip = new();
        Arrive(trip);
        trip.Ask(game => game.ForceTravelEvent(Asked));
        trip.Wait(5, asPlayed: true);
        trip.Press("event", Fight);
        Check.That(!trip.Game.SeenGrounded, "the player still falls");
        Come(trip);
    }

    /// <summary>The ground of the stop is not ready yet when the answer comes, and the button after it does not get the party past the fight.</summary>
    private static void FoughtAndSetOut()
    {
        using Expedition trip = new();
        MeetFarFromReadyGround(trip);
        trip.PressAll(("event", Fight), ("go", ""));
        Check.Equal("Paused", trip.Game.SeenParty.Does, "the party does not go on");
        Come(trip);
    }

    /// <summary>The answer changed before the ground of the stop is ready is the one that counts.</summary>
    private static void ThoughtBetter()
    {
        using Expedition trip = new();
        MeetFarFromReadyGround(trip);
        double before = trip.Game.SeenHours;
        trip.PressAll(("event", Fight), ("event", Evade));
        Check.That(trip.Game.SeenMap && trip.Game.SeenHours - before > TravelEvents.EvadeHours - AtOnceHours, $"the party slips away: {How(trip)}");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenParty.Does == "Arrived"), $"and arrives: {How(trip)}");
        NobodyComes(trip);
    }

    /// <summary>Nobody comes, for two hours, and the journey goes on.</summary>
    private static void SlippedAway()
    {
        using Expedition trip = new();
        Meet(trip);
        double before = trip.Game.SeenHours;
        trip.Press("event", Evade);
        double hours = trip.Game.SeenHours - before;
        Check.That(Math.Abs(hours - TravelEvents.EvadeHours) < AtOnceHours, $"it takes {TravelEvents.EvadeHours} hours: {hours:F2}");
        Check.That(trip.Wait(20, until: () => trip.Game.SeenParty.Does == "Arrived"), $"the party arrives: {How(trip)}");
        NobodyComes(trip);
    }

    /// <summary>
    /// With something still after the player the map says what setting out costs, and it costs what slipping away does. Looking at
    /// the map costs nothing, and who has slipped away has done so for good.
    /// </summary>
    private static void SetOutFromTheFight()
    {
        using Expedition trip = new();
        FightOnTheWay(trip);
        double before = trip.Game.SeenHours;
        trip.Press("open");
        Warned(trip);
        trip.Press("close");
        trip.Press("open");
        Warned(trip);
        double looked = trip.Game.SeenHours - before;
        Check.That(looked < AtOnceHours, $"looking at the map costs nothing: {looked:F2} h");
        SetOutAgain(trip, TravelEvents.EvadeHours);
        Check.That(trip.Game.SeenMessage.StartsWith("Slipped away, losing 2 hours.", StringComparison.Ordinal), $"and the map says so: {trip.Game.SeenMessage}");
        // R13196-9: slipping away must resume RoadTravel so both RoadTravel and the map party advance together with no snap-back.
        Check.That(trip.Game.SeenRoads is { IsActive: true, IsTravelMoving: true },
            $"RoadTravel resumed moving after slipping away ({trip.Game.SeenRoads?.Readout()})");
        Vector2 escapedAt = trip.Game.SeenParty.At;
        double roadDistAfterEscape = trip.Game.SeenRoads!.Travel.Distance;
        Check.That(trip.Wait(20, until: () => trip.Game.SeenRoads!.Travel.Distance >= roadDistAfterEscape + 80d),
            $"RoadTravel advances after slipping away ({trip.Game.SeenRoads!.Readout()})");
        Vector2 advancedAt = trip.Game.SeenParty.At;
        Check.That(Vector2.Distance(advancedAt, escapedAt) > 60f,
            $"party moved forward with RoadTravel ({escapedAt} -> {advancedAt})");
        Check.That(Vector2.Distance(advancedAt, trip.Game.SeenRoads!.CurrentPosition2D) < 1.5f,
            $"party stayed in lockstep with RoadTravel ({advancedAt} vs {trip.Game.SeenRoads!.CurrentPosition2D})");
        trip.Press("pause");
        Check.That(Vector2.Distance(trip.Game.SeenParty.At, advancedAt) < 1.5f
            && Vector2.Distance(trip.Game.SeenParty.At, trip.Game.SeenRoads!.CurrentPosition2D) < 1.5f,
            $"pausing after escaped travel does not snap back ({trip.Game.SeenParty.At} vs {advancedAt}, road={trip.Game.SeenRoads!.CurrentPosition2D})");
        SetOutAgain(trip, 0);
        Check.That(trip.Game.SeenRoads is { IsActive: true, IsTravelMoving: true },
            $"RoadTravel stays moving on subsequent resume ({trip.Game.SeenRoads?.Readout()})");
        double roadDistAfterResume = trip.Game.SeenRoads!.Travel.Distance;
        Check.That(trip.Wait(15, until: () => trip.Game.SeenRoads!.Travel.Distance >= roadDistAfterResume + 40d),
            $"RoadTravel advances after subsequent resume ({trip.Game.SeenRoads!.Readout()})");
        Check.That(Vector2.Distance(trip.Game.SeenParty.At, trip.Game.SeenRoads!.CurrentPosition2D) < 1.5f,
            $"party remains in lockstep after resume ({trip.Game.SeenParty.At} vs {trip.Game.SeenRoads!.CurrentPosition2D})");
        trip.Press("pause");
        NobodyComes(trip);
    }

    /// <summary>One that has lost the player and searches for them is still after them. Once it has given up, setting out is free.</summary>
    private static void SetOutOnceGivenUp()
    {
        using Expedition trip = new();
        FightOnTheWay(trip);
        trip.Ask(game => { game.Hide(120); return true; });
        Check.That(trip.Wait(30, until: () => trip.Game.SeenCreatures.Any(one => one.Does == "Searching")), $"it searches: {How(trip)}");
        trip.Wait(1);
        Check.That(trip.Game.SeenCreatures.Any(one => one.Does == "Searching"), $"and goes on searching: {How(trip)}");
        trip.Press("open");
        Warned(trip);
        trip.Press("close");
        Check.That(trip.Wait(90, until: () => !trip.Game.SeenCreatures.Any(one => one.Does == "Searching")), $"it gives up: {How(trip)}");
        trip.Wait(0.5);
        Check.Equal(1, trip.Game.SeenCreatures.Count, $"and is still about: {How(trip)}");
        trip.Press("open");
        SetOutAgain(trip, 0);
    }

    private static void SetOutAfterTheFight()
    {
        using Expedition trip = new();
        FightOnTheWay(trip);
        Win(trip);
        trip.Press("open");
        SetOutAgain(trip, 0);
    }

    /// <summary>A game closed in the fight goes on with it, and with what it costs to leave it.</summary>
    private static void SetOutFromAFightBegunAgain()
    {
        using Expedition trip = new();
        FightOnTheWay(trip);
        Begin(trip);
        trip.Press("open");
        Warned(trip);
        trip.Ask(game => game.Plan(Beyond.X, Beyond.Y));
        SetOutAgain(trip, TravelEvents.EvadeHours);
        trip.Press("pause");
        Begin(trip);
        trip.Press("open");
        trip.Ask(game => game.Plan(Beyond.X, Beyond.Y));
        SetOutAgain(trip, 0);
    }

    /// <summary>With the map shut the question waits, and it is asked once.</summary>
    private static void LeftTheMap()
    {
        using Expedition trip = new();
        Meet(trip);
        trip.Press("close");
        trip.Wait(2);
        Check.Equal(0, trip.Game.SeenCreatures.Count, "nobody comes before the answer");
        trip.Press("open");
        Check.Equal(Asked, trip.Game.SeenEvent, "the map asks again");
        trip.Press("event", Fight);
        Come(trip);
        Win(trip);
        trip.Press("open");
        Check.Equal("", trip.Game.SeenEvent, "and does not ask after the fight");
    }

    /// <summary>The question is asked again when the game is, and answering it has done with it.</summary>
    private static void ClosedUnanswered()
    {
        using Expedition trip = new();
        Meet(trip);
        Begin(trip);
        trip.Press("open");
        Check.Equal(Asked, trip.Game.SeenEvent, "the map asks after the game was closed");
        trip.Press("event", Evade);
        Begin(trip);
        trip.Press("open");
        Check.Equal("", trip.Game.SeenEvent, "and does not ask once it was answered");
    }

    /// <summary>
    /// The player is saved at their last camp, here a town, while the ground of the stop is made ready. The encounter stays where
    /// it was met, and the expedition goes there when the game does.
    /// </summary>
    private static void ClosedBeforeTheStop()
    {
        using Expedition trip = new();
        MeetFarFromReadyGround(trip);
        Vector2 town = trip.PlayerAt, stop = trip.Game.SeenParty.At;
        Check.That(Vector2.Distance(trip.Game.SeenSled, town) < BesideMetres, "the sled they pull is still kept where they set out");
        Begin(trip);
        trip.Ask(game => { game.MakeTown(town); return true; });
        trip.Press("open");
        Check.Equal(Asked, trip.Game.SeenEvent, "the map asks at once");
        Check.Equal(stop, trip.Game.SeenParty.At, "at the stop");
        Check.That(Vector2.Distance(trip.PlayerAt, stop) > 100, "whose ground is not ready yet");
        Begin(trip);
        trip.Ask(game => { game.MakeTown(town); return true; });
        Check.That(trip.Wait(60, until: () => Vector2.Distance(trip.PlayerAt, stop) < 1, asPlayed: true), $"the player comes to the stop by themselves: {trip.PlayerAt}");
        Check.Equal(stop, trip.Game.SeenSled, "with their sled");
        trip.Press("open");
        Check.Equal(Asked, trip.Game.SeenEvent, "the map asks there");
        trip.Press("event", Fight);
        Come(trip);
        Win(trip);
        Begin(trip);
        trip.Press("open");
        Check.Equal("", trip.Game.SeenEvent, "and does not ask after the fight");
        Check.That(Vector2.Distance(trip.Game.SeenParty.At, stop) < BesideMetres, "the party is still there");
        NobodyComes(trip);
    }

    /// <summary>An answer given before the player has come to the stop is taken once, and they still come to sit in their canoe there.</summary>
    private static void AnsweredAfloatBeforeTheStop()
    {
        foreach (string answer in (string[])[TravelEvents.Evade, TravelEvents.Push])
        {
            using Expedition trip = new();
            trip.Press("menu-play");
            Vector2 stop = trip.Ask(game => game.MeetAfloat());
            Begin(trip);
            double before = trip.Game.SeenHours;
            int whole = trip.Game.SeenHealth;
            trip.Press("open");
            Check.Equal(Asked, trip.Game.SeenEvent, "the map asks at once");
            trip.Press("event", $"\"choice\":\"{answer}\"");
            Check.That(Vector2.Distance(trip.PlayerAt, stop) > 100, $"{answer}: the answer comes before the stop is ready");
            double hours = trip.Game.SeenHours - before;
            Check.That(Math.Abs(hours - (answer == TravelEvents.Evade ? TravelEvents.EvadeHours : 0)) < AtOnceHours, $"{answer}: it costs its hours: {hours:F2}");
            int after = whole - (answer == TravelEvents.Push ? TravelEvents.HazardDamage : 0);
            Check.Equal(after, trip.Game.SeenHealth, $"{answer}: and its health");
            Check.That(answer == TravelEvents.Evade || trip.Game.SeenMessage.StartsWith("Ran it", StringComparison.Ordinal), $"{answer}: {trip.Game.SeenMessage}");
            Begin(trip);
            Check.Equal(after, trip.Game.SeenHealth, $"{answer}: the cost survives reloading before arrival");
            trip.Press("open");
            Check.Equal("", trip.Game.SeenEvent, $"{answer}: the answer holds after another reload");
            trip.Wait(60, until: () => Vector2.Distance(trip.PlayerAt, stop) < BesideMetres, asPlayed: true);
            trip.Press("close");
            Check.That(trip.Wait(5, until: () => trip.Game.SeenBoat.Seated, asPlayed: true), $"{answer}: the player sits in the canoe: {trip.PlayerAt}, {trip.Game.SeenBoat}");
            Check.That(Vector2.Distance(trip.Game.SeenBoat.At, stop) < BesideMetres && Vector2.Distance(trip.PlayerAt, stop) < BesideMetres, $"{answer}: at the stop: {trip.PlayerAt}");
            Check.Equal(after, trip.Game.SeenHealth, $"{answer}: and it is paid once");
        }
    }

    /// <summary>Ashore the same: who slipped away before they came to the stop still comes to it, and nobody waits there.</summary>
    private static void AnsweredBeforeTheStop()
    {
        using Expedition trip = new();
        MeetFarFromReadyGround(trip);
        Vector2 stop = trip.Game.SeenParty.At;
        Begin(trip);
        double before = trip.Game.SeenHours;
        trip.Press("open");
        trip.Press("event", Evade);
        Check.That(Vector2.Distance(trip.PlayerAt, stop) > 100, "the answer comes before the stop is ready");
        double hours = trip.Game.SeenHours - before;
        Check.That(Math.Abs(hours - TravelEvents.EvadeHours) < AtOnceHours, $"it takes {TravelEvents.EvadeHours} hours: {hours:F2}");
        Begin(trip);
        Check.That(trip.Wait(60, until: () => Vector2.Distance(trip.PlayerAt, stop) < 1, asPlayed: true), $"the player still comes to the stop: {trip.PlayerAt}");
        trip.Press("open");
        Check.Equal("", trip.Game.SeenEvent, "and nothing is asked there");
        NobodyComes(trip);
    }

    /// <summary>A session begun afresh puts the player back at the start, and nothing of the fight with them.</summary>
    private static void BegunAfresh()
    {
        using Expedition trip = new();
        Meet(trip);
        trip.Press("event", Fight);
        Come(trip);
        trip.Ask(game => { game.Restart(); return true; });
        NobodyComes(trip);
        Begin(trip);
        NobodyComes(trip);
    }

    /// <summary>The fight goes on when the game does, until it is won.</summary>
    private static void ClosedInTheFight()
    {
        using Expedition trip = new();
        Meet(trip);
        trip.Press("event", Fight);
        Begin(trip);
        Come(trip);
        Begin(trip);
        Come(trip);
        Win(trip);
        Begin(trip);
        NobodyComes(trip);
    }

    /// <summary>A fight the player lost is over, and does not wait for them where they wake.</summary>
    private static void Fell()
    {
        using Expedition trip = new();
        Meet(trip);
        trip.Press("event", Fight);
        Come(trip);
        Vector2 there = trip.PlayerAt;
        trip.Ask(game => { game.Fall(); return true; });
        Check.That(trip.Wait(20, until: () => Vector2.Distance(trip.PlayerAt, there) > 100), "the player wakes elsewhere");
        trip.Wait(1);
        Begin(trip);
        NobodyComes(trip);
    }

    /// <summary>Where no creature may come, nothing closes on the party.</summary>
    private static void ByATown()
    {
        using Expedition trip = new();
        trip.Ask(game => { game.MakeTown(Field); return true; });
        SetOut(trip, Field);
        trip.Wait(20, until: () => Vector2.Distance(trip.Game.SeenParty.At, Field) < 60);
        trip.Ask(game => game.ForceTravelEvent(Asked));
        Check.Equal("", trip.Game.SeenEvent, "no fight is offered that nobody would come to");
        // One met before the party got there is behind them.
        trip.Ask(game => { game.MakeTown(Beyond); return game.ForceTravelEvent(Asked); });
        Check.Equal(Asked, trip.Game.SeenEvent, "out in the country it is");
        Check.That(trip.Wait(60, until: () => Vector2.Distance(trip.PlayerAt, trip.Game.SeenParty.At) < 1, asPlayed: true), "the player stands at the party");
        Begin(trip);
        trip.Ask(game => { game.MakeTown(Field); return true; });
        trip.Press("open");
        Check.Equal("", trip.Game.SeenEvent, "and not asked again by a town");
    }

    /// <summary>A journey to the field, which something hostile meets on its last stretch. The player stands there when this is over.</summary>
    private static void Meet(Expedition trip)
    {
        MeetOnTheWay(trip, Field);
        Check.That(trip.Wait(60, until: () => Vector2.Distance(trip.PlayerAt, trip.Game.SeenParty.At) < 1, asPlayed: true), "the player stands at the party");
    }

    /// <summary>A longer journey, met by the field. The ground there is not ready yet when this is over.</summary>
    private static void MeetFarFromReadyGround(Expedition trip)
    {
        MeetOnTheWay(trip, Beyond);
        Check.That(Vector2.Distance(trip.PlayerAt, trip.Game.SeenParty.At) > 100, "the player does not stand at the party yet");
    }

    private static void MeetOnTheWay(Expedition trip, Vector2 to)
    {
        SetOut(trip, to);
        Check.That(trip.Wait(20, until: () => Vector2.Distance(trip.Game.SeenParty.At, Field) < 60), $"the party is on its way: {trip.Game.SeenParty}");
        trip.Ask(game => game.ForceTravelEvent(Asked));
        Check.Equal(Asked, trip.Game.SeenEvent, "something hostile closes in");
    }

    /// <summary>A fight with a good part of the journey still ahead.</summary>
    private static void FightOnTheWay(Expedition trip)
    {
        MeetOnTheWay(trip, Beyond);
        Check.Equal("", trip.Game.SeenWarning, "nothing is after the player before the answer");
        trip.Press("event", Fight);
        Come(trip);
    }

    /// <summary>The map says what setting out costs before the button is pressed, and why.</summary>
    private static void Warned(Expedition trip) => Check.That(
        trip.Game.SeenWarning.Contains("still after you", StringComparison.Ordinal) && trip.Game.SeenWarning.Contains("costs 2 hours", StringComparison.Ordinal),
        $"the map says what setting out costs: \"{trip.Game.SeenWarning}\"");

    /// <summary>The journey goes on, for so many hours.</summary>
    private static void SetOutAgain(Expedition trip, double cost)
    {
        Check.Equal(cost == 0, trip.Game.SeenWarning.Length == 0, $"the map warns of what it costs, and of nothing else: \"{trip.Game.SeenWarning}\"");
        double before = trip.Game.SeenHours;
        trip.Press("go");
        double hours = trip.Game.SeenHours - before;
        Check.Equal("Travelling", trip.Game.SeenParty.Does, trip.Game.SeenMessage);
        Check.That(Math.Abs(hours - cost) < AtOnceHours, $"setting out takes {cost} hours: {hours:F2}");
        Check.Equal("", trip.Game.SeenWarning, "and nothing is after the player any more");
    }

    private static void Arrive(Expedition trip)
    {
        SetOut(trip, Field);
        Check.That(trip.Wait(20, until: () => trip.Game.SeenParty.Does == "Arrived"), $"the party arrives: {trip.Game.SeenParty}");
    }

    private static void SetOut(Expedition trip, Vector2 to)
    {
        trip.Press("menu-play");
        trip.Press("open");
        string planned = trip.Ask(game => game.Plan(to.X, to.Y));
        trip.Press("go");
        Check.Equal("Travelling", trip.Game.SeenParty.Does, planned);
    }

    private static void Begin(Expedition trip)
    {
        trip.CloseAndBegin();
        trip.Press("menu-play");
    }

    /// <summary>As many as an ambush has are set down, near the player and after them.</summary>
    private static void Come(Expedition trip)
    {
        Check.That(trip.Wait(60, until: () => trip.Game.SeenCreatures.Count > 0, asPlayed: true), $"they are set down: {How(trip)}");
        trip.Wait(1);
        Check.Equal(TravelEvents.AmbushSize, trip.Game.SeenCreatures.Count, $"as many as there are: {How(trip)}");
        Check.That(trip.Game.SeenCreatures.All(one => one.Does is "Alert" or "Pursuing" or "Attacking"), $"and are after the player: {How(trip)}");
    }

    private static void NobodyComes(Expedition trip)
    {
        if (trip.Game.SeenMap) trip.Press("close");
        trip.Wait(20, until: () => trip.Game.SeenGrounded, asPlayed: true);
        bool came = trip.Wait(12, until: () => trip.Game.SeenCreatures.Count > 0);
        Check.That(!came, $"nobody comes: {How(trip)}");
    }

    private static void Win(Expedition trip)
    {
        trip.Ask(game => { game.KillAll(); return true; });
        trip.Wait(0.5);
        Check.Equal(0, trip.Game.SeenCreatures.Count, "the fight is won");
    }

    private static float Nearest(Expedition trip) => trip.Game.SeenCreatures.Select(one => Distance(trip, one)).DefaultIfEmpty(float.MaxValue).Min();

    private static float Distance(Expedition trip, CreatureModule.SeenCreature one) => Vector2.Distance(new Vector2(one.At.X, one.At.Z), trip.PlayerAt);

    private static string How(Expedition trip) =>
        $"{string.Join(", ", trip.Game.SeenCreatures.Select(one => $"{one.Name} {one.Does} at {Distance(trip, one):F1} m"))} [{trip.Game.SeenOfCreatures}] \"{trip.Game.SeenMessage}\"";
}
