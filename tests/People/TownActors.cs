using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.People;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Tests;

/// <summary>The actors of a town by itself: Rusty Worlds' ledger and roster, and the game's own <see cref="TownFolk"/> over them (#12611).</summary>
internal sealed class TownActors : IActorMaker<ActorChanges, string>, IRosterRules, IHarmRules
{
    private static readonly TrackId Health = TrackId.Parse("health");

    private readonly EntityStore store = new();

    internal TownActors()
    {
        store.Register(EngineComponentTypes.Transform);
        Ledger = new Ledger<ActorChanges, string>(this);
        Roster = new Roster(store, Ledger, this);
        Harm = new Harm(Ledger, Roster, this);
        Folk = new TownFolk(Ledger, () => Roster, "land");
    }

    internal Ledger<ActorChanges, string> Ledger { get; }

    internal Roster Roster { get; }

    internal TownFolk Folk { get; }

    /// <summary>What hurts and heals them. When they do is the game's to say, which has its own tests.</summary>
    internal Harm Harm { get; }

    /// <summary>How many people came and went.</summary>
    internal (int Came, int Went) Moves { get; private set; }

    /// <summary>How many people a save would have to say something about.</summary>
    internal int Saved => Ledger.Read().Entries.Count;

    /// <summary>Everyone of the town who is here, as the actors have them.</summary>
    internal IEnumerable<Townsperson> Townspeople() => Roster.Here.Select(who => Roster.TryGet(who, out Actor? actor) ? actor.Get<Townsperson>() : throw new InvalidOperationException($"{who} is here and has no parts"));

    /// <summary>Whether someone stands among the actors where they are, and is out of sight only behind a door.</summary>
    internal bool HasThem(ActiveTownPersonSnapshot person)
    {
        ActorId who = Ledger.Know(TownFolk.OriginOf(person.Person));
        return Roster.Where(who) is Spot at && Vector3.Distance(at.Feet, person.WorldPos) <= ComingAndGoing.StandEveryMetres
            && Roster.TryGet(who, out Actor? actor) && actor.Has<OutOfSight>() == (person.State == TownPersonState.IndoorsOffStage);
    }

    void IActorMaker<ActorChanges, string>.Make(ActorId who, Actor actor, ActorOrigin origin, ActorChanges? kept, string? notes)
    {
        StatsComponent numbers = new();
        Stat most = new(TownFolk.MostHealth);
        numbers.AddStat(StatId.Parse("most-health"), most);
        Track health = new(most);
        numbers.AddTrack(Health, health);
        if (kept?.Health is int left) health.SetCurrent(left);
        actor.Add(numbers);
        Folk.Make(actor, origin, health, kept?.AfraidUntil);
    }

    ActorChanges? IActorMaker<ActorChanges, string>.Read(ActorId who, Actor actor, ActorOrigin origin)
    {
        Track health = actor.Get<StatsComponent>().GetTrack(Health);
        int? left = health.Current < health.MaximumValue ? (int)health.Current : null;
        double? afraidUntil = actor.Get<Townsperson>().StillAfraidUntil(Roster.Now);
        return left is null && afraidUntil is null ? null : new ActorChanges(left, AfraidUntil: afraidUntil);
    }

    TrackId IHarmRules.Health => Health;

    bool IHarmRules.Protects(ActorId who, ActorOrigin origin) => true;

    bool IHarmRules.MayHurt(ActorId who, Actor actor, in Blow blow) => true;

    Fate IHarmRules.WithoutHealth(ActorId who, Actor actor, Fate was, in Blow blow) => Fate.Down;

    void IHarmRules.Hurt(ActorId who, Actor actor, in Blow blow, double lost)
    {
    }

    void IHarmRules.FateChanged(in FateChange change, Actor actor) => Folk.FateChanged(actor.Get<Townsperson>(), change.Is);

    Ground IRosterRules.GroundAt(in Spot spot) => Ground.Ready;

    Spot? IRosterRules.Room(ActorId who, in Spot near, BodySize body) => near;

    void IRosterRules.CatchUp(ActorId who, Actor actor, in Lapse lapse)
    {
    }

    void IRosterRules.Came(ActorId who, Actor actor) => Moves = Moves with { Came = Moves.Came + 1 };

    void IRosterRules.Going(ActorId who, Actor actor, Parting parting) => Moves = Moves with { Went = Moves.Went + 1 };
}
