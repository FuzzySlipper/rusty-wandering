using System.Numerics;
using CraftSurvive.Game.Modules.Creatures;

namespace CraftSurvive.Game;

/// <summary>What a run can see of the game, and the few things it does without a button. It is the one place in this lane that knows how the root keeps them.</summary>
public sealed partial class CraftSurviveProduct
{
    /// <summary>The contract of what the UI sends the map.</summary>
    internal const string SeenWorldContract = WorldActionContract;

    internal bool SeenMap => mapOpen;

    /// <summary>What the map says to the player.</summary>
    internal string SeenMessage => worldMessage;

    /// <summary>The kind of event the journey waits on, as the map shows it, or nothing.</summary>
    internal string SeenEvent => TravelEventFacts().Split('|')[0];

    /// <summary>Where the party's token stands, and what it does.</summary>
    internal (Vector2 At, string Does) SeenParty => (party!.Position, party.State.ToString());

    internal Vector3 SeenFeet => player.WorldFeetPosition;

    internal bool SeenGrounded => player.Grounded;

    internal int SeenHealth => player.Vitals.State.Health;

    /// <summary>The hours of the world so far, which the journey and the weather count by.</summary>
    internal double SeenHours => weather.Hours;

    /// <summary>Everyone about who hunts, and the last thing that was said of them.</summary>
    internal IReadOnlyList<CreatureModule.SeenCreature> SeenCreatures => creatures.Seen();

    internal string SeenOfCreatures => creatures.Readout().Split(';').Last(part => part.Contains("last=", StringComparison.Ordinal)).Trim();

    /// <summary>A route to a column of the world, as a waypoint set there asks for one.</summary>
    internal string Plan(double x, double z) => PlanReadout(x, z);

    /// <summary>The player kills whoever is about.</summary>
    internal void KillAll()
    {
        foreach (CreatureModule.SeenCreature one in creatures.Seen()) creatures.Hurt(one, one.Health);
    }

    /// <summary>The player falls.</summary>
    internal void Fall() => player.Vitals.TakeHit(player.Vitals.State.Health, "a test");

    /// <summary>The whole country is as a town's surroundings are, where no creature may come, or none of it is.</summary>
    internal void MakeSanctuary(bool all = true) => creatures.Sanctuary = (_, _) => all;
}
