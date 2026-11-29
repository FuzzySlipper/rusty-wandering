using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// The range network and its peaks (#11255, Patch 2026-11-29): ranges blend where they meet, peaks are calibrated to their
/// summits and switch off on their own, and the ancient tower peaks stand apart from the ranges' highest ground, alone over
/// gentler land, each with a crown the tower interiors can find.
/// </summary>
internal static class PeakChecks
{
    private const ulong Seed = 19;
    /// <summary>Patch: "at minimum a half dozen" ancient tower peaks.</summary>
    private const int LeastTowers = 6;
    /// <summary>A tower stands at least this far (map units) from every range's crest line: apart from its highest ground.</summary>
    private const double TowerClearOfCrest = 0.1;
    /// <summary>A crown stands within this of the summit its peak asks for (calibration's tolerance on the continent).</summary>
    private const double SummitToleranceMetres = 400;
    /// <summary>The land about a tower, measured in a ring this far out (metres), stands at least this far below its crown.</summary>
    private const double RingInnerMetres = 22_000, RingOuterMetres = 30_000, LeastRiseMetres = 2_500;

    internal static void Design()
    {
        ContinentDesign design = ContinentDesign.For(MapScale.DefaultContinentalSize)!;
        DesignPeak[] towers = [.. design.AncientTowers];
        Check.That(towers.Length >= LeastTowers, $"the design asks for at least {LeastTowers} ancient tower peaks ({towers.Length})");
        foreach (DesignPeak tower in towers)
        {
            double nearest = design.Belts.Min(belt => belt.Nearest(tower.At[0], tower.At[1]).Distance);
            Check.That(nearest >= TowerClearOfCrest, $"{tower.Name} stands apart from every range's crest line ({nearest:F3} map units)");
        }

        // Where two ranges meet, their uplift blends: higher than either alone, never lower.
        Check.That(ContinentDesign.Blend(1000, 1000) > 1000 && ContinentDesign.Blend(1000, 0) == 1000 && ContinentDesign.Blend(1000, 600) >= 1000,
            "ranges meeting blend into a knot, and a lone range keeps its own height");
        Check.That(Math.Abs(ContinentDesign.Blend(2000, 1600) - (2 * ContinentDesign.Blend(1000, 800))) < 1e-9, "the blend scales with the ranges, so calibration's gains stay linear");

        // A peak is its own influence, switched off alone.
        IReadOnlyList<TerrainInfluence> rules = TerrainInfluences.For(new(design, MapRecipe.Default));
        Check.That(rules.Count(rule => rule.Id.StartsWith("peak:", StringComparison.Ordinal) && rule.Without is not null) == design.Peaks.Count,
            "every peak is listed as an influence that can be switched off");
        bool refused = false;
        try { _ = (design with { Peaks = [new DesignPeak { Name = "A peak of no kind", Kind = "Volcano", Height = 3000 }] }).Validate(); }
        catch (InvalidDataException) { refused = true; }
        Check.That(refused, "a peak of an unknown kind is refused");
    }

    internal static void Continent()
    {
        TerrainConfiguration configuration = new(Seed, MapScale.DefaultContinentalSize);
        WorldMap map = WorldMapGenerator.Generate(configuration);
        ContinentDesign design = ContinentDesign.For(configuration.Size)!;
        IReadOnlyList<AncientTowerCrown> crowns = AncientTowers.Crowns(map);
        DesignPeak[] towers = [.. design.AncientTowers];
        Check.That(crowns.Count == towers.Length, $"every ancient tower peak has its crown ({crowns.Count} of {towers.Length})");
        for (int k = 0; k < Math.Min(crowns.Count, towers.Length); k++)
        {
            AncientTowerCrown crown = crowns[k];
            DesignPeak tower = towers[k];
            Check.That(Math.Abs(crown.Elevation - tower.Height) <= SummitToleranceMetres, $"{tower.Name}'s crown stands near the summit asked ({crown.Elevation:F0} m of {tower.Height:F0} m)");
            List<double> ring = [];
            for (double angle = 0; angle < Math.Tau; angle += Math.Tau / 48)
                for (double r = RingInnerMetres; r <= RingOuterMetres; r += 2_000)
                    ring.Add(map.Sample(crown.X + (r * Math.Cos(angle)), crown.Z + (r * Math.Sin(angle))).Elevation);
            ring.Sort();
            double median = ring[ring.Count / 2];
            Check.That(crown.Elevation - median >= LeastRiseMetres, $"{tower.Name} rises alone over gentler land ({crown.Elevation - median:F0} m over the land {RingInnerMetres / 1000:F0}-{RingOuterMetres / 1000:F0} km out)");
        }

        Check.That(ReferenceEquals(crowns, AncientTowers.Crowns(map)), "a continent's crowns are found once");
    }
}
