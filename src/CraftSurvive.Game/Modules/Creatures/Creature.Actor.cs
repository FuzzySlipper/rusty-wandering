using System.Numerics;
using CraftSurvive.Game.Modules.Rpg;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>Who a creature is (#12608): it is a part of the actor it moves, which knows its health, its herd and what has become of it.</summary>
internal sealed partial class Creature
{
    internal required ActorId Who { get; init; }

    /// <summary>The animal that hunts as it: its kind, its home, its body and its place in the pack.</summary>
    internal required Hunter Hunter { get; init; }

    /// <summary>Which group it came with, of which only so many may be about, and since when the player has been far from it.</summary>
    internal required ActiveEncounter Encounter { get; set; }

    /// <summary>Where its actor was last stood.</summary>
    internal Vector2 Stood { get; set; }
}
