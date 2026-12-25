using System.Runtime.CompilerServices;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The great river's trunk on the walked drainage (#11426): the river whose mouth drains the great river's basin, followed up
/// its largest inflow at every confluence to its head, with what the census and the settlements read of it.
/// </summary>
/// <param name="Stem">The trunk's reaches, mouth first.</param>
/// <param name="LengthMetres">The trunk's length from head to mouth.</param>
/// <param name="CatchmentSquareKilometres">The catchment at its mouth.</param>
/// <param name="InteriorSquareKilometres">The playable land the share is of: land neither forbidden nor past the frontier.</param>
/// <param name="FloodplainMetres">The floodplain's width across the trunk (the network's bankfull-and-storm ground), median and widest.</param>
/// <param name="WidestFloodplainNode">The trunk node where the floodplain is widest.</param>
/// <param name="LowGroundMetres">The low ground's width across the trunk (land within <see cref="LowGroundRise"/> of its water), median and widest.</param>
/// <param name="Tributaries">The tributaries joining the trunk: canoe rivers and boat rivers among them.</param>
/// <param name="CanyonNodes">Trunk nodes on the floodplain the design keeps clear of canyons that a canyon cuts at (none, by the rule).</param>
internal sealed record GreatRiverTrunk(
    GreatRiverCourse Course,
    Reach Mouth,
    IReadOnlyList<Reach> Stem,
    double LengthMetres,
    double CatchmentSquareKilometres,
    double InteriorSquareKilometres,
    (double Median, double Widest) FloodplainMetres,
    int WidestFloodplainNode,
    (double Median, double Widest) LowGroundMetres,
    (int Canoe, int Boat) Tributaries,
    IReadOnlyList<Confluence> Confluences,
    int CanyonNodes)
{
    /// <summary>A mouth drains the great river's basin where the basin weighs at least this at its last land node.</summary>
    private const double BasinMouth = 0.3;

    /// <summary>The trunk's width is read every this many nodes along it, out to this many cells either side.</summary>
    private const int WidthEvery = 16, WidthReachCells = 160;

    /// <summary>Land counts as the trunk's low ground within this height of its water (m).</summary>
    internal const double LowGroundRise = 10;

    private static readonly ConditionalWeakTable<WorldMap, GreatRiverTrunk?> Found = [];

    /// <summary>The share of the playable land the trunk drains.</summary>
    internal double CatchmentShare => InteriorSquareKilometres <= 0 ? 0 : CatchmentSquareKilometres / InteriorSquareKilometres;

    /// <summary>A continent's great river trunk; none for a world whose design asks for no great river.</summary>
    internal static GreatRiverTrunk? For(WorldMap map) =>
        map.RegionFrame is null && map.Scale.Continental && ContinentDesign.For(map.Configuration.Size) is ContinentDesign design
            && GreatRiverCourse.For(design, map.Configuration.GeographyNoiseSeed) is GreatRiverCourse course
            ? Found.GetValue(map, continent => Measure(continent, design, course))
            : null;

    /// <summary>The trunk's mouth: the largest river reaching the sea from the great river's basin; none if no river does.</summary>
    internal static Reach? MouthOf(WaterNetwork network, GreatRiverCourse course, double radius) => network.Mouths
        .Where(reach => course.BasinWeight(network.Grid.X(reach.Outlet) / radius, network.Grid.Z(reach.Outlet) / radius) >= BasinMouth)
        .OrderByDescending(reach => reach.CatchmentSquareKilometres).ThenBy(reach => reach.Id).FirstOrDefault();

    private static GreatRiverTrunk? Measure(WorldMap map, ContinentDesign design, GreatRiverCourse course)
    {
        MapDrainage drainage = MapRegions.For(map).Drainage;
        WaterNetwork network = drainage.Network;
        MapGrid grid = drainage.Grid;
        double radius = map.Radius;
        if (MouthOf(network, course, radius) is not Reach mouth) return null;

        Dictionary<int, Confluence> into = [];
        foreach (Confluence confluence in network.Confluences) into[confluence.Outflow] = confluence;
        List<Reach> stem = [mouth];
        List<Confluence> joins = [];
        (int canoe, int boat) = (0, 0);
        while (into.TryGetValue(stem[^1].Id, out Confluence? confluence) && confluence.Inflows.Length > 0)
        {
            Reach main = confluence.Inflows.Select(r => network.Reaches[r]).OrderByDescending(r => r.CatchmentSquareKilometres).ThenBy(r => r.Id).First();
            foreach (int r in confluence.Inflows)
            {
                if (r == main.Id) continue;
                if (network.Reaches[r].Flow >= WaterNetwork.CanoeFlow) canoe++;
                if (network.Reaches[r].Flow >= WaterNetwork.BoatFlow) boat++;
            }

            joins.Add(confluence);
            if (stem.Any(reach => reach.Id == main.Id)) break;
            stem.Add(main);
        }

        double interior = 0, cell = grid.Spacing * grid.Spacing / 1e6;
        for (int i = 0; i < grid.Count; i++)
        {
            if (drainage.ElevationAt(i) < GenerationConstants.WaterLevel) continue;
            double u = grid.X(i) / radius, v = grid.Z(i) / radius;
            if (design.LandAt(u, v) is { Forbidden: true } || design.BeyondFrontier(u, v)) continue;
            interior += cell;
        }

        // Widths across the trunk, every few nodes down it: stepping square off its course each way while the ground is
        // floodplain, or low. A canyon is counted where it cuts the floodplain the design keeps clear of them.
        List<double> floodplain = [], low = [];
        int canyonNodes = 0, widestNode = mouth.Outlet;
        double widest = 0;
        int[] nodes = [.. Enumerable.Reverse(stem).SelectMany((reach, r) => r == 0 ? reach.Nodes : reach.Nodes.Skip(1))];
        for (int k = 0; k < nodes.Length; k++)
        {
            int node = nodes[k];
            double x = grid.X(node), z = grid.Z(node);
            if (drainage.Canyons.At(x, z) is not null && course.FloorWeight(x / radius, z / radius) >= CanyonRule.FloodplainWeight) canyonNodes++;
            if (k % WidthEvery != 0 || k == 0 || k + 1 >= nodes.Length) continue;
            double dx = grid.X(nodes[k + 1]) - grid.X(nodes[k - 1]), dz = grid.Z(nodes[k + 1]) - grid.Z(nodes[k - 1]);
            double length = Math.Sqrt((dx * dx) + (dz * dz));
            if (length <= 0) continue;
            (double ax, double az) = (-dz / length, dx / length);
            double water = drainage.ElevationAt(node);
            floodplain.Add(Across(grid, node, ax, az, i => network.OnFloodplain(i)));
            if (floodplain[^1] > widest) (widest, widestNode) = (floodplain[^1], node);
            low.Add(Across(grid, node, ax, az, i => drainage.ElevationAt(i) <= water + LowGroundRise));
        }

        return new(course, mouth, stem, stem.Sum(reach => reach.LengthMetres), mouth.CatchmentSquareKilometres, interior,
            Spread(floodplain), widestNode, Spread(low), (canoe, boat), joins, canyonNodes);
    }

    /// <summary>How wide (m) the run of ground a test holds is across a node, square to the course (<paramref name="ax"/>, <paramref name="az"/>).</summary>
    private static double Across(MapGrid grid, int node, double ax, double az, Func<int, bool> holds)
    {
        double x = grid.X(node), z = grid.Z(node);
        int Run(double sign)
        {
            int cells = 0;
            for (int s = 1; s <= WidthReachCells; s++)
            {
                double px = x + (sign * ax * s * grid.Spacing), pz = z + (sign * az * s * grid.Spacing);
                if (Math.Abs(px) >= grid.Radius || Math.Abs(pz) >= grid.Radius || !holds(grid.Nearest(px, pz))) break;
                cells = s;
            }

            return cells;
        }

        return (Run(1) + Run(-1) + 1) * grid.Spacing;
    }

    private static (double Median, double Widest) Spread(List<double> widths)
    {
        if (widths.Count == 0) return (0, 0);
        widths.Sort();
        return (widths[widths.Count / 2], widths[^1]);
    }
}
