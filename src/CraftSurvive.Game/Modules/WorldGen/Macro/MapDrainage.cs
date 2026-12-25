using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// A river node of the drainage near a point (#11330): its reach, lattice node, place, water surface and distance, and whether
/// its stream has sunk into limestone there (a dry bed at that height, <see cref="KarstStreams"/>).
/// </summary>
internal readonly record struct RiverNode(int Reach, int Node, double X, double Z, double Surface, double Distance, bool Dry = false);

/// <summary>
/// A point on a walked river's shaped centreline (#11330): where, its surface and half width, the unit way downstream, its
/// reach, and for a sink its index among the drainage's sinks.
/// </summary>
internal readonly record struct RiverChannelPoint(double X, double Z, double Surface, double HalfWidth, double DownX, double DownZ, int Reach = -1, int Sink = -1);

/// <summary>
/// A continent's drainage network (#9550): the one source of every river a walker meets. Rusty Worlds traces it over the whole continent
/// at once (<see cref="RiverNetwork"/>), and region tiles erode their valleys down to it. Here is what this game does to that network:
/// snowmelt cuts harder, the great river keeps to its floor and winds across it, canyons and buried cities lower rivers, and streams sink
/// into limestone. It is also what the game reads of the network: towns, boats, caves and the map.
/// </summary>
internal sealed class MapDrainage
{
    internal const double Spacing = 250;

    /// <summary>The rivers as they stand. While the drainage is made, they are first as erosion left them, then lowered, then with their dry stretches.</summary>
    private readonly RiverNetwork rivers;

    /// <summary>
    /// Optional delegate seam providing town coordinates that ruin canyons keep clear of, chosen on the
    /// drainage before canyon re-grading. Wired by Layer 2 (<c>MacroDrainageHooks</c>) or supplied per call
    /// so <see cref="MapDrainage"/> does not hard-depend on <see cref="Settlements"/>.
    /// </summary>
    internal static Func<WorldMap, ContinentDesign, MapDrainage, IReadOnlyList<(double X, double Z)>>? DefaultTownClearance { get; set; }

    /// <summary>
    /// Optional delegate seam answering whether a cave system can be seated at a karst stream sink.
    /// Wired by Layer 3 (<c>WalkedDrainageHooks</c>) or supplied per call so <see cref="MapDrainage"/>
    /// does not depend on Layer 3 <c>UndergroundPlan</c>.
    /// </summary>
    internal static Func<WorldMap, FrontierBound?, double, double, bool>? DefaultSinkSeatable { get; set; }

    /// <param name="design">The design canyons are placed under; the continent's own unless a tool generated it from another.</param>
    /// <param name="valleys">The valley rules (#11271); the default recipe's unless a tool switches one off.</param>
    /// <param name="townClearance">Optional callback returning town (X, Z) points that ruin canyons keep clear of.</param>
    /// <param name="sinkSeatable">Optional callback answering whether a karst stream sink can seat an underground cave system.</param>
    internal MapDrainage(
        WorldMap continent,
        ContinentDesign? design = null,
        ValleyRecipe? valleys = null,
        Func<WorldMap, ContinentDesign, MapDrainage, IReadOnlyList<(double X, double Z)>>? townClearance = null,
        Func<WorldMap, FrontierBound?, double, double, bool>? sinkSeatable = null)
    {
        Valleys = valleys ??= MapRecipe.Default.Valleys;
        double radius = continent.Radius, snowmelt = valleys.Snowmelt;
        ContinentDesign? placedUnder = design ?? ContinentDesign.For(continent.Configuration.Size);
        GreatRiverCourse? river = continent.RegionFrame is null && continent.Scale.Continental
            ? GreatRiverCourse.For(placedUnder, continent.Configuration.GeographyNoiseSeed)
            : null;
        (rivers, Flow flow) = RiverNetwork.Make(continent.Land, RegionLand.Numbers(valleys),
            // Snowmelt (#11271): a cold catchment's melt floods cut harder; erosion only, the routed flow is the rain's.
            cutting: land => ValleyRules.MeltWeight(land.Temperature, snowmelt),
            // The great river's floor (#11426) is its floodplain: the trunk runs across it, no deeper than a bank below.
            depth: river is null ? null : (x, z, allowed) => river.FloorWeight(x / radius, z / radius) is double floor and > 0
                ? allowed + ((Math.Min(allowed, river.River.FloodplainDepth) - allowed) * floor)
                : allowed,
            // The great river's meanders (#11435): its winding channel laid into the floor, the floor raised above it, so the trunk
            // is routed along it and winds across its floodplain.
            before: river is { Meanders: true } ? (grid, height, outlet) => CutChannel(river, MapSteps.Of(grid), height, outlet) : null);
        Grid = MapSteps.Of(rivers.Grid);

        MapGrid grid = Grid, coarse = continent.Grid;
        Dictionary<int, int> lakeOf = [];
        foreach (Lake lake in continent.Lakes)
            foreach (int node in lake.Nodes) lakeOf[node] = lake.Id;
        int LakeAt(int i) => lakeOf.Count > 0 && lakeOf.TryGetValue(coarse.Nearest(grid.X(i), grid.Z(i)), out int lake) ? lake : -1;
        bool Sea(int i) => continent.Broad(grid.X(i), grid.Z(i)).Elevation < GenerationConstants.WaterLevel;
        WaterNetwork AsData() => WaterNetwork.Build(grid, flow, rivers.Elevation, rivers.Discharge, rivers.Paths, (x, z) => continent.Sample(x, z).Moisture, Sea,
            continent.Lakes, LakeAt);
        Network = AsData();

        // Canyons (#11227, #11248): the natural rule and the buried cities are planned on this drainage, each river re-graded
        // down by its source's strength and kept from rising downstream, the network built again on them, and only then the
        // canyons resolved from the final rivers, so a canyon's floor and centreline are the river's own. All before any
        // region tile is built, so the tiles grade to the lowered rivers.
        CanyonSourceSetting natural = CanyonSources.Of(CanyonSource.Natural), ruin = CanyonSources.Of(CanyonSource.Ruin);
        IReadOnlyList<CanyonPlan> plans = natural.Built && natural.Strength > 0 && continent.Scale.Continental
            ? CanyonRule.Plan(continent, this, placedUnder)
            : [];
        // A buried city keeps clear of the towns, chosen here on the drainage before any re-grading, with no canyons cut yet.
        Canyons = MapCanyons.Empty;
        Func<WorldMap, ContinentDesign, MapDrainage, IReadOnlyList<(double X, double Z)>>? townClearanceProvider = townClearance ?? DefaultTownClearance;
        RuinPlan ruins = ruin.Built && ruin.Strength > 0 && continent.Scale.Continental && placedUnder is not null
            ? RuinCanyonRule.Plan(continent, this, placedUnder,
                townClearanceProvider is not null ? townClearanceProvider(continent, placedUnder, this) : [],
                ruin.Strength)
            : RuinPlan.None;
        Dictionary<int, double> lowered = [];
        foreach (CanyonPlan plan in plans)
        {
            int[] nodes = Network.Reaches[plan.Reach].Nodes;
            for (int k = 0; k < nodes.Length; k++)
                if (plan.Lowered[k] > 0) lowered[nodes[k]] = Math.Max(lowered.GetValueOrDefault(nodes[k]), plan.Lowered[k] * natural.Strength);
        }

        // A ruin's lowering already carries its strength.
        foreach ((int node, double metres) in ruins.Lowered)
            lowered[node] = Math.Max(lowered.GetValueOrDefault(node), metres);
        if (lowered.Count > 0)
        {
            rivers = rivers.Lowered(lowered);
            Network = AsData();
        }

        CanyonPlans = plans;
        RuinPlan = ruins;
        PlacedCanyons = plans.Count > 0 ? CanyonRule.Resolve(continent, this, placedUnder, plans) : [];
        PlacedRuinCanyons = ruins.Cities.Count > 0 ? RuinCanyonRule.Resolve(continent, this, placedUnder, ruins, ruin.Strength) : [];
        Canyons = new MapCanyons([.. PlacedCanyons.Concat(PlacedRuinCanyons).Select(canyon => canyon.Canyon)]);
        CanyonReaches = [.. Canyons.Canyons.Select(canyon => canyon.Reach).Where(reach => reach >= 0)];

        // Streams that sink into strong limestone (#11330): decided last, on the final rivers, from each node's rock and flow.
        // A lake's node and one at the sea's level hold their water.
        ulong rockSeed = continent.Configuration.GeographyNoiseSeed;
        FrontierBound? bound = FrontierBound.For(continent);
        Func<WorldMap, FrontierBound?, double, double, bool>? canSeatSink = sinkSeatable ?? DefaultSinkSeatable;
        float[] surface = rivers.Elevation;
        (bool[] dry, Sinks, Risings) = KarstStreams.Find(Grid, rivers.Paths, FlowAt, node => surface[node],
            node => Lithology.Solubility(rockSeed, placedUnder, radius, grid.X(node), grid.Z(node)) >= Lithology.StrongKarstThreshold,
            node => surface[node] <= GenerationConstants.WaterLevel || LakeAt(node) >= 0 || Sea(node),
            canSeatSink is not null ? (x, z) => canSeatSink(continent, bound, x, z) : static (_, _) => true);
        rivers = rivers.Dried(dry);
        this.dry = dry;
    }

    /// <summary>The lattice nodes whose stream has sunk into limestone (#11330); null until the drainage is whole.</summary>
    private readonly bool[]? dry;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, RiverChannelPoint?> sinkPoints = new();

    /// <summary>Where streams go underground on strong limestone (#11330), in reach order.</summary>
    internal IReadOnlyList<KarstStreamEnd> Sinks { get; }

    /// <summary>Where sunk streams come back to the surface (#11330), in reach order.</summary>
    internal IReadOnlyList<KarstStreamEnd> Risings { get; }

    /// <summary>Whether a lattice node's stream has sunk into limestone (#11330): its bed lies dry.</summary>
    internal bool Dry(int node) => dry is not null && dry[node];

    /// <summary>The network reaches a canyon follows (#11271): their valleys are the canyon layer's, not the region tiles' valley sides.</summary>
    internal HashSet<int> CanyonReaches { get; }

    /// <summary>
    /// Lays the great river's meandering channel (#11435) into the drainage's heights, from where its meanders come in to its
    /// mouth. The lower course runs across a floor near the sea's level with no depth to cut into, where the routing takes the
    /// shortest way down a flat; so the channel keeps the floor's own lowest, never rising toward the mouth, and the floor about
    /// it stands its depth above that channel, easing down into it across its half-width. The trunk then has one low line to
    /// run down, and winds with it.
    /// </summary>
    /// <summary>How far along the channel the floor's lift above it eases in at its head and out toward its mouth (m).</summary>
    private const double ChannelEaseMetres = 10_000;

    private static void CutChannel(GreatRiverCourse river, MapGrid grid, double[] h, bool[] outlet)
    {
        double radius = grid.Radius, half = river.River.ChannelHalfWidthMetres, depth = river.River.ChannelDepth;
        IReadOnlyList<(double X, double Z)> channel = river.Channel;
        int n = channel.Count;
        double[] at = new double[n];
        for (int k = 1; k < n; k++) at[k] = at[k - 1] + Math.Sqrt(Square(channel[k].X - channel[k - 1].X) + Square(channel[k].Z - channel[k - 1].Z));
        double floor = river.River.FloorHalfWidth * radius;
        int reach = (int)Math.Ceiling(floor / grid.Spacing);

        // The channel's bed: the floor's lowest about each of its points, carried down so it never rises toward the mouth.
        double[] bed = new double[n];
        double running = double.PositiveInfinity;
        for (int k = 0; k < n; k++)
        {
            if (at[k] < river.River.MeanderFrom * at[^1]) { bed[k] = double.NaN; continue; }
            int cx = (int)Math.Round(((channel[k].X * radius) + radius) / grid.Spacing), cz = (int)Math.Round(((channel[k].Z * radius) + radius) / grid.Spacing);
            double lowest = double.PositiveInfinity;
            for (int gz = Math.Max(0, cz - reach); gz <= Math.Min(grid.Segments, cz + reach); gz++)
            for (int gx = Math.Max(0, cx - reach); gx <= Math.Min(grid.Segments, cx + reach); gx++)
            {
                int i = (gz * grid.Side) + gx;
                if (!outlet[i] && Square(gx - cx) + Square(gz - cz) <= reach * reach) lowest = Math.Min(lowest, h[i]);
            }

            if (double.IsFinite(lowest)) running = Math.Min(running, Math.Max(GenerationConstants.MinimumTerrainHeight, lowest));
            bed[k] = running;
        }

        // The floor's lift eases in from the stretch's head and out toward the mouth, so the trunk comes into the channel and
        // out to the sea without climbing over a raised floor.
        int first = Array.FindIndex(bed, double.IsFinite);
        if (first < 0) return;
        double ease = ChannelEaseMetres / radius, from = at[first], to = at[^1];
        double Lift(double along) => depth * WorldMap.Smooth(Math.Clamp(Math.Min(along - from, to - along) / ease, 0, 1));

        // Each floor node's nearest point on the channel's meandering stretch, the bed there and how far the floor stands above it;
        // none past either end of the stretch.
        int count = h.Length;
        double[] nearest = new double[count], bedAt = new double[count], liftAt = new double[count];
        bool[] beyond = new bool[count];
        Array.Fill(nearest, double.PositiveInfinity);
        for (int k = 1; k < n; k++)
        {
            if (!double.IsFinite(bed[k - 1]) || !double.IsFinite(bed[k])) continue;
            double ax = channel[k - 1].X * radius, az = channel[k - 1].Z * radius, bx = channel[k].X * radius, bz = channel[k].Z * radius;
            double ex = bx - ax, ez = bz - az, lengthSquared = (ex * ex) + (ez * ez);
            int x0 = Math.Max(0, (int)Math.Floor((Math.Min(ax, bx) - floor + radius) / grid.Spacing)), x1 = Math.Min(grid.Segments, (int)Math.Ceiling((Math.Max(ax, bx) + floor + radius) / grid.Spacing));
            int z0 = Math.Max(0, (int)Math.Floor((Math.Min(az, bz) - floor + radius) / grid.Spacing)), z1 = Math.Min(grid.Segments, (int)Math.Ceiling((Math.Max(az, bz) + floor + radius) / grid.Spacing));
            for (int gz = z0; gz <= z1; gz++)
            for (int gx = x0; gx <= x1; gx++)
            {
                int i = (gz * grid.Side) + gx;
                if (outlet[i]) continue;
                double x = grid.X(i), z = grid.Z(i);
                double t = lengthSquared > 0 ? Math.Clamp((((x - ax) * ex) + ((z - az) * ez)) / lengthSquared, 0, 1) : 0;
                double distance = Math.Sqrt(Square(x - ax - (ex * t)) + Square(z - az - (ez * t)));
                if (distance >= nearest[i]) continue;
                nearest[i] = distance;
                bedAt[i] = bed[k - 1] + ((bed[k] - bed[k - 1]) * t);
                liftAt[i] = Lift(at[k - 1] + ((at[k] - at[k - 1]) * t));
                beyond[i] = (k - 1 == first && t <= 0) || (k == n - 1 && t >= 1);
            }
        }

        // The channel at its bed, easing up its half-width to the floor its lift above, which no node on the floor stands below.
        for (int i = 0; i < count; i++)
        {
            if (!double.IsFinite(nearest[i]) || river.FloorWeight(grid.X(i) / radius, grid.Z(i) / radius) <= 0) continue;
            double target = bedAt[i] + (liftAt[i] * WorldMap.Smooth(Math.Min(1, nearest[i] / half)));
            if (nearest[i] < half) h[i] = Math.Min(h[i], target);
            else if (!beyond[i]) h[i] = Math.Max(h[i], target);
        }
    }

    private static double Square(double value) => value * value;

    internal MapGrid Grid { get; }

    /// <summary>The valley rules this drainage and the region tiles graded to it follow (#11271).</summary>
    internal ValleyRecipe Valleys { get; }

    /// <summary>The plan the natural canyons were placed from (#11227): which nodes each re-graded, and by how much.</summary>
    internal IReadOnlyList<CanyonPlan> CanyonPlans { get; }

    /// <summary>The natural canyons placed on this drainage (#11227), with what the census reads of them.</summary>
    internal IReadOnlyList<PlacedCanyon> PlacedCanyons { get; }

    /// <summary>The ruin canyon rule's plan (#11248): its buried cities, the drainage it lowered and the rivers it captured.</summary>
    internal RuinPlan RuinPlan { get; }

    /// <summary>The ruin canyons placed (#11248): each captured river's canyon, then each city's pit and dry fissures.</summary>
    internal IReadOnlyList<PlacedCanyon> PlacedRuinCanyons { get; }

    /// <summary>The buried city whose network reaches a point (#11248), if any.</summary>
    internal BuriedCity? BuriedCityAt(double x, double z) =>
        RuinPlan.Cities.FirstOrDefault(city => ((city.X - x) * (city.X - x)) + ((city.Z - z) * (city.Z - z)) <= city.Radius * city.Radius * RuinCanyonRule.HotbedReachSquared);

    /// <summary>The canyon layer the region sampling cuts the ground with (#11227).</summary>
    internal MapCanyons Canyons { get; }

    /// <summary>The same drainage as data (#9875): reaches with their flow and navigability, mouths, confluences and the floodplain.</summary>
    internal WaterNetwork Network { get; }

    /// <summary>The mean flow through a lattice node (m3/s), from its rain-weighted catchment (#11330).</summary>
    internal double FlowAt(int node) => WaterBudget.Flow(WaterBudget.CatchmentSquareKilometres(Grid, rivers.Discharge[node]));

    /// <summary>The drainage's filled ground height at a lattice node (metres).</summary>
    internal float ElevationAt(int node) => rivers.Elevation[node];

    /// <summary>The lattice's ground at a world point (#11290), between its nodes: the drainage's own walked-ground estimate.</summary>
    internal double GroundAt(double x, double z) => Grid.Bilinear(rivers.Elevation, x, z);
    internal int ReachCount => rivers.Paths.Count;

    /// <summary>How far the network's ground stands above the relief it was eroded from at a lattice node (metres).</summary>
    internal float AggradationAt(int node) => rivers.Raised[node];

    /// <summary>The ids of the network's reaches near a rectangle of the world, in order.</summary>
    internal IReadOnlyCollection<int> ReachesWithin(double minX, double minZ, double maxX, double maxZ) => rivers.Near(minX, minZ, maxX, maxZ);

    /// <summary>
    /// The network's river nodes within a radius of a world point (#11330): each with its reach, its place on the lattice, the
    /// water's surface there and how far it lies. A node's place is the lattice's, so the shaped channel may lie up to its
    /// meander aside; what asks for a bank reads the shaped reach.
    /// </summary>
    internal IEnumerable<RiverNode> RiverNodesWithin(double x, double z, double radius)
    {
        double radiusSquared = radius * radius;
        foreach (int reach in ReachesWithin(x - radius, z - radius, x + radius, z + radius))
        {
            foreach (int node in rivers.Paths[reach])
            {
                double nx = Grid.X(node), nz = Grid.Z(node);
                double squared = ((nx - x) * (nx - x)) + ((nz - z) * (nz - z));
                if (squared <= radiusSquared) yield return new RiverNode(reach, node, nx, nz, rivers.Elevation[node], Math.Sqrt(squared), Dry(node));
            }
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, RiverPoint[]> shapedKept = new();

    /// <summary>A reach's shaped centreline (#11398), shaped once and kept as <see cref="RunningWaterNear"/> keeps it.</summary>
    internal RiverPoint[] ShapedReach(int reach) => shapedKept.GetOrAdd(reach, Shaped);

    /// <summary>How far down a dry stretch its rising is looked for (#11330), in metres.</summary>
    private const double RisingReachMetres = 6_000;

    /// <summary>
    /// Where a reach's water runs nearest a world point (#11330): the point of its shaped centreline nearest the place, or,
    /// where its stream has sunk there, the first point downstream where it runs full again (its rising, on this reach or
    /// those below it), with the unit way downstream. Null where the reach is too short to have a way, or no water comes back
    /// within <see cref="RisingReachMetres"/>. The shaped reaches asked for are kept.
    /// </summary>
    internal RiverChannelPoint? RunningWaterNear(int reach, double x, double z)
    {
        RiverPoint[] points = shapedKept.GetOrAdd(reach, Shaped);
        if (points.Length < 2) return null;
        int at = 0;
        double bestSquared = double.MaxValue;
        for (int i = 0; i < points.Length; i++)
        {
            double squared = ((points[i].X - x) * (points[i].X - x)) + ((points[i].Z - z) * (points[i].Z - z));
            if (squared < bestSquared) (at, bestSquared) = (i, squared);
        }

        double walked = 0;
        for (int guard = 0; guard < Network.Reaches.Count; guard++)
        {
            for (int i = at; i < points.Length; i++)
            {
                if (i > at) walked += Math.Sqrt(((points[i].X - points[i - 1].X) * (points[i].X - points[i - 1].X)) + ((points[i].Z - points[i - 1].Z) * (points[i].Z - points[i - 1].Z)));
                if (walked > RisingReachMetres) return null;
                if (points[i].Wet >= KarstStreams.WetFull) return ChannelPoint(reach, points, i);
            }

            reach = Network.Reaches[reach].Downstream;
            if (reach < 0) return null;
            points = shapedKept.GetOrAdd(reach, Shaped);
            if (points.Length < 2) return null;
            at = 0;
        }

        return null;
    }

    /// <summary>
    /// A sink as the point of its reach's shaped channel where the stream's water gives out (#11330), carrying its index in
    /// <see cref="Sinks"/>. Where the shaping leaves no such crossing (a stretch too short to dry on the shaped line), the sink's
    /// own place between its nodes stands for it, so every sink has a point.
    /// </summary>
    internal RiverChannelPoint SinkAt(int index) =>
        sinkPoints.GetOrAdd(index, SinkPoint) ?? new RiverChannelPoint(Sinks[index].X, Sinks[index].Z, Sinks[index].Surface, 0, 1, 0, Sinks[index].Reach, index);

    /// <summary>Where a sink's water gives out on its shaped reach: the crossing of the water's end nearest the sink's place.</summary>
    private RiverChannelPoint? SinkPoint(int index)
    {
        KarstStreamEnd sink = Sinks[index];
        RiverPoint[] points = shapedKept.GetOrAdd(sink.Reach, Shaped);
        int best = -1;
        double bestSquared = double.MaxValue;
        for (int i = 0; i + 1 < points.Length; i++)
        {
            if (points[i].Wet <= KarstStreams.WetStart || points[i + 1].Wet > KarstStreams.WetStart) continue;
            double squared = ((points[i + 1].X - sink.X) * (points[i + 1].X - sink.X)) + ((points[i + 1].Z - sink.Z) * (points[i + 1].Z - sink.Z));
            if (squared < bestSquared) (best, bestSquared) = (i + 1, squared);
        }

        return best < 0 ? null : ChannelPoint(sink.Reach, points, best) is RiverChannelPoint point ? point with { Sink = index } : null;
    }

    private static RiverChannelPoint? ChannelPoint(int reach, RiverPoint[] points, int at)
    {
        RiverPoint from = points[Math.Max(0, at - 1)], to = points[Math.Min(points.Length - 1, at + 1)];
        double dx = to.X - from.X, dz = to.Z - from.Z, length = Math.Sqrt((dx * dx) + (dz * dz));
        if (length <= 0) return null;
        return new RiverChannelPoint(points[at].X, points[at].Z, points[at].Surface, points[at].HalfWidth, dx / length, dz / length, reach);
    }

    /// <summary>The network itself, for the region tiles.</summary>
    internal RiverNetwork Rivers => rivers;

    /// <summary>One reach's centreline, shaped as region sampling draws it, in world metres.</summary>
    internal RiverPoint[] Shaped(int reach) => rivers.Line(reach);

    /// <summary>Writes every reach's exact lattice inputs to <c>drainage-shape.bin</c> so tools shape reaches identically to gameplay.</summary>
    internal void WriteShape(string path) =>
        DrainageShape.Write(path, Grid.Spacing, RiverNetwork.BendSeed(rivers.Map.Seed), [.. rivers.Paths.Select((nodes, reach) => (reach,
            RustyWorlds.Land.Rivers.Points(rivers.Grid, nodes, rivers.Elevation, rivers.Discharge, GenerationConstants.WaterLevel, RiverShaping.Water, dry)))]);
}
