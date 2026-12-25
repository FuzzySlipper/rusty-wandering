namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// How a world's size sets its simulation (#9549, Den design/continental-scale). The map
/// pipeline's lengths were tuned on regional worlds of about ten kilometres; a continent runs the
/// same modelled pipeline with every length scaled by <see cref="Lengths"/>, a coarser lattice,
/// taller peaks and rivers only where a catchment is regional in size. A regional world keeps
/// exactly its tuning, so its output does not change.
/// <para>
/// A continent's features keep the size they were tuned at on a 390 km continent
/// (<see cref="FeatureSize"/>, #11255): a larger continent has more country, not the same country
/// magnified. The default continent is about 551 km across, about 200,000 km² of land.
/// </para>
/// </summary>
internal sealed record MapScale(double Lengths, double TargetSpacing, double PeakElevation, double MaximumElevation, double SourceCatchment)
{
    /// <summary>The world size the pipeline's metre lengths were tuned for.</summary>
    internal const int ReferenceSize = 10_240;
    /// <summary>Regional worlds reach this size; continents start at <see cref="ContinentalMinimumSize"/>.</summary>
    internal const int RegionalMaximumSize = 65_536;
    internal const int ContinentalMinimumSize = 320_000;
    internal const int ContinentalMaximumSize = 560_000;
    internal const int DefaultContinentalSize = 551_000;

    /// <summary>
    /// The continental size whose lengths every continent uses (#11255): hills, ridges, river spacing and weather keep
    /// their kilometre sizes whatever the continent's extent.
    /// </summary>
    internal const int FeatureSize = 390_000;

    /// <summary>A continent's lattice: one node a kilometre; regions refine it on demand (#9550).</summary>
    private const double ContinentalSpacing = 1000;
    /// <summary>
    /// A continent's reference peak: what a seeded continent's heights are normalised to, and what
    /// weather and the region tiles measure "high" against. A designed continent stands as its design
    /// asks, up to the ceiling (#9816).
    /// </summary>
    private const double ContinentalPeak = 1800;
    /// <summary>The highest a continent's ground may stand: room for the frontier's 8 km Wall and its summits (#9816).</summary>
    private const double ContinentalCeiling = 9000;
    /// <summary>
    /// River sources grow with the area a continent covers, less than in proportion: a continent
    /// keeps its great rivers and their main branches, and regions add the tributaries.
    /// </summary>
    private const double CatchmentExponent = 1.5;

    internal static MapScale Regional { get; } = new(1, MapGrid.TargetSpacing, MapSimulation.RegionalPeakElevation, WorldMap.MaximumElevation, RiverShaping.Water.RiverFrom);

    internal bool Continental => Lengths > 1;

    internal static bool IsContinental(int size) => size >= ContinentalMinimumSize;

    internal static MapScale For(int size)
    {
        if (!IsContinental(size)) return Regional;
        double lengths = FeatureSize / (double)ReferenceSize;
        return new(lengths, ContinentalSpacing, ContinentalPeak, ContinentalCeiling, RiverShaping.Water.RiverFrom * Math.Pow(lengths, CatchmentExponent));
    }

    /// <summary>The scale of a lattice's world, from its extent.</summary>
    internal static MapScale For(MapGrid grid) => For((int)Math.Round(grid.Radius * 2));

    internal static bool IsValidSize(int size) =>
        size <= RegionalMaximumSize || size is >= ContinentalMinimumSize and <= ContinentalMaximumSize;
}
