using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Chemistry;

/// <summary>
/// Named tuning defaults and bounds for indoor house and cave smoke (<c>engine.VoxelPlace</c> + <c>engine.Smoke</c>, #12339).
/// Pure policy with no Engine service calls.
/// </summary>
internal static class IndoorSmokeDefaults
{
    /// <summary>Subdivision for 1 m voxels: 4 fine voxels per metre (25 cm) so walls and doorways separate rooms cleanly.</summary>
    internal const uint SubdivideMetreVoxel = 4u;

    /// <summary>Subdivision for 0.5 m study voxels: 2 fine voxels per 0.5 m voxel (25 cm).</summary>
    internal const uint SubdivideHalfMetreVoxel = 2u;

    /// <summary>Fine voxels along one smoke cell side (4 * 25 cm = 1.0 m cells; Engine requires 4..16).</summary>
    internal const uint CellFineVoxels = 4u;

    /// <summary>Outdoor air margin (metres/voxels) kept around an overworld house so smoke vents out doorways and drifts along walls.</summary>
    internal const int OverworldOutdoorMarginVoxels = 4;

    /// <summary>Minimum air margin (voxels) kept around the requested anchor point so puffs/sources always stay inside the fitted box.</summary>
    internal const int AnchorEmissionMarginVoxels = 2;

    /// <summary>Default half-extents (voxels) when creating a point-anchored overworld place without a detected structure cluster.</summary>
    internal const int OverworldDefaultHalfHorizontal = 10;
    internal const int OverworldDefaultBelow = 3;
    internal const int OverworldDefaultAbove = 12;

    /// <summary>Hard cap on overworld <c>VoxelPlace</c> dimensions (voxels) to keep initial read and worker steps sub-millisecond.</summary>
    internal const int OverworldMaxHorizontal = 32;
    internal const int OverworldMaxVertical = 22;

    /// <summary>Bounded scan radius (voxels) used to fit an overworld place cleanly around a burning timber structure.</summary>
    internal const int StructureScanRadius = 10;
    internal const int StructureScanDown = 4;
    internal const int StructureScanUp = 10;

    /// <summary>Bounded cave/dungeon chamber place extents (metres) around an underground source, fire, or puff.</summary>
    internal const float CaveHalfHorizontalMetres = 12f;
    internal const float CaveBelowMetres = 4f;
    internal const float CaveAboveMetres = 10f;
    internal const float CaveMaxHorizontalMetres = 28f;
    internal const float CaveMaxVerticalMetres = 18f;

    /// <summary>Maximum concurrent <c>VoxelPlace</c> boxes managed by <see cref="IndoorSmokeModule"/>.</summary>
    internal const int MaxActivePlaces = 4;

    /// <summary>Simulated seconds between weather refreshes pushed to active overworld places.</summary>
    internal const double WeatherRefreshSeconds = 0.5;

    /// <summary>Simulated seconds between scans of <c>engine.Fire</c> for newly burning structural blocks.</summary>
    internal const double FireScanSeconds = 0.4;

    /// <summary>Maximum indoor-vs-outdoor warmth delta (K) mapped from Weather's Cold channel (0..1) so heated houses draw naturally.</summary>
    internal const float MaxWarmthDeltaKelvin = 18f;

    /// <summary>Seconds in which half of lingering indoor smoke settles on walls and ceilings (Engine default 1200 s).</summary>
    internal const float SmokeHalfLifeSeconds = 600f;

    /// <summary>Auto-created places without active sources or fire are disposed after resting empty for this long.</summary>
    internal const double IdleReclaimSeconds = 15.0;

    /// <summary>Minimum lifetime (s) before an auto-created place may be reclaimed so worker startup and puffs settle cleanly.</summary>
    internal const double MinPlaceLifetimeSeconds = 5.0;

    /// <summary>Smoke/steam total (g) below which a resting auto-created place counts as clear for reclamation.</summary>
    internal const double IdleSmokeThresholdGrams = 0.05;

    /// <summary>Defaults for live debug commands and gameplay helpers.</summary>
    internal const float DefaultSourceWatts = 60_000f;
    internal const float DefaultSourceSmokeGramsPerSecond = 0.6f;
    internal const float DefaultSourceRadiant = 0.3f;
    internal const float DefaultPuffGrams = 25f;
    internal const float DefaultPuffJoules = 50_000f;
    internal const float DefaultPuffHalfExtent = 0.75f;
    internal const float DefaultSourceHalfExtent = 0.45f;
    internal const float DefaultVisibilityProbeMetres = 5f;
}

/// <summary>
/// Thermal material properties (<c>engine.Smoke.SetMaterials</c>) and open-air voxel slots (<c>OpenSlots</c>)
/// for Rusty Wandering's building, terrain, and cave blocks (#12339).
/// </summary>
internal static class IndoorSmokeMaterials
{
    // Thermal conductivity (W / (m * K)) and volumetric heat capacity (J / (m^3 * K)), matching Engine MatterTable scales.
    private const float WoodConductivity = 0.15f;
    private const float WoodHeatCapacity = 800_000f;
    private const float CharConductivity = 0.10f;
    private const float CharHeatCapacity = 300_000f;
    private const float BrickConductivity = 0.70f;
    private const float BrickHeatCapacity = 1_400_000f;
    private const float GlassConductivity = 1.00f;
    private const float GlassHeatCapacity = 2_000_000f;
    private const float EarthConductivity = 0.60f;
    private const float EarthHeatCapacity = 1_500_000f;
    private const float SnowConductivity = 0.25f;
    private const float SnowHeatCapacity = 500_000f;
    private const float StoneConductivity = 1.50f;
    private const float StoneHeatCapacity = 2_000_000f;

    /// <summary>Thermal properties passed to <c>engine.Smoke.SetMaterials</c> for every Wandering voxel place.</summary>
    internal static readonly SmokeMaterial[] All =
    [
        new((uint)BlockId.Planks, WoodConductivity, WoodHeatCapacity),
        new((uint)BlockId.Log, WoodConductivity, WoodHeatCapacity),
        new(WorldFireMatters.CharredTimberSlot, CharConductivity, CharHeatCapacity),
        new((uint)BlockId.Brick, BrickConductivity, BrickHeatCapacity),
        new((uint)BlockId.Glass, GlassConductivity, GlassHeatCapacity),
        new((uint)BlockId.Dirt, EarthConductivity, EarthHeatCapacity),
        new((uint)BlockId.Grass, EarthConductivity, EarthHeatCapacity),
        new((uint)BlockId.DryGrass, EarthConductivity, EarthHeatCapacity),
        new((uint)BlockId.BurntGround, EarthConductivity, EarthHeatCapacity),
        new((uint)BlockId.SproutingGround, EarthConductivity, EarthHeatCapacity),
        new((uint)BlockId.Sand, EarthConductivity, EarthHeatCapacity),
        new((uint)BlockId.Gravel, EarthConductivity, EarthHeatCapacity),
        new((uint)BlockId.CaveMud, EarthConductivity, EarthHeatCapacity),
        new((uint)BlockId.CaveSilt, EarthConductivity, EarthHeatCapacity),
        new((uint)BlockId.TrodEarth, EarthConductivity, EarthHeatCapacity),
        new((uint)BlockId.Snow, SnowConductivity, SnowHeatCapacity),
        new((uint)BlockId.Stone, StoneConductivity, StoneHeatCapacity),
        new((uint)BlockId.Cobblestone, StoneConductivity, StoneHeatCapacity),
        new((uint)BlockId.CaveLimestone, StoneConductivity, StoneHeatCapacity),
        new((uint)BlockId.WashedRock, StoneConductivity, StoneHeatCapacity),
        new((uint)BlockId.PatinatedRock, StoneConductivity, StoneHeatCapacity),
        new((uint)BlockId.Flowstone, StoneConductivity, StoneHeatCapacity),
        new((uint)BlockId.Rubble, StoneConductivity, StoneHeatCapacity),
        new((uint)BlockId.BeddedSandstone, StoneConductivity, StoneHeatCapacity),
        new((uint)BlockId.BeddedLimestone, StoneConductivity, StoneHeatCapacity),
    ];

    /// <summary>
    /// Non-blocking voxel slots passed in <see cref="VoxelPlaceCreateRequest.OpenSlots"/>: invisible thin tree trunk cores
    /// pass air and outdoor smoke so trees beside a cabin never act as solid 1 m chimney walls.
    /// </summary>
    internal static readonly uint[] OpenSlots = [(uint)BlockId.TreeCore];

    /// <summary>Flammable or heat-breaking structural blocks that trigger an automatic overworld <c>VoxelPlace</c> when burning.</summary>
    internal static bool IsStructuralBurnBlock(BlockId block) =>
        block is BlockId.Planks or BlockId.Log or BlockId.Glass;

    /// <summary>Building envelope blocks included when fitting a tight bounding box around a burning structure.</summary>
    internal static bool IsStructureEnvelopeBlock(BlockId block) =>
        block is BlockId.Planks or BlockId.Log or BlockId.Glass or BlockId.Brick or BlockId.Cobblestone;
}

/// <summary>Visual appearance presets for <c>engine.Smoke.Show</c> and <see cref="SmokePresentation"/> (#12339).</summary>
internal static class IndoorSmokeLooks
{
    // Overworld timber smoke: visible dark warm-grey layers without opaque blackout so flames and rooms stay legible.
    private const float OverworldHides = 1.6f;
    private static readonly Vector3 OverworldAlbedo = new(0.36f, 0.35f, 0.34f);
    private const float OverworldNoiseScale = 1.4f;
    private const float OverworldNoiseStrength = 0.45f;
    private const float OverworldSettleSeconds = 3.0f;

    // Underground cave smoke: slightly higher optical density and lighter ash albedo so torches & lantern light the plume cleanly.
    private const float UndergroundHides = 2.2f;
    private static readonly Vector3 UndergroundAlbedo = new(0.52f, 0.50f, 0.48f);
    private const float UndergroundNoiseScale = 1.2f;
    private const float UndergroundNoiseStrength = 0.50f;
    private const float UndergroundSettleSeconds = 3.0f;

    // Drift puffs leaving doorways, windows, and burnt roof holes on the wind.
    private static readonly Color DriftColour = new(0.42f, 0.41f, 0.40f, 0.24f);
    private const float DriftAmount = 1.0f;
    private const float DriftSeconds = 10.0f;
    private const float DriftRises = 0.55f;

    internal static readonly SmokeLook Overworld = new()
    {
        Hides = OverworldHides,
        Albedo = OverworldAlbedo,
        NoiseScale = OverworldNoiseScale,
        NoiseStrength = OverworldNoiseStrength,
        SettleSeconds = OverworldSettleSeconds,
    };

    internal static readonly SmokeLook Underground = new()
    {
        Hides = UndergroundHides,
        Albedo = UndergroundAlbedo,
        NoiseScale = UndergroundNoiseScale,
        NoiseStrength = UndergroundNoiseStrength,
        SettleSeconds = UndergroundSettleSeconds,
    };

    internal static DriftLook Drift(ulong presentationId) => new()
    {
        Id = presentationId,
        Colour = DriftColour,
        Amount = DriftAmount,
        Seconds = DriftSeconds,
        Rises = DriftRises,
    };
}

/// <summary>
/// Weather coupling for overworld <c>engine.VoxelPlace.SetWeather</c>: ambient wind (m/s), indoor-vs-outdoor warmth
/// delta (K) from the cold channel, and outdoor rain rate (mm/h). Pure value type.
/// </summary>
internal readonly record struct IndoorSmokeWeather(Vector3 Wind, float WarmthKelvin, float RainMmPerHour)
{
    private const float WindEpsilon = 0.1f;
    private const float WarmthEpsilon = 0.5f;
    private const float RainEpsilon = 0.5f;

    internal static IndoorSmokeWeather From(WorldFireWeather fireWeather, double coldChannel) => new(
        fireWeather.Wind,
        (float)Math.Clamp(coldChannel, 0d, 1d) * IndoorSmokeDefaults.MaxWarmthDeltaKelvin,
        fireWeather.RainMmPerHour);

    internal bool Differs(IndoorSmokeWeather other) =>
        Vector3.Distance(Wind, other.Wind) >= WindEpsilon
        || MathF.Abs(WarmthKelvin - other.WarmthKelvin) >= WarmthEpsilon
        || MathF.Abs(RainMmPerHour - other.RainMmPerHour) >= RainEpsilon
        || ((RainMmPerHour == 0f) != (other.RainMmPerHour == 0f));
}

/// <summary>
/// Bounded voxel box descriptor for creating a <c>VoxelPlace</c> around an overworld house or a cave chamber (#12339).
/// All voxel coordinates are session voxel addresses (world voxels in overworld, session voxels in separate spaces).
/// </summary>
internal readonly record struct IndoorSmokeBox(
    long MinX,
    long MinY,
    long MinZ,
    uint SizeX,
    uint SizeY,
    uint SizeZ,
    uint Subdivide,
    uint Cell)
{
    internal Rusty.Engine.VoxelAddress MinVoxel => new(MinX, MinY, MinZ);

    internal Vector3 CenterVoxel => new(MinX + (SizeX * 0.5f), MinY + (SizeY * 0.5f), MinZ + (SizeZ * 0.5f));

    internal bool ContainsVoxel(long x, long y, long z) =>
        x >= MinX && x < MinX + SizeX
        && y >= MinY && y < MinY + SizeY
        && z >= MinZ && z < MinZ + SizeZ;

    internal bool ContainsWithMargin(long x, long y, long z, int margin) =>
        x - margin >= MinX && x + margin < MinX + SizeX
        && y - margin >= MinY && y + margin < MinY + SizeY
        && z - margin >= MinZ && z + margin < MinZ + SizeZ;

    internal bool ContainsSessionPoint(Vector3 point, double voxelSize)
    {
        long x = (long)Math.Floor(point.X / voxelSize);
        long y = (long)Math.Floor(point.Y / voxelSize);
        long z = (long)Math.Floor(point.Z / voxelSize);
        return ContainsVoxel(x, y, z);
    }

    internal static (uint Subdivide, uint Cell) ComputeSubdivideAndCell(double voxelSize)
    {
        if (voxelSize >= 0.9)
        {
            return (IndoorSmokeDefaults.SubdivideMetreVoxel, IndoorSmokeDefaults.CellFineVoxels);
        }

        if (voxelSize >= 0.45)
        {
            return (IndoorSmokeDefaults.SubdivideHalfMetreVoxel, IndoorSmokeDefaults.CellFineVoxels);
        }

        return (1u, IndoorSmokeDefaults.CellFineVoxels);
    }

    /// <summary>
    /// Computes a bounded overworld <c>VoxelPlace</c> box around <paramref name="anchorX"/>, <paramref name="anchorY"/>,
    /// <paramref name="anchorZ"/>. When <paramref name="blockAt"/> is supplied and a building cluster is found around the
    /// anchor, fits the box to the structure plus <see cref="IndoorSmokeDefaults.OverworldOutdoorMarginVoxels"/> of outdoor
    /// air so smoke vents cleanly out doorways and windows.
    /// </summary>
    internal static IndoorSmokeBox ForOverworldPoint(long anchorX, long anchorY, long anchorZ, Func<VoxelAddress, ushort>? blockAt = null)
    {
        (uint subdivide, uint cell) = ComputeSubdivideAndCell(TerrainConstants.VoxelSize);
        if (blockAt is not null)
        {
            long minX = anchorX, maxX = anchorX;
            long minY = anchorY, maxY = anchorY;
            long minZ = anchorZ, maxZ = anchorZ;
            int found = 0;

            for (int dy = -IndoorSmokeDefaults.StructureScanDown; dy <= IndoorSmokeDefaults.StructureScanUp; dy++)
            {
                long y = anchorY + dy;
                for (int dz = -IndoorSmokeDefaults.StructureScanRadius; dz <= IndoorSmokeDefaults.StructureScanRadius; dz++)
                {
                    long z = anchorZ + dz;
                    for (int dx = -IndoorSmokeDefaults.StructureScanRadius; dx <= IndoorSmokeDefaults.StructureScanRadius; dx++)
                    {
                        long x = anchorX + dx;
                        if (!IndoorSmokeMaterials.IsStructureEnvelopeBlock((BlockId)blockAt(new VoxelAddress(x, y, z))))
                        {
                            continue;
                        }

                        if (found == 0)
                        {
                            minX = maxX = x;
                            minY = maxY = y;
                            minZ = maxZ = z;
                        }
                        else
                        {
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                            if (z < minZ) minZ = z;
                            if (z > maxZ) maxZ = z;
                        }

                        found++;
                    }
                }
            }

            if (found >= 4)
            {
                int margin = IndoorSmokeDefaults.OverworldOutdoorMarginVoxels;
                int anchorMargin = IndoorSmokeDefaults.AnchorEmissionMarginVoxels;
                long boxMinX = Math.Min(minX - margin, anchorX - anchorMargin);
                long boxMaxX = Math.Max(maxX + margin, anchorX + anchorMargin);
                long boxMinY = Math.Min(minY - 2, anchorY - anchorMargin);
                long boxMaxY = Math.Max(maxY + margin, anchorY + anchorMargin);
                long boxMinZ = Math.Min(minZ - margin, anchorZ - anchorMargin);
                long boxMaxZ = Math.Max(maxZ + margin, anchorZ + anchorMargin);

                IndoorSmokeBox fitted = ClampAround(anchorX, anchorY, anchorZ, boxMinX, boxMaxX, boxMinY, boxMaxY, boxMinZ, boxMaxZ,
                    IndoorSmokeDefaults.OverworldMaxHorizontal, IndoorSmokeDefaults.OverworldMaxVertical, subdivide, cell);
                if (fitted.ContainsWithMargin(anchorX, anchorY, anchorZ, anchorMargin))
                {
                    return fitted;
                }
            }
        }

        return DefaultOverworldBox(anchorX, anchorY, anchorZ, subdivide, cell);
    }

    private static IndoorSmokeBox DefaultOverworldBox(long anchorX, long anchorY, long anchorZ, uint subdivide, uint cell)
    {
        long defaultMinX = anchorX - IndoorSmokeDefaults.OverworldDefaultHalfHorizontal;
        long defaultMinY = anchorY - IndoorSmokeDefaults.OverworldDefaultBelow;
        long defaultMinZ = anchorZ - IndoorSmokeDefaults.OverworldDefaultHalfHorizontal;
        uint defaultSizeX = (uint)((IndoorSmokeDefaults.OverworldDefaultHalfHorizontal * 2) + 1);
        uint defaultSizeY = (uint)(IndoorSmokeDefaults.OverworldDefaultBelow + IndoorSmokeDefaults.OverworldDefaultAbove + 1);
        uint defaultSizeZ = defaultSizeX;
        return new IndoorSmokeBox(defaultMinX, defaultMinY, defaultMinZ, defaultSizeX, defaultSizeY, defaultSizeZ, subdivide, cell);
    }

    /// <summary>
    /// Computes a bounded cave/dungeon <c>VoxelPlace</c> box around <paramref name="sessionPos"/> in session coordinates,
    /// optionally clamped to the separate space's layout bounds.
    /// </summary>
    internal static IndoorSmokeBox ForCavePoint(Vector3 sessionPos, double voxelSize, (Vector3 Min, Vector3 Max)? bounds = null)
    {
        double safeVoxel = voxelSize > 0.01 ? voxelSize : TerrainConstants.VoxelSize;
        (uint subdivide, uint cell) = ComputeSubdivideAndCell(safeVoxel);

        long anchorX = (long)Math.Floor(sessionPos.X / safeVoxel);
        long anchorY = (long)Math.Floor(sessionPos.Y / safeVoxel);
        long anchorZ = (long)Math.Floor(sessionPos.Z / safeVoxel);

        long halfH = Math.Max(4L, (long)Math.Round(IndoorSmokeDefaults.CaveHalfHorizontalMetres / safeVoxel));
        long below = Math.Max(2L, (long)Math.Round(IndoorSmokeDefaults.CaveBelowMetres / safeVoxel));
        long above = Math.Max(4L, (long)Math.Round(IndoorSmokeDefaults.CaveAboveMetres / safeVoxel));

        long minX = anchorX - halfH;
        long maxX = anchorX + halfH;
        long minY = anchorY - below;
        long maxY = anchorY + above;
        long minZ = anchorZ - halfH;
        long maxZ = anchorZ + halfH;

        if (bounds is (Vector3 low, Vector3 high))
        {
            long boundMinX = (long)Math.Floor(low.X / safeVoxel);
            long boundMaxX = (long)Math.Ceiling(high.X / safeVoxel) - 1;
            long boundMinY = (long)Math.Floor(low.Y / safeVoxel);
            long boundMaxY = (long)Math.Ceiling(high.Y / safeVoxel) - 1;
            long boundMinZ = (long)Math.Floor(low.Z / safeVoxel);
            long boundMaxZ = (long)Math.Ceiling(high.Z / safeVoxel) - 1;

            if (boundMaxX >= boundMinX)
            {
                minX = Math.Max(minX, boundMinX);
                maxX = Math.Min(maxX, boundMaxX);
                if (maxX < minX) (minX, maxX) = (boundMinX, boundMaxX);
            }

            if (boundMaxY >= boundMinY)
            {
                minY = Math.Max(minY, boundMinY);
                maxY = Math.Min(maxY, boundMaxY);
                if (maxY < minY) (minY, maxY) = (boundMinY, boundMaxY);
            }

            if (boundMaxZ >= boundMinZ)
            {
                minZ = Math.Max(minZ, boundMinZ);
                maxZ = Math.Min(maxZ, boundMaxZ);
                if (maxZ < minZ) (minZ, maxZ) = (boundMinZ, boundMaxZ);
            }
        }

        int maxH = Math.Max(8, (int)Math.Round(IndoorSmokeDefaults.CaveMaxHorizontalMetres / safeVoxel));
        int maxV = Math.Max(6, (int)Math.Round(IndoorSmokeDefaults.CaveMaxVerticalMetres / safeVoxel));
        return ClampAround(anchorX, anchorY, anchorZ, minX, maxX, minY, maxY, minZ, maxZ, maxH, maxV, subdivide, cell);
    }

    private static IndoorSmokeBox ClampAround(
        long anchorX, long anchorY, long anchorZ,
        long minX, long maxX, long minY, long maxY, long minZ, long maxZ,
        int maxHorizontal, int maxVertical, uint subdivide, uint cell)
    {
        (minX, maxX) = ClampAxis(anchorX, minX, maxX, maxHorizontal);
        (minY, maxY) = ClampAxis(anchorY, minY, maxY, maxVertical);
        (minZ, maxZ) = ClampAxis(anchorZ, minZ, maxZ, maxHorizontal);

        return new IndoorSmokeBox(
            minX,
            minY,
            minZ,
            (uint)Math.Max(1L, maxX - minX + 1L),
            (uint)Math.Max(1L, maxY - minY + 1L),
            (uint)Math.Max(1L, maxZ - minZ + 1L),
            subdivide,
            cell);
    }

    private static (long Min, long Max) ClampAxis(long anchor, long min, long max, int limit)
    {
        long span = max - min + 1L;
        if (span <= limit)
        {
            return (min, max);
        }

        long half = limit / 2L;
        long clampedMin = Math.Clamp(anchor - half, min, max - limit + 1L);
        return (clampedMin, clampedMin + limit - 1L);
    }
}
