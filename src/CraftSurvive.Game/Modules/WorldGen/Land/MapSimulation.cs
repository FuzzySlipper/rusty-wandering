using CraftSurvive.Game.Modules.Terrain;
using RustyWorlds.Land;
using Relief = RustyWorlds.Land.Relief;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// The saved geography: per-node fields in metres and product units, stored at single
/// precision. Generation rounds to the same precision before building a map, so a fresh map
/// and one restored from its save derive identical rivers and fingerprints. <see cref="Sinks"/> are the
/// nodes the discharge was routed into and stopped at - the closed lakes' (#9876 review) - kept so a
/// restored map sums each closed lake's inflow over the same sinks generation did.
/// </summary>
internal sealed record MapFields(MapGrid Grid, float[] Elevation, float[] Temperature, float[] Moisture,
    float[] Hardness, float[] Discharge, bool[] Sinks)
{
    internal const int FieldCount = 6;

    /// <summary>The sink nodes, as a set.</summary>
    internal HashSet<int> SinkNodes() => [.. Enumerable.Range(0, Sinks.Length).Where(i => Sinks[i])];
}

/// <summary>
/// The one-time new-game simulation: uplift, erosion under climate-weighted rainfall, heights in metres,
/// slides, lakes, final drainage, and climate. Each of these is a step of Rusty Worlds (RustyWorlds.Land);
/// here is the order, with this game's numbers (<see cref="MapSteps"/>). It is deliberately the slow,
/// modelled stage; local terrain only ever samples its result.
/// </summary>
internal static class MapSimulation
{
    /// <summary>A regional world's target peak; a continent's comes from its <see cref="MapScale"/>.</summary>
    internal const double RegionalPeakElevation = 240;

    /// <summary>The world its seed and size have always made: drawn, if there is a design for that size.</summary>
    internal static MapFields Run(TerrainConfiguration configuration) => Run(configuration, MapRecipe.Default, ContinentDesign.For(configuration.Size));

    /// <summary>A map made with a recipe's tuning (#9814), and drawn to a continent design if one is given (#9815).</summary>
    internal static MapFields Run(TerrainConfiguration configuration, MapRecipe recipe, ContinentDesign? design) =>
        design is null ? Run(configuration, recipe) : DrawnContinent.Make(configuration, recipe, design);

    /// <summary>A map made with a recipe's tuning (#9814) and nothing but its seed.</summary>
    internal static MapFields Run(TerrainConfiguration configuration, MapRecipe recipe)
    {
        configuration.Validate();
        ulong seed = configuration.GeographyNoiseSeed;
        MapScale scale = MapScale.For(configuration.Size);
        LandGrid grid = MapSteps.Of(MapGrid.For(configuration.Size)), coarse = grid.Coarser();
        Climate climate = MapSteps.Climate(seed, scale);
        HeightSettings heights = MapSteps.Heights(recipe, scale, recipe.Simulation.PeakElevation ?? scale.PeakElevation);
        ReliefSettings relief = MapSteps.Relief(recipe.Relief, scale.Lengths);

        Relief start = Relief.Start(coarse, seed, SeededLand.Shape(coarse, seed, MapSteps.Shape(recipe.Relief, scale.Lengths)),
            RustyWorlds.Land.Rock.Hardness(coarse, seed, MapSteps.Rock(recipe.Relief, scale.Lengths)), relief);
        Relief land = Erode(recipe, scale, start, grid, (at, h, sea) => climate.Rainfall(at, h, sea), eroded => Relief.Refine(eroded, grid, seed, relief));
        return Finish(recipe, seed, land, Heights.InMetres(land, heights), heights, climate);
    }

    /// <summary>
    /// Lets rivers wear a starting relief down: most of it on the coarse grid, and a shorter while on the full one. A continent
    /// wears more at the full grid than a regional world does (#11271).
    /// </summary>
    /// <param name="rain">The rain on a grid with some heights, in the erosion's units, and some sea.</param>
    /// <param name="refine">Carries the worn relief onto the full grid.</param>
    internal static Relief Erode(MapRecipe recipe, MapScale scale, Relief coarse, LandGrid grid,
        Func<LandGrid, double[], bool[], double[]> rain, Func<Relief, Relief> refine)
    {
        SimulationRecipe tuning = recipe.Simulation;
        ErosionSettings erosion = MapSteps.Erosion(recipe, scale);
        Erosion.Evolve(coarse, h => rain(coarse.Grid, h, coarse.Sea), tuning.CoarseSteps, tuning.CoarseClimateInterval, erosion);
        if (coarse.Grid == grid) return coarse;
        Relief fine = refine(coarse);
        int steps = scale.Continental ? recipe.Valleys.RefineSteps : tuning.RefineSteps;
        Erosion.Evolve(fine, h => rain(grid, h, fine.Sea), steps, steps, erosion);
        return fine;
    }

    /// <summary>From heights in metres to what is saved: slides, lakes (#9876), the last rain and where its water runs, warmth and damp.</summary>
    /// <param name="share">Each node's share of the rain that the wind brings it; null leaves the wind's.</param>
    /// <param name="lakesFirst">Digs the lakes that somebody asked for, before the recipe finds places for its own.</param>
    /// <param name="basinAt">Whether a closed basin may have its middle at a node; null for anywhere.</param>
    internal static MapFields Finish(MapRecipe recipe, ulong seed, Relief relief, double[] height, HeightSettings heights, Climate climate,
        double[]? share = null, Action<LakeBeds>? lakesFirst = null, Func<int, bool>? basinAt = null)
    {
        LandGrid grid = relief.Grid;
        Erosion.Slide(grid, height, relief.Sea, recipe.Simulation.TalusSlope, recipe.Simulation.TalusIterations);
        double[] rain = climate.Rainfall(grid, height, relief.Sea, share, metres: true);
        if (recipe.Lakes.Enabled)
        {
            LakeSettings lakes = MapSteps.Lakes(recipe.Lakes);
            // A lake's bed may lie below the sea's level: this game's always might.
            LakeBeds beds = new(relief, height, rain, heights, seed, lowest: heights.Lowest);
            lakesFirst?.Invoke(beds);
            beds.DrownValleys(lakes);
            beds.SinkBasins(lakes, basinAt is null ? null : (middle, _) => basinAt(middle));
        }

        LandFields land = LandFields.Finish(relief, height, rain, climate, heights, new(), recipe.Lakes.Enabled);
        return new(MapSteps.Of(land.Grid), land.Elevation, land.Temperature, land.Moisture, land.Hardness, land.Discharge, land.Sinks);
    }
}
