using Rusty.Engine;
using RustyWorlds.Moving;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// Wandering's <see cref="IMoveRules"/> adapter for <see cref="OnFoot"/>: enforces stamina/hazard sprint gates
/// and optional load/encumbrance/status-effect speed scaling while preserving Wandering's tuned speeds.
/// </summary>
internal sealed class WanderingMoveRules : IMoveRules
{
    private readonly MoveTuning tuning;
    private readonly Func<bool> canSprint;
    private readonly Func<float>? speedScale;

    internal WanderingMoveRules(MoveTuning tuning, Func<bool> canSprint, Func<float>? speedScale = null)
    {
        this.tuning = tuning ?? throw new ArgumentNullException(nameof(tuning));
        this.canSprint = canSprint ?? throw new ArgumentNullException(nameof(canSprint));
        this.speedScale = speedScale;
    }

    public MoveSpeeds Speeds(in MoveContext context)
    {
        bool sprintAllowed = context.Sprinting && canSprint();
        MoveSpeeds speeds = tuning.DefaultSpeeds(context with { Sprinting = sprintAllowed });
        if (speedScale is null) return speeds;

        float scale = speedScale();
        if (!float.IsFinite(scale)) return speeds;
        if (scale < 0f) scale = 0f;
        return scale == 1f ? speeds : speeds.Scaled(scale);
    }
}

/// <summary>
/// Product tuning and footing-to-<see cref="SurfaceGrip"/> bridge for <see cref="OnFoot"/> (#13193).
/// </summary>
internal static class PlayerMovement
{
    /// <summary>Wandering's tuned on-foot movement policy shared by the live controller and headless checks.</summary>
    internal static MoveTuning Tuning { get; } = new()
    {
        WalkSpeed = PlayerConstants.GroundSpeed,
        SprintSpeed = PlayerConstants.SprintSpeed,
        CrouchedSpeed = null,
        CrouchedSprintSpeed = null,
        BackwardShare = 1f,
        StrafeShare = 1f,
        StandingEyeBelowTop = PlayerConstants.StandingHeight - PlayerConstants.StandingEyeHeight,
        CrouchedEyeBelowTop = PlayerConstants.CrouchedHeight - PlayerConstants.CrouchedEyeHeight,
        StrideLength = PlayerFootfalls.StrideMetres,
        KeepSprintWhenStopped = false,
        SprintNeedsForward = false,
    };

    /// <summary>Wet rock / rain / shore grip shares matching <see cref="PlayerConstants"/> (#11275).</summary>
    internal static SurfaceGrip WetGrip { get; } = new(
        acceleration: PlayerConstants.WetGroundAcceleration / PlayerConstants.GroundAcceleration,
        braking: PlayerConstants.WetGroundBraking / PlayerConstants.GroundBraking,
        friction: PlayerConstants.WetGroundFriction / PlayerConstants.GroundFriction,
        speed: 1f)
    {
        Kind = "wet",
    };

    /// <summary>Frozen surface / overworld ice grip shares matching <see cref="PlayerConstants"/> (#11275).</summary>
    internal static SurfaceGrip IceGrip { get; } = new(
        acceleration: PlayerConstants.IceGroundAcceleration / PlayerConstants.GroundAcceleration,
        braking: PlayerConstants.IceGroundBraking / PlayerConstants.GroundBraking,
        friction: PlayerConstants.IceGroundFriction / PlayerConstants.GroundFriction,
        speed: 1f)
    {
        Kind = "ice",
    };

    /// <summary>Translates a resolved <see cref="FootingKind"/> into <see cref="SurfaceGrip"/> shares for <see cref="OnFoot"/>.</summary>
    internal static SurfaceGrip GripFor(FootingKind footing) => footing switch
    {
        FootingKind.Ice => IceGrip,
        FootingKind.Wet => WetGrip,
        _ => SurfaceGrip.Normal,
    };

    /// <summary>Translates a resolved <see cref="FootingSample"/> into <see cref="SurfaceGrip"/> shares for <see cref="OnFoot"/>.</summary>
    internal static SurfaceGrip GripFor(FootingSample sample) => GripFor(sample.Kind);

    /// <summary>Creates an <see cref="OnFoot"/> configured with Wandering's tuning and sprint/speed rules.</summary>
    internal static OnFoot Create(Func<bool> canSprint, Func<float>? speedScale = null) =>
        new(Tuning, new WanderingMoveRules(Tuning, canSprint, speedScale));
}
