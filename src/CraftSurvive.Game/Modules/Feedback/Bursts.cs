using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Feedback;

/// <summary>What a custom burst's particles are drawn with: the soft dust puff, or cubes in the terrain atlas.</summary>
internal enum BurstLook
{
    Puff,
    Chips,
}

/// <summary>
/// One custom particle burst style (used by breath and legacy custom sprites). Gameplay cue bursts use
/// Engine GPU <see cref="ParticleEffects"/> via <see cref="Bursts.DescribeCue"/> (#12436).
/// </summary>
internal sealed record BurstStyle(
    string Label,
    BurstLook Look,
    int Count,
    float LifetimeMinSeconds,
    float LifetimeMaxSeconds,
    Vector3 VelocityMin,
    Vector3 VelocityMax,
    Vector3 Acceleration,
    (float Age, float Size)[] Sizes,
    (float Age, Color Colour)[] Colours,
    bool SizedInWorld = true,
    float SettleRadius = 0f);

/// <summary>
/// The particle bursts the game's cues are seen as, upgraded onto the Engine's GPU <see cref="ParticleEffects"/>
/// (#12436): lit soft dust puffs, bouncing world-colliding debris chips, velocity-stretched water splashes,
/// glancing sparks, and incandescent blast flashes. Open-air blast smoke lives on <c>engine.PowderSmoke</c>
/// (and indoor blast smoke on <c>engine.Smoke</c>) rather than flat screen-sized billboards.
/// </summary>
internal static class Bursts
{
    /// <summary>The soft white puff texture used by breath/drips, authored by authoring/tools/generators/generate-dust-puff.mjs.</summary>
    internal const string PuffContentPath = "textures/dust-puff.png";

    /// <summary>The widest seed an emission admits: the Engine requires it to fit 53 bits.</summary>
    internal const ulong MaximumSeed = (1UL << 53) - 1;

    /// <summary>Separates multiple descriptors emitted for the same cue event.</summary>
    private const ulong LayerSalt = 0xD6E8_FEB8_6659_FD93UL;

    /// <summary>A sprite is used whole, as one frame.</summary>
    private const ushort SingleFrame = 1;

    /// <summary>How a settling chip in legacy custom styles meets the ground.</summary>
    private const float ChipRadius = 0.12f;
    private const float ChipRestitution = 0.25f;
    private const float ChipFriction = 0.55f;
    private const ushort ChipImpacts = 3;
    private const float ChipSleepSpeed = 0.5f;

    /// <summary>Folds an identity into the seed range an emission admits.</summary>
    internal static ulong Seed(ulong identity) => (identity ^ (identity >> 53)) & MaximumSeed;

    // Wandering linear palette tints for Engine GPU ParticleEffects (linear light, matching ParticleEffects.Earth).
    private static readonly Color EarthDust = new(0.42f, 0.33f, 0.23f, 1f);
    private static readonly Color SnowPuff = new(0.86f, 0.90f, 0.95f, 1f);
    private static readonly Color MortarDust = new(0.55f, 0.51f, 0.45f, 1f);
    private static readonly Color WoodSplinter = new(0.36f, 0.20f, 0.09f, 1f);
    private static readonly Color CraterDebris = new(0.28f, 0.18f, 0.11f, 1f);
    private static readonly Color StrikeFlecks = new(0.76f, 0.68f, 0.56f, 1f);
    private static readonly Color DefeatAsh = new(0.46f, 0.46f, 0.49f, 1f);
    private static readonly Color HempFiber = new(0.62f, 0.34f, 0.12f, 1f);

    /// <summary>All cues that produce GPU particle bursts via <see cref="DescribeCue"/>.</summary>
    internal static readonly IReadOnlyList<Cue> BurstCues =
    [
        Cue.Footstep,
        Cue.Land,
        Cue.HardLanding,
        Cue.Splash,
        Cue.Strike,
        Cue.Defeat,
        Cue.FightBite,
        Cue.FightKill,
        Cue.Blast,
        Cue.Place,
        Cue.Break,
        Cue.LineTug,
        Cue.LineSnap,
    ];

    /// <summary>Returns whether <paramref name="cue"/> emits GPU particle bursts.</summary>
    internal static bool HasBurst(Cue cue) => cue is
        Cue.Footstep or Cue.Land or Cue.HardLanding or Cue.Splash
        or Cue.Strike or Cue.Defeat or Cue.FightBite or Cue.FightKill
        or Cue.Blast or Cue.Place or Cue.Break or Cue.LineTug or Cue.LineSnap;

    /// <summary>
    /// Builds the Engine GPU <see cref="ParticleEffects"/> descriptor(s) for <paramref name="cue"/> at
    /// <paramref name="at"/> in the session's local frame, deterministically seeded from <paramref name="identity"/>.
    /// </summary>
    internal static PresentationParticleDescriptor[] DescribeCue(Cue cue, Vector3 at, ulong identity, string? surface = null)
    {
        ulong s0 = Seed(identity);
        ulong s1 = Seed(unchecked(identity ^ LayerSalt));
        ulong s2 = Seed(unchecked(identity ^ (LayerSalt * 2UL)));
        ulong s3 = Seed(unchecked(identity ^ (LayerSalt * 3UL)));
        Color footColour = surface switch
        {
            "snow" or "ice" => SnowPuff,
            "stone" or "gravel" => MortarDust,
            _ => EarthDust,
        };

        return cue switch
        {
            // Subtle footfall dust kick-up that rides the wind.
            Cue.Footstep =>
            [
                ParticleEffects.Footfall(at, s0, size: 0.18f, colour: footColour) with
                {
                    SignalId = "craftsurvive.footstep",
                    BurstCount = 4u,
                    MaxParticles = 4u,
                },
            ],

            // Normal landing: lit soft footfall ring.
            Cue.Land =>
            [
                ParticleEffects.Footfall(at, s0, size: 0.36f, colour: footColour) with
                {
                    SignalId = "craftsurvive.land",
                    BurstCount = 12u,
                    MaxParticles = 12u,
                },
            ],

            // Hard landing: wider dust plume plus pebbles that bounce on the ground.
            Cue.HardLanding =>
            [
                ParticleEffects.Footfall(at, s0, size: 0.62f, colour: footColour) with
                {
                    SignalId = "craftsurvive.land.hard",
                    BurstCount = 24u,
                    MaxParticles = 24u,
                },
                ParticleEffects.Chips(at, Vector3.UnitY, s1, size: 0.028f, count: 14u, colour: footColour) with
                {
                    SignalId = "craftsurvive.land.pebbles",
                },
            ],

            // Water splash: velocity-stretched lit water drops that burst when they fall back.
            Cue.Splash =>
            [
                ParticleEffects.Splash(at, s0, size: 0.55f, count: 180u) with
                {
                    SignalId = "craftsurvive.splash",
                },
            ],

            // Blow landing on a creature or person: impact dust + brief glancing sparks.
            Cue.Strike or Cue.FightBite =>
            [
                ParticleEffects.Impact(at, Vector3.UnitY, s0, size: 0.32f, colour: StrikeFlecks) with
                {
                    SignalId = "craftsurvive.strike.impact",
                    BurstCount = 18u,
                    MaxParticles = 18u,
                },
                ParticleEffects.Sparks(at, Vector3.UnitY, s1, count: 16u, speed: 4.5f) with
                {
                    SignalId = "craftsurvive.strike.sparks",
                    LifetimeMinSeconds = 0.18f,
                    LifetimeMaxSeconds = 0.55f,
                },
            ],

            // Creature or foe defeated: rising ash/dust cloud + falling grit chips.
            Cue.Defeat or Cue.FightKill =>
            [
                ParticleEffects.Impact(at, Vector3.UnitY, s0, size: 0.72f, colour: DefeatAsh) with
                {
                    SignalId = "craftsurvive.defeat",
                    BurstCount = 26u,
                    MaxParticles = 26u,
                    Acceleration = new Vector3(0f, 0.35f, 0f),
                },
                ParticleEffects.Chips(at, Vector3.UnitY, s1, size: 0.032f, count: 16u, colour: DefeatAsh) with
                {
                    SignalId = "craftsurvive.defeat.chips",
                },
            ],

            // Blasting charge detonation: incandescent flash, hot sparks, crater dust, and bouncing debris chips.
            // The lingering billowing cloud itself is emitted on engine.PowderSmoke (or indoor engine.Smoke) (#12436).
            Cue.Blast =>
            [
                ParticleEffects.MuzzleFlash(at, Vector3.UnitY, s0, size: 1.4f) with
                {
                    SignalId = "craftsurvive.blast.flash",
                },
                ParticleEffects.Sparks(at, Vector3.UnitY, s1, count: 80u, speed: 10f) with
                {
                    SignalId = "craftsurvive.blast.sparks",
                },
                ParticleEffects.Impact(at, Vector3.UnitY, s2, size: 1.15f, colour: EarthDust) with
                {
                    SignalId = "craftsurvive.blast.dust",
                },
                DescribeBlastChips(at, s3),
            ],

            // Block or piece set down: soft mortar/earth puff from its seams.
            Cue.Place =>
            [
                ParticleEffects.Footfall(at, s0, size: 0.30f, colour: MortarDust) with
                {
                    SignalId = "craftsurvive.place",
                    BurstCount = 10u,
                    MaxParticles = 10u,
                },
            ],

            // Built piece or voxel broken: tumbling world-colliding splinters + dust.
            Cue.Break =>
            [
                ParticleEffects.Chips(at, Vector3.UnitY, s0, size: 0.045f, count: 26u, colour: WoodSplinter) with
                {
                    SignalId = "craftsurvive.break.splinters",
                },
                ParticleEffects.Impact(at, Vector3.UnitY, s1, size: 0.38f, colour: EarthDust) with
                {
                    SignalId = "craftsurvive.break.dust",
                    BurstCount = 16u,
                    MaxParticles = 16u,
                },
            ],

            // Fade-ribbon gnawing the guideline: amber sparks and frayed hemp bits (#10173).
            Cue.LineTug =>
            [
                ParticleEffects.Sparks(at, Vector3.UnitY, s0, count: 22u, speed: 3.5f) with
                {
                    SignalId = "craftsurvive.line.fray.sparks",
                },
                ParticleEffects.Chips(at, Vector3.UnitY, s1, size: 0.022f, count: 12u, colour: HempFiber) with
                {
                    SignalId = "craftsurvive.line.fray.fibers",
                },
            ],

            // Severed guideline snapping in two: wider burst of sparks and broken rope fibers (#10173).
            Cue.LineSnap =>
            [
                ParticleEffects.Sparks(at, Vector3.UnitY, s0, count: 48u, speed: 5.5f) with
                {
                    SignalId = "craftsurvive.line.snap.sparks",
                },
                ParticleEffects.Chips(at, Vector3.UnitY, s1, size: 0.030f, count: 28u, colour: HempFiber) with
                {
                    SignalId = "craftsurvive.line.snap.fibers",
                },
            ],

            _ => [],
        };
    }

    private static PresentationParticleDescriptor DescribeBlastChips(Vector3 at, ulong seed)
    {
        PresentationParticleDescriptor chips = ParticleEffects.Chips(at, Vector3.UnitY, seed, size: 0.06f, count: 48u, colour: CraterDebris);
        return chips with
        {
            SignalId = "craftsurvive.blast.debris",
            Motion = chips.Motion with
            {
                ConeDegrees = 68f,
                ConeSpeedMin = 3.0f,
                ConeSpeedMax = 10.5f,
            },
        };
    }

    /// <summary>One custom burst of a style at a place, drawn with the given sprite, from a seed (used by cold/wildlife breath).</summary>
    internal static PresentationParticleDescriptor Describe(BurstStyle style, Vector3 at, RenderResourceReference sprite, ulong seed)
    {
        bool chips = style.Look == BurstLook.Chips;
        PresentationParticleDescriptor descriptor = new()
        {
            SignalId = style.Label,
            Visible = true,
            Anchor = new PresentationAnchor { Kind = PresentationAnchorKind.World, Position = at },
            Sprite = sprite,
            SpriteFrameCount = SingleFrame,
            Visual = chips ? PresentationParticleVisual.Cube : PresentationParticleVisual.Billboard,
            SizeMode = style.SizedInWorld ? PresentationParticleSizeMode.World : PresentationParticleSizeMode.Screen,
            BurstCount = (uint)style.Count,
            RatePerSecond = 0f,
            MaxParticles = (uint)style.Count,
            LifetimeMinSeconds = style.LifetimeMinSeconds,
            LifetimeMaxSeconds = style.LifetimeMaxSeconds,
            VelocityMin = style.VelocityMin,
            VelocityMax = style.VelocityMax,
            Acceleration = style.Acceleration,
            SizeCurve = style.Sizes.Select(key => new PresentationParticleScalarKey { Age = key.Age, Value = key.Size }).ToArray(),
            // Styles are authored sRGB; particle colour keys are linear (#9844).
            ColorCurve = style.Colours.Select(key => new PresentationParticleColorKey { Age = key.Age, Color = key.Colour.Linear() }).ToArray(),
            Seed = Seed(seed),
            HasCollision = chips && style.SettleRadius > 0f,
        };
        if (!descriptor.HasCollision)
        {
            return descriptor;
        }

        Vector3 reach = new(style.SettleRadius);
        return descriptor with
        {
            Collision = new PresentationParticleCollision
            {
                Radius = ChipRadius,
                Restitution = ChipRestitution,
                Friction = ChipFriction,
                MaximumImpacts = ChipImpacts,
                SleepSpeed = ChipSleepSpeed,
                LimitBehavior = PresentationParticleCollisionLimitBehavior.Sleep,
            },
            CollisionVolumes = new PresentationParticleCollisionVolume[]
            {
                new()
                {
                    Kind = PresentationParticleCollisionVolumeKind.Aabb,
                    Minimum = at - reach,
                    Maximum = at + reach,
                },
            },
        };
    }
}
