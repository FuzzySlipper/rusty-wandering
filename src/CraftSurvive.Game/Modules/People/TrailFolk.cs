using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Sky;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// The explorers on the trail near the player, among the actors (#12613). Their timetable in <see cref="WorldNotables"/> says
/// how far along their way they are when they come near. It has them cross the world in a day, far faster than anyone walks, so
/// from then on they go at a walk, or run, or lie where they were struck down, whatever the timetable says. Once the player has
/// lost sight of them, or time has passed at once, they are where the timetable has them again.
/// </summary>
/// <param name="folk">Who they are among the actors, on the trail and in the towns.</param>
/// <param name="groundAt">How high the ground is somewhere in the world.</param>
internal sealed class TrailFolk(TownFolk folk, PeopleCatalog catalog, Func<double, double, double> groundAt)
{
    /// <summary>An explorer is there while they are this near the player.</summary>
    internal const float ReachMetres = 160f;

    /// <summary>More time than this between two updates has passed at once: the player slept or travelled.</summary>
    private const double PassedAtOnceSeconds = 2;

    /// <summary>How often somebody may come into reach: before the timetable takes them far.</summary>
    private const double LookEverySeconds = 0.25;

    private readonly List<Traveller> here = [];
    private readonly List<Townsperson> going = [];
    private double nowSeconds = double.NegativeInfinity, looksAt = double.NegativeInfinity;
    private (string? Town, long Day) handedOver;

    /// <summary>Someone on their way, and how many metres of it they have behind them.</summary>
    private sealed class Traveller(ResolvedNotable entry, Townsperson person, TrailJourney journey, double along)
    {
        internal ResolvedNotable Entry { get; } = entry;

        internal Townsperson Person { get; } = person;

        internal TrailJourney Journey { get; } = journey;

        internal double Along { get; set; } = along;
    }

    /// <summary>Those who are near the player, as they are shown.</summary>
    internal IReadOnlyList<ActiveTownPersonSnapshot> People() =>
        here.Count == 0 ? [] : [.. here.Select(one => TownPeopleSim.ToSnapshot(one.Person, nowSeconds))];

    /// <summary>Everyone on the trail so near a place: those near the player as they are, the others where their timetable has them.</summary>
    internal IReadOnlyList<ActiveTownPersonSnapshot> PeopleNear(IReadOnlyList<ResolvedNotable> notables, ulong worldSeed, WorldTime time, Vector3 place, float metres)
    {
        List<ActiveTownPersonSnapshot> near = [.. People().Where(one => Within(one.WorldPos, place, metres))];
        foreach (ResolvedNotable entry in notables)
        {
            if (IsHere(entry.Notable.Id) || WorldNotables.JourneyOf(entry, worldSeed, time) is not TrailJourney journey) continue;
            Townsperson one = OnTheWay(entry, journey, time.Seconds);
            if (Within(one.WorldPos, place, metres)) near.Add(TownPeopleSim.ToSnapshot(one, time.Seconds));
        }

        return near;
    }

    /// <summary>One of those near the player by the start of their number or a part of their name.</summary>
    internal Townsperson? Find(string who) => here.Select(one => one.Person).FirstOrDefault(one =>
        one.Person.Id.ShortHex.StartsWith(who, StringComparison.OrdinalIgnoreCase) || one.Person.FullName.Contains(who, StringComparison.OrdinalIgnoreCase));

    /// <summary>How an explorer who is near the player is, for a readout, or null for one who isn't.</summary>
    internal string? Readout(PersonId id) => here.Find(one => one.Person.Person.Id == id) is Traveller there
        ? string.Create(CultureInfo.InvariantCulture,
            $"near@{there.Person.WorldPos.X:F1},{there.Person.WorldPos.Z:F1} {there.Person.State} health={there.Person.Health!.Current:F0} along={there.Along:F0}/{there.Journey.Leg.LengthMetres:F0}")
        : null;

    /// <summary>
    /// Whoever the timetable has in the town the player is in goes, before that town calls them. Anyone else whose day on the
    /// trail is over walks on until the player has lost sight of them.
    /// </summary>
    internal void HandOver(string? town, ulong worldSeed, WorldTime time)
    {
        if (handedOver == (town, time.Day)) return;
        handedOver = (town, time.Day);
        for (int i = here.Count - 1; i >= 0; i--)
        {
            if (town is not null && WorldNotables.Locate(here[i].Entry, worldSeed, time).SettlementKey == town) Leave(i);
        }

        SendHome();
    }

    /// <summary>Everyone near the player goes on along their way, those who come near appear on it, and those left behind go.</summary>
    internal void Update(IReadOnlyList<ResolvedNotable> notables, ulong worldSeed, WorldTime time, Vector3 player, double deltaSeconds)
    {
        double passed = time.Seconds - nowSeconds;
        bool atOnce = passed is < 0 or > PassedAtOnceSeconds;
        nowSeconds = time.Seconds;
        for (int i = here.Count - 1; i >= 0; i--)
        {
            Step(here[i], passed, (float)deltaSeconds);
            // After a leap in time whoever can walk has gone on; someone who is still down lies there.
            if (!Within(here[i].Person.WorldPos, player, ReachMetres) || (atOnce && here[i].Person.State != TownPersonState.Down)) Leave(i);
        }

        SendHome();
        if (!atOnce && nowSeconds < looksAt) return;
        looksAt = nowSeconds + LookEverySeconds;
        for (int i = 0; i < notables.Count; i++)
        {
            if (IsHere(notables[i].Notable.Id) || WorldNotables.JourneyOf(notables[i], worldSeed, time) is not TrailJourney journey) continue;
            TrailPosition at = journey.At(nowSeconds);
            if (!Within(new Vector3((float)at.X, 0, (float)at.Z), player, ReachMetres)) continue;
            Townsperson coming = OnTheWay(notables[i], journey, nowSeconds);
            // Someone who was struck down and left there is with whoever found them, until they can walk.
            if (folk.StillLies(coming.Person)) continue;
            here.Add(new Traveller(notables[i], coming, journey, at.Progress * journey.Leg.LengthMetres));
            folk.Call([coming]);
        }
    }

    /// <summary>
    /// The player has struck at somebody, and landed or not: an explorer who is near has nowhere to run in, and runs on along
    /// their way for as long as a town's people would stay indoors.
    /// </summary>
    internal void Struck(Townsperson struck)
    {
        foreach (Traveller one in here)
        {
            if (one.Person.State == TownPersonState.Walking && Within(one.Person.WorldPos, struck.WorldPos, TownPeopleSim.AfraidWithinMetres))
                one.Person.AfraidUntil = nowSeconds + TownPeopleSim.AfraidForSeconds;
        }
    }

    /// <summary>The player has left the land: nobody is near them.</summary>
    internal void Release()
    {
        for (int i = here.Count - 1; i >= 0; i--) Leave(i);
        SendHome();
        nowSeconds = double.NegativeInfinity;
    }

    private void Step(Traveller one, double passed, float seconds)
    {
        Townsperson person = one.Person;
        if (person.StepBody(seconds)) return;
        one.Along += passed * (nowSeconds < person.AfraidUntil ? TownPeopleSim.RunSpeedMetresPerSecond : TownPeopleSim.WalkSpeedMetresPerSecond);
        WalkOn(person, one.Journey);
        // Someone who has got to the end before their day is over waits there for the town to open to them.
        if (one.Along >= one.Journey.Leg.LengthMetres) person.Stride = 0f;
        Stand(person, WorldNotables.SampleLeg(one.Journey.Leg, one.Along / one.Journey.Leg.LengthMetres));
        folk.Follow(person);
    }

    private static void WalkOn(Townsperson person, in TrailJourney journey)
    {
        person.State = TownPersonState.Walking;
        person.Stride = 1f;
        person.Activity = "stroll";
        person.Reason = journey.Leg.RouteId;
    }

    private void Stand(Townsperson person, TrailPosition at)
    {
        person.WorldPos = new Vector3((float)at.X, (float)groundAt(at.X, at.Z), (float)at.Z);
        person.YawRadians = at.YawRadians;
    }

    private Townsperson OnTheWay(ResolvedNotable entry, TrailJourney journey, double seconds)
    {
        TrailPosition at = journey.At(seconds);
        TownAnchor trail = new(journey.Leg.RouteId, TownAnchorKind.StreetStroll, (at.X, groundAt(at.X, at.Z), at.Z), at.YawRadians, 0, 0, "trail", null, Covered: false);
        Townsperson person = new(WorldNotables.OnTrail(entry.Notable, journey.Leg, catalog), trail);
        WalkOn(person, journey);
        Stand(person, at);
        return person;
    }

    private void Leave(int index)
    {
        going.Add(here[index].Person);
        here.RemoveAt(index);
    }

    private void SendHome()
    {
        if (going.Count == 0) return;
        folk.SendHome(going);
        going.Clear();
    }

    private bool IsHere(PersonId id)
    {
        foreach (Traveller one in here)
        {
            if (one.Person.Person.Id == id) return true;
        }

        return false;
    }

    private static bool Within(Vector3 one, Vector3 other, float metres)
    {
        float x = one.X - other.X, z = one.Z - other.Z;
        return (x * x) + (z * z) <= metres * metres;
    }
}
