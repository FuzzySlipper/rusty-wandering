using System.Numerics;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>Named CraftSurvive player policy retained from the Rust donor.</summary>
internal static class PlayerConstants
{
    /// <summary>
    /// Water movement, composed by the product and solved by the Engine. The volume is
    /// an axis-aligned box around the player's own column; submersion and buoyancy are
    /// the Engine's, and the numbers here are the product's tuning of them.
    /// </summary>
    internal const float WaterExtent = 4f;
    internal const float WaterHeight = 3f;
    internal const float WaterSpeed = 4f;
    internal const float WaterAcceleration = 8f;
    internal const float WaterDrag = 2f;
    internal const float WaterGravityScale = 1f;
    internal const float WaterBuoyancy = 1.5f;
    internal const float WaterVerticalNeutral = 0f;

    /// <summary>
    /// Diving, while crouch is held (#11485): the Engine's full downward intent, and the buoyancy brought down to the water's
    /// gravity so it no longer lifts a body under the surface (left at <see cref="WaterBuoyancy"/> it lifts at half the
    /// player's gravity, more than the stroke's <see cref="WaterAcceleration"/>, and a swimmer could never go down).
    /// </summary>
    internal const float WaterVerticalDive = -1f;
    internal const float WaterDiveBuoyancy = WaterGravityScale;
    internal const float NoClimbReach = 0f;

    /// <summary>
    /// Climbing, composed by the product and solved by the Engine: how fast a body climbs a rail
    /// and how far from it the Engine takes hold. Which faces are climbable is <see cref="PlayerClimb"/>'s.
    /// </summary>
    internal const float ClimbSpeed = 2.5f;

    /// <summary>
    /// The tallest face a starting character's full stamina bar climbs, in metres: matches
    /// <c>PlayerStamina.ClimbReachMetres(CharacterRules.Derive(CharacterAttributes.Starting, CharacterRules.MinimumLevel).MaximumStamina)</c>
    /// (verified in <c>tests/PlayerBody</c>), kept here so offline cave checks do not link RPG/stamina state.
    /// </summary>
    internal const double StartingClimbReachMetres = 8.75d;

    /// <summary>How long after the climb action the player takes hold of a face they reach: walking or jumping onto a wall just after pressing still grabs it.</summary>
    internal const double TakeHoldWindowSeconds = 0.5d;
    internal const float ClimbReach = 0.6f;

    // One 60 Hz sample of translation delay; orientation stays authoritative and immediate.
    internal const double CameraPresentationDelaySeconds = 1d / 60d;

    internal const double InitialPitchDegrees = -20d;

    /// <summary>How far above the ground the player's capsule starts, so the first step settles rather than penetrates.</summary>
    internal const float SpawnClearance = 0.05f;

    internal const ulong PlayerEntityId = World.ProductIds.PlayerEntity;

    internal const float StandingEyeHeight = 1.55f;
    internal const float CrouchedEyeHeight = 0.85f;
    // Keep person-scale coordinates precise without rebasing during ordinary room traversal.
    internal const float RebaseThreshold = 1024f;
    internal const double ControllerStepSeconds = 1d / 120d;
    internal const double ControllerStepEpsilon = 0.000001d;

    internal const float SprintSpeed = 8f;
    internal const float ImpulseSpeed = 5.5f;
    internal const float ImpulseLift = 2.5f;
    internal const float StandingHeight = 1.75f;
    internal const float CrouchedHeight = 1f;
    internal const float CapsuleRadius = 0.3f;
    internal const float ContactSkin = 0.015f;
    internal const float GroundSpeed = 7f;
    internal const float GroundAcceleration = 48f;
    internal const float GroundBraking = 58f;
    internal const float GroundFriction = 9f;

    // Surface footing tuning (#11275): wet rock trims grip slightly without breaking cave routes;
    // ice drops acceleration, braking, and friction for a classic controllable slide and wide turns.
    internal const float WetGroundAcceleration = 24f;
    internal const float WetGroundBraking = 22f;
    internal const float WetGroundFriction = 4.2f;
    internal const float IceGroundAcceleration = 7.5f;
    internal const float IceGroundBraking = 3.5f;
    internal const float IceGroundFriction = 1.15f;
    internal const double IceFootingToleranceAbove = 0.20d;
    internal const double IceFootingToleranceBelow = 0.20d;
    internal const double WetShoreBandMetres = 0.55d;
    internal const float WetWeatherThreshold = 0.65f;
    internal const float WetKitMoistureThreshold = 0.72f;
    internal const float WetChemistryThreshold = 0.45f;
    /// <summary>Probe depth below the player's stance-aware feet used to sample underfoot blocks and chemistry cells (#11275).</summary>
    internal const double UnderfootProbeDepth = 0.15d;
    internal const float AirAcceleration = 10f;
    internal const float Gravity = 24f;
    internal const float JumpSpeed = 8.5f;
    internal const float TerminalFallSpeed = 24f;
    internal const float MaximumSlopeDegrees = 50f;
    internal const float MaximumStepHeight = 1.05f;
    internal const float FloorSnapDistance = 0.25f;
    internal const float FloorSnapSpeedLimit = 10f;
    internal const float ExternalDecayPerSecond = 3f;
    internal const float LookDegreesPerPointerUnit = 0.12f;
    internal const float LookRadiansPerInputUnit = LookDegreesPerPointerUnit * MathF.PI / 180f;
    internal const float ControllerStickDeadzone = 0.15f;
    internal const float ControllerStickOuterRadius = 1.0f;
    internal const float ControllerMoveCurveExponent = 1.0f;
    /// <summary>Smooth quadratic right-stick response curve for fine aiming at low deflection and full turn at the rim (#12728).</summary>
    internal const float ControllerLookCurveExponent = 2.0f;
    /// <summary>Maximum real host-frame look delta seconds so a long frame hitch cannot whip the camera (#12728).</summary>
    internal const float MaximumLookStepSeconds = 0.1f;
    /// <summary>Default controller aim-help strength in percent (tunable down to 0% = off, #12728).</summary>
    internal const float AimHelpDefaultPercent = 50f;
    internal const float ControllerLookDegreesPerSecond = 108f;
    internal const float ControllerLookInputUnitsPerSecond = ControllerLookDegreesPerSecond / LookDegreesPerPointerUnit;
    internal const float LookMaximumDeltaRadians = MathF.PI;
    internal const float LookPitchEpsilonRadians = 0.0001f;
    internal const float MinimumPitchRadians = (-MathF.PI / 2f) + LookPitchEpsilonRadians;
    internal const float MaximumPitchRadians = (MathF.PI / 2f) - LookPitchEpsilonRadians;
    internal const ulong UninitializedCollisionWorldHash = 0UL;
    internal const ushort PlaceMaterial = 1;
    /// <summary>Wheel travel, in the page's scroll units, that steps the hotbar one slot: about one notch.</summary>
    internal const float WheelStep = 50f;

    internal const int DefaultBrushRadius = 0;
    internal const int MinimumBrushRadius = 0;
    internal const int MediumBrushRadius = 1;
    internal const int MaximumBrushRadius = 2;

    internal const double CameraFieldOfViewDegrees = 70d;

    /// <summary>Aiming a gun shows this much of the view's width: 70 degrees narrows to 51.</summary>
    internal const float AimedViewScale = 0.68f;
    internal const double CameraNearDistance = 0.05d;
    /// <summary>The camera's least far clip; the far field's extent raises it (<see cref="Terrain.FarField.FarthestMetres"/>).</summary>
    internal const double CameraFarDistance = 1_000d;
    internal const double CameraViewportOrigin = 0d;
    internal const double CameraViewportExtent = 1d;

    /// <summary>The column the player starts on; they stand on its ground, whatever its height.</summary>
    internal static readonly System.Numerics.Vector2 SpawnColumn = new(8.5f, 12.5f);

    internal const double InitialYawDegrees = 0d;
}
