using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Wildlife;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>
/// What creatures have hold of (#12609), each bound to the one who holds it: however that one goes, asleep, killed, left
/// behind or sent home, the actors tell the tie, and it undoes what it did. The half-grown seal is one too (<see cref="DoorSeal"/>).
/// </summary>
internal sealed partial class CreatureModule
{
    /// <summary>The player's lantern, which a carrier drinks (#10966). A drink under way fails; one killed gives back what it took.</summary>
    private sealed class StolenLight(LanternDrain lantern, Creature carrier) : ITie
    {
        bool ITie.Ends(ActorId who, Actor actor, Loosening why)
        {
            if (why == Loosening.Died) lantern.Restore(carrier.Id);
            else if (carrier.Raising) lantern.Steady(carrier.Id);
            carrier.Raising = false;
            return why != Loosening.Asleep;
        }
    }

    /// <summary>The player, whom an unfolder holds (#10963): asleep, dead or gone it holds nobody (R10963-1).</summary>
    private sealed class Grip(PlayerHazards hazards, Creature holder) : ITie
    {
        bool ITie.Ends(ActorId who, Actor actor, Loosening why)
        {
            if (hazards.SeizedBy == holder.Id) hazards.Release();
            return why != Loosening.Asleep;
        }
    }

    /// <summary>A brood, bound to the bearer or vessel it guards (#10961): with that one gone it hunts on without going back.</summary>
    private sealed class Brood(IReadOnlyList<Creature> young) : ITie
    {
        bool ITie.Ends(ActorId who, Actor actor, Loosening why)
        {
            if (why == Loosening.Asleep) return false;
            foreach (Creature one in young) one.Guards = null;
            return true;
        }
    }

    /// <summary>One that comes is bound at once to what its kind can take hold of.</summary>
    private void Bind(Creature creature)
    {
        WildlifeHunt hunt = creature.Hunter.Kind.Hunt!;
        if (hunt.Drinks is not null && Lantern is LanternDrain lantern) actors.Roster.Ties.Bind(creature.Who, new StolenLight(lantern, creature));
        if (hunt.Fixture is { Act: FixtureAct.Seizes }) actors.Roster.Ties.Bind(creature.Who, new Grip(player.Hazards, creature));
    }

    /// <summary>A creature uses up some of what it grows back.</summary>
    private void Use(Creature creature)
    {
        creature.Reserve!.Use(actors.Roster.Now);
        actors.Changed();
    }

    /// <summary>How long ago a creature last used some of what it grows back, in seconds; null when none of it is missing.</summary>
    private double? SinceUsed(Creature creature) => creature.Reserve?.Since(actors.Roster.Now);
}
