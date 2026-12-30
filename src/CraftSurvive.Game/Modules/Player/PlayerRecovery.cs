using System.Numerics;
using Rusty.Engine;
using Rusty.Engine.Entities;
using RustyWorlds.Actors;
using RustyWorlds.Places;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// Wandering's thin adapter over shared <see cref="BodyRecovery"/> (#13193, #13264, rusty-worlds #13168).
/// Supplies Wandering's walkable slope limit, connected-place rules (<see cref="RecoveryRules.Places"/>),
/// and <see cref="ClosedVolume"/> support for barrier-safe recovery after voxel/build refills.
/// </summary>
internal static class PlayerRecovery
{
    /// <summary>Canonical place name for the walking overworld (matches <c>GameActors.Land</c>).</summary>
    internal const string OverworldPlace = "land";

    /// <summary>The Engine's diagnostic code for a step refused because the body is too deep in collision.</summary>
    internal const string PenetrationCode = BodyRecovery.PenetrationCode;

    /// <summary>Whether an Engine refusal is specifically unresolved character-controller penetration.</summary>
    internal static bool IsPenetration(EngineCallException refusal) => BodyRecovery.IsUnresolvedPenetration(refusal);

    /// <summary>
    /// Whether two place keys share Wandering's continuous walking overworld ground (land, open towns, and
    /// under-world caves sharing the walking session) as distinct from isolated separate spaces.
    /// </summary>
    internal static bool ShareOverworldGround(string place, string other) =>
        string.Equals(place, other, StringComparison.Ordinal)
        || (IsOverworldGroundPlace(place) && IsOverworldGroundPlace(other));

    internal static bool IsOverworldGroundPlace(string place) =>
        string.Equals(place, OverworldPlace, StringComparison.Ordinal)
        || place.StartsWith("town:", StringComparison.Ordinal)
        || place.StartsWith("cave:", StringComparison.Ordinal);

    /// <summary>
    /// Delegating <see cref="IRosterRules"/> adapter allowing <see cref="RecoveryRules.Places"/> to consult
    /// a live roster rules owner (such as <c>GameActors</c>) once constructed while defaulting to
    /// <see cref="ShareOverworldGround"/>.
    /// </summary>
    internal sealed class ConnectedPlaceRules(Func<IRosterRules?>? source = null) : IRosterRules
    {
        public Ground GroundAt(in Spot spot) => Ground.Ready;

        public Spot? Room(ActorId who, in Spot near, BodySize body) => near;

        public void CatchUp(ActorId who, Actor actor, in Lapse lapse) { }

        public bool Together(string place, string other) =>
            source?.Invoke() is IRosterRules live
                ? live.Together(place, other) || ShareOverworldGround(place, other)
                : ShareOverworldGround(place, other);
    }

    /// <summary>Wandering's <see cref="RecoveryRules"/> matching its walkable slope limit, connected places, and optional game gates.</summary>
    internal static RecoveryRules CreateRules(
        Func<Spot, string?>? refusesRecovery = null,
        Func<Spot, Spot, RecoverySource, BodySize, string?>? refusesCandidate = null,
        Func<RecoveryReport, Spot?>? fallback = null,
        IRosterRules? places = null) => new()
    {
        SteepestSlopeRadians = Angles.ToRadians(PlayerConstants.MaximumSlopeDegrees),
        Places = places,
        RefusesRecovery = refusesRecovery,
        RefusesCandidate = refusesCandidate,
        Fallback = fallback,
    };

    /// <summary>Creates a <see cref="BodyRecovery"/> configured with Wandering's rules.</summary>
    internal static BodyRecovery Create(
        Func<Spot, string?>? refusesRecovery = null,
        Func<Spot, Spot, RecoverySource, BodySize, string?>? refusesCandidate = null,
        Func<RecoveryReport, Spot?>? fallback = null,
        IRosterRules? places = null) =>
        new(CreateRules(refusesRecovery, refusesCandidate, fallback, places));

    /// <summary>Converts recovered feet in scene coordinates to the character controller's capsule centre.</summary>
    internal static Vector3 ToCapsuleCentre(Vector3 feetScene, float height, float contactSkin) =>
        feetScene + (Vector3.UnitY * ((height / 2f) + contactSkin));

    /// <summary>Converts a character controller's capsule centre in scene coordinates to feet.</summary>
    internal static Vector3 ToFeet(Vector3 centreScene, float height) =>
        centreScene - (Vector3.UnitY * (height / 2f));
}
