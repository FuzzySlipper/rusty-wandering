namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Landscape evolution: detachment-limited stream power (Braun and Willett's implicit,
/// unconditionally stable solver) against tectonic uplift, with linear hillslope creep.
/// Rivers cut down in proportion to discharge^m x slope, so trunk valleys grade gently and
/// headwaters stay steep, which is what produces dendritic valley networks and ridges.
/// </summary>
internal static class MapErosion
{
    // The stream-power area exponent is one half, applied as a square root.
    private const double BaseErodibility = 0.08;
    private const double HardRockResistance = 0.8;
    private const double Creep = 0.04;
    private const double SimulationFill = 1e-4;
    private const int ParallelThreshold = 65_536;

    /// <summary>Default catchment bounds (km²) over which hard rock gives way along large rivers (#11271).</summary>
    internal const double DefaultValleyRockFromKm2 = 30;
    internal const double DefaultValleyRockFullKm2 = 3000;

    /// <summary>How far hard rock's resistance is lifted along a river of this catchment (0 to 1, before the recipe's share).</summary>
    internal static double ValleyRockShare(double catchmentKm2, double fromKm2 = DefaultValleyRockFromKm2, double fullKm2 = DefaultValleyRockFullKm2) =>
        MapNoise.Smooth(Math.Clamp(Math.Log(catchmentKm2 / fromKm2) / Math.Log(fullKm2 / fromKm2), 0, 1));

    /// <param name="valleyRock">
    /// The share of hard rock's resistance lifted along big rivers (#11271); 0 for none.
    /// </param>
    /// <param name="cellKm2">A node's area in square kilometres, so discharge reads as catchment; needed when <paramref name="valleyRock"/> is above 0.</param>
    /// <param name="valleyRockFromKm2">Catchment (km²) where rock softening begins.</param>
    /// <param name="valleyRockFullKm2">Catchment (km²) where rock softening reaches full strength.</param>
    internal static MapFlow Evolve(MapRelief relief, Func<double[], double[]> rainfall, int steps, int climateInterval, MapFlow.Workspace? workspace = null,
        double valleyRock = 0, double cellKm2 = 0, double valleyRockFromKm2 = DefaultValleyRockFromKm2, double valleyRockFullKm2 = DefaultValleyRockFullKm2)
    {
        MapGrid grid = relief.Grid;
        double[] h = relief.Height;
        double[] rain = rainfall(h);
        double[] next = new double[grid.Count];
        MapFlow.Workspace scratch = workspace ?? new MapFlow.Workspace(grid);
        MapFlow flow = MapFlow.Route(grid, h, relief.Outlet, rain, SimulationFill, scratch);
        for (int step = 0; step < steps; step++)
        {
            if (step > 0 && step % climateInterval == 0) rain = rainfall(h);
            // Downstream first: each receiver already holds its new height (implicit in space).
            int[] order = flow.Order;
            int[] receiver = flow.Receiver;
            double[] discharge = flow.Discharge;
            double[] distance = flow.Distance;
            bool[] outlet = relief.Outlet;
            double[] hardness = relief.Hardness;
            double[] uplift = relief.Uplift;
            for (int n = 0; n < order.Length; n++)
            {
                int i = order[n];
                if (outlet[i]) continue;
                int r = receiver[i];
                double resistance = HardRockResistance * hardness[i];
                if (valleyRock > 0) resistance *= 1 - (valleyRock * ValleyRockShare(discharge[i] * cellKm2, valleyRockFromKm2, valleyRockFullKm2));
                double k = BaseErodibility * (1 - resistance);
                double f = k * Math.Sqrt(discharge[i]) / distance[i];
                // A weighted mean of the uplifted node and its receiver: never below the receiver.
                h[i] = (h[i] + uplift[i] + f * h[r]) / (1 + f);
            }
            Diffuse(grid, h, relief.Outlet, next, Creep);
            MapFlow.RouteInto(flow, h, relief.Outlet, rain, SimulationFill, scratch);
        }
        return flow;
    }

    /// <summary>Linear creep (explicit, stable for rate below 1/8 on the 8-neighbour stencil).</summary>
    internal static void Diffuse(MapGrid grid, double[] h, bool[] fixedNode, double[] scratch, double rate)
    {
        int[] offsets = grid.Offsets();
        double[] lengths = MapGrid.StepLengths;
        int side = grid.Side, segments = grid.Segments;
        double[] invLengths = new double[8];
        double interiorWeight = 0;
        for (int k = 0; k < 8; k++)
        {
            invLengths[k] = 1 / lengths[k];
            interiorWeight += invLengths[k];
        }

        void DiffuseRow(int z)
        {
            int rowStart = z * side;
            bool interiorZ = z > 0 && z < segments;
            for (int x = 0; x < side; x++)
            {
                int i = rowStart + x;
                if (fixedNode[i]) { scratch[i] = h[i]; continue; }
                double hi = h[i];
                double sum = 0;
                if (interiorZ && x > 0 && x < segments)
                {
                    for (int k = 0; k < 8; k++) sum += invLengths[k] * (h[i + offsets[k]] - hi);
                    scratch[i] = hi + rate * sum / interiorWeight * 4;
                }
                else
                {
                    double weight = 0;
                    for (int k = 0; k < 8; k++)
                    {
                        int n = grid.Neighbour(i, k);
                        if (n < 0) continue;
                        double w = invLengths[k];
                        sum += w * (h[n] - hi);
                        weight += w;
                    }
                    scratch[i] = hi + rate * sum / weight * 4;
                }
            }
        }

        if (grid.Count >= ParallelThreshold) Parallel.For(0, side, DiffuseRow);
        else for (int z = 0; z < side; z++) DiffuseRow(z);
        Array.Copy(scratch, h, h.Length);
    }

    /// <summary>
    /// Talus relaxation in metres: where a slope exceeds the angle of repose, material slides
    /// to the lower neighbour. Softens knife ridges into climbable scree without flattening relief.
    /// </summary>
    internal static void Relax(MapGrid grid, double[] h, bool[] fixedNode, double maximumSlope, int iterations)
    {
        const double Transfer = 0.25;
        int[] offsets = grid.Offsets();
        double[] lengths = MapGrid.StepLengths;
        double[] limits = new double[8];
        for (int k = 0; k < 8; k++) limits[k] = maximumSlope * grid.Spacing * lengths[k];
        int side = grid.Side, segments = grid.Segments;
        for (int pass = 0; pass < iterations; pass++)
        {
            bool moved = false;
            for (int z = 0; z < side; z++)
            {
                int rowStart = z * side;
                bool interiorZ = z > 0 && z < segments;
                for (int x = 0; x < side; x++)
                {
                    int i = rowStart + x;
                    if (fixedNode[i]) continue;
                    bool interior = interiorZ && x > 0 && x < segments;
                    for (int k = 0; k < 8; k++)
                    {
                        int n = interior ? i + offsets[k] : grid.Neighbour(i, k);
                        if (n < 0) continue;
                        double excess = h[i] - h[n] - limits[k];
                        if (excess <= 0) continue;
                        double amount = excess * Transfer;
                        h[i] -= amount;
                        if (!fixedNode[n]) h[n] += amount;
                        moved = true;
                    }
                }
            }
            if (!moved) break;
        }
    }
}
