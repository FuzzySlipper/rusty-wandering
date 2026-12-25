using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// The people of the town the player is in, among the actors (#12611). Whoever lives there has the number of their home slot,
/// and a named visitor the number of their name, so each is the same person every time they are met. Their name, looks and day
/// come from the town's roster by their <see cref="PersonId"/>, as they do for people nobody has met.
/// </summary>
/// <param name="ledger">Who everyone is.</param>
/// <param name="roster">Who is here, once the actors have started.</param>
/// <param name="place">The ground the towns stand on.</param>
internal sealed class TownFolk(Ledger ledger, Func<Roster> roster, string place)
{
    private const string Indoors = "indoors";

    private readonly Dictionary<ActorOrigin, Townsperson> called = [];

    internal static ActorOrigin OriginOf(PersonRecord person) => person.Origin == PersonOriginKind.Notable
        ? ActorOrigin.Named(person.SlotKey)
        : ActorOrigin.Seeded(person.SettlementKey, person.SlotKey);

    /// <summary>These come now, each to where they are.</summary>
    internal void Call(IReadOnlyCollection<Townsperson> those)
    {
        if (those.Count == 0) return;
        foreach (Townsperson one in those) called.Add(OriginOf(one.Person), one);
        roster().Call(ledger, place, [.. called.Select(one => new Placing(one.Key, new Spot(place, one.Value.WorldPos, Facing(one.Value))))]);
        foreach ((ActorOrigin origin, Townsperson one) in called)
        {
            one.Who = ledger.Know(origin);
            one.Stood = one.WorldPos;
        }

        called.Clear();
    }

    /// <summary>These go now: the player has left the town, or they have.</summary>
    internal void SendHome(IReadOnlyCollection<Townsperson> those)
    {
        if (those.Count > 0) roster().SendHome([.. those.Select(one => one.Who)]);
    }

    /// <summary>Has the actors know where someone has got to, and whether they are behind a door.</summary>
    internal void Follow(Townsperson one)
    {
        bool hidden = one.State == TownPersonState.IndoorsOffStage;
        if (hidden != one.Hidden)
        {
            one.Hidden = hidden;
            if (hidden) roster().Hide(one.Who, Indoors);
            else roster().Show(one.Who);
        }

        if (Vector3.DistanceSquared(one.WorldPos, one.Stood) <= ComingAndGoing.StandEveryMetres * ComingAndGoing.StandEveryMetres) return;
        one.Stood = one.WorldPos;
        roster().Walk(one.Who, one.WorldPos, Facing(one));
    }

    /// <summary>Gives someone who was called what makes them that person: what they are about, and their body.</summary>
    internal void Make(Actor actor, ActorOrigin origin)
    {
        if (!called.TryGetValue(origin, out Townsperson? one)) throw new InvalidOperationException($"nobody called {origin.Name}");
        actor.Add(one);
        actor.Add(new Body(new BodySize(TownPeopleNavigation.HumanCapsuleRadius, (float)one.Person.Look.HeightMetres)));
    }

    /// <summary>A person's facing counts from +Z, and the actors' from -Z.</summary>
    private static float Facing(Townsperson one) => MathF.PI - one.YawRadians;
}
