using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// A far arrival's underground plan (#11390): the systems and structures the walked ground reads about a point are built off
/// the calling thread before the player is moved there, and once they are, reading the ground, the caves and the landmark
/// cells about the arrival builds nothing more (what the update would otherwise have built for minutes).
/// </summary>
internal static class ArrivalChecks
{
    /// <summary>Processor time a cold arrival's plan may take: it costs about 40 s.</summary>
    private static readonly TimeSpan PlanWork = TimeSpan.FromMinutes(5);

    /// <summary>The ground about the arrival is read at columns this far apart.</summary>
    private const double SampleStepMetres = 32;

    internal static void Run(WorldMap map)
    {
        // A recipe of its own, so no earlier check has built any of its plan.
        TerrainRecipe recipe = map.Configuration.CreateRecipe(EngineTerrainDraws.Shared, map);
        PlannedUnderground plan = recipe.Underground;
        UndergroundSite site = FirstSite(plan.Planner);
        double x = site.X, z = site.Z, reach = TerrainConstants.ArrivalReachMetres;
        Check.That(!plan.PreparedNear(x, z, reach), "a cold arrival's plan is not prepared, and asking builds nothing");
        Check.That(plan.Planner.Counts.Built == 0, $"asking whether an arrival is prepared builds no system ({plan.Planner.Counts})");

        plan.PrepareNear(x, z, reach);
        plan.PrepareNear(x, z, reach);
        Work.Wait prepared = Work.Until(() => plan.PreparedNear(x, z, reach), PlanWork);
        Console.WriteLine($"cold arrival plan: {prepared}");
        Check.That(plan.PreparedNear(x, z, reach), $"preparing an arrival builds its plan off the calling thread ({prepared}, {plan.Planner.Counts})");

        // Everything the update reads about the arrival: the walked ground with its karst, the caves' boxes, the landmark cells.
        (int Skeletons, int Uncut, int Built) before = plan.Planner.Counts;
        int pieces = plan.PiecesAsked;
        for (double dx = -reach; dx <= reach; dx += SampleStepMetres)
        {
            for (double dz = -reach; dz <= reach; dz += SampleStepMetres)
            {
                _ = recipe.ContinuousHeightAt((long)Math.Floor(x + dx), (long)Math.Floor(z + dz));
            }
        }

        long edge = TerrainConstants.ChunkEdgeLength;
        _ = plan.BoxesNear((long)(x - reach), (long)(x + reach) + edge, (long)(z - reach), (long)(z + reach) + edge);
        long cell = PoiConstants.CellSize;
        for (long cx = GridMath.FloorDivide((long)(x - reach), cell) - 1; cx <= GridMath.FloorDivide((long)(x + reach), cell) + 1; cx++)
        {
            for (long cz = GridMath.FloorDivide((long)(z - reach), cell) - 1; cz <= GridMath.FloorDivide((long)(z + reach), cell) + 1; cz++)
            {
                _ = plan.MouthsIn(cx, cz);
                _ = plan.SpringsIn(cx, cz);
            }
        }

        Check.That(plan.Planner.Counts == before,
            $"once prepared, the ground, caves and landmark cells about the arrival build nothing more ({before} -> {plan.Planner.Counts})");
        Check.That(plan.PiecesAsked == pieces,
            $"once prepared, they make none of the deep drains' pieces or the towers' underways either ({pieces} -> {plan.PiecesAsked})");
    }

    /// <summary>The first site of the first region tile out from the middle of the world that has one.</summary>
    private static UndergroundSite FirstSite(UndergroundPlanner planner)
    {
        for (int ring = 0; ; ring++)
        {
            for (int tx = -ring; tx <= ring; tx++)
            {
                for (int tz = -ring; tz <= ring; tz++)
                {
                    if (Math.Max(Math.Abs(tx), Math.Abs(tz)) == ring && planner.Skeleton(tx, tz).Sites.FirstOrDefault() is UndergroundSite site) return site;
                }
            }
        }
    }
}
