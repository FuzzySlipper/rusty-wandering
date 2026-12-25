using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>Which of the canyon rule's conditions a place meets (#11227), for showing where the rule acts and why not.</summary>
[Flags]
internal enum CanyonCondition : byte
{
    None = 0,
    /// <summary>Layered rock: sandstone or limestone.</summary>
    Layered = 1,
    /// <summary>Dry country.</summary>
    Dry = 2,
    /// <summary>High: well above the river's base level.</summary>
    High = 4,
    /// <summary>Inside canyon country the design marks, or no design marks any; never on the great river's floodplain (#11426).</summary>
    Country = 8,
    All = Layered | Dry | High | Country,
}

/// <summary>One canyon a source places, with what it measures for the census: its length, deepest and mean depth, and where it lies.</summary>
internal sealed record PlacedCanyon(Canyon Canyon, double LengthMetres, double DeepestMetres, double MeanDepthMetres, double X, double Z, bool Side);

/// <summary>
/// A reach the canyon rule cuts (#11227), planned before its river is re-graded: for each of its drainage nodes, whether it
/// is on a canyon's run, how far the canyon has faded in there, the land about it, and how far the river is lowered. The
/// canyon's centreline and floor are resolved afterwards from the river as it finally runs (<see cref="CanyonRule.Resolve"/>).
/// </summary>
internal sealed record CanyonPlan(int Reach, bool Side, bool[] InRun, double[] Taper, double[] Plateau, double[] Lowered);

/// <summary>
/// The rule for where natural canyons form (#11227; settled by Patch on board thread den-01M8JHNFDTZ4Y2MHP29GQ36TGE,
/// 2026-11-29, and recorded on the wiki's World and setting page). It acts anywhere it fits. A canyon forms <b>where a river crosses high, dry, layered
/// rock that stands well above the river's base level</b>, so the river cuts down faster than the walls wear back:
/// <list type="number">
/// <item><b>Rock:</b> layered sedimentary rock, sandstone or limestone (<see cref="Lithology"/>). Crystalline rock makes
/// gorges in mountains, not canyons; shale is too soft to hold a wall.</item>
/// <item><b>Dry:</b> moisture at most <see cref="DryMoisture"/>, and not frozen. In wet country slopes wear back and a valley opens into a V.</item>
/// <item><b>High:</b> the river stands at least <see cref="LeastHeightAboveBase"/> above the base level its water reaches
/// (the sea, or the lake or border it ends at).</item>
/// <item><b>A through-flowing river:</b> a reach of at least <see cref="LeastFlow"/> m³/s; a smaller tributary joining a
/// canyon (at least <see cref="LeastSideFlow"/>) cuts a side canyon.</item>
/// <item><b>Canyon country:</b> where the design marks canyon country (<see cref="DesignLandform.CanyonCountry"/>), only inside it;
/// the frontier design marks none, so the rule acts anywhere it fits.</item>
/// </list>
/// A canyon is deepest where its river leaves the high country, as the cut retreats upstream from the edge. Its river is
/// re-graded into it: the floor climbs upstream from where the river leaves the high country at <see cref="FloorGradient"/>
/// until it meets the river's own surface, and the canyon's depth is how far the land about it (the highest smooth ground
/// <see cref="PlateauProbeMetres"/> either side) stands above that floor, at most <see cref="DeepestMetres"/>. A run
/// shorter than <see cref="LeastRunMetres"/> is no canyon.
/// </summary>
internal static class CanyonRule
{
    internal const double DryMoisture = 0.35;
    internal const double LeastHeightAboveBase = 300;
    internal const double LeastFlow = 3;
    internal const double LeastSideFlow = 0.5;
    /// <summary>A canyon's re-graded floor climbs upstream this much a metre from where its river leaves the high country.</summary>
    internal const double FloorGradient = 0.003;
    internal const double DeepestMetres = 450;
    /// <summary>Shallower canyons than this are left as the valley they are.</summary>
    internal const double ShallowestMetres = 25;
    internal const double LeastRunMetres = 3_000;
    /// <summary>A canyon's depth fades in over this distance where its river enters the high country.</summary>
    internal const double TaperMetres = 600;
    /// <summary>Canyon country starts where the design's mark weighs this much.</summary>
    internal const double CountryWeight = 0.3;

    /// <summary>The great river's valley floor weighs at least this on its floodplain, which no canyon cuts (#11426).</summary>
    internal const double FloodplainWeight = 0.5;
    /// <summary>The land about a river, for its depth limit: the highest smooth ground this far either side.</summary>
    internal const double PlateauProbeMetres = 1500;
    private const int PlateauProbes = 8;
    /// <summary>A canyon floor reaches this far past its river's banks, at least this far from its centreline.</summary>
    internal const double FloorMargin = 6, LeastFloorHalfWidth = 14;
    /// <summary>
    /// The canyon's centreline keeps at most one of this many of its river's shaped points (6 m apart), and fewer only where the
    /// river between them stays within <see cref="ThinAcross"/> of the straight line and <see cref="ThinSurface"/> of its
    /// interpolated surface: so the floor and the river agree through bends and rapids alike.
    /// </summary>
    private const int PointStride = 8;
    private const double ThinAcross = 0.5, ThinSurface = 0.05;
    internal static readonly RockKind[] LayeredRock = [RockKind.Sandstone, RockKind.Limestone];

    /// <summary>The conditions a place meets, without a river: what the atlas shows as canyon country.</summary>
    internal static CanyonCondition Conditions(WorldMap continent, ContinentDesign? design, double x, double z, double heightAboveBase)
    {
        CanyonCondition met = CanyonCondition.None;
        if (LayeredRock.Contains(Lithology.At(continent, x, z, design).Kind)) met |= CanyonCondition.Layered;
        MapSample broad = continent.Broad(x, z);
        if (broad.Moisture <= DryMoisture && !WorldMap.Frozen(broad)) met |= CanyonCondition.Dry;
        if (heightAboveBase >= LeastHeightAboveBase) met |= CanyonCondition.High;
        // The great river's floodplain is never canyon country (#11426).
        bool floodplain = GreatRiverCourse.For(design, continent.Configuration.GeographyNoiseSeed) is GreatRiverCourse river
            && river.FloorWeight(x / continent.Radius, z / continent.Radius) >= FloodplainWeight;
        if (!floodplain && (!MarksCountry(design) || design!.LandformAt(x / continent.Radius, z / continent.Radius, DesignLandform.CanyonCountry) >= CountryWeight))
            met |= CanyonCondition.Country;
        return met;
    }

    private static bool MarksCountry(ContinentDesign? design) => design?.Areas.Any(area => area.AskedLandform == DesignLandform.CanyonCountry) == true;

    /// <summary>
    /// Every reach the rule cuts a canyon along on a continent's walked drainage, main canyons and their side canyons, and how
    /// far each river is to be re-graded down. The drainage applies the re-grading, then resolves the canyons from its final
    /// rivers (<see cref="Resolve"/>), so a canyon's floor and centreline are the river's own.
    /// </summary>
    internal static IReadOnlyList<CanyonPlan> Plan(WorldMap continent, MapDrainage drainage, ContinentDesign? design)
    {
        Waterways network = drainage.Network;
        MapGrid grid = drainage.Grid;
        IReadOnlyList<Reach> reaches = network.Reaches;
        double[] baseLevel = BaseLevels(reaches, drainage);

        // Which nodes of each reach meet the rule (a main canyon's flow, or a side canyon's once its main canyon is known).
        bool[][] meets = new bool[reaches.Count][];
        Parallel.For(0, reaches.Count, r =>
        {
            Reach reach = reaches[r];
            meets[r] = new bool[reach.Nodes.Length];
            if (reach.Flow < LeastSideFlow) return;
            for (int k = 0; k < reach.Nodes.Length; k++)
            {
                int node = reach.Nodes[k];
                double height = drainage.ElevationAt(node) - baseLevel[r];
                meets[r][k] = Conditions(continent, design, grid.X(node), grid.Z(node), height) == CanyonCondition.All;
            }
        });

        bool[] main = [.. reaches.Select(reach => reach.Flow >= LeastFlow)];
        // A tributary too small for a canyon of its own cuts one where it joins a canyon at its outlet.
        bool[] side = new bool[reaches.Count];
        for (int r = 0; r < reaches.Count; r++)
        {
            Reach reach = reaches[r];
            if (main[r] || reach.Downstream < 0 || !main[reach.Downstream]) continue;
            side[r] = meets[r][^1] && meets[reach.Downstream][0];
        }

        (double[][] exit, double[][] exitSurface) = ExitDistances(reaches, meets, grid, r => main[r] || side[r], node => drainage.ElevationAt(node));
        double[][] entry = EntryDistances(reaches, meets, grid, r => main[r] || side[r]);
        List<CanyonPlan> planned = [];
        object gate = new();
        Parallel.For(0, reaches.Count, r =>
        {
            if (!main[r] && !side[r]) return;
            CanyonPlan? plan = PlanReach(continent, drainage, reaches[r], meets[r], entry[r], exit[r], exitSurface[r], side[r]);
            if (plan is null) return;
            lock (gate) planned.Add(plan);
        });
        return [.. planned.OrderBy(plan => plan.Reach)];
    }

    /// <summary>
    /// The canyons of a plan, resolved on the drainage once it is re-graded (#11227): each centreline is the reach's final shaped
    /// river, its floor that river's surface at its banks, and its depth how far the land about it stands above the final river.
    /// </summary>
    internal static IReadOnlyList<PlacedCanyon> Resolve(WorldMap continent, MapDrainage drainage, ContinentDesign? design, IReadOnlyList<CanyonPlan> plans)
    {
        PlacedCanyon?[] placed = new PlacedCanyon?[plans.Count];
        Parallel.For(0, plans.Count, p => placed[p] = Shape(continent, drainage, design, plans[p]));
        return [.. placed.OfType<PlacedCanyon>()];
    }

    /// <summary>
    /// Why the rule does or doesn't hold along rivers big enough to cut a canyon (#11227): the length of such river (km) by the
    /// conditions it meets, for tuning the rule and the design against it. Only rivers in country the predicate keeps.
    /// </summary>
    internal static IReadOnlyDictionary<CanyonCondition, double> Diagnose(WorldMap continent, MapDrainage drainage, ContinentDesign? design, Func<MapSample, bool> keep)
    {
        IReadOnlyList<Reach> reaches = drainage.Network.Reaches;
        double[] baseLevel = BaseLevels(reaches, drainage);
        Dictionary<CanyonCondition, double> length = [];
        for (int r = 0; r < reaches.Count; r++)
        {
            Reach reach = reaches[r];
            if (reach.Flow < LeastFlow) continue;
            for (int k = 1; k < reach.Nodes.Length; k++)
            {
                int node = reach.Nodes[k];
                double x = drainage.Grid.X(node), z = drainage.Grid.Z(node);
                if (!keep(continent.Broad(x, z))) continue;
                CanyonCondition met = Conditions(continent, design, x, z, drainage.ElevationAt(node) - baseLevel[r]);
                length[met] = length.GetValueOrDefault(met) + (Distance(drainage.Grid, reach.Nodes[k - 1], node) / 1000);
            }
        }

        return length;
    }

    /// <summary>The base level each reach's water reaches: the sea at a mouth, otherwise the ground where its chain ends (a closed lake or the border).</summary>
    internal static double[] BaseLevels(IReadOnlyList<Reach> reaches, MapDrainage drainage)
    {
        double[] level = new double[reaches.Count];
        Array.Fill(level, double.NaN);
        for (int r = 0; r < reaches.Count; r++)
        {
            List<int> chain = [];
            int at = r;
            while (at >= 0 && double.IsNaN(level[at]) && chain.Count <= reaches.Count)
            {
                chain.Add(at);
                Reach reach = reaches[at];
                if (reach.Mouth || reach.Downstream < 0)
                {
                    level[at] = reach.Mouth ? GenerationConstants.WaterLevel : drainage.ElevationAt(reach.Outlet);
                    chain.RemoveAt(chain.Count - 1);
                    break;
                }

                at = reach.Downstream;
            }

            double found = at >= 0 && !double.IsNaN(level[at]) ? level[at] : GenerationConstants.WaterLevel;
            foreach (int c in chain) level[c] = found;
        }

        return level;
    }

    /// <summary>
    /// How far downstream each node's river runs on through the rule's country before leaving it (metres), and its surface
    /// where it leaves: 0 and its own surface where it is not in it. A reach continues into its downstream reach, so a canyon
    /// is measured to where its river leaves the high country.
    /// </summary>
    private static (double[][] Exit, double[][] Surface) ExitDistances(IReadOnlyList<Reach> reaches, bool[][] meets, MapGrid grid, Func<int, bool> carved,
        Func<int, double> elevation)
    {
        double[][] exit = new double[reaches.Count][], surface = new double[reaches.Count][];
        bool[] done = new bool[reaches.Count];
        for (int r = 0; r < reaches.Count; r++)
        {
            // Walk down to the first reach not yet measured, then measure back up.
            Stack<int> pending = new();
            int at = r;
            while (at >= 0 && !done[at] && pending.Count <= reaches.Count)
            {
                pending.Push(at);
                at = reaches[at].Downstream;
            }

            while (pending.Count > 0)
            {
                int c = pending.Pop();
                Reach reach = reaches[c];
                int downstream = reach.Downstream;
                bool onward = downstream >= 0 && done[downstream] && carved(downstream) && meets[downstream].Length > 0 && meets[downstream][0];
                int count = reach.Nodes.Length;
                double[] distances = new double[count], surfaces = new double[count];
                for (int k = count - 1; k >= 0; k--)
                {
                    surfaces[k] = elevation(reach.Nodes[k]);
                    if (!meets[c][k]) continue;
                    if (k == count - 1)
                    {
                        if (onward) (distances[k], surfaces[k]) = (exit[downstream][0], surface[downstream][0]);
                        continue;
                    }

                    distances[k] = meets[c][k + 1] ? distances[k + 1] + Distance(grid, reach.Nodes[k], reach.Nodes[k + 1]) : 0;
                    surfaces[k] = meets[c][k + 1] ? surfaces[k + 1] : surfaces[k];
                }

                exit[c] = distances;
                surface[c] = surfaces;
                done[c] = true;
            }
        }

        return (exit, surface);
    }

    /// <summary>
    /// How far upstream each node's river has run through the rule's country (metres): 0 where it is not in it. At a
    /// confluence it carries on up the longest such branch, so a canyon is measured from where its river enters the high country.
    /// </summary>
    private static double[][] EntryDistances(IReadOnlyList<Reach> reaches, bool[][] meets, MapGrid grid, Func<int, bool> carved)
    {
        List<int>[] upstream = [.. reaches.Select(_ => new List<int>())];
        for (int r = 0; r < reaches.Count; r++)
            if (reaches[r].Downstream >= 0) upstream[reaches[r].Downstream].Add(r);
        double[][] entry = new double[reaches.Count][];
        for (int r = 0; r < reaches.Count; r++)
        {
            if (entry[r] is not null) continue;
            // Depth-first up the tree, measuring each reach once all its upstream reaches are measured.
            Stack<(int Reach, bool Ready)> pending = new();
            pending.Push((r, false));
            while (pending.Count > 0)
            {
                (int c, bool ready) = pending.Pop();
                if (entry[c] is not null) continue;
                if (!ready)
                {
                    pending.Push((c, true));
                    foreach (int u in upstream[c]) if (entry[u] is null) pending.Push((u, false));
                    continue;
                }

                Reach reach = reaches[c];
                double[] distances = new double[reach.Nodes.Length];
                for (int k = 0; k < reach.Nodes.Length; k++)
                {
                    if (!meets[c][k]) continue;
                    distances[k] = k > 0 ? distances[k - 1] + Distance(grid, reach.Nodes[k - 1], reach.Nodes[k])
                        : upstream[c].Where(u => carved(u) && meets[u].Length > 0 && meets[u][^1]).Select(u => entry[u][^1]).DefaultIfEmpty(0).Max();
                }

                entry[c] = distances;
            }
        }

        return entry;
    }

    internal static double Distance(MapGrid grid, int a, int b) => Math.Sqrt(Square(grid.X(a) - grid.X(b)) + Square(grid.Z(a) - grid.Z(b)));

    /// <summary>A reach's plan: the nodes on a run long enough to be a canyon, their fade, the land about them and the re-grading.</summary>
    private static CanyonPlan? PlanReach(WorldMap continent, MapDrainage drainage, Reach reach, bool[] meets, double[] entry, double[] exit, double[] exitSurface, bool side)
    {
        MapGrid grid = drainage.Grid;
        int count = reach.Nodes.Length;
        // The nodes on a run through the rule's country long enough to be a canyon, measured along the river across confluences.
        bool[] inRun = [.. Enumerable.Range(0, count).Select(k => meets[k] && entry[k] + exit[k] >= LeastRunMetres)];
        if (!inRun.Any(on => on)) return null;
        double[] taper = new double[count], plateau = new double[count], lowered = new double[count];
        for (int k = 0; k < count; k++)
        {
            if (!inRun[k]) continue;
            int node = reach.Nodes[k];
            double surface = drainage.ElevationAt(node);
            // The re-graded floor climbs upstream from where the river leaves the high country; faded in where it enters it, never at a confluence.
            double floor = Math.Min(surface, exitSurface[k] + (FloorGradient * exit[k]));
            taper[k] = WorldMap.Smooth(Math.Clamp(entry[k] / TaperMetres, 0, 1));
            plateau[k] = Plateau(continent, grid.X(node), grid.Z(node));
            lowered[k] = (surface - floor) * taper[k];
        }

        return new(reach.Id, side, inRun, taper, plateau, lowered);
    }

    /// <summary>
    /// A planned reach's canyon on the final drainage: its depth at each node from the land about it down to the final river,
    /// and its centreline the final shaped river (whose meander follows its final slope), its floor at that river's banks.
    /// </summary>
    private static PlacedCanyon? Shape(WorldMap continent, MapDrainage drainage, ContinentDesign? design, CanyonPlan plan)
    {
        MapGrid grid = drainage.Grid;
        Reach reach = drainage.Network.Reaches[plan.Reach];
        int count = reach.Nodes.Length;
        double[] along = new double[count];
        for (int k = 1; k < count; k++) along[k] = along[k - 1] + Distance(grid, reach.Nodes[k - 1], reach.Nodes[k]);
        double[] depth = new double[count];
        for (int k = 0; k < count; k++)
            if (plan.InRun[k]) depth[k] = Math.Min(DeepestMetres, Math.Max(0, plan.Plateau[k] - drainage.ElevationAt(reach.Nodes[k]))) * plan.Taper[k];

        RiverPoint[] shaped = drainage.Shaped(reach.Id);
        if (shaped.Length < 2) return null;
        // Each shaped point takes the depth of the node at its share of the way along the reach.
        double total = along[^1];
        double[] shapedAlong = new double[shaped.Length];
        for (int s = 1; s < shaped.Length; s++)
            shapedAlong[s] = shapedAlong[s - 1] + Math.Sqrt(Square(shaped[s].X - shaped[s - 1].X) + Square(shaped[s].Z - shaped[s - 1].Z));
        List<int> picks = Thin(shaped);
        CanyonPoint[] points = [.. picks.Select(s =>
        {
            double at = shapedAlong[^1] > 0 ? shapedAlong[s] / shapedAlong[^1] * total : 0;
            int found = Array.BinarySearch(along, at);
            int k = Math.Clamp(found >= 0 ? found : ~found - 1, 0, count - 2);
            double t = along[k + 1] > along[k] ? Math.Clamp((at - along[k]) / (along[k + 1] - along[k]), 0, 1) : 0;
            return Point(continent, design, shaped[s], depth[k] + ((depth[k + 1] - depth[k]) * t));
        })];

        // Keep the run deep enough to be a canyon, with a point either side at no depth so the cut closes at its ends.
        int head = Array.FindIndex(points, p => p.Depth >= ShallowestMetres), tail = Array.FindLastIndex(points, p => p.Depth >= ShallowestMetres);
        if (head < 0 || tail <= head) return null;
        int from = Math.Max(0, head - 1), to = Math.Min(points.Length - 1, tail + 1);
        CanyonPoint[] kept = points[from..(to + 1)];
        if (from < head) kept[0] = kept[0] with { Depth = 0 };
        if (to > tail) kept[^1] = kept[^1] with { Depth = 0 };
        double length = 0, deepest = 0, sum = 0;
        for (int p = 1; p < kept.Length; p++)
        {
            double segment = Math.Sqrt(Square(kept[p].X - kept[p - 1].X) + Square(kept[p].Z - kept[p - 1].Z));
            length += segment;
            sum += segment * (kept[p].Depth + kept[p - 1].Depth) / 2;
            deepest = Math.Max(deepest, kept[p].Depth);
        }

        if (length <= 0) return null;
        CanyonPoint middle = kept[kept.Length / 2];
        return new(new Canyon(reach.Id, kept), length, deepest, sum / length, middle.X, middle.Z, plan.Side);
    }

    /// <summary>The shaped river's points a canyon's centreline keeps (<see cref="PointStride"/>): its ends, and enough between to follow it.</summary>
    internal static List<int> Thin(RiverPoint[] shaped)
    {
        List<int> kept = [0];
        int from = 0;
        while (from < shaped.Length - 1)
        {
            int to = from + 1;
            while (to + 1 < shaped.Length && to + 1 - from <= PointStride && Follows(shaped, from, to + 1)) to++;
            kept.Add(to);
            from = to;
        }

        return kept;
    }

    /// <summary>Whether the straight line between two shaped points follows the river between them, across and in its surface.</summary>
    private static bool Follows(RiverPoint[] shaped, int from, int to)
    {
        RiverPoint a = shaped[from], b = shaped[to];
        double dx = b.X - a.X, dz = b.Z - a.Z, lengthSquared = (dx * dx) + (dz * dz);
        for (int k = from + 1; k < to; k++)
        {
            RiverPoint p = shaped[k];
            double t = lengthSquared > 0 ? Math.Clamp((((p.X - a.X) * dx) + ((p.Z - a.Z) * dz)) / lengthSquared, 0, 1) : 0;
            double across = Math.Sqrt(Square(p.X - a.X - (dx * t)) + Square(p.Z - a.Z - (dz * t)));
            double surface = a.Surface + ((b.Surface - a.Surface) * t);
            if (across > ThinAcross || Math.Abs(p.Surface - surface) > ThinSurface) return false;
        }

        return true;
    }

    /// <summary>A canyon point on a river point: its floor at the river's banks, wide enough for its channel and banks.</summary>
    internal static CanyonPoint Point(WorldMap continent, ContinentDesign? design, RiverPoint river, double depth) =>
        new(river.X, river.Z, river.Surface + WorldMap.BankFreeboard, depth,
            Math.Max(LeastFloorHalfWidth, river.HalfWidth + RiverShaping.Water.Bank(river.HalfWidth) + FloorMargin), Lithology.At(continent, river.X, river.Z, design).Kind);

    /// <summary>The land about a point: the highest smooth ground a probe's distance either way.</summary>
    internal static double Plateau(WorldMap continent, double x, double z)
    {
        double highest = continent.Broad(x, z).Elevation;
        for (int d = 0; d < PlateauProbes; d++)
        {
            double angle = d * Math.PI * 2 / PlateauProbes;
            double px = x + (Math.Cos(angle) * PlateauProbeMetres), pz = z + (Math.Sin(angle) * PlateauProbeMetres);
            if (continent.Contains(px, pz)) highest = Math.Max(highest, continent.Broad(px, pz).Elevation);
        }

        return highest;
    }

    private static double Square(double v) => v * v;
}
