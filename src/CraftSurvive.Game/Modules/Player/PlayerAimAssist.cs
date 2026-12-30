using System.Numerics;
using Rusty.Engine.Interaction;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// Product-owned controller aim-assist adapter over the Engine's <see cref="AimAssist"/> (#12728).
/// <para>
/// Assists both foes (creatures/strikable targets) and world targets (console buttons, town keepers,
/// aimed pickaxe dig blocks) strictly when the controller is driving look/aim and <see cref="Strength"/> &gt; 0.
/// At <see cref="Strength"/> == 0 or during mouse look, returns raw input and direction untouched.
/// </para>
/// </summary>
internal sealed class PlayerAimAssist
{
    internal const float FoeMaxDistanceMetres = 26f;
    internal const float FoeReleaseDistanceMetres = 29f;
    internal const float AcquireAngleRadians = 0.22f;
    internal const float ReleaseAngleRadians = 0.28f;
    internal const float AimingAcquireAngleRadians = 0.18f;
    internal const float AimingReleaseAngleRadians = 0.24f;

    private const float HipSlowdownAngleRadians = 0.19f;
    private const float AimSlowdownAngleRadians = 0.16f;
    private const float HipFullSlowdownScale = 0.52f;
    private const float AimFullSlowdownScale = 0.42f;
    private const float HipFullTrackingRadiansPerSecond = 1.05f;
    private const float AimFullTrackingRadiansPerSecond = 1.45f;
    private const float HipShotConeRadians = 0.13f;
    private const float AimShotConeRadians = 0.10f;
    private const float HipFullShotCorrectionRadians = 0.065f;
    private const float AimFullShotCorrectionRadians = 0.085f;
    private const float AngularWeight = 1.0f;
    private const float DistanceWeight = 0.015f;

    private readonly AimAssist assist = new();
    private float strength = PlayerConstants.AimHelpDefaultPercent / 100f;

    /// <summary>Normalized aim-help strength in [0, 1]; 0 disables slowdown, tracking, and shot correction completely.</summary>
    internal float Strength
    {
        get => strength;
        set => strength = Math.Clamp(value, 0f, 1f);
    }

    /// <summary>Most recent Engine <see cref="AimAssistReadout"/> from controller look processing.</summary>
    internal AimAssistReadout? LastLookReadout { get; private set; }

    /// <summary>Most recent Engine <see cref="AimShotReadout"/> from controller shot/strike correction.</summary>
    internal AimShotReadout LastShotReadout { get; private set; }

    /// <summary>
    /// Applies Engine <see cref="AimAssist.Update"/> to controller look delta (in pointer input units,
    /// already scaled by <paramref name="aimScale"/>). Returns the assisted delta in the same input units.
    /// </summary>
    internal Vector2 AssistLook(
        Vector3 eyeWorld,
        Vector3 forwardBefore,
        Vector2 controllerLookUnits,
        float aimScale,
        float lookDeltaSeconds,
        bool aiming,
        bool active,
        ReadOnlySpan<InteractionCandidate> candidates)
    {
        Vector2 scaledUnits = controllerLookUnits * aimScale;
        Vector2 lookDeltaRadians = new(
            scaledUnits.X * PlayerConstants.LookRadiansPerInputUnit,
            -scaledUnits.Y * PlayerConstants.LookRadiansPerInputUnit);

        bool runAssist = active && strength > 0f && candidates.Length > 0 && lookDeltaSeconds > 0f;
        InteractionQuery query = BuildQuery(eyeWorld, forwardBefore, aiming);
        AimAssistConfig config = BuildConfig(strength, aiming);
        AimAssistReadout readout = assist.Update(candidates, query, lookDeltaRadians, lookDeltaSeconds, config, runAssist);
        LastLookReadout = readout;

        if (!runAssist)
        {
            return scaledUnits;
        }

        return new Vector2(
            readout.LookDeltaRadians.X / PlayerConstants.LookRadiansPerInputUnit,
            -readout.LookDeltaRadians.Y / PlayerConstants.LookRadiansPerInputUnit);
    }

    /// <summary>
    /// Applies Engine <see cref="AimAssist.Update"/> directly to a controller stick turn in radians
    /// (<c>X = +yaw right</c>, <c>Y = +pitch up</c>, matching <see cref="RustyWorlds.Moving.FirstPersonView.ApplyLook"/>).
    /// Returns the assisted turn in radians without unit round-trips or allocations.
    /// </summary>
    internal Vector2 AssistLookRadians(
        Vector3 eyeWorld,
        Vector3 forwardBefore,
        Vector2 lookDeltaRadians,
        float lookDeltaSeconds,
        bool aiming,
        bool active,
        ReadOnlySpan<InteractionCandidate> candidates)
    {
        bool runAssist = active && strength > 0f && candidates.Length > 0 && lookDeltaSeconds > 0f;
        InteractionQuery query = BuildQuery(eyeWorld, forwardBefore, aiming);
        AimAssistConfig config = BuildConfig(strength, aiming);
        AimAssistReadout readout = assist.Update(candidates, query, lookDeltaRadians, lookDeltaSeconds, config, runAssist);
        LastLookReadout = readout;
        return runAssist ? readout.LookDeltaRadians : lookDeltaRadians;
    }

    /// <summary>
    /// Applies Engine <see cref="AimAssist.CorrectShot"/> to a controller strike/shot direction when
    /// <paramref name="onController"/> is true and <see cref="Strength"/> &gt; 0. Always returns a normalized direction.
    /// </summary>
    internal Vector3 CorrectShot(
        Vector3 eyeWorld,
        Vector3 rawDirection,
        bool aiming,
        bool onController,
        ReadOnlySpan<InteractionCandidate> candidates)
    {
        Vector3 normalized = rawDirection.LengthSquared() > 1e-6f ? Vector3.Normalize(rawDirection) : -Vector3.UnitZ;
        bool runAssist = onController && strength > 0f && candidates.Length > 0;
        InteractionQuery query = BuildQuery(eyeWorld, normalized, aiming);
        AimAssistConfig config = BuildConfig(strength, aiming);
        AimShotReadout readout = assist.CorrectShot(normalized, candidates, query, config, runAssist);
        LastShotReadout = readout;
        return runAssist && readout.Direction.LengthSquared() > 1e-6f
            ? Vector3.Normalize(readout.Direction)
            : normalized;
    }

    internal void Clear()
    {
        assist.Focus.Clear();
        LastLookReadout = null;
        LastShotReadout = default;
    }

    internal static AimAssistConfig BuildConfig(float normalizedStrength, bool aiming)
    {
        float s = Math.Clamp(normalizedStrength, 0f, 1f);
        return new AimAssistConfig(
            SlowdownAngleRadians: aiming ? AimSlowdownAngleRadians : HipSlowdownAngleRadians,
            MinimumLookScale: float.Lerp(1f, aiming ? AimFullSlowdownScale : HipFullSlowdownScale, s),
            TrackingRadiansPerSecond: (aiming ? AimFullTrackingRadiansPerSecond : HipFullTrackingRadiansPerSecond) * s,
            ShotConeRadians: aiming ? AimShotConeRadians : HipShotConeRadians,
            MaximumShotCorrectionRadians: (aiming ? AimFullShotCorrectionRadians : HipFullShotCorrectionRadians) * s);
    }

    private static InteractionQuery BuildQuery(Vector3 eyeWorld, Vector3 forward, bool aiming)
    {
        Vector3 dir = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : -Vector3.UnitZ;
        return new InteractionQuery(
            Origin: eyeWorld,
            Direction: dir,
            AcquireAngleRadians: aiming ? AimingAcquireAngleRadians : AcquireAngleRadians,
            ReleaseAngleRadians: aiming ? AimingReleaseAngleRadians : ReleaseAngleRadians,
            MaximumDistance: FoeMaxDistanceMetres,
            ReleaseDistance: FoeReleaseDistanceMetres,
            AngularWeight: AngularWeight,
            DistanceWeight: DistanceWeight);
    }
}
