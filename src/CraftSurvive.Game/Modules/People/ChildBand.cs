using Rusty.Engine;
using RustyWorlds.Residents;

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
internal sealed record ChildFit(string Source, FittedFace Face, FittedCut[] Cuts, FittedCut Winter)
{
    private static readonly Color Original = new(1, 1, 1, 1);
    private static readonly FittedDye[] Dyes =
    [
        new("original", Original, Original, Original),
        new("ochre", Original, new Color(1.12f, 0.80f, 0.54f, 1), Original),
        new("lake", Original, new Color(0.50f, 0.88f, 1.08f, 1), Original),
        new("rose", Original, new Color(1.12f, 0.57f, 0.71f, 1), Original),
    ];

    internal static ChildFit Read(string id, string source, string band, float eyes, string[] hair, string[] cuts,
        string winterStyle, string swatch, string cap, string scarf) => new(
        source, new(id, eyes, $"{id}-town.glb", $"{id}-portrait.glb", band, hair, ["none"], Original, null, null),
        [.. cuts.Select((cut, i) => new FittedCut(cut, $"{id}-{(i == 0 ? "clothes" : cut)}.glb",
            [ChildBand.Role], Dyes, null, null, []))],
        new(winterStyle, $"{id}-winter.glb", [ChildBand.Role],
            [new(swatch, Original, Original, Original)], null, null, [new(cap, cap, null, scarf, null)]));

    // The colours are painted into the wool and trim. Keep the same
    // resident and haircut, but use the locks pressed under the cap.
    internal FittedLook BundleUp(FittedLook everyday) => everyday with
    {
        Cut = Winter, Dye = Winter.Dyes[0], Kit = Winter.Kits[0], Headwear = HatFit.Blocked,
    };

    private static ChildFit[] Options(IEnumerable<FittedFrame> frames, PersonRecord child) =>
        [.. frames.Where(f => f.Gender == child.Gender).SelectMany(f => f.Children)
            .Where(f => f.Face.Age == child.Look.Childhood?.Id)
            .OrderBy(f => KeyedDraw.Hash(child.RecipeSeed, f.Face.Id, "child-face", f.Source))];

    internal static FittedLook? Choose(IEnumerable<FittedFrame> frames, PersonRecord child) =>
        Options(frames, child).FirstOrDefault()?.Dress(child, [], []);

    internal static void Cast(FittedFrame[] frames, IEnumerable<PersonRecord> children, Dictionary<PersonId, FittedLook> result)
    {
        var eligible = children.ToDictionary(p => p, p => Options(frames, p));
        var choices = eligible.Where(pair => pair.Value.Length > 0)
            .ToDictionary(pair => pair.Key, pair => pair.Value.Select(f => f.Source).ToArray());
        Dictionary<string, int> hair = [], clothes = [];
        FittedFrame.AssignDistinct(choices, (person, source) =>
        {
            var fit = eligible[person].First(f => f.Source == source);
            result[person.Id] = fit.Dress(person, hair, clothes);
        });
    }

    private FittedLook Dress(PersonRecord child, Dictionary<string, int> hairstyles, Dictionary<string, int> outfits)
    {
        // Spread the available styles across town. Each choice still comes
        // from this exact head and uses its own keyed roll to break ties.
        string Pick(IEnumerable<string> options, string purpose, Dictionary<string, int> counts)
        {
            string id = options.OrderBy(counts.GetValueOrDefault)
                .ThenBy(k => KeyedDraw.Hash(child.RecipeSeed, Face.Id, $"child-{purpose}", k)).First();
            counts[id] = counts.GetValueOrDefault(id) + 1;
            return id;
        }

        string hair = Pick(Face.Hair, "hair", hairstyles);
        string design = Pick(Cuts.Select(c => c.Id), "outfit", outfits);
        var cut = Cuts.First(c => c.Id == design);
        int dye = KeyedDraw.RangeInt(child.RecipeSeed, Face.Id, "child-colorway", cut.Id, 0, Dyes.Length - 1);
        var band = child.Look.Childhood!;
        return new(Face.Id, Face, cut, Dyes[dye], null, hair, "none", HatFit.Standard,
            new(band.Id, band.HeightCm, 1f), child.Look.EyeColour);
    }
}
