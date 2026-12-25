using System.Numerics;
using CraftSurvive.Game.Modules.Towns;
using RustyWorlds.Actors;

namespace CraftSurvive.Game.Modules.People;

/// <summary>What a person of a town is about (#11640): a part of them among the actors from when they come until they go (#12611).</summary>
internal sealed class Townsperson(PersonRecord person, TownAnchor door)
{
    internal PersonRecord Person { get; } = person;

    /// <summary>Their number among the actors, once they have been called.</summary>
    internal ActorId Who { get; set; }

    /// <summary>Whether they have just come, so that their day has yet to say where they are.</summary>
    internal bool Arrives { get; set; } = true;

    internal TownPersonState State { get; set; } = TownPersonState.IndoorsOffStage;
    internal Vector3 WorldPos { get; set; }
    internal float YawRadians { get; set; }

    /// <summary>Where the actors have them, and whether out of sight.</summary>
    internal Vector3 Stood { get; set; }
    internal bool Hidden { get; set; }

    internal float Stride { get; set; }
    internal string Activity { get; set; } = "sleep";
    internal string Reason { get; set; } = "init";
    internal TownAnchor TargetAnchor { get; set; } = door;
    internal TownAnchor DoorAnchor { get; set; } = door;
    internal TownAnchor? OccupiedDoorAnchor { get; set; } = door;
    internal Vector3 GoalWorldPos { get; set; }
    internal bool EnteringIndoors { get; set; }
    internal Vector3[] Waypoints { get; set; } = [];
    internal int WaypointIndex { get; set; }
    internal long RoutePublishRevision { get; set; } = -1;
    internal double ProgressTimer { get; set; }
    internal Vector2 ProgressOrigin { get; set; }
    internal int ConsecutiveFailures { get; set; }
    internal double IdleLookTimer { get; set; }
    internal float IdleLookOffset { get; set; }
    internal int IdlePhase { get; set; }
}
