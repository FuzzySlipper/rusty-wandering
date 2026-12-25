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
/// A continent's drainage network (#9550): the one source of every river a walker meets. Region tiles
/// are built independently, so they cannot agree where water from beyond them runs; this network
/// routes the whole continent once, at a lattice fine enough for streams of a square kilometre, over
/// the continent's geography plus the region relief it resolves. It keeps only node paths; a reach is
/// shaped on demand and deterministically, so every tile shapes a shared reach identically, and tiles
/// erode their valleys down to it.
/// </summary>
internal sealed class MapDrainage
{
    internal const double Spacing = 250;
    private const int ErosionSteps = 8;
    /// <summary>Spatial index cell for finding the reaches near a tile.</summary>
    private const double IndexCell = RiverShaping.IndexCell;
    /// <summary>How far a shaped reach may stray from its node path: meander, wander and quiet banks.</summary>
    private const double ShapeMargin = RiverShaping.ShapeMargin;
    private const ulong ReachSalt = RiverShaping.ReachSalt;
    /// <summary>A region tile begins to take up the network's filled floor at this much fill, and takes it fully at the second (m).</summary>
    private const double AggradationStart = 0.5, AggradationFull = 3;

    private readonly float[] elevation, discharge, aggradation;
    private readonly List<int[]> paths;
    private readonly Dictionary<long, List<int>> index = [];
    private readonly ulong seed;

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
        int segments = (int)Math.Round(continent.Radius * 2 / Spacing);
        Grid = new MapGrid(segments, continent.Radius * 2 / segments, continent.Radius);
        seed = continent.Configuration.GeographyNoiseSeed ^ ReachSalt;
        int count = Grid.Count, octaves = RegionRelief.ResolvedOctaves(Grid.Spacing);
        double[] height = new double[count], surface = new double[count], incision = new double[count], hardness = new double[count], rain = new double[count];
        double[] eroding = new double[count];
        double snowmelt = valleys.Snowmelt;
        bool[] sea = new bool[count], outlet = new bool[count];
        MapGrid grid = Grid, coarse = continent.Grid;
        // A closed lake is a sink here as on the continent (#9876): its water goes no farther.
        HashSet<int> closed = MapLakes.ClosedNodes(continent.Lakes);
        Dictionary<int, int> lakeOf = [];
        foreach (Lake lake in continent.Lakes)
            foreach (int node in lake.Nodes) lakeOf[node] = lake.Id;
        Parallel.For(0, count, i =>
        {
            double x = grid.X(i), z = grid.Z(i);
            (double refined, double cut, MapSample broad) = RegionRelief.At(continent, x, z, octaves);
            height[i] = refined;
            surface[i] = broad.Elevation;
            incision[i] = cut;
            sea[i] = broad.Elevation < GenerationConstants.WaterLevel;
            outlet[i] = sea[i] || grid.IsEdge(i) || (closed.Count > 0 && closed.Contains(coarse.Nearest(x, z)));
            hardness[i] = Math.Clamp(continent.HardnessAt(x, z), 0, 1);
            rain[i] = RegionRelief.Rain(broad);
            // Snowmelt (#11271): a cold catchment's melt floods cut harder; erosion only, the routed flow is the rain's.
            eroding[i] = rain[i] * ValleyRules.MeltWeight(broad.Temperature, snowmelt);
        });
        // The relief before erosion: where the network's ground ends up above it, its routing filled a closed hollow.
        double[] relief0 = (double[])height.Clone();
        MapRelief relief = MapRelief.FromHeights(Grid, height, hardness, sea, outlet);
        double cellKm2 = Grid.Spacing * Grid.Spacing / 1e6;
        MapFlow eroded = MapErosion.Evolve(relief, _ => eroding, ErosionSteps, ErosionSteps, valleyRock: valleys.ValleyRock, cellKm2: cellKm2);
        double[] h = relief.Height;
        // Valley incision (#11271): a river may stand as far below the continent as its catchment and the land's relief
        // about it allow, beyond the region relief's own ruggedness; the region tiles open its valley sides.
        double[]? sideSlope = null;
        GreatRiverCourse? river = continent.RegionFrame is null && continent.Scale.Continental
            ? GreatRiverCourse.For(design ?? ContinentDesign.For(continent.Configuration.Size), continent.Configuration.GeographyNoiseSeed)
            : null;
        if (valleys.Incision > 0)
        {
            double[] landRelief = ValleyRules.Relief(Grid, surface, (int)Math.Round(ValleyRules.ReliefReachMetres / Grid.Spacing));
            // The great river's floor (#11426) is its floodplain: the trunk runs across it, no deeper than a bank below.
            sideSlope = new double[count];
            for (int i = 0; i < count; i++)
            {
                sideSlope[i] = ValleyRules.SideSlope(incision[i]) * ValleyRules.DrainageSideShare;
                double allowed = ValleyRules.AllowedDepth(landRelief[i], eroded.Discharge[i] * cellKm2, valleys.Incision);
                if (river?.FloorWeight(grid.X(i) / grid.Radius, grid.Z(i) / grid.Radius) is double floor and > 0)
                    allowed += (Math.Min(allowed, river.River.FloodplainDepth) - allowed) * floor;
                incision[i] = Math.Max(incision[i], allowed);
            }
        }

        for (int i = 0; i < count; i++)
            if (!outlet[i]) h[i] = Math.Clamp(RegionRelief.LimitIncision(h[i], surface[i], incision[i]), GenerationConstants.MinimumTerrainHeight, continent.Scale.MaximumElevation - 1);
        // A river cut deep opens a valley (#11271), and whatever runs within it runs down its side: every node stands no higher
        // than the valley a river node's ground and the side slope make, a little gentler than the region tiles' sides, so a
        // tributary beside a deep trunk comes down into its valley rather than standing on the land the tiles open.
        if (sideSlope is not null)
        {
            double[] seeds = new double[count];
            for (int i = 0; i < count; i++)
                seeds[i] = !outlet[i] && eroded.Discharge[i] * cellKm2 >= ValleyRules.SeedKm2 ? h[i] : double.NaN;
            double[] envelope = ValleyRules.Envelope(Grid, seeds, sideSlope);
            for (int i = 0; i < count; i++)
                if (!outlet[i] && envelope[i] < h[i]) h[i] = Math.Max(GenerationConstants.MinimumTerrainHeight, envelope[i]);
        }
        // The great river's meanders (#11435): its winding channel laid into the floor, the floor raised above it, so the trunk
        // is routed along it and winds across its floodplain.
        if (river is { Meanders: true }) CutChannel(river, continent.Radius, h, outlet);
        MapFlow.Fill(Grid, h, outlet, MapFlow.FillGradient);
        // Routed over the heights as stored, so the paths are the stored surface's.
        double[] routed = h.Select(v => (double)(float)v).ToArray();
        MapFlow flow = MapFlow.Route(Grid, routed, outlet, rain, MapFlow.FillGradient);
        discharge = flow.Discharge.Select(v => (float)v).ToArray();
        LowerToLakes(continent, flow, h, relief0);
        elevation = h.Select(v => (float)v).ToArray();
        aggradation = new float[count];
        for (int i = 0; i < count; i++) aggradation[i] = (float)Math.Max(0, h[i] - relief0[i]);
        int LakeAt(int i) => lakeOf.Count > 0 && lakeOf.TryGetValue(coarse.Nearest(grid.X(i), grid.Z(i)), out int lake) ? lake : -1;
        paths = SplitAtLakes(MapRivers.Trace(Grid, flow, elevation, discharge, MapRivers.SourceCatchment), LakeAt);
        Network = WaterNetwork.Build(Grid, flow, elevation, discharge, paths, (x, z) => continent.Sample(x, z).Moisture, i => sea[i],
            continent.Lakes, LakeAt);

        // The reach index first: the canyon rules find reaches by place.
        for (int r = 0; r < paths.Count; r++)
        {
            HashSet<long> cells = [];
            foreach (int node in paths[r])
            {
                double x = Grid.X(node), z = Grid.Z(node);
                for (long cz = Cell(z - ShapeMargin); cz <= Cell(z + ShapeMargin); cz++)
                for (long cx = Cell(x - ShapeMargin); cx <= Cell(x + ShapeMargin); cx++)
                    cells.Add(Key(cx, cz));
            }
            foreach (long cell in cells)
            {
                if (!index.TryGetValue(cell, out List<int>? list)) index[cell] = list = [];
                list.Add(r);
            }
        }

        // Canyons (#11227, #11248): the natural rule and the buried cities are planned on this drainage, each river re-graded
        // down by its source's strength and kept from rising downstream, the network built again on them, and only then the
        // canyons resolved from the final rivers, so a canyon's floor and centreline are the river's own. All before any
        // region tile is built, so the tiles grade to the lowered rivers.
        CanyonSourceSetting natural = CanyonSources.Of(CanyonSource.Natural), ruin = CanyonSources.Of(CanyonSource.Ruin);
        ContinentDesign? placedUnder = design ?? ContinentDesign.For(continent.Configuration.Size);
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
            foreach ((int node, double metres) in lowered)
                elevation[node] = (float)Math.Max(GenerationConstants.MinimumTerrainHeight, elevation[node] - metres);
            KeepFalling(Network.Reaches, [.. lowered.Keys]);
            Network = WaterNetwork.Build(Grid, flow, elevation, discharge, paths, (x, z) => continent.Sample(x, z).Moisture, i => sea[i],
                continent.Lakes, LakeAt);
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
        double radius = continent.Radius;
        FrontierBound? bound = FrontierBound.For(continent);
        Func<WorldMap, FrontierBound?, double, double, bool>? canSeatSink = sinkSeatable ?? DefaultSinkSeatable;
        (dry, Sinks, Risings) = KarstStreams.Find(Grid, paths, FlowAt, node => elevation[node],
            node => Lithology.Solubility(rockSeed, placedUnder, radius, grid.X(node), grid.Z(node)) >= Lithology.StrongKarstThreshold,
            node => sea[node] || elevation[node] <= GenerationConstants.WaterLevel || LakeAt(node) >= 0,
            canSeatSink is not null ? (x, z) => canSeatSink(continent, bound, x, z) : static (_, _) => true);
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
    /// The network's water stands at a lake's own level over its bed (#10180). The network fills an open
    /// lake's hollow to the spill its finer relief gives, which may stand well above the level the continent
    /// found; its rivers would then cross the lake as a ribbon of water above it. Where a region tile lays the
    /// lake's bed (the continent's ground below the level) the surface comes down to the level. On the basin's
    /// dry margin it comes down no lower than the relief, so a stream follows the land down to the water rather
    /// than dropping into a slot. Below the lake the outflow cuts its sill to the level, as an outlet does: each
    /// node's water stands no higher than the water above it. Routing is already done, so the paths stay.
    /// </summary>
    private void LowerToLakes(WorldMap continent, MapFlow flow, double[] h, double[] relief)
    {
        if (continent.Lakes.All(lake => lake.Closed)) return;
        for (int i = 0; i < h.Length; i++)
        {
            double x = Grid.X(i), z = Grid.Z(i);
            if (continent.LakeAt(x, z) is not { Closed: false } lake || h[i] <= lake.Level) continue;
            h[i] = continent.Broad(x, z).Elevation < lake.Level ? lake.Level : Math.Max(lake.Level, Math.Min(h[i], relief[i]));
        }
        // Upstream first, so a lowered node lowers the whole way down from it.
        for (int n = h.Length - 1; n >= 0; n--)
        {
            int i = flow.Order[n], r = flow.Receiver[i];
            if (r != MapFlow.Base && h[r] > h[i]) h[r] = h[i];
        }
    }

    /// <summary>
    /// Lays the great river's meandering channel (#11435) into the drainage's heights, from where its meanders come in to its
    /// mouth. The lower course runs across a floor near the sea's level with no depth to cut into, where the routing takes the
    /// shortest way down a flat; so the channel keeps the floor's own lowest, never rising toward the mouth, and the floor about
    /// it stands its depth above that channel, easing down into it across its half-width. The trunk then has one low line to
    /// run down, and winds with it.
    /// </summary>
    /// <summary>How far along the channel the floor's lift above it eases in at its head and out toward its mouth (m).</summary>
    private const double ChannelEaseMetres = 10_000;

    private void CutChannel(GreatRiverCourse river, double radius, double[] h, bool[] outlet)
    {
        double half = river.River.ChannelHalfWidthMetres, depth = river.River.ChannelDepth;
        IReadOnlyList<(double X, double Z)> channel = river.Channel;
        MapGrid grid = Grid;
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

    /// <summary>
    /// Reaches split where they enter and leave a lake (#9876 review), so a lake sits between the reaches
    /// that flow into it and the one that flows on: a river entering ends at the lake's first node, one
    /// inside runs between its first and last, one leaving starts at its last. Each split node is shared by
    /// the reaches either side of it, so they stay joined downstream.
    /// </summary>
    internal static List<int[]> SplitAtLakes(List<int[]> paths, Func<int, int> lakeAt)
    {
        List<int[]> split = [];
        foreach (int[] path in paths)
        {
            int start = 0;
            for (int k = 1; k < path.Length; k++)
            {
                int before = lakeAt(path[k - 1]), after = lakeAt(path[k]);
                if (before == after) continue;
                // Leaving: the last node inside closes the reach; entering: the first node inside does.
                if (before >= 0 && k - 1 > start) { split.Add(path[start..k]); start = k - 1; }
                if (after >= 0 && k > start) { split.Add(path[start..(k + 1)]); start = k; }
            }

            if (path.Length - start >= 2) split.Add(path[start..]);
        }

        return split;
    }

    /// <summary>
    /// Keeps every river's water from rising downstream after canyons re-grade it (#11227): a node below the one after it
    /// lowers that one too, reach by reach from the sources down, so a canyon's head or a confluence below a lowered
    /// tributary never leaves a step up. Only reaches a canyon lowered, and those below them, are touched.
    /// </summary>
    private void KeepFalling(IReadOnlyList<Reach> reaches, HashSet<int> loweredNodes)
    {
        int[] waiting = new int[reaches.Count];
        bool[] touched = new bool[reaches.Count];
        for (int r = 0; r < reaches.Count; r++)
        {
            if (reaches[r].Downstream >= 0) waiting[reaches[r].Downstream]++;
            touched[r] = reaches[r].Nodes.Any(loweredNodes.Contains);
        }

        Queue<int> ready = new(Enumerable.Range(0, reaches.Count).Where(r => waiting[r] == 0));
        while (ready.TryDequeue(out int r))
        {
            int[] nodes = reaches[r].Nodes;
            if (touched[r])
                for (int k = 1; k < nodes.Length; k++)
                    elevation[nodes[k]] = Math.Min(elevation[nodes[k]], elevation[nodes[k - 1]]);
            int downstream = reaches[r].Downstream;
            if (downstream < 0) continue;
            touched[downstream] |= touched[r];
            if (--waiting[downstream] == 0) ready.Enqueue(downstream);
        }
    }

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
    internal double FlowAt(int node) => WaterBudget.Flow(MapRivers.CatchmentSquareKilometres(Grid, discharge[node]));

    /// <summary>The drainage's filled ground height at a lattice node (metres).</summary>
    internal float ElevationAt(int node) => elevation[node];

    /// <summary>The lattice's ground at a world point (#11290), between its nodes: the drainage's own walked-ground estimate.</summary>
    internal double GroundAt(double x, double z) => Grid.Bilinear(elevation, x, z);
    internal int ReachCount => paths.Count;

    /// <summary>How far the network's ground stands above the relief it was eroded from at a lattice node (metres).</summary>
    internal float AggradationAt(int node) => aggradation[node];

    /// <summary>
    /// The network's aggraded valley floors at a world point (#10180): its ground there, and how fully a region
    /// tile takes it up. The network routes water across the closed hollows of its relief by filling them to
    /// their spill, and its rivers run at that level. A tile that kept the hollows would leave those rivers on
    /// an embankment above them; it raises its ground to the filled floor instead, as sediment fills a basin a
    /// river runs through. The share eases in over the first metres of fill, so a floor feathers into the land
    /// about it.
    /// </summary>
    internal (double Level, double Share) Aggraded(double x, double z)
    {
        double gx = Math.Clamp((x + Grid.Radius) / Grid.Spacing, 0, Grid.Segments), gz = Math.Clamp((z + Grid.Radius) / Grid.Spacing, 0, Grid.Segments);
        int ix = Math.Min((int)gx, Grid.Segments - 1), iz = Math.Min((int)gz, Grid.Segments - 1), i = (iz * Grid.Side) + ix;
        double tx = gx - ix, tz = gz - iz;
        double raised = Bilinear(aggradation, i, tx, tz);
        if (raised <= AggradationStart) return (double.NegativeInfinity, 0);
        return (Bilinear(elevation, i, tx, tz), WorldMap.Smooth(Math.Clamp((raised - AggradationStart) / (AggradationFull - AggradationStart), 0, 1)));
    }

    private double Bilinear(float[] field, int i, double tx, double tz)
    {
        int side = Grid.Side;
        double near = field[i] + ((field[i + 1] - field[i]) * tx);
        double far = field[i + side] + ((field[i + side + 1] - field[i + side]) * tx);
        return near + ((far - near) * tz);
    }

    /// <summary>The network's reaches near a rectangle of the world, shaped, in world metres.</summary>
    internal MapRivers Within(double minX, double minZ, double maxX, double maxZ) =>
        MapRivers.FromReaches([.. ReachesWithin(minX, minZ, maxX, maxZ).Select(r => (r, Shaped(r)))]);

    /// <summary>The ids of the network's reaches near a rectangle of the world, in order.</summary>
    internal SortedSet<int> ReachesWithin(double minX, double minZ, double maxX, double maxZ)
    {
        SortedSet<int> found = [];
        for (long cz = Cell(minZ); cz <= Cell(maxZ); cz++)
        for (long cx = Cell(minX); cx <= Cell(maxX); cx++)
            if (index.TryGetValue(Key(cx, cz), out List<int>? list)) found.UnionWith(list);
        return found;
    }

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
            foreach (int node in paths[reach])
            {
                double nx = Grid.X(node), nz = Grid.Z(node);
                double squared = ((nx - x) * (nx - x)) + ((nz - z) * (nz - z));
                if (squared <= radiusSquared) yield return new RiverNode(reach, node, nx, nz, elevation[node], Math.Sqrt(squared), Dry(node));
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

    internal ulong ShapeSeed => seed;

    /// <summary>One reach's unshaped lattice points, with exact per-node surface, half-width and wetness.</summary>
    internal RiverPoint[] LatticePoints(int reach) => MapRivers.LatticePoints(Grid, paths[reach], elevation, discharge, dry);

    /// <summary>One reach's centreline, shaped as region sampling draws it, in world metres.</summary>
    internal RiverPoint[] Shaped(int reach) => RiverShaping.Shape(Grid.Spacing, LatticePoints(reach), seed, reach);

    /// <summary>Writes every reach's exact lattice inputs to <c>drainage-shape.bin</c> so tools shape reaches identically to gameplay.</summary>
    internal void WriteShape(string path)
    {
        (int Id, RiverPoint[] Lattice)[] reaches = new (int, RiverPoint[])[paths.Count];
        for (int r = 0; r < paths.Count; r++) reaches[r] = (r, LatticePoints(r));
        DrainageShape.Write(path, Grid.Spacing, seed, reaches);
    }

    private static long Cell(double v) => (long)Math.Floor(v / IndexCell);
    private static long Key(long x, long z) => unchecked((x << 32) ^ (z & 0xFFFF_FFFFL));
}
