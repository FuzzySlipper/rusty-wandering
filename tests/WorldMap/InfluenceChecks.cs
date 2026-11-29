using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// The rock model and the design's typed areas (#11227): the rock's kind agrees with its fields, a design area's rock and
/// dryness reach the generated continent, and the influence list names every rule with a way to switch it off.
/// </summary>
internal static class InfluenceChecks
{
    private const ulong Seed = 19;
    /// <summary>The proposal area: the frontier's dry central plateau, asked to be sandstone and drier.</summary>
    private const double AreaU = 0.02, AreaV = 0.3, AreaRadius = 0.22;
    /// <summary>Within this share of the area's radius its weight is high enough that the asked rock must hold.</summary>
    private const double CoreShare = 0.3;
    private const double AskedDryness = 0.5;

    internal static void Rules()
    {
        // The kinds partition the fields: limestone where soluble, else by hardness.
        Check.That(Lithology.Classify(0.9, Lithology.KarstThreshold) == RockKind.Limestone, "soluble rock is limestone however hard");
        Check.That(Lithology.Classify(Lithology.CrystallineHardness, 0) == RockKind.Crystalline, "the hardest insoluble rock is crystalline");
        Check.That(Lithology.Classify(Lithology.SandstoneHardness, 0) == RockKind.Sandstone, "middling insoluble rock is sandstone");
        Check.That(Lithology.Classify(Lithology.SandstoneHardness - 0.01, 0) == RockKind.Shale, "soft insoluble rock is shale");
        Check.That(RockKinds.All.Select(kind => kind.Kind).SequenceEqual(Enum.GetValues<RockKind>()), "every rock kind has its definition, in order");
        foreach (RockDefinition kind in RockKinds.All)
        {
            // A kind's typical hardness, with the variation a design area keeps, classifies as the kind itself.
            double low = kind.TypicalHardness - (Lithology.KindVariation / 2), high = kind.TypicalHardness + (Lithology.KindVariation / 2);
            double solubility = kind.Soluble ? Lithology.KarstThreshold + Lithology.KindSolubilityMargin : Lithology.KarstThreshold - Lithology.KindSolubilityMargin;
            Check.That(Lithology.Classify(low, solubility) == kind.Kind && Lithology.Classify(high - 1e-9, solubility) == kind.Kind,
                $"a design area asking for {kind.Name} gets {kind.Name} across its variation");
        }

        bool refused = false;
        try { _ = Proposal(rock: "Basalt"); }
        catch (InvalidDataException) { refused = true; }
        Check.That(refused, "a design area naming an unknown rock is refused");
    }

    internal static void Continent()
    {
        TerrainConfiguration configuration = new(Seed, MapScale.DefaultContinentalSize);
        ContinentDesign game = ContinentDesign.For(configuration.Size)!;
        ContinentDesign proposal = Proposal(rock: nameof(RockKind.Sandstone));
        WorldMap before = WorldMapGenerator.Generate(configuration);
        WorldMap after = new(configuration, MapSimulation.Run(configuration, MapRecipe.Default, proposal));

        int core = 0, sandstone = 0;
        double drierBefore = 0, drierAfter = 0;
        for (int i = 0; i < after.Grid.Count; i++)
        {
            double x = after.Grid.X(i), z = after.Grid.Z(i), u = x / after.Radius, v = z / after.Radius;
            if (Math.Sqrt(((u - AreaU) * (u - AreaU)) + ((v - AreaV) * (v - AreaV))) > AreaRadius * CoreShare) continue;
            if (after.Fields.Elevation[i] < GenerationConstants.WaterLevel) continue;
            core++;
            if (Lithology.At(after, x, z, proposal).Kind == RockKind.Sandstone) sandstone++;
            drierBefore += before.Fields.Moisture[i];
            drierAfter += after.Fields.Moisture[i];
        }

        Check.That(core > 0 && sandstone == core, $"a design area asking for sandstone is sandstone across its core ({sandstone} of {core} nodes)");
        Check.That(drierAfter < drierBefore, $"a design area asking to be drier is drier ({drierBefore / Math.Max(1, core):F3} to {drierAfter / Math.Max(1, core):F3} mean moisture)");

        IReadOnlyList<TerrainInfluence> rules = TerrainInfluences.For(new(proposal, MapRecipe.Default));
        Check.That(rules.Select(rule => rule.Id).Distinct().Count() == rules.Count, "every influence has its own id");
        string area = $"area:{proposal.Areas.Count - 1}";
        Check.That(rules.Any(rule => rule.Id == $"{area}:rock" && rule.Without is not null)
            && rules.Any(rule => rule.Id == $"{area}:dryness" && rule.Without is not null)
            && rules.Any(rule => rule.Id == $"{area}:landform"),
            "an area's rock, dryness and landform are each listed as their own rule");
        InfluenceSource rockless = rules.Single(rule => rule.Id == $"{area}:rock").Without!(new(proposal, MapRecipe.Default));
        Check.That(rockless.Design!.Areas[^1].Rock is null && rockless.Design.Areas[^1].Dryness == AskedDryness,
            "switching an area's rock off leaves its other tendencies");
        Check.That(TerrainInfluences.For(new(game, MapRecipe.Default)).Count(rule => rule.Id.StartsWith("belt:", StringComparison.Ordinal)) == game.Belts.Count,
            "every belt of the game's design is listed");
    }

    private static ContinentDesign Proposal(string rock)
    {
        ContinentDesign game = ContinentDesign.For(MapScale.DefaultContinentalSize)!;
        return (game with
        {
            Name = "influence-check",
            Areas = [.. game.Areas, new DesignArea
            {
                Name = "The high desert", At = [AreaU, AreaV], Radius = AreaRadius, Rock = rock, Dryness = AskedDryness,
                Landform = nameof(DesignLandform.CanyonCountry),
            }],
        }).Validate();
    }
}
