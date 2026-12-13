using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// The trails (#11454) on a generated continent, read against the land rather than the router's own arrays: every port, town
/// and village is joined by trail to the first port; every route steps between neighbouring lattice nodes over dry, playable
/// land, never steeper than the design's steepest grade, and crosses a boat river or the great river only within a bridge's reach
/// of a port or town; the routes merge; every crossroads village stands where enough trails meet; the walked ground treads the
/// paths to earth; and the trails are laid the same way every time.
/// </summary>
internal static class TrailChecks
{
    /// <summary>The trail on the ground is at most this share of the routes laid along it: they merge.</summary>
    private const double MostGroundShare = 0.8;

    /// <summary>A path is read on the walked ground every this many of its smoothed points, and this far to its side.</summary>
    private const int PathSampleStep = 40;
    private const double BesideMetres = 25;

    /// <summary>At least this share of the path points read on gentle, dry, unfrozen open ground draw as trodden earth.</summary>
    private const double LeastTroddenShare = 0.9;

    /// <summary>
    /// A route's crossing census on a small lattice (#11454 review): a diagonal step slipping between two stream nodes counts the
    /// stream it crosses, as its cost charges it; a step into a stream node counts it; a river three nodes wide counts once; a ford
    /// then a stream on one route count one each; a dry route counts none.
    /// </summary>
    internal static void Crossings()
    {
        const int side = 5;
        TrailCrossing[] crossing = new TrailCrossing[side * side];
        float[] metres = new float[side * side];
        void River(TrailCrossing kind, float cost, params (int X, int Z)[] at)
        {
            foreach ((int x, int z) in at)
            {
                crossing[(z * side) + x] = kind;
                metres[(z * side) + x] = cost;
            }
        }

        int Node(int x, int z) => (z * side) + x;
        (int Streams, int Fords, int Wades, int Bridges) Count(params (int X, int Z)[] steps) =>
            TrailRouter.CountCrossings([.. steps.Select(s => Node(s.X, s.Z))], (a, b) => TrailRouter.EdgeCrossing(crossing, metres, side, a, b));

        // A stream running diagonally through (1,2) and (2,1): the step from (1,1) to (2,2) slips between them.
        River(TrailCrossing.Stream, 200, (0, 3), (1, 2), (2, 1), (3, 0));
        Check.That(Count((0, 0), (1, 1), (2, 2), (3, 3)) == (1, 0, 0, 0), "a diagonal step slipping between two stream nodes counts the stream it crosses");
        Check.That(Count((0, 2), (1, 2), (2, 2)) == (1, 0, 0, 0), "a step into a stream node counts the stream");
        Check.That(Count((0, 0), (1, 0), (2, 0)) == (0, 0, 0, 0) && Count((4, 4), (3, 4), (2, 4)) == (0, 0, 0, 0), "a dry route counts no crossing");

        // A ford three nodes wide down x = 4, crossed square on: one ford; and the stream before it as well.
        River(TrailCrossing.Ford, 600, (4, 1), (4, 2), (4, 3));
        Check.That(Count((3, 1), (4, 1), (4, 2), (4, 3), (4, 4)) == (0, 1, 0, 0), "a river a few nodes wide counts once");
        Check.That(Count((0, 2), (1, 2), (2, 2), (3, 2), (4, 2)) == (1, 1, 0, 0), "a stream and then a ford count one each");
    }

    internal static void Continent(WorldMap map)
    {
        ulong seed = map.Configuration.Seed;
        ContinentDesign design = ContinentDesign.For(map.Configuration.Size)!;
        DesignTrails rules = design.Settlements!.Trails!;
        MapDrainage drainage = MapRegions.For(map).Drainage;
        MapGrid grid = drainage.Grid;
        WaterNetwork network = drainage.Network;
        TrailNetwork trails = TrailNetwork.For(map)!;
        Settlement[] places = [.. SettledLand.All(map)];
        // Hamlets off the trails at a path's end (#11482); a trading post off the water has one only where a trail can climb.
        Settlement[] joinedKinds = [.. places.Where(p => p.Kind is SettlementKind.Port or SettlementKind.Town or SettlementKind.Village or SettlementKind.Hamlet)];
        Settlement start = joinedKinds[0];
        HashSet<int> joined = trails.Joined(trails.Anchors[start.Key]);
        string[] apart = [.. joinedKinds.Where(p => !trails.Anchors.TryGetValue(p.Key, out int n) || !joined.Contains(n)).Select(p => p.Name)];
        Console.WriteLine($"trails, seed {seed}: {trails.Routes.Count} routes, {trails.Nodes.Count} nodes, {joinedKinds.Length - apart.Length} of {joinedKinds.Length} joined");
        Check.That(apart.Length == 0, $"seed {seed}: every port, town, village and hamlet, and every trading post off the water, is joined to {start.Name} by trail ({(apart.Length == 0 ? "all" : string.Join(", ", apart))})");
        double anchorSlack = (TrailRouter.AnchorCells * grid.Spacing * Math.Sqrt(2)) + 1;
        Check.That(joinedKinds.All(p => Distance(grid.X(trails.Anchors[p.Key]), grid.Z(trails.Anchors[p.Key]), p.X, p.Z) <= anchorSlack),
            $"seed {seed}: each settlement's trails start beside it");

        // The land each step crosses, from the water network and the map, not from the router.
        Dictionary<int, Navigability> river = [];
        foreach (Reach reach in network.Reaches.Where(r => r.Flow >= rules.StreamLeastFlow))
            foreach (int node in reach.Nodes)
                if (!river.TryGetValue(node, out Navigability known) || reach.Class > known) river[node] = reach.Class;
        Settlement[] hubs = [.. places.Where(p => p.Kind is SettlementKind.Port or SettlementKind.Town)];
        string? Wrong(TrailRoute route)
        {
            for (int i = 0; i < route.Nodes.Length; i++)
            {
                int node = route.Nodes[i];
                double x = grid.X(node), z = grid.Z(node), elevation = drainage.ElevationAt(node);
                if (elevation < GenerationConstants.WaterLevel || (map.LakeAt(x, z) is Lake lake && elevation < lake.Level)) return $"node {i} in the sea or a lake";
                if (design.LandAt(x / map.Radius, z / map.Radius) is { Forbidden: true } || design.BeyondFrontier(x / map.Radius, z / map.Radius) || design.InNeck(x / map.Radius, z / map.Radius))
                    return $"node {i} on unplayable land";
                if (river.GetValueOrDefault(node) >= Navigability.Boat && !hubs.Any(h => Distance(h.X, h.Z, x, z) <= rules.BridgeReachMetres))
                    return FormattableString.Invariant($"node {i} crosses a {river[node]} river {hubs.Min(h => Distance(h.X, h.Z, x, z)) / 1000:F1} km from any port or town");
                if (i == 0) continue;
                int previous = route.Nodes[i - 1], dx = Math.Abs((node % grid.Side) - (previous % grid.Side)), dz = Math.Abs((node / grid.Side) - (previous / grid.Side));
                // A diagonal step slipping between two river nodes crosses there too: not a big river away from every town.
                int corner1 = previous + ((node % grid.Side) - (previous % grid.Side)), corner2 = previous + (((node / grid.Side) - (previous / grid.Side)) * grid.Side);
                if (dx == 1 && dz == 1 && river.ContainsKey(corner1) && river.ContainsKey(corner2)
                    && (river[corner1] >= Navigability.Boat || river[corner2] >= Navigability.Boat) && !hubs.Any(h => Distance(h.X, h.Z, x, z) <= rules.BridgeReachMetres))
                    return $"step {i} slips across a big river away from any port or town";
                if (Math.Max(dx, dz) != 1) return $"step {i} joins no neighbours";
                double grade = Math.Abs(elevation - drainage.ElevationAt(previous)) / (Math.Sqrt((dx * dx) + (dz * dz)) * grid.Spacing);
                if (grade > rules.SteepestGrade + 1e-9) return FormattableString.Invariant($"step {i} climbs a grade of {grade:F2}");
            }

            return null;
        }

        string[] broken = [.. trails.Routes.Select(r => Wrong(r) is string why ? $"{r.From} - {r.To}: {why}" : null).OfType<string>()];
        Check.That(trails.Routes.Count > 0 && broken.Length == 0,
            $"seed {seed}: every route keeps to dry, playable land, none steeper than {rules.SteepestGrade:F2}, and crosses a big river only by a town's bridge ({broken.Length} of {trails.Routes.Count} do not{(broken.Length > 0 ? $"; first {broken[0]}" : "")})");

        // The check reads the land: a route moved into the sea or across the great river far from any town is turned away.
        TrailRoute sample = trails.Routes[0];
        int sea = Enumerable.Range(0, grid.Count).Where(n => !grid.IsEdge(n)).MinBy(n => drainage.ElevationAt(n));
        int? openRiver = river.Where(r => r.Value >= Navigability.Boat && !hubs.Any(h => Distance(h.X, h.Z, grid.X(r.Key), grid.Z(r.Key)) <= rules.BridgeReachMetres * 2))
            .Select(r => (int?)r.Key).OrderBy(n => n).FirstOrDefault();
        Check.That(drainage.ElevationAt(sea) < GenerationConstants.WaterLevel && Wrong(sample with { Nodes = [.. sample.Nodes, sea] }) is not null && (openRiver is not int far || Wrong(sample with { Nodes = [far] }) is not null),
            $"seed {seed}: a route into the sea or over a big river away from every town is turned away");

        // Every river a route crosses is counted (#11454 review): each run of steps into a river node, or slipping diagonally
        // between two, read from the water network, is at least one of the route's crossings, and a route that crosses none counts none.
        int RiverRuns(int[] nodes)
        {
            int runs = 0;
            bool before = false;
            for (int i = 1; i < nodes.Length; i++)
            {
                int a = nodes[i - 1], b = nodes[i], dx = (b % grid.Side) - (a % grid.Side), dz = (b / grid.Side) - (a / grid.Side);
                bool crosses = river.ContainsKey(b) || (dx != 0 && dz != 0 && river.ContainsKey(a + dx) && river.ContainsKey(a + (dz * grid.Side)));
                if (crosses && !before) runs++;
                before = crosses;
            }

            return runs;
        }

        static int Crossings(TrailRoute route) => route.Streams + route.Fords + route.Wades + route.Bridges;
        string[] uncounted = [.. trails.Routes.Where(r => RiverRuns(r.Nodes) is int runs && (Crossings(r) < runs || (runs == 0) != (Crossings(r) == 0)))
            .Select(r => $"{r.From} - {r.To}: {Crossings(r)} counted for {RiverRuns(r.Nodes)} rivers crossed")];
        int crossed = trails.Routes.Sum(r => RiverRuns(r.Nodes));
        Check.That(crossed > 0 && uncounted.Length == 0,
            $"seed {seed}: each route counts every river it crosses, diagonal slips included ({crossed} crossed; {uncounted.Length} routes miscounted{(uncounted.Length > 0 ? $", first {uncounted[0]}" : "")})");

        double routes = trails.Routes.Sum(r => r.LengthMetres);
        double ground = trails.Edges.Sum(e => Distance(grid.X(e.A), grid.Z(e.A), grid.X(e.B), grid.Z(e.B)));
        int shared = trails.Edges.Count(e => e.Uses > 1);
        Console.WriteLine(FormattableString.Invariant($"trails, seed {seed}: {ground / 1000:F0} km on the ground for {routes / 1000:F0} km of routes, {shared} shared edges; {trails.Routes.Sum(r => r.Fords)} fords, {trails.Routes.Sum(r => r.Bridges)} bridges, {trails.Routes.Sum(r => r.Streams)} streams"));
        Check.That(ground <= routes * MostGroundShare && shared > 0,
            FormattableString.Invariant($"seed {seed}: the routes merge, so the trail on the ground ({ground / 1000:F0} km) is at most {MostGroundShare:P0} of the routes laid along it ({routes / 1000:F0} km)"));
        Check.That(trails.Routes.All(r => Math.Abs(r.LengthMetres - Enumerable.Range(1, r.Nodes.Length - 1).Sum(i => Distance(grid.X(r.Nodes[i - 1]), grid.Z(r.Nodes[i - 1]), grid.X(r.Nodes[i]), grid.Z(r.Nodes[i])))) < 1),
            $"seed {seed}: each route's length is the length of its steps");

        // Crossroads villages stand where enough trail arms meet.
        HashSet<int> crossroads = [.. trails.Crossroads(rules.CrossroadsArms).Select(c => c.Node)];
        Settlement[] atCrossroads = [.. places.Where(p => p.Reason == SettlementReason.Crossroads)];
        double crossroadsSlack = (SettledLand.CrossroadsStandCells * grid.Spacing * Math.Sqrt(2)) + 1;
        bool AtCrossroads(Settlement place) => crossroads.Any(n => Distance(grid.X(n), grid.Z(n), place.X, place.Z) <= crossroadsSlack);
        Console.WriteLine($"trails, seed {seed}: {crossroads.Count} crossroads of {rules.CrossroadsArms}+ arms, {atCrossroads.Length} crossroads villages");
        Check.That(atCrossroads.Length > 0 && atCrossroads.All(p => p.Kind == SettlementKind.Village && AtCrossroads(p)),
            $"seed {seed}: crossroads villages stand where {rules.CrossroadsArms} or more trails meet ({atCrossroads.Length})");
        if (places.FirstOrDefault(p => p.Kind == SettlementKind.Village && p.Reason != SettlementReason.Crossroads && !AtCrossroads(p)) is Settlement riverVillage)
            Check.That(!AtCrossroads(riverVillage with { Reason = SettlementReason.Crossroads }), $"seed {seed}: a village where no trails meet is no crossroads village");

        // The walked ground treads the paths to earth, and leaves the land beside them as it was.
        TerrainRecipe recipe = map.Configuration.CreateRecipe(EngineTerrainDraws.Shared, map);
        BlockId? OpenTop(long x, long z)
        {
            TerrainColumn column = recipe.ColumnAt(x, z);
            MapSample here = column.Geography;
            // Only where a trail may tread: gentle, dry, unfrozen open ground outside the towns, off rock, desert and canyon walls.
            if (column.Surface <= column.WaterTop || column.Slope > GenerationConstants.TopsoilSlopeMaximum || WorldMap.Frozen(here) || Soils.DeepDesert(here)
                || here.Rock >= TerrainRecipe.ExposedRockThreshold || here.CanyonWall > 0 || here.RuinLayer > 0 || recipe.TownTop(x, z, here) is not null) return null;
            return (BlockId)recipe.MaterialAt(new VoxelAddress(x, column.Surface, z), column);
        }

        int read = 0, trodden = 0, besideTrodden = 0, besideRead = 0;
        const int TargetWalkedSamples = 150;
        foreach ((int _, (double X, double Z)[] points) in trails.Walked.Paths.OrderBy(p => p.Points.Length == 0 ? double.MaxValue : (p.Points[0].X * p.Points[0].X) + (p.Points[0].Z * p.Points[0].Z)))
        {
            for (int i = PathSampleStep / 2; i + 1 < points.Length; i += PathSampleStep)
            {
                (double px, double pz) = points[i];
                long x = (long)Math.Round(px - 0.5), z = (long)Math.Round(pz - 0.5);
                if (OpenTop(x, z) is not BlockId top) continue;
                read++;
                if (top == BlockId.TrodEarth && recipe.OnTrail(x, z)) trodden++;
                double tx = points[i + 1].X - points[i - 1].X, tz = points[i + 1].Z - points[i - 1].Z, length = Math.Sqrt((tx * tx) + (tz * tz));
                long bx = (long)Math.Round(px - (tz / length * BesideMetres) - 0.5), bz = (long)Math.Round(pz + (tx / length * BesideMetres) - 0.5);
                // A ploughed field or field lane beside the path is tilled for itself (#11428), not trodden by the trail.
                if (recipe.OnTrail(bx, bz) || recipe.Fields?.Tilled(bx + 0.5, bz + 0.5) == true || OpenTop(bx, bz) is not BlockId beside) continue;
                besideRead++;
                if (beside == BlockId.TrodEarth) besideTrodden++;
                if (read >= TargetWalkedSamples && besideRead >= TargetWalkedSamples / 2) break;
            }

            if (read >= TargetWalkedSamples && besideRead >= TargetWalkedSamples / 2) break;
        }

        Console.WriteLine($"trails, seed {seed}: {trodden} of {read} path points on open ground are trodden earth; {besideTrodden} of {besideRead} beside them");
        Check.That(read > 0 && trodden >= read * LeastTroddenShare && besideTrodden == 0,
            $"seed {seed}: the walked ground treads each trail to earth ({trodden} of {read}) and leaves the land beside it ({besideTrodden} of {besideRead} trodden)");

        SettledCountry again = SettledLand.Lay(map, design, drainage, Settlements.For(map));
        Check.That(again.Trails is TrailNetwork same && same.Routes.Count == trails.Routes.Count
            && same.Routes.Zip(trails.Routes).All(pair => pair.First.From == pair.Second.From && pair.First.To == pair.Second.To && pair.First.Nodes.SequenceEqual(pair.Second.Nodes)),
            $"seed {seed}: the trails are laid the same way every time");
    }

    private static double Distance(double ax, double az, double bx, double bz) => Math.Sqrt(((ax - bx) * (ax - bx)) + ((az - bz) * (az - bz)));
}
