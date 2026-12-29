using Rusty.Engine;

namespace CraftSurvive.Game.Modules.People;

/// <summary>Study proportions live in the fitted pieces. A band selects one of
/// those rigs and the travel speed for its own in-place walking cycle.</summary>
internal sealed record ChildBand(string Id, int HeightCm, float WalkSpeed, double Muscle)
{
    internal const string Role = "child";
    internal static readonly ChildBand[] All =
    [
        new("6-8", 124, 0.80f, 0.29),
        new("9-12", 142, 0.97f, 0.342),
        new("13-15", 160, 1.15f, 0.402),
    ];

    internal static ChildBand Pick(double roll) => All[Math.Min((int)(roll * All.Length), All.Length - 1)];

    // Only independent family homes participate. Keep singletons more common than siblings.
    internal static int HouseholdCount(double roll) => roll switch
    {
        < 0.40 => 0,
        < 0.83 => 1,
        _ => 2,
    };
}

/// <summary>Each settled collar is specific to the child's neck and bind pose.
/// Vary the dye and eye paint independently without borrowing adult meshes.</summary>
internal sealed record ChildFit(FittedFace Face, FittedCut Clothes)
{
    private static readonly Color Original = new(1, 1, 1, 1);
    private static readonly FittedDye[] Dyes =
    [
        new("original", Original, Original, Original),
        new("ochre", Original, new Color(1.12f, 0.80f, 0.54f, 1), Original),
        new("lake", Original, new Color(0.50f, 0.88f, 1.08f, 1), Original),
        new("rose", Original, new Color(1.12f, 0.57f, 0.71f, 1), Original),
    ];

    internal static ChildFit Read(string id, string band, float eyes, string hair) => new(
        new(id, eyes, $"{id}-town.glb", $"{id}-portrait.glb", band, [hair], ["none"], Original, null, null),
        new(id, $"{id}-clothes.glb", [ChildBand.Role], Dyes, null, null, []));

    internal static FittedLook? Choose(IEnumerable<FittedFrame> frames, PersonRecord child)
    {
        if (child.Look.Childhood is not { } band) return null;
        var fits = frames.Where(f => f.Gender == child.Gender).SelectMany(f => f.Children)
            .Where(f => f.Face.Age == band.Id).ToArray();
        if (fits.Length == 0) return null;
        int Pick(int count, string purpose) =>
            (int)(TownPopulation.Unit($"recipe|{child.RecipeSeed:x16}|{purpose}") * count);
        var fit = fits[Pick(fits.Length, "identity")];
        return new(fit.Face.Id, fit.Face, fit.Clothes, Dyes[Pick(Dyes.Length, "colorway")], null,
            fit.Face.Hair[0], "none", HatFit.Standard, new(band.Id, band.HeightCm, 1f));
    }
}
