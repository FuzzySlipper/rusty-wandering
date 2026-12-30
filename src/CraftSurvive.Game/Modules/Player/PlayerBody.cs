using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>Surface grip kind read under the player's feet (#11275).</summary>
internal enum FootingKind
{
    Normal = 0,
    Wet = 1,
    Ice = 2,
}

/// <summary>Resolved surface footing under the player's feet with its diagnostic source (#11275).</summary>
internal readonly record struct FootingSample(FootingKind Kind, string Source)
{
    internal static FootingSample Normal { get; } = new(FootingKind.Normal, "dry");

    internal static FootingSample Wet(string source) => new(FootingKind.Wet, source);

    internal static FootingSample Ice(string source) => new(FootingKind.Ice, source);

    /// <summary>Keeps the slipperier surface when multiple cues overlap (Ice &gt; Wet &gt; Normal).</summary>
    internal static FootingSample Stronger(FootingSample a, FootingSample b) => b.Kind > a.Kind ? b : a;

    public override string ToString() => Kind == FootingKind.Normal ? "normal" : $"{Kind.ToString().ToLowerInvariant()}({Source})";
}

/// <summary>Pure product rules mapping underfoot blocks and water cues to <see cref="FootingSample"/> (#11275).</summary>
internal static class PlayerFooting
{
    /// <summary>World voxel coordinates of the surface cell immediately beneath the player's stance-aware feet (#11275).</summary>
    internal static (long X, long Y, long Z) UnderfootCell(Vector3 feet) =>
        ((long)Math.Floor(feet.X), (long)Math.Floor(feet.Y - PlayerConstants.UnderfootProbeDepth), (long)Math.Floor(feet.Z));

    internal static FootingSample FromBlock(BlockId block) => block switch
    {
        BlockId.SlimyRock => FootingSample.Wet("slimy-rock"),
        BlockId.WashedRock => FootingSample.Wet("washed-rock"),
        BlockId.Flowstone => FootingSample.Wet("flowstone"),
        _ => FootingSample.Normal,
    };

    internal static FootingSample FromOverworldWater(bool wet, bool ice, double surfaceTop, double feetY)
    {
        if (ice && feetY >= surfaceTop - PlayerConstants.IceFootingToleranceBelow && feetY <= surfaceTop + PlayerConstants.IceFootingToleranceAbove)
            return FootingSample.Ice("overworld-ice");
        if (wet && !ice && Math.Abs(feetY - surfaceTop) <= PlayerConstants.WetShoreBandMetres)
            return FootingSample.Wet("shore");
        return FootingSample.Normal;
    }

    internal static FootingSample FromWeather(float groundWetness, float frozenPuddleShare, bool sheltered = false)
    {
        if (sheltered) return FootingSample.Normal;
        if (groundWetness >= PlayerConstants.WetWeatherThreshold)
            return frozenPuddleShare >= 0.5f ? FootingSample.Wet("glazed-ground") : FootingSample.Wet("rain-wet");
        return FootingSample.Normal;
    }

    /// <summary>
    /// Combines external walking-world footing cues (#11275): local cave footing, exposed surface weather
    /// (gated by the weather exposure shelter boundary so surface rain does not wet sheltered caves), and
    /// local chemistry ground moisture.
    /// </summary>
    internal static FootingSample FromWalkingExternal(
        FootingSample caveFooting,
        bool inSeparateSpace,
        float groundWetness,
        float frozenPuddleShare,
        bool sheltered,
        float chemistryGroundMoisture)
    {
        FootingSample best = caveFooting;
        if (!inSeparateSpace && best.Kind != FootingKind.Ice)
        {
            best = FootingSample.Stronger(best, FromWeather(groundWetness, frozenPuddleShare, sheltered));
            if (chemistryGroundMoisture >= PlayerConstants.WetChemistryThreshold)
                best = FootingSample.Stronger(best, FootingSample.Wet("chemistry-wet"));
        }
        return best;
    }
}

/// <summary>
/// The player's body as the character controller sees it: its configuration, its stance
/// geometry, and the motion it starts from.
/// </summary>
internal static class PlayerBody
{
    internal static CharacterControllerConfig Configure(CharacterControllerConfig baseline) => baseline with
    {
        Shape = baseline.Shape with
        {
            StandingHeight = PlayerConstants.StandingHeight,
            CrouchedHeight = PlayerConstants.CrouchedHeight,
            Radius = PlayerConstants.CapsuleRadius,
            ContactSkin = PlayerConstants.ContactSkin,
        },
        Ground = baseline.Ground with
        {
            ForwardSpeed = PlayerConstants.GroundSpeed,
            BackwardSpeed = PlayerConstants.GroundSpeed,
            StrafeSpeed = PlayerConstants.GroundSpeed,
            Acceleration = PlayerConstants.GroundAcceleration,
            Braking = PlayerConstants.GroundBraking,
            Friction = PlayerConstants.GroundFriction,
        },
        Air = baseline.Air with
        {
            MaximumSpeed = PlayerConstants.GroundSpeed,
            Acceleration = PlayerConstants.AirAcceleration,
            WishSpeedCap = PlayerConstants.GroundSpeed,
        },
        Vertical = baseline.Vertical with
        {
            Gravity = PlayerConstants.Gravity,
            JumpSpeed = PlayerConstants.JumpSpeed,
            TerminalFallSpeed = PlayerConstants.TerminalFallSpeed,
        },
        Surface = baseline.Surface with
        {
            MaximumSlopeRadians = Angles.ToRadians(PlayerConstants.MaximumSlopeDegrees),
            MaximumStepHeight = PlayerConstants.MaximumStepHeight,
            FloorSnapDistance = PlayerConstants.FloorSnapDistance,
            FloorSnapSpeedLimit = PlayerConstants.FloorSnapSpeedLimit,
        },
        ExternalMotion = baseline.ExternalMotion with { ExternalDecayPerSecond = PlayerConstants.ExternalDecayPerSecond },
    };

    internal static CharacterControllerConfig WithSprintSpeed(CharacterControllerConfig baseline) => baseline with
    {
        Ground = baseline.Ground with
        {
            ForwardSpeed = PlayerConstants.SprintSpeed,
            BackwardSpeed = PlayerConstants.SprintSpeed,
            StrafeSpeed = PlayerConstants.SprintSpeed,
        },
    };

    /// <summary>Modulates ground acceleration, braking, and friction for wet rock or ice (#11275).</summary>
    internal static CharacterControllerConfig WithFooting(CharacterControllerConfig baseline, FootingKind footing) => footing switch
    {
        FootingKind.Ice => baseline with
        {
            Ground = baseline.Ground with
            {
                Acceleration = PlayerConstants.IceGroundAcceleration,
                Braking = PlayerConstants.IceGroundBraking,
                Friction = PlayerConstants.IceGroundFriction,
            },
        },
        FootingKind.Wet => baseline with
        {
            Ground = baseline.Ground with
            {
                Acceleration = PlayerConstants.WetGroundAcceleration,
                Braking = PlayerConstants.WetGroundBraking,
                Friction = PlayerConstants.WetGroundFriction,
            },
        },
        _ => baseline,
    };

    internal static LookConfig Look { get; } = new(
        PlayerConstants.LookRadiansPerInputUnit,
        PlayerConstants.LookRadiansPerInputUnit,
        PlayerConstants.MinimumPitchRadians,
        PlayerConstants.MaximumPitchRadians,
        PlayerConstants.LookMaximumDeltaRadians,
        false,
        true,
        true);

    internal static float Height(CharacterStance stance) => stance == CharacterStance.Crouched
        ? PlayerConstants.CrouchedHeight
        : PlayerConstants.StandingHeight;

    /// <summary>How far the eye sits above the capsule's centre.</summary>
    internal static float EyeOffset(CharacterStance stance)
    {
        float eyeHeight = stance == CharacterStance.Crouched
            ? PlayerConstants.CrouchedEyeHeight
            : PlayerConstants.StandingEyeHeight;
        return eyeHeight - (Height(stance) / 2f);
    }

    /// <summary>A body standing still where it was placed.</summary>
    internal static CharacterMotion AtRest(Vector3 localPosition) => AtRest(localPosition, CharacterStance.Standing);

    /// <summary>A body at rest in <paramref name="stance"/> where it was placed.</summary>
    internal static CharacterMotion AtRest(Vector3 localPosition, CharacterStance stance) => new(
        Vector3.Zero,
        Vector3.Zero,
        false,
        stance,
        0f,
        0f,
        0f,
        false,
        0UL,
        Vector3.Zero,
        Vector3.Zero,
        Quaternion.Identity,
        Vector3.Zero,
        localPosition.Y,
        localPosition.Y,
        0UL,
        0UL);

    /// <summary>The swim movement in a volume about the player's column, from a floor to a top (the swim probe's, and the checks').</summary>
    internal static CharacterMovementRequest Swim(Vector3 floor, Vector3 top) => new()
    {
        Mode = CharacterMovementMode.Swimming,
        VerticalIntent = PlayerConstants.WaterVerticalNeutral,
        Speed = PlayerConstants.WaterSpeed,
        Acceleration = PlayerConstants.WaterAcceleration,
        Drag = PlayerConstants.WaterDrag,
        Minimum = floor - new Vector3(PlayerConstants.WaterExtent, 0f, PlayerConstants.WaterExtent),
        Maximum = top + new Vector3(PlayerConstants.WaterExtent, 0f, PlayerConstants.WaterExtent),
        GravityScale = PlayerConstants.WaterGravityScale,
        Buoyancy = PlayerConstants.WaterBuoyancy,
        ClimbReach = PlayerConstants.NoClimbReach,
    };

    /// <summary>A swim stroking down (#11485): crouch held in the water.</summary>
    internal static CharacterMovementRequest Diving(CharacterMovementRequest swim) =>
        swim with { VerticalIntent = PlayerConstants.WaterVerticalDive, Buoyancy = PlayerConstants.WaterDiveBuoyancy };
}

internal static class Angles
{
    internal static float ToRadians(double degrees) => checked((float)(degrees * Math.PI / 180d));

    internal static double ToDegrees(float radians) => radians * 180d / Math.PI;
}
