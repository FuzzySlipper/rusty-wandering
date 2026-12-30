using System.Numerics;
using Rusty.Engine;
using RustyWorlds.Actors;
using RustyWorlds.Places;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// Wandering's thin adapter over shared <see cref="BodyRecovery"/> (#13193, rusty-worlds #13168).
/// Replaces ad-hoc capsule search with bounded place-coordinate recovery sharing floor/room and
/// barrier rules with <see cref="ClearSpots"/>, zero-allocation healthy tracking, throttled retries,
/// and velocity-preserving <see cref="BodyRecovery.AdjustMotion"/>.
/// </summary>
internal static class PlayerRecovery
{
    /// <summary>Canonical place name for the walking overworld (matches <c>GameActors.Land</c>).</summary>
    internal const string OverworldPlace = "land";

    /// <summary>The Engine's diagnostic code for a step refused because the body is too deep in collision.</summary>
    internal const string PenetrationCode = BodyRecovery.PenetrationCode;

    /// <summary>Whether an Engine refusal is specifically unresolved character-controller penetration.</summary>
    internal static bool IsPenetration(EngineCallException refusal) => BodyRecovery.IsUnresolvedPenetration(refusal);

    /// <summary>Wandering's <see cref="RecoveryRules"/> matching its walkable slope limit and optional game gates.</summary>
    internal static RecoveryRules CreateRules(
        Func<Spot, string?>? refusesRecovery = null,
        Func<Spot, Spot, RecoverySource, BodySize, string?>? refusesCandidate = null,
        Func<RecoveryReport, Spot?>? fallback = null) => new()
    {
        SteepestSlopeRadians = Angles.ToRadians(PlayerConstants.MaximumSlopeDegrees),
        RefusesRecovery = refusesRecovery,
        RefusesCandidate = refusesCandidate,
        Fallback = fallback,
    };

    /// <summary>Creates a <see cref="BodyRecovery"/> configured with Wandering's rules.</summary>
    internal static BodyRecovery Create(
        Func<Spot, string?>? refusesRecovery = null,
        Func<Spot, Spot, RecoverySource, BodySize, string?>? refusesCandidate = null,
        Func<RecoveryReport, Spot?>? fallback = null) =>
        new(CreateRules(refusesRecovery, refusesCandidate, fallback));

    /// <summary>Converts recovered feet in scene coordinates to the character controller's capsule centre.</summary>
    internal static Vector3 ToCapsuleCentre(Vector3 feetScene, float height, float contactSkin) =>
        feetScene + (Vector3.UnitY * ((height / 2f) + contactSkin));

    /// <summary>Converts a character controller's capsule centre in scene coordinates to feet.</summary>
    internal static Vector3 ToFeet(Vector3 centreScene, float height) =>
        centreScene - (Vector3.UnitY * (height / 2f));
}
