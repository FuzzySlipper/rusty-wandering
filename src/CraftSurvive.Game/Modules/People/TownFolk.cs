using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Sky;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.People;

/// <summary>
/// The people of the town the player is in, and the explorers on the trail near them, among the actors (#12611). Whoever lives there has the number of their home slot,
/// and a named visitor the number of their name, so each is the same person every time they are met. Their name, looks and day
/// come from the town's roster by their <see cref="PersonId"/>, as they do for people nobody has met.
///
/// They can be hurt and never killed (#12612): with no health left they go down, lie there a while, get up with a part of it
/// and keep to the house until they are better. Whoever goes down and is left behind has been taken indoors.
/// </summary>
/// <param name="ledger">Who everyone is.</param>
/// <param name="roster">Who is here, once the actors have started.</param>
/// <param name="place">The ground the towns stand on.</param>
internal sealed class TownFolk(Ledger ledger, Func<Roster> roster, string place)
{
    /// <summary>A person's health when nothing ails them: as much as the player begins with.</summary>
    internal const int MostHealth = 30;

    /// <summary>Someone down lies there for three hours of the day.</summary>
    internal const double LiesSeconds = WorldClock.DaySeconds * 3 / 24;

    /// <summary>What part of their health they get up with.</summary>
    internal const double UpAgainShare = 0.25;

    /// <summary>With less than this part of their health they keep to the house.</summary>
    internal const double OutAgainShare = 0.5;

    private const string Indoors = "indoors";

    private readonly Dictionary<ActorOrigin, Townsperson> called = [];
    private readonly HashSet<PersonId> down = [];

    /// <summary>Gives someone who has come what others know about them.</summary>
    internal Action<Townsperson, Actor>? Came { get; set; }

    /// <summary>Underlying shared <see cref="Ledger"/> backing town residents and <see cref="RustyWorlds.Days.Reasons"/> (#13114).</summary>
    internal Ledger Ledger => ledger;

    /// <summary>Live <see cref="Roster"/> accessor for <see cref="RustyWorlds.Developing.Inspector"/> (#13114).</summary>
    internal Func<Roster> RosterSource => roster;

    /// <summary>Raised when a live townsperson goes down or gets back up so <see cref="WanderingPeopleDays"/> settles their errands and seats (#13114).</summary>
    internal event Action<Townsperson, Fate>? OnFateChanged;

    /// <summary>How often somebody has gone down or got up.</summary>
    internal int FateChanges { get; private set; }

    internal static ActorOrigin OriginOf(PersonRecord person) => person.Origin == PersonOriginKind.Notable
        ? ActorOrigin.Named(person.SlotKey)
        : ActorOrigin.Seeded(person.SettlementKey, person.SlotKey);

    /// <summary>These come now, each to where they are.</summary>
    internal void Call(IReadOnlyCollection<Townsperson> those)
    {
        if (those.Count == 0) return;
        foreach (Townsperson one in those) called.Add(OriginOf(one.Person), one);
        Townsperson[] coming = [.. those];
        Actor[] came = roster().Call(ledger, place, [.. called.Select(one => new Placing(one.Key, new Spot(place, one.Value.WorldPos, Facing(one.Value))))]);
        for (int i = 0; i < coming.Length; i++)
        {
            coming[i].Who = ledger.Know(OriginOf(coming[i].Person));
            coming[i].Stood = coming[i].WorldPos;
            coming[i].StoodYaw = coming[i].YawRadians;
            SayDown(coming[i], ledger.FateOf(coming[i].Who) == Fate.Down);
            Came?.Invoke(coming[i], came[i]);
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

        bool moved = Vector3.DistanceSquared(one.WorldPos, one.Stood) > ComingAndGoing.StandEveryMetres * ComingAndGoing.StandEveryMetres;
        bool turned = MathF.Abs(one.YawRadians - one.StoodYaw) > 0.05f;
        if (!moved && !turned) return;
        one.Stood = one.WorldPos;
        one.StoodYaw = one.YawRadians;
        roster().Walk(one.Who, one.WorldPos, Facing(one));
    }

    /// <summary>Whether someone who was here when the player last was is down, and can't do their work.</summary>
    internal bool IsDown(PersonRecord person) => down.Contains(person.Id);

    /// <summary>Whether somebody who isn't here went down so lately that they can't have got up.</summary>
    internal bool StillLies(PersonRecord person)
    {
        ActorId who = ledger.Know(OriginOf(person));
        return ledger.FateOf(who) == Fate.Down && roster().Now < ledger.FateSince(who) + LiesSeconds;
    }

    /// <summary>Someone has gone down or got up.</summary>
    internal void FateChanged(Townsperson one, Fate fate)
    {
        SayDown(one, fate == Fate.Down);
        if (fate == Fate.Down) one.GoDown();
        else one.GetUp();
        OnFateChanged?.Invoke(one, fate);
    }

    private void SayDown(Townsperson one, bool isDown)
    {
        if (isDown ? down.Add(one.Person.Id) : down.Remove(one.Person.Id)) FateChanges++;
    }

    /// <summary>Gives someone who was called what makes them that person: what they are about, and their body.</summary>
    /// <param name="health">What is left of their health, among their parts.</param>
    /// <param name="afraidUntil">Until when they were afraid as they went, if they were.</param>
    internal void Make(Actor actor, ActorOrigin origin, Track health, double? afraidUntil)
    {
        if (!called.TryGetValue(origin, out Townsperson? one)) throw new InvalidOperationException($"nobody called {origin.Name}");
        one.Health = health;
        if (afraidUntil is double until) one.AfraidUntil = until;
        actor.Add(one);
        actor.Add(new Body(new BodySize(TownPeopleNavigation.HumanCapsuleRadius, (float)one.Person.Look.HeightMetres)));
    }

    /// <summary>A person's facing counts from +Z, and the actors' from -Z.</summary>
    internal static float Facing(Townsperson one) => MathF.PI - one.YawRadians;
}
