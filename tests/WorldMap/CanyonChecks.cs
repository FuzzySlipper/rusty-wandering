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
    private const double TestDepth = 120;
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
        Check.That(wall.Rock == 1 && wall.Detail == 0 && wall.CanyonWall == 1, "a canyon's walls are bare stone with no walked relief");
    }

    /// <summary>A canyon cut along a real reach of the golden continent's walked drainage, read through the walked ground.</summary>
    internal static void Walked()
    {
        TerrainConfiguration configuration = new(Seed, MapScale.DefaultContinentalSize);
        WorldMap map = WorldMapGenerator.Generate(configuration);
        MapRegions regions = MapRegions.For(map);
        PlacedCanyon? deepest = regions.Drainage.PlacedCanyons.Where(c => !c.Side).MaxBy(c => c.LengthMetres);
        Check.That(deepest is not null, "the canyon rule places canyons on the golden continent");
        if (deepest is null) return;

        // The layer alone, on a constant depth along the reach's own (re-graded) river.
        RiverPoint[] river = regions.Drainage.Shaped(deepest.Canyon.Reach);
        CanyonPoint[] points = [.. river.Select(p => new CanyonPoint(p.X, p.Z, p.Surface + WorldMap.BankFreeboard, TestDepth,
            Math.Max(CanyonRule.LeastFloorHalfWidth, p.HalfWidth + MapRivers.Bank(p.HalfWidth) + CanyonRule.FloorMargin), RockKind.Sandstone))];
        // A straight stretch: a walk across from it stays nearest its own point of the river all the way to the rim, so no
        // other bend of a meandering river cuts across the walk.
        double walk = points.Max(p => CanyonProfile.WallEnd(new CanyonInfluence(0, p.Floor, p.Depth, p.FloorHalfWidth, p.Rock))) + 2;
        (RiverPoint At, double AcrossX, double AcrossZ)? straight = null;
        for (int s = river.Length / 4; s < (river.Length * 3 / 4) - 1 && straight is null; s += Math.Max(1, river.Length / 40))
        {
            RiverPoint a = river[s], b = river[s + 1];
            double length = Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Z - a.Z) * (b.Z - a.Z)));
            (double ax, double az) = (-(b.Z - a.Z) / length, (b.X - a.X) / length);
            bool clear = true;
            for (double d = 0; d <= walk && clear; d += 4)
            {
                double x = a.X + (ax * d), z = a.Z + (az * d);
                clear = river.All(p => Math.Sqrt(((p.X - x) * (p.X - x)) + ((p.Z - z) * (p.Z - z))) >= d - StraightSlack);
            }

            if (clear) straight = (a, ax, az);
        }

        Check.That(straight is not null, "the canyon's river has a straight stretch to walk across");
        if (straight is not { } chosen) return;
        RiverPoint at = chosen.At;
        (double acrossX, double acrossZ) = (chosen.AcrossX, chosen.AcrossZ);
        TerrainRecipe recipe = configuration.CreateRecipe(EngineTerrainDraws.Shared, map);
        try
        {
            regions.UseCanyons(new MapCanyons([new Canyon(deepest.Canyon.Reach, points)]));
            CanyonInfluence canyon = regions.Canyons.At(at.X, at.Z)!.Value;
            double wallEnd = CanyonProfile.WallEnd(canyon);
            MapSample centre = regions.Sample(at.X, at.Z);
            Check.That(centre.InRiver && Math.Abs(centre.RiverSurface - at.Surface) < 1e-6, "the canyon's river runs along its floor where it ran before");
            double floorGround = recipe.ContinuousHeightAt((long)Math.Floor(at.X + (acrossX * (canyon.FloorHalfWidth - 2))), (long)Math.Floor(at.Z + (acrossZ * (canyon.FloorHalfWidth - 2))));
            Check.That(Math.Abs(floorGround - (at.Surface + WorldMap.BankFreeboard)) < FloorTolerance, $"the walked floor stands at the river's banks ({floorGround:F1} m by a river at {at.Surface:F1} m)");

            // Walk out across one wall a metre at a time, as the walked columns stand.
            double steepest = 0, previous = floorGround, rimGround = floorGround;
            int wallColumns = 0;
            for (double d = canyon.FloorHalfWidth; d <= wallEnd + 2; d += 1)
            {
                long x = (long)Math.Floor(at.X + (acrossX * d)), z = (long)Math.Floor(at.Z + (acrossZ * d));
                double ground = recipe.ContinuousHeightAt(x, z);
                steepest = Math.Max(steepest, ground - previous);
                previous = ground;
                rimGround = Math.Max(rimGround, ground);
                if (recipe.Geography(x, z).CanyonWall == 1) wallColumns++;
            }

            Check.That(rimGround - floorGround >= TestDepth * WallDropShare && wallEnd - canyon.FloorHalfWidth <= TestDepth / WallRunShare,
                $"the walked ground climbs {rimGround - floorGround:F0} m from floor to rim over {wallEnd - canyon.FloorHalfWidth:F0} m");
            Check.That(steepest >= LeastCliffSlope && wallColumns > 0, $"the walls rise up to {steepest:F1} m between neighbouring walked columns ({wallColumns} wall columns)");
            Console.WriteLine(FormattableString.Invariant($"canyon layer on reach {deepest.Canyon.Reach} at {at.X:F0},{at.Z:F0}: floor {floorGround:F1} m, rim {rimGround:F1} m, steepest {steepest:F1} m/m, wall run {wallEnd - canyon.FloorHalfWidth:F0} m"));
        }
        finally
        {
            regions.UseCanyons(null);
        }
    }
}
