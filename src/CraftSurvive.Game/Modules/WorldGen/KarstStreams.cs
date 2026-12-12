namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Where a stream of the walked drainage goes underground, or comes back (#11330): its reach, the lattice nodes either side
/// (for a sink the node above still runs and the node below is dry; for a rising the other way about), the place between
/// them, the water's surface there and the flow that sinks or rises (m3/s).
/// </summary>
internal readonly record struct KarstStreamEnd(int Reach, int Above, int Below, double X, double Z, double Surface, double Flow);

/// <summary>
/// Streams that sink into limestone (#11330; Patch, 2026-12-02, board den-01M8TNFRNB337DJH22NB7YZH3R: strong limestone only).
/// Karst country carries little water on its surface: a small stream that runs onto strong limestone goes underground at a
/// sink, its valley runs on dry, and the water comes back at a rising where the limestone ends or the stream has gathered
/// enough to hold its bed. The rule is the drainage's own, decided when the world is made from the rock and each node's flow,
/// so every view of a river agrees and the cave plan reads the sinks as it reads canyons. The water is not lost: the flow
/// routed below a dry stretch is what it was, since what sank comes back.
/// </summary>
internal static class KarstStreams
{
    /// <summary>A stream carrying less than this (m3/s) sinks into strong limestone; a larger one holds its bed across it.</summary>
    internal const double SinkFlow = 0.5;

    /// <summary>The fewest lattice nodes in a row that make a dry stretch: a single node at the limestone's edge stays wet.</summary>
    internal const int LeastDryNodes = 2;

    /// <summary>
    /// A shaped river's wetness (<see cref="RiverPoint.Wet"/>) at which its water gives out, and at which it runs full. Between
    /// them the stream dwindles into its bed, over the hundred metres or so the shaping spreads a sink across.
    /// </summary>
    internal const double WetStart = RiverShaping.WetStart, WetFull = RiverShaping.WetFull;

    /// <summary>The share of a channel's depth its water fills at a wetness: none below the start, all from the full.</summary>
    internal static double WaterShare(double wet) =>
        wet >= WetFull ? 1 : wet <= WetStart ? 0 : WorldMap.Smooth((wet - WetStart) / (WetFull - WetStart));

    /// <summary>Whether a shaped river's point carries water on the surface: all but a dry stretch.</summary>
    internal static bool Runs(RiverPoint point) => point.Wet > WetStart;

    /// <summary>
    /// A shaped reach as the stretches of it that carry water, for what draws or sites by a river's line rather than by the
    /// ground's water: the reach itself where none of it has sunk, else each run of two or more running points.
    /// </summary>
    internal static IEnumerable<RiverPoint[]> Running(RiverPoint[] points)
    {
        int first = Array.FindIndex(points, point => !Runs(point));
        if (first < 0)
        {
            yield return points;
            yield break;
        }

        int start = 0;
        for (int i = first; i <= points.Length; i++)
        {
            if (i < points.Length && Runs(points[i])) continue;
            if (i - start >= 2) yield return points[start..i];
            start = i + 1;
        }
    }

    /// <summary>
    /// The dry nodes of a drainage and its sinks and risings. A node is dry where it lies on strong limestone, carries less than
    /// <see cref="SinkFlow"/> and is not held wet (a lake's, the sea's), in a run of at least <see cref="LeastDryNodes"/> down
    /// its reach. A sink is where a reach passes from a running node to a dry one, a rising where it passes back.
    /// </summary>
    /// <param name="paths">The drainage's reaches as node paths, upstream node first.</param>
    /// <param name="flowAt">The mean flow through a lattice node (m3/s).</param>
    /// <param name="surfaceAt">The water's surface at a lattice node.</param>
    /// <param name="strong">Whether a lattice node lies on strong limestone.</param>
    /// <param name="held">Whether a lattice node holds its water whatever its rock.</param>
    /// <param name="seatable">
    /// Whether a cave can take a stream at a place (R11330-1): a stream sinks only where the plan can seat a system, so no
    /// stream disappears into ground that holds no cave. A stretch whose sink fails it keeps its water.
    /// </param>
    internal static (bool[] Dry, IReadOnlyList<KarstStreamEnd> Sinks, IReadOnlyList<KarstStreamEnd> Risings) Find(
        MapGrid grid, IReadOnlyList<int[]> paths, Func<int, double> flowAt, Func<int, double> surfaceAt, Func<int, bool> strong, Func<int, bool> held,
        Func<double, double, bool> seatable)
    {
        bool[] dry = new bool[grid.Count];
        foreach (int[] path in paths)
        {
            int run = 0;
            for (int k = 0; k <= path.Length; k++)
            {
                bool sunk = k < path.Length && flowAt(path[k]) < SinkFlow && !held(path[k]) && strong(path[k]);
                if (sunk)
                {
                    run++;
                    continue;
                }

                if (run >= LeastDryNodes)
                {
                    for (int j = k - run; j < k; j++) dry[path[j]] = true;
                }

                run = 0;
            }
        }

        // A sink no cave can take is no sink: its stretch runs wet again from there down, as far as it was dry on that reach.
        // A node two reaches share may then make a new sink on the reach below, so the sinks are read again until all hold.
        // Each round wets at least one node, so the rounds end.
        while (true)
        {
            bool wetted = false;
            foreach (int[] path in paths)
            {
                for (int k = 0; k + 1 < path.Length; k++)
                {
                    if (dry[path[k]] || !dry[path[k + 1]]) continue;
                    if (seatable((grid.X(path[k]) + grid.X(path[k + 1])) * 0.5, (grid.Z(path[k]) + grid.Z(path[k + 1])) * 0.5)) continue;
                    for (int j = k + 1; j < path.Length && dry[path[j]]; j++) dry[path[j]] = false;
                    wetted = true;
                }
            }

            if (!wetted) break;
        }

        // The ends are read once every reach is marked: a node two reaches share is dry for both.
        List<KarstStreamEnd> sinks = [], risings = [];
        for (int reach = 0; reach < paths.Count; reach++)
        {
            int[] path = paths[reach];
            for (int k = 0; k + 1 < path.Length; k++)
            {
                int above = path[k], below = path[k + 1];
                if (dry[above] == dry[below]) continue;
                KarstStreamEnd end = new(reach, above, below, (grid.X(above) + grid.X(below)) * 0.5, (grid.Z(above) + grid.Z(below)) * 0.5,
                    (surfaceAt(above) + surfaceAt(below)) * 0.5, dry[below] ? flowAt(above) : flowAt(below));
                (dry[below] ? sinks : risings).Add(end);
            }
        }

        return (dry, sinks, risings);
    }
}
