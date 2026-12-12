namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>The river nearest a point, resolved for local terrain; Reach is its id in the drainage's water network (#9878), or -1.</summary>
/// <summary>
/// The nearest river to a point: how far its centre line is, its surface, half width, depth and bank there,
/// the walked network's reach (#9878), and which way it runs (a unit vector downstream, #9879).
/// </summary>
/// <remarks>
/// Water is the share of the channel's depth its water fills (#11330): 1 for a river, 0 over a dry bed whose stream has sunk
/// into limestone. The surface, half width and depth stay the channel's, so a dry stretch keeps its bed and banks.
/// </remarks>
internal readonly record struct RiverInfluence(double Distance, double Surface, double HalfWidth, double Depth, double Bank, int Reach = -1,
    double DownX = 0, double DownZ = 0, double Water = 1)
{
    internal bool InChannel => Distance < HalfWidth;

    /// <summary>Whether water stands in the channel here: a dry stretch has a bed and no river.</summary>
    internal bool Runs => Water > 0;

    /// <summary>The water's surface in the channel (#11330): the channel's own where it runs full, sinking to the bed's lowest as it dwindles.</summary>
    internal double WaterSurface => Surface - (Depth * (1 - Water));
}

/// <summary>
/// Rivers as continuous curves rather than node-to-node segments. Reaches are traced down the
/// saved drainage between confluences, smoothed, then given a seeded meander whose amplitude
/// grows with channel width and fades on steep reaches and at both ends, so confluences and
/// mouths stay joined. The water surface is interpolated from filled node heights, so it is
/// monotone downstream by construction.
/// </summary>
internal sealed class MapRivers
{
    /// <summary>Rain-weighted catchment, in square kilometres, at which a channel appears.</summary>
    internal const double SourceCatchment = 1.0;
    private const double MinimumBank = 5;
    private const double BankPerHalfWidth = 2;
    private const double QuietBanks = 2.5;
    private const double BucketSize = 32;

    private readonly RiverPoint[][] reaches;
    private readonly int[] ids;
    private readonly (int Reach, int Segment)[] entries;
    private readonly Dictionary<long, (int Start, int Count)> buckets;

    private MapRivers(RiverPoint[][] reaches, int[]? ids = null)
    {
        this.reaches = reaches;
        this.ids = ids ?? [.. Enumerable.Repeat(-1, reaches.Length)];
        Dictionary<long, List<(int, int)>> lists = [];
        for (int r = 0; r < reaches.Length; r++)
        for (int s = 0; s + 1 < reaches[r].Length; s++)
        {
            RiverPoint a = reaches[r][s], b = reaches[r][s + 1];
            double reach = Math.Max(a.HalfWidth, b.HalfWidth) + QuietBanks * Math.Max(Bank(a.HalfWidth), Bank(b.HalfWidth));
            long x0 = Cell(Math.Min(a.X, b.X) - reach), x1 = Cell(Math.Max(a.X, b.X) + reach);
            long z0 = Cell(Math.Min(a.Z, b.Z) - reach), z1 = Cell(Math.Max(a.Z, b.Z) + reach);
            for (long cz = z0; cz <= z1; cz++)
            for (long cx = x0; cx <= x1; cx++)
            {
                long key = Key(cx, cz);
                if (!lists.TryGetValue(key, out List<(int, int)>? list)) lists[key] = list = [];
                list.Add((r, s));
            }
        }
        buckets = new(lists.Count);
        List<(int, int)> flat = [];
        foreach ((long key, List<(int, int)> list) in lists.OrderBy(pair => pair.Key))
        {
            buckets[key] = (flat.Count, list.Count);
            flat.AddRange(list);
        }
        entries = [.. flat];
    }

    internal IReadOnlyList<RiverPoint[]> Reaches => reaches;

    internal static double Bank(double halfWidth) => Math.Max(MinimumBank, BankPerHalfWidth * halfWidth);
    internal static double QuietDistance(double halfWidth) => halfWidth + QuietBanks * Bank(halfWidth);

    internal static double CatchmentSquareKilometres(MapGrid grid, double discharge) => discharge * grid.Spacing * grid.Spacing / 1e6;

    internal static MapRivers Empty { get; } = new([]);

    internal static MapRivers Extract(MapGrid grid, MapFlow flow, float[] elevation, float[] discharge, ulong seed)
    {
        List<int[]> paths = Trace(grid, flow, elevation, discharge, MapScale.For(grid).SourceCatchment);
        return new([.. paths.Select((path, index) => Shape(grid, path, elevation, discharge, seed, index))]);
    }

    /// <summary>Rivers from already-shaped reaches, such as a region's share of a continent's drainage (#9550).</summary>
    internal static MapRivers FromReaches(IEnumerable<RiverPoint[]> reaches) => new([.. reaches]);

    /// <summary>Rivers from shaped reaches that keep their ids in the drainage's water network (#9878).</summary>
    internal static MapRivers FromReaches(IReadOnlyList<(int Id, RiverPoint[] Points)> reaches) =>
        new([.. reaches.Select(r => r.Points)], [.. reaches.Select(r => r.Id)]);

    /// <summary>
    /// The node paths of every reach, between confluences, in a stable upstream-first order: a reach's
    /// index in this list seeds its meander, so a reach shaped on its own matches the same reach shaped
    /// with all the others.
    /// </summary>
    internal static List<int[]> Trace(MapGrid grid, MapFlow flow, float[] elevation, float[] discharge, double sourceCatchment)
    {
        bool[] river = new bool[grid.Count];
        int[] donors = new int[grid.Count];
        for (int i = 0; i < grid.Count; i++)
            river[i] = elevation[i] >= GenerationConstants.WaterLevel && CatchmentSquareKilometres(grid, discharge[i]) >= sourceCatchment;
        for (int i = 0; i < grid.Count; i++)
            if (river[i] && flow.Receiver[i] != MapFlow.Base) donors[flow.Receiver[i]]++;

        List<int[]> reaches = [];
        // Upstream-first order makes reach numbering stable for a given map.
        for (int n = grid.Count - 1; n >= 0; n--)
        {
            int start = flow.Order[n];
            if (!river[start] || donors[start] == 1) continue;
            List<int> path = [start];
            int j = flow.Receiver[start];
            while (j != MapFlow.Base)
            {
                path.Add(j);
                if (!river[j] || donors[j] != 1) break;
                j = flow.Receiver[j];
            }
            if (path.Count < 2) continue;
            reaches.Add([.. path]);
        }
        return reaches;
    }

    /// <param name="dry">The lattice nodes whose stream has sunk into limestone (#11330), or null where none has.</param>
    internal static RiverPoint[] LatticePoints(MapGrid grid, IReadOnlyList<int> path, float[] elevation, float[] discharge, bool[]? dry = null)
    {
        RiverPoint[] points = new RiverPoint[path.Count];
        for (int k = 0; k < path.Count; k++)
        {
            int i = path[k];
            double flow = WaterBudget.Flow(CatchmentSquareKilometres(grid, discharge[i]));
            points[k] = new RiverPoint(grid.X(i), grid.Z(i), Math.Max(GenerationConstants.WaterLevel, elevation[i]),
                RiverGeometry.HalfWidth(flow), RiverGeometry.Depth(flow), dry is not null && dry[i] ? 0 : 1);
        }

        return points;
    }

    /// <param name="dry">The lattice nodes whose stream has sunk into limestone (#11330), or null where none has.</param>
    internal static RiverPoint[] Shape(MapGrid grid, IReadOnlyList<int> path, float[] elevation, float[] discharge, ulong seed, int index, bool[]? dry = null) =>
        RiverShaping.Shape(grid.Spacing, LatticePoints(grid, path, elevation, discharge, dry), seed, index);

    /// <summary>The river whose banks reach this point most closely, if any reaches it at all.</summary>
    internal RiverInfluence? Nearest(double x, double z)
    {
        if (!buckets.TryGetValue(Key(Cell(x), Cell(z)), out (int Start, int Count) range)) return null;
        RiverInfluence? best = null;
        double bestScore = double.MaxValue;
        for (int e = range.Start; e < range.Start + range.Count; e++)
        {
            (int r, int s) = entries[e];
            RiverPoint a = reaches[r][s], b = reaches[r][s + 1];
            double dx = b.X - a.X, dz = b.Z - a.Z, lengthSquared = dx * dx + dz * dz;
            double t = lengthSquared > 0 ? Math.Clamp(((x - a.X) * dx + (z - a.Z) * dz) / lengthSquared, 0, 1) : 0;
            double distance = Math.Sqrt(Square(x - a.X - dx * t) + Square(z - a.Z - dz * t));
            double halfWidth = a.HalfWidth + (b.HalfWidth - a.HalfWidth) * t;
            double bank = Bank(halfWidth);
            // Rank by how deep inside a river's footprint the point is, so a wide trunk wins a confluence.
            double score = (distance - halfWidth) / bank;
            if (distance >= QuietDistance(halfWidth) || score >= bestScore) continue;
            bestScore = score;
            // Downstream is the way the surface falls; a level segment runs as traced, source to mouth.
            double length = Math.Sqrt(lengthSquared), sign = b.Surface > a.Surface ? -1 : 1;
            (double downX, double downZ) = length > 0 ? (sign * dx / length, sign * dz / length) : (0, 0);
            best = new(distance, a.Surface + (b.Surface - a.Surface) * t, halfWidth, a.Depth + (b.Depth - a.Depth) * t, bank, ids[r], downX, downZ,
                KarstStreams.WaterShare(a.Wet + (b.Wet - a.Wet) * t));
        }
        return best;
    }

    /// <summary>
    /// The surface of the river whose centreline comes closest to a point, if one comes within a radius, and
    /// how close: unlike <see cref="Nearest"/>, it reaches beyond a river's quiet banks, so a region tile can
    /// hold its ground at a small stream's surface as far out as it holds a large river's (#10180).
    /// </summary>
    internal (double Distance, double Surface)? Closest(double x, double z, double radius)
    {
        (double Distance, double Surface)? best = null;
        long cx0 = Cell(x - radius), cx1 = Cell(x + radius), cz0 = Cell(z - radius), cz1 = Cell(z + radius);
        for (long cz = cz0; cz <= cz1; cz++)
        for (long cx = cx0; cx <= cx1; cx++)
        {
            if (!buckets.TryGetValue(Key(cx, cz), out (int Start, int Count) range)) continue;
            for (int e = range.Start; e < range.Start + range.Count; e++)
            {
                (int r, int s) = entries[e];
                RiverPoint a = reaches[r][s], b = reaches[r][s + 1];
                double dx = b.X - a.X, dz = b.Z - a.Z, lengthSquared = dx * dx + dz * dz;
                double t = lengthSquared > 0 ? Math.Clamp(((x - a.X) * dx + (z - a.Z) * dz) / lengthSquared, 0, 1) : 0;
                double distance = Math.Sqrt(Square(x - a.X - dx * t) + Square(z - a.Z - dz * t));
                if (distance > radius || (best is { } found && distance >= found.Distance)) continue;
                best = (distance, a.Surface + (b.Surface - a.Surface) * t);
            }
        }
        return best;
    }

    private static long Cell(double v) => (long)Math.Floor(v / BucketSize);
    private static long Key(long x, long z) => unchecked((x << 32) ^ (z & 0xFFFF_FFFFL));
    private static double Square(double v) => v * v;
}
