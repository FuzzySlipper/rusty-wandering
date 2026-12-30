using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Combat;

/// <summary>Physical impact surface category driving ballistic penetration and GPU particle response (#12145).</summary>
internal enum BallImpactMaterial
{
    Wood = 0,
    Glass = 1,
    Earth = 2,
    Masonry = 3,
    Iron = 4,
    Water = 5,
    Flesh = 6,
}

/// <summary>Resolved material properties of one struck block or surface for ballistic penetration and chips.</summary>
internal readonly record struct BallSurfaceSpec(
    BallImpactMaterial Material,
    Color ChipColor,
    float PenetrationCost,
    bool CanChip,
    float ChipEditStrength);

/// <summary>One resolved ballistic contact reported by <see cref="BallisticsModule"/> to <see cref="BallEffects"/>.</summary>
internal readonly record struct BallImpact(
    Vector3 LocalAt,
    Vector3 Normal,
    Vector3 Way,
    BallImpactMaterial Material,
    Color ChipColor,
    float Force,
    float ExitDistance,
    int RemovedVoxels);

/// <summary>
/// GPU particle visual response for flying musket balls and pellets: glowing velocity-stretched flight glints
/// converging from the muzzle without overshooting cover, plus material-aware dust clouds, splinters, sparks,
/// splashes, and far-face exit bursts (#12145, ported from worlds-chaos BallEffects).
/// </summary>
internal sealed class BallEffects(IEngineContext engine)
{
    private const float MinStreakLengthMetres = 0.15f;
    private const float MaxStreakLengthMetres = 9.0f;
    private const float StreakLifetimeSeconds = 0.042f;
    private const float StreakStretchSeconds = 0.0075f;
    private const float SurfaceOffsetMetres = 0.035f;

    private static readonly PresentationParticleColorKey[] GlintColorCurve =
    [
        new(0f, new Color(9f, 6f, 3f, 0.95f)),
        new(0.45f, new Color(5f, 3.1f, 1.4f, 0.60f)),
        new(1f, new Color(1f, 0.62f, 0.29f, 0f)),
    ];

    private ulong seed = 0x4241_4C4C_5331UL;

    internal int GlintsEmitted { get; private set; }
    internal int ImpactsEmitted { get; private set; }

    internal static BallSurfaceSpec ClassifyBlock(BlockId block) => block switch
    {
        BlockId.Glass or BlockId.Lamp => new(
            BallImpactMaterial.Glass,
            new Color(0.72f, 0.88f, 0.96f, 0.85f),
            PenetrationCost: 0.45f,
            CanChip: true,
            ChipEditStrength: TerrainEditStrength.SoftTool),

        BlockId.Planks or BlockId.Log or BlockId.TreeCore => new(
            BallImpactMaterial.Wood,
            new Color(0.62f, 0.41f, 0.21f, 1f),
            PenetrationCost: 1.55f,
            CanChip: true,
            ChipEditStrength: TerrainEditStrength.TimberTool),

        BlockId.Water => new(
            BallImpactMaterial.Water,
            new Color(0.48f, 0.68f, 0.82f, 0.7f),
            PenetrationCost: 100f,
            CanChip: false,
            ChipEditStrength: 0f),

        BlockId.Grass or BlockId.Dirt or BlockId.Sand or BlockId.Gravel or BlockId.Snow
            or BlockId.DryGrass or BlockId.BurntGround or BlockId.SproutingGround or BlockId.CaveMud or BlockId.CaveSilt
            or BlockId.TrodEarth => new(
            BallImpactMaterial.Earth,
            new Color(0.49f, 0.39f, 0.27f, 1f),
            PenetrationCost: 4.0f,
            CanChip: false,
            ChipEditStrength: 0f),

        _ => new(
            BallImpactMaterial.Masonry,
            new Color(0.56f, 0.54f, 0.50f, 1f),
            PenetrationCost: 100f,
            CanChip: false,
            ChipEditStrength: 0f),
    };

    /// <summary>Emits a short incandescent glint streak along the travelled segment without overshooting cover.</summary>
    internal void EmitGlint(Vector3 startLocal, Vector3 endLocal, Vector3 way, float totalFlown)
    {
        Vector3 segment = endLocal - startLocal;
        float distance = segment.Length();
        if (distance < MinStreakLengthMetres || Vector3.Dot(segment, way) <= 0f)
            return;

        float length = MathF.Min(distance, MaxStreakLengthMetres);
        Vector3 direction = segment / distance;
        float speed = length / StreakLifetimeSeconds;
        float width = Math.Clamp(0.007f + (totalFlown * 0.00085f), 0.010f, 0.041f);

        PresentationParticleDescriptor spark = ParticleEffects.MuzzleSparks(startLocal, direction, NextSeed(), 0.10f, 1u);
        TryEmit(spark with
        {
            SignalId = "powder.glint",
            LifetimeMinSeconds = StreakLifetimeSeconds,
            LifetimeMaxSeconds = StreakLifetimeSeconds,
            Acceleration = default,
            HasCollision = false,
            MeetsWorld = false,
            Collision = default,
            ColorCurve = GlintColorCurve,
            SizeCurve = new PresentationParticleScalarKey[]
            {
                new(0f, width),
                new(0.55f, width * 0.75f),
                new(1f, 0f),
            },
            Motion = new()
            {
                ConeDirection = direction,
                ConeSpeedMin = speed,
                ConeSpeedMax = speed,
                Facing = PresentationParticleFacing.Velocity,
                StretchSeconds = StreakStretchSeconds,
            },
        });
        GlintsEmitted++;
    }

    /// <summary>Emits material-aware impact dust, splinters/chips, sparks/splashes, and an exit burst on penetration.</summary>
    internal void EmitImpact(in BallImpact hit)
    {
        ImpactsEmitted++;
        float weight = MathF.Sqrt(Math.Clamp(hit.Force, 0.15f, 2.5f));

        if (hit.Material == BallImpactMaterial.Water)
        {
            TryEmit(ParticleEffects.Splash(hit.LocalAt, NextSeed(), 0.38f * weight, 40u));
            return;
        }

        Vector3 normal = hit.Normal.LengthSquared() > 0.25f ? Vector3.Normalize(hit.Normal) : -hit.Way;
        Vector3 front = hit.LocalAt + (normal * SurfaceOffsetMetres);
        bool timber = hit.Material == BallImpactMaterial.Wood;
        bool hard = hit.Material is BallImpactMaterial.Masonry or BallImpactMaterial.Iron;

        if (hard)
        {
            Vector3 reflection = Vector3.Reflect(hit.Way, normal);
            uint sparkCount = hit.Material == BallImpactMaterial.Iron ? 22u : 9u;
            TryEmit(ParticleEffects.Sparks(front, reflection, NextSeed(), sparkCount, 7.0f * weight));
        }

        Color dust = hit.Material switch
        {
            BallImpactMaterial.Wood => new Color(0.68f, 0.39f, 0.16f, 0.76f),
            BallImpactMaterial.Glass => new Color(0.66f, 0.82f, 0.93f, 0.36f),
            BallImpactMaterial.Flesh => new Color(0.52f, 0.14f, 0.12f, 0.65f),
            _ => hit.ChipColor,
        };

        EmitBurst(front, normal, weight, timber, hard, dust, hit.ChipColor);
        if (hit.ExitDistance > 0f)
        {
            Vector3 exitPos = hit.LocalAt + (hit.Way * (hit.ExitDistance + SurfaceOffsetMetres));
            EmitBurst(exitPos, hit.Way, weight * 1.14f, timber, hard: false, dust, hit.ChipColor);
        }
    }

    private void EmitBurst(Vector3 start, Vector3 direction, float size, bool timber, bool hard, Color dust, Color chipColor)
    {
        float cloudWidth = (hard ? 0.125f : 0.19f) * size;
        PresentationParticleDescriptor cloud = ParticleEffects.Impact(start, direction, NextSeed(), cloudWidth, dust);
        TryEmit(cloud with
        {
            SignalId = "powder.impact",
            BurstCount = 14u,
            MaxParticles = 14u,
            LifetimeMinSeconds = 0.19f,
            LifetimeMaxSeconds = 0.62f,
            Motion = cloud.Motion with { ConeDegrees = 54f, ConeSpeedMin = size, ConeSpeedMax = size * 5.6f },
        });

        uint chipCount = timber ? 28u : hard ? 10u : 18u;
        float chipSize = (timber ? 0.036f : 0.022f) * size;
        PresentationParticleDescriptor chips = ParticleEffects.Chips(start, direction, NextSeed(), chipSize, chipCount, chipColor);
        TryEmit(chips with
        {
            SignalId = "powder.chips",
            LifetimeMinSeconds = 0.35f,
            LifetimeMaxSeconds = 1.10f,
            Motion = chips.Motion with { ConeDegrees = 62f, ConeSpeedMin = 1.8f * size, ConeSpeedMax = 9.5f * size },
        });
    }

    private void TryEmit(PresentationParticleDescriptor descriptor)
    {
        try
        {
            engine.Presentation.EmitParticles(descriptor);
        }
        catch (EngineCallException)
        {
            // Keep simulation running cleanly if the renderer particle budget is saturated.
        }
    }

    private ulong NextSeed() => Bursts.Seed(unchecked(++seed * 0x9E37_79B9_7F4A_7C15UL));
}
