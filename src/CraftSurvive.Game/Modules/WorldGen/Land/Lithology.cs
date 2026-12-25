using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// What a world's rock is (#11227): one model every reader of rock goes through. Erosion reads its hardness, the
/// underground plan its solubility, and the atlas and the canyons its kind and bedding. Before it, hardness was a noise
/// in the relief and limestone a private noise in <see cref="UndergroundPlan"/>, with no kind joining them.
/// <list type="bullet">
/// <item><b>Hardness</b> (0 soft to 1 resistant): a broad warped noise, harder along the design's belts and rugged
/// areas and softer in its passes. It is computed once per map node and saved; readers interpolate the saved field.</item>
/// <item><b>Solubility</b> (0 to 1): the limestone field, belts and lenses of carbonate rock, independent of climate and
/// hardness. Where it reaches <see cref="KarstThreshold"/> the rock is limestone and caves may form.</item>
/// <item><b>Kind</b>: limestone where soluble; otherwise crystalline, sandstone or shale by hardness. A kind carries its
/// bedding (<see cref="RockKinds"/>): how thick its beds are and how much harder its hard beds stand than its soft ones.</item>
/// </list>
/// Undirected country takes its kind from its hardness and solubility, so the kinds describe the fields rather than
/// change them. A design area may ask for a kind (<see cref="DesignArea.Rock"/>): across it the hardness and solubility
/// take that kind's, so erosion, the caves and the kind all follow the design.
/// </summary>
internal static class Lithology
{
    private const double HardnessMiddle = 0.5;

    /// <summary>A pass's rock is this much softer at its middle, so erosion helps carve it.</summary>
    internal const double PassSoftRock = 0.4;

    // The limestone field is Rusty Worlds': two noises, broad and lens-scale (#11209 round 3), with these numbers.
    internal const double LimestoneBeltMetres = 26_000;
    internal const double LimestoneLensMetres = 5_200;
    /// <summary>How much each of the two counts. Rusty Worlds decides that; the atlas only says it.</summary>
    internal const double LimestoneBeltWeight = 0.65, LimestoneLensWeight = 0.35;
    /// <summary>The noise sits about 0.5; stretching it about that makes belts of limestone and wide country of none.</summary>
    internal const double LimestoneContrast = 2.4;

    /// <summary>Limestone at or above this is karst country: the rock is limestone, and caves may form.</summary>
    internal const double KarstThreshold = 0.55;

    /// <summary>
    /// Limestone at or above this is strong karst (#11330): the country whose small streams sink into it, and whose cave systems
    /// may hold a great hall.
    /// </summary>
    internal const double StrongKarstThreshold = 0.8;

    /// <summary>Non-soluble rock at least this hard is crystalline: the cores of the ranges and massifs.</summary>
    internal const double CrystallineHardness = 0.75;

    /// <summary>Non-soluble rock at least this hard (and softer than crystalline) is sandstone; softer is shale.</summary>
    internal const double SandstoneHardness = 0.5;

    /// <summary>
    /// Within a design area that asks for a rock kind, how much of the noise's variation about the middle the rock keeps
    /// about its kind's typical hardness: enough to vary, not enough to cross into another kind.
    /// </summary>
    internal const double KindVariation = 0.2;

    /// <summary>A design area's rock stands at least this far past the karst threshold, soluble or not, so its kind is plain.</summary>
    internal const double KindSolubilityMargin = 0.15;

    /// <summary>Blends undirected hardness toward a requested rock kind's typical hardness by <paramref name="weight"/>.</summary>
    internal static double ApplyDirectedHardness(double noise, RockKind kind, double weight)
    {
        if (weight <= 0) return noise;
        double asked = RockKinds.Of(kind).TypicalHardness + ((noise - HardnessMiddle) * KindVariation);
        return Math.Clamp(noise + ((asked - noise) * weight), 0, 1);
    }

    /// <summary>Blends undirected solubility past the karst threshold on a requested rock kind's side by <paramref name="weight"/>.</summary>
    internal static double ApplySolubilityTendency(double field, RockKind kind, double weight)
    {
        if (weight <= 0) return field;
        double asked = RockKinds.Of(kind).Soluble ? Math.Max(field, KarstThreshold + KindSolubilityMargin) : Math.Min(field, KarstThreshold - KindSolubilityMargin);
        return Math.Clamp(field + ((asked - field) * weight), 0, 1);
    }

    private static readonly RockSettings Limestone = new()
    {
        LimestoneWavelength = LimestoneBeltMetres,
        LimestonePatches = LimestoneLensMetres,
        LimestoneContrast = LimestoneContrast,
    };

    /// <summary>
    /// The limestone field at a point in world metres, 0 to 1: across a design area that names a rock kind (#11227),
    /// held past the karst threshold on the kind's side.
    /// </summary>
    internal static double Solubility(ulong seed, ContinentDesign? design, double radius, double x, double z)
    {
        double field = RustyWorlds.Land.Rock.Solubility(seed, x, z, Limestone);
        if (design is null) return field;
        (RockKind kind, double weight) = design.RockTendency(x / radius, z / radius);
        return ApplySolubilityTendency(field, kind, weight);
    }

    /// <summary>The kind of rock a hardness and solubility describe.</summary>
    internal static RockKind Classify(double hardness, double solubility) =>
        solubility >= KarstThreshold ? RockKind.Limestone
        : hardness >= CrystallineHardness ? RockKind.Crystalline
        : hardness >= SandstoneHardness ? RockKind.Sandstone
        : RockKind.Shale;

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
    /// The rock at a world point of a whole world's map (a continent or a regional world): its saved hardness, its solubility
    /// and their kind. The design is the world's own unless a tool names another it generated the map from.
    /// </summary>
    internal static Rock At(WorldMap map, double x, double z, ContinentDesign? design = null)
    {
        double hardness = Math.Clamp(map.HardnessAt(x, z), 0, 1);
        double solubility = Solubility(map.Configuration.GeographyNoiseSeed, design ?? ContinentDesign.For(map.Configuration.Size), map.Radius, x, z);
        return new(Classify(hardness, solubility), hardness, solubility);
    }
}

/// <summary>The rock at a point (#11227): its kind, how resistant it is (0 to 1) and how soluble (0 to 1).</summary>
internal readonly record struct Rock(RockKind Kind, double Hardness, double Solubility)
{
    internal RockDefinition Definition => RockKinds.Of(Kind);
}

/// <summary>The kinds of rock a world is made of (#11227). Stored as a byte in exports; append only.</summary>
internal enum RockKind : byte
{
    Shale,
    Sandstone,
    Limestone,
    Crystalline,
}

/// <summary>
/// A rock kind's character (#11227): its name, the hardness it typically has, and its bedding: how thick its beds are
/// (metres; 0 for massive rock with none) and how much harder its hard beds stand than its soft ones (0 to 1). Bedding
/// is what makes benches in a canyon wall and caps on a mesa. The colour is the atlas's.
/// </summary>
internal sealed record RockDefinition(RockKind Kind, string Name, double TypicalHardness, double BedMetres, double BedContrast, bool Soluble, string AtlasColour);

/// <summary>The rock kinds' definitions (#11227), one per <see cref="RockKind"/>.</summary>
internal static class RockKinds
{
    internal static IReadOnlyList<RockDefinition> All { get; } =
    [
        new(RockKind.Shale, "Shale", TypicalHardness: 0.3, BedMetres: 1.5, BedContrast: 0.2, Soluble: false, AtlasColour: "#8a7f72"),
        new(RockKind.Sandstone, "Sandstone", TypicalHardness: 0.65, BedMetres: 6, BedContrast: 0.6, Soluble: false, AtlasColour: "#c98f5a"),
        new(RockKind.Limestone, "Limestone", TypicalHardness: 0.6, BedMetres: 4, BedContrast: 0.4, Soluble: true, AtlasColour: "#d8d3b8"),
        new(RockKind.Crystalline, "Crystalline", TypicalHardness: 0.85, BedMetres: 0, BedContrast: 0, Soluble: false, AtlasColour: "#5f6670"),
    ];

    internal static RockDefinition Of(RockKind kind) => All[(int)kind];
}
