using System.Globalization;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>A point a terrain influence is weighed at: world metres, map units (-1 to 1 across the map), and the map's smooth sample there.</summary>
internal readonly record struct InfluencePoint(double X, double Z, double U, double V, MapSample Sample, WorldMap Map);

/// <summary>What a world is generated from: its design (none for a regional world) and its recipe. An influence switched off is one of these with that influence taken out.</summary>
internal sealed record InfluenceSource(ContinentDesign? Design, MapRecipe Recipe);

/// <summary>
/// One rule that decides where the terrain does what (#11227): a design belt, pass or area, the rock model, the climate,
/// the lakes, the walked detail's families. It names its settings; where it has a footprint, how much it weighs at a point
/// (0 to 1); and where the generator can run without it, the source with it taken out, so its effect can be measured.
/// </summary>
/// <param name="Id">Stable within a design: <c>belt:2</c>, <c>area:0</c>, <c>rock</c>.</param>
/// <param name="Group">The family it belongs to, for listing.</param>
/// <param name="About">One sentence: what it does.</param>
internal sealed record TerrainInfluence(string Id, string Group, string Name, string About,
    IReadOnlyList<KeyValuePair<string, string>> Settings,
    Func<InfluencePoint, double>? Weight = null,
    Func<InfluenceSource, InfluenceSource>? Without = null);

/// <summary>
/// Every terrain influence a world is generated under (#11227), listed in one place so the CMS can show which rules are on,
/// at what settings, and trace their effect. The list mirrors what the generator reads; it decides nothing itself.
/// </summary>
internal static class TerrainInfluences
{
    internal const string Coast = "Coast and bounds";
    internal const string Ranges = "Ranges";
    internal const string PeaksGroup = "Peaks";
    internal const string Passes = "Passes";
    internal const string Areas = "Areas";
    internal const string RockGroup = "Rock";
    internal const string ClimateGroup = "Climate";
    internal const string Water = "Water";
    internal const string Landforms = "Landforms";
    internal const string Walked = "Walked detail";
    internal const string ValleysGroup = "Valleys";

    internal static IReadOnlyList<TerrainInfluence> For(InfluenceSource source)
    {
        List<TerrainInfluence> all = [];
        ContinentDesign? design = source.Design;
        MapRecipe recipe = source.Recipe;
        if (design is not null) AddDesign(all, design);
        AddRock(all, design, recipe);
        AddClimate(all, design);
        AddWater(all, recipe);
        AddLandforms(all, design);
        AddValleys(all, recipe);
        AddWalked(all);
        return all;
    }

    private static void AddDesign(List<TerrainInfluence> all, ContinentDesign design)
    {
        double band = design.CoastBand / 2;
        all.Add(new("coast", Coast, "Land outlines", "Deep inside the drawn outlines is land, far outside is sea; within the coast band noise decides, making bays, headlands and islands.",
            [S("Land", string.Join(", ", design.Land.Select(land => land.Forbidden ? $"{land.Name} (forbidden)" : land.Name))),
             S("Coast band", N(design.CoastBand)), S("Coast wavelength", N(design.CoastWavelength)), S("Shore ramp", M(design.ShoreRampMetres))],
            p => Math.Max(0, 1 - (Math.Abs(design.LandDistance(p.U, p.V)) / band))));
        for (int z = 0; z < design.Fixed.Count; z++)
        {
            DesignZone zone = design.Fixed[z];
            all.Add(new($"fixed:{z}", Coast, zone.Name, zone.Land ? "Forced to land whatever the coast noise says." : "Forced to sea: a moat that keeps other bridges to the mainland from forming.",
                [S("Forces", zone.Land ? "land" : "sea"), S("Corners", zone.Points.Count.ToString(CultureInfo.InvariantCulture))],
                p => DesignGeometry.Inside(zone.Points, p.U, p.V) ? 1 : 0));
        }

        all.Add(new("neck", Coast, "The neck", "The only place the peninsula may meet the mainland; a bridge anywhere else is drowned.",
            [S("Width", $"{M(design.NeckWidthMetres[0])} to {M(design.NeckWidthMetres[1])}")], p => design.InNeck(p.U, p.V) ? 1 : 0));
        all.Add(new("frontier", Coast, "The frontier", "Past it the expedition is turned back, on the map and on foot.",
            [S("Corners", design.Frontier.Count.ToString(CultureInfo.InvariantCulture))], p => design.BeyondFrontier(p.U, p.V) ? 1 : 0));

        for (int b = 0; b < design.Belts.Count; b++)
        {
            int index = b;
            DesignBelt belt = design.Belts[b];
            all.Add(new($"belt:{b}", Ranges, belt.Name, "Lifts the land toward its crest under its cross-section, broken by ridged noise as far as it is rugged; its rock is harder. Where it meets another range or a peak their uplift blends, so one runs into the next. Calibrated by re-running erosion until its crest line stands as asked.",
                [S("Crest", string.Join(" → ", belt.Points.Select(point => M(point[2])))), S("Half-width", N(belt.HalfWidth)),
                 S("Sharpness", N(belt.Sharpness)), S("Ruggedness", N(belt.Ruggedness))],
                p => BeltProfile(belt, p.U, p.V),
                s => s with { Design = s.Design! with { Belts = [.. s.Design.Belts.Where((_, k) => k != index)] } }));
        }

        for (int k = 0; k < design.Peaks.Count; k++)
        {
            int index = k;
            DesignPeak peak = design.Peaks[k];
            bool tower = peak.AskedKind == DesignPeakKind.AncientTower;
            all.Add(new($"peak:{k}", PeaksGroup, peak.Name, tower
                    ? "A Prime tower peak (#11255): a mountain over a buried Prime tower, standing apart from the ranges' highest ground over gentler land; its crown is the tower's top. Calibrated until its summit stands as asked."
                    : "A summit standing above its range's crest line, blending into the range about it. Calibrated until its summit stands as asked.",
                [S("Kind", peak.Kind), S("At", $"{N(peak.At[0])}, {N(peak.At[1])}"), S("Summit", M(peak.Height)), S("Radius", N(peak.Radius)),
                 S("Flank", N(peak.Flank)), S("Ruggedness", N(peak.Ruggedness))],
                p => peak.Profile(p.U, p.V),
                s => s with { Design = s.Design! with { Peaks = [.. s.Design.Peaks.Where((_, j) => j != index)] } }));
        }

        for (int k = 0; k < design.Passes.Count; k++)
        {
            int index = k;
            DesignPass pass = design.Passes[k];
            all.Add(new($"pass:{k}", Passes, pass.Name, pass.Gorge
                    ? "A gorge: notches its range right through, close to river level, and softens the rock, so a river leaves the high country through it."
                    : "Notches its range's crest by a share, right across the range, and softens the rock there so erosion helps carve the way.",
                [S("At", $"{N(pass.At[0])}, {N(pass.At[1])}"), S("Radius", N(pass.Radius)), S("Depth", Pct(pass.Depth)), S("Softer rock", N(Lithology.PassSoftRock))],
                p => design.PassNear(pass, p.U, p.V),
                s => s with { Design = s.Design! with { Passes = [.. s.Design.Passes.Where((_, j) => j != index)] } }));
        }

        for (int a = 0; a < design.Areas.Count; a++)
        {
            int index = a;
            DesignArea area = design.Areas[a];
            List<KeyValuePair<string, string>> settings = [S("At", $"{N(area.At[0])}, {N(area.At[1])}"), S("Radius", N(area.Radius))];
            if (area.Height is double height) settings.Add(S("Height", M(height)));
            else settings.Add(S("Lift", N(area.Lift)));
            if (area.Ruggedness > 0) settings.Add(S("Ruggedness", N(area.Ruggedness)));
            if (area.Rock is not null) settings.Add(S("Rock", area.Rock));
            if (area.Dryness != 0) settings.Add(S("Dryness", N(area.Dryness)));
            if (area.Landform is not null) settings.Add(S("Landform", area.Landform));
            all.Add(new($"area:{a}", Areas, area.Name, area.Height is null
                    ? "Raises (positive lift) or lowers the plain's uplift, easing out from its middle."
                    : "A flat-topped upland calibrated to stand at its height, broken by ridged noise as far as it is rugged; rugged rock is harder.",
                settings, p => area.Weight(p.U, p.V),
                s => s with { Design = s.Design! with { Areas = [.. s.Design.Areas.Where((_, j) => j != index)] } }));

            // Each tendency the area asks for is its own rule, so its effect can be seen apart from the area's relief (#11227).
            if (area.Rock is not null)
            {
                all.Add(new($"area:{a}:rock", Areas, $"{area.Name}: {area.Rock}", $"The area's rock is {area.Rock}: across its weight hardness and solubility take that kind's, so erosion and the caves follow it.",
                    [S("Rock", area.Rock), S("Typical hardness", N(RockKinds.Of(area.AskedRock!.Value).TypicalHardness)), S("Variation kept", N(Lithology.KindVariation))],
                    p => area.Weight(p.U, p.V),
                    s => s with { Design = s.Design! with { Areas = [.. s.Design.Areas.Select((other, j) => j == index ? other with { Rock = null } : other)] } }));
            }

            if (area.Dryness != 0)
            {
                all.Add(new($"area:{a}:dryness", ClimateGroup, $"{area.Name}: {(area.Dryness > 0 ? "drier" : "wetter")}", "The area is drier (or wetter) than its rain shadow alone makes it: the rain the wind brings is scaled across its weight, and its rivers, erosion and moisture follow.",
                    [S("Dryness", N(area.Dryness)), S("Rain at full dryness", Pct(1 - DrawnContinent.DrynessRain))],
                    p => area.Weight(p.U, p.V),
                    s => s with { Design = s.Design! with { Areas = [.. s.Design.Areas.Select((other, j) => j == index ? other with { Dryness = 0 } : other)] } }));
            }

            if (area.Landform is not null)
            {
                all.Add(new($"area:{a}:landform", Areas, $"{area.Name}: {area.Landform}", "The area is marked as this landform, for the generator and its readers to form and find there.",
                    [S("Landform", area.Landform)], p => area.Weight(p.U, p.V)));
            }
        }

        for (int k = 0; k < design.Sites.Count; k++)
        {
            DesignSite site = design.Sites[k];
            all.Add(new($"site:{k}", Coast, site.Name, "A reserved site: the design places this named thing here.",
                [S("Kind", site.Kind), S("At", $"{N(site.At[0])}, {N(site.At[1])}")]));
        }

        if (design.GreatRiver is DesignGreatRiver river)
        {
            all.Add(new("great-river", Water, river.Name, "The great central river (#11426, Patch 2026-12-06): one trunk river draining much of the interior to an estuary. A broad basin about its course takes a share of the plain's uplift and a flat valley floor along it nearly all, on softer rock, so erosion gathers the tributaries from either side into one river on a wide, gentle floodplain where no canyon cuts; at its mouth the sea runs inland as an estuary. The seed moves its waypoints, its wander and the width of each side's catchment.",
                [.. river.Courses.Select((course, c) => S($"Course {c + 1}", string.Join(" → ", course.Select(point => $"{N(point[0])}, {N(point[1])} (±{N(point[2])})")))),
                 S("Basin", $"half-width {N(river.BasinHalfWidth)} ±{Pct(river.BasinVary)} a side, lift {N(river.BasinLift)}, drawn {Pct(river.BasinDraw)} down toward the floor"),
                 S("Floor", $"half-width {N(river.FloorHalfWidth)}, lift {N(river.FloorLift)}, climbing at {Pct(river.FloorRise)} of the land's rise inland, rock {N(river.SoftRock)} softer, the trunk at most {M(river.FloodplainDepth)} below it"),
                 S("Wander", $"{N(river.Wander)} over {N(river.WanderWavelength)}"),
                 S("Estuary", $"half-width {N(river.EstuaryHalfWidth)}, {N(river.EstuaryLength)} inland, ±{Pct(river.EstuaryVary)}"),
                 S("Clearance", $"{N(river.Clearance)} off ranges and peaks")],
                p => GreatRiverCourse.For(design, p.Map.Configuration.Contract.GeographyNoiseSeed)?.Weight(p.U, p.V) ?? 0,
                s => s with { Design = s.Design! with { GreatRiver = null } }));
        }

        all.Add(new("belt-hardness", RockGroup, "Harder rock in the ranges", "The rock is harder toward a range's crest and across rugged areas, so they stand taller and sharper under erosion.",
            [S("Belt hardness", N(design.BeltHardness))],
            p => Math.Max(design.Crest(p.U, p.V) / Math.Max(1, design.HighestAsked), design.Ruggedness(p.U, p.V)),
            s => s with { Design = s.Design! with { BeltHardness = 0 } }));
    }

    private static void AddRock(List<TerrainInfluence> all, ContinentDesign? design, MapRecipe recipe)
    {
        ReliefRecipe r = recipe.Relief;
        all.Add(new("rock", RockGroup, "Rock kinds", "One rock model: hardness and limestone decide each place's kind (limestone where soluble; else crystalline, sandstone or shale by hardness), and each kind carries its bedding.",
            [S("Hardness wavelength", M(r.HardnessWavelength) + " (regional; × the world's lengths)"), S("Hardness contrast", N(r.HardnessContrast)),
             S("Crystalline from", N(Lithology.CrystallineHardness)), S("Sandstone from", N(Lithology.SandstoneHardness)), S("Limestone from", N(Lithology.KarstThreshold)),
             .. RockKinds.All.Select(kind => S(kind.Name, kind.BedMetres > 0 ? $"beds {M(kind.BedMetres)}, contrast {N(kind.BedContrast)}" : "massive"))]));
        all.Add(new("limestone", RockGroup, "Limestone belts", "Belts and lenses of carbonate rock, independent of climate and hardness: where it reaches the karst threshold the rock is limestone and the underground plan puts caves.",
            [S("Belt wavelength", M(Lithology.LimestoneBeltMetres)), S("Lens wavelength", M(Lithology.LimestoneLensMetres)),
             S("Belt : lens", $"{N(Lithology.LimestoneBeltWeight)} : {N(Lithology.LimestoneLensWeight)}"), S("Contrast", N(Lithology.LimestoneContrast)), S("Karst from", N(Lithology.KarstThreshold))],
            p => Lithology.Solubility(p.Map.Configuration.Contract.GeographyNoiseSeed, design, p.Map.Radius, p.X, p.Z) >= Lithology.KarstThreshold ? 1 : 0));
        all.Add(new("sinking-streams", RockGroup, "Sinking streams", "On strong limestone a stream carrying little water goes underground at a sink, its valley runs on dry, and the water comes back at a rising where the limestone ends or the stream has gathered enough to hold its bed. A cave system is seated at each sink, and a system that drains to a dry bed has its spring at the rising below.",
            [S("Strong limestone from", N(Lithology.StrongKarstThreshold)), S("Sinks under", $"{N(KarstStreams.SinkFlow)} m³/s"), S("Shortest dry stretch", $"{KarstStreams.LeastDryNodes} nodes of the walked drainage")],
            p => Lithology.Solubility(p.Map.Configuration.Contract.GeographyNoiseSeed, design, p.Map.Radius, p.X, p.Z) >= Lithology.StrongKarstThreshold ? 1 : 0));
    }

    private static void AddClimate(List<TerrainInfluence> all, ContinentDesign? design)
    {
        List<KeyValuePair<string, string>> settings = design?.Climate is DesignClimate climate
            ? [S("Cold toward", Bearing(climate.ColdToward)), S("Wind toward", Bearing(climate.WindToward)), S("Model", "absolute (fixed metres and rain)")]
            : [S("Cold side and wind", "drawn by the seed"), S("Model", "relative (ranked rain)")];
        settings.Add(S("Heat aridity", N(MapSteps.Weather.DryHeat)));
        all.Add(new("climate", ClimateGroup, "Wind, rain shadow and latitude", "The prevailing wind carries moisture off the sea and drops it as the air rises, leaving rain shadows behind ranges; latitude and height set temperature; heat dries. Deserts are where this leaves the land driest.",
            settings, p => p.Sample.Elevation >= GenerationConstants.WaterLevel ? Math.Clamp(1 - p.Sample.Moisture, 0, 1) : 0));
    }

    private static void AddWater(List<TerrainInfluence> all, MapRecipe recipe)
    {
        LakesRecipe lakes = recipe.Lakes;
        all.Add(new("lakes", Water, "Lakes", "Carved after erosion: valleys drowned behind sills of hard rock, closed basins in dry country far from the sea, and any the design asks for.",
            [S("On", lakes.Enabled ? "yes" : "no"), S("Valley lakes", $"{lakes.ValleyLakes}, rock from {N(lakes.ValleyHardness)}"),
             S("Closed basins", $"{lakes.ClosedBasins}, rain under {N(lakes.ClosedRain)}"), S("Spacing", M(lakes.Spacing))],
            p => p.Map.LakeAt(p.X, p.Z) is null ? 0 : 1,
            s => s with { Recipe = s.Recipe with { Lakes = s.Recipe.Lakes with { Enabled = false } } }));
    }

    private static void AddLandforms(List<TerrainInfluence> all, ContinentDesign? design)
    {
        // Each canyon source is its own rule, with its strength, so one tuned too strong shows against the other (#11227).
        CanyonSourceSetting natural = CanyonSources.Of(CanyonSource.Natural);
        all.Add(new("canyon:natural", Landforms, natural.Name, natural.About + " Deepest where the river leaves the high country, shallowing upstream; its river is re-graded into its floor. Settled by Patch 2026-11-29.",
            [S("Strength", N(natural.Strength)), S("Rock", string.Join(" or ", CanyonRule.LayeredRock.Select(kind => RockKinds.Of(kind).Name))), S("Dry", $"moisture ≤ {N(CanyonRule.DryMoisture)}, not frozen"),
             S("High", $"≥ {M(CanyonRule.LeastHeightAboveBase)} above base level"), S("River", $"≥ {N(CanyonRule.LeastFlow)} m³/s; side canyons ≥ {N(CanyonRule.LeastSideFlow)}"),
             S("Floor", $"re-graded at {N(CanyonRule.FloorGradient * 1000)} m/km up from where the river leaves the high country"), S("Depth", $"the land about it above the floor, at most {M(CanyonRule.DeepestMetres)}"),
             S("Least run", M(CanyonRule.LeastRunMetres)), S("Canyon country", design?.Areas.Any(area => area.AskedLandform == DesignLandform.CanyonCountry) == true ? "only where the design marks it" : "anywhere (the design marks none)"),
             S("Walls", $"beds by height ({M(CanyonStrata.FormationMetres)} formations of {CanyonStrata.BedsPerFormation}): hard beds cliffs {N(CanyonProfile.CliffRunPerRise)} run per rise, soft beds slopes over ledges")],
            p => CanyonRule.Conditions(p.Map, design, p.X, p.Z, p.Sample.Elevation - GenerationConstants.WaterLevel) == CanyonCondition.All ? 1 : 0));
        CanyonSourceSetting ruin = CanyonSources.Of(CanyonSource.Ruin);
        all.Add(new("canyon:ruin", Landforms, ruin.Name, ruin.About + " Deepest at the city's pit; dry fissures half-filled; the walls show fill bands over the old ground's masonry. Settled by Patch 2026-11-29.",
            [S("Strength", $"{N(ruin.Strength)} (how far the fill was dug out; 0 leaves troughs {M(RuinCanyonRule.TroughMetres)} deep)"),
             S("Cities", $"at most {RuinCanyonRule.Cities}, {M(RuinCanyonRule.CitySpacingMetres)} apart, {M(RuinCanyonRule.TownClearanceMetres)} from towns; design sites of kind {RuinCanyonRule.PinnedKind} pin one"),
             S("Country", $"{M(RuinCanyonRule.LeastHeightAboveBase)} to {M(RuinCanyonRule.MostHeightAboveBase)} above base level, level within {M(RuinCanyonRule.LevelRelief)} over {M(RuinCanyonRule.LevelProbeMetres)}, not frozen"),
             S("River", $"≥ {N(RuinCanyonRule.LeastFlow)} m³/s through the city; tributaries ≥ {N(RuinCanyonRule.LeastCapturedFlow)} captured"),
             S("Radius", $"{M(RuinCanyonRule.LeastRadius)} to {M(RuinCanyonRule.MostRadius)}"),
             S("Depth", $"{M(RuinCanyonRule.LeastDepth)} to {M(RuinCanyonRule.MostDepth)}, centre asks {M(RuinCanyonRule.CentreDepthLow)} to {M(RuinCanyonRule.CentreDepthHigh)}"),
             S("Cover", $"{M(RuinCanyonRule.LeastCover)} to {M(RuinCanyonRule.MostCover)} of fill over the old ground"),
             S("Pattern", $"{RuinCanyonRule.LeastArms} to {RuinCanyonRule.MostArms} arms from the pit, along the avenues inside {N(RuinCanyonRule.CoreShare)} of the radius, branching outside"),
             S("Hotbed", "ruins ×3, dungeon entrances ×2, landmarks ×2.5 denser inside a city")],
            p => p.Map.Scale.Continental && MapRegions.For(p.Map).Drainage.BuriedCityAt(p.X, p.Z) is not null ? 1 : 0));
    }

    /// <summary>
    /// The valley rules (#11271; Patch chose options A and D on board thread den-01M8NHX29RKBT4426PJRGZGPPJ, 2026-11-30): each
    /// its own switch, so how much each deepens the valleys can be seen apart. A continent only; a regional world reads none.
    /// </summary>
    private static void AddValleys(List<TerrainInfluence> all, MapRecipe recipe)
    {
        ValleyRecipe valleys = recipe.Valleys;
        all.Add(new("valley-incision", ValleysGroup, "Valley incision", "The walked rivers may cut below the continent as far as their catchment and the land's relief about them allow, and each opens a valley up to the land on side slopes that steepen with the country's ruggedness, so a deep river lies in a valley, not a slot.",
            [S("Strength", N(valleys.Incision)), S("Relief", $"{Pct(ValleyRules.ReliefShare)} of the land's relief within {M(ValleyRules.ReliefReachMetres)}, whole from {N(ValleyRules.ReliefFullKm2)} km² of catchment"),
             S("Big rivers", $"{M(ValleyRules.RiverMetres)} at {N(ValleyRules.RiverReferenceKm2)} km², × catchment^{N(ValleyRules.RiverExponent)}"), S("Deepest", M(ValleyRules.DeepestMetres)),
             S("Side slopes", $"{N(ValleyRules.GentlestSide)} to {N(ValleyRules.SteepestSide)} rise per run, steeper in rugged country"), S("Canyons", "a canyon's reach keeps the canyon layer's walls")],
            p => p.Sample.Elevation >= GenerationConstants.WaterLevel ? Math.Clamp(ValleyRules.ReliefShare * LandRelief(p) / FullValleyMetres, 0, 1) : 0,
            s => s with { Recipe = s.Recipe with { Valleys = s.Recipe.Valleys with { Incision = 0 } } }));
        all.Add(new("valley-erosion", ValleysGroup, "Valley erosion on the continent", "More of the continent's erosion runs at its full kilometre lattice, and hard rock gives way along big rivers while the ridges keep their resistance, so range valleys cut deep and the crest calibration still holds the crests.",
            [S("Steps at 1 km", $"{valleys.RefineSteps} (a regional world's {recipe.Simulation.RefineSteps})"), S("Hard rock lifted", $"{Pct(valleys.ValleyRock)} of its resistance"),
             S("Along rivers of", $"{N(ValleyRules.SoftFromKm2)} to {N(ValleyRules.SoftFullKm2)} km²")],
            p => p.Sample.Elevation >= GenerationConstants.WaterLevel ? Math.Clamp(p.Map.HardnessAt(p.X, p.Z), 0, 1) : 0,
            s => s with { Recipe = s.Recipe with { Valleys = s.Recipe.Valleys with { RefineSteps = s.Recipe.Simulation.RefineSteps, ValleyRock = 0 } } }));
        all.Add(new("snowmelt", ValleysGroup, "Snowmelt floods", "Where a catchment's precipitation falls as snow, the spring melt gathers the year's water into floods that cut harder: erosion weighs that rain more, on the continent and in the walked drainage. The rivers' flow, the water the game routes, is unchanged.",
            [S("Strength", N(valleys.Snowmelt)), S("All snow", $"{Pct(ValleyRules.MeltBoost)} more cutting at mean temperature ≤ {N(ValleyRules.AllSnowTemperature)}, none from {N(ValleyRules.NoSnowTemperature)}")],
            p => p.Sample.Elevation >= GenerationConstants.WaterLevel ? ValleyRules.SnowShare(p.Sample.Temperature) : 0,
            s => s with { Recipe = s.Recipe with { Valleys = s.Recipe.Valleys with { Snowmelt = 0 } } }));
    }

    /// <summary>A valley footprint is whole where the land's relief lets a river cut this deep.</summary>
    private const double FullValleyMetres = 400;

    /// <summary>The continent's relief about a point: highest minus lowest of it and four points <see cref="ValleyRules.ReliefReachMetres"/> away.</summary>
    private static double LandRelief(InfluencePoint p)
    {
        double reach = ValleyRules.ReliefReachMetres, high = p.Sample.Elevation, low = high;
        foreach ((double dx, double dz) in ((double, double)[])[(reach, 0), (-reach, 0), (0, reach), (0, -reach)])
        {
            double e = p.Map.Broad(p.X + dx, p.Z + dz).Elevation;
            high = Math.Max(high, e);
            low = Math.Min(low, e);
        }

        return high - low;
    }

    private static void AddWalked(List<TerrainInfluence> all)
    {
        FineLandSettings land = RegionLand.Numbers(MapRecipe.Default.Valleys);
        all.Add(new("region-relief", Walked, "Region relief", "Hills and spurs the kilometre map cannot carry, stronger in rugged and steep country, then a short local erosion and a slope limit on each 16 km region tile.",
            [S("Wavelength", M(land.Wavelength)), S("Rugged relief", M(land.Rough)), S("Per unit slope", M(land.RoughOnSlopes)),
             S("Tile erosion steps", land.PieceSteps.ToString(CultureInfo.InvariantCulture)), S("Tile slope limit", N(land.Steepest))],
            p => p.Sample.Elevation >= GenerationConstants.WaterLevel ? Math.Clamp(p.Sample.Detail, 0, 1) : 0));
        (string Id, string Name, string About, RegionalTerrain.Profile Profile, int Family)[] families =
        [
            ("walked-dry", "Dry benches", "In dry country the walked ground breaks into broad benches joined by scarps.", RegionalTerrain.Dry, 0),
            ("walked-upland", "Upland rolls", "In temperate country gentle soil rolls with occasional rounded rock breaks.", RegionalTerrain.Upland, 1),
            ("walked-frozen", "Frozen ribs", "In cold country stretched sharp ribs with quiet ground between them.", RegionalTerrain.Frozen, 2),
        ];
        foreach ((string id, string name, string about, RegionalTerrain.Profile profile, int family) in families)
        {
            all.Add(new(id, Walked, name, about,
                [S("Structure", $"{M(profile.Structure.Amplitude)} over {M(profile.Structure.Wavelength)}"), S("Fine", $"{M(profile.Fine.Amplitude)} over {M(profile.Fine.Wavelength)}"),
                 S("Limit", "±" + M(WorldMap.LocalReliefLimit))],
                p =>
                {
                    if (p.Sample.Elevation < GenerationConstants.WaterLevel) return 0;
                    (double dry, double upland, double frozen) = RegionalTerrain.Weights(p.Sample);
                    return family switch { 0 => dry, 1 => upland, _ => frozen };
                }));
        }
    }

    /// <summary>How far up a belt's cross-section a point stands, as its crest shapes it: 1 on the crest line, 0 at its edge.</summary>
    internal static double BeltProfile(DesignBelt belt, double u, double v)
    {
        (double distance, _) = belt.Nearest(u, v);
        if (distance >= belt.HalfWidth) return 0;
        double across = distance / belt.HalfWidth;
        return Math.Pow(1 - (across * across), belt.Sharpness);
    }

    private static KeyValuePair<string, string> S(string key, string value) => new(key, value);
    private static string N(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string M(double metres) => metres >= 10_000 ? (metres / 1000).ToString("0.#", CultureInfo.InvariantCulture) + " km" : metres.ToString("0.#", CultureInfo.InvariantCulture) + " m";
    private static string Pct(double share) => (share * 100).ToString("0", CultureInfo.InvariantCulture) + "%";

    private static string Bearing(double degrees)
    {
        string[] names = ["north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west"];
        return $"{names[(int)Math.Round(((degrees % 360) + 360) % 360 / 45) % 8]} ({N(degrees)}°)";
    }
}
