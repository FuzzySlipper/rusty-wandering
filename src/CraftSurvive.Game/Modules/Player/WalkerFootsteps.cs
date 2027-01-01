using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using RustyWorlds.Footwork;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Player;

/// <summary>
/// Shared <see cref="RustyWorlds.Footwork.Steps"/> + <see cref="RustyWorlds.Footwork.Footsteps"/> tracker for
/// player and NPC walkers: derives surface-aware <see cref="Footfall"/> cadence, loudness, and hearing carry distance
/// with zero heap allocations on the hot path (#13421).
/// </summary>
internal sealed class WalkerFootsteps
{
    internal static readonly SurfaceTag Stone = new("stone", Loudness: 1.15f, CarriesScale: 1.15f);
    internal static readonly SurfaceTag Wood = new("wood", Loudness: 1.10f, CarriesScale: 1.10f);
    internal static readonly SurfaceTag Gravel = new("gravel", Loudness: 1.05f, CarriesScale: 1.05f);
    internal static readonly SurfaceTag Grass = new("grass", Loudness: 0.72f, CarriesScale: 0.75f);
    internal static readonly SurfaceTag Dirt = new("dirt", Loudness: 0.85f, CarriesScale: 0.85f);
    internal static readonly SurfaceTag Snow = new("snow", Loudness: 0.65f, CarriesScale: 0.70f);
    internal static readonly SurfaceTag Mud = new("mud", Loudness: 0.90f, CarriesScale: 0.85f);
    internal static readonly SurfaceTag Ice = new("ice", Loudness: 1.20f, CarriesScale: 1.15f);
    internal static readonly SurfaceTag Water = new("water", Loudness: 1.30f, CarriesScale: 1.25f);

    private readonly Steps steps;
    private readonly Footsteps footsteps;
    private bool initialized;

    internal WalkerFootsteps(
        Func<Vector3, FootstepKind, SurfaceTag>? surfaceAt = null,
        Stride? walkStride = null,
        StepsTuning? stepsTuning = null,
        Stride? runStride = null,
        FootstepTuning? footstepTuning = null)
    {
        steps = new Steps(walkStride ?? Stride.Usual, stepsTuning ?? new StepsTuning(), runStride);
        footsteps = new Footsteps(surfaceAt, footstepTuning);
    }

    internal Steps Steps => steps;
    internal Footsteps Footsteps => footsteps;
    internal int TotalFootfalls { get; private set; }
    internal Footfall? LastFootfall { get; private set; }

    /// <summary>Maps underfoot block &amp; footing cues to a <see cref="SurfaceTag"/> for <see cref="Footsteps"/>.</summary>
    internal static SurfaceTag ClassifySurface(BlockId block, FootingKind footing, bool inWater = false, bool snowy = false)
    {
        if (footing == FootingKind.Ice) return Ice;
        if (inWater || block == BlockId.Water) return Water;
        if (snowy || block == BlockId.Snow) return Snow;
        if (block == BlockId.CaveMud) return Mud;
        if (footing == FootingKind.Wet && block is BlockId.Dirt or BlockId.Grass or BlockId.DryGrass or BlockId.Sand or BlockId.TrodEarth or BlockId.CaveSilt or BlockId.BurntGround or BlockId.SproutingGround)
            return Mud;

        return block switch
        {
            BlockId.Paving or BlockId.Stone or BlockId.Cobblestone or BlockId.Brick or BlockId.Bedrock
                or BlockId.WashedRock or BlockId.PatinatedRock or BlockId.Flowstone or BlockId.Rubble
                or BlockId.MossyRock or BlockId.SlimyRock or BlockId.Moonmilk or BlockId.CaveLimestone
                or BlockId.BeddedSandstone or BlockId.BeddedLimestone => Stone,
            BlockId.Log or BlockId.Planks or BlockId.TreeCore => Wood,
            BlockId.Gravel => Gravel,
            BlockId.Grass or BlockId.DryGrass or BlockId.SproutingGround => Grass,
            BlockId.Dirt or BlockId.Sand or BlockId.TrodEarth or BlockId.CaveSilt or BlockId.BurntGround => Dirt,
            _ => SurfaceTag.Default,
        };
    }

    /// <summary>Places the walker cleanly without emitting phantom footfalls (spawn, teleport, fast-travel).</summary>
    internal void Appear(Vector3 feetPosition, float facingYawRadians)
    {
        steps.Appear(feetPosition, facingYawRadians);
        footsteps.Reset(steps);
        initialized = true;
    }

    /// <summary>Shifts foot tracking across a world-origin rebase without emitting phantom footfalls.</summary>
    internal void MoveOrigin(Vector3 delta)
    {
        if (!initialized) return;
        steps.MoveOrigin(delta);
        footsteps.Reset(steps);
    }

    /// <summary>Advances stride planting and surface-aware footfall detection with zero allocations.</summary>
    internal int Step(
        Vector3 feetPosition,
        float facingYawRadians,
        float deltaSeconds,
        in FootstepPosture posture,
        Span<Footfall> into,
        float? toGo = null)
    {
        if (!initialized)
        {
            Appear(feetPosition, facingYawRadians);
            return 0;
        }

        float dt = float.IsFinite(deltaSeconds) && deltaSeconds > 0f ? deltaSeconds : 0f;
        steps.Step(feetPosition, facingYawRadians, dt, toGo);
        int written = footsteps.Update(steps, dt, posture, into);
        if (written > 0)
        {
            TotalFootfalls += written;
            LastFootfall = into[written - 1];
        }

        return written;
    }

    /// <summary>Records a surface-aware landing impact <see cref="Footfall"/> scaled by speed, crouch, and encumbrance.</summary>
    internal Footfall Land(Vector3 feetPosition, float impactSpeed, in FootstepPosture posture)
    {
        Footfall fall = footsteps.Land(feetPosition, impactSpeed, posture);
        TotalFootfalls++;
        LastFootfall = fall;
        return fall;
    }
}
