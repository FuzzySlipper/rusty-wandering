using CraftSurvive.Game.Modules.Rpg;
using RustyWorlds.Moving;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// Wandering's <see cref="ISwimRules"/> adapter for <see cref="InWater"/> (#13244): supplies character-driven
/// stroke strength in a full river current (<see cref="CharacterRules.SwimStroke"/>) and optional dynamic swim
/// ability / speed overrides without allocating per step.
/// </summary>
internal sealed class WanderingSwimRules : ISwimRules
{
    private readonly Func<CharacterAttributes> attributes;
    private readonly Func<bool>? canSwim;
    private readonly Func<float>? swimSpeed;

    internal WanderingSwimRules(
        Func<CharacterAttributes> attributes,
        Func<bool>? canSwim = null,
        Func<float>? swimSpeed = null)
    {
        this.attributes = attributes ?? throw new ArgumentNullException(nameof(attributes));
        this.canSwim = canSwim;
        this.swimSpeed = swimSpeed;
    }

    public bool CanSwim(in WaterFact water) => canSwim?.Invoke() ?? true;

    public float? StrokeInCurrent(in WaterFact water) => (float)CharacterRules.SwimStroke(attributes());

    public float? SwimSpeed(in WaterFact water) => swimSpeed?.Invoke();
}

/// <summary>
/// Product swimming, buoyancy, river-current ramp/recovery, and airway-boundary tuning shared between
/// live <see cref="PlayerController"/> and headless checks over <see cref="InWater"/> (#13244).
/// </summary>
internal static class PlayerSwimming
{
    /// <summary>Calm water depth above which walking on foot becomes floating and swimming (chest deep, m).</summary>
    internal const float WadeDepth = 1.2f;

    /// <summary>Water slower than this (m/s) counts as still water.</summary>
    internal const float StillWaterSpeed = 0.05f;

    /// <summary>Grace period after entering moving water before the current ramps to full force (s).</summary>
    internal const float CurrentGraceSeconds = 1.0f;

    /// <summary>Share of the current bearing on a swimmer during <see cref="CurrentGraceSeconds"/> (0 to 1).</summary>
    internal const float CurrentGraceShare = 0.2f;

    /// <summary>Seconds after grace over which current pull ramps smoothly to full force (s).</summary>
    internal const float CurrentRampSeconds = 2.5f;

    /// <summary>How many times faster current exposure drains outside moving water than it builds inside it.</summary>
    internal const float CurrentRecoverRate = 2f;

    /// <summary>Feet this far above calm water surface count as above the water (bridges/ledges, m).</summary>
    internal const float MaxAboveSurface = 4f;

    /// <summary>Mouth/airway offset below capsule top, independent of eye height (m).</summary>
    internal const float AirwayBelowTop = 0.22f;

    /// <summary>Two-sided hysteresis band around live water surface preventing airway flicker (m).</summary>
    internal const float AirwaySlack = 0.06f;

    /// <summary>Minimum depth below calm water surface to count as wading (m).</summary>
    internal const float WadingMargin = 0.01f;

    /// <summary>Wandering's tuned <see cref="SwimTuning"/> matching its swimming speed, buoyancy, diving, and current ramp.</summary>
    internal static SwimTuning Tuning { get; } = new()
    {
        WadeDepth = WadeDepth,
        Speed = PlayerConstants.WaterSpeed,
        StrokeInCurrent = null,
        Acceleration = PlayerConstants.WaterAcceleration,
        Drag = PlayerConstants.WaterDrag,
        GravityScale = PlayerConstants.WaterGravityScale,
        Buoyancy = PlayerConstants.WaterBuoyancy,
        DiveBuoyancy = PlayerConstants.WaterDiveBuoyancy,
        RiseBuoyancy = null,
        CurrentGraceSeconds = CurrentGraceSeconds,
        CurrentGraceShare = CurrentGraceShare,
        CurrentRampSeconds = CurrentRampSeconds,
        CurrentRecoverRate = CurrentRecoverRate,
        StillWaterSpeed = StillWaterSpeed,
        MaxAboveSurface = MaxAboveSurface,
        AirwayBelowTop = AirwayBelowTop,
        AirwaySlack = AirwaySlack,
        WadingMargin = WadingMargin,
    };

    /// <summary>Creates an <see cref="InWater"/> configured with Wandering's swimming tuning and character stroke rules.</summary>
    internal static InWater Create(
        Func<CharacterAttributes> attributes,
        Func<bool>? canSwim = null,
        Func<float>? swimSpeed = null) =>
        new(Tuning, new WanderingSwimRules(attributes, canSwim, swimSpeed));

    /// <summary>Share of a river current bearing on a swimmer after <paramref name="exposureSeconds"/> in moving water.</summary>
    internal static float CurrentShareAt(float exposureSeconds) => InWater.ShareAt(exposureSeconds, Tuning);
}
