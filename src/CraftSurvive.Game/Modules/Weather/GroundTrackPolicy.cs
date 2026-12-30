using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Weather;

/// <summary>
/// Pure product policy for footprints and ground marks in Wandering (#12498): which soft grounds exist,
/// which walking terrain layers take marks on the 32 texels/m ground grid, how deeply boots and paws sink
/// into snow, wet mud, or sand, and how marks fill back in from snowfall, drying, or wind.
/// </summary>
internal static class GroundTrackPolicy
{
    /// <summary>Wandering's ground texel density (matches <c>DayNightSky</c>'s snow grid and ground textures).</summary>
    internal const float TexelsPerMetre = 32f;

    /// <summary>One mark-grid cell per ground texel at <see cref="TexelsPerMetre"/> (3.125 cm).</summary>
    internal const float CellSizeMetres = 1f / TexelsPerMetre;

    /// <summary>Soft ground identifiers registered with <c>engine.GroundMarks</c> (1..7).</summary>
    internal const uint SnowGroundId = 1u;
    internal const uint MudGroundId = 2u;
    internal const uint SandGroundId = 3u;

    /// <summary>Sole stamp identifiers registered with <c>engine.GroundMarks.SetStamp</c>.</summary>
    internal const uint BootStampId = 1u;
    internal const uint PawStampId = 2u;

    /// <summary>Snow prints are pressed once snow is at least this deep (metres), or on permanent <see cref="BlockId.Snow"/>.</summary>
    internal const double SnowTracksFrom = 0.03d;

    /// <summary>Snow tracks are cleared once local snow depth melts below this threshold (metres).</summary>
    internal const double SnowMeltedBelow = 0.01d;

    /// <summary>Effective depth assumed on permanent frozen <see cref="BlockId.Snow"/> when weather cover is thin (metres).</summary>
    internal const double FrozenSnowDefaultDepth = 0.16d;

    /// <summary>Soft-ground layer depths (metres): sized for crisp multi-texel steps at 32 texels/m.</summary>
    internal const float SnowMaxDepth = 0.25f;
    internal const float MinMudDepth = 0.10f;
    internal const float MudMaxDepth = 0.14f;
    internal const float SandMaxDepth = 0.12f;

    /// <summary>Boot sink bounds in snow (metres): 2 to 6 texel steps at 32 texels/m.</summary>
    internal const float SnowSinkShare = 0.85f;
    internal const float MinSnowSink = 0.065f;
    internal const float MaxSnowSink = 0.18f;

    /// <summary>Ground wetness threshold (0..1) above which unfrozen soil/earth becomes soft mud.</summary>
    internal const float MudWetnessFrom = 0.25f;

    /// <summary>Boot sink bounds in wet mud (metres): 3 to 4 texel steps at 32 texels/m.</summary>
    internal const float MinMudSink = 0.085f;
    internal const float MaxMudSink = 0.12f;

    /// <summary>Standing water rises inside pressed mud prints once ground wetness exceeds this threshold.</summary>
    internal const float MudWaterFrom = 0.40f;
    internal const float MaxMudWater = 0.085f;

    /// <summary>Pressed mud look: rich dark muddy earth tint and slick wet roughness inside squelched prints.</summary>
    private static readonly Color MudPressedColor = new(0.42f, 0.30f, 0.22f, 1f);
    private const float MudPressedRoughness = 0.28f;

    /// <summary>Sink depth in sand for boots and beast paws (metres): ~2 texel steps.</summary>
    internal const float BootSandSink = 0.06f;
    internal const float PawSandSink = 0.07f;

    /// <summary>Maximum sink as a share of soft-ground depth (leaves the firm base intact).</summary>
    private const float SnowMaxSinkShare = 0.88f;
    private const float MudMaxSinkShare = 0.85f;
    private const float SandMaxSinkShare = 0.75f;

    /// <summary>Heavy beasts and hard landings press slightly deeper.</summary>
    internal const float PawSinkScale = 1.15f;
    internal const float LandingSinkScale = 1.25f;

    /// <summary>Fresh snowfall fills snow prints back in; 0.06 m of fresh snow fills a 0.15 m print completely.</summary>
    internal const float SnowFallFillScale = 2.5f;

    /// <summary>Passive settling/wind/drying fill rates (metres per game hour).</summary>
    internal const float SnowSettlePerHour = 0.15f / 36f;
    internal const float MudDryFillPerHour = 0.12f / 18f;
    internal const float MudWetSettlePerHour = 0.12f / 48f;
    internal const float SandWindFillPerHour = 0.10f / 18f;

    /// <summary>Terrain layers on the walking layered material that accept soft-ground marks (excluding bare rock and paving).</summary>
    internal static IReadOnlyList<(uint Layer, uint GroundId)> SoftLayerBindings() =>
    [
        ((uint)TerrainLayers.Layer(BlockId.Grass), MudGroundId),
        ((uint)TerrainLayers.Layer(BlockId.Sand), SandGroundId),
        ((uint)TerrainLayers.Layer(BlockId.Snow), SnowGroundId),
        ((uint)TerrainLayers.Layer(BlockId.DryGrass), MudGroundId),
        ((uint)TerrainLayers.Layer(BlockId.BurntGround), MudGroundId),
        ((uint)TerrainLayers.Layer(BlockId.SproutingGround), MudGroundId),
        ((uint)TerrainLayers.AnyLayer(BlockId.CaveMud), MudGroundId),
        ((uint)TerrainLayers.AnyLayer(BlockId.TrodEarth), MudGroundId),
    ];

    /// <summary>Builds the <see cref="SoftSurface"/> entries for the walking terrain layer material.</summary>
    internal static SoftSurface[] BuildSoftSurfaces(Material? walkingLayered)
    {
        if (walkingLayered is null)
        {
            return [];
        }

        IReadOnlyList<(uint Layer, uint GroundId)> bindings = SoftLayerBindings();
        SoftSurface[] surfaces = new SoftSurface[bindings.Count];
        for (int i = 0; i < bindings.Count; i++)
        {
            surfaces[i] = new SoftSurface(walkingLayered, bindings[i].Layer, bindings[i].GroundId);
        }

        return surfaces;
    }

    /// <summary>Whether <paramref name="block"/> is a soil/earth block that softens into mud when wet and unfrozen.</summary>
    internal static bool IsMuddyBlock(BlockId block) => block is
        BlockId.Grass or BlockId.Dirt or BlockId.DryGrass or BlockId.BurntGround or BlockId.SproutingGround or BlockId.TrodEarth or BlockId.CaveMud or BlockId.CaveSilt;

    /// <summary>
    /// Soft-mud layer depth (metres): zero when dry or freezing so dry grass/earth under canopies never deforms
    /// from nearby snow prints, ramping to <see cref="MudMaxDepth"/> as rain softens the ground.
    /// </summary>
    internal static float MudDepth(float groundWetness, bool isFreezing)
    {
        if (isFreezing || groundWetness < MudWetnessFrom)
        {
            return 0f;
        }

        float t = Math.Clamp((groundWetness - MudWetnessFrom) / (1f - MudWetnessFrom), 0f, 1f);
        return float.Lerp(MinMudDepth, MudMaxDepth, t);
    }

    /// <summary>Standing water height (metres) in pressed mud tracks for the current ground wetness and freezing state.</summary>
    internal static float MudWaterLevel(float groundWetness, bool isFreezing)
    {
        if (isFreezing || groundWetness <= MudWaterFrom)
        {
            return 0f;
        }

        float t = Math.Clamp((groundWetness - MudWaterFrom) / (1f - MudWaterFrom), 0f, 1f);
        return MaxMudWater * t;
    }

    /// <summary>Soft ground descriptors for snow, wet mud, and sand.</summary>
    internal static SoftGround[] BuildSoftGrounds(float groundWetness, bool isFreezing) =>
    [
        SoftGrounds.Snow(SnowGroundId, SnowMaxDepth),
        SoftGrounds.Mud(MudGroundId, MudDepth(groundWetness, isFreezing), MudWaterLevel(groundWetness, isFreezing)) with
        {
            PressedColor = MudPressedColor,
            PressedRoughness = MudPressedRoughness,
        },
        SoftGrounds.Sand(SandGroundId, SandMaxDepth),
    ];

    /// <summary>
    /// Decides which soft ground a step presses into and how deeply (metres). Returns <c>(0, 0)</c> when
    /// the surface is hard (dry grass, bare stone, paving, frozen earth without snow).
    /// </summary>
    internal static (uint GroundId, float Sink) ResolvePress(
        BlockId groundBlock,
        double snowDepth,
        float groundWetness,
        bool isFreezing,
        bool isPaw = false,
        bool isLanding = false)
    {
        float scale = (isPaw ? PawSinkScale : 1f) * (isLanding ? LandingSinkScale : 1f);

        if (snowDepth >= SnowTracksFrom || groundBlock == BlockId.Snow)
        {
            double effective = Math.Max(snowDepth, groundBlock == BlockId.Snow ? FrozenSnowDefaultDepth : 0d);
            float baseSink = Math.Clamp((float)(effective * SnowSinkShare), MinSnowSink, MaxSnowSink);
            return (SnowGroundId, Math.Min(baseSink * scale, SnowMaxDepth * SnowMaxSinkShare));
        }

        if (!isFreezing && groundWetness >= MudWetnessFrom && (IsMuddyBlock(groundBlock) || groundBlock == BlockId.Air))
        {
            float t = Math.Clamp((groundWetness - MudWetnessFrom) / (1f - MudWetnessFrom), 0f, 1f);
            float baseSink = float.Lerp(MinMudSink, MaxMudSink, t);
            return (MudGroundId, Math.Min(baseSink * scale, MudMaxDepth * MudMaxSinkShare));
        }

        if (groundBlock == BlockId.Sand)
        {
            float baseSink = isPaw ? PawSandSink : BootSandSink;
            return (SandGroundId, Math.Min(baseSink * (isLanding ? LandingSinkScale : 1f), SandMaxDepth * SandMaxSinkShare));
        }

        return (0u, 0f);
    }

    /// <summary>Metres to fill back into snow tracks from fresh snowfall and elapsed game hours.</summary>
    internal static float SnowFillMetres(double deltaFallenMetres, double deltaHours)
    {
        double fromSnow = Math.Max(0d, deltaFallenMetres) * SnowFallFillScale;
        double fromAge = Math.Max(0d, deltaHours) * SnowSettlePerHour;
        return (float)(fromSnow + fromAge);
    }

    /// <summary>Metres to fill back into mud tracks over elapsed game hours (faster while drying, slower when wet or frozen).</summary>
    internal static float MudFillMetres(double deltaHours, float groundWetness, bool isFreezing)
    {
        if (deltaHours <= 0d || isFreezing)
        {
            return 0f;
        }

        float rate = groundWetness < MudWetnessFrom ? MudDryFillPerHour : MudWetSettlePerHour;
        return (float)(deltaHours * rate);
    }

    /// <summary>Metres to fill back into sand tracks from wind over elapsed game hours.</summary>
    internal static float SandFillMetres(double deltaHours) =>
        deltaHours > 0d ? (float)(deltaHours * SandWindFillPerHour) : 0f;

    /// <summary>A beast's paw stamp: a central heel pad with four rounded toe pads forward.</summary>
    internal static GroundSole PawSole()
    {
        const int Across = 16, Along = 16;
        const float PadDepthMargin = 0.008f;
        (float Cx, float Cz, float Rx, float Rz)[] pads =
        [
            (0.50f, 0.68f, 0.27f, 0.21f), // central heel pad
            (0.20f, 0.34f, 0.12f, 0.14f), // outer-left toe
            (0.40f, 0.21f, 0.12f, 0.15f), // inner-left toe
            (0.60f, 0.21f, 0.12f, 0.15f), // inner-right toe
            (0.80f, 0.34f, 0.12f, 0.14f), // outer-right toe
        ];

        float[] relief = new float[Across * Along];
        for (int row = 0; row < Along; row++)
        {
            float v = (row + 0.5f) / Along;
            for (int col = 0; col < Across; col++)
            {
                float u = (col + 0.5f) / Across;
                float best = float.NaN;
                foreach ((float cx, float cz, float rx, float rz) in pads)
                {
                    float dx = (u - cx) / rx, dz = (v - cz) / rz;
                    float distSq = (dx * dx) + (dz * dz);
                    if (distSq <= 1f)
                    {
                        float h = distSq * PadDepthMargin;
                        if (float.IsNaN(best) || h < best)
                        {
                            best = h;
                        }
                    }
                }

                relief[(row * Across) + col] = best;
            }
        }

        return new GroundSole(Across, Along, relief);
    }
}
