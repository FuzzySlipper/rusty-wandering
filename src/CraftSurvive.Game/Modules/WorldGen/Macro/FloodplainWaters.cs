using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>What a still water beside the great river is (#11426).</summary>
internal enum FloodplainWaterKind
{
    /// <summary>A loop the trunk has cut off: a crescent lake of still water standing apart on its floodplain.</summary>
    Oxbow,

    /// <summary>A side arm open to the trunk at its mouth and closed upstream: still water that rises and falls with the river.</summary>
    Backwater,
}

/// <summary>
/// One still water on the great river's floodplain: its centreline with the water's half-width at each point (metres), its
/// depth, the trunk reach it lies by (a backwater opens off it, and an oxbow freezes and thaws as it does), and the trunk's
/// surface there.
/// </summary>
internal sealed record FloodplainWater(int Id, FloodplainWaterKind Kind, IReadOnlyList<FloodplainWater.Point> Line, double Depth, int Reach,
    double JoinSurface)
{
    internal readonly record struct Point(double X, double Z, double HalfWidth, double Along);

    /// <summary>The middle of its line, where it is surely water.</summary>
    internal Point Middle => Line[Line.Count / 2];

    /// <summary>Its open water's area (km²), what a wind's fetch over it is reckoned from.</summary>
    internal double AreaSquareKilometres { get; } = Area(Line);

    /// <summary>The ground it shapes, water and banks: what must be drawn again when it freezes or thaws.</summary>
    internal (double MinX, double MinZ, double MaxX, double MaxZ) Bounds { get; } = Extent(Line);

    private static double Area(IReadOnlyList<Point> line)
    {
        double area = 0;
        for (int k = 1; k < line.Count; k++)
            area += Math.Sqrt(((line[k].X - line[k - 1].X) * (line[k].X - line[k - 1].X)) + ((line[k].Z - line[k - 1].Z) * (line[k].Z - line[k - 1].Z)))
                * (line[k].HalfWidth + line[k - 1].HalfWidth);
        return area / 1e6;
    }

    private static (double, double, double, double) Extent(IReadOnlyList<Point> line)
    {
        double reach = line.Max(p => p.HalfWidth) + FloodplainWaters.ShapedMetres;
        return (line.Min(p => p.X) - reach, line.Min(p => p.Z) - reach, line.Max(p => p.X) + reach, line.Max(p => p.Z) + reach);
    }
}

/// <summary>
/// The great river's floodplain waters (#11426): oxbow lakes, the loops its trunk has cut off, and backwaters, side arms open to
/// it at their mouths. They are laid along the trunk's walked course where its valley floor runs, clear of the trunk's own
/// banks, of every other river, of the map's lakes and of the settlements' sites, and drawn over the walked ground as the
/// rivers are: each a flat water a little below the lowest of the floodplain along and beside it, so its banks stand over its
/// water however the land falls across it, an oxbow a lake of its own and a backwater the trunk's water, with no current.
/// </summary>
internal sealed class FloodplainWaters
{
    /// <summary>A candidate is looked for every this far along the trunk (m), drawn between the two.</summary>
    private const double LeastSpacing = 2_500, MostSpacing = 6_000;

    /// <summary>Of the candidates, this share are oxbows first, the rest backwaters; one that will not fit as its kind is tried as the other.</summary>
    private const double OxbowShare = 0.5;

    /// <summary>Waters lie where the great river's valley floor weighs at least this.</summary>
    private const double LeastFloorWeight = 0.5;

    /// <summary>No water within this of the sea's level (m): the estuary's banks are the tide's.</summary>
    private const double LeastSurfaceOverSea = 2;

    /// <summary>An oxbow's radius in trunk half-widths, at least <see cref="LeastOxbowRadius"/> (m); its gap from the trunk's banks likewise.</summary>
    private const double LeastOxbowRadiusWidths = 5, MostOxbowRadiusWidths = 9, LeastOxbowRadius = 150;

    private const double LeastGapWidths = 1, MostGapWidths = 3;

    /// <summary>The part of the loop the trunk cut through, facing it (degrees).</summary>
    private const double LeastOpening = 70, MostOpening = 120;

    /// <summary>The water's half-width in trunk half-widths; an oxbow narrows toward its two cut ends over this share of its length.</summary>
    private const double LeastWaterWidths = 0.35, MostWaterWidths = 0.6, EndTaper = 0.15;

    /// <summary>The water's depth (m).</summary>
    private const double LeastDepth = 1.5, MostDepth = 3;

    /// <summary>A backwater leaves the trunk at this angle (degrees) for its first leg, then curls to run upstream beside it (m).</summary>
    private const double LeastBackwaterAngle = 30, MostBackwaterAngle = 55;

    private const double LeastFirstLeg = 200, MostFirstLeg = 450, LeastSecondLeg = 250, MostSecondLeg = 800;

    /// <summary>A backwater narrows from this share of the trunk's half-width at its mouth to that one at its closed end.</summary>
    private const double BackwaterMouthWidths = 0.6, BackwaterEndWidths = 0.25;

    /// <summary>The line's points are this far apart (m).</summary>
    private const double Step = 25;

    /// <summary>Keep this far clear of any other river's banks, the trunk's and other waters' (m).</summary>
    private const double Margin = 20;

    /// <summary>Keep this far from a settlement's chosen site and from where it is seated on its bank (m): its town and the ground it is levelled on.</summary>
    internal const double SiteClearance = 2_500;

    /// <summary>
    /// The water stands this far below the lowest of the floodplain along and beside it (m), so its banks stand over it; a
    /// backwater's, never over the trunk's surface where it opens, comes down to it from that over the first this many metres.
    /// </summary>
    internal const double Drop = 1, MouthEase = 150;

    /// <summary>A bank eases from the water's edge back to the land over this, local relief staying off it, and comes back over twice that beyond (m).</summary>
    private const double BankWidth = 8;

    /// <summary>How far beyond a water's edge it shapes the ground: its bank and the quiet beyond (m).</summary>
    internal const double ShapedMetres = 3 * BankWidth;

    /// <summary>The lookup's cell (m).</summary>
    private const double CellSize = 256;

    private const ulong Salt = 0x3C6EF372FE94F82BUL;

    internal static FloodplainWaters Empty { get; } = new([], (_, _) => double.NaN);

    private readonly Dictionary<long, (int Water, int Segment)[]> cells = [];

    /// <summary>Each water's level, taken from the walked land about it when it is first drawn.</summary>
    private readonly Lazy<double>[] levels;

    /// <param name="land">The walked ground before the rivers are drawn, off the map no land (NaN).</param>
    private FloodplainWaters(IReadOnlyList<FloodplainWater> waters, Func<double, double, double> land)
    {
        Waters = waters;
        levels = [.. waters.Select(water => new Lazy<double>(() => Level(water, land), LazyThreadSafetyMode.ExecutionAndPublication))];
        Dictionary<long, List<(int, int)>> building = [];
        foreach (FloodplainWater water in waters)
            for (int s = 0; s + 1 < water.Line.Count; s++)
            {
                FloodplainWater.Point a = water.Line[s], b = water.Line[s + 1];
                double reach = Math.Max(a.HalfWidth, b.HalfWidth) + ShapedMetres;
                long x0 = Cell(Math.Min(a.X, b.X) - reach), x1 = Cell(Math.Max(a.X, b.X) + reach);
                long z0 = Cell(Math.Min(a.Z, b.Z) - reach), z1 = Cell(Math.Max(a.Z, b.Z) + reach);
                for (long cz = z0; cz <= z1; cz++)
                for (long cx = x0; cx <= x1; cx++)
                {
                    if (!building.TryGetValue(Key(cx, cz), out List<(int, int)>? list)) building[Key(cx, cz)] = list = [];
                    list.Add((water.Id, s));
                }
            }

        foreach ((long key, List<(int, int)> list) in building) cells[key] = [.. list];
    }

    /// <summary>The waters, oxbows and backwaters together, by id.</summary>
    internal IReadOnlyList<FloodplainWater> Waters { get; }

    internal IEnumerable<FloodplainWater> Oxbows => Waters.Where(water => water.Kind == FloodplainWaterKind.Oxbow);

    internal IEnumerable<FloodplainWater> Backwaters => Waters.Where(water => water.Kind == FloodplainWaterKind.Backwater);

    /// <summary>The walked geography with a floodplain water drawn over it, where one reaches: <paramref name="shaped"/> is the sample with the rivers drawn.</summary>
    internal MapSample Shape(MapSample shaped, double x, double z)
    {
        if (shaped.InRiver || Nearest(x, z) is not (FloodplainWater best, var near) || near.Distance >= near.HalfWidth + ShapedMetres) return shaped;
        double level = levels[best.Id].Value;
        if (best.Kind == FloodplainWaterKind.Backwater) level += (best.JoinSurface - level) * (1 - Ease(0, MouthEase, near.Along));
        // On land that has fallen to the sea's level the water is the sea's, and a water whose level would stand over the
        // walked ground about it (a channel's bank) draws nothing.
        if (level < GenerationConstants.WaterLevel + Drop || level > shaped.Elevation + Drop) return shaped;
        double quiet = Ease(near.HalfWidth + BankWidth, near.HalfWidth + ShapedMetres, near.Distance);
        if (near.Distance >= near.HalfWidth)
        {
            double bank = Ease(near.HalfWidth, near.HalfWidth + BankWidth, near.Distance);
            return shaped with { Elevation = Math.Min(shaped.Elevation, level + ((shaped.Elevation - level) * bank)), Detail = shaped.Detail * quiet };
        }

        double across = near.Distance / near.HalfWidth;
        double bed = Math.Max(GenerationConstants.MinimumTerrainHeight, level - (best.Depth * (1 - (across * across))));
        MapSample cut = shaped with { Elevation = Math.Min(shaped.Elevation, bed), Rock = 0, Detail = 0 };
        return best.Kind == FloodplainWaterKind.Oxbow
            ? cut with { LakeSurface = Math.Max(level, cut.LakeSurface) }
            : cut with { RiverSurface = level, RiverReach = best.Reach, RiverFlowX = 0, RiverFlowZ = 0 };
    }

    /// <summary>The floodplain water a world point lies in, or null where it lies in none (its banks are not in it).</summary>
    internal FloodplainWater? WaterAt(double x, double z) =>
        Nearest(x, z) is (FloodplainWater water, var near) && near.Distance < near.HalfWidth ? water : null;

    /// <summary>The water whose edge a point lies furthest inside (or nearest outside), with the point's distance from its line, its half-width and how far along it.</summary>
    private (FloodplainWater Water, (double Distance, double HalfWidth, double Along) Near)? Nearest(double x, double z)
    {
        if (cells.Count == 0 || !cells.TryGetValue(Key(Cell(x), Cell(z)), out (int Water, int Segment)[]? entries)) return null;
        FloodplainWater? best = null;
        (double Distance, double HalfWidth, double Along) near = (double.MaxValue, 0, 0);
        foreach ((int w, int s) in entries)
        {
            FloodplainWater water = Waters[w];
            FloodplainWater.Point a = water.Line[s], b = water.Line[s + 1];
            double dx = b.X - a.X, dz = b.Z - a.Z, lengthSquared = (dx * dx) + (dz * dz);
            double t = lengthSquared > 0 ? Math.Clamp((((x - a.X) * dx) + ((z - a.Z) * dz)) / lengthSquared, 0, 1) : 0;
            double distance = Math.Sqrt(Square(x - a.X - (dx * t)) + Square(z - a.Z - (dz * t)));
            double halfWidth = a.HalfWidth + ((b.HalfWidth - a.HalfWidth) * t);
            // Rank by how far inside its water the point is, so where two reach, the nearer's water wins.
            if (distance - halfWidth >= near.Distance - near.HalfWidth) continue;
            best = water;
            near = (distance, halfWidth, a.Along + ((b.Along - a.Along) * t));
        }

        return best is null ? null : (best, near);
    }

    /// <summary>The great river's floodplain waters on a continent's walked drainage; none where there is no great river.</summary>
    /// <param name="land">The walked ground before the rivers are drawn, from which each water's level is taken; off the map NaN.</param>
    internal static FloodplainWaters Build(WorldMap map, MapDrainage drainage, Func<double, double, double> land)
    {
        if (GreatRiverTrunk.For(map) is not GreatRiverTrunk trunk) return Empty;
        GreatRiverCourse course = trunk.Course;
        double radius = map.Radius;
        ulong seed = map.Configuration.GeographyNoiseSeed ^ Salt;
        Waterways network = drainage.Network;
        // A town is chosen off its river and seated on the bank nearest it, so both places are kept clear.
        IReadOnlyList<Settlement> chosen = Settlements.Choose(map, ContinentDesign.For(map.Configuration.Size), drainage);
        IReadOnlyList<(double X, double Z)> sites = [.. chosen.Select(site => (site.X, site.Z)),
            .. chosen.Select(site => Settlements.Seat(site, drainage.Shaped(site.Reach))).Select(seat => (seat.X, seat.Z))];
        HashSet<int> stem = [.. trunk.Stem.Select(reach => reach.Id)];

        // The trunk's walked course from head to mouth, each point with its reach.
        List<(RiverPoint Point, int Reach)> line = [];
        foreach (Reach reach in trunk.Stem.Reverse())
        {
            if (reach.Channel == ChannelType.Estuary) continue;
            foreach (RiverPoint point in drainage.Shaped(reach.Id)) line.Add((point, reach.Id));
        }

        List<FloodplainWater> waters = [];
        double next = 0, along = 0;
        int candidate = 0;
        for (int k = 3; k + 3 < line.Count; k++)
        {
            along += Math.Sqrt(Square(line[k].Point.X - line[k - 1].Point.X) + Square(line[k].Point.Z - line[k - 1].Point.Z));
            if (along < next) continue;
            next = along + Between(seed, candidate, 0, LeastSpacing, MostSpacing);
            candidate++;
            RiverPoint at = line[k].Point;
            if (course.FloorWeight(at.X / radius, at.Z / radius) < LeastFloorWeight || at.Surface < GenerationConstants.WaterLevel + LeastSurfaceOverSea) continue;
            // Downstream along the course, and across it.
            double tx = line[k + 3].Point.X - line[k - 3].Point.X, tz = line[k + 3].Point.Z - line[k - 3].Point.Z, tl = Math.Sqrt((tx * tx) + (tz * tz));
            if (tl == 0) continue;
            (tx, tz) = (tx / tl, tz / tl);
            bool oxbowFirst = MapNoise.Unit(seed, candidate, 1) < OxbowShare;
            int firstSide = MapNoise.Unit(seed, candidate, 2) < 0.5 ? 1 : -1;
            bool laid = false;
            foreach (bool oxbow in (bool[])[oxbowFirst, !oxbowFirst])
            foreach (int side in (int[])[firstSide, -firstSide])
            {
                if (laid) break;
                IReadOnlyList<FloodplainWater.Point> drawn = oxbow
                    ? Oxbow(seed, candidate, at, tx, tz, side)
                    : Backwater(seed, candidate, at, tx, tz, side);
                double clearFrom = oxbow ? 0 : at.HalfWidth + RiverShaping.Water.Bank(at.HalfWidth) + Margin + drawn[0].HalfWidth;
                if (!Clear(map, drainage, network, course, sites, stem, waters, drawn, clearFrom)) continue;
                waters.Add(new(waters.Count, oxbow ? FloodplainWaterKind.Oxbow : FloodplainWaterKind.Backwater, drawn,
                    Between(seed, candidate, 3, LeastDepth, MostDepth), line[k].Reach, at.Surface));
                laid = true;
            }
        }

        return new(waters, land);
    }

    /// <summary>
    /// A water's level: <see cref="Drop"/> below the lowest land along its line and on both sides at its bank's foot, so it
    /// lies flat and every bank stands over it; a backwater's never over the trunk's surface where it opens.
    /// </summary>
    private static double Level(FloodplainWater water, Func<double, double, double> land)
    {
        IReadOnlyList<FloodplainWater.Point> line = water.Line;
        double lowest = double.PositiveInfinity;
        for (int k = 0; k < line.Count; k++)
        {
            FloodplainWater.Point p = line[k], before = line[Math.Max(0, k - 1)], after = line[Math.Min(line.Count - 1, k + 1)];
            double tx = after.X - before.X, tz = after.Z - before.Z, tl = Math.Sqrt((tx * tx) + (tz * tz));
            if (tl == 0) continue;
            foreach (double offset in (double[])[0, -(p.HalfWidth + BankWidth), p.HalfWidth + BankWidth])
            {
                double ground = land(p.X - (tz / tl * offset), p.Z + (tx / tl * offset));
                if (double.IsFinite(ground)) lowest = Math.Min(lowest, ground);
            }
        }

        double level = lowest - Drop;
        return water.Kind == FloodplainWaterKind.Backwater ? Math.Min(level, water.JoinSurface) : level;
    }

    /// <summary>An oxbow: a crescent beyond the trunk's bank on one side, open toward it where the trunk cut through.</summary>
    private static IReadOnlyList<FloodplainWater.Point> Oxbow(ulong seed, int candidate, RiverPoint at, double tx, double tz, int side)
    {
        double ring = Math.Max(LeastOxbowRadius, at.HalfWidth * Between(seed, candidate, 4, LeastOxbowRadiusWidths, MostOxbowRadiusWidths));
        double water = at.HalfWidth * Between(seed, candidate, 5, LeastWaterWidths, MostWaterWidths);
        double gap = at.HalfWidth + RiverShaping.Water.Bank(at.HalfWidth) + Margin + (at.HalfWidth * Between(seed, candidate, 6, LeastGapWidths, MostGapWidths));
        (double nx, double nz) = (-tz * side, tx * side);
        (double cx, double cz) = (at.X + (nx * (gap + ring + water)), at.Z + (nz * (gap + ring + water)));
        double toward = Math.Atan2(-nz, -nx), opening = Between(seed, candidate, 7, LeastOpening, MostOpening) * Math.PI / 180;
        double sweep = (2 * Math.PI) - opening;
        int count = Math.Max(8, (int)Math.Ceiling(sweep * ring / Step));
        List<FloodplainWater.Point> points = [];
        for (int i = 0; i <= count; i++)
        {
            double share = (double)i / count, angle = toward + (opening / 2) + (sweep * share);
            double taper = 0.5 + (0.5 * WorldMap.Smooth(Math.Clamp(Math.Min(share, 1 - share) / EndTaper, 0, 1)));
            points.Add(new(cx + (ring * Math.Cos(angle)), cz + (ring * Math.Sin(angle)), water * taper, sweep * ring * share));
        }

        return points;
    }

    /// <summary>A backwater: from the trunk's channel out at an angle upstream, then curling to run upstream beside it, closed at its end.</summary>
    private static IReadOnlyList<FloodplainWater.Point> Backwater(ulong seed, int candidate, RiverPoint at, double tx, double tz, int side)
    {
        double angle = Between(seed, candidate, 8, LeastBackwaterAngle, MostBackwaterAngle) * Math.PI / 180;
        double first = Between(seed, candidate, 9, LeastFirstLeg, MostFirstLeg), second = Between(seed, candidate, 10, LeastSecondLeg, MostSecondLeg);
        (double nx, double nz) = (-tz * side, tx * side);
        // Upstream, turned away from the trunk toward this side.
        double upstream = Math.Atan2(-tz, -tx), away = Math.Atan2(nz, nx);
        double turn = Math.Atan2(Math.Sin(away - upstream), Math.Cos(away - upstream)) > 0 ? angle : -angle;
        double heading = upstream + turn;
        double x = at.X + (nx * at.HalfWidth * 0.5), z = at.Z + (nz * at.HalfWidth * 0.5), length = first + second;
        int count = Math.Max(4, (int)Math.Ceiling(length / Step));
        List<FloodplainWater.Point> points = [];
        for (int i = 0; i <= count; i++)
        {
            double distance = length * i / count, share = distance / length;
            double width = at.HalfWidth * (BackwaterMouthWidths + ((BackwaterEndWidths - BackwaterMouthWidths) * share));
            points.Add(new(x, z, width, distance));
            // Past the first leg the arm curls back toward running upstream, parallel to the trunk.
            double curl = distance <= first ? 0 : WorldMap.Smooth(Math.Clamp((distance - first) / (second * 0.5), 0, 1));
            double now = upstream + (turn * (1 - curl));
            x += Math.Cos(now) * length / count;
            z += Math.Sin(now) * length / count;
        }

        return points;
    }

    /// <summary>
    /// Whether a drawn water keeps to the valley floor, off the map's lakes and the settlements' sites, and clear of every
    /// river's banks and the waters already laid (a backwater meets the trunk within its first <paramref name="clearFrom"/> metres).
    /// </summary>
    private static bool Clear(WorldMap map, MapDrainage drainage, Waterways network, GreatRiverCourse course, IReadOnlyList<(double X, double Z)> sites,
        HashSet<int> stem, List<FloodplainWater> waters, IReadOnlyList<FloodplainWater.Point> drawn, double clearFrom)
    {
        double radius = map.Radius;
        double x0 = drawn.Min(p => p.X), x1 = drawn.Max(p => p.X), z0 = drawn.Min(p => p.Z), z1 = drawn.Max(p => p.Z);
        foreach (FloodplainWater.Point p in drawn)
        {
            if (!map.Contains(p.X, p.Z) || course.FloorWeight(p.X / radius, p.Z / radius) < LeastFloorWeight || map.LakeAt(p.X, p.Z) is not null) return false;
            if (sites.Any(site => Square(site.X - p.X) + Square(site.Z - p.Z) < SiteClearance * SiteClearance)) return false;
        }

        foreach (FloodplainWater other in waters)
            foreach (FloodplainWater.Point q in other.Line)
                if (q.X >= x0 - CellSize && q.X <= x1 + CellSize && q.Z >= z0 - CellSize && q.Z <= z1 + CellSize)
                    foreach (FloodplainWater.Point p in drawn)
                        if (Square(p.X - q.X) + Square(p.Z - q.Z) < Square(p.HalfWidth + q.HalfWidth + (2 * ShapedMetres) + Margin)) return false;

        double reach = CellSize;
        foreach (int r in drainage.ReachesWithin(x0 - reach, z0 - reach, x1 + reach, z1 + reach))
        {
            bool trunk = stem.Contains(r);
            foreach (RiverPoint q in drainage.Shaped(r))
            {
                double keep = q.HalfWidth + RiverShaping.Water.Bank(q.HalfWidth) + Margin;
                foreach (FloodplainWater.Point p in drawn)
                {
                    if (trunk && p.Along < clearFrom) continue;
                    if (Square(p.X - q.X) + Square(p.Z - q.Z) < Square(keep + p.HalfWidth)) return false;
                }
            }
        }

        return network.Reaches.Count > 0;
    }

    private static double Between(ulong seed, int candidate, int draw, double least, double most) => least + ((most - least) * MapNoise.Unit(seed, candidate, draw));

    private static double Ease(double start, double end, double value) => WorldMap.Smooth(Math.Clamp((value - start) / (end - start), 0, 1));

    private static long Cell(double v) => (long)Math.Floor(v / CellSize);

    private static long Key(long x, long z) => (x << 32) ^ (z & 0xffffffffL);

    private static double Square(double v) => v * v;
}
