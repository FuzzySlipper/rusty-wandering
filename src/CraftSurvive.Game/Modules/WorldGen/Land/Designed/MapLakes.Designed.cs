namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Drawn-continent lake adapters on top of <see cref="MapLakes"/>: translates <see cref="ContinentDesign"/>
/// lakes and <see cref="GreatRiverCourse"/> exclusion masks into plain arrays for the general Layer 1 step.
/// </summary>
internal static partial class MapLakes
{
    internal static AskedLake[] AskedFrom(MapGrid grid, ContinentDesign? design) =>
        design is null || design.Lakes.Count == 0
            ? []
            : [.. design.Lakes.Select(lake => new AskedLake(lake.At[0] * grid.Radius, lake.At[1] * grid.Radius, lake.Radius * grid.Radius, lake.Depth))];

    internal static NamedLakeArea[] NamedFrom(ContinentDesign? design) =>
        design is null || design.Lakes.Count == 0
            ? []
            : [.. design.Lakes.Select(lake => new NamedLakeArea(lake.Name, lake.At[0], lake.At[1], lake.Radius))];

    /// <summary>Plain per-node closed-basin exclusion mask for a designed continent's great river basin (#11426).</summary>
    internal static bool[]? ClosedBasinExclusion(MapGrid grid, ContinentDesign? design, ulong seed)
    {
        GreatRiverCourse? river = GreatRiverCourse.For(design, seed);
        if (river is null) return null;
        bool[] excluded = new bool[grid.Count];
        for (int i = 0; i < grid.Count; i++)
            excluded[i] = river.BasinWeight(grid.X(i) / grid.Radius, grid.Z(i) / grid.Radius) >= GreatRiverCourse.ClosedBasinWeight;
        return excluded;
    }

    internal static void Carve(MapGrid grid, double[] height, bool[] sea, double[] rain, double[] hardness, LakesRecipe recipe, ContinentDesign? design, ulong seed) =>
        Carve(grid, height, sea, rain, hardness, recipe, seed, AskedFrom(grid, design), ClosedBasinExclusion(grid, design, seed));

    internal static IReadOnlyList<Lake> Find(MapGrid grid, IReadOnlyList<float> elevation, IReadOnlyList<float> discharge,
        IReadOnlyList<float> temperature, ContinentDesign? design, IReadOnlySet<int>? sinks = null) =>
        FindNamed(grid, elevation, discharge, temperature, NamedFrom(design), sinks);
}
