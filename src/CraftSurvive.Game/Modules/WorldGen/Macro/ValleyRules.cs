namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// River valleys on a continent (#11271; Patch chose options A and D on board thread den-01M8NHX29RKBT4426PJRGZGPPJ,
/// 2026-11-30). The census before it (Den evidence/valleys-glacial-assessment) found river valleys a median 51 m deep,
/// ranges as smooth swells, and no valley 250 m deep running 15 km: the walked ground could cut only the region relief's
/// ruggedness below the kilometre continent (<see cref="RegionRelief.LimitIncision"/>), the continent eroded mostly on a
/// 2 km lattice, and range rock resisted erosion most where rivers run. This holds the rules that open valleys:
/// <list type="bullet">
/// <item><b>Valley depth</b> (<see cref="AllowedDepth"/>): how far the walked drainage's river may stand below the
/// continent, growing with the land's relief about it and the river's catchment.</item>
/// <item><b>Valley sides</b> (<see cref="Envelope"/>): from each river a region tile's ground may stand no higher than
/// the river's surface plus a side slope times the distance, so a deep river lies in a valley, not a slot.</item>
/// <item><b>Softer valley rock</b> (<see cref="ValleyShare"/>): hard rock's resistance is lifted where much water runs.</item>
/// <item><b>Snowmelt</b> (<see cref="MeltWeight"/>): a cold catchment's melt floods cut harder than rain over the year.</item>
/// </list>
/// </summary>
internal static class ValleyRules
{
    /// <summary>The land's relief about a river is read over this many metres either side of it.</summary>
    internal const double ReliefReachMetres = 3000;
    /// <summary>A river may stand this share of that relief below the continent once its catchment is large.</summary>
    internal const double ReliefShare = 0.45;
    /// <summary>The relief share grows from nothing at the first catchment (km²) to whole at the second.</summary>
    internal const double ReliefFromKm2 = 2, ReliefFullKm2 = 200;
    /// <summary>A large river cuts this deep into level land at the reference catchment (km²), growing by the exponent.</summary>
    internal const double RiverMetres = 25, RiverReferenceKm2 = 1000, RiverExponent = 0.4;
    /// <summary>No river stands deeper than this below the continent.</summary>
    internal const double DeepestMetres = 900;

    /// <summary>A valley side's slope (rise over run): from the gentlest, growing with the region's ruggedness (metres), to the steepest.</summary>
    internal const double GentlestSide = 0.12, SidePerRuggedMetre = 1.0 / 1200, SteepestSide = 0.5;

    /// <summary>
    /// The walked drainage opens its valleys on this share of the region tiles' side slope, so its rivers lie a little below
    /// the valley sides the tiles open, never on them.
    /// </summary>
    internal const double DrainageSideShare = 0.8;
    /// <summary>A region tile's valley side takes no node within this distance of a river (m) below the river's surface.</summary>
    internal const double BankGuardMetres = 64;
    /// <summary>A drainage node seeds the valley envelope where at least this catchment (km²) runs through it.</summary>
    internal const double SeedKm2 = 1;

    /// <summary>Hard rock gives way along rivers whose catchment (km²) passes the first, wholly by the second.</summary>
    internal const double SoftFromKm2 = MapErosion.DefaultValleyRockFromKm2, SoftFullKm2 = MapErosion.DefaultValleyRockFullKm2;

    /// <summary>A catchment all of snow erodes this much more per unit of rain-weighted area (at <see cref="ValleyRecipe.Snowmelt"/> 1).</summary>
    internal const double MeltBoost = 0.6;
    /// <summary>Precipitation falls all as snow at or below the first mean temperature (0 polar .. 1 tropical), none at the second.</summary>
    internal const double AllSnowTemperature = 0.18, NoSnowTemperature = 0.42;

    /// <summary>How far below the continent's surface a river of this catchment may stand amid this much relief (metres).</summary>
    internal static double AllowedDepth(double reliefMetres, double catchmentKm2, double strength)
    {
        if (strength <= 0 || catchmentKm2 <= 0) return 0;
        double share = Ramp(catchmentKm2, ReliefFromKm2, ReliefFullKm2);
        double river = RiverMetres * Math.Pow(catchmentKm2 / RiverReferenceKm2, RiverExponent);
        return strength * Math.Min(DeepestMetres, (ReliefShare * Math.Max(0, reliefMetres) * share) + river);
    }

    /// <summary>How far a hard rock's resistance is lifted along a river of this catchment (0 to 1, before the recipe's share).</summary>
    internal static double ValleyShare(double catchmentKm2) => MapErosion.ValleyRockShare(catchmentKm2, SoftFromKm2, SoftFullKm2);

    /// <summary>The share of the year's precipitation that falls as snow at a mean temperature.</summary>
    internal static double SnowShare(double temperature) =>
        MapNoise.Smooth(Math.Clamp((NoSnowTemperature - temperature) / (NoSnowTemperature - AllSnowTemperature), 0, 1));

    /// <summary>The weight erosion gives a node's rain at a mean temperature: 1, more where it falls as snow.</summary>
    internal static double MeltWeight(double temperature, double strength) => 1 + (strength * MeltBoost * SnowShare(temperature));

    /// <summary>A valley side's slope where the region's ruggedness (its incision depth, metres) is this.</summary>
    internal static double SideSlope(double ruggedMetres) => Math.Clamp(GentlestSide + (ruggedMetres * SidePerRuggedMetre), GentlestSide, SteepestSide);

    /// <summary>
    /// The valley envelope over a lattice: for each node, the lowest of every seed's height plus the side slope integrated
    /// along the cheapest path to it (8-neighbour chamfer, two sweeps each way). Unseeded nodes out of every seed's reach
    /// stay at positive infinity. <paramref name="seed"/> holds a river surface or NaN; <paramref name="slope"/> each node's
    /// side slope.
    /// </summary>
    internal static double[] Envelope(MapGrid grid, double[] seed, double[] slope)
    {
        int side = grid.Side, count = grid.Count;
        double spacing = grid.Spacing, diagonal = spacing * Math.Sqrt(2);
        double[] e = new double[count];
        for (int i = 0; i < count; i++) e[i] = double.IsNaN(seed[i]) ? double.PositiveInfinity : seed[i];

        void Relax(int i, int n, double length)
        {
            double via = e[n] + (0.5 * (slope[i] + slope[n]) * length);
            if (via < e[i]) e[i] = via;
        }

        for (int round = 0; round < 2; round++)
        {
            for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                int i = (z * side) + x;
                if (x > 0) Relax(i, i - 1, spacing);
                if (z > 0)
                {
                    Relax(i, i - side, spacing);
                    if (x > 0) Relax(i, i - side - 1, diagonal);
                    if (x < side - 1) Relax(i, i - side + 1, diagonal);
                }
            }

            for (int z = side - 1; z >= 0; z--)
            for (int x = side - 1; x >= 0; x--)
            {
                int i = (z * side) + x;
                if (x < side - 1) Relax(i, i + 1, spacing);
                if (z < side - 1)
                {
                    Relax(i, i + side, spacing);
                    if (x < side - 1) Relax(i, i + side + 1, diagonal);
                    if (x > 0) Relax(i, i + side - 1, diagonal);
                }
            }
        }

        return e;
    }

    /// <summary>
    /// The relief over a lattice: each node's highest minus lowest value within <paramref name="reach"/> nodes along each axis
    /// (a square window), from separable running extremes.
    /// </summary>
    internal static double[] Relief(MapGrid grid, double[] values, int reach)
    {
        int side = grid.Side;
        double[] rowMax = new double[values.Length], rowMin = new double[values.Length];
        Parallel.For(0, side, z => Extremes(values, rowMax, rowMin, z * side, 1, side, reach));
        double[] max = new double[values.Length], min = new double[values.Length];
        double[] scratchMin = new double[values.Length];
        Parallel.For(0, side, x =>
        {
            Extremes(rowMax, max, scratchMin, x, side, side, reach, wantMin: false);
            Extremes(rowMin, scratchMin, min, x, side, side, reach, wantMax: false);
        });
        double[] relief = new double[values.Length];
        for (int i = 0; i < relief.Length; i++) relief[i] = max[i] - min[i];
        return relief;
    }

    /// <summary>Running maximum and minimum over a window along one line of a lattice (monotonic queues).</summary>
    private static void Extremes(double[] source, double[] max, double[] min, int start, int stride, int length, int reach,
        bool wantMax = true, bool wantMin = true)
    {
        int[] high = new int[length], low = new int[length];
        int hHead = 0, hTail = 0, lHead = 0, lTail = 0, next = 0;
        for (int k = 0; k < length; k++)
        {
            // Bring in every sample up to k + reach.
            for (; next < length && next <= k + reach; next++)
            {
                double v = source[start + (next * stride)];
                while (hTail > hHead && source[start + (high[hTail - 1] * stride)] <= v) hTail--;
                high[hTail++] = next;
                while (lTail > lHead && source[start + (low[lTail - 1] * stride)] >= v) lTail--;
                low[lTail++] = next;
            }

            while (high[hHead] < k - reach) hHead++;
            while (low[lHead] < k - reach) lHead++;
            if (wantMax) max[start + (k * stride)] = source[start + (high[hHead] * stride)];
            if (wantMin) min[start + (k * stride)] = source[start + (low[lHead] * stride)];
        }
    }

    private static double Ramp(double catchmentKm2, double fromKm2, double fullKm2) =>
        WorldMap.Smooth(Math.Clamp(Math.Log(catchmentKm2 / fromKm2) / Math.Log(fullKm2 / fromKm2), 0, 1));
}
