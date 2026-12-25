namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// What a lake is: a long valley drowned behind a rock sill, a round basin that fills and spills, a closed
/// dry basin holding a salt lake or a playa, or the design's own.
/// </summary>
internal enum LakeKind { Valley, Basin, Salt, Playa, Designed }

/// <summary>
/// A lake on the map lattice (#9876): the nodes under its surface, its level, the spill level its basin
/// holds to, whether it is closed (evaporation takes its inflow before it fills), where it spills, and
/// how its area grows with its level (for routing a lake as storage, #9878).
/// </summary>
internal sealed record Lake(
    int Id,
    LakeKind Kind,
    string Name,
    int[] Nodes,
    int[] Basin,
    double Level,
    double Spill,
    bool Closed,
    int Outlet,
    double AreaSquareKilometres,
    double MaximumDepth,
    double InflowFlow,
    double EvaporationMetres,
    (double Level, double AreaSquareKilometres)[] LevelArea);

/// <summary>Plain description of a named caller-asked lake area in map units (-1..1) for classifying found lakes.</summary>
internal readonly record struct NamedLakeArea(string Name, double U, double V, double Radius);

/// <summary>
/// Lakes (#9876). Erosion fills every depression as it works, so the land it leaves holds no lake; lakes
/// are dug after it (<see cref="MapSimulation"/>) - valleys drowned behind a sill of hard rock, closed basins in dry country and
/// those a design asks for - and the digging is kept in the saved elevation. Everything else about a
/// lake is found again from the saved fields whenever a map is built: its basin is the hollow the fill
/// fills, and a closed basin finds its own level where its inflow balances evaporation from its
/// surface (a salt lake; a playa if that leaves little of the basin wet); otherwise it fills and spills
/// and its river runs on. Nothing about a lake is saved but the hollow.
/// </summary>
internal static class MapLakes
{
    /// <summary>A hollow is a lake's basin where the fill stands this deep over it at its deepest; erosion's own pits are shallower (at most about 4 m).</summary>
    internal const double LeastDepth = 8;

    /// <summary>Where the fill stands less than this over the ground, it is shore, not basin.</summary>
    private const double ShoreDepth = 0.5;

    /// <summary>Open-water evaporation in metres a year: this much plus this much more at the warm end of the climate's temperature (0 polar, 1 tropical).</summary>
    private const double EvaporationBase = 0.3, EvaporationHeat = 1.7;

    /// <summary>A closed lake covering less than this share of its basin is a playa: mostly a dry salt flat.</summary>
    private const double PlayaShare = 0.25;

    private const double SecondsPerYear = 365.25 * 24 * 3600;
    private const int LevelSteps = 8;
    private const int BalanceSteps = 40;

    /// <summary>
    /// The lakes a map holds, from its saved fields: each hollow deep enough to be a basin, filled to its
    /// spill unless its inflow (the saved discharge into it) is less than evaporation from its surface,
    /// when it stands at the level where they balance.
    /// <para>
    /// <paramref name="sinks"/> are the nodes the discharge was routed into and stopped at (the closed lakes'
    /// nodes, #9876 review): a basin holding some takes in the sum of their discharges - each its own
    /// catchment, none counted twice - while one holding none drains through its largest.
    /// </para>
    /// </summary>
    internal static IReadOnlyList<Lake> Find(MapGrid grid, IReadOnlyList<float> elevation, IReadOnlyList<float> discharge,
        IReadOnlyList<float> temperature, ContinentDesign? design = null, IReadOnlySet<int>? sinks = null) =>
        FindNamed(grid, elevation, discharge, temperature, NamedFrom(design), sinks);

    /// <summary>The lakes a design asks for, which keep its names for them.</summary>
    internal static NamedLakeArea[] NamedFrom(ContinentDesign? design) =>
        design is null ? [] : [.. design.Lakes.Select(lake => new NamedLakeArea(lake.Name, lake.At[0], lake.At[1], lake.Radius))];

    internal static IReadOnlyList<Lake> FindNamed(MapGrid grid, IReadOnlyList<float> elevation, IReadOnlyList<float> discharge,
        IReadOnlyList<float> temperature, IReadOnlyList<NamedLakeArea>? namedLakes, IReadOnlySet<int>? sinks = null)
    {
        double[] raw = new double[grid.Count];
        for (int i = 0; i < grid.Count; i++) raw[i] = elevation[i];
        double[] filled = (double[])raw.Clone();
        MapFlow.Fill(grid, filled, MapFlow.Outlets(grid, raw), MapFlow.FillGradient);
        double cellKm2 = grid.Spacing * grid.Spacing / 1e6;
        List<Lake> lakes = [];
        foreach (int[] basin in Basins(grid, raw, filled))
        {
            double spill = basin.Max(n => filled[n]);
            double Area(double level) => basin.Count(n => raw[n] < level) * cellKm2;
            int[] stopped = sinks is null ? [] : [.. basin.Where(sinks.Contains)];
            double catchment = (stopped.Length > 0 ? stopped.Sum(n => (double)discharge[n]) : basin.Max(n => discharge[n])) * cellKm2;
            double inflow = WaterBudget.Flow(catchment);
            double evaporation = EvaporationBase + (EvaporationHeat * basin.Average(n => temperature[n]));
            double Loss(double level) => evaporation * Area(level) * 1e6 / SecondsPerYear;
            double bed = basin.Min(n => raw[n]);
            bool closed = inflow < Loss(spill);
            double level = spill;
            if (closed)
            {
                double low = bed, high = spill;
                for (int k = 0; k < BalanceSteps; k++)
                {
                    double mid = (low + high) / 2;
                    if (Loss(mid) > inflow) high = mid;
                    else low = mid;
                }

                level = low;
            }

            int[] wet = [.. basin.Where(n => raw[n] < level)];
            if (wet.Length == 0) continue;
            int lowest = basin.MinBy(n => raw[n]);
            NamedLakeArea? matched = FindNamedLake(grid, namedLakes, lowest);
            LakeKind kind = matched is not null ? LakeKind.Designed
                : closed ? (Area(level) < PlayaShare * Area(spill) ? LakeKind.Playa : LakeKind.Salt)
                : Elongation(grid, wet) >= ValleyElongation ? LakeKind.Valley : LakeKind.Basin;
            string name = matched?.Name ?? "";
            (double, double)[] levels = [.. Enumerable.Range(0, LevelSteps + 1).Select(k =>
            {
                double l = bed + ((spill - bed) * k / LevelSteps);
                return (l, Area(l));
            })];
            lakes.Add(new(lakes.Count, kind, name, wet, basin, level, spill, closed, closed ? -1 : SpillNode(grid, basin, raw, spill),
                Area(level), level - bed, inflow, evaporation, levels));
        }

        return lakes;
    }

    /// <summary>Routing outlets with the given sinks (the closed lakes' nodes): their water goes no farther.</summary>
    internal static bool[] Outlets(MapGrid grid, IReadOnlyList<double> height, IEnumerable<int> sinks)
    {
        bool[] outlet = MapFlow.Outlets(grid, height);
        foreach (int node in sinks) outlet[node] = true;
        return outlet;
    }

    /// <summary>The closed lakes' nodes, for checking two findings route alike.</summary>
    internal static HashSet<int> ClosedNodes(IReadOnlyList<Lake> lakes) => [.. lakes.Where(l => l.Closed).SelectMany(l => l.Nodes)];

    /// <summary>Connected hollows where the fill stands over the ground, kept where it stands deep enough to be a lake's basin.</summary>
    private static List<int[]> Basins(MapGrid grid, double[] raw, double[] filled)
    {
        List<int[]> basins = [];
        bool[] seen = new bool[grid.Count];
        for (int i = 0; i < grid.Count; i++)
        {
            if (seen[i] || filled[i] - raw[i] < ShoreDepth) continue;
            List<int> basin = [];
            Queue<int> open = new();
            open.Enqueue(i);
            seen[i] = true;
            double deepest = 0;
            while (open.Count > 0)
            {
                int c = open.Dequeue();
                basin.Add(c);
                deepest = Math.Max(deepest, filled[c] - raw[c]);
                for (int k = 0; k < 8; k++)
                {
                    int n = grid.Neighbour(c, k);
                    if (n < 0 || seen[n] || filled[n] - raw[n] < ShoreDepth) continue;
                    seen[n] = true;
                    open.Enqueue(n);
                }
            }

            if (deepest >= LeastDepth) basins.Add([.. basin.Order()]);
        }

        return basins;
    }

    /// <summary>Where a full basin spills: the lowest node beside it.</summary>
    private static int SpillNode(MapGrid grid, int[] basin, double[] raw, double spill)
    {
        HashSet<int> inside = [.. basin];
        int best = -1;
        double lowest = double.MaxValue;
        foreach (int node in basin)
            for (int k = 0; k < 8; k++)
            {
                int n = grid.Neighbour(node, k);
                if (n < 0 || inside.Contains(n) || raw[n] >= lowest) continue;
                lowest = raw[n];
                best = n;
            }

        return best;
    }

    /// <summary>A lake at least this many times longer than it is wide fills a valley; a rounder one fills a basin.</summary>
    private const double ValleyElongation = 2;

    /// <summary>How elongated a set of nodes is: the ratio of its principal spreads.</summary>
    private static double Elongation(MapGrid grid, int[] nodes)
    {
        if (nodes.Length < 3) return 1;
        double mx = nodes.Average(n => grid.X(n)), mz = nodes.Average(n => grid.Z(n));
        double xx = nodes.Average(n => Math.Pow(grid.X(n) - mx, 2)), zz = nodes.Average(n => Math.Pow(grid.Z(n) - mz, 2));
        double xz = nodes.Average(n => (grid.X(n) - mx) * (grid.Z(n) - mz));
        double mean = (xx + zz) / 2, spread = Math.Sqrt((((xx - zz) / 2) * ((xx - zz) / 2)) + (xz * xz));
        double major = mean + spread, minor = Math.Max(mean - spread, 1e-9);
        return Math.Sqrt(major / minor);
    }

    private static NamedLakeArea? FindNamedLake(MapGrid grid, IReadOnlyList<NamedLakeArea>? namedLakes, int node)
    {
        if (namedLakes is null) return null;
        for (int i = 0; i < namedLakes.Count; i++)
        {
            NamedLakeArea lake = namedLakes[i];
            if (Math.Sqrt(Math.Pow((grid.X(node) / grid.Radius) - lake.U, 2) + Math.Pow((grid.Z(node) / grid.Radius) - lake.V, 2)) <= lake.Radius)
                return lake;
        }

        return null;
    }
}
