using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;
using RustyChemistry.Casting;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Chemistry;

/// <summary>
/// Still-air fire spread pace (#12405): Engine <see cref="FireMatters"/> defaults burn slowly in still air and race with wind;
/// <see cref="Wandering"/> lowers <c>Skin</c> and raises <c>Creeps</c> to keep Wandering's livelier meadow &amp; timber pace.
/// </summary>
internal enum FirePace
{
    Default,
    Wandering,
}

/// <summary>
/// Wandering's <see cref="FireMatter"/> table for <c>engine.Fire</c> (#12405): dry grass, living green grass, standing tree
/// trunks (<see cref="BlockId.TreeCore"/>), timber structures (<see cref="BlockId.Log"/>, <see cref="BlockId.Planks"/>),
/// and glass windows (<see cref="BlockId.Glass"/>). Burnt ground, stone, soil, snow and water have no matter and never burn.
/// </summary>
internal static class WorldFireMatters
{
    /// <summary>
    /// Synthetic material slot used inside <c>engine.Fire</c> for half-burnt charred timber (above <see cref="TerrainConstants.MaximumMaterial"/>,
    /// never written as a terrain <see cref="BlockId"/>). Keeps charred timber distinct from non-flammable <see cref="BlockId.BurntGround"/>.
    /// </summary>
    internal const uint CharredTimberSlot = 4096;

    // Default-pace living green grass: damper and slower to catch than dry grass, leaves BurntGround.
    private const float DefaultGreenGrassSkin = 350f;
    private const float DefaultGreenGrassSustains = 0.85f;
    private const float DefaultGreenGrassCreeps = 0.03f;
    private const float DefaultGreenGrassHolds = 1.4f;

    // Sparse damp young shoots on regrowing burn scars (#10400): harder to ignite and weaker than full meadow,
    // below self-sustaining spread so a sprouting scar slows wildfires while still scorching back to BurntGround
    // under direct flame or a strong fire front.
    private const float SproutingPowerShare = 0.45f;
    private const float SproutingSeconds = 6f;
    private const float DefaultSproutingSkin = 520f;
    private const float DefaultSproutingSustains = 0.55f;
    private const float DefaultSproutingCreeps = 0.01f;
    private const float DefaultSproutingHolds = 1.6f;

    // Wandering-tuned still-air grass pace: lower Skin and higher Creeps so still-air meadow fires stay lively while wind still dominates.
    private const float WanderingDryGrassSkin = 55f;
    private const float WanderingDryGrassSeconds = 11f;
    private const float WanderingDryGrassCreeps = 0.28f;

    private const float WanderingGreenGrassSkin = 140f;
    private const float WanderingGreenGrassSeconds = 12f;
    private const float WanderingGreenGrassSustains = 1.05f;
    private const float WanderingGreenGrassCreeps = 0.16f;
    private const float WanderingGreenGrassHolds = 1.2f;

    private const float WanderingSproutingSkin = 280f;
    private const float WanderingSproutingSustains = 0.65f;
    private const float WanderingSproutingCreeps = 0.04f;
    private const float WanderingSproutingHolds = 1.5f;

    // Standing tree trunk cores (TreeCore, 3 voxels tall): ignites from passing grass fire, burns vertically, clears to fell tree.
    private const float DefaultTreeIgnites = 310f;
    private const float DefaultTreeSkin = 900f;
    private const float DefaultTreePower = 260_000f;
    private const float DefaultTreeSeconds = 36f;
    private const float DefaultTreeGrows = 4f;
    private const float DefaultTreeSustains = 1.15f;
    private const float DefaultTreeCreeps = 0.06f;
    private const float DefaultTreeSmoke = 6f;

    private const float WanderingTreeIgnites = 270f;
    private const float WanderingTreeSkin = 420f;
    private const float WanderingTreePower = 280_000f;
    private const float WanderingTreeSeconds = 26f;
    private const float WanderingTreeGrows = 3f;
    private const float WanderingTreeSustains = 1.25f;
    private const float WanderingTreeCreeps = 0.14f;
    private const float WanderingTreeSmoke = 6f;

    // Wandering-tuned timber houses (Planks & Log): catches from adjacent grass fire or torch, chars halfway, then burns through.
    private const float WanderingPlanksSkin = 680f;
    private const float WanderingPlanksSeconds = 42f;
    private const float WanderingPlanksGrows = 4f;
    private const float WanderingPlanksCreeps = 0.12f;

    private const float WanderingLogSkin = 980f;
    private const float WanderingLogSeconds = 56f;
    private const float WanderingLogGrows = 5f;
    private const float WanderingLogCreeps = 0.09f;

    private const float WanderingCharSkin = 680f;
    private const float WanderingCharSeconds = 42f;
    private const float WanderingCharCreeps = 0.10f;

    internal static FireMatter[] For(FirePace pace) => pace switch
    {
        FirePace.Default =>
        [
            FireMatters.Grass((uint)BlockId.DryGrass) with
            {
                Remains = FireRemains.Slot,
                RemainsSlot = (uint)BlockId.BurntGround,
            },
            FireMatters.Grass((uint)BlockId.Grass) with
            {
                Skin = DefaultGreenGrassSkin,
                Sustains = DefaultGreenGrassSustains,
                Creeps = DefaultGreenGrassCreeps,
                Holds = DefaultGreenGrassHolds,
                Remains = FireRemains.Slot,
                RemainsSlot = (uint)BlockId.BurntGround,
            },
            SproutingMatter(DefaultSproutingSkin, DefaultSproutingSustains, DefaultSproutingCreeps, DefaultSproutingHolds),
            FireMatters.Timber((uint)BlockId.TreeCore, CharredTimberSlot) with
            {
                Ignites = DefaultTreeIgnites,
                Skin = DefaultTreeSkin,
                Power = DefaultTreePower,
                Seconds = DefaultTreeSeconds,
                Grows = DefaultTreeGrows,
                Sustains = DefaultTreeSustains,
                Creeps = DefaultTreeCreeps,
                Smoke = DefaultTreeSmoke,
                Chars = false,
                CharSlot = 0,
                Remains = FireRemains.Nothing,
            },
            FireMatters.Timber((uint)BlockId.Log, CharredTimberSlot),
            FireMatters.Timber((uint)BlockId.Planks, CharredTimberSlot),
            FireMatters.Char(CharredTimberSlot),
            FireMatters.Glass((uint)BlockId.Glass),
        ],
        _ =>
        [
            FireMatters.Grass((uint)BlockId.DryGrass) with
            {
                Skin = WanderingDryGrassSkin,
                Seconds = WanderingDryGrassSeconds,
                Creeps = WanderingDryGrassCreeps,
                Remains = FireRemains.Slot,
                RemainsSlot = (uint)BlockId.BurntGround,
            },
            FireMatters.Grass((uint)BlockId.Grass) with
            {
                Skin = WanderingGreenGrassSkin,
                Seconds = WanderingGreenGrassSeconds,
                Sustains = WanderingGreenGrassSustains,
                Creeps = WanderingGreenGrassCreeps,
                Holds = WanderingGreenGrassHolds,
                Remains = FireRemains.Slot,
                RemainsSlot = (uint)BlockId.BurntGround,
            },
            SproutingMatter(WanderingSproutingSkin, WanderingSproutingSustains, WanderingSproutingCreeps, WanderingSproutingHolds),
            FireMatters.Timber((uint)BlockId.TreeCore, CharredTimberSlot) with
            {
                Ignites = WanderingTreeIgnites,
                Skin = WanderingTreeSkin,
                Power = WanderingTreePower,
                Seconds = WanderingTreeSeconds,
                Grows = WanderingTreeGrows,
                Sustains = WanderingTreeSustains,
                Creeps = WanderingTreeCreeps,
                Smoke = WanderingTreeSmoke,
                Chars = false,
                CharSlot = 0,
                Remains = FireRemains.Nothing,
            },
            FireMatters.Timber((uint)BlockId.Log, CharredTimberSlot) with
            {
                Skin = WanderingLogSkin,
                Seconds = WanderingLogSeconds,
                Grows = WanderingLogGrows,
                Creeps = WanderingLogCreeps,
            },
            FireMatters.Timber((uint)BlockId.Planks, CharredTimberSlot) with
            {
                Skin = WanderingPlanksSkin,
                Seconds = WanderingPlanksSeconds,
                Grows = WanderingPlanksGrows,
                Creeps = WanderingPlanksCreeps,
            },
            FireMatters.Char(CharredTimberSlot) with
            {
                Skin = WanderingCharSkin,
                Seconds = WanderingCharSeconds,
                Creeps = WanderingCharCreeps,
            },
            FireMatters.Glass((uint)BlockId.Glass),
        ],
    };

    private static FireMatter SproutingMatter(float skin, float sustains, float creeps, float holds)
    {
        FireMatter grass = FireMatters.Grass((uint)BlockId.SproutingGround);
        return grass with
        {
            Skin = skin,
            Power = grass.Power * SproutingPowerShare,
            Seconds = SproutingSeconds,
            Sustains = sustains,
            Creeps = creeps,
            Holds = holds,
            Remains = FireRemains.Slot,
            RemainsSlot = (uint)BlockId.BurntGround,
        };
    }

    internal static bool IsFlammableCover(BlockId block) => block is BlockId.Grass or BlockId.DryGrass or BlockId.SproutingGround;
}

/// <summary>
/// Weather coupling for <c>engine.Fire</c> (#12405): wind in m/s from <c>WeatherModule</c> flow and channel strength,
/// rain in mm/h from precipitation, plus snow cover expressed as sky-open wetting so snow damps open ground without
/// extinguishing sheltered fires under a roof. Engine-free.
/// </summary>
internal readonly record struct WorldFireWeather(Vector3 Wind, float RainMmPerHour, float SnowCover)
{
    /// <summary>Wind speed in m/s at full Weather Wind channel (1.0): 0.25 gives ~2 m/s, 0.5 gives ~4 m/s, 1.0 gale gives 8 m/s.</summary>
    internal const float MaxWindMetresPerSecond = 8f;

    /// <summary>Rain rate in mm/h at full Weather Precipitation channel (1.0): heavy rain (~0.78) gives ~28 mm/h.</summary>
    internal const float MaxRainMillimetresPerHour = 36f;

    /// <summary>Snow cover damping expressed as equivalent sky-open wetting (mm/h) at full cover (1.0).</summary>
    internal const float SnowDampMillimetresPerHour = 42f;

    /// <summary>Minimum snow cover share before snow damps open-ground ignition.</summary>
    internal const float SnowDampThreshold = 0.05f;

    /// <summary>Snow cover share at or above which open-ground tiles report bare cover (blanketed in snow).</summary>
    internal const float SnowBareCoverThreshold = 0.5f;

    /// <summary>Effective sky-open wetting rate handed to <c>engine.Fire.SetWeather</c>, in mm/h.</summary>
    internal float EffectiveRainMmPerHour =>
        RainMmPerHour + (SnowCover >= SnowDampThreshold ? SnowCover * SnowDampMillimetresPerHour : 0f);

    internal static WorldFireWeather From(double windChannel, double precipitation, Vector2 flow, double snowCover, Vector3? windOverride = null)
    {
        float windSpeed = (float)Math.Clamp(windChannel, 0d, 1d) * MaxWindMetresPerSecond;
        Vector3 wind = windOverride ?? new Vector3(flow.X * windSpeed, 0f, flow.Y * windSpeed);
        float rain = (float)Math.Clamp(precipitation, 0d, 1d) * MaxRainMillimetresPerHour;
        float snow = (float)Math.Clamp(snowCover, 0d, 1d);
        return new WorldFireWeather(wind, rain, snow);
    }

    internal bool Differs(WorldFireWeather applied) =>
        Vector3.Distance(Wind, applied.Wind) >= 0.1f
        || Changed(EffectiveRainMmPerHour, applied.EffectiveRainMmPerHour, 0.5f)
        || Changed(SnowCover, applied.SnowCover, 0.05f);

    private static bool Changed(float now, float applied, float delta) =>
        Math.Abs(now - applied) >= delta || ((now == 0f) != (applied == 0f));
}

/// <summary>
/// A terrain write queued from an <c>engine.Fire</c> change (#12405): which cell becomes which <see cref="BlockId"/>,
/// gated by which blocks it may replace (<see cref="Over"/>) and optionally which ground beneath it (<see cref="Beneath"/>)
/// changes alongside it so smooth dual-contouring surfaces show the full scar.
/// </summary>
internal readonly record struct FireWriteBackRule(BlockId Block, IReadOnlyList<BlockId> Over, IReadOnlyList<BlockId> Beneath);

/// <summary>
/// Maps <c>engine.Fire</c> <see cref="FireChange"/> events into terrain write-backs under Wandering's edit-budget policy
/// (<see cref="WriteBack.Allowed"/>), preserving player edits and <see cref="BurnScars"/> unchanged (#12405). Engine-free.
/// </summary>
internal static class FireWriteBack
{
    private static readonly BlockId[] GrassOver = [BlockId.Grass, BlockId.DryGrass, BlockId.SproutingGround];
    private static readonly BlockId[] GrassBeneath = [BlockId.Dirt, BlockId.SproutingGround];
    private static readonly BlockId[] TimberOver = [BlockId.Log, BlockId.Planks, BlockId.TreeCore];
    private static readonly BlockId[] GlassOver = [BlockId.Glass];
    private static readonly BlockId[] NoBeneath = [];

    internal static readonly FireWriteBackRule BurntGrassRule = new(BlockId.BurntGround, GrassOver, GrassBeneath);
    internal static readonly FireWriteBackRule BurntTimberRule = new(BlockId.Air, TimberOver, NoBeneath);
    internal static readonly FireWriteBackRule BrokenGlassRule = new(BlockId.Air, GlassOver, NoBeneath);

    /// <summary>Turns <c>engine.Fire</c> voxel changes into queued terrain write-back entries in event order.</summary>
    internal static IEnumerable<(VoxelAddress Cell, FireWriteBackRule Rule)> Wanted(ReadOnlyMemory<FireChange> changes)
    {
        for (int index = 0; index < changes.Length; index++)
        {
            FireChange change = changes.Span[index];
            if (change.Body.Value != 0 || change.Panel.Place != 0)
            {
                continue;
            }

            VoxelAddress cell = new(change.Address.X, change.Address.Y, change.Address.Z);
            if (change.Ground && change.Event == FireEvent.Bared)
            {
                yield return (cell, BurntGrassRule);
                continue;
            }

            if (change.Ground)
            {
                continue;
            }

            if (change.Event == FireEvent.Burnt && change.Solid && change.MaterialSlot == (uint)BlockId.BurntGround)
            {
                yield return (cell, BurntGrassRule);
            }
            else if (change.Event == FireEvent.Burnt && !change.Solid)
            {
                yield return (cell, BurntTimberRule);
            }
            else if (change.Event == FireEvent.Broke && !change.Solid)
            {
                yield return (cell, BrokenGlassRule);
            }
        }
    }

    /// <summary>
    /// Selects up to <paramref name="allowed"/> cells from <paramref name="waiting"/> to apply now, grouped by target
    /// <see cref="BlockId"/>. Skips cells whose chunk is not currently resident (preventing sparse chunks from blocking
    /// terrain admission), skips cells whose current world block is no longer in <see cref="FireWriteBackRule.Over"/>
    /// (player edits always win), and pairs a cell with the cell beneath it when resident and matching
    /// <see cref="FireWriteBackRule.Beneath"/>.
    /// </summary>
    internal static Dictionary<BlockId, List<VoxelAddress>> Choose(
        IEnumerable<(VoxelAddress Cell, FireWriteBackRule Rule)> waiting,
        Func<VoxelAddress, ushort> worldBlock,
        int allowed,
        out int consumed,
        Func<VoxelAddress, bool>? isResident = null)
    {
        Dictionary<BlockId, List<VoxelAddress>> chosen = [];
        int count = 0;
        consumed = 0;
        foreach ((VoxelAddress cell, FireWriteBackRule rule) in waiting)
        {
            if (count >= allowed)
            {
                break;
            }

            if ((isResident is not null && !isResident(cell)) || !rule.Over.Contains((BlockId)worldBlock(cell)))
            {
                consumed++;
                continue;
            }

            VoxelAddress under = new(cell.X, cell.Y - 1, cell.Z);
            bool beneath = rule.Beneath.Count > 0
                && (isResident is null || isResident(under))
                && rule.Beneath.Contains((BlockId)worldBlock(under));
            if (beneath && count + 2 > allowed && count > 0)
            {
                break;
            }

            if (!chosen.TryGetValue(rule.Block, out List<VoxelAddress>? cells))
            {
                chosen[rule.Block] = cells = [];
            }

            cells.Add(cell);
            count++;
            if (beneath && count < allowed)
            {
                cells.Add(under);
                count++;
            }

            consumed++;
        }

        return chosen;
    }
}

/// <summary>Kind of <c>engine.Fire</c> side-effect produced when a Bagua/formula <see cref="CastOperation"/> lands.</summary>
internal enum CastFireEffectKind
{
    TorchAndFlare,
    Flare,
    Wet,
}

/// <summary>Resolved <c>engine.Fire</c> effect translated from a single landed <see cref="CastOperation"/> (#12405).</summary>
internal readonly record struct CastFireEffect(
    CastFireEffectKind Kind,
    Vector3 WorldPosition,
    Vector3 HalfExtents,
    float EnergyOrWater,
    float TorchWatts,
    double TorchSeconds);

/// <summary>
/// Translates landed Bagua/formula <see cref="CastOperation"/>s into <c>engine.Fire</c> effects at the exact moment
/// <see cref="Caster.Advance"/> lands each operation, preserving cast delays and multi-pulse cadence (#12405).
/// </summary>
internal static class CastFireBridge
{
    internal const float DefaultTorchWatts = 35_000f;
    internal const float DefaultFlareJoules = 45_000f;

    private const float CastHeatWattsPerRate = 8f;
    private const float CastTorchMinWatts = 15_000f;
    private const float CastTorchMaxWatts = 50_000f;
    private const double CastTorchMinSeconds = 1.5;
    private const double CastTorchMaxSeconds = 8.0;
    private const float CastFlareJoules = 90_000f;
    private const float CastLightningJoules = 120_000f;
    private const float CastWetMinMm = 1.5f;
    private const float CastWetMaxMm = 4.0f;
    private const float CastTorchVerticalOffset = 0.65f;
    private const float CastCenterVerticalOffset = 1.0f;
    private const float CastEmitHalfScale = 0.5f;
    private const float CastEmitMinHalf = 0.5f;
    private const float CastEmitMaxHalf = 2.5f;
    private const float CastWetMinRadius = 1.5f;
    private const float CastWetMaxRadius = 5.0f;
    private const float CastWetHalfHeight = 1.5f;
    private const float CastWetRateScale = 1.5f;
    private const float CastLightningHalf = 1.5f;
    private const float CastFrontHalfScale = 0.2f;
    private const float CastFrontMinHalf = 1.0f;
    private const float CastFrontMaxHalf = 3.0f;
    private const float CastFrontHalfHeight = 1.2f;

    internal static CastFireEffect? FromLanded(CastOperation operation, int heatQuantity, int moistureQuantity, int chargeQuantity)
    {
        if (operation is EmitOperation emit)
        {
            if (emit.Spec.Quantity == heatQuantity && emit.Spec.Rate > 0f)
            {
                float watts = Math.Clamp(emit.Spec.Rate * CastHeatWattsPerRate, CastTorchMinWatts, CastTorchMaxWatts);
                double seconds = float.IsFinite(emit.Spec.Lifetime)
                    ? Math.Clamp(emit.Spec.Lifetime, CastTorchMinSeconds, CastTorchMaxSeconds)
                    : CastTorchMinSeconds;
                Vector3 torchWorld = emit.Spec.Shape.Center + (Vector3.UnitY * CastTorchVerticalOffset);
                float half = Math.Clamp(emit.Spec.Shape.Radius * CastEmitHalfScale, CastEmitMinHalf, CastEmitMaxHalf);
                return new CastFireEffect(CastFireEffectKind.TorchAndFlare, torchWorld, new Vector3(half), DefaultFlareJoules, watts, seconds);
            }

            if ((emit.Spec.Quantity == moistureQuantity && emit.Spec.Rate > 0f) || (emit.Spec.Quantity == heatQuantity && emit.Spec.Rate < 0f))
            {
                float r = Math.Clamp(emit.Spec.Shape.Radius, CastWetMinRadius, CastWetMaxRadius);
                float mm = Math.Clamp(MathF.Abs(emit.Spec.Rate) * CastWetRateScale, CastWetMinMm, CastWetMaxMm);
                return new CastFireEffect(CastFireEffectKind.Wet, emit.Spec.Shape.Center, new Vector3(r, CastWetHalfHeight, r), mm, 0f, 0d);
            }

            return null;
        }

        if (operation is DischargeOperation discharge && discharge.Quantity == chargeQuantity)
        {
            Vector3 strikeWorld = new(discharge.Origin.X + 0.5f, discharge.Origin.Y + CastCenterVerticalOffset, discharge.Origin.Z + 0.5f);
            return new CastFireEffect(CastFireEffectKind.TorchAndFlare, strikeWorld, new Vector3(CastLightningHalf),
                CastLightningJoules, DefaultTorchWatts, CastTorchMinSeconds);
        }

        if (operation is FrontOperation front && front.Quantity == heatQuantity && front.Amplitude > 0f)
        {
            float r = Math.Clamp(front.MaxDistance * CastFrontHalfScale, CastFrontMinHalf, CastFrontMaxHalf);
            Vector3 frontWorld = new(front.Origin.X + 0.5f, front.Origin.Y + CastCenterVerticalOffset, front.Origin.Z + 0.5f);
            return new CastFireEffect(CastFireEffectKind.Flare, frontWorld, new Vector3(r, CastFrontHalfHeight, r), CastFlareJoules, 0f, 0d);
        }

        return null;
    }
}
