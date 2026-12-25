using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// A buried Ancient city (#11248): the site a ruin canyon network belongs to. It stands on its river at
/// (<paramref name="X"/>, <paramref name="Z"/>), the drainage node <paramref name="Node"/> of reach <paramref name="Reach"/>;
/// its network reaches <paramref name="Radius"/>. Its old ground lies <paramref name="Cover"/> under today's surface, and its
/// fissures are cut <paramref name="Depth"/> deep at the centre. <paramref name="Pinned"/> where the design placed it.
/// </summary>
internal sealed record BuriedCity(int Id, double X, double Z, double Radius, double Cover, double Depth, double Lowered, double Plateau,
    double AvenueAngle, int Reach, int Node, bool Pinned);

/// <summary>A reach the ruin canyon rule captures (#11248): which of its nodes are dug out, for which city, and the land about each.</summary>
internal sealed record RuinReach(int Reach, int City, bool[] Captured, double[] Plateau);

/// <summary>The ruin canyon rule's plan on a drainage (#11248): its cities, how far each drainage node is lowered, and the reaches it captures.</summary>
internal sealed record RuinPlan(IReadOnlyList<BuriedCity> Cities, IReadOnlyDictionary<int, double> Lowered, IReadOnlyList<RuinReach> Captured)
{
    internal static RuinPlan None { get; } = new([], new Dictionary<int, double>(), []);
}

/// <summary>
/// The rule for ruin canyons (#11248; settled by Patch on board thread den-01M8JHNFDTZ4Y2MHP29GQ36TGE, 2026-11-29, and
/// recorded on the wiki's World and setting page). Long ago a disaster cut a canyon network through an Ancient city; burial
/// filled it; where the land was later raised, rivers dug the soft fill out again.
/// <list type="number">
/// <item><b>Where:</b> a <see cref="BuriedCity"/> stands on a river of at least <see cref="LeastFlow"/> m³/s in raised, level
/// country <see cref="LeastHeightAboveBase"/> to <see cref="MostHeightAboveBase"/> above its base level, the ground within
/// <see cref="LevelProbeMetres"/> varying at most <see cref="LevelRelief"/>; not frozen, sea, lake or past the frontier.
/// Cities stand <see cref="CitySpacingMetres"/> apart and <see cref="TownClearanceMetres"/> from towns, at most
/// <see cref="Cities"/> of them, the deepest first; the design may pin one (a site of kind <see cref="PinnedKind"/>).</item>
/// <item><b>Its river is dug out:</b> it stands where the river can be lowered to the city's floor and still drain, its floor
/// falling downstream at <see cref="CanyonRule.FloorGradient"/> until it meets the river again. The river and the
/// tributaries joining it inside the city run on the network's floor; below the city they leave by a gorge.</item>
/// <item><b>Pattern C:</b> dry fissures radiate from a pit at the centre: inside the core (<see cref="CoreShare"/> of the
/// radius) along the city's avenues, outside it free and branching. Dry fissures are half-filled (<see cref="DryShare"/>).</item>
/// <item><b>Depth:</b> <see cref="LeastDepth"/> to <see cref="MostDepth"/> metres, deepest at the centre; the old ground
/// lies <see cref="LeastCover"/> to <see cref="MostCover"/> under the surface, shown in the walls as a masonry band.</item>
/// </list>
/// Its source's strength is how far the fill was dug out: 0 leaves the network buried under troughs <see cref="TroughMetres"/> deep.
/// </summary>
internal static class RuinCanyonRule
{
    internal const double LeastHeightAboveBase = 150, MostHeightAboveBase = 900;
    internal const double LeastFlow = 1;
    /// <summary>A tributary at least this big joining the city's river inside the city is captured into the network too.</summary>
    internal const double LeastCapturedFlow = 0.3;
    internal const double LevelProbeMetres = 1500, LevelRelief = 100;
    internal const double CitySpacingMetres = 60_000, TownClearanceMetres = 12_000;
    /// <summary>How many cities a continent holds at most (Patch, #11255: above ten on the doubled continent).</summary>
    internal const int Cities = 12;
    /// <summary>A design site of this kind pins a buried city on the nearest river big enough, within <see cref="PinReachMetres"/>.</summary>
    internal const string PinnedKind = "BuriedCity";
    internal const double PinReachMetres = 5_000;
    internal const double LeastRadius = 1_500, MostRadius = 3_000;
    internal const double LeastDepth = 40, MostDepth = 180;
    /// <summary>A city deep at its centre by less than this is not dug out enough to stand.</summary>
    internal const double LeastCentreDepth = 80;
    /// <summary>The depth a city's centre asks for, drawn between these; the river's way out may allow less.</summary>
    internal const double CentreDepthLow = 120, CentreDepthHigh = MostDepth;
    internal const double LeastCover = 20, MostCover = 100;
    /// <summary>The cover's share of the centre's depth, drawn between these: the rest is the disaster's cut into the rock.</summary>
    internal const double CoverShareLow = 0.35, CoverShareHigh = 0.6;
    /// <summary>How far downstream the river's way out of the high country is looked for.</summary>
    internal const double ExitSearchMetres = 25_000;
    /// <summary>A dry fissure keeps this share of its cut below the old ground filled.</summary>
    internal const double DryShare = 0.5;
    /// <summary>The disaster's cut shallows from the centre to this share of it at the city's edge.</summary>
    internal const double EdgeCutShare = 0.4;
    internal const double TroughMetres = 3;
    internal const double CoreShare = 0.35;
    internal const int LeastArms = 5, MostArms = 8;
    /// <summary>A dry arm keeps this far (radians) from a captured river's way out of the centre.</summary>
    internal const double ArmClearance = 0.45;
    internal const double ArmLengthLow = 0.75, ArmLengthHigh = 1.1;
    internal const double BranchLengthShare = 0.4, BranchAngleLow = 0.45, BranchAngleHigh = 0.8;
    internal const double ArmWiggle = 0.18;
    /// <summary>A dry fissure's floor is this wide either side, drawn between these.</summary>
    internal const double DryHalfWidthLow = 8, DryHalfWidthHigh = 25;
    internal const double PitHalfWidth = 70;
    /// <summary>A dry fissure's centreline is sampled this often, metres.</summary>
    internal const double DryStep = 40;
    /// <summary>The last share of a dry fissure closes to no depth.</summary>
    internal const double DryEndTaper = 0.15;
    /// <summary>The cover fades out past the city's edge over this distance, so the river's gorge below it shows plain rock.</summary>
    internal const double CoverFadeMetres = 400;
    /// <summary>A city is a hotbed for ruins this far out, as a share of its radius: as far as its longest arms reach.</summary>
    internal const double HotbedReach = ArmLengthHigh, HotbedReachSquared = HotbedReach * HotbedReach;
    private const int NodeStride = 4;
    private const int LevelProbes = 8;
    private const ulong CitySalt = 0x5A1C_3B7E_94D2_0F61UL;

    /// <summary>
    /// The buried cities on a continent's drainage, and how far their rivers are to be lowered, before any re-grading
    /// (<see cref="Resolve"/> shapes the network afterwards from the final rivers).
    /// </summary>
    internal static RuinPlan Plan(WorldMap continent, MapDrainage drainage, ContinentDesign? design, IReadOnlyList<(double X, double Z)> towns, double strength)
    {
        Waterways network = drainage.Network;
        MapGrid grid = drainage.Grid;
        IReadOnlyList<Reach> reaches = network.Reaches;
        double[] baseLevel = CanyonRule.BaseLevels(reaches, drainage);
        ulong seed = continent.Configuration.GeographyNoiseSeed ^ CitySalt;

        List<(double Score, int Reach, int K, double Lowerable)> candidates = [];
        object gate = new();
        Parallel.For(0, reaches.Count, r =>
        {
            Reach reach = reaches[r];
            if (reach.Flow < LeastFlow) return;
            for (int k = 1; k < reach.Nodes.Length - 1; k += NodeStride)
            {
                int node = reach.Nodes[k];
                double x = grid.X(node), z = grid.Z(node), elevation = drainage.ElevationAt(node);
                if (!Fits(continent, design, x, z, elevation - baseLevel[r])) continue;
                double lowerable = Lowerable(reaches, drainage, r, k);
                double plateau = CanyonRule.Plateau(continent, x, z);
                double depth = Math.Min(MostDepth, plateau - elevation + lowerable);
                if (depth < LeastCentreDepth) continue;
                lock (gate) candidates.Add((depth, r, k, lowerable));
            }
        });

        // Design pins first, then the deepest; ties by reach and node, so the choice never depends on thread order.
        List<(double Score, int Reach, int K, double Lowerable, bool Pinned)> ordered = [];
        foreach (DesignSite site in design?.Sites.Where(site => site.Kind == PinnedKind) ?? [])
            if (Pin(drainage, reaches, site.At[0] * continent.Radius, site.At[1] * continent.Radius) is (int r, int k))
                ordered.Add((double.PositiveInfinity, r, k, Lowerable(reaches, drainage, r, k), true));
        ordered.AddRange(candidates.OrderByDescending(c => c.Score).ThenBy(c => c.Reach).ThenBy(c => c.K).Select(c => (c.Score, c.Reach, c.K, c.Lowerable, false)));

        List<BuriedCity> cities = [];
        foreach ((double _, int r, int k, double lowerable, bool pinned) in ordered)
        {
            if (cities.Count >= Cities) break;
            int node = reaches[r].Nodes[k];
            double x = grid.X(node), z = grid.Z(node);
            if (cities.Any(city => Hypot(city.X - x, city.Z - z) < CitySpacingMetres)) continue;
            if (!pinned && towns.Any(town => Hypot(town.X - x, town.Z - z) < TownClearanceMetres)) continue;
            double elevation = drainage.ElevationAt(node), plateau = CanyonRule.Plateau(continent, x, z);
            double asked = Lerp(CentreDepthLow, CentreDepthHigh, MapNoise.Unit(seed, node, 0));
            double lowered = Math.Clamp(asked - (plateau - elevation), 0, lowerable);
            double depth = Math.Min(MostDepth, plateau - elevation + lowered);
            if (!pinned && depth < LeastCentreDepth) continue;
            double cover = Math.Clamp(depth * Lerp(CoverShareLow, CoverShareHigh, MapNoise.Unit(seed, node, 1)), LeastCover, MostCover);
            double radius = Lerp(LeastRadius, MostRadius, MapNoise.Unit(seed, node, 2));
            double avenues = MapNoise.Unit(seed, node, 3) * Math.PI / 2;
            cities.Add(new(cities.Count, x, z, radius, Math.Min(cover, depth), depth, lowered * strength, plateau, avenues, r, node, pinned));
        }

        if (cities.Count == 0) return RuinPlan.None;
        Dictionary<int, double> lowerings = [];
        List<RuinReach> captured = [];
        foreach (BuriedCity city in cities) Capture(continent, drainage, city, lowerings, captured);
        return new(cities, lowerings, captured);
    }

    /// <summary>Whether a river node's country fits a buried city: raised, level, not frozen, sea, lake or past the frontier.</summary>
    private static bool Fits(WorldMap continent, ContinentDesign? design, double x, double z, double heightAboveBase)
    {
        if (heightAboveBase is < LeastHeightAboveBase or > MostHeightAboveBase) return false;
        if (design is not null && design.BeyondFrontier(x / continent.Radius, z / continent.Radius)) return false;
        MapSample broad = continent.Broad(x, z);
        if (broad.Elevation < GenerationConstants.WaterLevel || WorldMap.Frozen(broad) || continent.LakeAt(x, z) is not null) return false;
        double low = broad.Elevation, high = broad.Elevation;
        for (int d = 0; d < LevelProbes; d++)
        {
            double angle = d * Math.PI * 2 / LevelProbes;
            double px = x + (Math.Cos(angle) * LevelProbeMetres), pz = z + (Math.Sin(angle) * LevelProbeMetres);
            if (!continent.Contains(px, pz)) return false;
            double e = continent.Broad(px, pz).Elevation;
            low = Math.Min(low, e);
            high = Math.Max(high, e);
        }

        return high - low <= LevelRelief;
    }

    /// <summary>
    /// How far a river node could be lowered and its floor still drain: the most the floor can fall below it while running on
    /// downstream at the floor gradient and meeting the river again within <see cref="ExitSearchMetres"/>.
    /// </summary>
    private static double Lowerable(IReadOnlyList<Reach> reaches, MapDrainage drainage, int r, int k)
    {
        MapGrid grid = drainage.Grid;
        double start = drainage.ElevationAt(reaches[r].Nodes[k]), along = 0, best = 0;
        int previous = reaches[r].Nodes[k];
        foreach (int node in Downstream(reaches, r, k + 1))
        {
            along += CanyonRule.Distance(grid, previous, node);
            if (along > ExitSearchMetres) break;
            best = Math.Max(best, start - (drainage.ElevationAt(node) + (CanyonRule.FloorGradient * along)));
            previous = node;
        }

        return best;
    }

    /// <summary>The nodes downstream of a reach's node, on through the reaches it flows into.</summary>
    private static IEnumerable<int> Downstream(IReadOnlyList<Reach> reaches, int r, int k)
    {
        for (int guard = 0; r >= 0 && guard <= reaches.Count; guard++)
        {
            int[] nodes = reaches[r].Nodes;
            for (; k < nodes.Length; k++) yield return nodes[k];
            r = reaches[r].Downstream;
            // A reach starts at the confluence its upstream reach ended on.
            k = 1;
        }
    }

    /// <summary>The river node nearest a pinned site that is big enough for a city, within reach.</summary>
    private static (int Reach, int K)? Pin(MapDrainage drainage, IReadOnlyList<Reach> reaches, double x, double z)
    {
        (int, int)? best = null;
        double nearest = PinReachMetres;
        foreach (int r in drainage.ReachesWithin(x - PinReachMetres, z - PinReachMetres, x + PinReachMetres, z + PinReachMetres))
        {
            if (reaches[r].Flow < LeastFlow) continue;
            int[] nodes = reaches[r].Nodes;
            for (int k = 1; k < nodes.Length - 1; k++)
            {
                double d = Hypot(drainage.Grid.X(nodes[k]) - x, drainage.Grid.Z(nodes[k]) - z);
                if (d < nearest) (nearest, best) = (d, (r, k));
            }
        }

        return best;
    }

    /// <summary>
    /// A city's captured rivers: its own river inside the city and down to where its floor meets the river again, and each
    /// tributary joining it inside the city. Lowered deepest at the centre, so the floor falls to it and on out downstream.
    /// </summary>
    private static void Capture(WorldMap continent, MapDrainage drainage, BuriedCity city, Dictionary<int, double> lowerings, List<RuinReach> captured)
    {
        MapGrid grid = drainage.Grid;
        IReadOnlyList<Reach> reaches = drainage.Network.Reaches;
        double centreFloor = drainage.ElevationAt(city.Node) - city.Lowered;
        Dictionary<int, bool[]> marks = [];
        // A river inside the city is captured even where it needs no lowering (#11271): one already lying as deep below the
        // land as the city asks still runs through its fissures and cuts its canyon. Downstream, only lowered nodes count.
        void Lower(int r, int k, double metres, bool inCity = false)
        {
            if (metres <= 0 && !inCity) return;
            if (!marks.TryGetValue(r, out bool[]? mark)) marks[r] = mark = new bool[reaches[r].Nodes.Length];
            mark[k] = true;
            if (metres <= 0) return;
            int node = reaches[r].Nodes[k];
            lowerings[node] = Math.Max(lowerings.GetValueOrDefault(node), metres);
        }

        // Downstream from the centre: the floor falls at the floor gradient until it meets the river.
        {
            int r = city.Reach, k = city.Node == reaches[r].Nodes[0] ? 0 : Array.IndexOf(reaches[r].Nodes, city.Node);
            double along = 0;
            int previous = city.Node;
            Lower(r, k, city.Lowered, inCity: true);
            for (int guard = 0; r >= 0 && guard <= reaches.Count; guard++)
            {
                int[] nodes = reaches[r].Nodes;
                bool met = false;
                for (k++; k < nodes.Length; k++)
                {
                    along += CanyonRule.Distance(grid, previous, nodes[k]);
                    previous = nodes[k];
                    double metres = drainage.ElevationAt(nodes[k]) - (centreFloor - (CanyonRule.FloorGradient * along));
                    if (metres <= 0 || along > ExitSearchMetres) { met = true; break; }
                    Lower(r, k, metres);
                }

                if (met) break;
                r = reaches[r].Downstream;
                k = 0;
            }
        }

        // Upstream and the tributaries inside the city: lowered by less the farther from the centre, to nothing at its edge.
        foreach (int r in drainage.ReachesWithin(city.X - city.Radius, city.Z - city.Radius, city.X + city.Radius, city.Z + city.Radius))
        {
            Reach reach = reaches[r];
            if (reach.Flow < LeastCapturedFlow) continue;
            for (int k = 0; k < reach.Nodes.Length; k++)
            {
                int node = reach.Nodes[k];
                double d = Hypot(grid.X(node) - city.X, grid.Z(node) - city.Z);
                if (d >= city.Radius) continue;
                Lower(r, k, city.Lowered * WorldMap.Smooth(1 - (d / city.Radius)), inCity: true);
            }
        }

        foreach ((int r, bool[] mark) in marks.OrderBy(m => m.Key))
        {
            int[] nodes = reaches[r].Nodes;
            double[] plateau = new double[nodes.Length];
            for (int k = 0; k < nodes.Length; k++)
                if (mark[k]) plateau[k] = CanyonRule.Plateau(continent, grid.X(nodes[k]), grid.Z(nodes[k]));
            captured.Add(new(r, city.Id, mark, plateau));
        }
    }

    /// <summary>
    /// The ruin canyons of a plan on the drainage once re-graded (#11248): each captured river's canyon from its final shaped
    /// river, then each city's pit and dry fissures, cut down from the ground by the city's depth.
    /// </summary>
    internal static IReadOnlyList<PlacedCanyon> Resolve(WorldMap continent, MapDrainage drainage, ContinentDesign? design, RuinPlan plan, double strength)
    {
        List<PlacedCanyon> placed = [];
        foreach (RuinReach reach in plan.Captured)
            if (Wet(continent, drainage, design, reach, plan.Cities[reach.City]) is PlacedCanyon canyon) placed.Add(canyon);
        ulong seed = continent.Configuration.GeographyNoiseSeed ^ CitySalt;
        foreach (BuriedCity city in plan.Cities) placed.AddRange(Dry(continent, drainage, design, city, plan, strength, seed));
        return placed;
    }

    /// <summary>The cover a ruin canyon shows at a distance from its city's centre: the city's, fading out past its edge.</summary>
    private static double CoverAt(BuriedCity city, double distance) =>
        city.Cover * WorldMap.Smooth(Math.Clamp(1 - ((distance - city.Radius) / CoverFadeMetres), 0, 1));

    /// <summary>A captured river's canyon: its depth the land about it above its final river, its centreline the river.</summary>
    private static PlacedCanyon? Wet(WorldMap continent, MapDrainage drainage, ContinentDesign? design, RuinReach captured, BuriedCity city)
    {
        MapGrid grid = drainage.Grid;
        Reach reach = drainage.Network.Reaches[captured.Reach];
        int count = reach.Nodes.Length;
        double[] along = new double[count], depth = new double[count];
        for (int k = 1; k < count; k++) along[k] = along[k - 1] + CanyonRule.Distance(grid, reach.Nodes[k - 1], reach.Nodes[k]);
        for (int k = 0; k < count; k++)
            if (captured.Captured[k]) depth[k] = Math.Clamp(captured.Plateau[k] - drainage.ElevationAt(reach.Nodes[k]), 0, CanyonRule.DeepestMetres);

        RiverPoint[] shaped = drainage.Shaped(reach.Id);
        if (shaped.Length < 2 || along[^1] <= 0) return null;
        double[] shapedAlong = new double[shaped.Length];
        for (int s = 1; s < shaped.Length; s++) shapedAlong[s] = shapedAlong[s - 1] + Hypot(shaped[s].X - shaped[s - 1].X, shaped[s].Z - shaped[s - 1].Z);
        List<CanyonPoint> points = [];
        foreach (int s in CanyonRule.Thin(shaped))
        {
            double at = shapedAlong[^1] > 0 ? shapedAlong[s] / shapedAlong[^1] * along[^1] : 0;
            int found = Array.BinarySearch(along, at);
            int k = Math.Clamp(found >= 0 ? found : ~found - 1, 0, count - 2);
            double t = along[k + 1] > along[k] ? Math.Clamp((at - along[k]) / (along[k + 1] - along[k]), 0, 1) : 0;
            double d = depth[k] + ((depth[k + 1] - depth[k]) * t);
            // A node off the capture has no depth, so the cut closes where the capture ends.
            if (!captured.Captured[k] && !captured.Captured[k + 1]) d = 0;
            CanyonPoint point = CanyonRule.Point(continent, design, shaped[s], d);
            points.Add(point with { Cover = Math.Min(d, CoverAt(city, Hypot(point.X - city.X, point.Z - city.Z))) });
        }

        int head = points.FindIndex(p => p.Depth >= LeastDepth), tail = points.FindLastIndex(p => p.Depth >= LeastDepth);
        if (head < 0 || tail <= head) return null;
        int from = Math.Max(0, head - 1), to = Math.Min(points.Count - 1, tail + 1);
        CanyonPoint[] kept = [.. points.Skip(from).Take(to - from + 1)];
        if (from < head) kept[0] = kept[0] with { Depth = 0, Cover = 0 };
        if (to > tail) kept[^1] = kept[^1] with { Depth = 0, Cover = 0 };
        return Measure(new Canyon(reach.Id, kept, CanyonSource.Ruin), side: false);
    }

    /// <summary>
    /// A city's pit and dry fissures (pattern C): arms radiating from the pit, along the avenues inside the core and free and
    /// branching outside it, kept clear of its captured rivers; and the core's cross avenues. Half-filled, so shallower than
    /// the river's canyon, and cut down from the ground about them.
    /// </summary>
    private static IEnumerable<PlacedCanyon> Dry(WorldMap continent, MapDrainage drainage, ContinentDesign? design, BuriedCity city, RuinPlan plan, double strength, ulong seed)
    {
        double centreFloor = drainage.ElevationAt(city.Node) + WorldMap.BankFreeboard;
        double centreDepth = Math.Max(0, city.Plateau - centreFloor);
        RockKind rock = Lithology.At(continent, city.X, city.Z, design).Kind;
        // The pit: as deep as the river's canyon there, and wide; none where the fill is left in.
        if (strength > 0) yield return Measure(new Canyon(-1, [
            new(city.X - 1, city.Z, centreFloor, centreDepth, PitHalfWidth, rock, Math.Min(centreDepth, city.Cover)),
            new(city.X + 1, city.Z, centreFloor, centreDepth, PitHalfWidth, rock, Math.Min(centreDepth, city.Cover))], CanyonSource.Ruin), side: true);

        // The ways the captured rivers leave the centre, which the dry arms keep clear of.
        List<double> rivers = [];
        foreach (RuinReach captured in plan.Captured.Where(c => c.City == city.Id))
        {
            int[] nodes = drainage.Network.Reaches[captured.Reach].Nodes;
            for (int k = 0; k < nodes.Length; k++)
            {
                double dx = drainage.Grid.X(nodes[k]) - city.X, dz = drainage.Grid.Z(nodes[k]) - city.Z, d = Hypot(dx, dz);
                if (captured.Captured[k] && d > city.Radius * CoreShare && d < city.Radius) rivers.Add(Math.Atan2(dz, dx));
            }
        }

        double core = city.Radius * CoreShare;
        int arms = LeastArms + (int)(MapNoise.Unit(seed, city.Node, 10) * (MostArms - LeastArms + 1));
        double turn = MapNoise.Unit(seed, city.Node, 11) * Math.PI * 2;
        List<List<(double X, double Z)>> lines = [];
        for (int a = 0; a < arms; a++)
        {
            double angle = turn + (a * Math.PI * 2 / arms) + ((MapNoise.Unit(seed, city.Node, 20 + a) - 0.5) * (Math.PI / arms));
            if (rivers.Any(river => Math.Abs(Math.IEEERemainder(angle - river, Math.PI * 2)) < ArmClearance)) continue;
            double avenue = city.AvenueAngle + (Math.Round((angle - city.AvenueAngle) / (Math.PI / 2)) * (Math.PI / 2));
            (double X, double Z) knee = (city.X + (Math.Cos(avenue) * core), city.Z + (Math.Sin(avenue) * core));
            double length = city.Radius * Lerp(ArmLengthLow, ArmLengthHigh, MapNoise.Unit(seed, city.Node, 40 + a)) - core;
            List<(double X, double Z)> arm = [(city.X + (Math.Cos(avenue) * PitHalfWidth), city.Z + (Math.Sin(avenue) * PitHalfWidth)), knee];
            (double X, double Z) at = knee;
            const int legs = 3;
            for (int leg = 0; leg < legs; leg++)
            {
                double heading = angle + ((MapNoise.Unit(seed, city.Node, 60 + (a * legs) + leg) - 0.5) * 2 * ArmWiggle);
                at = (at.X + (Math.Cos(heading) * length / legs), at.Z + (Math.Sin(heading) * length / legs));
                arm.Add(at);
            }

            lines.Add(arm);
            // One branch, sometimes two, from the outer leg.
            int branches = MapNoise.Unit(seed, city.Node, 80 + a) < 0.4 ? 2 : 1;
            for (int b = 0; b < branches; b++)
            {
                (double X, double Z) start = arm[2 + b];
                double side = (b % 2 == 0 ? 1 : -1) * (MapNoise.Unit(seed, city.Node, 90 + a) < 0.5 ? 1 : -1);
                double heading = angle + (side * Lerp(BranchAngleLow, BranchAngleHigh, MapNoise.Unit(seed, city.Node, 100 + (a * 2) + b)));
                double reach = length * BranchLengthShare;
                lines.Add([start, (start.X + (Math.Cos(heading) * reach), start.Z + (Math.Sin(heading) * reach))]);
            }
        }

        // The core's cross avenues: two each way, either side of the centre.
        foreach (double axis in new[] { city.AvenueAngle, city.AvenueAngle + (Math.PI / 2) })
        {
            double ux = Math.Cos(axis), uz = Math.Sin(axis), vx = -uz, vz = ux;
            foreach (double offset in new[] { -core / 2, core / 2 })
                lines.Add([(city.X + (vx * offset) - (ux * core), city.Z + (vz * offset) - (uz * core)), (city.X + (vx * offset) + (ux * core), city.Z + (vz * offset) + (uz * core))]);
        }

        int line = 0;
        foreach (List<(double X, double Z)> polyline in lines)
        {
            double halfWidth = Lerp(DryHalfWidthLow, DryHalfWidthHigh, MapNoise.Unit(seed, city.Node, 200 + line++));
            if (Fissure(continent, design, city, polyline, halfWidth, strength) is CanyonPoint[] points)
                yield return Measure(new Canyon(-1, points, CanyonSource.Ruin), side: true);
        }
    }

    /// <summary>
    /// A dry fissure along a polyline: cut from the ground about it by the cover and half the disaster's cut there (deepest at
    /// the centre), closing at its far end; ended where it would leave dry land.
    /// </summary>
    private static CanyonPoint[]? Fissure(WorldMap continent, ContinentDesign? design, BuriedCity city, List<(double X, double Z)> polyline, double halfWidth, double strength)
    {
        List<(double X, double Z)> samples = [];
        for (int p = 1; p < polyline.Count; p++)
        {
            (double ax, double az) = polyline[p - 1];
            (double bx, double bz) = polyline[p];
            int steps = Math.Max(1, (int)Math.Ceiling(Hypot(bx - ax, bz - az) / DryStep));
            for (int s = p == 1 ? 0 : 1; s <= steps; s++) samples.Add((ax + ((bx - ax) * s / steps), az + ((bz - az) * s / steps)));
        }

        List<CanyonPoint> points = [];
        double cut = Math.Max(0, city.Depth - city.Cover);
        for (int s = 0; s < samples.Count; s++)
        {
            (double x, double z) = samples[s];
            if (!continent.Contains(x, z)) break;
            MapSample broad = continent.Broad(x, z);
            if (broad.Elevation < GenerationConstants.WaterLevel || continent.LakeAt(x, z) is not null) break;
            double d = Hypot(x - city.X, z - city.Z);
            double share = 1 - ((1 - EdgeCutShare) * Math.Clamp(d / city.Radius, 0, 1));
            double end = WorldMap.Smooth(Math.Clamp((1 - (s / (double)Math.Max(1, samples.Count - 1))) / DryEndTaper, 0, 1));
            double full = city.Cover + (cut * share * DryShare);
            double depth = (TroughMetres + ((full - TroughMetres) * strength)) * end;
            points.Add(new(x, z, broad.Elevation - depth, depth, halfWidth, Lithology.At(continent, x, z, design).Kind, Math.Min(depth, city.Cover * strength)));
        }

        return points.Count >= 2 ? [.. points] : null;
    }

    /// <summary>A ruin canyon with its census measures.</summary>
    private static PlacedCanyon Measure(Canyon canyon, bool side)
    {
        CanyonPoint[] points = canyon.Points;
        double length = 0, deepest = 0, sum = 0;
        for (int p = 1; p < points.Length; p++)
        {
            double segment = Hypot(points[p].X - points[p - 1].X, points[p].Z - points[p - 1].Z);
            length += segment;
            sum += segment * (points[p].Depth + points[p - 1].Depth) / 2;
            deepest = Math.Max(deepest, Math.Max(points[p].Depth, points[p - 1].Depth));
        }

        CanyonPoint middle = points[points.Length / 2];
        return new(canyon, length, deepest, length > 0 ? sum / length : deepest, middle.X, middle.Z, side);
    }

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);
    private static double Hypot(double x, double z) => Math.Sqrt((x * x) + (z * z));
}
