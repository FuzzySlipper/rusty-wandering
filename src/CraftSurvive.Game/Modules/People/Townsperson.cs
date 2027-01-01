using System.Numerics;
using CraftSurvive.Game.Modules.Towns;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Settling;

namespace CraftSurvive.Game.Modules.People;

/// <summary>What a person of a town, or an explorer on the trail, is about (#11640): a part of them among the actors from when they come until they go (#12611).</summary>
internal sealed class Townsperson(PersonRecord person, TownAnchor door)
{
    internal PersonRecord Person { get; } = person;

    /// <summary>Their number among the actors, once they have been called.</summary>
    internal ActorId Who { get; set; }

    /// <summary>Their health, among the actors.</summary>
    internal Track? Health { get; set; }

    /// <summary>Whether they are so badly hurt that they stay at home (#12612).</summary>
    internal bool KeepsToTheHouse => Health is Track health && health.Current < health.MaximumValue * TownFolk.OutAgainShare;

    /// <summary>By the world's clock, until when they are afraid of whoever struck one of them, and stay indoors.</summary>
    internal double AfraidUntil { get; set; } = double.NegativeInfinity;

    /// <summary>Until when they are still afraid, or null if they aren't: what is remembered of it while they are away.</summary>
    internal double? StillAfraidUntil(double now) => now < AfraidUntil ? AfraidUntil : null;

    /// <summary>How far down they are: 0 on their feet, 1 lying.</summary>
    internal float Fallen { get; set; }

    /// <summary>How much is still to come of a start at a blow: 1 as it lands, 0 when it is over.</summary>
    internal float Flinch { get; set; }

    /// <summary>Whether they have just come, so that their day has yet to say where they are.</summary>
    internal bool Arrives { get; set; } = true;

    internal TownPersonState State { get; set; } = TownPersonState.IndoorsOffStage;
    internal Vector3 WorldPos { get; set; }
    internal float YawRadians { get; set; }

    /// <summary>Where the actors have them, and whether out of sight.</summary>
    internal Vector3 Stood { get; set; }
    internal float StoodYaw { get; set; }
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
    internal long RouteSolidRevision { get; set; } = -1;
    internal long FacingPublishRevision { get; set; } = -1;
    internal bool SnappedToNav { get; set; }
    internal double ProgressTimer { get; set; }
    internal Vector2 ProgressOrigin { get; set; }
    internal int ConsecutiveFailures { get; set; }
    internal double IdleLookTimer { get; set; }
    internal float IdleLookOffset { get; set; }
    internal int IdlePhase { get; set; }

    /// <summary>Live <see cref="RustyWorlds.Settling.AtWork"/> state while anchored at a workpost or counter (#13422).</summary>
    internal AtWork WorkRoutine;

    /// <summary>Live <see cref="RustyWorlds.Settling.Settled"/> state while anchored at a non-work spot (#13422).</summary>
    internal Settled SettledRoutine;

    /// <summary>Active two-person outdoor social turn from <see cref="RustyWorlds.Settling.Exchange"/> (#13422).</summary>
    internal SocialExchangeTurn SocialTurn { get; set; }

    /// <summary>Neighbour resident id paired in the current outdoor <see cref="RustyWorlds.Settling.Exchange"/>, if any (#13422).</summary>
    internal PersonId? SocialPartnerId { get; set; }

    /// <summary>They stand in the town where they have got to on the trail, and their day says at once where they go from there.</summary>
    internal void ComeOnFootAs(Townsperson onTrail)
    {
        Arrives = false;
        State = TownPersonState.Anchored;
        WorldPos = GoalWorldPos = onTrail.WorldPos;
        YawRadians = onTrail.YawRadians;
        Stride = onTrail.Stride;
        TargetAnchor = onTrail.TargetAnchor;
        OccupiedDoorAnchor = null;
    }

    /// <summary>They go down where they are. Someone indoors does so out of sight.</summary>
    internal void GoDown()
    {
        if (State == TownPersonState.IndoorsOffStage) return;
        State = TownPersonState.Down;
        Activity = "down";
        Reason = "hurt";
        Stride = 0f;
        Flinch = 0f;
        Waypoints = [];
        WaypointIndex = 0;
        EnteringIndoors = false;
        WorkRoutine.Put(isThere: false);
        SettledRoutine.Put(Settles.Out);
        SocialTurn = SocialExchangeTurn.None;
        SocialPartnerId = null;
    }

    /// <summary>Their body goes on for a moment: starting at a blow, falling, or getting up.</summary>
    /// <returns>Whether that is all they do, because they are not on their feet yet.</returns>
    internal bool StepBody(float seconds)
    {
        if (Flinch > 0f) Flinch = MathF.Max(0f, Flinch - (seconds / TownPeopleSim.FlinchSeconds));
        switch (State)
        {
            case TownPersonState.Down:
                Fallen = MathF.Min(1f, Fallen + (seconds / TownPeopleSim.FallSeconds));
                return true;
            case TownPersonState.Rising:
                Fallen = MathF.Max(0f, Fallen - (seconds / TownPeopleSim.FallSeconds));
                return Fallen > 0f;
            default:
                return false;
        }
    }

    /// <summary>They can stand again: whoever lies in the street begins to get up.</summary>
    internal void GetUp()
    {
        if (State == TownPersonState.Down) State = TownPersonState.Rising;
    }
}
