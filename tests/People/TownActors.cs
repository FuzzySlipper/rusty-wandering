using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.People;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Tests;

/// <summary>The actors of a town by itself: Rusty Worlds' ledger and roster, and the game's own <see cref="TownFolk"/> over them (#12611).</summary>
internal sealed class TownActors : IActorMaker<string, string>, IRosterRules
{
    private readonly EntityStore store = new();

    internal TownActors()
    {
        store.Register(EngineComponentTypes.Transform);
        Ledger = new Ledger<string, string>(this);
        Roster = new Roster(store, Ledger, this);
        Folk = new TownFolk(Ledger, () => Roster, "land");
    }

    internal Ledger<string, string> Ledger { get; }

    internal Roster Roster { get; }

    internal TownFolk Folk { get; }

    /// <summary>How many people came and went.</summary>
    internal (int Came, int Went) Moves { get; private set; }

    /// <summary>How many people a save would have to say something about.</summary>
    internal int Saved => Ledger.Read().Entries.Count;

    /// <summary>Whether someone stands among the actors where they are, and is out of sight only behind a door.</summary>
    internal bool HasThem(ActiveTownPersonSnapshot person)
    {
        ActorId who = Ledger.Know(TownFolk.OriginOf(person.Person));
        return Roster.Where(who) is Spot at && Vector3.Distance(at.Feet, person.WorldPos) <= ComingAndGoing.StandEveryMetres
            && Roster.TryGet(who, out Actor? actor) && actor.Has<OutOfSight>() == (person.State == TownPersonState.IndoorsOffStage);
    }

    void IActorMaker<string, string>.Make(ActorId who, Actor actor, ActorOrigin origin, string? kept, string? notes) => Folk.Make(actor, origin);

    string? IActorMaker<string, string>.Read(ActorId who, Actor actor, ActorOrigin origin) => null;

    Ground IRosterRules.GroundAt(in Spot spot) => Ground.Ready;

    Spot? IRosterRules.Room(ActorId who, in Spot near, BodySize body) => near;

    void IRosterRules.CatchUp(ActorId who, Actor actor, in Lapse lapse)
    {
    }

    void IRosterRules.Came(ActorId who, Actor actor) => Moves = Moves with { Came = Moves.Came + 1 };

    void IRosterRules.Going(ActorId who, Actor actor, Parting parting) => Moves = Moves with { Went = Moves.Went + 1 };
}
