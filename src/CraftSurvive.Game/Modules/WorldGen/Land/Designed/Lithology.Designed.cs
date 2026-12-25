namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Drawn-continent rock overrides on top of <see cref="Lithology"/>: kept in <c>Land/Designed/</c>
/// so general Layer 1 rock steps carry no direct reference to <see cref="ContinentDesign"/>.
/// </summary>
internal static partial class Lithology
{
    /// <summary>
    /// A designed continent's hardness at a point (map units <paramref name="u"/>, <paramref name="v"/>): the noise's,
    /// harder by the design's belt hardness where a belt's crest share (<paramref name="crestShare"/>, 0 to 1) or a rugged
    /// area stands, softer where a pass's notch reaches.
    /// </summary>
    internal static double DesignedHardness(double noise, ContinentDesign design, double crestShare, double u, double v) =>
        Math.Clamp(noise + (design.BeltHardness * Math.Max(crestShare, design.Ruggedness(u, v))) - (PassSoftRock * design.PassReach(u, v)), 0, 1);

    /// <summary>
    /// The hardness a design's areas ask for at a point (map units): across an area that names a rock kind, the noise's
    /// hardness gives way to the kind's typical hardness, keeping <see cref="KindVariation"/> of its variation (#11227).
    /// </summary>
    internal static double DirectedHardness(double noise, ContinentDesign design, double u, double v)
    {
        (RockKind kind, double weight) = design.RockTendency(u, v);
        return ApplyDirectedHardness(noise, kind, weight);
    }

    /// <summary>
    /// The limestone field at a point in world metres, 0 to 1: across a design area that names a rock kind (#11227),
    /// held past the karst threshold on the kind's side.
    /// </summary>
    internal static double Solubility(ulong seed, ContinentDesign? design, double radius, double x, double z)
    {
        double field = Solubility(seed, x, z);
        if (design is null) return field;
        (RockKind kind, double weight) = design.RockTendency(x / radius, z / radius);
        return ApplySolubilityTendency(field, kind, weight);
    }

    /// <summary>
    /// The rock at a world point of a whole world's map (a continent or a regional world): its saved hardness, its solubility
    /// and their kind. The design is the world's own unless a tool names another it generated the map from.
    /// </summary>
    internal static Rock At(WorldMap map, double x, double z, ContinentDesign? design = null)
    {
        ContinentDesign? resolved = design ?? ContinentDesign.For(map.Configuration.Size);
        return At(map, x, z, resolved is null ? null : (u, v) => resolved.RockTendency(u, v));
    }
}
