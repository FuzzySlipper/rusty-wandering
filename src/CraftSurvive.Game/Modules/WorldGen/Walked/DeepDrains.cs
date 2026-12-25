using System.Numerics;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>What a deep drain's outlet is (#11290): where the limestone's water comes back to the surface.</summary>
internal enum DeepDrainOutletKind : byte
{
    /// <summary>A walked river's node that still runs.</summary>
    River = 0,
    /// <summary>A lake's water over the limestone.</summary>
    Lake = 1,
    /// <summary>The sea.</summary>
    Sea = 2,
    /// <summary>The limestone's edge, where it meets other rock: a contact spring.</summary>
    Contact = 3,
}

/// <summary>The settings a deep-drain field is made with (#11290).</summary>
/// <param name="Grade">How much the drain's level rises a metre upstream from its outlet.</param>
/// <param name="CoverMetres">How much rock a drain keeps over it; where the ground is lower, it dips under as a sump.</param>
/// <param name="ConduitSquareKilometres">The limestone a node must gather before a conduit forms there.</param>
/// <param name="TableShare">How much of the rock over the graded level the water table follows the ground by.</param>
/// <param name="FractureMetres">The fracture noise on the water table, metres.</param>
internal sealed record DeepDrainRecipe(double Grade, double CoverMetres, double ConduitSquareKilometres, double TableShare = 0.15, double FractureMetres = 2)
{
    internal static DeepDrainRecipe Default { get; } = new(0.005, 20, 4);
}

/// <summary>
/// The limestone's deep drainage (#11290, proposal): over the walked drainage's lattice, every limestone node's water runs
/// underground to the outlet that gives it the lowest level, a river, lake or sea surface or the limestone's edge, rising by
/// <see cref="DeepDrainRecipe.Grade"/> a metre away from it, as groundwater does under a karst range. Each node keeps its level
/// (the drain's floor under it), the next node toward its outlet and the limestone it gathers; a conduit forms where that
/// reaches <see cref="DeepDrainRecipe.ConduitSquareKilometres"/>, so conduits branch like a river network, underground.
/// Made once for a whole world from its drainage, so every region tile agrees.
/// </summary>
internal sealed class DeepDrainField
{
    internal MapGrid Grid { get; }
    internal DeepDrainRecipe Recipe { get; }

    /// <summary>The drain's floor under a node (world Y), NaN off limestone.</summary>
    internal float[] Level { get; }

    /// <summary>The next node toward the outlet, -1 at an outlet or off limestone.</summary>
    internal int[] Next { get; }

    /// <summary>Each node's outlet node, -1 off limestone.</summary>
    internal int[] Outlet { get; }

    /// <summary>The limestone each node gathers, km2 (its own and every node draining through it).</summary>
    internal float[] Gathered { get; }

    /// <summary>What each outlet node is.</summary>
    internal Dictionary<int, DeepDrainOutletKind> Outlets { get; }

    /// <summary>The nodes from first reached to last: each comes after the node it drains to.</summary>
    internal int[] Order { get; }

    internal double Milliseconds { get; }

    internal bool Conduit(int node) => Gathered[node] >= Recipe.ConduitSquareKilometres;

    /// <summary>The same field read with another conduit size: the levels and the gathering do not depend on it.</summary>
    internal DeepDrainField With(double conduitSquareKilometres) =>
        new(Grid, Recipe with { ConduitSquareKilometres = conduitSquareKilometres }, Level, Next, Outlet, Gathered, Outlets, Order, Milliseconds);

    private DeepDrainField(MapGrid grid, DeepDrainRecipe recipe, float[] level, int[] next, int[] outlet, float[] gathered,
        Dictionary<int, DeepDrainOutletKind> outlets, int[] order, double milliseconds)
    {
        Grid = grid;
        Recipe = recipe;
        Level = level;
        Next = next;
        Outlet = outlet;
        Gathered = gathered;
        Outlets = outlets;
        Order = order;
        Milliseconds = milliseconds;
    }

    /// <summary>A world's deep-drain field from its drainage and rock.</summary>
    internal static DeepDrainField Build(WorldMap continent, MapDrainage drainage, DeepDrainRecipe recipe)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        MapGrid grid = drainage.Grid;
        int count = grid.Count;
        bool[] karst = new bool[count];
        Parallel.For(0, count, i => karst[i] = continent.Contains(grid.X(i), grid.Z(i))
            && UndergroundPlan.SolubilityAt(continent, grid.X(i), grid.Z(i)) >= UndergroundPlan.KarstThreshold);
        bool[] wet = new bool[count];
        foreach (Reach reach in drainage.Network.Reaches)
        {
            foreach (int node in reach.Nodes)
            {
                if (!drainage.Dry(node)) wet[node] = true;
            }
        }

        double[] seed = new double[count];
        DeepDrainOutletKind[] kindAt = new DeepDrainOutletKind[count];
        Parallel.For(0, count, i =>
        {
            seed[i] = double.PositiveInfinity;
            if (!karst[i]) return;
            double ground = drainage.ElevationAt(i);
            if (ground < GenerationConstants.WaterLevel)
            {
                (seed[i], kindAt[i]) = (GenerationConstants.WaterLevel, DeepDrainOutletKind.Sea);
                return;
            }

            double lake = continent.LakeLevelAt(grid.X(i), grid.Z(i));
            if (double.IsFinite(lake) && lake >= ground)
            {
                (seed[i], kindAt[i]) = (lake, DeepDrainOutletKind.Lake);
                return;
            }

            if (wet[i])
            {
                (seed[i], kindAt[i]) = (ground, DeepDrainOutletKind.River);
                return;
            }

            for (int k = 0; k < 8; k++)
            {
                int n = grid.Neighbour(i, k);
                if (n >= 0 && !karst[n] && drainage.ElevationAt(n) <= ground)
                {
                    (seed[i], kindAt[i]) = (ground, DeepDrainOutletKind.Contact);
                    return;
                }
            }
        });

        // First the graded level from the outlets alone: the lowest any outlet allows a node, rising by the grade away from it.
        double[] graded = (double[])seed.Clone();
        Settle(grid, karst, seed, graded, (_, from, k) => from + (grid.Spacing * recipe.Grade * MapGrid.NeighbourLength(k)), null, null, null);

        // The water table a conduit follows: the graded level raised toward the ground by a share of the rock over it, so it
        // stands higher under the hills and lower under the valleys, as a karst range's water table does, and conduits gather
        // under the valleys rather than in straight lines to the outlet. A little fracture noise parts ties on flat ground.
        double[] table = new double[count];
        ulong noiseSeed = continent.Configuration.Contract.GeographyNoiseSeed ^ FractureSalt;
        Parallel.For(0, count, i =>
        {
            if (!karst[i]) return;
            double over = Math.Max(0, drainage.ElevationAt(i) - graded[i]);
            table[i] = graded[i] + (recipe.TableShare * over) + (recipe.FractureMetres * TerrainRecipe.HashUnit(TerrainRecipe.CoordinateHash(noiseSeed, i % grid.Side, i / grid.Side)));
        });

        // Then each node drains to its lowest settled neighbour on that table (a priority flood), and its floor is the graded
        // floor along the way it takes, from its outlet up.
        int[] next = new int[count], outlet = new int[count];
        Array.Fill(next, -1);
        Array.Fill(outlet, -1);
        for (int i = 0; i < count; i++)
        {
            if (double.IsFinite(seed[i])) outlet[i] = i;
        }

        double[] key = (double[])seed.Clone();
        List<int> order = [];
        Settle(grid, karst, seed, key, (n, from, _) => Math.Max(table[n], from), next, outlet, order);
        float[] level = new float[count];
        Array.Fill(level, float.NaN);
        foreach (int node in order)
        {
            int to = next[node];
            level[node] = to < 0 ? (float)seed[node] : level[to] + (float)(recipe.Grade * Distance(grid, node, to));
        }

        // An outlet reached through a lower neighbour is no outlet: it drains on.
        Dictionary<int, DeepDrainOutletKind> outlets = [];
        foreach (int node in order)
        {
            if (next[node] < 0) outlets[node] = kindAt[node];
        }

        double cell = grid.Spacing * grid.Spacing / 1e6;
        float[] gathered = new float[count];
        for (int k = order.Count - 1; k >= 0; k--)
        {
            int node = order[k];
            gathered[node] += (float)cell;
            if (next[node] >= 0) gathered[next[node]] += gathered[node];
        }

        return new DeepDrainField(grid, recipe, level, next, outlet, gathered, outlets, [.. order],
            System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private const ulong FractureSalt = 0x7A3D5E91C04B26F8UL;

    private static double Distance(MapGrid grid, int a, int b) =>
        Math.Sqrt(((grid.X(a) - grid.X(b)) * (grid.X(a) - grid.X(b))) + ((grid.Z(a) - grid.Z(b)) * (grid.Z(a) - grid.Z(b))));

    /// <summary>
    /// A best-first settling of the limestone from its outlets: each node takes the least key any settled neighbour offers it
    /// (<paramref name="offer"/>: the node, the neighbour's key and the step's index), or its own seed if that is less. With
    /// <paramref name="next"/> it records where each node drains, and the settling order.
    /// </summary>
    private static void Settle(MapGrid grid, bool[] karst, double[] seed, double[] key, Func<int, double, int, double> offer, int[]? next, int[]? outlet, List<int>? order)
    {
        PriorityQueue<int, double> open = new();
        for (int i = 0; i < seed.Length; i++)
        {
            if (double.IsFinite(seed[i])) open.Enqueue(i, seed[i]);
        }

        bool[] done = new bool[seed.Length];
        while (open.TryDequeue(out int node, out double at))
        {
            if (done[node] || at > key[node]) continue;
            done[node] = true;
            order?.Add(node);
            for (int k = 0; k < 8; k++)
            {
                int n = grid.Neighbour(node, k);
                if (n < 0 || !karst[n] || done[n]) continue;
                double candidate = offer(n, at, k);
                if (candidate >= key[n]) continue;
                key[n] = candidate;
                if (next is not null) next[n] = node;
                if (outlet is not null) outlet[n] = outlet[node];
                open.Enqueue(n, candidate);
            }
        }
    }
}

/// <summary>
/// A cave system's site joined to a deep drain (#11290): the conduit node it is fed into, the drain's floor there, how far along
/// the drain that node lies from the outlet, and the floor the site's lowest level was estimated at from the cheap layer.
/// </summary>
internal sealed record DeepDrainJoin(string SiteId, int Drain, int Node, float Level, float AlongMetres, float EstimatedFloor);

/// <summary>
/// One deep drain (#11290): its outlet (where it comes back to the surface), the limestone it gathers and the water that makes,
/// the sites it joins nearest its outlet first, and the conduit nodes carved for them (each runs to <see cref="DeepDrainPlan.NextOf"/>).
/// </summary>
internal sealed record DeepDrain(int Id, int Outlet, DeepDrainOutletKind Kind, double OutletX, double OutletZ, float OutletLevel, float GatheredSquareKilometres,
    float Flow, IReadOnlyList<DeepDrainJoin> Joins, IReadOnlyList<int> Nodes, float DeepestCover, float CarvedMetres);

/// <summary>
/// The world's deep drains (#11290), decided once for the whole world from cheap data so every region tile agrees and no far
/// tile is built: the deep-drain field over the drainage, and every site of the plan's skeleton with its lowest level's floor
/// estimated from the drainage's ground and rivers as the plan reads its base level. A site joins the drain whose conduit runs
/// within <see cref="FeedReachMetres"/> where its floor stands no more than <see cref="MostDropMetres"/> above it; a drain is
/// built where it joins at least <see cref="LeastJoins"/> sites, at most <see cref="MostJoins"/> of them, nearest its outlet
/// first, and runs <see cref="DeepMetres"/> under the ground somewhere; its conduit is carved from each joined site's node down
/// to the outlet.
/// </summary>
internal sealed class DeepDrainPlan
{
    internal const double FeedReachMetres = 1_000;
    internal const double MostDropMetres = UndergroundNetworks.MostLevelsApart * 64;
    internal const int LeastJoins = 2, MostJoins = 20;
    internal const double DeepMetres = 64;

    /// <summary>A drain's id where it stands among systems and springs: an underway's target, its resurgence's film, a census's rows.</summary>
    internal static string IdOf(int drain) => $"dd:{drain}";

    /// <summary>The spatial index's cell, metres.</summary>
    private const double CellMetres = 512;

    private readonly Dictionary<string, DeepDrainJoin> joins;
    private readonly Dictionary<int, CarvedNode> carved;
    private readonly Dictionary<int, int> upstream = [];
    private readonly Dictionary<(long, long), List<int>> cells;

    internal MapGrid Grid { get; }
    internal DeepDrainRecipe Recipe { get; }
    internal IReadOnlyList<DeepDrain> Drains { get; }
    internal double Milliseconds { get; }

    /// <summary>The field the plan was made from: kept only when asked for (a census's rasters), else null.</summary>
    internal DeepDrainField? Field { get; }

    private DeepDrainPlan(MapGrid grid, DeepDrainRecipe recipe, IReadOnlyList<DeepDrain> drains, Dictionary<string, DeepDrainJoin> joins,
        Dictionary<int, CarvedNode> carved, DeepDrainField? field, double milliseconds)
    {
        Grid = grid;
        Recipe = recipe;
        Drains = drains;
        this.joins = joins;
        this.carved = carved;
        Field = field;
        Milliseconds = milliseconds;
        cells = [];
        foreach ((int node, CarvedNode at) in carved.OrderBy(c => c.Key))
        {
            int next = at.Next;
            if (next >= 0 && (!upstream.TryGetValue(next, out int known) || carved[known].Gathered < at.Gathered)) upstream[next] = node;
            foreach (int end in next >= 0 ? [node, next] : new[] { node })
            {
                (long, long) cell = Cell(grid.X(end), grid.Z(end));
                if (!cells.TryGetValue(cell, out List<int>? list)) cells[cell] = list = [];
                if (list.Count == 0 || list[^1] != node) list.Add(node);
            }
        }
    }

    /// <summary>The drain a site joins, or null.</summary>
    internal DeepDrainJoin? JoinOf(string siteId) => joins.TryGetValue(siteId, out DeepDrainJoin? join) ? join : null;

    /// <summary>Whether a node is carved, and its floor, the next node toward the outlet (-1 at it) and its drain.</summary>
    internal bool Carved(int node, out float level, out int next, out int drain)
    {
        bool known = carved.TryGetValue(node, out CarvedNode at);
        (level, next, drain) = (at.Level, at.Next, at.Drain);
        return known;
    }

    /// <summary>A carved node, or null.</summary>
    internal CarvedNode? At(int node) => carved.TryGetValue(node, out CarvedNode at) ? at : null;

    /// <summary>The carved node above a node that gathers the most (its main way up), or -1 at a head.</summary>
    internal int UpstreamOf(int node) => upstream.TryGetValue(node, out int up) ? up : -1;

    /// <summary>A carved node of the drains: its floor, the next node toward the outlet (-1 at it), its drain, the rock over it on the lattice, and the limestone it gathers.</summary>
    internal readonly record struct CarvedNode(float Level, int Next, int Drain, float Cover, float Gathered);

    /// <summary>The carved nodes whose segment to the next node may reach into a rectangle of the world.</summary>
    internal IEnumerable<int> CarvedNear(double minX, double minZ, double maxX, double maxZ)
    {
        double margin = Grid.Spacing * 1.5;
        HashSet<int> seen = [];
        for (long cz = (long)Math.Floor((minZ - margin) / CellMetres); cz <= (long)Math.Floor((maxZ + margin) / CellMetres); cz++)
        for (long cx = (long)Math.Floor((minX - margin) / CellMetres); cx <= (long)Math.Floor((maxX + margin) / CellMetres); cx++)
        {
            if (!cells.TryGetValue((cx, cz), out List<int>? list)) continue;
            foreach (int node in list)
            {
                if (seen.Add(node)) yield return node;
            }
        }
    }

    private static (long, long) Cell(double x, double z) => ((long)Math.Floor(x / CellMetres), (long)Math.Floor(z / CellMetres));

    /// <summary>The world's deep drains from its drainage and the plan's sites.</summary>
    internal static DeepDrainPlan Build(WorldMap continent, MapDrainage drainage, IEnumerable<UndergroundSite> sites, UndergroundCoarseness coarseness,
        DeepDrainRecipe recipe, bool keepField = false)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        DeepDrainField field = DeepDrainField.Build(continent, drainage, recipe);
        MapGrid grid = field.Grid;
        float[] along = new float[grid.Count];
        foreach (int node in field.Order)
        {
            int next = field.Next[node];
            along[node] = next < 0 ? 0 : along[next] + (float)Distance(grid, node, next);
        }

        UndergroundSite[] all = [.. sites];
        DeepDrainJoin?[] found = new DeepDrainJoin?[all.Length];
        Parallel.For(0, all.Length, i =>
        {
            UndergroundSite site = all[i];
            int node = NearestConduit(field, site.X, site.Z, FeedReachMetres);
            if (node < 0) return;
            double floor = EstimatedFloor(continent, drainage, coarseness, site.X, site.Z);
            if (floor - field.Level[node] > MostDropMetres) return;
            found[i] = new DeepDrainJoin(site.Id, field.Outlet[node], node, field.Level[node], along[node], (float)floor);
        });

        Dictionary<string, DeepDrainJoin> joins = [];
        Dictionary<int, CarvedNode> carved = [];
        List<DeepDrain> drains = [];
        foreach (IGrouping<int, DeepDrainJoin> group in found.OfType<DeepDrainJoin>().GroupBy(j => j.Drain).OrderBy(g => g.Key))
        {
            DeepDrainJoin[] taken = [.. group.OrderBy(j => j.AlongMetres).ThenBy(j => j.SiteId, StringComparer.Ordinal).Take(MostJoins)];
            if (taken.Length < LeastJoins) continue;
            HashSet<int> nodes = [];
            foreach (DeepDrainJoin join in taken)
            {
                for (int n = join.Node; n >= 0 && nodes.Add(n); n = field.Next[n]) { }
            }

            double deepest = nodes.Max(n => drainage.ElevationAt(n) - field.Level[n]);
            if (deepest < DeepMetres) continue;
            int outlet = group.Key;
            int id = drains.Count;
            double metres = nodes.Sum(n => field.Next[n] >= 0 ? Distance(grid, n, field.Next[n]) : 0);
            int[] ordered = [.. nodes.Order()];
            foreach (int n in ordered) carved[n] = new CarvedNode(field.Level[n], field.Next[n], id, drainage.ElevationAt(n) - field.Level[n], field.Gathered[n]);
            DeepDrainJoin[] mine = [.. taken.Select(j => j with { Drain = id })];
            foreach (DeepDrainJoin join in mine) joins[join.SiteId] = join;
            float gathered = field.Gathered[outlet];
            drains.Add(new DeepDrain(id, outlet, field.Outlets[outlet], grid.X(outlet), grid.Z(outlet), field.Level[outlet], gathered,
                (float)WaterBudget.Flow(gathered), mine, ordered, (float)deepest, (float)metres));
        }

        return new DeepDrainPlan(grid, recipe, drains, joins, carved, keepField ? field : null,
            System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    /// <summary>
    /// A site's lowest level's floor as the plan would set it, estimated from the drainage's ground and rivers rather than the
    /// walked ground (which would build the site's region tile): the base level as the plan reads it (the lowest of its probe
    /// rings and the river nodes within reach, a farther one lower by the fall to it), the lowest level a share of a box below
    /// it, unless the levels run out first.
    /// </summary>
    internal static double EstimatedFloor(WorldMap continent, MapDrainage drainage, UndergroundCoarseness coarseness, double x, double z)
    {
        double here = drainage.GroundAt(x, z);
        List<(double Distance, double Y)> candidates = [];
        foreach (double radius in UndergroundPlan.BaseProbeRadii)
        {
            for (int d = 0; d < UndergroundPlan.BaseProbeDirections; d++)
            {
                double angle = d * (Math.PI * 2.0 / UndergroundPlan.BaseProbeDirections);
                double px = x + (Math.Cos(angle) * radius), pz = z + (Math.Sin(angle) * radius);
                if (!continent.Contains(px, pz)) continue;
                double lake = continent.LakeLevelAt(px, pz);
                candidates.Add((radius, Math.Max(drainage.GroundAt(px, pz), double.IsFinite(lake) ? lake : double.NegativeInfinity)));
            }
        }

        foreach (RiverNode node in drainage.RiverNodesWithin(x, z, UndergroundPlan.BaseProbeRadii[^1]))
        {
            if (node.Distance > 0) candidates.Add((node.Distance, node.Surface));
        }

        // As the plan's rule: nearest first, a farther one lower by more than the slope a stream falls over the way to it.
        double lowest = here;
        foreach ((double distance, double y) in candidates.OrderBy(c => c.Distance))
        {
            if (y < lowest - (distance * UndergroundPlan.BaseFallPerMetre)) lowest = y;
        }

        double baseY = Math.Max(lowest, GenerationConstants.WaterLevel);
        double by = coarseness.BoxMetresY;
        double level0 = baseY - (by * UndergroundPlan.BaseLevelShareOfBox);
        int levels = (int)Math.Floor((here - UndergroundPlan.BoxCoverMetres - level0) / by);
        if (levels > coarseness.MaxLevels) level0 = here - UndergroundPlan.BoxCoverMetres - (coarseness.MaxLevels * by);
        else if (levels < 1) level0 = here - UndergroundPlan.BoxCoverMetres - by;
        return Math.Max(level0, UndergroundPlan.MinimumBoxFloorY);
    }

    private static int NearestConduit(DeepDrainField field, double x, double z, double reach)
    {
        MapGrid grid = field.Grid;
        int centre = grid.Nearest(x, z), r = (int)Math.Ceiling(reach / grid.Spacing);
        int cx = centre % grid.Side, cz = centre / grid.Side;
        int best = -1;
        double bestSquared = reach * reach;
        for (int dz = -r; dz <= r; dz++)
        for (int dx = -r; dx <= r; dx++)
        {
            int ix = cx + dx, iz = cz + dz;
            if (ix < 0 || iz < 0 || ix >= grid.Side || iz >= grid.Side) continue;
            int node = (iz * grid.Side) + ix;
            if (!field.Conduit(node)) continue;
            double squared = ((grid.X(node) - x) * (grid.X(node) - x)) + ((grid.Z(node) - z) * (grid.Z(node) - z));
            if (squared <= bestSquared) (best, bestSquared) = (squared == bestSquared && best >= 0 && best < node ? best : node, squared);
        }

        return best;
    }

    private static double Distance(MapGrid grid, int a, int b) =>
        Math.Sqrt(((grid.X(a) - grid.X(b)) * (grid.X(a) - grid.X(b))) + ((grid.Z(a) - grid.Z(b)) * (grid.Z(a) - grid.Z(b))));
}

/// <summary>
/// A deep drain's passages (#11290): its carved conduit as a streamway, each lattice stretch smoothed through the nodes either
/// side, its floor on the drain's graded floor, carried by a placement of its own; and the feeder from a joined system's lowest
/// level down to it. A stretch is left uncarved where the rock over it thins: a sump, flooded, which divides the drain into reaches.
/// </summary>
internal static class DeepDrainPassages
{
    /// <summary>The streamway's section against a tendril's: about 7 m across and 6 m tall.</summary>
    internal const float Scale = 1.8f;

    /// <summary>A carrier's key: no landmark cell, planned system, tower or structure reaches it.</summary>
    internal const long KeyBase = 5L << 44;

    /// <summary>The walked ground a stretch keeps over its roof; where the ground comes nearer, the stretch is a sump.</summary>
    internal const double RoofMetres = 12;

    /// <summary>How many straight legs a lattice stretch is drawn with, and the most points a tendril piece holds.</summary>
    private const int Legs = 4, SegmentPoints = 64;

    private const float Step = UndergroundTrunkEnd.TrunkStepMetres;
    private const ulong StretchSalt = 0x3D7A_91C5_E8B2_0F64UL;

    /// <summary>The middle of the passage over a carved node: its floor a section's floor-depth under the centre.</summary>
    internal static Vector3 Centre(DeepDrainPlan plan, int node) =>
        new((float)plan.Grid.X(node), plan.At(node)!.Value.Level + (CavePlacement.TendrilFloorBelowCentre * Scale), (float)plan.Grid.Z(node));

    /// <summary>
    /// A carved node's stretch down to the next node, as tendril pieces: empty at the outlet, where either end lies under less
    /// than the plan's cover (a sump on the lattice), and leg by leg where the walked ground comes within <see cref="RoofMetres"/>
    /// of the roof.
    /// </summary>
    internal static IReadOnlyList<CaveTendril> Stretch(DeepDrainPlan plan, int node, Func<double, double, double> ground, ulong seed)
    {
        if (plan.At(node) is not DeepDrainPlan.CarvedNode at || at.Next < 0 || plan.At(at.Next) is not DeepDrainPlan.CarvedNode below) return [];
        if (at.Cover < plan.Recipe.CoverMetres || below.Cover < plan.Recipe.CoverMetres) return [];
        Vector3 p1 = Centre(plan, node), p2 = Centre(plan, at.Next);
        int up = plan.UpstreamOf(node);
        Vector3 p0 = up >= 0 ? Centre(plan, up) : p1 + (p1 - p2);
        Vector3 p3 = below.Next >= 0 ? Centre(plan, below.Next) : p2 + (p2 - p1);
        Vector3[] knots = new Vector3[Legs + 1];
        for (int k = 0; k <= Legs; k++)
        {
            float t = (float)k / Legs;
            Vector3 c = CatmullRom(p0, p1, p2, p3, t);
            knots[k] = new Vector3(c.X, p1.Y + ((p2.Y - p1.Y) * t), c.Z);
        }

        float roof = CavePlacement.TendrilHalfHeight * Scale;
        List<CaveTendril> tendrils = [];
        ulong salt = CavePlacement.Mix(seed ^ StretchSalt ^ (ulong)node);
        for (int k = 0; k < Legs; k++)
        {
            Vector3 a = knots[k], b = knots[k + 1], m = (a + b) * 0.5f;
            if (Thin(ground, a, roof) || Thin(ground, m, roof) || Thin(ground, b, roof)) continue;
            Leg(a, b, tendrils, CavePlacement.Mix(salt ^ (ulong)k));
        }

        return tendrils;
    }

    private static bool Thin(Func<double, double, double> ground, Vector3 at, float roof) => ground(at.X, at.Z) < at.Y + roof + RoofMetres;

    private static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        float t2 = t * t, t3 = t2 * t;
        return 0.5f * ((2f * p1) + ((p2 - p0) * t) + (((2f * p0) - (5f * p1) + (4f * p2) - p3) * t2) + (((3f * p1) - p0 - (3f * p2) + p3) * t3));
    }

    /// <summary>A straight leg as tendril pieces, a step apart along its main axis, so each piece's wall is searched near its own run.</summary>
    private static void Leg(Vector3 from, Vector3 to, List<CaveTendril> tendrils, ulong salt)
    {
        Vector3 d = to - from;
        bool alongX = MathF.Abs(d.X) >= MathF.Abs(d.Z);
        float main = alongX ? d.X : d.Z;
        int fx = alongX ? Math.Sign(main) : 0, fz = alongX ? 0 : Math.Sign(main);
        if (fx == 0 && fz == 0) return;
        int steps = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(main) / Step));
        for (int first = 0, piece = 0; first < steps; first += SegmentPoints, piece++)
        {
            int last = Math.Min(steps, first + SegmentPoints);
            Vector3[] path = [.. Enumerable.Range(first, last - first + 1).Select(i => Vector3.Lerp(from, to, (float)i / steps))];
            tendrils.Add(new CaveTendril(path, fx, fz, CavePlacement.Mix(salt ^ (ulong)piece), Scale));
        }
    }

    /// <summary>
    /// A joined system's feeder (#11290): a trunk end from a port on one of its lowest boxes to the drain's passage, at a carved
    /// node of its drain that is no sump. Of the lowest boxes and the drain's nodes within reach, the pair whose way is no steeper
    /// than a trunk's and shortest, else the least steep; the port on the box's face toward the node. Null where no node serves.
    /// </summary>
    internal static UndergroundTrunkEnd? Feeder(DeepDrainPlan plan, DeepDrainJoin join, UndergroundSystem system)
    {
        int low = system.Boxes.Min(b => b.GridY);
        (UndergroundBox Box, int Node, UndergroundFace Face, float U, Vector3 Port, float Run, double Grade)? best = null;
        double reach = DeepDrainPlan.FeedReachMetres + 64;
        foreach (UndergroundBox box in system.Boxes.Where(b => b.GridY == low))
        {
            double cx = box.OriginX + (box.ChunksX * 8.0), cz = box.OriginZ + (box.ChunksZ * 8.0);
            foreach (int node in plan.CarvedNear(cx - reach, cz - reach, cx + reach, cz + reach).Order())
            {
                if (plan.At(node) is not DeepDrainPlan.CarvedNode at || at.Drain != join.Drain || at.Cover < plan.Recipe.CoverMetres) continue;
                Vector3 target = Centre(plan, node);
                (Vector3 port, UndergroundFace face, float u) = Port(box, target);
                float run = MathF.Sqrt(((target.X - port.X) * (target.X - port.X)) + ((target.Z - port.Z) * (target.Z - port.Z)));
                if (run > reach || run < UndergroundNetworks.IntoBoxMetres * 2) continue;
                // The way out runs along its face's axis a step a point, so it must lead out more than aside.
                bool alongX = face is UndergroundFace.PosX or UndergroundFace.NegX;
                float outward = MathF.Abs(alongX ? target.X - port.X : target.Z - port.Z), aside = MathF.Abs(alongX ? target.Z - port.Z : target.X - port.X);
                if (outward < aside) continue;
                double grade = Math.Abs(target.Y - port.Y) / run;
                bool walks = grade <= UndergroundNetworks.MostGrade;
                bool better = best is not { } known
                    || (walks && (known.Grade > UndergroundNetworks.MostGrade || run < known.Run))
                    || (!walks && known.Grade > UndergroundNetworks.MostGrade && grade < known.Grade);
                if (better) best = (box, node, face, u, port, run, grade);
            }
        }

        if (best is not { } chosen) return null;
        Vector3 end = Centre(plan, chosen.Node);
        IReadOnlyList<Vector3> path = UndergroundNetworks.Half(chosen.Port, end, chosen.Face);
        return new UndergroundTrunkEnd($"dd:{join.Drain}:{system.Id}", $"drain:{join.Drain}", chosen.Box.Index, chosen.Face, chosen.U, UndergroundNetworks.TrunkPortHeight,
            chosen.Grade > UndergroundNetworks.MostGrade ? Pitched(path) : path, Vector3.Distance(chosen.Port, end));
    }

    /// <summary>The most a feeder's pitch drops, metres: within a stamina bar's climb (about 9 m), so its ledges are the rests on the way back up.</summary>
    internal const float MostPitchMetres = 8f;

    /// <summary>The least run of a feeder's rest ledge, metres: room to land from the pitch above and stand clear of the one below.</summary>
    internal const float LeastLedgeMetres = 6f;

    /// <summary>A step whose floor falls more than this, metres, and more than its run, is one of a feeder's pitches.</summary>
    internal const float PitchStepMetres = 1.5f;

    /// <summary>
    /// A feeder too steep to walk (#11290): its way kept, its floor made level rest ledges with a pitch between each, each pitch
    /// one step's run (near vertical) and at most <see cref="MostPitchMetres"/> deep, the ledges evenly shared out and the first
    /// at its port. Where the run is too short for ledges of <see cref="LeastLedgeMetres"/> between such pitches, fewer and
    /// deeper pitches: one-way drops, as the settled design allows where another way leads back.
    /// </summary>
    internal static IReadOnlyList<Vector3> Pitched(IReadOnlyList<Vector3> path)
    {
        int steps = path.Count - 1;
        float fall = path[0].Y - path[^1].Y;
        int ledge = (int)MathF.Ceiling(LeastLedgeMetres / Step);
        int pitches = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(fall) / MostPitchMetres));
        pitches = Math.Min(pitches, Math.Max(1, (steps - ledge) / (ledge + 1)));
        if (steps < (2 * pitches) + 1) return path;
        // The ledges share the steps that are not pitches; the pitch after ledge j lands at the end of its share.
        int ledgeSteps = steps - pitches;
        Vector3[] pitched = new Vector3[path.Count];
        float y = path[0].Y, drop = fall / pitches;
        int next = 1, made = 0;
        int ledgeEnd = (ledgeSteps * next) / (pitches + 1);
        for (int i = 0; i <= steps; i++)
        {
            if (i > 0 && made < pitches && i == ledgeEnd + made + 1)
            {
                y -= drop;
                made++;
                next++;
                ledgeEnd = (ledgeSteps * next) / (pitches + 1);
            }

            pitched[i] = path[i] with { Y = i == steps ? path[^1].Y : y };
        }

        return pitched;
    }

    /// <summary>A feeder's pitches (#11290): each one's top (the ledge's lip) and how far it falls, none on a walked feeder.</summary>
    internal static IEnumerable<(Vector3 Lip, float Drop)> PitchesOf(IReadOnlyList<Vector3> path)
    {
        for (int i = 0; i + 1 < path.Count; i++)
        {
            float drop = path[i].Y - path[i + 1].Y, run = MathF.Sqrt(((path[i + 1].X - path[i].X) * (path[i + 1].X - path[i].X)) + ((path[i + 1].Z - path[i].Z) * (path[i + 1].Z - path[i].Z)));
            if (MathF.Abs(drop) > PitchStepMetres && MathF.Abs(drop) > run) yield return (path[i], drop);
        }
    }

    /// <summary>A feeder's port on a box's face toward a point: the face the way is longest along, as near the point as the margins allow.</summary>
    private static (Vector3 Port, UndergroundFace Face, float U) Port(UndergroundBox box, Vector3 target)
    {
        float sx = box.ChunksX * 16f, sz = box.ChunksZ * 16f;
        double cx = box.OriginX + (sx * 0.5), cz = box.OriginZ + (sz * 0.5);
        float y = (float)box.OriginY + UndergroundNetworks.TrunkPortHeight;
        float margin = UndergroundNetworks.PortFaceMargin;
        if (Math.Abs(target.X - cx) >= Math.Abs(target.Z - cz))
        {
            bool plus = target.X > cx;
            float u = (float)Math.Clamp(target.Z - box.OriginZ, margin, sz - margin);
            return (new Vector3((float)(plus ? box.OriginX + sx : box.OriginX), y, (float)box.OriginZ + u), plus ? UndergroundFace.PosX : UndergroundFace.NegX, MathF.Round(u, 1));
        }

        bool forward = target.Z > cz;
        float v = (float)Math.Clamp(target.X - box.OriginX, margin, sx - margin);
        return (new Vector3((float)box.OriginX + v, y, (float)(forward ? box.OriginZ + sz : box.OriginZ)), forward ? UndergroundFace.PosZ : UndergroundFace.NegZ, MathF.Round(v, 1));
    }
}

/// <summary>
/// A deep drain's resurgence (#11290; Patch, 2026-12-04): the one great spring its water comes back at, where it takes its
/// joined systems' water and they have none of their own. Its last stretch is a sump, so it is a spring by the spring-look rule
/// (#11352), a grotto where the slope behind it rises, else a rise pool, with no way in, larger by the drain's flow and always a
/// landmark. It rises on its river's bank on the drain's side, or where the limestone meets other rock; under a lake or the sea
/// it rises unseen, as a system's spring does.
/// </summary>
internal static class DeepDrainResurgence
{
    /// <summary>How far from its outlet's node a resurgence and its look may lie, metres: the node's cell, the bank's search, a grotto and its runnel.</summary>
    internal const double ReachMetres = 400;

    /// <summary>A resurgence's size against an ordinary spring's: the least, the most, and how much it grows each time its flow (plus a cubic metre a second) doubles.</summary>
    private const float LeastScale = 1.5f, MostScale = 3f, ScalePerDoubling = 0.5f;

    private const ulong SeedSalt = 0x2E5A_17C4_D09B_3F68UL;

    /// <summary>A resurgence's size by its drain's flow (cubic metres a second).</summary>
    internal static float ScaleOf(float flow) => Math.Clamp(LeastScale + (ScalePerDoubling * MathF.Log2(1f + flow)), LeastScale, MostScale);

    /// <summary>A drain's resurgence with its look, or null where it rises unseen or finds no dry bank.</summary>
    internal static UndergroundSpring? Of(DeepDrainPlan plan, DeepDrain drain, WorldMap continent, Func<double, double, double> ground, UndergroundWater water)
    {
        int up = plan.UpstreamOf(drain.Outlet);
        (double towardX, double towardZ) = up >= 0 ? (plan.Grid.X(up), plan.Grid.Z(up)) : (drain.OutletX, drain.OutletZ);
        UndergroundSpring? spring = null;
        switch (drain.Kind)
        {
            case DeepDrainOutletKind.River:
                // The outlet's own river node first, else the nearest running one about it.
                if (water.RiversWithin?.Invoke(drain.OutletX, drain.OutletZ, plan.Grid.Spacing) is IEnumerable<RiverNode> nodes
                    && nodes.Where(n => !n.Dry).OrderBy(n => n.Node == drain.Outlet ? 0 : 1).ThenBy(n => n.Distance).ThenBy(n => n.Reach).ThenBy(n => n.Node)
                        .Select(n => (int?)n.Reach).FirstOrDefault() is int reach
                    && water.RunningWaterNear?.Invoke(reach, drain.OutletX, drain.OutletZ) is RiverChannelPoint channel)
                {
                    spring = UndergroundPlan.BankSpring(continent, ground, water, channel, towardX, towardZ, UndergroundSpringKind.RiverBank);
                }

                break;
            case DeepDrainOutletKind.Contact:
                double g = ground(drain.OutletX, drain.OutletZ);
                if (water.SurfaceAt(drain.OutletX, drain.OutletZ) <= g + UndergroundPlan.SpringDryMetres)
                {
                    spring = new UndergroundSpring(Math.Round(drain.OutletX, 1), Math.Round(g, 1), Math.Round(drain.OutletZ, 1), UndergroundSpringKind.Ground, -1, -1);
                }

                break;
            default:
                return null;
        }

        ulong seed = CavePlacement.Mix(continent.Configuration.Contract.GeographyNoiseSeed ^ SeedSalt ^ (ulong)drain.Outlet);
        return spring is null ? null : UndergroundPlan.SpringLook(spring with { Scale = ScaleOf(drain.Flow) }, seed, ground, water);
    }
}
