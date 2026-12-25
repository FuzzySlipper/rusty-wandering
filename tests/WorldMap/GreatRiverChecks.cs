using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Water;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using RustyWorlds.Land;
using Lake = CraftSurvive.Game.Modules.WorldGen.Lake;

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
        Check.That(trunk.Mouth.Flow >= RiverShaping.Waterways.GreatFlow && trunk.Mouth.Class == Navigability.Great, $"seed {seed}: the trunk is a great river at its mouth ({trunk.Mouth.Flow:F0} m³/s)");
        Check.That(trunk.LengthMetres >= LeastLengthMetres, $"seed {seed}: the trunk runs the interior ({trunk.LengthMetres / 1000:F0} km)");
        Check.That(trunk.Tributaries.Canoe >= LeastCanoeTributaries, $"seed {seed}: tributaries gather into the trunk ({trunk.Tributaries.Canoe} canoe rivers join it)");
        Check.That(trunk.Mouth.Channel == ChannelType.Estuary, $"seed {seed}: the trunk meets the sea in an estuary ({trunk.Mouth.Channel})");
        Check.That(trunk.CanyonNodes == 0, $"seed {seed}: no canyon cuts the trunk's floodplain ({trunk.CanyonNodes} nodes)");
        Check.That(trunk.FloodplainMetres.Widest >= 5_000, $"seed {seed}: the trunk's floodplain opens kilometres wide ({trunk.FloodplainMetres.Widest:F0} m at its widest)");
        Check.That(Settlements.For(map).FirstOrDefault(s => s.Kind == SettlementKind.Port) is Settlement port && port.Reach == trunk.Mouth.Id,
            $"seed {seed}: the start's port stands at the trunk's mouth");
        Meanders(map, trunk);
        FloodplainWatersOn(map, trunk);
    }

    /// <summary>On the lower course, at least this share of the trunk's nodes stand half the meanders' amplitude off the course.</summary>
    private const double LeastSwungShare = 0.25;

    /// <summary>And at least this share on each side of it: the trunk swings both ways.</summary>
    private const double LeastSideShare = 0.1;

    /// <summary>At least this share of the lower course's trunk nodes run in the meandering channel: the trunk takes the meanders.</summary>
    private const double LeastOnChannelShare = 0.8;

    /// <summary>
    /// The trunk's meanders (#11435): on its lower course, above the estuary, the trunk itself winds across its floor - it runs
    /// in the meandering channel, a good share of its nodes stand well off the drawn course, on both sides - and never leaves the floor.
    /// </summary>
    private static void Meanders(WorldMap map, GreatRiverTrunk trunk)
    {
        ulong seed = map.Configuration.Seed;
        GreatRiverCourse course = trunk.Course;
        if (!course.Meanders) return;
        MapGrid grid = MapRegions.For(map).Drainage.Grid;
        double from = course.River.MeanderFrom + 0.1, to = 1 - (2 * course.EstuaryLength / course.Length);
        double amplitude = course.River.MeanderAmplitude * course.River.FloorHalfWidth;
        double onChannel = (course.River.ChannelHalfWidthMetres + grid.Spacing) / map.Radius;
        int lower = 0, swung = 0, left = 0, right = 0, off = 0, inChannel = 0;
        foreach (int node in trunk.Stem.SelectMany(reach => reach.Nodes).Distinct())
        {
            (double distance, int side, double share) = course.Nearest(grid.X(node) / map.Radius, grid.Z(node) / map.Radius);
            if (share < from || share > to) continue;
            lower++;
            if (distance > course.River.FloorHalfWidth) off++;
            if (course.ChannelDistance(grid.X(node) / map.Radius, grid.Z(node) / map.Radius) <= onChannel) inChannel++;
            if (distance < amplitude / 2) continue;
            swung++;
            if (side > 0) left++;
            else right++;
        }

        Console.WriteLine($"great river, seed {seed}: {inChannel} of {lower} lower-course trunk nodes in the meandering channel, {swung} swung half a meander off the course ({left} left, {right} right), {off} off the floor");
        Check.That(lower > 0 && inChannel >= lower * LeastOnChannelShare, $"seed {seed}: the trunk runs in its meandering channel on its lower course ({inChannel} of {lower} nodes)");
        Check.That(lower > 0 && swung >= lower * LeastSwungShare && left >= lower * LeastSideShare && right >= lower * LeastSideShare,
            $"seed {seed}: the trunk meanders across its floor on its lower course ({swung} of {lower} nodes half a meander off the course, {left} left and {right} right)");
        Check.That(off == 0, $"seed {seed}: the meandering trunk keeps to its floor ({off} nodes beyond it)");
    }

    /// <summary>What the floodplain must hold of still water: oxbow lakes and backwaters.</summary>
    private const int LeastOxbows = 4, LeastBackwaters = 3;

    /// <summary>A still water's banks are judged this far beyond its edge, and perched where they stand this far below it (m).</summary>
    private const double WaterBankProbe = 4, WaterPerched = 0.5;

    /// <summary>A seated town may stand a little off its chosen site; its waters keep this much of their clearance from it (m).</summary>
    private const double SeatedSlack = 500;

    /// <summary>
    /// The trunk's floodplain waters on the walked ground: enough oxbows and backwaters, each water where it is drawn (an oxbow
    /// a lake, a backwater the trunk's own still water), its banks over its water, and clear of every town.
    /// </summary>
    private static void FloodplainWatersOn(WorldMap map, GreatRiverTrunk trunk)
    {
        ulong seed = map.Configuration.Seed, noise = map.Configuration.Contract.GeographyNoiseSeed;
        MapRegions regions = MapRegions.For(map);
        FloodplainWaters waters = regions.FloodplainWaters;
        int oxbows = waters.Oxbows.Count(), backwaters = waters.Backwaters.Count();
        Console.WriteLine($"great river floodplain, seed {seed}: {oxbows} oxbow lakes, {backwaters} backwaters");
        Check.That(oxbows >= LeastOxbows && backwaters >= LeastBackwaters,
            $"seed {seed}: the trunk's floodplain holds oxbow lakes and backwaters ({oxbows} and {backwaters}, at least {LeastOxbows} and {LeastBackwaters})");

        HashSet<int> stem = [.. trunk.Stem.Select(reach => reach.Id)];
        int wrong = 0, samples = 0, perched = 0;
        double deepest = 0;
        // Sample representative oxbows and backwaters grouped by region tile so checking banks does not thrash the tile cache across 600 km.
        FloodplainWater[] sampled =
        [
            .. SampleSpread([.. waters.Oxbows], 4),
            .. SampleSpread([.. waters.Backwaters], 2),
        ];
        Array.Sort(sampled, (a, b) => MapRegions.TileAt(a.Middle.X, a.Middle.Z).CompareTo(MapRegions.TileAt(b.Middle.X, b.Middle.Z)));
        foreach (FloodplainWater water in sampled)
        {
            FloodplainWater.Point middle = water.Middle;
            MapSample at = regions.Sample(middle.X, middle.Z);
            WaterBody body = WaterRules.Body(at, TerrainRecipe.NaturalGround(noise, at, middle.X, middle.Z));
            bool right = water.Kind == FloodplainWaterKind.Oxbow
                ? body == WaterBody.Lake
                : body == WaterBody.River && stem.Contains(at.RiverReach) && at.RiverFlowX == 0 && at.RiverFlowZ == 0;
            if (!right) wrong++;

            for (int k = 1; k + 1 < water.Line.Count; k += 4)
            {
                FloodplainWater.Point p = water.Line[k], before = water.Line[k - 1], after = water.Line[k + 1];
                double tx = after.X - before.X, tz = after.Z - before.Z, tl = Math.Sqrt((tx * tx) + (tz * tz));
                MapSample centre = regions.Sample(p.X, p.Z);
                double surface = WaterRules.Surface(centre);
                if (tl == 0 || surface <= GenerationConstants.WaterLevel || centre.InRiver && water.Kind == FloodplainWaterKind.Backwater && centre.RiverReach != water.Reach)
                    continue;
                foreach (int side in (int[])[-1, 1])
                {
                    double bx = p.X - (tz / tl * side * (p.HalfWidth + WaterBankProbe)), bz = p.Z + (tx / tl * side * (p.HalfWidth + WaterBankProbe));
                    MapSample beside = regions.Sample(bx, bz);
                    // A backwater's mouth opens into the trunk: its water there is the trunk's, not a bank.
                    if (beside.InRiver && WaterRules.Surface(beside) >= surface - WaterPerched) continue;
                    samples++;
                    double perch = surface - TerrainRecipe.NaturalGround(noise, beside, bx, bz);
                    if (perch > WaterPerched) perched++;
                    deepest = Math.Max(deepest, perch);
                }
            }
        }

        Check.That(wrong == 0, $"seed {seed}: every floodplain water is water where it is drawn, an oxbow a lake and a backwater the trunk's still water ({wrong} not)");
        Check.That(samples > 0 && perched == 0, $"seed {seed}: the floodplain waters' banks stand over their water ({perched} of {samples} bank samples below it, deepest {deepest:F1} m)");
        double keep = FloodplainWaters.SiteClearance - SeatedSlack;
        Check.That(waters.Waters.All(water => water.Line.All(p => Settlements.For(map).All(town => Square(town.X - p.X) + Square(town.Z - p.Z) >= keep * keep))),
            $"seed {seed}: no floodplain water comes within {keep / 1000:F1} km of a town");
        WaterOwnerKnowsTheWaters(map, sampled);
    }

    private static IEnumerable<FloodplainWater> SampleSpread(FloodplainWater[] list, int cap)
    {
        if (list.Length <= cap) return list;
        FloodplainWater[] picked = new FloodplainWater[cap];
        for (int i = 0; i < cap; i++) picked[i] = list[(int)((long)i * list.Length / cap)];
        return picked;
    }

    /// <summary>
    /// The water owner tells each oxbow as a lake of its own, past the map's lakes, whose waves a wind raises over its own area
    /// and which freezes as the trunk reach it lies by does; a backwater is that reach's still water.
    /// </summary>
    private static void WaterOwnerKnowsTheWaters(WorldMap map, IReadOnlyList<FloodplainWater> sampled)
    {
        ulong seed = map.Configuration.Seed;
        WaterModel water = new(map.Configuration.CreateRecipe(EngineTerrainDraws.Shared, map));
        int lakes = map.Lakes.Count, known = 0, oxbows = 0, waving = 0, frozen = 0, stilled = 0, thawed = 0, backwaters = 0, still = 0;
        HashSet<int> ids = [];
        foreach (FloodplainWater oxbow in sampled.Where(w => w.Kind == FloodplainWaterKind.Oxbow))
        {
            oxbows++;
            FloodplainWater.Point middle = oxbow.Middle;
            StubStage stage = new(oxbow.Reach);
            water.Stages = stage;
            WaterSample open = water.Sample(middle.X, middle.Z);
            if (open.Body == WaterBody.Lake && open.BodyId == water.OxbowLakeId(oxbow) && open.BodyId >= lakes && open.Wet) known++;
            ids.Add(open.BodyId);
            WaveExposure exposure = water.Exposure(open);
            if (exposure.FetchMetres > 0 && exposure.Coverage > 0) waving++;
            stage.Now = new(1, 1, 1, 0, Ice: true, Dry: false);
            WaterSample iced = water.Sample(middle.X, middle.Z);
            MapSample geography = MapRegions.For(map).Sample(middle.X, middle.Z);
            if (iced.Ice && water.State(geography, middle.X, middle.Z).Ice) frozen++;
            if (water.Exposure(iced) == WaveExposure.Still) stilled++;
            stage.Now = new(1, 1, 1, 0, Ice: false, Dry: false);
            if (!water.Sample(middle.X, middle.Z).Ice && !water.State(geography, middle.X, middle.Z).Ice) thawed++;
        }

        foreach (FloodplainWater backwater in sampled.Where(w => w.Kind == FloodplainWaterKind.Backwater))
        {
            backwaters++;
            water.Stages = null;
            WaterSample sample = water.Sample(backwater.Middle.X, backwater.Middle.Z);
            if (sample.Body == WaterBody.River && sample.BodyId == backwater.Reach && sample.CurrentX == 0 && sample.CurrentZ == 0) still++;
        }

        Check.That(oxbows > 0 && known == oxbows && ids.Count == oxbows,
            $"seed {seed}: the water owner tells every oxbow as a lake of its own past the map's {lakes} ({known} of {oxbows}, {ids.Count} distinct ids)");
        Check.That(waving == oxbows, $"seed {seed}: a wind raises waves over every open oxbow from its own area ({waving} of {oxbows})");
        Check.That(frozen == oxbows && stilled == oxbows && thawed == oxbows,
            $"seed {seed}: an oxbow freezes and thaws as the trunk reach it lies by, and its ice lies still ({frozen}, {stilled} and {thawed} of {oxbows})");
        Check.That(still == backwaters, $"seed {seed}: a backwater is the trunk reach's still water ({still} of {backwaters})");
    }

    private sealed class StubStage(int reach) : IWaterStage
    {
        internal ReachStage? Now { get; set; }

        public ReachStage? At(int asked) => asked == reach ? Now : null;

        public bool LakeIce(Lake lake) => false;
    }

    private static double Square(double v) => v * v;

    /// <summary>The golden seed's continent, generated once for the checks that read a second seed.</summary>
    internal static WorldMap GoldenMap => golden ??= WorldMapGenerator.Generate(new TerrainConfiguration(GoldenSeed, MapScale.DefaultContinentalSize));

    private static WorldMap? golden;

    /// <summary>The trunk on the golden seed's continent, besides the lane's own.</summary>
    internal static void Golden() => Continent(GoldenMap);
}
