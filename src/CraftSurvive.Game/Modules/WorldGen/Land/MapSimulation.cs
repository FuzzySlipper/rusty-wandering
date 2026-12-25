using CraftSurvive.Game.Modules.Terrain;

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
/// The one-time new-game simulation: tectonic relief, landscape evolution under climate-
/// weighted rainfall, metre scaling, talus relaxation, final drainage, and climate. It is
/// deliberately the slow, modelled stage; local terrain only ever samples its result.
/// </summary>
internal static partial class MapSimulation
{
    /// <summary>A regional world's target peak; a continent's comes from its <see cref="MapScale"/>.</summary>
    internal const double RegionalPeakElevation = 240;
    /// <summary>Metres kept free below the map ceiling, so filling and rounding never cross it.</summary>
    private const double CeilingHeadroom = 8;
    /// <summary>A recipe's peak stays this far under the headroom, so summits above it have room to compress.</summary>
    private const double MinimumSummitRoom = 16;
    private const double CoastLift = 0.6;
    private const double SeaFloorDrop = 4;
    private const double RiparianMoisture = 0.22;
    private const double RiparianDischarge = 400;

    /// <summary>The most times routing and a restored map's finding of closed lakes are brought to agree.</summary>
    private const int LakeRoutingPasses = 4;

    /// <summary>
    /// Optional runner registered by drawn-continent support (Layer 1 <c>Land/Designed/</c>) so
    /// <see cref="Run(TerrainConfiguration)"/> uses the default continent design when linked, without
    /// general Layer 1 steps referencing drawn-continent types.
    /// </summary>
    internal static Func<TerrainConfiguration, MapRecipe, MapFields?>? DefaultContinentRunner { get; set; }

    internal static MapFields Run(TerrainConfiguration configuration) =>
        DefaultContinentRunner?.Invoke(configuration, MapRecipe.Default) ?? Run(configuration, MapRecipe.Default);

    /// <summary>
    /// A general seeded map made with a recipe's tuning (#9814) and no drawn continent.
    /// </summary>
    internal static MapFields Run(TerrainConfiguration configuration, MapRecipe recipe)
    {
        SimulationRecipe tuning = recipe.Simulation;
        configuration.Validate();
        ulong seed = configuration.GeographyNoiseSeed;
        MapGrid grid = MapGrid.For(configuration.Size);
        MapGrid coarse = grid.Coarsened();
        MapScale mapScale = MapScale.For(configuration.Size);
        double peakElevation = Math.Min(tuning.PeakElevation ?? mapScale.PeakElevation, mapScale.MaximumElevation - CeilingHeadroom - MinimumSummitRoom);
        MapClimate climate = new(seed, mapScale);
        double shore = GenerationConstants.WaterLevel + CoastLift;
        MapRelief relief = Evolve(recipe, seed, grid, coarse, climate, MapRelief.Build(coarse, seed, recipe.Relief));
        double[] land = Enumerable.Range(0, grid.Count).Where(i => !relief.Sea[i]).Select(i => relief.Height[i]).ToArray();
        double top = land.Length > 0 ? Math.Max(MapRelief.Quantile(land, tuning.PeakQuantile), 1e-6) : 1;
        double scale = (peakElevation - shore) / top;
        return Finalize(grid, mapScale, recipe, climate, relief, scale, shore, peakElevation, seed);
    }

    /// <summary>
    /// Scales evolved relief into metres, relaxes talus slopes, carves lakes, routes final discharge
    /// and computes temperature and moisture using plain arrays and numbers across the general openings.
    /// </summary>
    internal static MapFields Finalize(
        MapGrid grid,
        MapScale mapScale,
        MapRecipe recipe,
        MapClimate climate,
        MapRelief relief,
        double scale,
        double shore,
        double peakElevation,
        ulong seed,
        IReadOnlyList<AskedLake>? askedLakes = null,
        bool[]? excludeClosedBasins = null,
        IReadOnlyList<NamedLakeArea>? namedLakes = null,
        double[]? fineRainMultiplier = null)
    {
        SimulationRecipe tuning = recipe.Simulation;
        double[] h = relief.Height;
        double deepest = Math.Min(-1e-6, Enumerable.Range(0, grid.Count).Where(i => relief.Sea[i]).Select(i => h[i]).DefaultIfEmpty(-1).Min());
        for (int i = 0; i < grid.Count; i++)
        {
            h[i] = relief.Sea[i]
                ? Math.Max(GenerationConstants.MinimumTerrainHeight, GenerationConstants.WaterLevel - 1 - SeaFloorDrop * h[i] / deepest)
                : Summit(shore + Math.Max(0, h[i]) * scale, peakElevation, mapScale.MaximumElevation);
        }
        MapErosion.Relax(grid, h, relief.Sea, tuning.TalusSlope, tuning.TalusIterations);

        double[] rain = climate.Rainfall(grid, h, relief.Sea, metres: true, rainMultiplier: fineRainMultiplier);
        // Lakes (#9876, off unless the recipe asks): carved now, after erosion, and kept as hollows in the
        // saved heights; everything else about them is found again from the saved fields.
        MapLakes.Carve(grid, h, relief.Sea, rain, relief.Hardness, recipe.Lakes, seed, askedLakes, excludeClosedBasins);
        double[] carved = (double[])h.Clone();
        // Save filled heights, then route exactly as a restored map will: from the rounded
        // single-precision heights alone, so saved discharge always matches rebuilt drainage.
        MapFlow.Fill(grid, h, MapFlow.Outlets(grid, h), MapFlow.FillGradient);
        if (recipe.Lakes.Enabled) MapLakes.KeepHollows(grid, carved, h);
        float[] elevation = Round(h);
        double[] temperature = new double[grid.Count];
        for (int i = 0; i < grid.Count; i++) temperature[i] = climate.Temperature(grid.X(i), grid.Z(i), grid.Radius, h[i], peakElevation);
        (MapFlow flow, HashSet<int> sinks) = Route(grid, elevation, rain, Round(temperature), namedLakes, recipe.Lakes.Enabled);
        double[] moisture = climate.Moisture(rain, relief.Sea, temperature);
        for (int i = 0; i < grid.Count; i++)
            if (!relief.Sea[i]) moisture[i] = Math.Min(1, moisture[i] + RiparianMoisture * WorldMap.Smooth(Math.Clamp(flow.Discharge[i] / RiparianDischarge, 0, 1)));

        bool[] sunk = new bool[grid.Count];
        foreach (int node in sinks) sunk[node] = true;
        return new(grid, elevation, Round(temperature), Round(moisture), Round(relief.Hardness), Round(flow.Discharge), sunk);
    }

    /// <summary>
    /// Routes the saved heights as a restored map will. With lakes, a closed lake is a sink; which lakes
    /// are closed depends on the discharge into them, so routing and <see cref="MapLakes.Find"/> are run
    /// until they agree. The sinks the final discharge was routed into are returned to be saved with it.
    /// </summary>
    private static (MapFlow Flow, HashSet<int> Sinks) Route(MapGrid grid, float[] elevation, double[] rain, float[] temperature,
        IReadOnlyList<NamedLakeArea>? namedLakes, bool lakes)
    {
        double[] heights = elevation.Select(v => (double)v).ToArray();
        IReadOnlyList<Lake> found = [];
        HashSet<int> sinks = [];
        MapFlow flow = MapFlow.Route(grid, (double[])heights.Clone(), MapFlow.Outlets(grid, heights), rain, MapFlow.FillGradient);
        for (int pass = 0; lakes && pass < LakeRoutingPasses; pass++)
        {
            // The discharge was routed with the closed lakes found so far as sinks; their inflow is summed over them.
            IReadOnlyList<Lake> next = MapLakes.FindNamed(grid, elevation, Round(flow.Discharge), temperature, namedLakes, sinks);
            if (pass > 0 && MapLakes.ClosedNodes(next).SetEquals(sinks)) break;
            found = next;
            sinks = MapLakes.ClosedNodes(found);
            flow = MapFlow.Route(grid, (double[])heights.Clone(), MapLakes.Outlets(grid, heights, sinks), rain, MapFlow.FillGradient);
        }

        return (flow, sinks);
    }

    /// <summary>Erosion over a starting relief: most of it on the coarse lattice, a short refinement on the full one.</summary>
    /// <param name="refine">Optional custom refinement step from coarse to fine lattice (e.g. a caller-provided fine coast); null uses <see cref="MapRelief.Refine"/>.</param>
    /// <param name="coarseRainMultiplier">Optional per-node rain multiplier on the coarse lattice.</param>
    /// <param name="fineRainMultiplier">Optional per-node rain multiplier on the fine lattice.</param>
    /// <param name="melt">
    /// For a continent's snowmelt (#11271): the metres a simulation unit of height stands for and the shore and peak the
    /// heights are measured from, so the climate can say where the catchment falls as snow; null leaves the rain as it is.
    /// </param>
    internal static MapRelief Evolve(MapRecipe recipe, ulong seed, MapGrid grid, MapGrid coarse,
        MapClimate climate, MapRelief relief, Func<MapRelief, MapGrid, MapRelief>? refine = null,
        double[]? coarseRainMultiplier = null, double[]? fineRainMultiplier = null, (double Scale, double Shore, double Peak)? melt = null)
    {
        SimulationRecipe tuning = recipe.Simulation;
        // A continent's valleys (#11271): more of its erosion at the full lattice, and hard rock giving way along big rivers.
        ValleyRecipe valleys = recipe.Valleys;
        bool continental = MapScale.For(grid).Continental;
        double valleyRock = continental ? valleys.ValleyRock : 0;
        int refineSteps = continental ? valleys.RefineSteps : tuning.RefineSteps;
        double snowmelt = continental && melt is not null ? valleys.Snowmelt : 0;
        MapErosion.Evolve(relief, h => Melted(coarse, climate.Rainfall(coarse, h, relief.Sea, rainMultiplier: coarseRainMultiplier), h),
            tuning.CoarseSteps, tuning.CoarseClimateInterval, valleyRock: valleyRock, cellKm2: Km2(coarse));
        if (coarse == grid) return relief;
        MapRelief refined = refine is not null ? refine(relief, grid) : MapRelief.Refine(relief, grid, seed, recipe.Relief);
        MapErosion.Evolve(refined, h => Melted(grid, climate.Rainfall(grid, h, refined.Sea, rainMultiplier: fineRainMultiplier), h),
            refineSteps, refineSteps, valleyRock: valleyRock, cellKm2: Km2(grid));
        return refined;

        // Rain that falls as snow erodes harder, for erosion only: the saved discharge is routed from the plain rain.
        double[] Melted(MapGrid lattice, double[] rain, double[] h)
        {
            if (snowmelt <= 0 || melt is not { } m) return rain;
            for (int i = 0; i < lattice.Count; i++)
            {
                double metres = m.Shore + (Math.Max(0, h[i]) * m.Scale);
                rain[i] *= MapClimate.MeltWeight(climate.Temperature(lattice.X(i), lattice.Z(i), lattice.Radius, metres, m.Peak), snowmelt);
            }

            return rain;
        }
    }

    private static double Km2(MapGrid lattice) => lattice.Spacing * lattice.Spacing / 1e6;

    /// <summary>The rare summits above the target peak are compressed smoothly toward the ceiling, never flattened.</summary>
    private static double Summit(double metres, double peak, double ceiling)
    {
        double room = ceiling - CeilingHeadroom - peak;
        return metres <= peak ? metres : peak + room * Math.Tanh((metres - peak) / room);
    }

    private static float[] Round(double[] values) => values.Select(v => (float)v).ToArray();
}
