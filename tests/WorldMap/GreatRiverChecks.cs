using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// The great central river (#11426): its course keeps clear of the ranges and varies with the seed, a design that draws it
/// over a range is refused, and on a generated continent one trunk drains a large share of the land to an estuary, carries
/// the start's port at its mouth and no canyon on its floodplain.
/// </summary>
internal static class GreatRiverChecks
{
    /// <summary>Seeds whose courses are resolved (cheap: no continent is generated) to see the course vary.</summary>
    private const int CourseSeeds = 48;

    /// <summary>The golden seed, generated besides the lane's continent so the trunk is checked on two seeds.</summary>
    internal const ulong GoldenSeed = 19;

    /// <summary>What the trunk must hold on a generated continent.</summary>
    private const double LeastShare = 0.18, LeastLengthMetres = 400_000;
    private const int LeastCanoeTributaries = 10;

    internal static void Rules()
    {
        ContinentDesign design = ContinentDesign.For(MapScale.DefaultContinentalSize)!;
        DesignGreatRiver river = design.GreatRiver!;
        Check.That(river.Courses.Count >= 2, $"the design gives the great river more than one course to draw from ({river.Courses.Count})");

        HashSet<int> choices = [];
        List<(double X, double Z)> mouths = [];
        bool clear = true, coast = true, same = true;
        for (ulong seed = 1; seed <= CourseSeeds; seed++)
        {
            GreatRiverCourse course = GreatRiverCourse.For(design, seed)!;
            same &= ReferenceEquals(course, GreatRiverCourse.For(design, seed));
            choices.Add(course.Choice);
            mouths.Add(course.Waypoints[^1]);
            // Head to mouth (the course runs on past the mouth out to sea, which may cross nothing either).
            clear &= course.Points.All(p => !GreatRiverCourse.Blocked(design, river, p.X, p.Z));
            coast &= Math.Abs(design.LandDistance(course.Waypoints[^1].X, course.Waypoints[^1].Z)) < 1e-6
                && design.LandAt(course.Waypoints[^1].X - 1e-3, course.Waypoints[^1].Z) is not { Forbidden: true };
        }

        Check.That(same, "a seed's course is resolved once and kept");
        Check.That(clear, $"every course over {CourseSeeds} seeds keeps clear of the ranges, peaks and height areas");
        Check.That(coast, "every course's mouth stands on the peninsula's drawn coast");
        Check.That(choices.Count == river.Courses.Count, $"over {CourseSeeds} seeds every course is drawn ({choices.Count} of {river.Courses.Count})");
        double spread = mouths.Max(a => mouths.Max(b => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)))));
        Check.That(spread * MapScale.DefaultContinentalSize / 2 > 100_000, $"the mouth moves with the seed ({spread * MapScale.DefaultContinentalSize / 2000:F0} km between the farthest two)");

        ContinentDesign blocked = design with { GreatRiver = river with { Courses = [[[design.Belts[0].Points[1][0], design.Belts[0].Points[1][1], 0], [-0.82, 0.22, 0]]] } };
        bool refused = false;
        try { _ = blocked.Validate(); }
        catch (InvalidDataException) { refused = true; }
        Check.That(refused, "a design whose great river is drawn over a range is refused");

        IReadOnlyList<TerrainInfluence> rules = TerrainInfluences.For(new(design, MapRecipe.Default));
        TerrainInfluence? rule = rules.SingleOrDefault(r => r.Id == "great-river");
        Check.That(rule is { Weight: not null, Without: not null } && rule.Without!(new(design, MapRecipe.Default)).Design!.GreatRiver is null,
            "the great river is listed as an influence with its footprint and a switch that takes it out");
    }

    /// <summary>The trunk on a generated continent: its share, flow, length, estuary, tributaries, port and floodplain.</summary>
    internal static void Continent(WorldMap map)
    {
        ulong seed = map.Configuration.Seed;
        GreatRiverTrunk? trunk = GreatRiverTrunk.For(map);
        Check.That(trunk is not null, $"seed {seed}: a trunk drains the great river's basin to the sea");
        if (trunk is null) return;
        Console.WriteLine($"great river, seed {seed}: course {trunk.Course.Choice + 1}, {trunk.LengthMetres / 1000:F0} km, {trunk.CatchmentShare:P1} of {trunk.InteriorSquareKilometres:F0} km², {trunk.Mouth.Flow:F0} m³/s, floodplain median {trunk.FloodplainMetres.Median:F0} m widest {trunk.FloodplainMetres.Widest:F0} m, {trunk.Tributaries.Canoe} canoe tributaries");
        Check.That(trunk.CatchmentShare >= LeastShare, $"seed {seed}: the trunk drains a large share of the playable land ({trunk.CatchmentShare:P1}, at least {LeastShare:P0})");
        Check.That(trunk.Mouth.Flow >= WaterNetwork.GreatFlow && trunk.Mouth.Class == Navigability.Great, $"seed {seed}: the trunk is a great river at its mouth ({trunk.Mouth.Flow:F0} m³/s)");
        Check.That(trunk.LengthMetres >= LeastLengthMetres, $"seed {seed}: the trunk runs the interior ({trunk.LengthMetres / 1000:F0} km)");
        Check.That(trunk.Tributaries.Canoe >= LeastCanoeTributaries, $"seed {seed}: tributaries gather into the trunk ({trunk.Tributaries.Canoe} canoe rivers join it)");
        Check.That(trunk.Mouth.Channel == ChannelType.Estuary, $"seed {seed}: the trunk meets the sea in an estuary ({trunk.Mouth.Channel})");
        Check.That(trunk.CanyonNodes == 0, $"seed {seed}: no canyon cuts the trunk's floodplain ({trunk.CanyonNodes} nodes)");
        Check.That(trunk.FloodplainMetres.Widest >= 5_000, $"seed {seed}: the trunk's floodplain opens kilometres wide ({trunk.FloodplainMetres.Widest:F0} m at its widest)");
        Check.That(Settlements.For(map).FirstOrDefault(s => s.Kind == SettlementKind.Port) is Settlement port && port.Reach == trunk.Mouth.Id,
            $"seed {seed}: the start's port stands at the trunk's mouth");
    }

    /// <summary>The trunk on the golden seed's continent, besides the lane's own.</summary>
    internal static void Golden() => Continent(WorldMapGenerator.Generate(new TerrainConfiguration(GoldenSeed, MapScale.DefaultContinentalSize)));
}
