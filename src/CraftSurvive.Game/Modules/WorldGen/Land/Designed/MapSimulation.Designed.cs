using CraftSurvive.Game.Modules.Terrain;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Drawn-continent simulation and uplift calibration (#9815): lives in <c>Land/Designed/</c> and
/// drives the general Layer 1 steps strictly through plain numbers and arrays across the five openings.
/// </summary>
internal static partial class MapSimulation
{
    /// <summary>A designed map's lowland hills (outside every belt) are scaled so this quantile reaches the design's lowland peak.</summary>
    private const double LowlandQuantile = 0.99;
    /// <summary>A belt's crest line is the nodes within this share of its half-width of its drawn line.</summary>
    private const double CrestLineShare = 0.2;
    /// <summary>A peak's summit is judged over the nodes within this share of its radius of its point (#11255).</summary>
    private const double PeakCoreShare = 0.15;
    /// <summary>An area's core is where its weight is at least this, its edge where it falls under the second; its height is this quantile of its core.</summary>
    private const double AreaCore = 0.6, AreaEdge = 0.05, AreaQuantile = 0.9;
    /// <summary>Calibration runs the simulation this many times; a belt's gain moves at most this factor a round.</summary>
    private const int CalibrationRounds = 4;
    private const double CalibrationStep = 2.5;

    /// <summary>
    /// A map made with a recipe's tuning (#9814), and drawn to a continent design if one is given
    /// (#9815); <see cref="MapRecipe.Default"/> and no design make the world its seed always has.
    /// </summary>
    internal static MapFields Run(TerrainConfiguration configuration, MapRecipe recipe, ContinentDesign? design)
    {
        if (design is null) return Run(configuration, recipe);

        configuration.Validate();
        ulong seed = configuration.GeographyNoiseSeed;
        MapGrid grid = MapGrid.For(configuration.Size);
        MapGrid coarse = grid.Coarsened();
        MapScale mapScale = MapScale.For(configuration.Size);
        // A design stands as tall as it asks, up to the ceiling (#9816): its summits are only compressed near the ceiling itself.
        double peakElevation = mapScale.MaximumElevation - CeilingHeadroom - MinimumSummitRoom;
        double? latitudeAngle = design.Climate is { } c ? DesignClimate.Angle(c.ColdToward) : null;
        double? windAngle = design.Climate is { } c2 ? DesignClimate.Angle(c2.WindToward) : null;
        MapClimate climate = new(seed, mapScale, latitudeAngle, windAngle, absolute: design.Climate is not null);
        double[]? coarseRainMultiplier = RainMultiplier(coarse, design);
        double[]? fineRainMultiplier = RainMultiplier(grid, design);
        double shore = GenerationConstants.WaterLevel + CoastLift;

        (MapRelief relief, double scale) = Calibrated(recipe, seed, grid, coarse, climate, design, coarseRainMultiplier, fineRainMultiplier, shore, peakElevation);
        AskedLake[] askedLakes = MapLakes.AskedFrom(grid, design);
        bool[]? excludeClosedBasins = MapLakes.ClosedBasinExclusion(grid, design, seed);
        NamedLakeArea[] namedLakes = MapLakes.NamedFrom(design);
        return Finalize(grid, mapScale, recipe, climate, relief, scale, shore, peakElevation, seed,
            askedLakes, excludeClosedBasins, namedLakes, fineRainMultiplier);
    }

    private static double[]? RainMultiplier(MapGrid grid, ContinentDesign design)
    {
        if (!design.Areas.Any(area => area.Dryness != 0)) return null;
        double[] multiplier = new double[grid.Count];
        for (int i = 0; i < grid.Count; i++)
            multiplier[i] = 1 - (MapClimate.DrynessRain * design.DrynessAt(grid.X(i) / grid.Radius, grid.Z(i) / grid.Radius));
        return multiplier;
    }

    /// <summary>
    /// A designed continent, eroded and calibrated (#9815). Its lowland is scaled so its hills reach the
    /// design's lowland peak; then each belt's crest line is measured against the crest the design asks
    /// for, its uplift gain adjusted, and the whole run repeated, so the heights come from erosion over the
    /// designed uplift rather than being imposed on it. Where the map's peak cannot hold the design's
    /// highest crest, the design is scaled down together (<c>fit</c>), keeping its proportions.
    /// </summary>
    private static (MapRelief Relief, double Scale) Calibrated(MapRecipe recipe, ulong seed,
        MapGrid grid, MapGrid coarse, MapClimate climate, ContinentDesign design,
        double[]? coarseRainMultiplier, double[]? fineRainMultiplier, double shore, double peak)
    {
        double fit = Math.Min(1, (peak - shore) / Math.Max(design.HighestAsked, design.LowlandPeak));
        // Which belt's crest line each node lies on (within a share of its half-width), and the crest asked there.
        int[] line = new int[grid.Count];
        double[] asked = new double[grid.Count];
        bool[] lowland = new bool[grid.Count];
        GreatRiverCourse? river = GreatRiverCourse.For(design, seed);
        for (int i = 0; i < grid.Count; i++)
        {
            double u = grid.X(i) / grid.Radius, v = grid.Z(i) / grid.Radius;
            line[i] = -1;
            bool inBelt = false;
            for (int b = 0; b < design.Belts.Count; b++)
            {
                (double distance, double crest) = design.Belts[b].Nearest(u, v);
                inBelt |= distance < design.Belts[b].HalfWidth;
                if (distance < design.Belts[b].HalfWidth * CrestLineShare && crest * fit > asked[i])
                {
                    line[i] = b;
                    asked[i] = crest * fit;
                }
            }

            // The lowland the scale is measured on is land no belt, peak or area shapes, so changing one region never rescales the rest.
            lowland[i] = !inBelt && design.Peaks.All(peak => peak.Profile(u, v) <= 0) && design.Areas.All(area => area.Weight(u, v) < AreaEdge)
                && (river is null || river.Weight(u, v) < AreaEdge);
        }

        // Each area with a height is measured over its core.
        List<int>[] core = [.. design.Areas.Select(area => area.Height is null ? new List<int>()
            : [.. Enumerable.Range(0, grid.Count).Where(i => area.Weight(grid.X(i) / grid.Radius, grid.Z(i) / grid.Radius) >= AreaCore)])];

        double[] gains = [.. Enumerable.Repeat(1.0, design.Belts.Count)];
        double[] areaGains = [.. Enumerable.Repeat(1.0, design.Areas.Count)];
        double[] passGains = [.. Enumerable.Repeat(1.0, design.Passes.Count)];
        double[] peakGains = [.. Enumerable.Repeat(1.0, design.Peaks.Count)];
        // Each peak is judged by its summit: the highest of the nodes about its point.
        List<int>[] summit = [.. design.Peaks.Select(peak => Enumerable.Range(0, grid.Count)
            .Where(i => Math.Sqrt(Math.Pow((grid.X(i) / grid.Radius) - peak.At[0], 2) + Math.Pow((grid.Z(i) / grid.Radius) - peak.At[1], 2)) <= peak.Radius * PeakCoreShare)
            .DefaultIfEmpty(grid.Nearest(peak.At[0] * grid.Radius, peak.At[1] * grid.Radius)).ToList())];
        int[] passNode = [.. design.Passes.Select(pass => grid.Nearest(pass.At[0] * grid.Radius, pass.At[1] * grid.Radius))];
        MapRelief relief = null!;
        double scale = 1;
        for (int round = 0; round < CalibrationRounds; round++)
        {
            MapRelief start = MapRelief.Designed(coarse, seed, recipe.Relief, design, gains, areaGains, passGains, peakGains);
            relief = Evolve(recipe, seed, grid, coarse, climate, start,
                refine: (r, fine) => MapRelief.RefineDesigned(r, fine, seed, recipe.Relief, design),
                coarseRainMultiplier: coarseRainMultiplier,
                fineRainMultiplier: fineRainMultiplier,
                melt: round > 0 ? (scale, shore, peak) : null);
            double[] h = relief.Height;
            double[] low = [.. Enumerable.Range(0, grid.Count).Where(i => lowland[i] && !relief.Sea[i]).Select(i => Math.Max(0, h[i]))];
            double cap = low.Length > 0 ? Math.Max(MapRelief.Quantile(low, LowlandQuantile), 1e-6) : 1;
            scale = ((design.LowlandPeak * fit) - shore) / cap;
            if (round == CalibrationRounds - 1) break;
            // A belt's crest is judged by its higher ground, as a peak's height is read; its passes are left to their own calibration.
            for (int b = 0; b < design.Belts.Count; b++)
            {
                double[] want = [.. Enumerable.Range(0, grid.Count).Where(i => line[i] == b && !relief.Sea[i]).Select(i => asked[i])];
                double[] made = [.. Enumerable.Range(0, grid.Count).Where(i => line[i] == b && !relief.Sea[i]).Select(i => shore + (Math.Max(0, h[i]) * scale))];
                if (made.Length == 0) continue;
                double top = MapRelief.Quantile(made, AreaQuantile);
                if (top > 0) gains[b] *= Math.Clamp(MapRelief.Quantile(want, AreaQuantile) / top, 1 / CalibrationStep, CalibrationStep);
            }

            // A pass is judged by its saddle: deeper while it stands above the saddle asked, shallower while below.
            for (int p = 0; p < design.Passes.Count; p++)
            {
                double target = design.Passes[p].Saddle(design) * fit, ground = shore + (Math.Max(0, h[passNode[p]]) * scale);
                if (target > 0 && ground > 0) passGains[p] *= Math.Clamp(ground / target, 1 / CalibrationStep, CalibrationStep);
            }

            for (int k = 0; k < design.Peaks.Count; k++)
            {
                double made = summit[k].Where(i => !relief.Sea[i]).Select(i => shore + (Math.Max(0, h[i]) * scale)).DefaultIfEmpty(0).Max();
                if (made > 0) peakGains[k] *= Math.Clamp(design.Peaks[k].Height * fit / made, 1 / CalibrationStep, CalibrationStep);
            }

            for (int a = 0; a < design.Areas.Count; a++)
            {
                double[] heights = [.. core[a].Where(i => !relief.Sea[i]).Select(i => shore + (Math.Max(0, h[i]) * scale))];
                if (design.Areas[a].Height is not double height || heights.Length == 0) continue;
                double made = MapRelief.Quantile(heights, AreaQuantile);
                if (made > 0) areaGains[a] *= Math.Clamp(height * fit / made, 1 / CalibrationStep, CalibrationStep);
            }
        }

        // What is published must hold the design's rules (R9815-1): erosion moves no coast, so this only confirms the refined lattice's.
        DesignTopologyReport topology = DesignTopology.Check(grid, i => !relief.Sea[i], design);
        if (!topology.Holds(design)) throw new InvalidOperationException($"Continent design '{design.Name}' generated land that breaks its rules: {topology}.");
        return (relief, scale);
    }
}
