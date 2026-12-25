using System.Globalization;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Land;

namespace GoldenSeed;

/// <summary>
/// What a sinking-streams rule would do to the walked rivers (#11330), from the drainage alone: at each of a few flow
/// thresholds, a river node on limestone carrying less than the threshold counts as dry, and the census gives how much river
/// that is, how many sinks (wet to dry down a reach) and risings (dry to wet) it makes, and how many towns stand by a dry
/// stretch. Nothing is changed; it measures a proposal.
/// </summary>
internal static class KarstStreamCensus
{
    private static readonly double[] Thresholds = [0.1, 0.25, 0.5, 1.0, 2.0];

    /// <summary>A town counts as by a river stretch within this far of one of its nodes.</summary>
    private const double TownReachMetres = 600;

    /// <summary>The limestone a stream must cross to sink: any karst, and the strong limestone great halls need.</summary>
    private static readonly double[] RockThresholds = [Lithology.KarstThreshold, 0.8];

    internal static int Run(WorldMap map, Action<string> log)
    {
        int result = 0;
        foreach (double rock in RockThresholds) result |= Run(map, rock, log);
        Built(map, log);
        return result;
    }

    /// <summary>What the drainage's own rule made (<see cref="KarstStreams"/>): its dry river, sinks and risings.</summary>
    private static void Built(WorldMap map, Action<string> log)
    {
        MapDrainage drainage = MapRegions.For(map).Drainage;
        double total = 0, dry = 0;
        foreach (Reach reach in drainage.Network.Reaches)
        {
            for (int k = 0; k + 1 < reach.Nodes.Length; k++)
            {
                double length = Length(drainage.Grid, reach.Nodes[k], reach.Nodes[k + 1]);
                total += length;
                if (drainage.Dry(reach.Nodes[k])) dry += length;
            }
        }

        double[] flows = [.. drainage.Sinks.Select(s => s.Flow).OrderBy(f => f)];
        log(FormattableString.Invariant($"built (strong limestone from {Lithology.StrongKarstThreshold:F2}, under {KarstStreams.SinkFlow:F2} m3/s, runs of {KarstStreams.LeastDryNodes} nodes or more): {dry / 1000:F0} km dry of {total / 1000:F0} km ({100 * dry / total:F1}%); {drainage.Sinks.Count} sinks, {drainage.Risings.Count} risings; a sink's flow median {(flows.Length > 0 ? flows[flows.Length / 2] : 0):F2} m3/s"));
    }

    private static int Run(WorldMap map, double rock, Action<string> log)
    {
        MapDrainage drainage = MapRegions.For(map).Drainage;
        MapGrid grid = drainage.Grid;
        ulong seed = map.Configuration.Contract.GeographyNoiseSeed;
        ContinentDesign? design = ContinentDesign.For(map.Configuration.Size);
        Dictionary<int, bool> limestone = [];
        bool Limestone(int node)
        {
            if (!limestone.TryGetValue(node, out bool known))
            {
                limestone[node] = known = Lithology.Solubility(seed, design, map.Radius, grid.X(node), grid.Z(node)) >= rock;
            }

            return known;
        }

        IReadOnlyList<Reach> reaches = drainage.Network.Reaches;
        double total = 0, onLimestone = 0;
        foreach (Reach reach in reaches)
        {
            for (int k = 0; k + 1 < reach.Nodes.Length; k++)
            {
                double length = Length(grid, reach.Nodes[k], reach.Nodes[k + 1]);
                total += length;
                if (Limestone(reach.Nodes[k])) onLimestone += length;
            }
        }

        IReadOnlyList<Settlement> towns = Settlements.For(map);
        log(FormattableString.Invariant($"karst streams (limestone from {rock:F2}): seed={map.Configuration.Seed} size={map.Configuration.Size}; {reaches.Count} reaches, {total / 1000:F0} km of walked river, {onLimestone / 1000:F0} km of it on limestone ({100 * onLimestone / total:F0}%); {towns.Count} towns"));
        foreach (double threshold in Thresholds)
        {
            double dry = 0, longest = 0;
            int sinks = 0, risings = 0, bornDry = 0, wholeDry = 0, townsDry = 0;
            List<double> runs = [];
            HashSet<int> dryNodes = [];
            foreach (Reach reach in reaches)
            {
                bool Dry(int node) => Limestone(node) && drainage.FlowAt(node) < threshold;
                double run = 0;
                bool any = false, all = true;
                for (int k = 0; k + 1 < reach.Nodes.Length; k++)
                {
                    bool here = Dry(reach.Nodes[k]), next = Dry(reach.Nodes[k + 1]);
                    if (here)
                    {
                        double length = Length(grid, reach.Nodes[k], reach.Nodes[k + 1]);
                        dry += length;
                        run += length;
                        any = true;
                        dryNodes.Add(reach.Nodes[k]);
                    }
                    else
                    {
                        all = false;
                    }

                    if (k == 0 && here) bornDry++;
                    if (!here && next) sinks++;
                    if (here && !next)
                    {
                        risings++;
                        runs.Add(run);
                        longest = Math.Max(longest, run);
                        run = 0;
                    }
                }

                if (run > 0) runs.Add(run);
                if (any && all) wholeDry++;
            }

            foreach (Settlement town in towns)
            {
                if (drainage.RiverNodesWithin(town.X, town.Z, TownReachMetres).Select(n => (RiverNode?)n).MinBy(n => n!.Value.Distance) is RiverNode near && dryNodes.Contains(near.Node)) townsDry++;
            }

            runs.Sort();
            double median = runs.Count > 0 ? runs[runs.Count / 2] : 0;
            log(string.Create(CultureInfo.InvariantCulture,
                $"  under {threshold,4:F2} m3/s: {dry / 1000,6:F0} km dry ({100 * dry / total:F1}% of all river, {100 * dry / Math.Max(1, onLimestone):F0}% of limestone river); {sinks} sinks, {risings} risings, {bornDry} reaches dry from their source, {wholeDry} dry throughout; dry stretches median {median:F0} m, longest {longest / 1000:F1} km; towns by a dry stretch {townsDry}"));
        }

        return 0;
    }

    private static double Length(MapGrid grid, int a, int b)
    {
        double dx = grid.X(a) - grid.X(b), dz = grid.Z(a) - grid.Z(b);
        return Math.Sqrt((dx * dx) + (dz * dz));
    }
}
