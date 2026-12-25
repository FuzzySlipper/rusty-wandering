using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Wildlife;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>
/// The implement-carrier's light drinking (#10966), as settled with Patch on the wiki's Ruins wildlife page ("Its crescent
/// drinks light"): in its display it raises the crescent at the player's lit lantern within its reach and in its sight, and
/// the lantern gutters; whole, the drink puts it out for a while. The rules are <see cref="DrinkRules"/>; the lantern's
/// state is the dungeon module's <see cref="LanternDrain"/>, which this only sets.
/// </summary>
internal sealed partial class CreatureModule
{
    /// <summary>The player's lantern, the dungeon module's; null where none is wired (no drinking then).</summary>
    internal LanternDrain? Lantern { get; set; }

    private long drinksWhole, drinksFailed, drinksCut;

    /// <summary>One carrier's drink moves on, after its display has: what it does, and how brightly its core holds the light.</summary>
    private void TendDrink(Creature creature, Hunter hunter, bool here, bool seesPlayer, double playerMetres)
    {
        if (hunter.Kind.Hunt!.Drinks is not WildlifeDrinking drinks || Lantern is not LanternDrain lantern) return;
        bool hunting = creature.Behavior.State is CreatureState.Alert or CreatureState.Pursuing or CreatureState.Attacking;
        switch (DrinkRules.Turn(drinks, creature.Raising, here && hunting, hunter.ThreatSeconds, hunter.BiteSeconds > 0 || hunter.HurtSeconds > 0, SinceUsed(creature),
            lantern.Drinkable, lantern.Carried, playerMetres, here && seesPlayer))
        {
            case DrinkTurn.Begins:
                if (hunter.ThreatSeconds <= 0) hunter.ThreatSeconds = hunter.Kind.Hunt.Display!.Seconds;
                hunter.Threatened = true;
                if (lantern.Gutter(creature.Id, hunter.ThreatSeconds))
                {
                    creature.Raising = true;
                    lastEvent = $"carrier {creature.Id} raises its crescent: the lantern gutters";
                }

                break;
            case DrinkTurn.Fails:
                EndDrink(creature);
                lantern.Steady(creature.Id);
                drinksFailed++;
                lastEvent = $"carrier {creature.Id}'s drink failed: the lantern steadies";
                break;
            case DrinkTurn.Drinks:
                EndDrink(creature);
                lantern.Drink(creature.Id, drinks.OutSeconds, drinks.BackSeconds);
                drinksWhole++;
                lastEvent = $"carrier {creature.Id} drank the lantern: out for {drinks.OutSeconds:F0} s";
                break;
            case DrinkTurn.None:
            case DrinkTurn.Holds:
                break;
        }

        // Its core holds what it has taken: brightening through the raise as the lantern gutters, bright while it is out,
        // fading as it returns. Holding no drink, its clip decides (WildlifeMember.CoreGlow).
        hunter.Member.HeldGlow = lantern.Drinker == creature.Id ? lantern.Taken : null;
    }

    /// <summary>A carrier struck while it raises the crescent (#10966): the drink is cut short, its display ends, and it rests before the next.</summary>
    private void DrinkerStruck(Creature creature, Hunter hunter)
    {
        if (!creature.Raising || Lantern is not LanternDrain lantern) return;
        EndDrink(creature);
        lantern.Steady(creature.Id);
        hunter.ThreatSeconds = 0;
        drinksCut++;
        lastEvent = $"carrier {creature.Id} was struck: its drink was cut";
    }

    /// <summary>A drink is over, whole or not: the carrier rests before the next.</summary>
    private void EndDrink(Creature creature)
    {
        creature.Raising = false;
        Use(creature);
    }

    /// <summary>For the readout: the lantern's state and every carrier's drink.</summary>
    internal string DrinksReadout()
    {
        Vector3 playerWorld = player.WorldPosition;
        IEnumerable<string> carriers = about.Where(creature => creature.Hunter.Kind.Hunt!.Drinks is not null).Select(creature =>
        {
            (int id, Hunter hunter) = (creature.Id, creature.Hunter);
            double metres = CreatureSimulation.PlanarDistance(creature.Position, playerWorld);
            double? since = SinceUsed(creature);
            return string.Create(CultureInfo.InvariantCulture,
                $"{id} {(creature.Raising ? "raising" : "-")} state={creature.Behavior.State} player={metres:F1}m display={hunter.ThreatSeconds:F2}s since={(since is double s ? s.ToString("F1", CultureInfo.InvariantCulture) + "s" : "never")} glow={(hunter.Member.HeldGlow is float glow ? glow.ToString("F2", CultureInfo.InvariantCulture) : "clip")}");
        });
        return $"{Lantern?.Readout() ?? "no lantern"}; drinks whole={drinksWhole} failed={drinksFailed} cut={drinksCut}; carriers: [{string.Join("; ", carriers)}]";
    }
}
