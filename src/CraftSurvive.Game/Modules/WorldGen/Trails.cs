namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>What a trail step crosses: nothing, a stream, a canoe river at a ford, a canoe river waded, or a bigger river by a town's bridge.</summary>
internal enum TrailCrossing : byte { None, Stream, Ford, Wade, Bridge }

/// <summary>
/// One route a trail was laid for (#11454): between two settlements (by key), the lattice nodes it runs through, its length (m)
/// and the crossings it makes on the way, each counted once however many nodes of its river it steps through.
/// </summary>
internal sealed record TrailRoute(string From, string To, int[] Nodes, double LengthMetres, int Streams, int Fords, int Wades, int Bridges, int CanyonNodes);

/// <summary>A crossroads (#11454): a lattice node where at least the design's least number of trail arms meet.</summary>
internal readonly record struct TrailCrossroads(int Node, int Arms);

/// <summary>
/// The continent's trails (#11454; Patch 2026-12-06, board post den-01M95BSCJBWGKR0X0JCNS91APP): the routes laid between its
/// ports, towns and villages on the walked drainage's lattice, as the lattice edges they run along and how many routes use each.
/// Laid by <see cref="SettledLand.Lay"/>, which needs them for its crossroads villages; read with <see cref="For"/>.
/// </summary>
internal sealed class TrailNetwork
{
    private readonly Dictionary<long, int> uses = [];
    private readonly Dictionary<int, HashSet<int>> arms = [];
    private readonly List<TrailRoute> routes = [];
    private readonly Dictionary<string, int> anchors = [];
    private readonly Lazy<WalkedTrails> walked;

    internal TrailNetwork(MapGrid grid, ulong seed)
    {
        Grid = grid;
        walked = new(() => new WalkedTrails(this, seed), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>A designed continent's trails; none without settled land.</summary>
    internal static TrailNetwork? For(WorldMap map) => SettledLand.Country(map).Trails;

    /// <summary>What a path's far end is called when it runs to the nearest trail rather than to a settlement (#11482).</summary>
    internal const string TrailKey = "trail";

    internal MapGrid Grid { get; }

    /// <summary>The routes, in the order they were laid.</summary>
    internal IReadOnlyList<TrailRoute> Routes => routes;

    /// <summary>Every lattice node a trail runs through.</summary>
    internal IReadOnlyCollection<int> Nodes => arms.Keys;

    /// <summary>The node each settlement's trails start from, by its key.</summary>
    internal IReadOnlyDictionary<string, int> Anchors => anchors;

    /// <summary>How many trail arms leave a node: its distinct neighbours along trails.</summary>
    internal int Arms(int node) => arms.TryGetValue(node, out HashSet<int>? next) ? next.Count : 0;

    /// <summary>How many routes run along the edge between two neighbouring nodes.</summary>
    internal int Uses(int a, int b) => uses.GetValueOrDefault(EdgeKey(a, b));

    /// <summary>Every edge a trail runs along, each once, with how many routes use it.</summary>
    internal IEnumerable<(int A, int B, int Uses)> Edges => uses.Select(edge => ((int)(edge.Key >> 32), (int)(edge.Key & uint.MaxValue), edge.Value));

    /// <summary>The nodes where at least <paramref name="leastArms"/> trail arms meet, in node order.</summary>
    internal IReadOnlyList<TrailCrossroads> Crossroads(int leastArms) =>
        [.. arms.Where(node => node.Value.Count >= leastArms).Select(node => new TrailCrossroads(node.Key, node.Value.Count)).OrderBy(c => c.Node)];

    /// <summary>The trails as the walked ground draws them: smoothed paths and the columns they tread.</summary>
    internal WalkedTrails Walked => walked.Value;

    internal static long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

    internal void Anchor(string key, int node)
    {
        anchors[key] = node;
        if (!arms.ContainsKey(node)) arms[node] = [];
    }

    /// <summary>Forgets a settlement's anchor (#11482), and the node with it where no trail runs through it.</summary>
    internal void Unanchor(string key)
    {
        if (!anchors.Remove(key, out int node)) return;
        if (arms.TryGetValue(node, out HashSet<int>? next) && next.Count == 0 && !anchors.ContainsValue(node)) arms.Remove(node);
    }

    internal void Add(TrailRoute route)
    {
        routes.Add(route);
        for (int i = 0; i + 1 < route.Nodes.Length; i++)
        {
            int a = route.Nodes[i], b = route.Nodes[i + 1];
            long key = EdgeKey(a, b);
            uses[key] = uses.GetValueOrDefault(key) + 1;
            (arms.TryGetValue(a, out HashSet<int>? fromA) ? fromA : arms[a] = []).Add(b);
            (arms.TryGetValue(b, out HashSet<int>? fromB) ? fromB : arms[b] = []).Add(a);
        }
    }

    /// <summary>The anchors joined to the first one by trails, by a walk along the edges.</summary>
    internal HashSet<int> Joined(int from)
    {
        HashSet<int> seen = [from];
        Queue<int> open = new([from]);
        while (open.TryDequeue(out int node))
            if (arms.TryGetValue(node, out HashSet<int>? next))
                foreach (int n in next)
                    if (seen.Add(n)) open.Enqueue(n);
        return seen;
    }
}

/// <summary>
/// Lays trail routes on the walked drainage's lattice (#11454): a least-cost search whose steps cost their length, grown with the
/// square of their grade and refused past the steepest, plus what the river stepped into costs to cross (a stream, a ford, a wade,
/// or a town's bridge over a boat river or the great river, which no trail crosses away from a port or town) and what a canyon
/// costs to enter. A step along a trail already laid costs the design's trod share of that, so later routes merge into earlier ones.
/// </summary>
internal sealed class TrailRouter
{
    /// <summary>A settlement's trails start from a passable node within this many cells of it.</summary>
    internal const int AnchorCells = 6;

    /// <summary>Land must stand this far over the sea for a trail (m).</summary>
    private const double DryMetres = 0.5;

    private readonly MapGrid grid;
    private readonly MapDrainage drainage;
    private readonly DesignTrails design;
    private readonly bool[] blocked;
    private readonly float[] crossMetres;
    private readonly TrailCrossing[] crossing;
    private readonly bool[] canyon;
    private readonly double[] cost;
    private readonly int[] previous;
    private readonly List<int> touched = [];
    private readonly int[] offsets;

    internal TrailRouter(WorldMap continent, MapDrainage drainage, DesignTrails design, IEnumerable<Settlement> bridgeTowns, Func<double, double, bool> playable,
        TrailNetwork network)
    {
        this.drainage = drainage;
        this.design = design;
        Network = network;
        grid = drainage.Grid;
        int count = grid.Count;
        blocked = new bool[count];
        crossMetres = new float[count];
        crossing = new TrailCrossing[count];
        canyon = new bool[count];
        cost = new double[count];
        previous = new int[count];
        Array.Fill(cost, double.PositiveInfinity);
        offsets = grid.Offsets();
        MapCanyons canyons = drainage.Canyons;
        MapGrid g = grid;
        Parallel.For(0, count, i =>
        {
            double x = g.X(i), z = g.Z(i), elevation = drainage.ElevationAt(i);
            blocked[i] = g.IsEdge(i) || elevation < GenerationConstants.WaterLevel + DryMetres || !playable(x, z)
                || (continent.LakeAt(x, z) is Lake lake && elevation < lake.Level);
            canyon[i] = canyons.Any && canyons.At(x, z) is CanyonInfluence cut && cut.Depth >= design.CanyonLeastDepthMetres;
        });

        (double X, double Z)[] bridges = [.. bridgeTowns.Select(town => (town.X, town.Z))];
        bool Bridged(int node) => bridges.Any(b => Math.Abs(b.X - grid.X(node)) <= design.BridgeReachMetres && Math.Abs(b.Z - grid.Z(node)) <= design.BridgeReachMetres
            && (((b.X - grid.X(node)) * (b.X - grid.X(node))) + ((b.Z - grid.Z(node)) * (b.Z - grid.Z(node)))) <= design.BridgeReachMetres * design.BridgeReachMetres);
        WaterNetwork water = drainage.Network;
        foreach (Reach reach in water.Reaches)
        {
            if (reach.Flow < design.StreamLeastFlow) continue;
            for (int k = 0; k < reach.Nodes.Length; k++)
            {
                int node = reach.Nodes[k];
                if (node < 0 || node >= count || blocked[node]) continue;
                (TrailCrossing kind, double metres) = reach.Class switch
                {
                    Navigability.None => (TrailCrossing.Stream, design.StreamMetres),
                    Navigability.Canoe => SettledLand.Fordable(drainage, reach, k) ? (TrailCrossing.Ford, design.FordMetres) : (TrailCrossing.Wade, design.WadeMetres),
                    _ => Bridged(node) ? (TrailCrossing.Bridge, design.BridgeMetres) : (TrailCrossing.None, double.PositiveInfinity),
                };
                if (double.IsPositiveInfinity(metres))
                {
                    blocked[node] = true;
                    continue;
                }

                if (metres > crossMetres[node])
                {
                    crossMetres[node] = (float)metres;
                    crossing[node] = kind;
                }
            }
        }
    }

    internal TrailNetwork Network { get; }

    /// <summary>What a step into a node crosses.</summary>
    internal TrailCrossing CrossingAt(int node) => crossing[node];

    /// <summary>Whether no trail may step into a node: the sea, a lake, the grid's edge, unplayable land or an unbridged big river.</summary>
    internal bool Blocked(int node) => blocked[node];

    internal bool InCanyon(int node) => canyon[node];

    /// <summary>The node a settlement's trails start from: the nearest passable one off every river, within a few cells.</summary>
    internal int? Anchor(Settlement settlement)
    {
        int near = grid.Nearest(settlement.X, settlement.Z);
        return Settlements.Stand(grid, near, i => !blocked[i] && crossing[i] == TrailCrossing.None, AnchorCells);
    }

    /// <summary>What one step costs (m of easy walking), or infinity where it can't be taken.</summary>
    internal double StepCost(int a, int k)
    {
        int b = a + offsets[k];
        if (blocked[b]) return double.PositiveInfinity;
        double length = MapGrid.StepLengths[k] * grid.Spacing;
        double grade = Math.Abs(drainage.ElevationAt(b) - drainage.ElevationAt(a)) / length;
        if (grade > design.SteepestGrade) return double.PositiveInfinity;
        double scaled = grade / design.GradeScale;
        double step = (length * (1 + (scaled * scaled))) + crossMetres[b];
        if (k >= 4)
        {
            // A diagonal step slips between the two nodes beside it: where both carry a river, it crosses that river, and where
            // either of those is a river it may not cross (or the sea, or a lake), it may not slip past it.
            int c1 = a + (MapGrid.NeighbourX[k] > 0 ? offsets[0] : offsets[1]), c2 = a + (MapGrid.NeighbourZ[k] > 0 ? offsets[2] : offsets[3]);
            bool water1 = blocked[c1] || crossing[c1] != TrailCrossing.None, water2 = blocked[c2] || crossing[c2] != TrailCrossing.None;
            if (water1 && water2)
            {
                if (blocked[c1] || blocked[c2]) return double.PositiveInfinity;
                step += Math.Min(crossMetres[c1], crossMetres[c2]);
            }
        }

        if (canyon[b]) step += design.CanyonMetres;
        return Network.Uses(a, b) > 0 ? step * design.TrodShare : step;
    }

    /// <summary>
    /// Every lattice node a trail could reach from the trails laid so far (#11482): those joined to them by steps a route may take,
    /// so a place chosen there can be given a path.
    /// </summary>
    internal bool[] Reachable()
    {
        bool[] reached = new bool[blocked.Length];
        Queue<int> open = new();
        foreach (int node in Network.Nodes)
        {
            if (Network.Arms(node) == 0) continue;
            reached[node] = true;
            open.Enqueue(node);
        }

        while (open.TryDequeue(out int node))
            for (int k = 0; k < 8; k++)
            {
                int next = node + offsets[k];
                if (next < 0 || next >= reached.Length || reached[next] || !grid.IsInterior(next) || double.IsPositiveInfinity(StepCost(node, k))) continue;
                reached[next] = true;
                open.Enqueue(next);
            }

        return reached;
    }

    /// <summary>Lays the least-cost route between two anchors and adds it to the network; null where none exists.</summary>
    internal TrailRoute? Route(string fromKey, int from, string toKey, int to)
    {
        if (from == to) return null;
        int[]? nodes = Search(from, to);
        if (nodes is null) return null;
        double length = 0;
        int canyonNodes = 0;
        for (int i = 0; i < nodes.Length; i++)
        {
            if (i > 0) length += Math.Sqrt(Square(grid.X(nodes[i - 1]) - grid.X(nodes[i])) + Square(grid.Z(nodes[i - 1]) - grid.Z(nodes[i])));
            if (canyon[nodes[i]]) canyonNodes++;
        }

        (int streams, int fords, int wades, int bridges) = CountCrossings(nodes, (a, b) => EdgeCrossing(crossing, crossMetres, grid.Side, a, b));
        TrailRoute route = new(fromKey, toKey, nodes, length, streams, fords, wades, bridges, canyonNodes);
        Network.Add(route);
        return route;
    }

    /// <summary>
    /// What a step from one node to its neighbour crosses, as <see cref="StepCost"/> charges it: the river it steps into, or, on a
    /// diagonal step slipping between two river nodes, the cheaper of the two it crosses there.
    /// </summary>
    internal static TrailCrossing EdgeCrossing(IReadOnlyList<TrailCrossing> crossing, IReadOnlyList<float> crossMetres, int side, int a, int b)
    {
        if (crossing[b] != TrailCrossing.None) return crossing[b];
        int dx = (b % side) - (a % side), dz = (b / side) - (a / side);
        if (dx == 0 || dz == 0) return TrailCrossing.None;
        int c1 = a + dx, c2 = a + (dz * side);
        if (crossing[c1] == TrailCrossing.None || crossing[c2] == TrailCrossing.None) return TrailCrossing.None;
        return crossMetres[c1] <= crossMetres[c2] ? crossing[c1] : crossing[c2];
    }

    /// <summary>
    /// A route's river crossings by kind, from what each of its steps crosses: a run of steps across the same kind of crossing is
    /// one crossing, so a river a few nodes wide counts once, and a diagonal slip between two river nodes counts as the crossing it is.
    /// </summary>
    internal static (int Streams, int Fords, int Wades, int Bridges) CountCrossings(IReadOnlyList<int> nodes, Func<int, int, TrailCrossing> edge)
    {
        int streams = 0, fords = 0, wades = 0, bridges = 0;
        TrailCrossing last = TrailCrossing.None;
        for (int i = 1; i < nodes.Count; i++)
        {
            TrailCrossing here = edge(nodes[i - 1], nodes[i]);
            if (here != TrailCrossing.None && here != last)
            {
                switch (here)
                {
                    case TrailCrossing.Stream: streams++; break;
                    case TrailCrossing.Ford: fords++; break;
                    case TrailCrossing.Wade: wades++; break;
                    case TrailCrossing.Bridge: bridges++; break;
                }
            }

            last = here;
        }

        return (streams, fords, wades, bridges);
    }

    private int[]? Search(int from, int to)
    {
        foreach (int t in touched) cost[t] = double.PositiveInfinity;
        touched.Clear();
        double least = design.TrodShare * grid.Spacing;
        int side = grid.Side, tx = to % side, tz = to / side;
        double Heuristic(int n)
        {
            int dx = Math.Abs((n % side) - tx), dz = Math.Abs((n / side) - tz);
            return least * (Math.Max(dx, dz) + ((MapGrid.StepLengths[4] - 1) * Math.Min(dx, dz)));
        }

        PriorityQueue<int, double> open = new();
        cost[from] = 0;
        previous[from] = -1;
        touched.Add(from);
        open.Enqueue(from, Heuristic(from));
        while (open.TryDequeue(out int node, out double priority))
        {
            if (node == to) break;
            double here = cost[node];
            if (priority - Heuristic(node) > here + 1e-6) continue;
            for (int k = 0; k < 8; k++)
            {
                int next = node + offsets[k];
                if (next < 0 || next >= cost.Length || !grid.IsInterior(next)) continue;
                double step = StepCost(node, k);
                if (double.IsPositiveInfinity(step)) continue;
                double through = here + step;
                if (through >= cost[next]) continue;
                if (double.IsPositiveInfinity(cost[next])) touched.Add(next);
                cost[next] = through;
                previous[next] = node;
                open.Enqueue(next, through + Heuristic(next));
            }
        }

        if (double.IsPositiveInfinity(cost[to])) return null;
        List<int> path = [];
        for (int n = to; n >= 0; n = previous[n]) path.Add(n);
        path.Reverse();
        return [.. path];
    }

    private static double Square(double value) => value * value;
}

/// <summary>
/// The trails on the walked ground (#11454): each run of trail between crossroads, ends and settlements as a path smoothed off
/// the lattice and wandering a little about it, as wide as the routes along it make it; a column within a path's half-width,
/// ragged at its edge, is trodden earth. Built once, on first use; safe on workers.
/// </summary>
internal sealed class WalkedTrails
{
    /// <summary>A path's half-width (m) where one route runs, what each further route adds, and the most.</summary>
    internal const double HalfWidthMetres = 1, HalfWidthPerRoute = 0.25, WidestHalfMetres = 2;

    /// <summary>How far a path wanders off its smoothed line (m), over about this distance (m), and over how much of its ends it eases in.</summary>
    private const double WanderMetres = 10, EaseMetres = 120;
    private const int WanderScale = 180;

    /// <summary>The corner cutting passes that smooth a path off the lattice.</summary>
    private const int SmoothingPasses = 3;

    /// <summary>A path's edge is ragged by up to this share of its half-width.</summary>
    internal const double RaggedShare = 0.25;

    /// <summary>The spatial index's cell (m).</summary>
    private const double Cell = 32;

    private const ulong WanderSalt = 0x7A11_5E3D_11454UL;

    private readonly MapGrid grid;
    private readonly Dictionary<long, List<int>> index = [];
    private readonly List<(double AX, double AZ, double BX, double BZ, double HalfWidth)> segments = [];
    private readonly List<(int Uses, (double X, double Z)[] Points)> paths = [];
    private readonly List<int[]> pathChains = [];
    private readonly Dictionary<long, (int PathIndex, int EdgeIndex)> edgeToPath = [];
    private readonly ulong seed;

    internal WalkedTrails(TrailNetwork network, ulong seed)
    {
        this.grid = network.Grid;
        this.seed = seed ^ WanderSalt;
        MapGrid grid = network.Grid;
        HashSet<int> stops = [.. network.Anchors.Values];
        bool Stop(int node) => network.Arms(node) != 2 || stops.Contains(node);
        Dictionary<int, List<int>> adjacency = [];
        foreach ((int a, int b, int _) in network.Edges.OrderBy(e => e.A).ThenBy(e => e.B))
        {
            (adjacency.TryGetValue(a, out List<int>? la) ? la : adjacency[a] = []).Add(b);
            (adjacency.TryGetValue(b, out List<int>? lb) ? lb : adjacency[b] = []).Add(a);
        }

        HashSet<long> walkedEdges = [];
        void Walk(int start, int first)
        {
            List<int> chain = [start, first];
            walkedEdges.Add(TrailNetwork.EdgeKey(start, first));
            int uses = network.Uses(start, first);
            int at = first, from = start;
            while (!Stop(at) && at != start)
            {
                int onward = adjacency[at][0] == from ? adjacency[at][1] : adjacency[at][0];
                if (!walkedEdges.Add(TrailNetwork.EdgeKey(at, onward))) break;
                uses = Math.Max(uses, network.Uses(at, onward));
                chain.Add(onward);
                (from, at) = (at, onward);
            }

            AddPath([.. chain], [.. chain.Select(n => (grid.X(n), grid.Z(n)))], uses);
        }

        foreach (int node in adjacency.Keys.Order())
            if (Stop(node))
                foreach (int n in adjacency[node])
                    if (!walkedEdges.Contains(TrailNetwork.EdgeKey(node, n))) Walk(node, n);
        // Loops with no stop on them.
        foreach (int node in adjacency.Keys.Order())
            foreach (int n in adjacency[node])
                if (!walkedEdges.Contains(TrailNetwork.EdgeKey(node, n))) Walk(node, n);
    }

    /// <summary>The smoothed paths, in world metres, each with the most routes that run along it.</summary>
    internal IReadOnlyList<(int Uses, (double X, double Z)[] Points)> Paths => paths;

    /// <summary>
    /// Resolves the exact smoothed and wandered world-space polyline corresponding to an ordered sequence of lattice
    /// <paramref name="nodes"/> on the owning <see cref="TrailNetwork"/>, preserving direction and junction continuity (#11642).
    /// </summary>
    internal (double X, double Z)[] ResolvePolyline(int[] nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (nodes.Length == 0) return [];
        if (nodes.Length == 1) return [(grid.X(nodes[0]), grid.Z(nodes[0]))];

        List<(double X, double Z)> result = [];
        int i = 0;
        while (i + 1 < nodes.Length)
        {
            int a = nodes[i], b = nodes[i + 1];
            if (!edgeToPath.TryGetValue(TrailNetwork.EdgeKey(a, b), out (int PathIndex, int EdgeIndex) owner))
            {
                AppendPoint(result, (grid.X(a), grid.Z(a)));
                AppendPoint(result, (grid.X(b), grid.Z(b)));
                i++;
                continue;
            }

            int[] chain = pathChains[owner.PathIndex];
            (double X, double Z)[] pts = paths[owner.PathIndex].Points;
            bool forward = chain[owner.EdgeIndex] == a && chain[owner.EdgeIndex + 1] == b;
            int startEdge = owner.EdgeIndex;
            int endEdge = startEdge;
            int nextI = i + 1;

            while (nextI + 1 < nodes.Length)
            {
                if (forward)
                {
                    if (endEdge + 1 < chain.Length - 1
                        && chain[endEdge + 1] == nodes[nextI]
                        && chain[endEdge + 2] == nodes[nextI + 1])
                    {
                        endEdge++;
                        nextI++;
                        continue;
                    }
                }
                else
                {
                    if (endEdge - 1 >= 0
                        && chain[endEdge] == nodes[nextI]
                        && chain[endEdge - 1] == nodes[nextI + 1])
                    {
                        endEdge--;
                        nextI++;
                        continue;
                    }
                }

                break;
            }

            if (forward && startEdge == 0 && endEdge == chain.Length - 2)
            {
                for (int p = 0; p < pts.Length; p++)
                    AppendPoint(result, pts[p]);
            }
            else if (!forward && startEdge == chain.Length - 2 && endEdge == 0)
            {
                for (int p = pts.Length - 1; p >= 0; p--)
                    AppendPoint(result, pts[p]);
            }
            else
            {
                // Sub-chain slice fallback: locate nearest smoothed vertices to the consumed sub-chain endpoints.
                int startIdx = NearestVertexIndex(pts, grid.X(nodes[i]), grid.Z(nodes[i]));
                int endIdx = NearestVertexIndex(pts, grid.X(nodes[nextI]), grid.Z(nodes[nextI]));
                int step = startIdx <= endIdx ? 1 : -1;
                for (int p = startIdx; ; p += step)
                {
                    AppendPoint(result, pts[p]);
                    if (p == endIdx) break;
                }
            }

            i = nextI;
        }

        return [.. result];
    }

    private static void AppendPoint(List<(double X, double Z)> target, (double X, double Z) pt)
    {
        if (target.Count > 0)
        {
            (double lx, double lz) = target[^1];
            if (Math.Abs(lx - pt.X) <= 1e-9 && Math.Abs(lz - pt.Z) <= 1e-9)
                return;
        }

        target.Add(pt);
    }

    private static int NearestVertexIndex((double X, double Z)[] pts, double x, double z)
    {
        int best = 0;
        double bestDistSq = double.PositiveInfinity;
        for (int i = 0; i < pts.Length; i++)
        {
            double distSq = Square(pts[i].X - x) + Square(pts[i].Z - z);
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                best = i;
            }
        }

        return best;
    }

    /// <summary>Whether a column's middle lies on a trail's trodden earth.</summary>
    internal bool Trodden(double x, double z)
    {
        if (!index.TryGetValue(Key((long)Math.Floor(x / Cell), (long)Math.Floor(z / Cell)), out List<int>? near)) return false;
        double ragged = 1 - (RaggedShare * MapNoise.Unit(seed, (long)Math.Floor(x), (long)Math.Floor(z)));
        foreach (int s in near)
        {
            (double ax, double az, double bx, double bz, double half) = segments[s];
            double dx = bx - ax, dz = bz - az, lengthSquared = (dx * dx) + (dz * dz);
            double t = lengthSquared > 0 ? Math.Clamp((((x - ax) * dx) + ((z - az) * dz)) / lengthSquared, 0, 1) : 0;
            double ex = x - ax - (dx * t), ez = z - az - (dz * t), reach = half * ragged;
            if ((ex * ex) + (ez * ez) <= reach * reach) return true;
        }

        return false;
    }

    /// <summary>A path's half-width (m) where this many routes run along it.</summary>
    internal static double HalfWidth(int uses) => Math.Min(WidestHalfMetres, HalfWidthMetres + (HalfWidthPerRoute * Math.Max(0, uses - 1)));

    private void AddPath(int[] chain, (double X, double Z)[] points, int uses)
    {
        for (int pass = 0; pass < SmoothingPasses; pass++) points = CutCorners(points);
        points = Wander(points);
        int pathIndex = paths.Count;
        paths.Add((uses, points));
        pathChains.Add(chain);
        for (int i = 0; i + 1 < chain.Length; i++)
            edgeToPath[TrailNetwork.EdgeKey(chain[i], chain[i + 1])] = (pathIndex, i);
        double half = HalfWidth(uses);
        for (int i = 0; i + 1 < points.Length; i++)
        {
            (double ax, double az) = points[i];
            (double bx, double bz) = points[i + 1];
            int s = segments.Count;
            segments.Add((ax, az, bx, bz, half));
            for (long cz = (long)Math.Floor((Math.Min(az, bz) - half) / Cell); cz <= (long)Math.Floor((Math.Max(az, bz) + half) / Cell); cz++)
            for (long cx = (long)Math.Floor((Math.Min(ax, bx) - half) / Cell); cx <= (long)Math.Floor((Math.Max(ax, bx) + half) / Cell); cx++)
            {
                long key = Key(cx, cz);
                if (!index.TryGetValue(key, out List<int>? list)) index[key] = list = [];
                list.Add(s);
            }
        }
    }

    /// <summary>One pass of corner cutting (Chaikin's), the ends kept where they are so paths still meet.</summary>
    private static (double X, double Z)[] CutCorners((double X, double Z)[] points)
    {
        if (points.Length < 3) return points;
        List<(double X, double Z)> cut = [points[0]];
        for (int i = 0; i + 1 < points.Length; i++)
        {
            (double ax, double az) = points[i];
            (double bx, double bz) = points[i + 1];
            if (i > 0) cut.Add(((0.75 * ax) + (0.25 * bx), (0.75 * az) + (0.25 * bz)));
            if (i + 2 < points.Length) cut.Add(((0.25 * ax) + (0.75 * bx), (0.25 * az) + (0.75 * bz)));
        }

        cut.Add(points[^1]);
        return [.. cut];
    }

    /// <summary>Moves each point across its path by a smooth seeded wander that eases to nothing at the ends.</summary>
    private (double X, double Z)[] Wander((double X, double Z)[] points)
    {
        if (points.Length < 3) return points;
        double[] along = new double[points.Length];
        for (int i = 1; i < points.Length; i++)
            along[i] = along[i - 1] + Math.Sqrt(Square(points[i].X - points[i - 1].X) + Square(points[i].Z - points[i - 1].Z));
        double total = along[^1];
        (double X, double Z)[] moved = new (double X, double Z)[points.Length];
        moved[0] = points[0];
        moved[^1] = points[^1];
        for (int i = 1; i + 1 < points.Length; i++)
        {
            double tx = points[i + 1].X - points[i - 1].X, tz = points[i + 1].Z - points[i - 1].Z, length = Math.Sqrt((tx * tx) + (tz * tz));
            if (length <= 0)
            {
                moved[i] = points[i];
                continue;
            }

            double ease = Math.Clamp(Math.Min(along[i], total - along[i]) / EaseMetres, 0, 1);
            double offset = WanderMetres * ease * ((2 * TerrainRecipe.ValueNoise(seed, points[i].X, points[i].Z, WanderScale)) - 1);
            moved[i] = (points[i].X - (tz / length * offset), points[i].Z + (tx / length * offset));
        }

        return moved;
    }

    private static long Key(long cx, long cz) => (cx << 32) ^ (cz & uint.MaxValue);

    private static double Square(double value) => value * value;
}
