using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;

/// <summary>
/// The canyon layer (#11227): a canyon's cross-section climbs to its rim through its beds (#11288), near-vertical cliffs
/// and slopes over ledges, its apron never lowers the ground about it, and cut into a continent's walked ground it leaves a floor at its
/// river and walls a walker meets as a cliff, column to column.
/// </summary>
internal static class CanyonChecks
{
    private const ulong Seed = 19;
    private const double Depth = 150, FloorHalfWidth = 20, Floor = 500;
    /// <summary>A cliff's steepest rise a metre: a hard bed rises at 1 / CanyonProfile.CliffRunPerRise, about 5.6.</summary>
    private const double LeastCliffSlope = 4;
    /// <summary>A canyon's walls in the walked ground must drop at least this share of its depth within this share of it, horizontally.</summary>
    private const double WallDropShare = 0.6, WallRunShare = 0.5;
    /// <summary>Another canyon's cut may stand this much lower than the walked canyon's across its walk, metres.</summary>
    private const double OtherCutSlack = 1;
    /// <summary>The walked check reads a placed canyon at least this deep.</summary>
    private const double WalkedDepth = 60;
    /// <summary>
    /// A canyon's river may stand this far past its floor's edge (the centreline thins the river's points), and its floor this far
    /// off its banks (within a channel's least depth; the thinning holds the surface to 0.05 m, the rest is where a bend's nearest
    /// point and the cut's own differ).
    /// </summary>
    private const double OnFloorSlack = 1.5, FloorSlack = 0.5;
    /// <summary>A reach counts as re-graded to a new slope where its two ends are lowered by more than this much apart.</summary>
    private const double RegradedSlopeMetres = 5;
    private const double FloorTolerance = 1.5;
    /// <summary>How much nearer another point of the river may come to a walk across than the walk's own start, metres.</summary>
    private const double StraightSlack = 3;
    /// <summary>A remnant wall stands on the band if its ground is this far below the band's foot to this far above its top (the set-back climbs the fill).</summary>
    private const double RemnantBandSlack = 2, RemnantBandRise = 4;
    /// <summary>At least this share of remnant walls and rubble must stand where they belong (a union of cuts can move a spot's ground a little).</summary>
    private const double RemnantShare = 0.9;
    /// <summary>A ledge is looked for along this much of a canyon, at this step.</summary>
    private const double LedgeSearchMetres = 2000, LedgeSearchStepMetres = 40;
    /// <summary>The cut-down check reads a canyon this far apart along it, across it at this step, and allows this much over the land.</summary>
    private const double CutDownStationMetres = 250, CutDownStepMetres = 8, CutDownSlack = 0.5;
    /// <summary>A sample is the station's own canyon's where the cut deciding it is centred this near the station.</summary>
    private const double CutDownOwnMetres = 60;

    internal static void Profile()
    {
        foreach (RockDefinition kind in RockKinds.All)
        {
            CanyonInfluence canyon = new(0, Floor, Depth, FloorHalfWidth, kind.Kind);
            double end = CanyonProfile.WallEnd(canyon);
            bool monotone = true;
            double steepest = 0, previous = 0;
            int benches = 0;
            bool onBench = false;
            for (double d = 0; d <= end + 5; d += 0.25)
            {
                double rise = CanyonProfile.Rise(canyon, d);
                monotone &= rise >= previous - 1e-9;
                steepest = Math.Max(steepest, (rise - previous) / 0.25);
                bool flat = d > FloorHalfWidth && d < end && Math.Abs(rise - previous) < 1e-9 && rise > 0;
                if (flat && !onBench) benches++;
                onBench = flat;
                previous = rise;
            }

            Check.That(CanyonProfile.Rise(canyon, FloorHalfWidth) == 0 && Math.Abs(CanyonProfile.Rise(canyon, end) - Depth) < 1e-6,
                $"{kind.Name}: the floor is level to its edge and the walls reach the rim");
            Check.That(monotone && steepest >= LeastCliffSlope, $"{kind.Name}: the walls only climb, their cliffs at least {LeastCliffSlope}:1 ({steepest:F1}:1)");
            Check.That(kind.BedContrast > 0 ? benches > 0 : benches == 0, $"{kind.Name}: {(kind.BedContrast > 0 ? "bedded rock steps in benches" : "massive rock stands as one cliff")} ({benches})");
        }

        // The apron never lowers ground beyond the walls that stands below the rim, and the floor is the floor.
        CanyonInfluence sandstone = new(0, Floor, Depth, FloorHalfWidth, RockKind.Sandstone);
        double wallEnd = CanyonProfile.WallEnd(sandstone);
        bool apron = true;
        for (double d = wallEnd; d < CanyonProfile.Reach(sandstone); d += 10)
            for (double ground = Floor; ground <= Floor + Depth; ground += 15)
                apron &= CanyonProfile.Cut(new MapSample(ground, 0.5, 0.2, 0.3, 0.5), sandstone with { Distance = d }).Elevation >= ground;
        Check.That(apron, "a canyon's apron raises the ground about its rim and never lowers it");
        MapSample floor = CanyonProfile.Cut(new MapSample(Floor + 80, 0.5, 0.2, 0.3, 0.5), sandstone with { Distance = FloorHalfWidth / 2 });
        MapSample wall = CanyonProfile.Cut(new MapSample(Floor + 80, 0.5, 0.2, 0.3, 0.5), sandstone with { Distance = FloorHalfWidth + 2 });
        Check.That(floor.Elevation == Floor && floor.CanyonDepth == Depth && floor.CanyonWall == 0, "a canyon's floor stands at its floor");
        Check.That(wall.Rock == 1 && wall.Detail == 0 && wall.CanyonWall == 1, "a canyon's cliffs are bare stone with no walked relief");
        // A bench (a ledge, #11288) is no rock of its own (#11246), as the floor is not, so its level top takes the ledge's cover;
        // the slope above it is rock again. A ledge wanders along the canyon (#11288), so it is looked for along it.
        double ledgeStart = double.NaN, ledgeEnd = double.NaN;
        for (double along = 0; along < LedgeSearchMetres && double.IsNaN(ledgeEnd); along += LedgeSearchStepMetres)
        {
            sandstone = sandstone with { CentreX = along };
            ledgeStart = double.NaN;
            for (double d = FloorHalfWidth; d < wallEnd && double.IsNaN(ledgeEnd); d += 0.1)
            {
                bool on = CanyonProfile.OnBench(sandstone, d);
                if (on && double.IsNaN(ledgeStart)) ledgeStart = d;
                else if (!on && !double.IsNaN(ledgeStart)) ledgeEnd = d;
            }
        }

        Check.That(!double.IsNaN(ledgeEnd), $"a sandstone wall has a ledge somewhere along {LedgeSearchMetres} m of canyon");
        double middle = (ledgeStart + ledgeEnd) / 2;
        MapSample bench = CanyonProfile.Cut(new MapSample(Floor + Depth, 0.5, 0.2, 0.3, 0.5), sandstone with { Distance = middle });
        MapSample above = CanyonProfile.Cut(new MapSample(Floor + Depth, 0.5, 0.2, 0.3, 0.5), sandstone with { Distance = ledgeEnd + 0.5 });
        Check.That(bench.Rock == 0 && bench.Detail == 0 && bench.CanyonWall == 1
            && Math.Abs(bench.Elevation - (Floor + CanyonProfile.Rise(sandstone, ledgeStart + 0.05))) < 1e-9,
            $"a canyon's ledge is level ({bench.Elevation - Floor:F1} m) and bare of rock ({bench.Rock})");
        Check.That(above.Rock == 1 && above.Elevation > bench.Elevation
            && !CanyonProfile.OnBench(sandstone, FloorHalfWidth / 2) && !CanyonProfile.OnBench(sandstone, wallEnd + 1),
            "the slope above a ledge, the floor and the ground beyond the rim are not benches");
        // The walls' end is looked up from tables summed bed by bed (#11288); it must be the walk's own.
        double worst = 0;
        Random draws = new(11288);
        foreach (RockDefinition kind in RockKinds.All)
            for (int i = 0; i < 400; i++)
            {
                CanyonInfluence any = new(0, draws.NextDouble() * 3000, 1 + (draws.NextDouble() * 450), FloorHalfWidth, kind.Kind);
                worst = Math.Max(worst, Math.Abs(CanyonProfile.WidestRunTabled(any, any.Depth) - CanyonProfile.WidestRunWalked(any, any.Depth)));
            }

        Check.That(worst < 1e-6, $"the walls' end by the tables is the walk's ({worst:E1} m apart at worst)");
        // The beds lie by height (#11288): a canyon whose floor stands a bed higher shows the same bed tops at the same heights.
        CanyonInfluence higher = sandstone with { Floor = Floor + 7 };
        Check.That(LedgeHeights(sandstone).Intersect(LedgeHeights(higher)).Any(), "the beds lie by the world's height, not the canyon's");
    }

    /// <summary>The world heights of a wall's ledges, to a tenth of a metre.</summary>
    private static HashSet<double> LedgeHeights(CanyonInfluence canyon)
    {
        HashSet<double> heights = [];
        double end = CanyonProfile.WallEnd(canyon);
        for (double d = canyon.FloorHalfWidth; d < end; d += 0.1)
            if (CanyonProfile.OnBench(canyon, d)) heights.Add(Math.Round(canyon.Floor + CanyonProfile.Rise(canyon, d), 1));
        return heights;
    }

    /// <summary>
    /// The golden continent's placed canyons against its final rivers (R11227-1): every canyon is resolved from its reach's river
    /// as finally re-graded and shaped, so that river runs on the canyon's floor (its channel inside the floor, the floor at its
    /// banks) - side canyons at their confluences and reaches whose re-grading changed their slope included. Then one deep
    /// canyon read through the walked ground: a floor at its river and walls a walker meets as a cliff, column to column.
    /// </summary>
    /// <summary>The golden continent, generated once for the walked and ruin checks.</summary>
    private static readonly Lazy<(TerrainConfiguration Configuration, WorldMap Map, MapRegions Regions)> Golden = new(() =>
    {
        TerrainConfiguration configuration = new(Seed, MapScale.DefaultContinentalSize);
        WorldMap map = WorldMapGenerator.Generate(configuration);
        return (configuration, map, MapRegions.For(map));
    });

    internal static void Walked()
    {
        (TerrainConfiguration configuration, WorldMap map, MapRegions regions) = Golden.Value;
        MapDrainage drainage = regions.Drainage;
        IReadOnlyList<PlacedCanyon> placed = drainage.PlacedCanyons;
        Check.That(placed.Count > 0 && placed.Any(c => c.Side), $"the canyon rule places canyons and side canyons on the golden continent ({placed.Count})");

        (int checkedPoints, int offFloor, int floorOff, double worstOff, double worstFloor) = OnFloors(drainage, placed);
        int regradedSlope = 0;
        foreach (CanyonPlan plan in drainage.CanyonPlans)
            if (plan.Lowered.Length > 1 && Math.Abs(plan.Lowered[0] - plan.Lowered[^1]) > RegradedSlopeMetres) regradedSlope++;
        Check.That(checkedPoints > 0 && offFloor == 0,
            $"every canyon's final river runs on its floor ({offFloor} of {checkedPoints} river points off it, worst {worstOff:F1} m; {regradedSlope} reaches re-graded to a new slope, {placed.Count(c => c.Side)} side canyons)");
        Check.That(floorOff == 0, $"every canyon's floor stands at its final river's banks ({floorOff} of {checkedPoints} off by more than {FloorSlack} m, worst {worstFloor:F2} m)");
        Check.That(regradedSlope > 0, "some canyon reaches are re-graded to a new slope, so the check covers them");

        // One deep canyon through the walked ground, on a straight stretch: a walk across from it stays nearest its own point
        // of the river all the way to the rim, so no other bend of a meandering river cuts across the walk.
        TerrainRecipe recipe = configuration.CreateRecipe(EngineTerrainDraws.Shared, map);
        (CanyonPoint At, double AcrossX, double AcrossZ, PlacedCanyon Canyon)? straight = null;
        foreach (PlacedCanyon canyon in placed.Where(c => !c.Side && c.DeepestMetres >= WalkedDepth).OrderByDescending(c => c.DeepestMetres))
        {
            CanyonPoint[] points = canyon.Canyon.Points;
            for (int s = 1; s < points.Length - 1 && straight is null; s++)
            {
                CanyonPoint a = points[s], b = points[s + 1];
                if (a.Depth < WalkedDepth) continue;
                double length = Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Z - a.Z) * (b.Z - a.Z)));
                (double ax, double az) = (-(b.Z - a.Z) / length, (b.X - a.X) / length);
                // Walk up the side whose land stands higher: each side's rim is held to its own land beside it.
                double SideDepth(double sx, double sz) => regions.CanyonAt(a.X + (sx * (a.FloorHalfWidth + 1)), a.Z + (sz * (a.FloorHalfWidth + 1)))?.Depth ?? 0;
                if (SideDepth(-ax, -az) > SideDepth(ax, az)) (ax, az) = (-ax, -az);
                if (SideDepth(ax, az) < WalkedDepth) continue;
                double walk = CanyonProfile.WallEnd(new CanyonInfluence(0, a.Floor, a.Depth, a.FloorHalfWidth, a.Rock)) + 2;
                // ...and where no other canyon's cut (a side canyon, a neighbouring reach) lies lower than this one's across the walk.
                bool clear = true;
                for (double d = 0; d <= walk && clear; d += 4)
                {
                    double x = a.X + (ax * d), z = a.Z + (az * d);
                    clear = points.All(p => Math.Sqrt(((p.X - x) * (p.X - x)) + ((p.Z - z) * (p.Z - z))) >= d - StraightSlack);
                    if (clear && regions.Canyons.At(x, z) is CanyonInfluence any && Nearest(points, x, z) is CanyonInfluence own)
                        clear = any.Floor + CanyonProfile.Rise(any, any.Distance) >= own.Floor + CanyonProfile.Rise(own, own.Distance) - OtherCutSlack;
                }

                if (clear) straight = (a, ax, az, canyon);
            }

            if (straight is not null) break;
        }

        Check.That(straight is not null, $"a canyon at least {WalkedDepth} m deep has a straight stretch to walk across");
        if (straight is not { } chosen) return;
        CanyonPoint at = chosen.At;
        CanyonInfluence here = regions.CanyonAt(at.X + (chosen.AcrossX * (at.FloorHalfWidth + 1)), at.Z + (chosen.AcrossZ * (at.FloorHalfWidth + 1)))!.Value;
        double wallEnd = CanyonProfile.WallEnd(here);
        double floorGround = recipe.ContinuousHeightAt((long)Math.Floor(at.X + (chosen.AcrossX * (here.FloorHalfWidth - 2))), (long)Math.Floor(at.Z + (chosen.AcrossZ * (here.FloorHalfWidth - 2))));
        Check.That(Math.Abs(floorGround - at.Floor) < FloorTolerance, $"the walked floor stands at the canyon's floor ({floorGround:F1} m on a floor at {at.Floor:F1} m)");
        double steepest = 0, previous = floorGround, rimGround = floorGround;
        int wallColumns = 0;
        for (double d = here.FloorHalfWidth; d <= wallEnd + 2; d += 1)
        {
            long x = (long)Math.Floor(at.X + (chosen.AcrossX * d)), z = (long)Math.Floor(at.Z + (chosen.AcrossZ * d));
            double ground = recipe.ContinuousHeightAt(x, z);
            steepest = Math.Max(steepest, ground - previous);
            previous = ground;
            rimGround = Math.Max(rimGround, ground);
            if (recipe.Geography(x, z).CanyonWall == 1) wallColumns++;
        }

        Check.That(rimGround - floorGround >= here.Depth * WallDropShare, $"the walked ground climbs {rimGround - floorGround:F0} m of a {here.Depth:F0} m canyon from floor to rim over {wallEnd - here.FloorHalfWidth:F0} m");
        Check.That(steepest >= LeastCliffSlope && wallColumns > 0, $"the walls rise up to {steepest:F1} m between neighbouring walked columns ({wallColumns} wall columns)");
        Console.WriteLine(FormattableString.Invariant($"canyon on reach {chosen.Canyon.Canyon.Reach} at {at.X:F0},{at.Z:F0}: depth {here.Depth:F0} m, floor {floorGround:F1} m, rim {rimGround:F1} m, steepest {steepest:F1} m/m, wall run {wallEnd - here.FloorHalfWidth:F0} m; {checkedPoints} river points on their floors"));

        // Cut down, never built up: across the walked canyon, every station and both sides, the ground its own cut shapes stands no
        // higher than the highest of the ground that stood there and the land just past the canyon's reach. (Where another
        // canyon's cut lies lower, that canyon shapes the ground, held to its own land beside it.)
        int stations = 0, raised = 0;
        double worstRaise = 0;
        CanyonPoint[] line = chosen.Canyon.Canyon.Points;
        double run = CutDownStationMetres;
        for (int k = 1; k + 1 < line.Length; k++)
        {
            run += Math.Sqrt(((line[k].X - line[k - 1].X) * (line[k].X - line[k - 1].X)) + ((line[k].Z - line[k - 1].Z) * (line[k].Z - line[k - 1].Z)));
            if (run < CutDownStationMetres || line[k].Depth <= 0) continue;
            run = 0;
            double dx = line[k + 1].X - line[k - 1].X, dz = line[k + 1].Z - line[k - 1].Z, length = Math.Sqrt((dx * dx) + (dz * dz));
            if (length <= 0) continue;
            double reach = CanyonProfile.Reach(line[k]);
            foreach (int side in (int[])[1, -1])
            {
                double nx = -dz / length * side, nz = dx / length * side, stood = double.MinValue, cut = double.MinValue;
                for (double d = 0; d <= reach + MapCanyons.BesideMarginMetres; d += CutDownStepMetres)
                {
                    double x = line[k].X + (nx * d), z = line[k].Z + (nz * d);
                    if (!map.Contains(x, z)) break;
                    stood = Math.Max(stood, regions.Blended(x, z).Elevation);
                    if (d <= reach && regions.Canyons.At(x, z) is CanyonInfluence own
                        && Math.Sqrt(((own.CentreX - line[k].X) * (own.CentreX - line[k].X)) + ((own.CentreZ - line[k].Z) * (own.CentreZ - line[k].Z))) < CutDownOwnMetres)
                    {
                        cut = Math.Max(cut, regions.Sample(x, z).Elevation);
                        // The land beside the canyon as the rule reads it: straight out from the centreline through the point,
                        // past the canyon's reach, which on a bend lies off this station's own line.
                        if (own.Distance > own.FloorHalfWidth)
                        {
                            double outward = (CanyonProfile.Reach(own) + MapCanyons.BesideMarginMetres) / own.Distance;
                            stood = Math.Max(stood, regions.Blended(own.CentreX + ((x - own.CentreX) * outward), own.CentreZ + ((z - own.CentreZ) * outward)).Elevation);
                        }
                    }
                }

                if (cut == double.MinValue) continue;
                stations++;
                if (cut > stood + CutDownSlack) raised++;
                worstRaise = Math.Max(worstRaise, cut - stood);
            }
        }

        Check.That(stations > 0 && raised == 0,
            $"the walked canyon is cut down into its land, never built above it ({raised} of {stations} station sides raised, worst {worstRaise:F1} m above what stood there)");
    }

    /// <summary>
    /// A ruin canyon's cross-section (#11248): the country rock the disaster cut climbs as a cliff, then the old ground's masonry
    /// band, then the burial fill in gentler bands to the rim; each shows as its own wall layer, in that order up the wall.
    /// </summary>
    internal static void RuinProfile()
    {
        const double cover = 60;
        CanyonInfluence ruin = new(0, Floor, Depth, FloorHalfWidth, RockKind.Sandstone, cover);
        CanyonProfile.RuinWall wall = CanyonProfile.Ruin(ruin);
        double end = CanyonProfile.WallEnd(ruin);
        bool monotone = true, ordered = true;
        double previous = 0, steepestRock = 0, steepestFill = 0;
        int lastLayer = 0;
        HashSet<int> layers = [];
        for (double d = FloorHalfWidth; d <= end; d += 0.1)
        {
            double rise = CanyonProfile.Rise(ruin, d), slope = (rise - previous) / 0.1;
            monotone &= rise >= previous - 1e-9;
            if (rise < wall.Rock) steepestRock = Math.Max(steepestRock, slope);
            else if (rise > wall.Rock + wall.Masonry) steepestFill = Math.Max(steepestFill, slope);
            int layer = CanyonProfile.Layer(ruin, rise);
            ordered &= layer >= lastLayer;
            lastLayer = layer;
            layers.Add(layer);
            previous = rise;
        }

        Check.That(monotone && Math.Abs(CanyonProfile.Rise(ruin, end) - Depth) < 1e-6, "a ruin canyon's walls only climb, and reach the rim");
        Check.That(steepestRock >= LeastCliffSlope, $"a ruin canyon's rock below the old ground stands as a cliff ({steepestRock:F1}:1)");
        // The smoothstep peaks at one and a half times a band's mean slope.
        double fillLimit = 1.5 / CanyonProfile.FillRunPerRise + 0.01;
        Check.That(steepestFill > 1 && steepestFill <= fillLimit, $"its fill above stands gentler, at most {fillLimit:F1}:1 ({steepestFill:F1}:1)");
        Check.That(ordered && layers.Contains(0) && layers.Contains(CanyonProfile.MasonryLayer) && layers.Count(l => l >= CanyonProfile.FirstFillLayer) >= 2,
            $"up the wall: rock, then the masonry band, then fill bands ({string.Join(", ", layers.Order())})");
        Check.That(TerrainRecipe.RuinWallMaterial(CanyonProfile.MasonryLayer) != TerrainRecipe.RuinWallMaterial(CanyonProfile.FirstFillLayer)
            && TerrainRecipe.RuinWallMaterial(CanyonProfile.FirstFillLayer) != TerrainRecipe.RuinWallMaterial(CanyonProfile.FirstFillLayer + 1),
            "the masonry band and neighbouring fill bands are drawn apart");
        MapSample fill = CanyonProfile.Cut(new MapSample(Floor + Depth + 10, 0.5, 0.2, 0.3, 0.5), ruin with { Distance = end - 2 });
        Check.That(fill.RuinLayer >= CanyonProfile.FirstFillLayer && fill.CanyonWall == 1, $"the cut marks the fill's band on the wall ({fill.RuinLayer})");
        MapSample natural = CanyonProfile.Cut(new MapSample(Floor + Depth + 10, 0.5, 0.2, 0.3, 0.5), ruin with { Distance = end - 2, Cover = 0 });
        Check.That(natural.RuinLayer == 0, "a natural canyon's wall has no ruin layer");
    }

    /// <summary>
    /// The golden continent's buried cities (#11248, Patch 2026-11-29; up to twelve on the doubled continent, #11255): far apart and clear of the towns, each in
    /// raised level country on a river; their captured rivers run on their canyons' floors; their dry fissures are shallower
    /// than the river's canyon at the centre; and through the walked ground a city's wall shows rock, masonry and fill in order.
    /// </summary>
    internal static void Ruin()
    {
        (TerrainConfiguration configuration, WorldMap map, MapRegions regions) = Golden.Value;
        MapDrainage drainage = regions.Drainage;
        IReadOnlyList<BuriedCity> cities = drainage.RuinPlan.Cities;
        Check.That(cities.Count is >= 8 and <= RuinCanyonRule.Cities, $"eight to twelve buried cities on the golden continent ({cities.Count})");
        double closest = double.PositiveInfinity;
        for (int a = 0; a < cities.Count; a++)
            for (int b = a + 1; b < cities.Count; b++)
                closest = Math.Min(closest, Math.Sqrt(Math.Pow(cities[a].X - cities[b].X, 2) + Math.Pow(cities[a].Z - cities[b].Z, 2)));
        Check.That(closest >= RuinCanyonRule.CitySpacingMetres, $"cities stand at least {RuinCanyonRule.CitySpacingMetres / 1000:F0} km apart ({closest / 1000:F0} km)");
        ContinentDesign design = ContinentDesign.For(configuration.Size)!;
        double nearestTown = Settlements.Choose(map, design, drainage)
            .SelectMany(town => cities.Select(city => Math.Sqrt(Math.Pow(city.X - town.X, 2) + Math.Pow(city.Z - town.Z, 2)))).DefaultIfEmpty(double.PositiveInfinity).Min();
        Check.That(nearestTown >= RuinCanyonRule.TownClearanceMetres, $"no town within {RuinCanyonRule.TownClearanceMetres / 1000:F0} km of a city ({nearestTown / 1000:F1} km)");
        Check.That(cities.All(city => city.Depth is >= RuinCanyonRule.LeastCentreDepth and <= RuinCanyonRule.MostDepth && city.Cover is >= RuinCanyonRule.LeastCover and <= RuinCanyonRule.MostCover),
            $"each city's centre is {RuinCanyonRule.LeastCentreDepth} to {RuinCanyonRule.MostDepth} m deep under {RuinCanyonRule.LeastCover} to {RuinCanyonRule.MostCover} m of cover ({string.Join(", ", cities.Select(c => $"{c.Depth:F0}/{c.Cover:F0}"))})");

        IReadOnlyList<PlacedCanyon> ruins = drainage.PlacedRuinCanyons;
        Check.That(ruins.All(c => c.Canyon.Source == CanyonSource.Ruin) && cities.All(city => ruins.Any(c => c.Canyon.Reach >= 0 && Near(c, city)) && ruins.Any(c => c.Canyon.Reach < 0 && Near(c, city))),
            "every city has a captured river's canyon and dry fissures");
        (int checkedPoints, int offFloor, int floorOff, double worstOff, double worstFloor) = OnFloors(drainage, ruins);
        Check.That(checkedPoints > 0 && offFloor == 0 && floorOff == 0,
            $"every captured river runs on its ruin canyon's floor ({offFloor} of {checkedPoints} river points off it, worst {worstOff:F1} m; {floorOff} floors off the banks, worst {worstFloor:F2} m)");
        double deepestDry = ruins.Where(c => c.Canyon.Reach < 0 && c.Canyon.Points.Length > 2).Select(c => c.DeepestMetres).DefaultIfEmpty(0).Max();
        Check.That(deepestDry <= RuinCanyonRule.MostDepth, $"the dry fissures are at most {RuinCanyonRule.MostDepth} m deep ({deepestDry:F0} m)");

        // Through the walked ground: walk out from the pit of the deepest city and read the wall's layers going up.
        BuriedCity deepest = cities.MaxBy(c => c.Depth)!;
        TerrainRecipe recipe = configuration.CreateRecipe(EngineTerrainDraws.Shared, map);
        int best = 0;
        string seen = "";
        for (int a = 0; a < 16 && best < 3; a++)
        {
            double angle = a * Math.PI / 8;
            // Each unbroken run of wall columns is one wall: read its layers in order going up (a masonry band is under a metre across).
            List<List<(double Ground, int Layer)>> walls = [[]];
            for (double d = RuinCanyonRule.PitHalfWidth - 5; d <= RuinCanyonRule.PitHalfWidth + 400; d += 0.25)
            {
                double x = deepest.X + (Math.Cos(angle) * d), z = deepest.Z + (Math.Sin(angle) * d);
                MapSample sample = recipe.Geography(x, z);
                if (sample.CanyonWall == 1) walls[^1].Add((sample.Elevation, sample.RuinLayer));
                else if (walls[^1].Count > 0) walls.Add([]);
            }

            foreach (List<(double Ground, int Layer)> walk in walls.Where(w => w.Count > 1))
            {
                bool rising = walk.Zip(walk.Skip(1)).All(p => p.Second.Ground < p.First.Ground - 0.5 || p.Second.Layer >= p.First.Layer);
                int kinds = (walk.Any(w => w.Layer == 0) ? 1 : 0) + (walk.Any(w => w.Layer == CanyonProfile.MasonryLayer) ? 1 : 0) + (walk.Any(w => w.Layer >= CanyonProfile.FirstFillLayer) ? 1 : 0);
                if (rising && kinds > best)
                    (best, seen) = (kinds, FormattableString.Invariant($"bearing {angle * 180 / Math.PI:F0}°: a wall of {walk.Count / 4.0:F0} m climbing {walk.Max(w => w.Ground) - walk.Min(w => w.Ground):F0} m, layers {string.Join(",", walk.Select(w => w.Layer).Distinct())}"));
            }
        }

        // The city cut open (R11248-1): remnants stand at the masonry band, and rubble lies on the floor below.
        IReadOnlyList<PlaceGroup> remnants = RuinRemnants.All(drainage, configuration.Contract.GeographyNoiseSeed);
        Check.That(cities.All(city => remnants.Any(g => Math.Sqrt(Math.Pow(g.X - city.X, 2) + Math.Pow(g.Z - city.Z, 2)) <= city.Radius)),
            $"every buried city shows remnants in its walls ({remnants.Count} groups)");
        int remnantWalls = 0, wallsAtBand = 0, rubble = 0, rubbleOnFloor = 0;
        foreach (PlaceGroup group in remnants)
        {
            foreach (PlacedPart part in group.Parts)
            {
                if (part.Piece == PlaceLayouts.RuinWall)
                {
                    remnantWalls++;
                    // The band's top, at the wall's own column: the piece stands on the wall within the band or just above it.
                    if (regions.Canyons.At(part.X, part.Z) is CanyonInfluence cut && cut.Cover > 0)
                    {
                        CanyonProfile.RuinWall wall = CanyonProfile.Ruin(cut);
                        double above = recipe.ContinuousHeightAt((long)Math.Floor(part.X), (long)Math.Floor(part.Z)) - (cut.Floor + wall.Rock);
                        if (above is >= -RemnantBandSlack and <= CanyonProfile.MasonryMetres + RemnantBandRise) wallsAtBand++;
                    }
                }
                else if (part.Piece == PlaceLayouts.Cairn)
                {
                    rubble++;
                    MapSample ground = recipe.Geography(part.X, part.Z);
                    if (ground.CanyonDepth > 0 && ground.CanyonWall == 0 && !ground.InRiver) rubbleOnFloor++;
                }
            }
        }

        Check.That(remnantWalls > 0 && wallsAtBand >= remnantWalls * RemnantShare, $"remnant walls stand at the old ground's masonry band ({wallsAtBand} of {remnantWalls})");
        Check.That(rubble > 0 && rubbleOnFloor >= rubble * RemnantShare, $"rubble lies on the canyons' dry floors ({rubbleOnFloor} of {rubble})");
        Console.WriteLine(FormattableString.Invariant($"remnants: {remnants.Count} groups, {remnantWalls} walls ({wallsAtBand} at the band), {rubble} rubble ({rubbleOnFloor} on dry floor)"));

        Check.That(best == 3, $"walking out of city {deepest.Id + 1}'s pit, the walked wall shows rock, then masonry, then fill ({seen})");
        Console.WriteLine(FormattableString.Invariant($"buried cities: {string.Join("; ", cities.Select(c => $"{c.Id + 1} at {c.X:F0},{c.Z:F0} r {c.Radius:F0} depth {c.Depth:F0} cover {c.Cover:F0}"))}; {ruins.Count} ruin canyons, {ruins.Sum(c => c.LengthMetres) / 1000:F0} km; {checkedPoints} river points on their floors"));
    }

    private static bool Near(PlacedCanyon canyon, BuriedCity city) =>
        canyon.Canyon.Points.Any(p => Math.Sqrt(Math.Pow(p.X - city.X, 2) + Math.Pow(p.Z - city.Z, 2)) <= city.Radius);

    /// <summary>Whether each river-following canyon's final river runs on its floor: river points checked, off the floor, floor off the banks, and the worst of each.</summary>
    private static (int Checked, int OffFloor, int FloorOff, double WorstOff, double WorstFloor) OnFloors(MapDrainage drainage, IEnumerable<PlacedCanyon> placed)
    {
        int checkedPoints = 0, offFloor = 0, floorOff = 0;
        double worstOff = 0, worstFloor = 0;
        foreach (PlacedCanyon canyon in placed.Where(c => c.Canyon.Reach >= 0))
        {
            // The river's stretch the canyon covers: its centreline points are the final river's own, so its ends are found exactly.
            RiverPoint[] shaped = drainage.Shaped(canyon.Canyon.Reach);
            CanyonPoint first = canyon.Canyon.Points[0], last = canyon.Canyon.Points[^1];
            int from = Array.FindIndex(shaped, p => p.X == first.X && p.Z == first.Z), to = Array.FindIndex(shaped, p => p.X == last.X && p.Z == last.Z);
            if (from < 0 || to < from) { offFloor++; worstOff = double.PositiveInfinity; continue; }
            // Each canyon point is one of the river's own shaped points, in order: the stretch between two holds the river between them.
            CanyonPoint[] points = canyon.Canyon.Points;
            int[] at = new int[points.Length];
            for (int j = 0, k = from; j < points.Length; j++)
            {
                while (k <= to && (shaped[k].X != points[j].X || shaped[k].Z != points[j].Z)) k++;
                at[j] = k;
            }

            for (int k = from, j = 0; k <= to; k++)
            {
                RiverPoint river = shaped[k];
                // Against the centreline's nearest point: the ground is the union of every segment's cut, but whether this river
                // runs on this canyon's floor is a question of the floor beside it.
                if (Nearest(points, river.X, river.Z) is not CanyonInfluence cut || cut.Depth <= 0) continue;
                checkedPoints++;
                double outside = cut.Distance + river.HalfWidth - cut.FloorHalfWidth;
                if (outside > OnFloorSlack) { offFloor++; worstOff = Math.Max(worstOff, outside); }
                // The floor along the river's own stretch of the centreline, not a nearer stretch where a tight meander comes
                // back on itself down a steep reach (#11271: 0.12 m away and 0.6 m lower on seed 19).
                while (j + 2 < points.Length && at[j + 1] <= k) j++;
                CanyonPoint a = points[j], b = points[Math.Min(j + 1, points.Length - 1)];
                double dx = b.X - a.X, dz = b.Z - a.Z, lengthSquared = (dx * dx) + (dz * dz);
                double t = lengthSquared > 0 ? Math.Clamp((((river.X - a.X) * dx) + ((river.Z - a.Z) * dz)) / lengthSquared, 0, 1) : 0;
                double floorGap = Math.Abs(a.Floor + ((b.Floor - a.Floor) * t) - (river.Surface + WorldMap.BankFreeboard));
                if (floorGap > FloorSlack) { floorOff++; worstFloor = Math.Max(worstFloor, floorGap); }
            }
        }

        return (checkedPoints, offFloor, floorOff, worstOff, worstFloor);
    }

    /// <summary>The nearest point of a canyon's centreline to a point: its distance there, and the floor, depth and floor half-width interpolated along the segment.</summary>
    private static CanyonInfluence? Nearest(CanyonPoint[] points, double x, double z)
    {
        CanyonInfluence? best = null;
        for (int s = 0; s + 1 < points.Length; s++)
        {
            CanyonPoint a = points[s], b = points[s + 1];
            double dx = b.X - a.X, dz = b.Z - a.Z, lengthSquared = (dx * dx) + (dz * dz);
            double t = lengthSquared > 0 ? Math.Clamp((((x - a.X) * dx) + ((z - a.Z) * dz)) / lengthSquared, 0, 1) : 0;
            double distance = Math.Sqrt(((x - a.X - (dx * t)) * (x - a.X - (dx * t))) + ((z - a.Z - (dz * t)) * (z - a.Z - (dz * t))));
            if (best is { } found && distance >= found.Distance) continue;
            best = new CanyonInfluence(distance, a.Floor + ((b.Floor - a.Floor) * t), a.Depth + ((b.Depth - a.Depth) * t),
                a.FloorHalfWidth + ((b.FloorHalfWidth - a.FloorHalfWidth) * t), a.Rock);
        }

        return best;
    }
}
