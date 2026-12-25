namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Flow routing on a filled surface. Closed depressions are filled with an epsilon gradient
/// (Barnes' Priority-Flood+ε), so every land node has a strictly lower receiver and water
/// always reaches base level. Filling stands in for lake sedimentation.
/// </summary>
internal sealed class MapFlow
{
    /// <summary>Metres of rise per node step through filled flats; above float rounding at map heights.</summary>
    internal const double FillGradient = 0.002;
    internal const int Base = -1;
    private const double FillJitter = 1.5;
    private const ulong FillSalt = 0xE7037ED1A0B428DBUL;

    private MapFlow(MapGrid grid)
    {
        Grid = grid;
        Receiver = new int[grid.Count];
        Distance = new double[grid.Count];
        Order = new int[grid.Count];
        Discharge = new double[grid.Count];
    }

    internal MapGrid Grid { get; }
    internal int[] Receiver { get; }
    /// <summary>Length to the receiver in node units.</summary>
    internal double[] Distance { get; }
    /// <summary>Every node after its receiver: base level first, ridge crests last.</summary>
    internal int[] Order { get; }
    /// <summary>Rain-weighted upstream area in node units, including the node itself.</summary>
    internal double[] Discharge { get; }

    /// <summary>Metres above sea level at which a border node still drains off the map.</summary>
    internal const double BorderOutletClearance = 1;

    /// <summary>Base level for saved metre heights: the sea, and the border where it meets the sea.</summary>
    internal static bool[] Outlets(MapGrid grid, IReadOnlyList<double> height)
    {
        bool[] outlet = new bool[grid.Count];
        for (int i = 0; i < grid.Count; i++)
            outlet[i] = height[i] < GenerationConstants.WaterLevel
                || grid.IsEdge(i) && height[i] <= GenerationConstants.WaterLevel + BorderOutletClearance;
        return outlet;
    }

    /// <summary>Reusable scratch buffers for repeated fill/route passes in landscape evolution (#11184).</summary>
    internal sealed class Workspace(MapGrid grid)
    {
        internal readonly double[] Keys = new double[grid.Count];
        internal readonly bool[] Closed = new bool[grid.Count];
        internal readonly PriorityQueue<int, double> Open = new(grid.Side * 4);
        internal readonly Queue<int> Pit = new();
    }

    private const int ParallelThreshold = 65_536;

    /// <summary>Fill <paramref name="height"/> in place, then route and accumulate <paramref name="rain"/>.</summary>
    internal static MapFlow Route(MapGrid grid, double[] height, bool[] outlet, double[] rain, double fillStep, Workspace? workspace = null)
    {
        MapFlow flow = new(grid);
        RouteInto(flow, height, outlet, rain, fillStep, workspace ?? new Workspace(grid));
        return flow;
    }

    /// <summary>Fill <paramref name="height"/> in place, then route and accumulate <paramref name="rain"/> into an existing <see cref="MapFlow"/> (#11184).</summary>
    internal static void RouteInto(MapFlow flow, double[] height, bool[] outlet, double[] rain, double fillStep, Workspace workspace)
    {
        MapGrid grid = flow.Grid;
        Fill(grid, height, outlet, fillStep, workspace);
        double[] keys = workspace.Keys;
        int[] offsets = grid.Offsets();
        double[] lengths = MapGrid.StepLengths;
        int side = grid.Side, segments = grid.Segments;
        int[] order = flow.Order;
        int[] receiver = flow.Receiver;
        double[] distance = flow.Distance;
        int noLower = 0;

        void RouteRow(int z)
        {
            int rowStart = z * side;
            bool interiorZ = z > 0 && z < segments;
            for (int x = 0; x < side; x++)
            {
                int i = rowStart + x;
                order[i] = i;
                double hi = height[i];
                keys[i] = hi;
                receiver[i] = Base;
                if (outlet[i]) continue;
                double steepest = 0;
                int best = Base;
                double bestDist = 0;
                if (interiorZ && x > 0 && x < segments)
                {
                    for (int k = 0; k < 8; k++)
                    {
                        int n = i + offsets[k];
                        double slope = (hi - height[n]) / lengths[k];
                        if (slope > steepest) { steepest = slope; best = n; bestDist = lengths[k]; }
                    }
                }
                else
                {
                    for (int k = 0; k < 8; k++)
                    {
                        int n = grid.Neighbour(i, k);
                        if (n < 0) continue;
                        double slope = (hi - height[n]) / lengths[k];
                        if (slope > steepest) { steepest = slope; best = n; bestDist = lengths[k]; }
                    }
                }

                if (best == Base) Interlocked.Exchange(ref noLower, 1);
                receiver[i] = best;
                distance[i] = bestDist;
            }
        }

        if (grid.Count >= ParallelThreshold) Parallel.For(0, side, RouteRow);
        else for (int z = 0; z < side; z++) RouteRow(z);
        if (noLower != 0) throw new InvalidOperationException("A filled land node has no lower neighbour.");

        // Receivers are strictly lower, so ascending height is a valid downstream-first order.
        Array.Sort(keys, order);
        Array.Copy(rain, flow.Discharge, grid.Count);
        for (int n = grid.Count - 1; n >= 0; n--)
        {
            int i = order[n], r = receiver[i];
            if (r != Base) flow.Discharge[r] += flow.Discharge[i];
        }
    }

    internal static void Fill(MapGrid grid, double[] height, bool[] outlet, double step, Workspace? workspace = null)
    {
        PriorityQueue<int, double> open;
        Queue<int> pit;
        bool[] closed;
        if (workspace is not null)
        {
            open = workspace.Open;
            pit = workspace.Pit;
            closed = workspace.Closed;
            open.Clear();
            pit.Clear();
            Array.Clear(closed);
        }
        else
        {
            open = new(grid.Side * 4);
            pit = new();
            closed = new bool[grid.Count];
        }

        int[] offsets = grid.Offsets();
        double[] lengths = MapGrid.StepLengths;
        int side = grid.Side, segments = grid.Segments;
        for (int i = 0; i < grid.Count; i++)
            if (outlet[i]) { closed[i] = true; open.Enqueue(i, height[i]); }
        if (open.Count == 0) throw new InvalidOperationException("A map needs at least one outlet.");
        while (open.Count > 0 || pit.Count > 0)
        {
            int c = pit.Count > 0 ? pit.Dequeue() : open.Dequeue();
            int cz = Math.DivRem(c, side, out int cx);
            bool interior = cx > 0 && cz > 0 && cx < segments && cz < segments;
            double hc = height[c];
            for (int k = 0; k < 8; k++)
            {
                int n = interior ? c + offsets[k] : grid.Neighbour(c, k);
                if (n < 0 || closed[n]) continue;
                closed[n] = true;
                // A jittered rise lets paths across filled flats wander instead of running straight.
                double floor = hc + step * lengths[k] * (1 + FillJitter * MapNoise.Unit(FillSalt, c, n));
                if (height[n] <= floor) { height[n] = floor; pit.Enqueue(n); }
                else open.Enqueue(n, height[n]);
            }
        }
    }
}
