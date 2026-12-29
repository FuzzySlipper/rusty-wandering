using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.Water;

/// <summary>
/// One sampled column of the coast grid (#12715): drawn ground height (matching the voxel isosurface and far field),
/// the drawn ground as it would stand without river cuts/banks, the rest water surface, whether the column is in a lake,
/// its nearest shaped river if within reach, and whether a continent region tile was still unbuilt (coarse fallback).
/// </summary>
internal readonly record struct CoastCell(
    double DrawnGround,
    double DrawnGroundWithoutRivers,
    double WaterSurface,
    bool InLake,
    NearRiver? River,
    bool Approximate);

/// <summary>
/// The world-space rectangle a coast grid covers (#12715): whole-world for regional maps, or a snapped streaming window
/// centered near the player on a large world / 551 km continent.
/// </summary>
internal readonly record struct CoastWindow(
    double CornerX,
    double CornerZ,
    int Width,
    int Length,
    float Spacing,
    bool WholeWorld)
{
    internal double MaxX => CornerX + ((Width - 1) * (double)Spacing);
    internal double MaxZ => CornerZ + ((Length - 1) * (double)Spacing);
    internal double CenterX => CornerX + (((Width - 1) * (double)Spacing) * 0.5d);
    internal double CenterZ => CornerZ + (((Length - 1) * (double)Spacing) * 0.5d);

    /// <summary>Whether the player has moved far enough from this streaming window's center to warrant recentering.</summary>
    internal bool NeedsRecenter(double x, double z) =>
        !WholeWorld && Math.Max(Math.Abs(x - CenterX), Math.Abs(z - CenterZ)) >= OceanCoast.RecenterStepMetres;
}

/// <summary>
/// Wandering's land as the Engine's sea wants it (<c>engine.Ocean.SetCoast</c>, #12715): how high the drawn ground stands
/// relative to sea level, and how much of the water at each grid point belongs to the sea (<see cref="Share"/>, 0..1).
/// <para>
/// Follows Crossroads' sea adoption rules (<c>docs/land.md</c>, <c>IslandCoast</c>):
/// <list type="bullet">
/// <item>Ground heights match the drawn voxel/far-field top face (<c>ContinuousHeight + GroundTopFace</c>), deepened smoothly
/// past <see cref="ShallowExactDepth"/> to <see cref="OpenSeaDepth"/> so long swell propagates realistically without
/// altering terrain generation fingerprints.</item>
/// <item>River mouths pass the riverless ground to <see cref="Bed"/> so the 8 m grid never builds a dry bank bar across a mouth,
/// and blend <see cref="Share"/> smoothly from 0 (inland river) to 1 (open sea).</item>
/// <item>Elevated lakes and rivers above sea level stay <c>Share == 0</c> and never flood from the coast border.</item>
/// <item>On regional maps (&lt;= 8 km) one grid covers the whole world; on continents a snapped streaming window follows the player,
/// returning <see cref="HasSea"/> = false immediately after a fast border pre-scan when wholly inland.</item>
/// </list>
/// Immutable once built; safe to read concurrently from <c>FarField</c> worker threads. Engine-free.
/// </para>
/// </summary>
internal sealed class OceanCoast
{
    /// <summary>Coast grid sample spacing in metres, matching the far heightfield cell size and Crossroads' IslandCoast.</summary>
    internal const float Spacing = 8f;

    /// <summary>Open-sea depth (metres) used for wave dispersion; shallow wading and surf zones keep exact drawn ground.</summary>
    internal const float OpenSeaDepth = 40f;

    /// <summary>Exact drawn bed is preserved down to this water depth (metres) where players wade and shore surf breaks.</summary>
    internal const double ShallowExactDepth = 1.0d;

    /// <summary>Maximum drawn sea depth in Wandering's generator (SeaSurface 2.0 minus MinimumTerrainHeight -2.0 + top face 1.0).</summary>
    internal const double MapSeaDepth = WaterRules.SeaSurface - (GenerationConstants.MinimumTerrainHeight + TerrainConstants.GroundTopFace);

    /// <summary>Smooth shelf drop-off exponent between <see cref="ShallowExactDepth"/> and <see cref="MapSeaDepth"/>.</summary>
    private const double DeepenExponent = 3.0d;

    /// <summary>Waves run up a beach at most this many metres above mean sea level and at most <see cref="BeachSteps"/> cells inland.</summary>
    internal const float RunsUp = 3f;
    private const int BeachSteps = 3;

    /// <summary>A river becomes full sea where the riverless beach beside it lies this many metres below sea level.</summary>
    private const double RiverMouthAllSeaDepth = 0.3d;

    /// <summary>A river standing at most this far above sea level has come down to the sea and may mingle with it across its banks.</summary>
    private const double RiverMouthLevelAllowance = 0.1d;

    /// <summary>Near/far river water starts dipping smoothly under the ocean at this share, reaching <see cref="MouthDipMetres"/> below sea level at share 1.</summary>
    internal const float MouthDipStartShare = 0.9f;
    internal const float MouthDipMetres = 3f;

    /// <summary>Worlds up to this side length (metres) build one whole-world coast grid; larger worlds stream a snapped window.</summary>
    internal const double WholeWorldLimitMetres = 8_192d;

    /// <summary>Streaming window center and half-extent snap to multiples of this (exact multiple of <see cref="Spacing"/>).</summary>
    internal const double WindowSnapMetres = 256d;

    /// <summary>Minimum streaming coast window half-extent (metres) in each direction.</summary>
    internal const double MinimumHalfExtentMetres = 2_560d;

    /// <summary>Chebyshev move distance (metres) from the current window center before scheduling a recenter build.</summary>
    internal const double RecenterStepMetres = 512d;

    /// <summary>Extra margin (metres) beyond the far-field reach so visible tiles remain covered until the next recenter completes.</summary>
    internal const double WindowMarginMetres = RecenterStepMetres + WindowSnapMetres;

    /// <summary>Minimum positive bed elevation given to elevated inland lakes/rivers so the Engine's sill flood never crosses them.</summary>
    private const float ElevatedInlandFloor = 0.5f;

    private readonly float[] bed;
    private readonly float[] share;

    private OceanCoast(CoastWindow window, float[] bed, float[] share, bool hasSea, bool approximate, double buildMilliseconds)
    {
        Window = window;
        this.bed = bed;
        this.share = share;
        HasSea = hasSea;
        Approximate = approximate;
        BuildMilliseconds = buildMilliseconds;
    }

    internal CoastWindow Window { get; }
    internal bool HasSea { get; }

    /// <summary>True when one or more continent region tiles inside the window were still unbuilt during sampling.</summary>
    internal bool Approximate { get; }

    internal double BuildMilliseconds { get; }
    internal Vector2 Corner => new((float)Window.CornerX, (float)Window.CornerZ);
    internal uint Width => (uint)Window.Width;
    internal uint Length => (uint)Window.Length;
    internal ReadOnlyMemory<float> Bed => bed;
    internal ReadOnlyMemory<float> Share => share;

    /// <summary>Plans the coast grid window for a world size, player world position, and far-field reach.</summary>
    internal static CoastWindow PlanWindow(double worldSizeMetres, double centerX, double centerZ, double farReachMetres)
    {
        if (worldSizeMetres <= WholeWorldLimitMetres)
        {
            double radius = worldSizeMetres * 0.5d;
            int side = (int)Math.Round(worldSizeMetres / Spacing) + 1;
            return new(-radius, -radius, side, side, Spacing, WholeWorld: true);
        }

        double halfExtent = Math.Ceiling(Math.Max(MinimumHalfExtentMetres, farReachMetres + WindowMarginMetres) / WindowSnapMetres) * WindowSnapMetres;
        double snappedX = Math.Round(centerX / WindowSnapMetres) * WindowSnapMetres;
        double snappedZ = Math.Round(centerZ / WindowSnapMetres) * WindowSnapMetres;
        int windowSide = (int)Math.Round((2.0d * halfExtent) / Spacing) + 1;
        return new(snappedX - halfExtent, snappedZ - halfExtent, windowSide, windowSide, Spacing, WholeWorld: false);
    }

    /// <summary>
    /// Deepens open-sea bed past <see cref="ShallowExactDepth"/> down to <c>-OpenSeaDepth</c> so long swell propagates
    /// realistically without changing terrain generation; dry land, shallow surf, and inland lakes keep exact drawn heights.
    /// </summary>
    internal static float DeepenBed(double rawBed, bool inLake)
    {
        double under = -rawBed;
        if (under <= ShallowExactDepth || inLake) return (float)rawBed;
        double t = Math.Clamp((under - ShallowExactDepth) / (MapSeaDepth - ShallowExactDepth), 0d, 1d);
        return (float)(rawBed - ((OpenSeaDepth - MapSeaDepth) * Math.Pow(t, DeepenExponent)));
    }

    /// <summary>How far river-mouth water dips beneath mean sea level as <paramref name="share"/> approaches 1, avoiding z-fighting.</summary>
    internal static float MouthDip(float share) =>
        share <= MouthDipStartShare ? 0f : MouthDipMetres * (float)Ease(MouthDipStartShare, 1.0d, share);

    /// <summary>
    /// Common sea-vs-inland ownership rule (#12715 R12715-1): returns how much of the liquid water at one column
    /// belongs to <c>engine.Ocean</c> (0..1) after respecting any winning overbank flood or raised inland surface.
    /// <para>
    /// <see cref="FindSea"/> assigns full static share onto dry coastal beaches (<c>0 &lt;= bed &lt; RunsUp</c>) so ocean
    /// waves can run up the shore. When an overbank flood, raised river stage, or elevated lake stands above the
    /// river-mouth sea allowance (or wins on a coastal bank at or above calm sea level), the raised inland surface
    /// owns the column (<c>0</c>) so <see cref="WaterSurfaces"/>, <see cref="FarField"/>, and
    /// <see cref="TerrainWorld.WaveState"/> never omit, dip, or replace it with sea level. Once the flood recedes,
    /// normal sea and mouth coverage resumes.
    /// </para>
    /// </summary>
    internal static float EffectiveSeaShare(float rawShare, WaterBody body, double waterTop, double drawnGround, bool frozen)
    {
        if (frozen || rawShare <= 0f || body == WaterBody.None) return 0f;
        if (body == WaterBody.Sea) return rawShare;
        if (waterTop > WaterRules.SeaSurface + RiverMouthLevelAllowance) return 0f;
        if (body == WaterBody.Lake && waterTop > WaterRules.SeaSurface) return 0f;
        if (drawnGround >= WaterRules.SeaSurface && waterTop > WaterRules.SeaSurface) return 0f;
        return rawShare;
    }

    /// <summary>Builds a coast grid for a live <see cref="TerrainRecipe"/> over <paramref name="window"/>.</summary>
    internal static OceanCoast Build(TerrainRecipe recipe, CoastWindow window)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        long radius = recipe.Radius;
        return Build(window, (x, z) =>
        {
            if (Math.Abs(x) > radius || Math.Abs(z) > radius)
            {
                return new(WaterRules.SeaSurface - OpenSeaDepth, WaterRules.SeaSurface - OpenSeaDepth, WaterRules.SeaSurface,
                    InLake: false, River: null, Approximate: false);
            }

            (double drawnGround, MapSample geography, bool approximate) = recipe.CoastSampleAt(x, z);
            double waterSurface = WaterRules.Surface(geography);
            NearRiver? river = drawnGround > WaterRules.SeaSurface + RunsUp ? null : recipe.RiverNear(x, z);
            double withoutRivers = river is null ? drawnGround : recipe.DrawnGroundWithoutRiversAt(x, z);
            return new(drawnGround, withoutRivers, waterSurface, geography.InLake, river, approximate);
        });
    }

    /// <summary>Builds a coast grid from a pure column sampler (used by live terrain and unit tests alike).</summary>
    internal static OceanCoast Build(CoastWindow window, Func<double, double, CoastCell> sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        long started = Stopwatch.GetTimestamp();
        int width = window.Width, length = window.Length;
        double spacing = window.Spacing;
        double cornerX = window.CornerX, cornerZ = window.CornerZ;

        // Fast border pre-scan: because both FindSea and the Engine's sill flood start at the four edges of the coast grid,
        // a window whose border has no open sea cannot contain sea anywhere inside it. Skip allocating full 8 m arrays inland.
        bool borderHasSea = false;
        bool borderApproximate = false;
        for (int i = 0; i < width && !borderHasSea; i++)
        {
            CheckBorder(cornerX + (i * spacing), cornerZ);
            if (!borderHasSea) CheckBorder(cornerX + (i * spacing), cornerZ + ((length - 1) * spacing));
        }
        for (int j = 1; j < length - 1 && !borderHasSea; j++)
        {
            CheckBorder(cornerX, cornerZ + (j * spacing));
            if (!borderHasSea) CheckBorder(cornerX + ((width - 1) * spacing), cornerZ + (j * spacing));
        }

        if (!borderHasSea)
        {
            return new(window, [], [], hasSea: false, approximate: borderApproximate,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        void CheckBorder(double x, double z)
        {
            CoastCell cell = sample(x, z);
            borderApproximate |= cell.Approximate;
            if (IsInlandWater(cell)) return;
            double rawBed = (cell.River is null ? cell.DrawnGround : cell.DrawnGroundWithoutRivers) - WaterRules.SeaSurface;
            if (rawBed < 0d) borderHasSea = true;
        }

        int count = width * length;
        float[] bed = new float[count];
        float[] share = new float[count];
        bool[] inland = new bool[count];
        float[] mouth = new float[count];
        int approximateCount = borderApproximate ? 1 : 0;

        Parallel.For(0, length, j =>
        {
            bool rowApproximate = false;
            double z = cornerZ + (j * spacing);
            int row = j * width;
            for (int i = 0; i < width; i++)
            {
                double x = cornerX + (i * spacing);
                int at = row + i;
                CoastCell cell = sample(x, z);
                rowApproximate |= cell.Approximate;
                bool isInland = IsInlandWater(cell);
                inland[at] = isInland;
                double rawBed = (cell.River is null ? cell.DrawnGround : cell.DrawnGroundWithoutRivers) - WaterRules.SeaSurface;
                // Keep elevated lakes and upstream rivers positive in bed so the Engine's sill BFS never floods through them.
                bed[at] = isInland
                    ? MathF.Max((float)rawBed, MathF.Max(ElevatedInlandFloor, (float)(cell.WaterSurface - WaterRules.SeaSurface)))
                    : DeepenBed(rawBed, cell.InLake);
                if (isInland)
                {
                    mouth[at] = 0f;
                }
                else if (cell.River is not NearRiver near)
                {
                    mouth[at] = 1f;
                }
                else
                {
                    double fromDepth = Ease(0d, RiverMouthAllSeaDepth, -rawBed);
                    double fromChannel = near.WaterSurface > WaterRules.SeaSurface + RiverMouthLevelAllowance
                        ? 0d
                        : Ease(near.HalfWidth, near.HalfWidth + spacing, near.Distance);
                    mouth[at] = (float)Math.Max(fromDepth, fromChannel);
                }
            }

            if (rowApproximate) Interlocked.Increment(ref approximateCount);
        });

        int reachedCount = FindSea(width, length, bed, inland, share);
        bool hasAnyShare = false;
        for (int at = 0; at < count; at++)
        {
            share[at] *= mouth[at];
            if (share[at] > 0f) hasAnyShare = true;
        }

        double elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (reachedCount == 0 || !hasAnyShare)
        {
            return new(window, [], [], hasSea: false, approximate: approximateCount > 0, elapsedMs);
        }

        return new(window, bed, share, hasSea: true, approximate: approximateCount > 0, elapsedMs);
    }

    /// <summary>Bilinear sea share (0..1) at any world coordinate, matching the Engine's <c>ocean.wgsl</c> interpolation.</summary>
    internal float ShareAt(double x, double z)
    {
        if (!HasSea || share.Length == 0) return 0f;
        int width = Window.Width, length = Window.Length;
        double gx = Math.Clamp((x - Window.CornerX) / Window.Spacing, 0d, width - 1);
        double gz = Math.Clamp((z - Window.CornerZ) / Window.Spacing, 0d, length - 1);
        int i = Math.Min((int)gx, width - 2);
        int j = Math.Min((int)gz, length - 2);
        int at = (j * width) + i;
        float u = (float)(gx - i), v = (float)(gz - j);
        return float.Lerp(
            float.Lerp(share[at], share[at + 1], u),
            float.Lerp(share[at + width], share[at + width + 1], u),
            v);
    }

    /// <summary>Bilinear bed height above sea level at any world coordinate (for diagnostics and tests).</summary>
    internal float BedAt(double x, double z)
    {
        if (!HasSea || bed.Length == 0) return float.NaN;
        int width = Window.Width, length = Window.Length;
        double gx = Math.Clamp((x - Window.CornerX) / Window.Spacing, 0d, width - 1);
        double gz = Math.Clamp((z - Window.CornerZ) / Window.Spacing, 0d, length - 1);
        int i = Math.Min((int)gx, width - 2);
        int j = Math.Min((int)gz, length - 2);
        int at = (j * width) + i;
        float u = (float)(gx - i), v = (float)(gz - j);
        return float.Lerp(
            float.Lerp(bed[at], bed[at + 1], u),
            float.Lerp(bed[at + width], bed[at + width + 1], u),
            v);
    }

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"sea={HasSea} grid={Window.Width}x{Window.Length}@{Window.Spacing:F0}m corner={Window.CornerX:F0},{Window.CornerZ:F0}{(Window.WholeWorld ? " whole" : " window")}{(Approximate ? " approx" : "")} buildMs={BuildMilliseconds:F1}");

    private static bool IsInlandWater(CoastCell cell)
    {
        if (cell.WaterSurface <= cell.DrawnGround) return false;
        return cell.InLake
            ? cell.WaterSurface > WaterRules.SeaSurface
            : cell.WaterSurface > WaterRules.SeaSurface + RiverMouthLevelAllowance;
    }

    /// <summary>
    /// Floods the sea inward from all four borders over open-sea columns (<c>bed &lt; 0 &amp;&amp; !inland</c>),
    /// then steps <see cref="BeachSteps"/> cells up onto the dry beach (<c>0 &lt;= bed &lt; RunsUp &amp;&amp; !inland</c>).
    /// </summary>
    private static int FindSea(int width, int length, float[] bed, bool[] inland, float[] share)
    {
        int[] reached = new int[share.Length];
        int count = 0;

        bool IsDeep(int at) => bed[at] < 0f && !inland[at];
        bool IsBeach(int at) => bed[at] >= 0f && bed[at] < RunsUp && !inland[at];

        void Reach(int at, Func<int, bool> allowed)
        {
            if (share[at] > 0f || !allowed(at)) return;
            share[at] = 1f;
            reached[count++] = at;
        }

        void Beside(int at, Func<int, bool> allowed)
        {
            int i = at % width, j = at / width;
            if (i > 0) Reach(at - 1, allowed);
            if (i < width - 1) Reach(at + 1, allowed);
            if (j > 0) Reach(at - width, allowed);
            if (j < length - 1) Reach(at + width, allowed);
        }

        for (int i = 0; i < width; i++)
        {
            Reach(i, IsDeep);
            Reach(((length - 1) * width) + i, IsDeep);
        }
        for (int j = 1; j < length - 1; j++)
        {
            Reach(j * width, IsDeep);
            Reach((j * width) + width - 1, IsDeep);
        }

        int begins = 0;
        while (begins < count) Beside(reached[begins++], IsDeep);

        begins = 0;
        for (int step = 0; step < BeachSteps; step++)
        {
            for (int end = count; begins < end; begins++) Beside(reached[begins], IsBeach);
        }

        return count;
    }

    private static double Ease(double start, double end, double value)
    {
        double t = Math.Clamp((value - start) / (end - start), 0d, 1d);
        return t * t * (3d - (2d * t));
    }
}
