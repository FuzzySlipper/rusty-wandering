using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// The canyon layer (#11227): a canyon's cross-section climbs to its rim in near-vertical cliffs and the bedding's
/// benches, its apron never lowers the ground about it, and cut into a continent's walked ground it leaves a floor at its
/// river and walls a walker meets as a cliff, column to column.
/// </summary>
internal static class CanyonChecks
{
    private const ulong Seed = 19;
    private const double Depth = 150, FloorHalfWidth = 20, Floor = 500;
    /// <summary>A cliff's steepest rise a metre: the profile's smoothstep peaks at one and a half times its mean slope.</summary>
    private const double LeastCliffSlope = 4;
    /// <summary>A canyon's walls in the walked ground must drop at least this share of its depth within this share of it, horizontally.</summary>
    private const double WallDropShare = 0.6, WallRunShare = 0.5;
    /// <summary>Another canyon's cut may stand this much lower than the walked canyon's across its walk, metres.</summary>
    private const double OtherCutSlack = 1;
    /// <summary>The walked check reads a placed canyon at least this deep.</summary>
    private const double WalkedDepth = 60;
    /// <summary>
    /// A canyon's river may stand this far past its floor's edge (the centreline thins the river's points), and its floor this far
    /// off its banks (within a channel's least depth; the thinning holds the surface to 0.05 m, the rest is where a bend's nearest
    /// point and the cut's own differ).
    /// </summary>
    private const double OnFloorSlack = 1.5, FloorSlack = 0.5;
    /// <summary>A reach counts as re-graded to a new slope where its two ends are lowered by more than this much apart.</summary>
    private const double RegradedSlopeMetres = 5;
    private const double FloorTolerance = 1.5;
    /// <summary>How much nearer another point of the river may come to a walk across than the walk's own start, metres.</summary>
    private const double StraightSlack = 3;

    internal static void Profile()
    {
        foreach (RockDefinition kind in RockKinds.All)
        {
            CanyonInfluence canyon = new(0, Floor, Depth, FloorHalfWidth, kind.Kind);
            double end = CanyonProfile.WallEnd(canyon);
            bool monotone = true;
            double steepest = 0, previous = 0;
            int benches = 0;
            bool onBench = false;
            for (double d = 0; d <= end + 5; d += 0.25)
            {
                double rise = CanyonProfile.Rise(canyon, d);
                monotone &= rise >= previous - 1e-9;
                steepest = Math.Max(steepest, (rise - previous) / 0.25);
                bool flat = d > FloorHalfWidth && d < end && Math.Abs(rise - previous) < 1e-9 && rise > 0;
                if (flat && !onBench) benches++;
                onBench = flat;
                previous = rise;
            }

            Check.That(CanyonProfile.Rise(canyon, FloorHalfWidth) == 0 && Math.Abs(CanyonProfile.Rise(canyon, end) - Depth) < 1e-6,
                $"{kind.Name}: the floor is level to its edge and the walls reach the rim");
            Check.That(monotone && steepest >= LeastCliffSlope, $"{kind.Name}: the walls only climb, their cliffs at least {LeastCliffSlope}:1 ({steepest:F1}:1)");
            Check.That(kind.BedContrast > 0 ? benches > 0 : benches == 0, $"{kind.Name}: {(kind.BedContrast > 0 ? "bedded rock steps in benches" : "massive rock stands as one cliff")} ({benches})");
        }

        // The apron never lowers ground beyond the walls that stands below the rim, and the floor is the floor.
        CanyonInfluence sandstone = new(0, Floor, Depth, FloorHalfWidth, RockKind.Sandstone);
        double wallEnd = CanyonProfile.WallEnd(sandstone);
        bool apron = true;
        for (double d = wallEnd; d < CanyonProfile.Reach(sandstone); d += 10)
            for (double ground = Floor; ground <= Floor + Depth; ground += 15)
                apron &= CanyonProfile.Cut(new MapSample(ground, 0.5, 0.2, 0.3, 0.5), sandstone with { Distance = d }).Elevation >= ground;
        Check.That(apron, "a canyon's apron raises the ground about its rim and never lowers it");
        MapSample floor = CanyonProfile.Cut(new MapSample(Floor + 80, 0.5, 0.2, 0.3, 0.5), sandstone with { Distance = FloorHalfWidth / 2 });
        MapSample wall = CanyonProfile.Cut(new MapSample(Floor + 80, 0.5, 0.2, 0.3, 0.5), sandstone with { Distance = FloorHalfWidth + 2 });
        Check.That(floor.Elevation == Floor && floor.CanyonDepth == Depth && floor.CanyonWall == 0, "a canyon's floor stands at its floor");
        Check.That(wall.Rock == 1 && wall.Detail == 0 && wall.CanyonWall == 1, "a canyon's cliffs are bare stone with no walked relief");
        // A bench is no rock of its own (#11246), as the floor is not, so its level top takes its climate's ground; its cliffs stay stone.
        (double step, double cliff, double benchRun) = CanyonProfile.Steps(RockKind.Sandstone, Depth);
        MapSample bench = CanyonProfile.Cut(new MapSample(Floor + Depth, 0.5, 0.2, 0.3, 0.5), sandstone with { Distance = FloorHalfWidth + cliff + (benchRun / 2) });
        MapSample nextCliff = CanyonProfile.Cut(new MapSample(Floor + Depth, 0.5, 0.2, 0.3, 0.5), sandstone with { Distance = FloorHalfWidth + cliff + benchRun + (cliff / 2) });
        Check.That(CanyonProfile.OnBench(sandstone, FloorHalfWidth + cliff + (benchRun / 2)) && bench.Rock == 0 && bench.Detail == 0
            && bench.CanyonWall == 1 && Math.Abs(bench.Elevation - (Floor + step)) < 1e-9,
            $"a canyon's bench is level at its step ({bench.Elevation - Floor:F1} m) and bare of rock ({bench.Rock})");
        Check.That(!CanyonProfile.OnBench(sandstone, FloorHalfWidth + cliff + benchRun + (cliff / 2)) && nextCliff.Rock == 1
            && !CanyonProfile.OnBench(sandstone, FloorHalfWidth / 2) && !CanyonProfile.OnBench(sandstone, wallEnd + 1),
            "the cliff above a bench, the floor and the ground beyond the rim are not benches");
    }

    /// <summary>
    /// The golden continent's placed canyons against its final rivers (R11227-1): every canyon is resolved from its reach's river
    /// as finally re-graded and shaped, so that river runs on the canyon's floor (its channel inside the floor, the floor at its
    /// banks) - side canyons at their confluences and reaches whose re-grading changed their slope included. Then one deep
    /// canyon read through the walked ground: a floor at its river and walls a walker meets as a cliff, column to column.
    /// </summary>
    internal static void Walked()
    {
        TerrainConfiguration configuration = new(Seed, MapScale.DefaultContinentalSize);
        WorldMap map = WorldMapGenerator.Generate(configuration);
        MapRegions regions = MapRegions.For(map);
        MapDrainage drainage = regions.Drainage;
        IReadOnlyList<PlacedCanyon> placed = drainage.PlacedCanyons;
        Check.That(placed.Count > 0 && placed.Any(c => c.Side), $"the canyon rule places canyons and side canyons on the golden continent ({placed.Count})");

        int checkedPoints = 0, offFloor = 0, floorOff = 0, regradedSlope = 0;
        double worstOff = 0, worstFloor = 0;
        foreach (PlacedCanyon canyon in placed)
        {
            // The river's stretch the canyon covers: its centreline points are the final river's own, so its ends are found exactly.
            RiverPoint[] shaped = drainage.Shaped(canyon.Canyon.Reach);
            CanyonPoint first = canyon.Canyon.Points[0], last = canyon.Canyon.Points[^1];
            int from = Array.FindIndex(shaped, p => p.X == first.X && p.Z == first.Z), to = Array.FindIndex(shaped, p => p.X == last.X && p.Z == last.Z);
            if (from < 0 || to < from) { offFloor++; worstOff = double.PositiveInfinity; continue; }
            foreach (RiverPoint river in shaped[from..(to + 1)])
            {
                // Against the centreline's nearest point: the ground is the union of every segment's cut, but whether this river
                // runs on this canyon's floor is a question of the floor beside it.
                if (Nearest(canyon.Canyon.Points, river.X, river.Z) is not CanyonInfluence cut || cut.Depth <= 0) continue;
                checkedPoints++;
                double outside = cut.Distance + river.HalfWidth - cut.FloorHalfWidth;
                if (outside > OnFloorSlack) { offFloor++; worstOff = Math.Max(worstOff, outside); }
                double floorGap = Math.Abs(cut.Floor - (river.Surface + WorldMap.BankFreeboard));
                if (floorGap > FloorSlack) { floorOff++; worstFloor = Math.Max(worstFloor, floorGap); }
            }
        }

        foreach (CanyonPlan plan in drainage.CanyonPlans)
            if (plan.Lowered.Length > 1 && Math.Abs(plan.Lowered[0] - plan.Lowered[^1]) > RegradedSlopeMetres) regradedSlope++;
        Check.That(checkedPoints > 0 && offFloor == 0,
            $"every canyon's final river runs on its floor ({offFloor} of {checkedPoints} river points off it, worst {worstOff:F1} m; {regradedSlope} reaches re-graded to a new slope, {placed.Count(c => c.Side)} side canyons)");
        Check.That(floorOff == 0, $"every canyon's floor stands at its final river's banks ({floorOff} of {checkedPoints} off by more than {FloorSlack} m, worst {worstFloor:F2} m)");
        Check.That(regradedSlope > 0, "some canyon reaches are re-graded to a new slope, so the check covers them");

        // One deep canyon through the walked ground, on a straight stretch: a walk across from it stays nearest its own point
        // of the river all the way to the rim, so no other bend of a meandering river cuts across the walk.
        TerrainRecipe recipe = configuration.CreateRecipe(EngineTerrainDraws.Shared, map);
        (CanyonPoint At, double AcrossX, double AcrossZ, PlacedCanyon Canyon)? straight = null;
        foreach (PlacedCanyon canyon in placed.Where(c => !c.Side && c.DeepestMetres >= WalkedDepth).OrderByDescending(c => c.DeepestMetres))
        {
            CanyonPoint[] points = canyon.Canyon.Points;
            for (int s = 1; s < points.Length - 1 && straight is null; s++)
            {
                CanyonPoint a = points[s], b = points[s + 1];
                if (a.Depth < WalkedDepth) continue;
                double length = Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Z - a.Z) * (b.Z - a.Z)));
                (double ax, double az) = (-(b.Z - a.Z) / length, (b.X - a.X) / length);
                double walk = CanyonProfile.WallEnd(new CanyonInfluence(0, a.Floor, a.Depth, a.FloorHalfWidth, a.Rock)) + 2;
                // ...and where no other canyon's cut (a side canyon, a neighbouring reach) lies lower than this one's across the walk.
                bool clear = true;
                for (double d = 0; d <= walk && clear; d += 4)
                {
                    double x = a.X + (ax * d), z = a.Z + (az * d);
                    clear = points.All(p => Math.Sqrt(((p.X - x) * (p.X - x)) + ((p.Z - z) * (p.Z - z))) >= d - StraightSlack);
                    if (clear && regions.Canyons.At(x, z) is CanyonInfluence any && Nearest(points, x, z) is CanyonInfluence own)
                        clear = any.Floor + CanyonProfile.Rise(any, any.Distance) >= own.Floor + CanyonProfile.Rise(own, own.Distance) - OtherCutSlack;
                }

                if (clear) straight = (a, ax, az, canyon);
            }

            if (straight is not null) break;
        }

        Check.That(straight is not null, $"a canyon at least {WalkedDepth} m deep has a straight stretch to walk across");
        if (straight is not { } chosen) return;
        CanyonPoint at = chosen.At;
        CanyonInfluence here = regions.Canyons.At(at.X, at.Z)!.Value;
        double wallEnd = CanyonProfile.WallEnd(here);
        double floorGround = recipe.ContinuousHeightAt((long)Math.Floor(at.X + (chosen.AcrossX * (here.FloorHalfWidth - 2))), (long)Math.Floor(at.Z + (chosen.AcrossZ * (here.FloorHalfWidth - 2))));
        Check.That(Math.Abs(floorGround - at.Floor) < FloorTolerance, $"the walked floor stands at the canyon's floor ({floorGround:F1} m on a floor at {at.Floor:F1} m)");
        double steepest = 0, previous = floorGround, rimGround = floorGround;
        int wallColumns = 0;
        for (double d = here.FloorHalfWidth; d <= wallEnd + 2; d += 1)
        {
            long x = (long)Math.Floor(at.X + (chosen.AcrossX * d)), z = (long)Math.Floor(at.Z + (chosen.AcrossZ * d));
            double ground = recipe.ContinuousHeightAt(x, z);
            steepest = Math.Max(steepest, ground - previous);
            previous = ground;
            rimGround = Math.Max(rimGround, ground);
            if (recipe.Geography(x, z).CanyonWall == 1) wallColumns++;
        }

        Check.That(rimGround - floorGround >= here.Depth * WallDropShare, $"the walked ground climbs {rimGround - floorGround:F0} m of a {here.Depth:F0} m canyon from floor to rim over {wallEnd - here.FloorHalfWidth:F0} m");
        Check.That(steepest >= LeastCliffSlope && wallColumns > 0, $"the walls rise up to {steepest:F1} m between neighbouring walked columns ({wallColumns} wall columns)");
        Console.WriteLine(FormattableString.Invariant($"canyon on reach {chosen.Canyon.Canyon.Reach} at {at.X:F0},{at.Z:F0}: depth {here.Depth:F0} m, floor {floorGround:F1} m, rim {rimGround:F1} m, steepest {steepest:F1} m/m, wall run {wallEnd - here.FloorHalfWidth:F0} m; {checkedPoints} river points on their floors"));
    }

    /// <summary>The nearest point of a canyon's centreline to a point: its distance there, and the floor, depth and floor half-width interpolated along the segment.</summary>
    private static CanyonInfluence? Nearest(CanyonPoint[] points, double x, double z)
    {
        CanyonInfluence? best = null;
        for (int s = 0; s + 1 < points.Length; s++)
        {
            CanyonPoint a = points[s], b = points[s + 1];
            double dx = b.X - a.X, dz = b.Z - a.Z, lengthSquared = (dx * dx) + (dz * dz);
            double t = lengthSquared > 0 ? Math.Clamp((((x - a.X) * dx) + ((z - a.Z) * dz)) / lengthSquared, 0, 1) : 0;
            double distance = Math.Sqrt(((x - a.X - (dx * t)) * (x - a.X - (dx * t))) + ((z - a.Z - (dz * t)) * (z - a.Z - (dz * t))));
            if (best is { } found && distance >= found.Distance) continue;
            best = new CanyonInfluence(distance, a.Floor + ((b.Floor - a.Floor) * t), a.Depth + ((b.Depth - a.Depth) * t),
                a.FloorHalfWidth + ((b.FloorHalfWidth - a.FloorHalfWidth) * t), a.Rock);
        }

        return best;
    }
}
