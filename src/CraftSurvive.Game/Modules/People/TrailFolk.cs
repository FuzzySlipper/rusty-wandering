using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Sky;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// The explorers on the trail near the player, among the actors (#12613). Their timetable in <see cref="WorldNotables"/> says
/// how far along their way they are when they come near. It has them cross the world in a day, far faster than anyone walks, so
/// from then on they go at a walk, or run, or lie where they were struck down, whatever the timetable says. Where the trail is
/// nearest to the way into the town they are due in they leave it and walk there, and the town takes them in from where they
/// stand. Once the player has lost sight of them, or time has passed at once, they are where the timetable has them again.
/// </summary>
/// <param name="folk">Who they are among the actors, on the trail and in the towns.</param>
/// <param name="groundAt">How high the ground is somewhere in the world.</param>
/// <param name="wayIn">Where one comes into a town, by its key, or null for a town that hasn't been laid out yet.</param>
/// <param name="isDeep">Whether water somewhere is too deep to walk through.</param>
internal sealed class TrailFolk(
    TownFolk folk, PeopleCatalog catalog, Func<double, double, double> groundAt, Func<string, (double X, double Z)?> wayIn, Func<double, double, bool> isDeep)
{
    /// <summary>An explorer is there while they are this near the player.</summary>
    internal const float ReachMetres = 160f;

    /// <summary>More time than this between two updates has passed at once: the player slept or travelled.</summary>
    private const double PassedAtOnceSeconds = 2;

    /// <summary>How often somebody may come into reach: before the timetable takes them far.</summary>
    private const double LookEverySeconds = 0.25;

    /// <summary>So near the trail's end they look for the way into the town.</summary>
    private const double LastStretchMetres = 400;

    private readonly List<Traveller> here = [];
    private readonly List<Townsperson> going = [];
    private readonly List<Townsperson> arrived = [];
    private double nowSeconds = double.NegativeInfinity, looksAt = double.NegativeInfinity, asksAt = double.NegativeInfinity;

    /// <summary>Someone on their way, and how many metres of it they have behind them.</summary>
    private sealed class Traveller(ResolvedNotable entry, Townsperson person, TrailJourney journey, double along)
    {
        internal ResolvedNotable Entry { get; } = entry;

        internal Townsperson Person { get; } = person;

        internal TrailJourney Journey { get; } = journey;

        internal double Along { get; set; } = along;

        /// <summary>How far along they leave the trail: at its end, until they know the way into the town.</summary>
        internal double LeavesAt { get; set; } = journey.Leg.LengthMetres;

        /// <summary>Where one comes into the town, once they are so near that they know.</summary>
        internal (double X, double Z)? WayIn { get; set; }

        /// <summary>How far it is from there to where they leave the trail.</summary>
        internal double Across { get; set; }
    }

    /// <summary>How often somebody has come to the trail near the player or gone from it.</summary>
    internal int Changes { get; private set; }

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
    /// Whoever has come to the town they are due in today goes, and that town calls them in the same update. Until it can take them
    /// in from where they stand they walk on, and it doesn't have them. Someone who took so long that they are due elsewhere by
    /// now stays on the trail, as long as the player sees them.
    /// </summary>
    internal void HandOver(TownPeopleSim town, string key, ulong worldSeed, WorldTime time)
    {
        arrived.Clear();
        double now = time.Seconds;
        if (here.Count == 0 || (now < asksAt && now > asksAt - LookEverySeconds)) return;
        asksAt = now + LookEverySeconds;
        for (int i = here.Count - 1; i >= 0; i--)
        {
            Traveller one = here[i];
            if (one.Person.State != TownPersonState.Walking || WorldNotables.Locate(one.Entry, worldSeed, time.Day).SettlementKey != key || !town.Navigation.IsOnTheStreets(one.Person.WorldPos)) continue;
            arrived.Add(one.Person);
            Leave(i);
        }

        SendHome();
    }

    /// <summary>Whether someone is on the trail near the player, and so in no town.</summary>
    internal bool Has(PersonId id) => IsHere(id);

    /// <summary>Someone who has come to the town in this update, as they were on the trail.</summary>
    internal Townsperson? Arrived(PersonId id) => arrived.Find(one => one.Person.Id == id);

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
            Changes++;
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
        double was = one.Along;
        one.Along += passed * (nowSeconds < person.AfraidUntil ? TownPeopleSim.RunSpeedMetresPerSecond : TownPeopleSim.WalkSpeedMetresPerSecond);
        WalkOn(person, one.Journey);
        double length = one.Journey.Leg.LengthMetres;
        TrailPosition at = WorldNotables.SampleLeg(one.Journey.Leg, one.Along / length);
        if (one.WayIn is null && one.Along >= length - LastStretchMetres && nowSeconds >= looksAt && wayIn(one.Journey.Leg.ToKey) is (double, double) there)
        {
            one.WayIn = there;
            one.LeavesAt = NearestTo(there, one.Journey.Leg, one.Along);
            TrailPosition leaves = WorldNotables.SampleLeg(one.Journey.Leg, one.LeavesAt / length);
            one.Across = Math.Sqrt(((there.X - leaves.X) * (there.X - leaves.X)) + ((there.Z - leaves.Z) * (there.Z - leaves.Z)));
        }

        if (one.Along >= one.LeavesAt)
        {
            TrailPosition leaves = WorldNotables.SampleLeg(one.Journey.Leg, one.LeavesAt / length);
            one.Along = Math.Min(one.Along, one.LeavesAt + one.Across);
            at = Towards(one.WayIn, leaves, one.Along - one.LeavesAt);
            // Whoever is at the town before it can take them in waits there, and so does whoever has come to deep water. That is
            // looked for a step ahead: from afar a town's own banks aren't known.
            bool atTheWater = isDeep(at.X, at.Z);
            if (atTheWater)
            {
                one.Along = Math.Max(was, one.LeavesAt);
                at = Towards(one.WayIn, leaves, one.Along - one.LeavesAt);
            }

            if (atTheWater || one.Along >= one.LeavesAt + one.Across) person.Stride = 0f;
        }

        Stand(person, at);
        folk.Follow(person);
    }

    /// <summary>How far along a trail it is nearest to a place, from somewhere on it to its end.</summary>
    private static double NearestTo((double X, double Z) place, TrailLeg leg, double from)
    {
        double covered = 0, nearest = double.PositiveInfinity, best = leg.LengthMetres;
        for (int i = 0; i + 1 < leg.Waypoints.Length; i++)
        {
            (double x, double z) = leg.Waypoints[i];
            double dx = leg.Waypoints[i + 1].X - x, dz = leg.Waypoints[i + 1].Z - z, metres = Math.Sqrt((dx * dx) + (dz * dz));
            if (metres > 0 && covered + metres > from)
            {
                double along = Math.Clamp((((place.X - x) * dx) + ((place.Z - z) * dz)) / metres, Math.Max(0, from - covered), metres);
                double awayX = x + (dx * along / metres) - place.X, awayZ = z + (dz * along / metres) - place.Z, away = (awayX * awayX) + (awayZ * awayZ);
                if (away < nearest) (nearest, best) = (away, covered + along);
            }

            covered += metres;
        }

        return best;
    }

    /// <summary>So many metres from where someone leaves the trail, straight to the way into the town: a trail seldom ends there.</summary>
    private static TrailPosition Towards((double X, double Z)? wayIn, TrailPosition left, double metres)
    {
        if (metres <= 0 || wayIn is not (double x, double z)) return left;
        double dx = x - left.X, dz = z - left.Z, share = metres / Math.Sqrt((dx * dx) + (dz * dz));
        return left with { X = left.X + (dx * share), Z = left.Z + (dz * share), YawRadians = MathF.Atan2((float)dx, (float)dz) };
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
        Changes++;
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
