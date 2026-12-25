using System.Numerics;
using CraftSurvive.Game.Modules.Rpg;
using Rusty.Engine.Mechanics;

namespace CraftSurvive.Game.Modules.Creatures;

/// <summary>
/// One creature as its step moves it: where it is in the world, what it has left to lose, and what it is doing. Which animal
/// it is, and which actor (#12608), is in Creature.Actor.cs.
/// </summary>
internal sealed partial class Creature
{
    /// <param name="health">Its actor's health; without one it has its kind's, for itself.</param>
    internal Creature(int id, CreatureKind kind, Vector2 position, ICreatureGround? space = null, Track? health = null)
    {
        Id = id;
        Kind = kind;
        Position = position;
        Space = space ?? AnyGround.Instance;
        Health = health ?? new Track(new Stat(kind.MaximumHealth));
        Behavior = CreatureBehaviorState.SpawnedFor(kind.Tuning);
    }

    /// <summary>Its number among all that came this session: what its dice are named by, and what readouts and commands call it.</summary>
    internal int Id { get; }

    internal CreatureKind Kind { get; }

    /// <summary>
    /// The space it lives in (#10876): the walking session, or a separate space. Its position and feet are that space's
    /// world metres, it is awake only while that space is live, and its body, routes and sight are on that space's session.
    /// </summary>
    internal ICreatureGround Space { get; }

    /// <summary>World X and Z. Height follows the ground the creature stands on.</summary>
    internal Vector2 Position { get; set; }

    /// <summary>
    /// The height of the ground it stands on, carried from step to step (#9734): each move takes the
    /// first surface below its reach from here, not the highest in its column, so a creature that
    /// walked in under a roof stays on the floor. Null until first placed on resident ground.
    /// </summary>
    internal float? Feet { get; set; }

    /// <summary>The update step it was last settled onto its grid at (#10925), null until it first is: it is not settled again soon after.</summary>
    internal long? SettledStep { get; set; }

    /// <summary>Its body as the Engine last stepped it (#9737), session-local; null until it first moves, or once the world's origin moves.</summary>
    internal CreatureBodyState? Body { get; set; }

    /// <summary>The next sequence its body's step commands carry.</summary>
    internal ulong NextBodySequence() => ++bodySequence;

    private ulong bodySequence;

    internal Track Health { get; }

    internal int HealthLeft => (int)Health.Current;

    internal int MostHealth => (int)Health.MaximumValue;

    internal CreatureBehaviorState Behavior { get; set; }

    /// <summary>
    /// Whether the ground under the creature is resident. A creature over ground the world has not
    /// loaded is dormant: not drawn, not sensing and not moving, until the player comes near.
    /// </summary>
    internal bool Awake { get; set; }

    /// <summary>The navigation waypoint the creature is walking to, in world X and Z, and the step it was chosen at.</summary>
    internal Vector2? Waypoint { get; set; }

    internal long WaypointStep { get; set; }

    /// <summary>What the last route query answered, for readouts.</summary>
    internal string RouteOutcome { get; set; } = "none";

    /// <summary>After a failed route, the step before which the creature does not ask again (#9531).</summary>
    internal long BackoffUntil { get; set; }

    /// <summary>The current back-off length; zero once a route is found.</summary>
    internal long BackoffSteps { get; set; }

    /// <summary>The path being followed, as world X/Z cell centres, and how far along it the creature is.</summary>
    internal Vector2[]? Path { get; set; }
    internal int PathIndex { get; set; }

    /// <summary>Where the player stood when the path was asked for, and the navigation publication it was asked of.</summary>
    internal Vector2 PathGoal { get; set; }
    internal long PathRevision { get; set; }

    /// <summary>How many steps the creature has meant to walk and not closed on its waypoint, and where it stood last step; null on a fresh path.</summary>
    internal int StuckSteps { get; set; }
    internal Vector2? RoutedFrom { get; set; }

    /// <summary>Where the player's feet were when it last saw them (#10876): where a search goes to look; null before.</summary>
    internal Vector3? LastSeen { get; set; }
}
