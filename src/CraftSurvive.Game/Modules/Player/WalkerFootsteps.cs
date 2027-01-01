using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Feedback;
using RustyWorlds.Footwork;
using RustyWorlds.Moving;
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

/// <summary>
/// Live player footstep &amp; body-sound feedback path pairing <see cref="PlayerFootfalls"/> (jump/land/splash/grip)
/// with <see cref="WalkerFootsteps"/> (<see cref="Footsteps"/> surface-aware cadence, loudness, and carry distance)
/// under strict <see cref="OnFoot"/> deliberate-movement gating with zero duplicate cues and zero per-step allocations (#13421).
/// </summary>
internal sealed class PlayerFootstepFeedback
{
    private const float DeliberateTravelEpsilon = 1e-5f;
    private const float ReanchorDistanceSq = 0.01f;

    private static readonly (BodySound Sound, Cue Cue)[] NonFootstepBodyCues =
    [
        (BodySound.Jump, Cue.Jump),
        (BodySound.Splash, Cue.Splash),
        (BodySound.Grip, Cue.Grip),
    ];

    private readonly PlayerFootfalls bodySounds = new();
    private readonly WalkerFootsteps walker;
    private readonly Footfall[] scratch = new Footfall[4];

    internal PlayerFootstepFeedback(
        Func<Vector3, FootstepKind, SurfaceTag>? surfaceAt = null,
        Stride? walkStride = null,
        StepsTuning? stepsTuning = null,
        Stride? runStride = null,
        FootstepTuning? footstepTuning = null)
    {
        walker = new WalkerFootsteps(surfaceAt, walkStride, stepsTuning, runStride, footstepTuning);
    }

    internal WalkerFootsteps Walker => walker;
    internal Footfall? LastFootfall => walker.LastFootfall;
    internal int TotalFootfalls => walker.TotalFootfalls;

    /// <summary>Resets stride &amp; anchors foot tracking cleanly at <paramref name="localFeet"/> (spawn, teleport, restart).</summary>
    internal void Appear(Vector3 localFeet, float facingYawRadians)
    {
        bodySounds.Reset();
        walker.Appear(localFeet, facingYawRadians);
    }

    /// <summary>Shifts foot tracking across a world-origin rebase without emitting phantom footfalls.</summary>
    internal void MoveOrigin(Vector3 delta) => walker.MoveOrigin(delta);

    /// <summary>
    /// Evaluates one fixed controller step through <see cref="WalkerFootsteps"/> (<see cref="Footsteps"/>) and
    /// <see cref="PlayerFootfalls"/>, raising at most one surface-classified <see cref="Cue.Footstep"/> or
    /// <see cref="Cue.Land"/>/<see cref="Cue.HardLanding"/> onto <paramref name="cues"/> while preserving
    /// <see cref="OnFoot"/> deliberate-movement gating (zero footfalls when blocked, shoved, knocked back, or carried).
    /// </summary>
    internal BodySound HearStep(
        in BodyStep bodyStep,
        in MoveStep moveStep,
        float facingYawRadians,
        float deltaSeconds,
        bool aboard,
        bool crouched,
        float encumbrance,
        Cues cues,
        out Footfall? emittedFootfall)
    {
        emittedFootfall = null;

        // PlayerFootfalls handles jump, landing, splash, and climb grip; DeliberateSteps: 0 prevents duplicate Cue.Footstep.
        BodySound heard = bodySounds.Hear(bodyStep with { DeliberateSteps = 0 });
        Vector3 feet = moveStep.Feet;
        float dt = float.IsFinite(deltaSeconds) && deltaSeconds > 0f ? deltaSeconds : 0f;
        float clampedEncumbrance = float.IsFinite(encumbrance) ? Math.Clamp(encumbrance, 0f, 1f) : 0f;
        bool landed = heard.HasFlag(BodySound.Land) || heard.HasFlag(BodySound.HardLanding);

        if (landed)
        {
            FootstepPosture landPosture = new()
            {
                Crouched = crouched,
                Encumbrance = clampedEncumbrance,
                MoveSpeed = dt > 0f ? moveStep.Travelled / dt : 0f,
            };
            Footfall landFall = walker.Land(feet, bodyStep.FallSpeedBefore, landPosture);
            walker.Appear(feet, facingYawRadians);
            emittedFootfall = landFall;
            Cue landCue = heard.HasFlag(BodySound.HardLanding) ? Cue.HardLanding : Cue.Land;
            cues.RaiseAt(landCue, landFall.At, volumeScale: landFall.Loudness, surface: landFall.Surface.Name);
        }
        else
        {
            bool groundedWalk = bodyStep.Grounded
                && bodyStep.GroundedBefore
                && bodyStep.Immersion < PlayerFootfalls.SplashImmersion
                && !aboard
                && !bodyStep.Held
                && !moveStep.SteppedAside;

            if (groundedWalk && moveStep.Travelled > DeliberateTravelEpsilon && dt > 0f)
            {
                FootstepPosture walkPosture = new()
                {
                    Crouched = crouched,
                    Encumbrance = clampedEncumbrance,
                    MoveSpeed = moveStep.Travelled / dt,
                };
                int written = walker.Step(feet, facingYawRadians, dt, walkPosture, scratch);
                if (written > 0)
                {
                    Footfall stepFall = scratch[written - 1];
                    emittedFootfall = stepFall;
                    heard |= BodySound.Footstep;
                    cues.RaiseAt(Cue.Footstep, stepFall.At, volumeScale: stepFall.Loudness, surface: stepFall.Surface.Name);
                }
            }
            else if (!groundedWalk
                || moveStep.Shoved > DeliberateTravelEpsilon
                || moveStep.Carried > DeliberateTravelEpsilon
                || Vector3.DistanceSquared(feet, walker.Steps.Feet) > ReanchorDistanceSq)
            {
                // Re-anchor cleanly on airborne/swim/climb/shove/knockback/platform-carry so non-deliberate displacement never earns footsteps.
                walker.Appear(feet, facingYawRadians);
            }
        }

        for (int i = 0; i < NonFootstepBodyCues.Length; i++)
        {
            (BodySound sound, Cue cue) = NonFootstepBodyCues[i];
            if (heard.HasFlag(sound))
                cues.RaiseAt(cue, feet);
        }

        return heard;
    }
}
