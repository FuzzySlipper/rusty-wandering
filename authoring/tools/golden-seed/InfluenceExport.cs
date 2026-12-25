using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Land;
using Rock = CraftSurvive.Game.Modules.WorldGen.Rock;

namespace GoldenSeed;

/// <summary>
/// The terrain influences export (#11227): which rules shape the golden world, at what settings, where each acts and what
/// it changes. Every rule the generator lists (<see cref="TerrainInfluences"/>) is written with its settings and, where it
/// has a footprint, its weight over the continent. Where the generator can run without it, the continent is generated
/// again with that rule taken out, and the difference to the world's elevation, moisture, temperature and biome is
/// written too. The CMS's influences page reads the folder: pick a rule to see it, or a point to see every rule that acted
/// there and by how much.
/// <para>Continent scale only (the kilometre map and its smooth sample): a run is a continent generation per rule that can
/// be switched off, a minute or two in all, with no region tiles.</para>
/// </summary>
internal static class InfluenceExport
{
    internal const int DefaultPixels = 512;
    /// <summary>Upper bound on continents generated concurrently when switching rules off.</summary>
    private const int MostParallelRuns = 8;
    /// <summary>A rule's footprint counts where its weight is at least this.</summary>
    private const double FootprintWeight = 0.05;
    /// <summary>Ground counts as changed by a rule where switching it off moves it at least this many metres.</summary>
    private const double ChangedMetres = 10;
    private const byte LandWater = 0, SeaWater = 1, LakeWater = 2, RiverWater = 3;

    /// <param name="design">A design to generate the world from instead of the game's (a proposal to compare); null for the game's own.</param>
    /// <param name="quick">Skip generating the continent without each rule: settings, footprints and canyons only, in seconds.</param>
    internal static int Run(TerrainConfiguration configuration, ContinentDesign? design, int pixels, string output, int workers, string commit, Action<string> log, bool quick = false)
    {
        Stopwatch clock = Stopwatch.StartNew();
        InfluenceSource source = new(design ?? ContinentDesign.For(configuration.Size), MapRecipe.Default);
        WorldMap map = design is null ? WorldMapGenerator.Generate(configuration) : new WorldMap(configuration, MapSimulation.Run(configuration, source.Recipe, design));
        IReadOnlyList<TerrainInfluence> rules = TerrainInfluences.For(source);
        log($"influences: seed {configuration.Seed} at {configuration.Size} m, {rules.Count} rules, {rules.Count(rule => rule.Without is not null)} switchable, {pixels} px");

        string work = output + ".partial";
        if (Directory.Exists(work)) Directory.Delete(work, true);
        Directory.CreateDirectory(work);
        double radius = map.Radius, cell = radius * 2 / pixels, pixelKm2 = cell * cell / 1e6;
        int count = pixels * pixels;
        (double X, double Z) At(int i) => (-radius + ((i % pixels) + 0.5) * cell, -radius + ((i / pixels) + 0.5) * cell);

        // The world as it is: what each rule's effect is measured against.
        float[] elevation = new float[count], moisture = new float[count], temperature = new float[count], hardness = new float[count], solubility = new float[count];
        float[] broadElevation = new float[count];
        byte[] biome = new byte[count], water = new byte[count], rock = new byte[count];
        MapSample[] broad = new MapSample[count];
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
        {
            (double x, double z) = At(i);
            MapSample sample = map.Sample(x, z);
            broad[i] = map.Broad(x, z);
            elevation[i] = (float)sample.Elevation;
            broadElevation[i] = (float)broad[i].Elevation;
            moisture[i] = (float)broad[i].Moisture;
            temperature[i] = (float)broad[i].Temperature;
            biome[i] = (byte)WorldMap.Biome(sample);
            water[i] = sample.InLake ? LakeWater : sample.InRiver ? RiverWater : sample.Elevation < GenerationConstants.WaterLevel ? SeaWater : LandWater;
            Rock here = Lithology.At(map, x, z, source.Design);
            hardness[i] = (float)here.Hardness;
            solubility[i] = (float)here.Solubility;
            rock[i] = (byte)here.Kind;
        });
        Write(work, "elevation.f32", elevation);
        Write(work, "moisture.f32", moisture);
        Write(work, "temperature.f32", temperature);
        Write(work, "hardness.f32", hardness);
        Write(work, "solubility.f32", solubility);
        File.WriteAllBytes(Path.Combine(work, "biome.u8"), biome);
        File.WriteAllBytes(Path.Combine(work, "water.u8"), water);
        File.WriteAllBytes(Path.Combine(work, "rock.u8"), rock);
        // Which of the canyon rule's conditions each place meets, height measured above the sea (a river's own base level may be a lake's).
        byte[] country = new byte[count];
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
        {
            (double x, double z) = At(i);
            country[i] = (byte)CanyonRule.Conditions(map, source.Design, x, z, broad[i].Elevation - GenerationConstants.WaterLevel);
        });
        File.WriteAllBytes(Path.Combine(work, "canyon-country.u8"), country);
        JsonObject canyons = Canyons(map, source.Design, work, log);
        bool Land(int i) => water[i] != SeaWater;
        log(FormattableString.Invariant($"influences: base layers in {clock.Elapsed.TotalSeconds:F1} s"));

        JsonArray ruleNodes = [];
        Dictionary<string, JsonObject> byId = [];
        Dictionary<string, byte[]> weights = [];
        foreach (TerrainInfluence rule in rules)
        {
            JsonObject node = new()
            {
                ["id"] = rule.Id, ["group"] = rule.Group, ["name"] = rule.Name, ["about"] = rule.About,
                ["settings"] = new JsonArray([.. rule.Settings.Select(setting => (JsonNode)new JsonArray(setting.Key, setting.Value))]),
                ["layers"] = new JsonObject(),
            };
            if (rule.Weight is not null)
            {
                byte[] weight = new byte[count];
                double footprint = 0, weighted = 0;
                Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = workers }, i =>
                {
                    (double x, double z) = At(i);
                    double w = Math.Clamp(rule.Weight(new InfluencePoint(x, z, x / radius, z / radius, broad[i], map)), 0, 1);
                    weight[i] = (byte)Math.Round(w * byte.MaxValue);
                });
                for (int i = 0; i < count; i++)
                {
                    if (!Land(i)) continue;
                    double w = weight[i] / (double)byte.MaxValue;
                    weighted += w * pixelKm2;
                    if (w >= FootprintWeight) footprint += pixelKm2;
                }

                string file = $"{Safe(rule.Id)}.weight.u8";
                File.WriteAllBytes(Path.Combine(work, file), weight);
                weights[rule.Id] = weight;
                node["layers"]!["weight"] = file;
                node["footprintKm2"] = Math.Round(footprint);
                node["weightedKm2"] = Math.Round(weighted);
            }

            ruleNodes.Add(node);
            byId[rule.Id] = node;
        }

        // The rock kinds' share of the land.
        JsonObject kinds = [];
        foreach (RockDefinition kind in RockKinds.All)
            kinds[kind.Name] = Math.Round(Enumerable.Range(0, count).Count(i => Land(i) && rock[i] == (byte)kind.Kind) * pixelKm2);
        byId["rock"]["kindKm2"] = kinds;

        // The walked drainage as it is (#11271), for the rules that reach the walked rivers: built once, on first need.
        Lazy<MapDrainage?> baseDrainage = new(() => !map.Scale.Continental ? null
            : design is null ? MapRegions.For(map).Drainage : new MapDrainage(map, source.Design), LazyThreadSafetyMode.ExecutionAndPublication);

        // Each switchable rule: the continent again without it, and what changed.
        ConcurrentDictionary<string, JsonObject> offs = [];
        int parallelRuns = Math.Clamp(workers / 2, 1, MostParallelRuns);
        Parallel.ForEach(rules.Where(rule => rule.Without is not null && !quick), new ParallelOptions { MaxDegreeOfParallelism = parallelRuns }, rule =>
        {
            Stopwatch one = Stopwatch.StartNew();
            JsonObject off = [];
            try
            {
                InfluenceSource without = rule.Without!(source);
                WorldMap variant = new(configuration, MapSimulation.Run(configuration, without.Recipe, without.Design));
                float[] dElevation = new float[count], dMoisture = new float[count], dTemperature = new float[count];
                byte[] biomeOff = new byte[count];
                for (int i = 0; i < count; i++)
                {
                    (double x, double z) = At(i);
                    MapSample sample = variant.Broad(x, z);
                    dElevation[i] = (float)sample.Elevation - broadElevation[i];
                    dMoisture[i] = (float)sample.Moisture - moisture[i];
                    dTemperature[i] = (float)sample.Temperature - temperature[i];
                    biomeOff[i] = (byte)WorldMap.Biome(sample with { LakeSurface = variant.LakeLevelAt(x, z) });
                }

                // A valley rule (#11271) acts on the walked rivers too, below what the kilometre continent shows: where its river
                // network's ground stands higher without it, that rise is the pixel's change (the most a river node in it rose).
                bool rivers = baseDrainage.Value is not null && without.Recipe.Valleys != source.Recipe.Valleys;
                if (rivers) RiverRise(baseDrainage.Value!, new MapDrainage(variant, without.Design, without.Recipe.Valleys), pixels, radius, dElevation);

                string stem = Safe(rule.Id);
                Write(work, $"{stem}.off.elevation.f32", dElevation);
                Write(work, $"{stem}.off.moisture.f32", dMoisture);
                Write(work, $"{stem}.off.temperature.f32", dTemperature);
                File.WriteAllBytes(Path.Combine(work, $"{stem}.off.biome.u8"), biomeOff);
                double changed = 0, changedInside = 0, sumAbs = 0, rise = 0, drop = 0, biomeChanged = 0, moistureAbs = 0;
                byte[]? footprint = weights.GetValueOrDefault(rule.Id);
                byte inside = (byte)Math.Ceiling(FootprintWeight * byte.MaxValue);
                int land = 0;
                for (int i = 0; i < count; i++)
                {
                    if (!Land(i)) continue;
                    land++;
                    double d = dElevation[i];
                    rise = Math.Max(rise, d);
                    drop = Math.Min(drop, d);
                    moistureAbs += Math.Abs(dMoisture[i]);
                    if (Math.Abs(d) >= ChangedMetres)
                    {
                        changed += pixelKm2;
                        sumAbs += Math.Abs(d);
                        if (footprint is not null && footprint[i] >= inside) changedInside += pixelKm2;
                    }
                    if (biomeOff[i] != biome[i]) biomeChanged += pixelKm2;
                }

                off["layers"] = new JsonObject
                {
                    ["elevation"] = $"{stem}.off.elevation.f32", ["moisture"] = $"{stem}.off.moisture.f32",
                    ["temperature"] = $"{stem}.off.temperature.f32", ["biome"] = $"{stem}.off.biome.u8",
                };
                off["changedKm2"] = Math.Round(changed);
                // Erosion reroutes rivers far from a rule's footprint, so how much of the change lies inside it is said apart.
                off["changedInsideKm2"] = footprint is null ? null : Math.Round(changedInside);
                off["meanChangeMetres"] = changed > 0 ? Math.Round(sumAbs * pixelKm2 / changed, 1) : 0;
                off["mostRaisedMetres"] = Math.Round(rise, 1);
                off["mostLoweredMetres"] = Math.Round(drop, 1);
                off["biomeChangedKm2"] = Math.Round(biomeChanged);
                off["meanMoistureChange"] = land > 0 ? Math.Round(moistureAbs / land, 4) : 0;
                off["fingerprint"] = variant.Fingerprint.ToString("x16", CultureInfo.InvariantCulture);
                if (rivers) off["walkedRivers"] = true;
            }
            catch (Exception failure) when (failure is InvalidOperationException or ArgumentException)
            {
                // A rule the design's own rules can't stand without (a moat whose removal joins land outside the neck) says so.
                off["error"] = failure.Message;
            }

            off["seconds"] = Math.Round(one.Elapsed.TotalSeconds, 1);
            offs[rule.Id] = off;
            log(FormattableString.Invariant($"influences: {rule.Id} off in {one.Elapsed.TotalSeconds:F1} s{(off["error"] is null ? $", {off["changedKm2"]} km² moved ≥ {ChangedMetres} m, biome changed on {off["biomeChangedKm2"]} km²" : $": {off["error"]}")}"));
        });
        foreach ((string id, JsonObject off) in offs) byId[id]["off"] = off;

        JsonObject manifest = new()
        {
            ["format"] = 1,
            ["world"] = new JsonObject
            {
                ["seed"] = configuration.Seed, ["size"] = configuration.Size, ["radius"] = radius, ["generatorVersion"] = configuration.GeneratorVersion,
                ["fingerprint"] = map.Fingerprint.ToString("x16", CultureInfo.InvariantCulture), ["design"] = source.Design?.Name,
                ["proposal"] = design is not null,
                ["waterLevel"] = GenerationConstants.WaterLevel,
                ["biomes"] = new JsonArray([.. Enum.GetNames<MapBiome>().Select(name => (JsonNode)name)]),
                ["biomeColours"] = new JsonArray([.. Enum.GetValues<MapBiome>().Select(b => (JsonNode)MapColours.Css(MapColours.For(b)))]),
                ["rockKinds"] = new JsonArray([.. RockKinds.All.Select(kind => (JsonNode)new JsonObject
                {
                    ["name"] = kind.Name, ["colour"] = kind.AtlasColour, ["typicalHardness"] = kind.TypicalHardness,
                    ["bedMetres"] = kind.BedMetres, ["bedContrast"] = kind.BedContrast, ["soluble"] = kind.Soluble,
                })]),
            },
            ["pixels"] = pixels,
            ["metresPerPixel"] = cell,
            ["origin"] = "north-west corner (-radius, -radius); rows run +Z (south), columns +X (east); little-endian",
            ["base"] = new JsonObject
            {
                ["elevation"] = "elevation.f32", ["moisture"] = "moisture.f32", ["temperature"] = "temperature.f32", ["hardness"] = "hardness.f32",
                ["solubility"] = "solubility.f32", ["biome"] = "biome.u8", ["water"] = "water.u8", ["rock"] = "rock.u8",
                ["canyonCountry"] = "canyon-country.u8",
            },
            ["canyons"] = canyons,
            // The ancient tower peaks' crowns (#11255): where #11254's tower interiors stand.
            ["ancientTowers"] = new JsonArray([.. AncientTowers.Find(map, source.Design).Select(crown => (JsonNode)new JsonObject
            {
                ["index"] = crown.Index, ["name"] = crown.Name, ["x"] = Math.Round(crown.X), ["z"] = Math.Round(crown.Z),
                ["elevation"] = Math.Round(crown.Elevation, 1), ["baseRadiusMetres"] = Math.Round(crown.BaseRadiusMetres),
            })]),
            ["changedMetres"] = ChangedMetres,
            ["rules"] = ruleNodes,
            ["exportedAt"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture),
            ["source"] = new JsonObject { ["commit"] = commit },
            ["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1),
        };
        File.WriteAllText(Path.Combine(work, "manifest.json"), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        if (Directory.Exists(output)) Directory.Delete(output, true);
        Directory.Move(work, output);
        log(FormattableString.Invariant($"influences: written to {output} in {clock.Elapsed.TotalSeconds:F1} s"));
        return 0;
    }

    /// <summary>A canyon's centreline is written with one of this many of its points (24 m apart).</summary>
    private const int CanyonPointStride = 10;

    /// <summary>
    /// The canyons each source places (#11227), as its strength already cut them, written to canyons.json with their centrelines and
    /// depths, and a census per source by region: the design area weighing most over a canyon's middle, else its biome.
    /// A source the generator does not build yet is listed with its setting and no canyons.
    /// </summary>
    /// <summary>
    /// Raises each pixel's change to the most any walked-drainage river node in it rose without the rule (#11271): a valley rule
    /// cuts the walked rivers below the continent, which the continent's own difference cannot show. Only nodes the network
    /// routes a river along count; hillsides between rivers barely move.
    /// </summary>
    private static void RiverRise(MapDrainage game, MapDrainage off, int pixels, double radius, float[] change)
    {
        MapGrid grid = game.Grid;
        if (off.Grid != grid) return;
        double cell = radius * 2 / pixels;
        float[] rise = new float[change.Length];
        Array.Fill(rise, float.NegativeInfinity);
        foreach (Reach reach in game.Network.Reaches)
        foreach (int node in reach.Nodes)
        {
            int px = Math.Clamp((int)((grid.X(node) + radius) / cell), 0, pixels - 1), pz = Math.Clamp((int)((grid.Z(node) + radius) / cell), 0, pixels - 1);
            int i = (pz * pixels) + px;
            rise[i] = Math.Max(rise[i], off.ElevationAt(node) - game.ElevationAt(node));
        }

        for (int i = 0; i < change.Length; i++)
            if (rise[i] > change[i]) change[i] = rise[i];
    }

    private static JsonObject Canyons(WorldMap map, ContinentDesign? design, string work, Action<string> log)
    {
        Stopwatch clock = Stopwatch.StartNew();
        JsonArray list = [];
        JsonArray sources = [];
        foreach (CanyonSourceSetting setting in CanyonSources.All)
        {
            // A proposal's canyons are placed on a drainage of its own world under its own design; the game's, on the world's.
            MapDrainage? drainage = !map.Scale.Continental ? null : design == ContinentDesign.For(map.Configuration.Size) ? MapRegions.For(map).Drainage : new MapDrainage(map, design);
            IReadOnlyList<PlacedCanyon> placed = setting.Source switch
            {
                CanyonSource.Natural when drainage is not null => drainage.PlacedCanyons,
                CanyonSource.Ruin when drainage is not null => drainage.PlacedRuinCanyons,
                _ => [],
            };
            IReadOnlyList<BuriedCity> cities = setting.Source == CanyonSource.Ruin && drainage is not null ? drainage.RuinPlan.Cities : [];
            // A ruin canyon's census region is its buried city, named with the region it stands in (#11248).
            string RegionOf(PlacedCanyon canyon) => cities.Count == 0 ? Region(map, design, canyon.X, canyon.Z)
                : cities.MinBy(city => Math.Pow(city.X - canyon.X, 2) + Math.Pow(city.Z - canyon.Z, 2)) is BuriedCity near
                    ? FormattableString.Invariant($"Buried city {near.Id + 1} ({Region(map, design, near.X, near.Z)})") : "";
            Dictionary<string, (int Count, double Length, double Deepest, double DepthLength)> census = [];
            foreach (PlacedCanyon canyon in placed)
            {
                string region = RegionOf(canyon);
                double deepest = canyon.DeepestMetres, mean = canyon.MeanDepthMetres;
                (int c, double l, double d, double dl) = census.GetValueOrDefault(region);
                census[region] = (c + 1, l + canyon.LengthMetres, Math.Max(d, deepest), dl + (mean * canyon.LengthMetres));
                CanyonPoint[] points = canyon.Canyon.Points;
                list.Add(new JsonObject
                {
                    ["source"] = setting.Source.ToString(), ["reach"] = canyon.Canyon.Reach, ["side"] = canyon.Side, ["region"] = region,
                    ["lengthMetres"] = Math.Round(canyon.LengthMetres), ["deepestMetres"] = Math.Round(deepest, 1),
                    ["meanDepthMetres"] = Math.Round(mean, 1), ["rock"] = RockKinds.Of(points[points.Length / 2].Rock).Name,
                    ["points"] = new JsonArray([.. points.Where((_, k) => k % CanyonPointStride == 0 || k == points.Length - 1)
                        .Select(p => (JsonNode)new JsonArray(Math.Round(p.X), Math.Round(p.Z), Math.Round(p.Depth, 1)))]),
                });
            }

            sources.Add(new JsonObject
            {
                ["source"] = setting.Source.ToString(), ["name"] = setting.Name, ["built"] = setting.Built, ["strength"] = setting.Strength, ["about"] = setting.About,
                ["placed"] = placed.Count, ["side"] = placed.Count(c => c.Side), ["lengthKm"] = Math.Round(placed.Sum(c => c.LengthMetres) / 1000, 1),
                ["deepestMetres"] = placed.Count > 0 ? Math.Round(placed.Max(c => c.DeepestMetres), 1) : 0,
                ["cities"] = new JsonArray([.. cities.Select(city => (JsonNode)new JsonObject
                {
                    ["landmarks"] = Landmarks(map, design, city, log),
                    ["id"] = city.Id + 1, ["x"] = Math.Round(city.X), ["z"] = Math.Round(city.Z), ["radiusMetres"] = Math.Round(city.Radius),
                    ["depthMetres"] = Math.Round(city.Depth, 1), ["coverMetres"] = Math.Round(city.Cover, 1), ["loweredMetres"] = Math.Round(city.Lowered, 1),
                    ["pinned"] = city.Pinned, ["region"] = Region(map, design, city.X, city.Z),
                })]),
                ["census"] = new JsonArray([.. census.OrderByDescending(pair => pair.Value.Length).Select(pair => (JsonNode)new JsonObject
                {
                    ["region"] = pair.Key, ["canyons"] = pair.Value.Count, ["lengthKm"] = Math.Round(pair.Value.Length / 1000, 1),
                    ["deepestMetres"] = Math.Round(pair.Value.Deepest, 1), ["meanDepthMetres"] = Math.Round(pair.Value.DepthLength / Math.Max(1, pair.Value.Length), 1),
                })]),
            });
            log(FormattableString.Invariant($"influences: {setting.Name} ({(setting.Built ? $"strength {setting.Strength}" : "not built")}): {placed.Count} canyons, {placed.Sum(c => c.LengthMetres) / 1000:F0} km"));
            foreach (BuriedCity city in cities)
                log(FormattableString.Invariant($"influences:   buried city {city.Id + 1} at ({city.X:F0}, {city.Z:F0}), {Region(map, design, city.X, city.Z)}: radius {city.Radius:F0} m, {city.Depth:F0} m deep (cover {city.Cover:F0} m, river lowered {city.Lowered:F0} m){(city.Pinned ? ", pinned" : "")}"));
            if (setting.Source == CanyonSource.Natural && drainage is not null)
            {
                // Why rivers big enough for a canyon do or don't get one, in warm dry country (desert and shrubland).
                IReadOnlyDictionary<CanyonCondition, double> why = CanyonRule.Diagnose(map, drainage!, design, s => MapBiomes.Arid(WorldMap.Biome(s)));
                log("influences: canyon-sized rivers in warm dry country, km by the conditions they meet: " + string.Join(", ",
                    why.OrderByDescending(pair => pair.Value).Select(pair => FormattableString.Invariant($"{pair.Key} {pair.Value:F0}"))));
            }
        }

        File.WriteAllText(Path.Combine(work, "canyons.json"), new JsonObject { ["canyons"] = list }.ToJsonString());
        log(FormattableString.Invariant($"influences: canyons in {clock.Elapsed.TotalSeconds:F1} s"));
        return new JsonObject { ["file"] = "canyons.json", ["sources"] = sources };
    }

    /// <summary>A buried city's hotbed reaches this far, and its landmarks are compared with a ring this far out (metres).</summary>
    private const double LandmarkRingInner = 5_000, LandmarkRingOuter = 8_000;

    /// <summary>
    /// The landmarks in a buried city and in the ring about it (#11248), by kind and per 100 km², so the census shows the city
    /// as a hotbed for ruins. Only on the game's own world, whose recipe places them.
    /// </summary>
    private static JsonObject Landmarks(WorldMap map, ContinentDesign? design, BuriedCity city, Action<string> log)
    {
        if (design != ContinentDesign.For(map.Configuration.Size)) return [];
        TerrainRecipe recipe = map.Configuration.CreateRecipe(EngineTerrainDraws.Shared, map);
        double reach = city.Radius * RuinCanyonRule.HotbedReach;
        Dictionary<string, int> inside = [], ring = [];
        int insideCells = 0, ringCells = 0;
        long cell = PoiConstants.CellSize;
        for (long cz = (long)Math.Floor((city.Z - LandmarkRingOuter) / cell); cz <= (long)Math.Floor((city.Z + LandmarkRingOuter) / cell); cz++)
        for (long cx = (long)Math.Floor((city.X - LandmarkRingOuter) / cell); cx <= (long)Math.Floor((city.X + LandmarkRingOuter) / cell); cx++)
        {
            double d = Math.Sqrt(Math.Pow(((cx + 0.5) * cell) - city.X, 2) + Math.Pow(((cz + 0.5) * cell) - city.Z, 2));
            Dictionary<string, int>? into = d <= reach ? inside : d is >= LandmarkRingInner and <= LandmarkRingOuter ? ring : null;
            if (into is null) continue;
            if (into == inside) insideCells++; else ringCells++;
            foreach (PoiSite site in recipe.Placement.SitesAt(cx, cz))
                into[site.Kind.ToString()] = into.GetValueOrDefault(site.Kind.ToString()) + 1;
        }

        double cellKm2 = cell * cell / 1e6;
        JsonObject Per(Dictionary<string, int> counts, int cells) => new([.. counts.OrderBy(pair => pair.Key).Select(pair =>
            new KeyValuePair<string, JsonNode?>(pair.Key, new JsonObject { ["count"] = pair.Value, ["per100km2"] = Math.Round(pair.Value / (cells * cellKm2) * 100, 1) }))]);
        log(FormattableString.Invariant($"influences:   buried city {city.Id + 1} landmarks per 100 km², inside vs ring: ruins {Density(inside, "Ruin", insideCells):F0} vs {Density(ring, "Ruin", ringCells):F0}, dungeon entrances {Density(inside, "DungeonEntrance", insideCells):F0} vs {Density(ring, "DungeonEntrance", ringCells):F0}"));
        return new JsonObject { ["insideKm2"] = Math.Round(insideCells * cellKm2, 1), ["ringKm2"] = Math.Round(ringCells * cellKm2, 1), ["inside"] = Per(inside, insideCells), ["ring"] = Per(ring, ringCells) };

        double Density(Dictionary<string, int> counts, string kind, int cells) => cells == 0 ? 0 : counts.GetValueOrDefault(kind) / (cells * cellKm2) * 100;
    }

    /// <summary>A canyon's region: the design area weighing most at a point (at least half), else the biome there.</summary>
    private static string Region(WorldMap map, ContinentDesign? design, double x, double z)
    {
        const double AreaWeight = 0.5;
        DesignArea? area = design?.Areas.MaxBy(a => a.Weight(x / map.Radius, z / map.Radius));
        return area is not null && area.Weight(x / map.Radius, z / map.Radius) >= AreaWeight ? area.Name : MapBiomes.Name(WorldMap.Biome(map.Broad(x, z)));
    }

    private static string Safe(string id) => id.Replace(':', '-');

    private static void Write(string folder, string name, float[] values) =>
        File.WriteAllBytes(Path.Combine(folder, name), MemoryMarshal.AsBytes(values.AsSpan()).ToArray());

}
