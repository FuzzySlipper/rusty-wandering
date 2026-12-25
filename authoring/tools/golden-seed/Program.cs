using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using GoldenSeed;
using Rusty.Engine;

// The golden-seed exporter (#11125). Run from the repository root:
//
//   dotnet run --project authoring/tools/golden-seed -c Release [-- export] [--config FILE] [--out DIR] [--cache DIR] [--workers N] [--limit N]
//       [--carry-from IDENTITY [--verify-every N]]
//   dotnet run --project authoring/tools/golden-seed -c Release -- influences [--pixels N] [--out DIR] [--design FILE [--name NAME]] [--quick]
//   dotnet run --project authoring/tools/golden-seed -c Release -- cave poi:CX:CZ [--out DIR] [--cache DIR]
//   dotnet run --project authoring/tools/golden-seed -c Release -- pinch poi:CX:CZ [--summary] [--out DIR]
//   dotnet run --project authoring/tools/golden-seed -c Release -- canyon-census [--out DIR] [--workers N]
//   dotnet run --project authoring/tools/golden-seed -c Release -- towers [--out DIR]
//   dotnet run --project authoring/tools/golden-seed -c Release -- town-shores [--seed N] [--out DIR]
//   dotnet run --project authoring/tools/golden-seed -c Release -- towns [--seed N] [--size METRES] [--out DIR]
//   dotnet run --project authoring/tools/golden-seed -c Release -- cave-water [--out DIR] [--workers N] [--every N]
//   dotnet run --project authoring/tools/golden-seed -c Release -- cover [boxes] [--start ROW] [--into METRES] [--trench METRES] [--out DIR]
//   dotnet run --project authoring/tools/golden-seed -c Release -- karst-surface [--every N] [--workers N] [--system ID] [--out DIR]
//   dotnet run --project authoring/tools/golden-seed -c Release -- relief [--step METRES] [--out DIR] [--workers N] [--tiles X:Z,X:Z]
//   dotnet run --project authoring/tools/golden-seed -c Release -- deep-drains [--systems [--every N] [--workers N]] [--out DIR]
//   dotnet run --project authoring/tools/golden-seed -c Release -- great-river [--seed N] [--picture FILE.ppm]
//   dotnet run --project authoring/tools/golden-seed -c Release -- settlements [--seed N] [--picture FILE.ppm]
//   dotnet run --project authoring/tools/golden-seed -c Release -- farmland [--seed N] [--out EXPORT] [--picture FILE.ppm] [--around NAME [--close FILE.ppm] [--half METRES]]
//   dotnet run --project authoring/tools/golden-seed -c Release -- system-walk SYSTEM [--boxes 0,1]
//   dotnet run --project authoring/tools/golden-seed -c Release -- resurgence-shafts [--every N] [--limit N] [--only SYSTEM,SYSTEM] [--out DIR]
//   dotnet run --project authoring/tools/golden-seed -c Release -- arrival X Z [--from X,Z] [--limit SECONDS]
//
// export generates the world golden-seed.json names with the product's generator and the Engine's keyed draws (this is an
// Engine tool host, so no game runs), and writes every layer to the export folder (default authoring/assets/golden-seed/):
// the continent raster, the rivers, the walked drainage, the towns, lakes and sites, every place, cave way and crossing of
// the continent a region tile at a time, and the walking-detail windows about the towns. A tile is cached under the
// generator's identity (authoring/assets/golden-seed-cache/<identity>/), so a rerun with unchanged generator code reuses it.
// cave generates the cave under one cave mouth of the current export and writes its simplified view for the CMS.
// pinch is a diagnostic: which stage of the generator closed a cave's route (see Pinch.cs).
// canyon-census reads every crossing and town pad a canyon reaches against its cross-section and writes canyon-census.json into
// the export folder for the CMS atlas (see CanyonCensus.cs).
// cave-water reads every planned cave system's base level, mouths and spring against the walked rivers and writes
// cave-water.tsv, a row a system, into the export folder (see CaveWaterCensus.cs); --every N reads every Nth row and column
// of region tiles for a quick look.
// relief samples the walking ground every --step metres (32 by default) over every region tile with land and writes relief/
// into the export folder for the CMS relief view (see ReliefExport.cs); it is its own command so the export stays lean.
// deep-drains plans the limestone's deep drains (#11290) from every skeleton site and the walked drainage and writes
// deep-drains/ into the export folder: drains.tsv, carved.tsv, resurgences.tsv and the field's rasters; it checks the plan's
// invariants against the game's, reports the towers' underways, and with --systems builds every system (minutes) to measure
// the floors the plan estimates and check that no joined system keeps a spring of its own (see DeepDrainCensus.cs).
// towns (#11404) lays every town as the game does and writes towns/ into the export folder for the CMS Towns page: index.json, a
// census.txt line block a town (grid, blocks and levels, largest step, the water's edge against the waterfront, rim clearance,
// pieces over water or off the pad, sites passed over), and a town's own JSON with its pieces as the game stands them and a 1 m
// patch of the walked ground and water about it (see TownCensus.cs).
// great-river measures the great river's trunk (#11426) on the walked drainage: the course the seed drew, the trunk's length,
// catchment share, mouth discharge, floodplain width and tributaries (see GreatRiverCensus.cs).
// settlements lists the settled land (#11425): every settlement kind against its design target, why each stands where it does,
// its spacing and what it gathers about, and how the land is clustered (see SettlementCensus.cs).
// farmland (#11428) lays each settlement's hinterland and counts its bands by kind, the land within reach too poor to farm and the
// settlements short of farmland; it draws the continent's farmland and, with --around, a close view about one place (see FarmlandCensus.cs).
// system-walk (#11417) builds a planned system's boxes and walks them with the gravity walker as craft.cave.plan way does: each
// box's walker legs on its finished voxels, each shaft's fall against where the box below's legs start, each side mouth's reach
// and the ways between them. resurgence-shafts does that for every resurgence box with a shaft and the box at its other end, and
// writes resurgence-shafts.tsv into the export folder (see SystemWalk.cs).
// arrival (#11489) makes ready what a far arrival at X,Z waits for, as the game's arrival check asks for it (region tiles,
// the underground plan, column bands), printing each second what is still missing and the region tiles' builds and rebuilds;
// --from keeps the departure point's tiles in use as a waiting player's would be. It then times the retained chunks' content
// check. Rebuilds climbing means the arrival's tiles outnumber the region cache (MapRegions.CacheLimit).

const int RasterRows = 256;
// Region tiles kept built while exporting (#11126; about 30 MB each): the 551 km continent is 35 tiles wide,
// and each row reaches into its neighbours above and below (plus underground network neighbours one row further),
// so ~4.5 rows (160) stay warm without evicting active rows.
const int RegionTilesKept = 160;
// The regions' hills (RegionLand) add zero amplitude at or below WaterLevel (2 m), so 1 m below water level skips pure ocean tiles
// (~30% of the map) without ever skipping coastal land or shoals.
const double SeaMarginMetres = 1.0;
const double SeaProbeMetres = 250;
// --carry-from: a tile whose ground, a kilometre round, stands this far above the water on the continent map is copied from
// an earlier identity's cache of the same generator version rather than made again (a version bump redraws every place);
// every --verify-every'th carried tile is made again and must match.
const double DryMarginMetres = 50;
const double DryReachMetres = 1000;
string[] rasterLayers = ["elevation", "temperature", "moisture", "rock", "biome", "water"];
string[] rasterKinds = ["f32", "f32", "f32", "f32", "u8", "u8"];
JsonSerializerOptions indented = new() { WriteIndented = true };

string repo = Repository();
Dictionary<string, string> options = Options(args.Skip(args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal) ? 1 : 0).ToArray());
string command = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal) ? args[0] : "export";
string output = Path.GetFullPath(options.GetValueOrDefault("out", Path.Combine(repo, "authoring/assets/golden-seed")));
string cacheRoot = Path.GetFullPath(options.GetValueOrDefault("cache", Path.Combine(repo, "authoring/assets/golden-seed-cache")));

if (command == "cave")
{
    string id = args.Length > 1 ? args[1] : throw new ArgumentException("cave needs a mouth's id, poi:CX:CZ");
    return CaveCommand(id);
}

if (command == "underground")
{
    JsonObject ugConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration ugConfiguration = new(ugConfig["seed"]!.GetValue<ulong>(), ugConfig["size"]!.GetValue<int>());
    int ugPixels = ugConfig["pixels"]!.GetValue<int>();
    int ugWorkers = int.Parse(options.GetValueOrDefault("workers", Math.Max(1, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
    IReadOnlyList<UndergroundCoarseness> presets = options.TryGetValue("levels", out string? levelList)
        ? [.. levelList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(UndergroundPlan.Preset)]
        : UndergroundPlan.Presets;
    // The ground boxes are buried under and mouths open onto (#11209 round 3): the walked ground by default, the recipe's
    // continuous height (region tiles built as the plan reaches them); --ground broad takes the continent's smooth ground,
    // which stands about 18 m above the walked ground where erosion lowered it.
    string groundName = options.GetValueOrDefault("ground", "walked");
    bool ugForce = options.ContainsKey("force");
    string ugCacheKey = UndergroundExport.CacheKey(ugConfiguration, ugPixels, presets, groundName, output);
    Console.WriteLine($"underground plan export: seed={ugConfiguration.Seed} size={ugConfiguration.Size} levels={string.Join(",", presets.Select(p => p.Name))} ground={groundName} key={ugCacheKey}");
    if (!ugForce && UndergroundExport.TryReuse(ugCacheKey, presets, output, cacheRoot, Console.WriteLine))
        return 0;
    WorldMap ugMap = WorldMapGenerator.Generate(ugConfiguration);
    Func<double, double, double>? ugGround = null;
    Func<MapCanyons>? ugCanyons = null;
    Func<UndergroundWater>? ugWater = null;
    if (groundName == "walked")
    {
        if (ugMap.Scale.Continental) MapRegions.For(ugMap).Capacity = RegionTilesKept;
        TerrainRecipe ugRecipe = ugConfiguration.CreateRecipe(EngineTerrainDraws.Shared, ugMap);
        ugGround = (x, z) => ugRecipe.BaseContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z));
        // The canyons the walked ground is cut by, which systems meet (#11249), as the game's plan has them.
        if (ugRecipe.Regions is MapRegions ugRegions) ugCanyons = () => ugRegions.Canyons;
        // The water base levels are read from (#11330), as the game's plan has it.
        ugWater = () => ugRecipe.UndergroundWater;
    }
    else if (groundName != "broad")
    {
        throw new ArgumentException("--ground is walked or broad.");
    }

    return UndergroundExport.Run(ugMap, ugPixels, output, presets, ugWorkers, ugGround, groundName, Console.WriteLine, ugCanyons, ugWater, cacheRoot, ugCacheKey);
}

if (command == "towers")
{
    // The buried ancient towers' interiors (#11254): each tower's plan, walk check and section, for the census and the CMS.
    JsonObject towerConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration towerConfiguration = new(towerConfig["seed"]!.GetValue<ulong>(), towerConfig["size"]!.GetValue<int>());
    WorldMap towerMap = WorldMapGenerator.Generate(towerConfiguration);
    MapRegions.For(towerMap).Capacity = RegionTilesKept;
    TerrainRecipe towerRecipe = towerConfiguration.CreateRecipe(EngineTerrainDraws.Shared, towerMap);
    return TowerExport.Run(towerMap, (x, z) => towerRecipe.BaseContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)), output, Console.WriteLine, towerRecipe.Underground,
        () => towerConfiguration.CreateRecipe(EngineTerrainDraws.Shared, towerMap).Underground);
}

if (command == "relief")
{
    // The walked relief (#11264): the walking ground's height over every region tile with land, for the CMS relief view.
    JsonObject reliefConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration reliefConfiguration = new(reliefConfig["seed"]!.GetValue<ulong>(), reliefConfig["size"]!.GetValue<int>());
    int reliefWorkers = int.Parse(options.GetValueOrDefault("workers", Math.Max(1, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
    int reliefStep = int.Parse(options.GetValueOrDefault("step", ReliefExport.DefaultStep.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
    // --tiles X:Z,X:Z bakes only those tiles (#11271: a quick census of a few regions while tuning).
    HashSet<(int X, int Z)>? onlyTiles = options.TryGetValue("tiles", out string? tileList)
        ? [.. tileList.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split(':')).Select(pair => (int.Parse(pair[0], CultureInfo.InvariantCulture), int.Parse(pair[1], CultureInfo.InvariantCulture)))]
        : null;
    bool reliefForce = options.ContainsKey("force");
    string reliefCacheKey = ReliefExport.CacheKey(reliefConfiguration, reliefStep, onlyTiles);
    if (!reliefForce && ReliefExport.TryReuse(reliefCacheKey, reliefStep, output, cacheRoot, Console.WriteLine))
        return 0;
    Stopwatch reliefClock = Stopwatch.StartNew();
    WorldMap reliefMap = WorldMapGenerator.Generate(reliefConfiguration);
    MapRegions.For(reliefMap).Capacity = RegionTilesKept;
    TerrainRecipe reliefRecipe = reliefConfiguration.CreateRecipe(EngineTerrainDraws.Shared, reliefMap);
    ulong reliefTerrain = TerrainGenerationFingerprint.Compute(reliefConfiguration.CreateRecipe(EngineTerrainDraws.Shared, reliefMap), TerrainGenerationFingerprint.Startup);
    Console.WriteLine($"relief: map {reliefMap.Fingerprint:x16}, terrain {reliefTerrain:x16}, generated in {reliefClock.Elapsed.TotalSeconds:F1} s");
    // What made the relief, so the CMS can say when it is from another generator than the export beside it.
    JsonObject reliefSource = new()
    {
        ["seed"] = reliefConfiguration.Seed, ["size"] = reliefConfiguration.Size, ["generatorVersion"] = reliefConfiguration.GeneratorVersion,
        ["map"] = reliefMap.Fingerprint.ToString("x16", CultureInfo.InvariantCulture), ["terrain"] = reliefTerrain.ToString("x16", CultureInfo.InvariantCulture),
        ["reliefStamp"] = GoldenSeedSource.ReliefStamp.ToString("x16", CultureInfo.InvariantCulture),
        ["commit"] = Git(repo, "rev-parse HEAD"), ["enginePair"] = EnginePair(repo), ["exportedAt"] = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture),
    };
    long reliefRadius = reliefConfiguration.Size / 2;
    return ReliefExport.Run(reliefMap, reliefRecipe, reliefStep, output, reliefWorkers,
        (tx, tz) => AllSea(reliefMap, tx, tz, reliefRadius) || (onlyTiles is not null && !onlyTiles.Contains((tx, tz))), reliefSource, Console.WriteLine, cacheRoot, reliefCacheKey);
}

if (command == "formations")
{
    // Formations per planned box by style and role, and the planned switch that moves them (#11220): formations [singles] [multis].
    JsonObject formationConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration formationConfiguration = new(formationConfig["seed"]!.GetValue<ulong>(), formationConfig["size"]!.GetValue<int>());
    TerrainRecipe formationRecipe = formationConfiguration.CreateRecipe(EngineTerrainDraws.Shared, WorldMapGenerator.Generate(formationConfiguration));
    // --styles N: what each style makes of its caves (#11234), N boxes a style.
    if (options.TryGetValue("styles", out string? perStyle))
    {
        // --style NAME takes one style alone.
        return FormationCensus.RunStyles(formationRecipe, Path.Combine(output, "underground", "fine", "summary.json.gz"), int.Parse(perStyle, CultureInfo.InvariantCulture), Console.WriteLine,
            options.GetValueOrDefault("style"), options.ContainsKey("blind"));
    }

    int singleCount = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 4;
    int multiCount = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 2;
    return FormationCensus.Run(formationRecipe, Path.Combine(output, "underground", "fine", "summary.json.gz"), singleCount, multiCount, Console.WriteLine);
}

if (command == "cover")
{
    // What the seal cut from boxes under low ground, blind and with their overburden (#11332): cover [boxes].
    JsonObject coverConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration coverConfiguration = new(coverConfig["seed"]!.GetValue<ulong>(), coverConfig["size"]!.GetValue<int>());
    TerrainRecipe coverRecipe = coverConfiguration.CreateRecipe(EngineTerrainDraws.Shared, WorldMapGenerator.Generate(coverConfiguration));
    return CoverCensus.Run(coverRecipe, Path.Combine(output, "underground", "fine", "summary.json.gz"), args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 8,
        int.Parse(options.GetValueOrDefault("start", "0"), CultureInfo.InvariantCulture), double.Parse(options.GetValueOrDefault("into", "0"), CultureInfo.InvariantCulture),
        Console.WriteLine, double.Parse(options.GetValueOrDefault("trench", "0"), CultureInfo.InvariantCulture));
}

if (command == "influences")
{
    // The terrain influences (#11227): every rule's settings, where it acts, and what switching it off changes, for the CMS.
    JsonObject influenceConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration influenceConfiguration = new(influenceConfig["seed"]!.GetValue<ulong>(), influenceConfig["size"]!.GetValue<int>());
    int influencePixels = int.Parse(options.GetValueOrDefault("pixels", InfluenceExport.DefaultPixels.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
    int influenceWorkers = int.Parse(options.GetValueOrDefault("workers", Math.Max(1, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
    // --design FILE generates the world from a proposed design instead of the game's, exported beside it as influences-NAME (--name).
    ContinentDesign? proposal = options.TryGetValue("design", out string? designFile) ? ContinentDesign.Parse(File.ReadAllText(designFile)) : null;
    string influenceFolder = options.TryGetValue("name", out string? influenceName) ? $"influences-{influenceName}" : proposal is null ? "influences" : $"influences-{proposal.Name}";
    // --quick skips generating the continent without each rule (settings, footprints and canyons only).
    return InfluenceExport.Run(influenceConfiguration, proposal, influencePixels, Path.Combine(output, influenceFolder), influenceWorkers, Git(repo, "rev-parse HEAD"), Console.WriteLine,
        options.ContainsKey("quick"));
}

if (command == "live-golden")
{
    // The default world's live generator fingerprint (TerrainGenerationGoldens.Live), as a host computes it with the Engine's
    // keyed draws: the row a generator bump records, without serving the product.
    TerrainConfiguration liveConfiguration = TerrainConfiguration.Default;
    ulong live = TerrainGenerationFingerprint.Compute(liveConfiguration.CreateRecipe(EngineTerrainDraws.Shared, WorldMapGenerator.Generate(liveConfiguration)),
        TerrainGenerationFingerprint.Startup);
    Console.WriteLine(FormattableString.Invariant($"[{TerrainGeneratorContract.CurrentVersion}] = 0x{live:x16}UL,"));
    return 0;
}

if (command == "network-cost")
{
    // What a region tile's networks cost on a fresh plan (#11260): the first system there, then its tile's network, cold.
    JsonObject costConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration costConfiguration = new(costConfig["seed"]!.GetValue<ulong>(), costConfig["size"]!.GetValue<int>());
    TerrainRecipe costRecipe = costConfiguration.CreateRecipe(EngineTerrainDraws.Shared, WorldMapGenerator.Generate(costConfiguration));
    int ctx = int.Parse(args[1], CultureInfo.InvariantCulture), ctz = int.Parse(args[2], CultureInfo.InvariantCulture);
    UndergroundPlanner costPlanner = costRecipe.Underground.Planner;
    UndergroundSite first = costPlanner.Skeleton(ctx, ctz).Sites[0];
    var single = System.Diagnostics.Stopwatch.StartNew();
    _ = UndergroundPlan.BuildSite(first, costRecipe.Map, FrontierBound.For(costRecipe.Map), (x, z) => costRecipe.BaseContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)), costPlanner.Coarseness,
        costRecipe.Regions?.Canyons, costRecipe.UndergroundWater);
    Console.WriteLine(FormattableString.Invariant($"one system cold {single.Elapsed.TotalMilliseconds:F0} ms"));
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var tile = costPlanner.Network(ctx, ctz);
    Console.WriteLine(FormattableString.Invariant($"tile {ctx}:{ctz}: {costPlanner.Skeleton(ctx, ctz).Sites.Count} sites; network cold {watch.Elapsed.TotalMilliseconds:F0} ms (its own {tile.Milliseconds:F0} ms)"));
    watch.Restart();
    _ = costPlanner.SystemAt(first);
    Console.WriteLine(FormattableString.Invariant($"then a system there {watch.Elapsed.TotalMilliseconds:F0} ms"));
    return 0;
}

if (command == "town-shores")
{
    // Towns against their shores (#10004): each town's plan with the estimated and measured waterfront and piers, and a census line.
    JsonObject shoreConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    ulong shoreSeed = options.TryGetValue("seed", out string? seedText) ? ulong.Parse(seedText, CultureInfo.InvariantCulture) : shoreConfig["seed"]!.GetValue<ulong>();
    TerrainConfiguration shoreConfiguration = new(shoreSeed, shoreConfig["size"]!.GetValue<int>());
    WorldMap shoreMap = WorldMapGenerator.Generate(shoreConfiguration);
    MapRegions.For(shoreMap).Capacity = RegionTilesKept;
    return TownShores.Run(shoreMap, shoreConfiguration.CreateRecipe(EngineTerrainDraws.Shared, shoreMap), TownContent.Read(TownContentFiles(repo)),
        options.ContainsKey("out") ? output : Path.Combine(repo, "authoring/assets/town-shores", shoreSeed.ToString(CultureInfo.InvariantCulture)), Console.WriteLine);
}

if (command == "towns")
{
    // The towns as the game lays them (#11404): the census, and towns/ for the CMS Towns page.
    JsonObject townsConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration townsConfiguration = new(
        options.TryGetValue("seed", out string? townsSeed) ? ulong.Parse(townsSeed, CultureInfo.InvariantCulture) : townsConfig["seed"]!.GetValue<ulong>(),
        options.TryGetValue("size", out string? townsSize) ? int.Parse(townsSize, CultureInfo.InvariantCulture) : townsConfig["size"]!.GetValue<int>());
    bool townsForce = options.ContainsKey("force");
    string townsCacheKey = TownCensus.CacheKey(townsConfiguration);
    if (!townsForce && TownCensus.TryReuse(townsCacheKey, output, cacheRoot, Console.WriteLine))
        return 0;
    WorldMap townsMap = WorldMapGenerator.Generate(townsConfiguration);
    MapRegions.For(townsMap).Capacity = RegionTilesKept;
    return TownCensus.Run(townsMap, townsConfiguration.CreateRecipe(EngineTerrainDraws.Shared, townsMap), TownContent.Read(TownContentFiles(repo)), output, Console.WriteLine, cacheRoot, townsCacheKey);
}

if (command == "drainage-shape")
{
    // Exact reach lattice inputs for shaped wet river banks (#10616): writes drainage-shape.bin into an export folder without a full export.
    JsonObject shapeConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration shapeConfiguration = new(
        options.TryGetValue("seed", out string? shapeSeed) ? ulong.Parse(shapeSeed, CultureInfo.InvariantCulture) : shapeConfig["seed"]!.GetValue<ulong>(),
        options.TryGetValue("size", out string? shapeSize) ? int.Parse(shapeSize, CultureInfo.InvariantCulture) : shapeConfig["size"]!.GetValue<int>());
    Stopwatch shapeClock = Stopwatch.StartNew();
    WorldMap shapeMap = WorldMapGenerator.Generate(shapeConfiguration);
    MapDrainage shapeDrainage = MapRegions.For(shapeMap).Drainage;
    Directory.CreateDirectory(output);
    string shapePath = Path.Combine(output, "drainage-shape.bin");
    shapeDrainage.WriteShape(shapePath);
    Console.WriteLine($"drainage-shape: {shapeDrainage.Network.Reaches.Count} reaches written to {shapePath} ({new FileInfo(shapePath).Length / 1024.0 / 1024.0:F1} MiB, {shapeClock.Elapsed.TotalSeconds:F1} s)");
    return 0;
}

if (command == "canyon-census")
{
    // Crossings and settlements against the canyons (#11247): floor, wall, rim or apron, for the census and the CMS.
    JsonObject censusConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration censusConfiguration = new(censusConfig["seed"]!.GetValue<ulong>(), censusConfig["size"]!.GetValue<int>());
    WorldMap censusMap = WorldMapGenerator.Generate(censusConfiguration);
    MapRegions.For(censusMap).Capacity = RegionTilesKept;
    int censusWorkers = int.Parse(options.GetValueOrDefault("workers", Math.Max(1, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
    return CanyonCensus.Run(censusConfiguration.CreateRecipe(EngineTerrainDraws.Shared, censusMap), censusMap, output, censusWorkers, Console.WriteLine);
}

if (command == "cave-water")
{
    // The planned systems' water against the walked rivers (#11330): base levels and resurgences beside the river nodes near them.
    JsonObject waterConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration waterConfiguration = new(waterConfig["seed"]!.GetValue<ulong>(), waterConfig["size"]!.GetValue<int>());
    WorldMap waterMap = WorldMapGenerator.Generate(waterConfiguration);
    MapRegions.For(waterMap).Capacity = RegionTilesKept;
    int waterWorkers = int.Parse(options.GetValueOrDefault("workers", Math.Max(1, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
    // --every N reads every Nth row and column of region tiles: a ninth of the continent at 3, for a quick look.
    int waterEvery = int.Parse(options.GetValueOrDefault("every", "1"), CultureInfo.InvariantCulture);
    return CaveWaterCensus.Run(waterConfiguration.CreateRecipe(EngineTerrainDraws.Shared, waterMap), waterMap, output, waterWorkers, waterEvery, Console.WriteLine);
}

if (command == "karst-surface")
{
    // Karst on the surface (#11331): the top boxes' roofs by style, and the plan's dolines and opened boxes.
    JsonObject karstConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration karstConfiguration = new(karstConfig["seed"]!.GetValue<ulong>(), karstConfig["size"]!.GetValue<int>());
    WorldMap karstMap = WorldMapGenerator.Generate(karstConfiguration);
    MapRegions.For(karstMap).Capacity = RegionTilesKept;
    int karstWorkers = int.Parse(options.GetValueOrDefault("workers", Math.Max(1, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
    int karstEvery = int.Parse(options.GetValueOrDefault("every", "1"), CultureInfo.InvariantCulture);
    // --system ID: that system's dolines and collapse alone, where they stand on the ground.
    if (options.TryGetValue("system", out string? karstSystem))
    {
        TerrainRecipe karstShown = karstConfiguration.CreateRecipe(EngineTerrainDraws.Shared, karstMap);
        return karstSystem.Split(',').Select(id => KarstSurfaceCensus.Show(karstShown, id, Console.WriteLine)).ToList().Max();
    }

    return KarstSurfaceCensus.Run(karstConfiguration.CreateRecipe(EngineTerrainDraws.Shared, karstMap), karstMap, output, karstWorkers, karstEvery, Console.WriteLine);
}

if (command == "deep-drains")
{
    // The limestone's deep drains (#11290): the drain field at a few grades and conduit sizes, and with --systems every planned
    // system against the conduit nearest its lowest level.
    JsonObject drainConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration drainConfiguration = new(drainConfig["seed"]!.GetValue<ulong>(), drainConfig["size"]!.GetValue<int>());
    WorldMap drainMap = WorldMapGenerator.Generate(drainConfiguration);
    MapRegions.For(drainMap).Capacity = RegionTilesKept;
    int drainWorkers = int.Parse(options.GetValueOrDefault("workers", Math.Max(1, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
    int drainEvery = int.Parse(options.GetValueOrDefault("every", "1"), CultureInfo.InvariantCulture);
    return DeepDrainCensus.Run(drainConfiguration.CreateRecipe(EngineTerrainDraws.Shared, drainMap), drainMap, output, drainWorkers, options.ContainsKey("systems"), drainEvery, Console.WriteLine);
}

if (command == "karst-streams")
{
    // What a sinking-streams rule would do to the walked rivers (#11330), from the drainage alone; nothing is changed.
    JsonObject karstConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration karstConfiguration = new(karstConfig["seed"]!.GetValue<ulong>(), karstConfig["size"]!.GetValue<int>());
    return KarstStreamCensus.Run(WorldMapGenerator.Generate(karstConfiguration), Console.WriteLine);
}

if (command == "great-river")
{
    // The great river's trunk on the walked drainage (#11426): length, catchment share, discharge, floodplain and tributaries.
    JsonObject riverConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    ulong riverSeed = options.TryGetValue("seed", out string? riverSeedText) ? ulong.Parse(riverSeedText, CultureInfo.InvariantCulture) : riverConfig["seed"]!.GetValue<ulong>();
    TerrainConfiguration riverConfiguration = new(riverSeed, riverConfig["size"]!.GetValue<int>());
    return GreatRiverCensus.Run(WorldMapGenerator.Generate(riverConfiguration), Console.WriteLine, options.GetValueOrDefault("picture"));
}

if (command == "settlements")
{
    // The settled land (#11425): every kind against its target, its reasons, spacing and clustering.
    JsonObject settledConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    ulong settledSeed = options.TryGetValue("seed", out string? settledSeedText) ? ulong.Parse(settledSeedText, CultureInfo.InvariantCulture) : settledConfig["seed"]!.GetValue<ulong>();
    TerrainConfiguration settledConfiguration = new(settledSeed, settledConfig["size"]!.GetValue<int>());
    return SettlementCensus.Run(WorldMapGenerator.Generate(settledConfiguration), Console.WriteLine, options.GetValueOrDefault("picture"));
}

if (command == "farmland")
{
    // The farmland (#11428): each kind's hinterlands, their bands' areas and the land too poor to farm; pictures of the continent and about one place.
    JsonObject farmConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    ulong farmSeed = options.TryGetValue("seed", out string? farmSeedText) ? ulong.Parse(farmSeedText, CultureInfo.InvariantCulture) : farmConfig["seed"]!.GetValue<ulong>();
    TerrainConfiguration farmConfiguration = new(farmSeed, farmConfig["size"]!.GetValue<int>());
    double farmHalf = options.TryGetValue("half", out string? halfText) ? double.Parse(halfText, CultureInfo.InvariantCulture) : FarmlandCensus.DefaultHalf;
    WorldMap farmMap = WorldMapGenerator.Generate(farmConfiguration);
    int farmResult = FarmlandCensus.Run(farmMap, Console.WriteLine, options.GetValueOrDefault("picture"), options.GetValueOrDefault("around"), options.GetValueOrDefault("close"), farmHalf);
    // With --out, the atlas's farmland layers are written into that export folder, for its continent and its windows, without a full export.
    if (farmResult == 0 && options.TryGetValue("out", out string? farmOut) && Farmland.For(farmMap) is Farmland farmed)
    {
        JsonObject farmManifest = JsonNode.Parse(File.ReadAllText(Path.Combine(farmOut, "manifest.json")))!.AsObject();
        if (farmManifest["world"]!["seed"]!.GetValue<ulong>() != farmSeed) throw new ArgumentException($"The export in {farmOut} is of another seed.");
        FarmlandExport.Write(farmMap, farmed, farmOut, farmManifest["continent"]!["pixels"]!.GetValue<int>());
        foreach (JsonNode? window in farmManifest["windows"]!.AsArray())
            FarmlandExport.WriteWindow(farmed, farmOut, window!["id"]!.GetValue<string>(), window["x"]!.GetValue<double>(), window["z"]!.GetValue<double>(),
                window["half"]!.GetValue<long>(), window["step"]!.GetValue<long>());
        Console.WriteLine($"  wrote the farmland layers into {farmOut}");
    }

    return farmResult;
}

if (command == "ruin-gates")
{
    // The ruin canyons' gate points (#11286, #11287): city, depth, cover and the cave that takes each, plan only.
    JsonObject gatesConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration gatesConfiguration = new(gatesConfig["seed"]!.GetValue<ulong>(), gatesConfig["size"]!.GetValue<int>());
    WorldMap gatesMap = WorldMapGenerator.Generate(gatesConfiguration);
    MapRegions.For(gatesMap).Capacity = RegionTilesKept;
    return RuinGateCensus.Run(gatesConfiguration.CreateRecipe(EngineTerrainDraws.Shared, gatesMap), gatesMap, output, Console.WriteLine);
}

if (command == "canyon-structures")
{
    // The ruin canyons' structures (#11286, #11287): laid out, built offline and walked, for the census and the CMS.
    JsonObject structuresConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration structuresConfiguration = new(structuresConfig["seed"]!.GetValue<ulong>(), structuresConfig["size"]!.GetValue<int>());
    WorldMap structuresMap = WorldMapGenerator.Generate(structuresConfiguration);
    MapRegions.For(structuresMap).Capacity = RegionTilesKept;
    return StructureCensus.Run(structuresConfiguration.CreateRecipe(EngineTerrainDraws.Shared, structuresMap), structuresMap, output, Console.WriteLine);
}

if (command == "mouth-walk")
{
    // A side mouth walked into by the live controller (#11386): from the stand outside it, where craft.cave.plan goto puts a
    // player, straight in, with the mouth's box built and admitted as the walking session admits it. mouth-walk <system> <mouth>.
    if (args.Length < 3) throw new ArgumentException("mouth-walk needs <systemId> <mouth>, e.g. mouth-walk ug:fine:10:-6:5 1");
    JsonObject walkConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration walkConfiguration = new(walkConfig["seed"]!.GetValue<ulong>(), walkConfig["size"]!.GetValue<int>());
    WorldMap walkMap = WorldMapGenerator.Generate(walkConfiguration);
    MapRegions.For(walkMap).Capacity = RegionTilesKept;
    TerrainRecipe walkRecipe = walkConfiguration.CreateRecipe(EngineTerrainDraws.Shared, walkMap);
    PlannedUnderground.Placed walked = walkRecipe.Underground.System(args[1]) ?? throw new ArgumentException($"The plan has no system {args[1]}.");
    UndergroundMouth walkMouth = walked.System.Mouths[int.Parse(args[2], CultureInfo.InvariantCulture)];
    (ulong walkSeed, CaveSetting walkSetting, KarstCave.Settings walkSettings) = PlannedCaveSettings.For(walked.System, walkMouth.BoxIndex, UnderCaves.Settings(), walkRecipe.Underground.Surface);
    CavePlacement walkBox = walked.Boxes[walkMouth.BoxIndex];
    UndergroundCave walkCave = UnderCaves.Prepare(DungeonCandidates.Generate(DungeonApproach.Karst, walkSeed, 0, 1d, null, walkSetting, walkSettings), walkBox);
    (int onx, int onz) = PlannedCaves.Outward(walkMouth.Face);
    float outside = float.Parse(options.GetValueOrDefault("outside", "6"), CultureInfo.InvariantCulture);
    System.Numerics.Vector3 mouthAt = new((float)walkMouth.WorldX, (float)walkMouth.WorldY, (float)walkMouth.WorldZ);
    System.Numerics.Vector3 stand = mouthAt + new System.Numerics.Vector3(onx * outside, 1f, onz * outside), inside = mouthAt - new System.Numerics.Vector3(onx * 6f, 0f, onz * 6f);
    // Where goto stands a player: on a cliff mouth's lip (#11386), its own passage's (#11480).
    if (PlannedCaves.MouthTendril(walked.System, walkBox, int.Parse(args[2], CultureInfo.InvariantCulture))?.LipStand is System.Numerics.Vector3 lip) stand = lip;
    float walkHeading = MathF.Atan2(-onx, onz) * 180f / MathF.PI;
    Console.WriteLine(FormattableString.Invariant($"{args[1]} M{args[2]} ({walkMouth.Kind}, box {walkMouth.BoxIndex}) at {mouthAt}; stand {stand} heading {walkHeading:F0}"));
    Console.WriteLine(walkMouth);
    // The walked ground straight out from the mouth, a metre a sample.
    Console.WriteLine("ground out: " + string.Join(' ', Enumerable.Range(-6, 27).Select(d => FormattableString.Invariant(
        $"{d}:{walkRecipe.ContinuousHeightAt((long)Math.Floor(walkMouth.WorldX + (onx * d)), (long)Math.Floor(walkMouth.WorldZ + (onz * d))):F1}"))));
    using ControllerWalk mouthWalker = new();
    Console.WriteLine(mouthWalker.Walk(walkRecipe, [(walkBox, walkCave)], stand, walkHeading, inside, 2.5f, 30f));
    return 0;
}

if (command == "system-walk" || command == "resurgence-shafts")
{
    // A planned system walked by the gravity walker across its boxes, as craft.cave.plan way walks it (#11417): system-walk
    // <systemId> [--boxes 0,1]; or every resurgence box with a shaft, with its shaft's other box: resurgence-shafts [--every N] [--limit N].
    if (command == "system-walk" && args.Length < 2) throw new ArgumentException("system-walk needs <systemId>, e.g. system-walk ug:fine:10:-6:5");
    JsonObject swConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration swConfiguration = new(swConfig["seed"]!.GetValue<ulong>(), swConfig["size"]!.GetValue<int>());
    WorldMap swMap = WorldMapGenerator.Generate(swConfiguration);
    MapRegions.For(swMap).Capacity = RegionTilesKept;
    TerrainRecipe swRecipe = swConfiguration.CreateRecipe(EngineTerrainDraws.Shared, swMap);
    if (command == "resurgence-shafts")
    {
        int swEvery = int.Parse(options.GetValueOrDefault("every", "1"), CultureInfo.InvariantCulture);
        int swLimit = int.Parse(options.GetValueOrDefault("limit", int.MaxValue.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
        return SystemWalk.Census(swMap, swRecipe.Underground, swEvery, swLimit, output, Console.WriteLine, options.TryGetValue("only", out string? swOnly) ? swOnly.Split(',') : null);
    }

    int[]? swBoxes = options.TryGetValue("boxes", out string? swList) ? [.. swList.Split(',').Select(t => int.Parse(t, CultureInfo.InvariantCulture))] : null;
    return SystemWalk.Run(swRecipe.Underground, args[1], swBoxes, Console.WriteLine);
}

if (command == "system")
{
    if (args.Length < 3) throw new ArgumentException("system needs <level> <systemId>, e.g. system medium ug:medium:0:0:0");
    return SystemCommand(args[1], args[2]);
}

if (command == "pinch")
{
    // Diagnostic: where a cave's route goes out of reach, stage by stage (see Pinch).
    string id = args.Length > 1 ? args[1] : throw new ArgumentException("pinch needs a mouth's id, poi:CX:CZ");
    (ulong pinchSeed, CaveSetting pinchSetting, KarstCave.Settings pinchSettings, CavePlacement pinchPlacement) = Locate(id);
    Pinch.Run(id, pinchSeed, pinchSetting, pinchSettings, pinchPlacement, options.ContainsKey("summary"), Console.WriteLine);
    return 0;
}

if (command == "shared-mouth-cell")
{
    // Candidates for the check's shared-mouth cell after a regeneration: shared-mouth-cell [X Z REACH] in world metres.
    double[] near = [.. args.Skip(1).TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal)).Select(a => double.Parse(a, CultureInfo.InvariantCulture))];
    return UndergroundExport.FindSharedMouthCells(near.Length > 0 ? near[0] : 0, near.Length > 1 ? near[1] : 0, near.Length > 2 ? near[2] : 40_000, Console.WriteLine);
}

if (command == "stamps")
{
    JsonObject report = new()
    {
        ["stamps"] = LayerStamps(),
        ["inputCounts"] = new JsonObject
        {
            ["geography"] = GoldenSeedSource.GeographyInputs.Length,
            ["macroDrainage"] = GoldenSeedSource.MacroDrainageInputs.Length,
            ["tile"] = GoldenSeedSource.TileInputs.Length,
            ["towns"] = GoldenSeedSource.TownsInputs.Length,
            ["underground"] = GoldenSeedSource.UndergroundInputs.Length,
            ["cave"] = GoldenSeedSource.CaveInputs.Length,
            ["relief"] = GoldenSeedSource.ReliefInputs.Length,
            ["compiledProduct"] = GoldenSeedSource.AllCompiledProductInputs.Length,
        },
    };
    Console.WriteLine(report.ToJsonString(indented));
    return 0;
}

if (command == "check")
{
    // The cave view's reach on synthetic caves (#11125 R11125-2): two round chambers joined by a throat, which a body passes
    // only when the throat is wider than a crawl. Run by scripts/check-product.sh --managed.
    // And the golden seed's caves each generator fault left mostly out of reach (#11170), plus region prefetch failure recovery (#11184 R11184-1).
    TerrainConfiguration checkConfig = new(19, MapScale.DefaultContinentalSize);
    WorldMap checkMap = WorldMapGenerator.Generate(checkConfig);
    MapRegions.For(checkMap).Capacity = 64;
    TerrainRecipe checkRecipe = checkConfig.CreateRecipe(EngineTerrainDraws.Shared, checkMap);
    bool stamps = CheckLayerStamps(Console.WriteLine);
    bool throats = CaveView.CheckThroats(Console.WriteLine);
    bool prefetch = CheckPrefetchRecovery(Console.WriteLine);
    bool underground = UndergroundExport.CheckPlan(Console.WriteLine, checkMap);
    bool seams = SystemView.CheckSeamMetrics(Console.WriteLine);
    bool sharedMouths = UndergroundExport.CheckSharedMouthCell(Console.WriteLine, checkRecipe);
    bool relief = ReliefExport.CheckEncoding(Console.WriteLine);
    // Every sink the drainage keeps leads into a cave (#11330 R11330-1).
    bool sinks = SinkChecks.Check(Console.WriteLine, checkRecipe);
    // The caves' drawn beds are the world's strata (#11332 R11332-1).
    bool beds = CoverCensus.CheckBeds(repo, Console.WriteLine);
    // The karst's pits and the caves' shafts share one wall, and dolines are closed (#11331).
    bool karst = KarstSurfaceCensus.Check(Console.WriteLine);
    return Pinch.CheckRegressions(Console.WriteLine) && stamps && throats && prefetch && underground && seams && sharedMouths && relief && sinks && beds && karst ? 0 : 1;
}

if (command == "column")
{
    // What each layer of the generator says at a point: the continent map, the region tiles' blend, the walking column.
    double columnX = double.Parse(args[1], CultureInfo.InvariantCulture), columnZ = double.Parse(args[2], CultureInfo.InvariantCulture);
    JsonObject columnConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration columnConfiguration = new(columnConfig["seed"]!.GetValue<ulong>(), columnConfig["size"]!.GetValue<int>());
    WorldMap columnMap = WorldMapGenerator.Generate(columnConfiguration);
    TerrainRecipe columnRecipe = columnConfiguration.CreateRecipe(EngineTerrainDraws.Shared, columnMap);
    Console.WriteLine($"map sample {columnMap.Sample(columnX, columnZ)}");
    Console.WriteLine($"map broad {columnMap.Broad(columnX, columnZ)}");
    if (columnRecipe.Regions is MapRegions regions)
    {
        (int tx, int tz) = MapRegions.TileAt(columnX, columnZ);
        Console.WriteLine($"region tile ({tx},{tz}) blended {regions.Blended(columnX, columnZ)}");
        Console.WriteLine($"region tile own broad {regions.Tile((tx, tz)).Map.Broad(columnX - (tx * MapRegions.TileSpacing), columnZ - (tz * MapRegions.TileSpacing))}");
    }

    Console.WriteLine($"geography {columnRecipe.Geography(columnX, columnZ)}");
    Console.WriteLine($"column {columnRecipe.ColumnAt((long)Math.Floor(columnX), (long)Math.Floor(columnZ))}");
    return 0;
}

if (command == "arrival")
{
    // A far arrival's ground made ready offline (#11489), as TerrainWorld.ArrivalReady asks for it each update: the region tiles
    // about the point, the underground plan there and the chunk columns' bands, polled once a second until all are ready, with
    // the region tiles built (and built again) meanwhile. --from X Z keeps the tiles about a departure point in use too, as the
    // resident world and the horizon there do while the arrival waits.
    double arriveX = double.Parse(args[1], CultureInfo.InvariantCulture), arriveZ = double.Parse(args[2], CultureInfo.InvariantCulture);
    double[] from = options.TryGetValue("from", out string? fromText) ? [.. fromText.Split(',').Select(v => double.Parse(v, CultureInfo.InvariantCulture))] : [];
    int limitSeconds = int.Parse(options.GetValueOrDefault("limit", "1800"), CultureInfo.InvariantCulture);
    JsonObject arrivalConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration arrivalConfiguration = new(arrivalConfig["seed"]!.GetValue<ulong>(), arrivalConfig["size"]!.GetValue<int>());
    Stopwatch arrivalClock = Stopwatch.StartNew();
    WorldMap arrivalMap = WorldMapGenerator.Generate(arrivalConfiguration);
    TerrainRecipe arrivalRecipe = arrivalConfiguration.CreateRecipe(EngineTerrainDraws.Shared, arrivalMap);
    MapRegions.PrepareArrival(arrivalMap);
    MapRegions arrivalRegions = arrivalRecipe.Regions ?? throw new InvalidOperationException("not a continent");
    Console.WriteLine(FormattableString.Invariant($"world made in {arrivalClock.Elapsed.TotalSeconds:F1} s; {arrivalRegions.Readout()}"));
    const double ArrivalReach = TerrainConstants.ArrivalReachMetres;
    // The residency's retained radius and its warm rings (TerrainResidencyPolicy.WarmRings, not built into this tool).
    const int WarmRings = 2;
    const int BandRings = TerrainConstants.RetainedChunkRadius + WarmRings;
    long arriveChunkX = (long)Math.Floor(arriveX / TerrainConstants.ChunkEdgeLength), arriveChunkZ = (long)Math.Floor(arriveZ / TerrainConstants.ChunkEdgeLength);
    arrivalClock.Restart();
    string readyAt = "";
    while (arrivalClock.Elapsed.TotalSeconds < limitSeconds)
    {
        if (from.Length == 2) foreach ((int X, int Z) tile in MapRegions.TilesNear(from[0], from[1], MapRegions.PrefetchRadius)) _ = arrivalRegions.Tile(tile);
        bool regionsReady = arrivalRegions.ReadyNear(arriveX, arriveZ, ArrivalReach);
        if (!regionsReady) arrivalRegions.Prefetch(arriveX, arriveZ, MapRegions.PrefetchRadius);
        bool plannedReady = arrivalRecipe.Underground.PreparedNear(arriveX, arriveZ, ArrivalReach);
        if (!plannedReady) arrivalRecipe.Underground.PrepareNear(arriveX, arriveZ, ArrivalReach);
        bool bandsReady = regionsReady && plannedReady && arrivalRecipe.BandsKnownNear(arriveChunkX, arriveChunkZ, BandRings);
        if (regionsReady && plannedReady && !bandsReady) arrivalRecipe.PrepareBandsNear(arriveChunkX, arriveChunkZ, BandRings);
        string state = $"regions={regionsReady} planned={plannedReady} bands={bandsReady}";
        if (state != readyAt || (int)arrivalClock.Elapsed.TotalSeconds % 30 == 0)
            Console.WriteLine(FormattableString.Invariant($"{arrivalClock.Elapsed.TotalSeconds,7:F1} s {state} {arrivalRegions.Readout()}"));
        readyAt = state;
        if (bandsReady) break;
        Thread.Sleep(1000);
    }

    Console.WriteLine(FormattableString.Invariant($"{(readyAt.EndsWith("bands=True", StringComparison.Ordinal) ? "ready" : "NOT ready")} after {arrivalClock.Elapsed.TotalSeconds:F1} s"));
    // Then the content predicate over the chunks the residency's first plan there asks for (TerrainWorld.ArrivalContentKnown),
    // which the update works out a budget's worth at a time while the arrival waits: timed whole here.
    arrivalClock.Restart();
    int builtBefore = arrivalRegions.Built, chunksRead = 0, withContent = 0;
    long lowest = (long)Math.Floor(arrivalRecipe.MinimumMaterialY / (double)TerrainConstants.ChunkEdgeLength);
    long highest = (long)Math.Floor(arrivalRecipe.MaximumMaterialY / (double)TerrainConstants.ChunkEdgeLength);
    (long arrivalLow, long arrivalHigh) = arrivalRecipe.ChunkColumnBand(arriveChunkX, arriveChunkZ);
    const int RetainedRadius = TerrainConstants.RetainedChunkRadius;
    for (long cx = arriveChunkX - RetainedRadius; cx <= arriveChunkX + RetainedRadius; cx++)
    for (long cz = arriveChunkZ - RetainedRadius; cz <= arriveChunkZ + RetainedRadius; cz++)
    {
        (long bandLow, long bandHigh) = arrivalRecipe.ChunkColumnBand(cx, cz);
        long lower = Math.Max(lowest, Math.Min(bandLow, arrivalLow - TerrainConstants.PlayerStoreyChunks - 1));
        long upper = Math.Min(highest, Math.Max(bandHigh, arrivalHigh + TerrainConstants.PlayerStoreyChunks + 1));
        for (long cy = lower; cy <= upper; cy++)
        {
            chunksRead++;
            if (arrivalRecipe.ChunkHasContent(new TerrainChunkAddress(cx, cy, cz))) withContent++;
        }
    }

    Console.WriteLine(FormattableString.Invariant($"content of {chunksRead} chunks ({withContent} with content) in {arrivalClock.Elapsed.TotalSeconds:F1} s, {arrivalRegions.Built - builtBefore} region tiles built meanwhile; {arrivalRegions.Readout()}"));
    Console.WriteLine($"tiles built more than once: {string.Join(", ", arrivalRegions.Rebuilt().Select(r => $"({r.Tile.X},{r.Tile.Z})x{r.Builds}"))}");
    return 0;
}

if (command == "tile")
{
    // One region tile or several, for a look at them alone: each page on its own line of stdout, each stage's time on stderr
    // (the first tile's places include making the recipe; later ones share it, as an export's do).
    List<(int X, int Z)> wantedTiles = [];
    for (int k = 1; k + 1 < args.Length && !args[k].StartsWith("--", StringComparison.Ordinal); k += 2)
        wantedTiles.Add((int.Parse(args[k], CultureInfo.InvariantCulture), int.Parse(args[k + 1], CultureInfo.InvariantCulture)));
    JsonObject tileConfig = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration tileConfiguration = new(tileConfig["seed"]!.GetValue<ulong>(), tileConfig["size"]!.GetValue<int>());
    WorldMap tileMap = WorldMapGenerator.Generate(tileConfiguration);
    int tileWorkers = int.Parse(options.GetValueOrDefault("workers", Math.Max(1, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
    // --regions N keeps N region tiles built instead (the game keeps MapRegions.CacheLimit), to time a stage as the game pays it.
    if (tileMap.Scale.Continental)
    {
        MapRegions tileRegions = MapRegions.For(tileMap);
        tileRegions.Capacity = int.Parse(options.GetValueOrDefault("regions", RegionTilesKept.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
    }

    WorldExport tileExport = new(tileMap, () => [], EngineTerrainDraws.Shared);
    foreach ((int tileX, int tileZ) in wantedTiles)
    {
        Console.WriteLine(tileExport.Tile(tileX, tileZ, tileWorkers,
            (name, seconds) => Console.Error.WriteLine(FormattableString.Invariant($"tile {tileX} {tileZ} {name} {seconds:F2} s"))));
    }

    return 0;
}

if (command != "export")
{
    Console.Error.WriteLine("usage: export [--config FILE] [--out DIR] [--cache DIR] [--workers N] [--limit N] | influences [--pixels N] [--design FILE [--name NAME]] [--quick] | cave poi:CX:CZ | pinch poi:CX:CZ [--summary] | tile X Z [X Z ...] [--workers N] [--regions N] | canyon-census [--out DIR] | check");
    return 2;
}

JsonObject config = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
ulong seed = config["seed"]!.GetValue<ulong>();
int size = config["size"]!.GetValue<int>();
int pixels = config["pixels"]?.GetValue<int>() ?? 1024;
int workers = int.Parse(options.GetValueOrDefault("workers", Math.Max(1, Environment.ProcessorCount - 2).ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
int limit = int.Parse(options.GetValueOrDefault("limit", int.MaxValue.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
string pair = EnginePair(repo);

{
    Stopwatch total = Stopwatch.StartNew(), clock = Stopwatch.StartNew();
    Dictionary<string, double> timings = [];
    Dictionary<string, double> stageSeconds = [];
    double Lap(string name)
    {
        double seconds = clock.Elapsed.TotalSeconds;
        timings[name] = Math.Round(seconds, 1);
        clock.Restart();
        return seconds;
    }

    TerrainConfiguration configuration = new(seed, size);
    WorldMap map = WorldMapGenerator.Generate(configuration);
    MapRegions? regions = map.Scale.Continental ? MapRegions.For(map) : null;
    if (regions is not null) regions.Capacity = RegionTilesKept;
    _ = regions?.Drainage;
    Log($"generated seed {seed} at {size} m in {Lap("generate"):F1} s (fingerprint {map.Fingerprint:x16})");

    EngineTerrainDraws draws = EngineTerrainDraws.Shared;
    TerrainRecipe recipe = configuration.CreateRecipe(draws, map);
    // Full terrainFingerprint (including chunk voxels and PoiStructures catalogue) is kept for provenance;
    // the tile cache identity uses a placement-specific runtime draw probe (R12640-3) so voxel-only structure
    // material edits (e.g. PoiStructures vantage lamp) keep the 2-hour crossing cache warm while any KeyedRng
    // or placement change still busts it.
    ulong terrainFingerprint = TerrainGenerationFingerprint.Compute(configuration.CreateRecipe(draws, map), TerrainGenerationFingerprint.Startup);
    ulong placementDraws = PlacementDrawFingerprint(recipe, draws);
    string identity = Hash($"{seed}|{size}|{map.Fingerprint:x16}|{placementDraws:x16}|{GoldenSeedSource.TileStamp:x16}");
    string tileCache = Path.Combine(cacheRoot, identity, "tiles");
    Directory.CreateDirectory(tileCache);
    // What made the cache: the generator version decides whether an earlier identity's tiles can be carried.
    File.WriteAllText(Path.Combine(cacheRoot, identity, "identity.json"), new JsonObject
    {
        ["generatorVersion"] = configuration.GeneratorVersion, ["map"] = map.Fingerprint.ToString("x16", CultureInfo.InvariantCulture),
        ["terrain"] = terrainFingerprint.ToString("x16", CultureInfo.InvariantCulture),
        ["placementDraws"] = placementDraws.ToString("x16", CultureInfo.InvariantCulture),
        ["sources"] = GoldenSeedSource.TileStamp.ToString("x16", CultureInfo.InvariantCulture),
        ["stamps"] = LayerStamps(), ["enginePair"] = pair,
    }.ToJsonString());
    Log($"generator identity {identity} (placementDraws {placementDraws:x16}, terrain {terrainFingerprint:x16}, tileStamp {GoldenSeedSource.TileStamp:x16}, geoStamp {GoldenSeedSource.GeographyStamp:x16}, pair {pair})");

    // The towns as the game seats them: on the recipe's continuous ground (Towns.cs, TownGroundAt).
    TownContent townContent = TownContent.Read(TownContentFiles(repo));
    ExportedTown[] towns = [.. Settlements.For(map)
        .Select(settlement => TownSite.For(settlement, townContent, (x, z) => recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)) + TerrainConstants.GroundTopFace,
            (x, z) => recipe.WaterSurfaceAt((long)Math.Floor(x), (long)Math.Floor(z)) - recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z))))
        .OfType<TownSite>().Select(site => TownExport.From(site, (_, service) => townContent.Services[service].Role))];
    WorldExport export = new(map, () => towns, draws, recipe);

    string work = output + ".partial";
    if (Directory.Exists(work)) Directory.Delete(work, true);
    Directory.CreateDirectory(Path.Combine(work, "continent"));
    Directory.CreateDirectory(Path.Combine(work, "windows"));
    Directory.CreateDirectory(Path.Combine(work, "tiles"));
    JsonObject header = JsonNode.Parse(export.Header())!.AsObject();
    JsonObject places = JsonNode.Parse(export.Places())!.AsObject();
    File.WriteAllText(Path.Combine(work, "places.json"), places.ToJsonString());

    bool force = options.ContainsKey("force");
    // Layer-scoped geography cache (#12640 R12640-1): continent rasters + map-rivers keyed on Layers 1-2 only.
    string geoKey = Hash($"geo|{seed}|{size}|{pixels}|{map.Fingerprint:x16}|{GoldenSeedSource.GeographyStamp:x16}");
    string geoCache = Path.Combine(cacheRoot, "geography", geoKey);
    string[] geoFiles = [.. rasterLayers.Select((name, k) => Path.Combine("continent", $"{name}.{rasterKinds[k]}")), "map-rivers.json"];
    bool geographyCached = !force && LayerCache.IsComplete(geoCache, geoFiles);
    if (geographyCached)
    {
        LayerCache.CopyFiles(geoCache, work, geoFiles);
        Log($"geography layer: cached ({geoKey}, {geoFiles.Length} files reused)");
        Lap("raster");
    }
    else
    {
        MemoryStream[] layers = [.. rasterLayers.Select(_ => new MemoryStream())];
        for (int first = 0; first < pixels; first += RasterRows)
        {
            using JsonDocument page = JsonDocument.Parse(export.Raster(pixels, first, Math.Min(RasterRows, pixels - first)));
            for (int k = 0; k < rasterLayers.Length; k++) layers[k].Write(page.RootElement.GetProperty(rasterLayers[k]).GetBytesFromBase64());
        }

        for (int k = 0; k < rasterLayers.Length; k++) File.WriteAllBytes(Path.Combine(work, "continent", $"{rasterLayers[k]}.{rasterKinds[k]}"), layers[k].ToArray());
        File.WriteAllText(Path.Combine(work, "map-rivers.json"), Paged(export.MapRivers));
        LayerCache.CommitFiles(work, geoCache, geoFiles);
        Log($"geography layer: built ({geoKey}, {geoFiles.Length} files)");
        Lap("raster");
    }

    // Layer-scoped macro drainage / settlement field / farmland cache (#12640 R12640-1): keyed on GeographyStamp + walked drainage hooks.
    string macroKey = Hash($"macro|{seed}|{size}|{pixels}|{map.Fingerprint:x16}|{GoldenSeedSource.MacroDrainageStamp:x16}");
    string macroCache = Path.Combine(cacheRoot, "macro", macroKey);
    List<string> expectedMacroFiles = ["canyons.json", "drainage.json"];
    if (map.Scale.Continental)
    {
        expectedMacroFiles.Add("drainage-shape.bin");
        if (ContinentDesign.For(size) is not null) expectedMacroFiles.Add(Path.Combine("continent", "settled.f32"));
    }

    bool expectFarmland = map.Scale.Continental && ContinentDesign.For(size)?.Settlements is not null;
    if (expectFarmland)
    {
        expectedMacroFiles.Add(Path.Combine("continent", "farmland.u8"));
        expectedMacroFiles.Add("farmland.json");
    }

    bool macroCached = !force && LayerCache.IsComplete(macroCache, expectedMacroFiles);
    Farmland? exportFarmland = null;
    if (macroCached)
    {
        LayerCache.CopyFiles(macroCache, work, expectedMacroFiles);
        Log($"macro drainage layer: cached ({macroKey}, {expectedMacroFiles.Count} files reused)");
        Lap("rivers");
    }
    else
    {
        List<string> writtenMacro = ["canyons.json", "drainage.json"];
        // The settlement field (#11425) for a village, at each pixel's nearest lattice node, for the atlas's settled land base layer.
        if (map.Scale.Continental && SettlementField.For(map, ContinentDesign.For(size), MapRegions.For(map).Drainage) is SettlementField settledField)
        {
            float[] settled = new float[pixels * pixels];
            MapGrid lattice = MapRegions.For(map).Drainage.Grid;
            double pixel = map.Radius * 2 / pixels;
            Parallel.For(0, pixels, row =>
            {
                for (int column = 0; column < pixels; column++)
                    settled[(row * pixels) + column] = (float)settledField.At(lattice.Nearest(-map.Radius + ((column + 0.5) * pixel), -map.Radius + ((row + 0.5) * pixel)), SettlementKind.Village);
            });
            File.WriteAllBytes(Path.Combine(work, "continent", "settled.f32"), System.Runtime.InteropServices.MemoryMarshal.AsBytes(settled.AsSpan()).ToArray());
            writtenMacro.Add(Path.Combine("continent", "settled.f32"));
            Lap("settlement field");
        }

        // The farmland (#11428): each pixel's band and the hinterlands, for the atlas's farmland overlay.
        exportFarmland = Farmland.For(map);
        if (exportFarmland is not null)
        {
            FarmlandExport.Write(map, exportFarmland, work, pixels);
            writtenMacro.Add(Path.Combine("continent", "farmland.u8"));
            writtenMacro.Add("farmland.json");
            Lap("farmland");
        }

        File.WriteAllText(Path.Combine(work, "canyons.json"), Paged(export.Canyons));
        File.WriteAllText(Path.Combine(work, "drainage.json"), Paged(export.Drainage));
        if (map.Scale.Continental)
        {
            MapRegions.For(map).Drainage.WriteShape(Path.Combine(work, "drainage-shape.bin"));
            writtenMacro.Add("drainage-shape.bin");
        }

        LayerCache.CommitFiles(work, macroCache, writtenMacro);
        Log($"macro drainage layer: built ({macroKey}, {writtenMacro.Count} files)");
        Lap("rivers");
    }

    // Every region tile over the world, row by row; a tile with no ground above the sea has no places.
    long radius = size / 2;
    (int lowX, int lowZ) = MapRegions.TileAt(-radius, -radius);
    (int highX, int highZ) = MapRegions.TileAt(radius, radius);
    JsonArray index = [];
    JsonArray caves = [];
    int built = 0, reused = 0, sea = 0, failed = 0, carried = 0;
    string? carryFrom = options.GetValueOrDefault("carry-from");
    if (carryFrom is not null)
    {
        // A version bump redraws every keyed draw (TerrainGeneratorContract.MixVersion): every place, cave and crossing moves,
        // so no tile of another version can be carried, however dry.
        string earlierIdentity = Path.Combine(cacheRoot, carryFrom, "identity.json");
        uint? earlierVersion = File.Exists(earlierIdentity) ? JsonNode.Parse(File.ReadAllText(earlierIdentity))!["generatorVersion"]!.GetValue<uint>() : null;
        if (earlierVersion != configuration.GeneratorVersion)
        {
            Log($"--carry-from {carryFrom}: its generator version is {earlierVersion?.ToString(CultureInfo.InvariantCulture) ?? "unrecorded"}, this one {configuration.GeneratorVersion}; a version bump redraws every place, so nothing is carried");
            carryFrom = null;
        }
    }

    int verifyEvery = int.Parse(options.GetValueOrDefault("verify-every", "25"), CultureInfo.InvariantCulture);
    List<(int X, int Z, string Json)> carriedTiles = [];
    Stopwatch tiling = Stopwatch.StartNew();
    for (int tz = lowZ; tz <= highZ; tz++)
    {
        // Prefetch the cold region tiles needed for this row in parallel across a bounded worker group (#11184),
        // keeping RegionTilesKept warm so Tile() does not stall building neighbour region tiles one at a time.
        if (regions is not null && built < limit)
        {
            HashSet<(int X, int Z)> needed = [];
            int projected = built;
            for (int tx = lowX; tx <= highX && projected < limit; tx++)
            {
                if (AllSea(map, tx, tz, radius)) continue;
                string tileName = $"{tx}_{tz}";
                if (!force && File.Exists(Path.Combine(tileCache, tileName + ".json.gz"))) continue;
                if (!force && carryFrom is not null && File.Exists(Path.Combine(cacheRoot, carryFrom, "tiles", tileName + ".json.gz")) && Dry(map, tx, tz)) continue;
                projected++;
                for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    (int X, int Z) key = (tx + dx, tz + dz);
                    if (!regions.IsReady(key)) needed.Add(key);
                }
            }

            if (needed.Count > 0)
            {
                Stopwatch warmClock = Stopwatch.StartNew();
                int regionWorkers = Math.Clamp(workers, 1, 12);
                PrefetchRegionTiles(needed, key => _ = regions.Tile(key), regionWorkers);
                stageSeconds["regions"] = stageSeconds.GetValueOrDefault("regions") + warmClock.Elapsed.TotalSeconds;
            }
        }

        // Build all uncached non-sea tiles in this row in parallel so per-tile serial phases (UndergroundPlanner.Network,
        // JSON serialization, gzip) scale across all workers instead of stalling 17 cores on one tile at a time.
        List<int> toBuild = [];
        for (int tx = lowX; tx <= highX && built + toBuild.Count < limit; tx++)
        {
            if (AllSea(map, tx, tz, radius)) continue;
            string tileName = $"{tx}_{tz}";
            if (!force && File.Exists(Path.Combine(tileCache, tileName + ".json.gz"))) continue;
            if (!force && carryFrom is not null && File.Exists(Path.Combine(cacheRoot, carryFrom, "tiles", tileName + ".json.gz")) && Dry(map, tx, tz)) continue;
            toBuild.Add(tx);
        }

        System.Collections.Concurrent.ConcurrentDictionary<int, (string? Json, string? Error, double Elapsed)> builtRow = new();
        if (toBuild.Count > 0)
        {
            Stopwatch rowClock = Stopwatch.StartNew();
            int rowConcurrency = Math.Min(workers, toBuild.Count);
            int tileWorkers = Math.Max(1, workers / rowConcurrency);
            Parallel.ForEach(toBuild, new ParallelOptions { MaxDegreeOfParallelism = rowConcurrency }, tx =>
            {
                Stopwatch oneBuild = Stopwatch.StartNew();
                string cachedPath = Path.Combine(tileCache, $"{tx}_{tz}.json.gz");
                try
                {
                    string tileJson = export.Tile(tx, tz, tileWorkers);
                    WriteGzip(cachedPath, tileJson);
                    builtRow[tx] = (tileJson, null, oneBuild.Elapsed.TotalSeconds);
                }
                catch (Exception failure) when (failure is not OutOfMemoryException)
                {
                    builtRow[tx] = (null, failure.Message, oneBuild.Elapsed.TotalSeconds);
                }
            });
            stageSeconds["build"] = stageSeconds.GetValueOrDefault("build") + rowClock.Elapsed.TotalSeconds;
        }

        for (int tx = lowX; tx <= highX; tx++)
        {
            string name = $"{tx}_{tz}";
            if (AllSea(map, tx, tz, radius))
            {
                sea++;
                index.Add(new JsonObject { ["tile"] = new JsonArray(tx, tz), ["sea"] = true });
                continue;
            }

            string cached = Path.Combine(tileCache, name + ".json.gz");
            Stopwatch one = Stopwatch.StartNew();
            double tileSeconds = 0;
            string json;
            string? earlier = carryFrom is null ? null : Path.Combine(cacheRoot, carryFrom, "tiles", name + ".json.gz");
            // Where this tile's page is copied from into the export: the cache, or for a carried tile the earlier cache.
            string source = cached;
            if (builtRow.TryGetValue(tx, out (string? Json, string? Error, double Elapsed) fresh))
            {
                if (fresh.Error is not null)
                {
                    // A tile the generator cannot make is a finding, not the end of the export: the atlas marks it.
                    failed++;
                    index.Add(new JsonObject { ["tile"] = new JsonArray(tx, tz), ["failed"] = fresh.Error });
                    Log($"tile {name} FAILED: {fresh.Error}");
                    continue;
                }

                json = fresh.Json!;
                tileSeconds = fresh.Elapsed;
                built++;
            }
            else if (File.Exists(cached))
            {
                json = ReadGzip(cached);
                reused++;
            }
            else if (earlier is not null && File.Exists(earlier) && Dry(map, tx, tz))
            {
                // A change that reaches only ground near the water leaves a dry tile as it was (checked below). It enters this
                // identity's cache only once the check holds (R11148-1): a carry that fails leaves the cache as it found it, so a
                // retry makes the tile afresh rather than reusing it.
                json = ReadGzip(earlier);
                source = earlier;
                carried++;
                carriedTiles.Add((tx, tz, json));
            }
            else
            {
                continue;
            }

            File.Copy(source, Path.Combine(work, "tiles", name + ".json.gz"));
            JsonObject tile = JsonNode.Parse(json)!.AsObject();
            JsonObject kinds = [];
            foreach (JsonNode? place in tile["places"]!.AsArray())
            {
                string kind = ((PoiKind)place![2]!.GetValue<long>()).ToString();
                kinds[kind] = (kinds[kind]?.GetValue<int>() ?? 0) + 1;
            }

            foreach (JsonNode? cave in tile["caves"]!.AsArray())
            {
                JsonObject row = cave!.AsObject();
                caves.Add(new JsonObject
                {
                    ["id"] = row["id"]!.GetValue<string>(), ["x"] = row["x"]!.GetValue<long>(), ["z"] = row["z"]!.GetValue<long>(),
                    ["ground"] = row["ground"]!.GetValue<long>(), ["system"] = row["system"]!.GetValue<string>(), ["box"] = row["boxIndex"]!.GetValue<int>(),
                    ["seed"] = row["seed"]!.GetValue<string>(), ["setting"] = row["setting"]!.DeepClone(), ["tile"] = new JsonArray(tx, tz),
                });
            }

            index.Add(new JsonObject
            {
                ["tile"] = new JsonArray(tx, tz), ["places"] = kinds, ["caves"] = tile["caves"]!.AsArray().Count, ["crossings"] = tile["crossings"]!.AsArray().Count,
            });
            Log(FormattableString.Invariant($"tile {name}: {tile["places"]!.AsArray().Count} places, {tile["caves"]!.AsArray().Count} caves, {tile["crossings"]!.AsArray().Count} crossings in {(tileSeconds > 0 ? tileSeconds : one.Elapsed.TotalSeconds):F1} s ({built} built, {reused} cached, {carried} carried, {tiling.Elapsed.TotalMinutes:F1} min)"));
        }
    }

    // The carried tiles were made by the earlier generator: a spread of them is made again by this one and must match.
    int verified = 0;
    for (int k = 0; k < carriedTiles.Count; k += Math.Max(1, verifyEvery))
    {
        (int vx, int vz, string earlierJson) = carriedTiles[k];
        if (export.Tile(vx, vz, workers) != earlierJson)
        {
            Log($"tile {vx}_{vz} carried from {carryFrom} differs when made again: the change reaches dry ground, so carrying is wrong; nothing carried entered the cache or the export; rerun without --carry-from");
            Directory.Delete(work, true);
            return 1;
        }

        verified++;
        Log($"carried tile {vx}_{vz} made again: identical ({verified} verified)");
    }

    // The check held: the carried tiles join this identity's cache.
    foreach ((int cx2, int cz2, string carriedJson) in carriedTiles)
    {
        WriteGzip(Path.Combine(tileCache, $"{cx2}_{cz2}.json.gz"), carriedJson);
    }

    File.WriteAllText(Path.Combine(work, "tiles", "index.json"), index.ToJsonString());
    File.WriteAllText(Path.Combine(work, "caves.json"), new JsonObject { ["caves"] = caves }.ToJsonString());
    Lap("tiles");
    // Where the tiles built went (#11126): wall seconds per stage, summed over the tiles made (not those cached or carried).
    foreach ((string name, double seconds) in stageSeconds) timings["tiles." + name] = Math.Round(seconds, 1);
    Log($"tile stages over {built} tiles built: " + string.Join(", ", stageSeconds.Select(s => FormattableString.Invariant($"{s.Key} {s.Value / 60:F1} min"))));

    // The walking-detail windows about each town: the walking ground's height and biome.
    JsonObject spec = config["windows"]?.AsObject() ?? [];
    long half = spec["half"]?.GetValue<long>() ?? 4096, step = spec["step"]?.GetValue<long>() ?? 16;
    List<(string Name, double X, double Z, string? Town)> wanted = spec["towns"]?.GetValue<bool>() ?? true
        ? [.. towns.Select(town => (town.Name, town.X, town.Z, (string?)town.Key))] : [];
    foreach (JsonNode? extra in spec["extra"]?.AsArray() ?? [])
        wanted.Add((extra!["name"]!.GetValue<string>(), extra["x"]!.GetValue<double>(), extra["z"]!.GetValue<double>(), null));
    JsonArray windows = [];
    int windowsBuilt = 0, windowsCached = 0;
    string windowCacheRoot = Path.Combine(cacheRoot, identity, "windows");
    foreach ((string windowName, double x, double z, string? town) in wanted)
    {
        string id = Slug(windowName);
        long rx = (long)Math.Round(x), rz = (long)Math.Round(z);
        string windowKey = Hash($"win|{identity}|{GoldenSeedSource.GeographyStamp:x16}|{GoldenSeedSource.MacroDrainageStamp:x16}|{id}|{windowName}|{town ?? ""}|{rx}|{rz}|{half}|{step}|{expectFarmland}");
        string cachedWindow = Path.Combine(windowCacheRoot, windowKey);
        List<string> expectedWinFiles = [Path.Combine("windows", id + ".height.i16"), Path.Combine("windows", id + ".biome.u8"), Path.Combine("windows", id + ".json")];
        if (expectFarmland) expectedWinFiles.Add(Path.Combine("windows", id + ".farmland.u8"));
        string summaryPath = Path.Combine(cachedWindow, "summary.json");
        if (!force && File.Exists(summaryPath) && LayerCache.IsComplete(cachedWindow, expectedWinFiles))
        {
            LayerCache.CopyFiles(cachedWindow, work, expectedWinFiles);
            windows.Add(JsonNode.Parse(File.ReadAllText(summaryPath))!);
            windowsCached++;
            continue;
        }

        JsonObject detail = JsonNode.Parse(export.Window(rx, rz, half, step))!.AsObject();
        File.WriteAllBytes(Path.Combine(work, "windows", id + ".height.i16"), Convert.FromBase64String(detail["height"]!.GetValue<string>()));
        File.WriteAllBytes(Path.Combine(work, "windows", id + ".biome.u8"), Convert.FromBase64String(detail["biome"]!.GetValue<string>()));
        exportFarmland ??= Farmland.For(map);
        List<string> writtenWinFiles = [Path.Combine("windows", id + ".height.i16"), Path.Combine("windows", id + ".biome.u8"), Path.Combine("windows", id + ".json")];
        if (exportFarmland is not null)
        {
            FarmlandExport.WriteWindow(exportFarmland, work, id, Math.Round(x), Math.Round(z), half, step);
            writtenWinFiles.Add(Path.Combine("windows", id + ".farmland.u8"));
        }

        detail.Remove("height");
        detail.Remove("biome");
        detail["id"] = id;
        detail["name"] = windowName;
        detail["town"] = town;
        File.WriteAllText(Path.Combine(work, "windows", id + ".json"), detail.ToJsonString());
        JsonObject summary = new()
        {
            ["id"] = id, ["name"] = windowName, ["town"] = town, ["x"] = detail["x"]!.DeepClone(), ["z"] = detail["z"]!.DeepClone(),
            ["half"] = half, ["step"] = step, ["side"] = detail["side"]!.DeepClone(), ["places"] = detail["places"]!.AsArray().Count,
            ["crossings"] = detail["crossings"]!.AsArray().Count, ["caves"] = detail["places"]!.AsArray().Count(p => p!["cave"] is not null),
        };
        windows.Add(summary);
        LayerCache.CommitFiles(work, cachedWindow, writtenWinFiles);
        File.WriteAllText(summaryPath, summary.ToJsonString());
        windowsBuilt++;
    }

    Log($"windows: {windowsBuilt} built, {windowsCached} cached");
    Lap("windows");
    JsonObject manifest = new()
    {
        ["format"] = 2,
        ["world"] = header,
        ["config"] = config.DeepClone(),
        ["exportedAt"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture),
        ["source"] = new JsonObject { ["commit"] = Git(repo, "rev-parse HEAD"), ["dirty"] = Git(repo, "status --porcelain -- src content/game").Length > 0, ["enginePair"] = pair },
        ["identity"] = new JsonObject
        {
            ["key"] = identity, ["map"] = map.Fingerprint.ToString("x16", CultureInfo.InvariantCulture),
            ["terrain"] = terrainFingerprint.ToString("x16", CultureInfo.InvariantCulture),
            ["placementDraws"] = placementDraws.ToString("x16", CultureInfo.InvariantCulture),
            ["sources"] = GoldenSeedSource.TileStamp.ToString("x16", CultureInfo.InvariantCulture),
            ["stamps"] = LayerStamps(),
        },
        ["cache"] = new JsonObject
        {
            ["geographyKey"] = geoKey, ["geographyCached"] = geographyCached,
            ["macroKey"] = macroKey, ["macroCached"] = macroCached,
            ["windowsBuilt"] = windowsBuilt, ["windowsCached"] = windowsCached,
        },
        ["continent"] = new JsonObject
        {
            ["pixels"] = pixels, ["metresPerPixel"] = header["radius"]!.GetValue<double>() * 2 / pixels,
            ["layers"] = new JsonObject(rasterLayers.Select((name, k) => KeyValuePair.Create(name, (JsonNode?)rasterKinds[k]))),
            ["origin"] = "north-west corner (-radius, -radius); rows run +Z (south), columns +X (east); little-endian",
        },
        ["tiles"] = new JsonObject
        {
            ["spacing"] = MapRegions.TileSpacing, ["land"] = index.Count - sea, ["sea"] = sea, ["built"] = built, ["cached"] = reused,
            ["failed"] = failed, ["carried"] = carried, ["carriedFrom"] = carryFrom, ["carriedVerified"] = verified,
            ["caves"] = caves.Count, ["complete"] = built + reused + carried + sea == (highX - lowX + 1) * (highZ - lowZ + 1),
        },
        ["windows"] = windows,
        ["timings"] = new JsonObject(timings.Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value))),
    };
    File.WriteAllText(Path.Combine(work, "manifest.json"), manifest.ToJsonString(indented) + "\n");

    string previous = output + ".previous";
    if (Directory.Exists(previous)) Directory.Delete(previous, true);
    if (Directory.Exists(output)) Directory.Move(output, previous);
    Directory.Move(work, output);
    if (Directory.Exists(previous))
    {
        // Preserve companion sub-exports written by other golden-seed commands (towns, towers, influences, relief, underground, censuses).
        foreach (string entry in Directory.EnumerateFileSystemEntries(previous))
        {
            string target = Path.Combine(output, Path.GetFileName(entry));
            if (File.Exists(target) || Directory.Exists(target)) continue;
            if (Directory.Exists(entry)) Directory.Move(entry, target);
            else File.Move(entry, target);
        }

        Directory.Delete(previous, true);
    }
    Log(FormattableString.Invariant($"exported seed {seed} at {size} m to {output} in {total.Elapsed.TotalMinutes:F1} min: {built} tiles built, {reused} cached, {carried} carried ({verified} verified), {sea} sea, {failed} failed, {caves.Count} caves"));
}
return 0;

int CaveCommand(string id)
{
    JsonObject manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "manifest.json")))!.AsObject();
    string identity = manifest["identity"]?["key"]?.GetValue<string>() ?? throw new InvalidOperationException("The export has no generator identity; rerun the export.");
    // A cave view is the generator's cave reduced by this tool: cached under the export identity and CaveStamp (#12640).
    string directory = Path.Combine(cacheRoot, identity, "caves-" + GoldenSeedSource.CaveStamp.ToString("x16", CultureInfo.InvariantCulture));
    Directory.CreateDirectory(directory);
    string file = Path.Combine(directory, id.Replace(':', '_') + ".json.gz");
    if (!File.Exists(file))
    {
        (ulong seed, CaveSetting setting, KarstCave.Settings settings, CavePlacement placement) = Locate(id);
        WriteGzip(file, CaveView.Make(id, seed, setting, settings, placement));
    }

    Console.WriteLine(file);
    return 0;
}

int SystemCommand(string level, string id)
{
    // The system built from the plan as the walking session builds it (#11219): the planner on the walked ground, so the
    // CMS's stitched detail is the game's own; its id names its level, tile and index.
    if (UndergroundPlan.Presets.FirstOrDefault(p => p.Name == level) is not UndergroundCoarseness preset) throw new ArgumentException($"Unknown underground level '{level}'.");
    JsonObject manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "underground", "manifest.json")))!.AsObject();
    string identity = manifest["world"]!["fingerprint"]!.GetValue<string>();
    string directory = Path.Combine(cacheRoot, identity, "systems-" + GoldenSeedSource.CaveStamp.ToString("x16", CultureInfo.InvariantCulture));
    Directory.CreateDirectory(directory);
    // --measure-step S measures the reach finer or coarser than KarstCave's own 0.5 m field (a diagnostic; memory grows with it).
    float measureStep = float.Parse(options.GetValueOrDefault("measure-step", "0.5"), CultureInfo.InvariantCulture);
    string file = Path.Combine(directory, $"{level}__{id.Replace(':', '_')}{(measureStep == 0.5f ? "" : FormattableString.Invariant($"__{measureStep:F2}"))}.json.gz");
    if (!File.Exists(file))
    {
        JsonObject config = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
        TerrainConfiguration configuration = new(config["seed"]!.GetValue<ulong>(), config["size"]!.GetValue<int>());
        WorldMap map = WorldMapGenerator.Generate(configuration);
        TerrainRecipe recipe = configuration.CreateRecipe(EngineTerrainDraws.Shared, map);
        // The game's own level is the game's own plan (its water, its karst, #11330, #11331); another level is a study's planner.
        UndergroundSystem system = level == PlannedUnderground.Level
            ? recipe.Underground.System(id)?.System ?? throw new ArgumentException($"The plan has no system '{id}'.")
            : (new UndergroundPlanner(map, preset, (x, z) => recipe.BaseContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)),
                recipe.Regions is MapRegions regions ? () => regions.Canyons : null) is var planner && planner.Site(id) is UndergroundSite site ? planner.SystemAt(site) : null)
                ?? throw new ArgumentException($"The plan has no system '{id}'.");
        WriteGzip(file, SystemView.Make(system, level, (x, z) => recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)), measureStep));
    }

    Console.WriteLine(file);
    return 0;
}

// A cave in the export (#11220: a mouth's planned box): the system and box the export recorded under the mouth, built from the
// plan on the walked ground as the game builds it, with the seed, setting and switches the walking session generates it with.
(ulong Seed, CaveSetting Setting, KarstCave.Settings Settings, CavePlacement Placement) Locate(string id)
{
    JsonNode row = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "caves.json")))!["caves"]!.AsArray().FirstOrDefault(cave => cave!["id"]!.GetValue<string>() == id)
        ?? throw new ArgumentException($"The export has no cave under {id}.");
    JsonObject config = JsonNode.Parse(File.ReadAllText(options.GetValueOrDefault("config", Path.Combine(repo, "authoring/tools/golden-seed/golden-seed.json"))))!.AsObject();
    TerrainConfiguration configuration = new(config["seed"]!.GetValue<ulong>(), config["size"]!.GetValue<int>());
    TerrainRecipe recipe = configuration.CreateRecipe(EngineTerrainDraws.Shared, WorldMapGenerator.Generate(configuration));
    string systemId = row["system"]!.GetValue<string>();
    int boxIndex = row["box"]!.GetValue<int>();
    PlannedUnderground.Placed placed = recipe.Underground.System(systemId) ?? throw new InvalidOperationException($"The plan has no system {systemId}.");
    (ulong seed, CaveSetting setting, KarstCave.Settings settings) = PlannedCaveSettings.For(placed.System, boxIndex, UnderCaves.Settings(), recipe.Underground.Surface);
    return (seed, setting, settings, placed.Boxes[boxIndex]);
}

static bool AllSea(WorldMap map, int tileX, int tileZ, long radius)
{
    double half = MapRegions.TileSpacing / 2;
    for (double z = (tileZ * MapRegions.TileSpacing) - half; z < (tileZ * MapRegions.TileSpacing) + half; z += SeaProbeMetres)
    for (double x = (tileX * MapRegions.TileSpacing) - half; x < (tileX * MapRegions.TileSpacing) + half; x += SeaProbeMetres)
    {
        if (Math.Abs(x) > radius || Math.Abs(z) > radius) continue;
        if (map.Sample(x, z).Elevation >= GenerationConstants.WaterLevel - SeaMarginMetres) return false;
    }

    return true;
}

static bool Dry(WorldMap map, int tileX, int tileZ)
{
    double half = (MapRegions.TileSpacing / 2) + DryReachMetres;
    for (double z = (tileZ * MapRegions.TileSpacing) - half; z <= (tileZ * MapRegions.TileSpacing) + half; z += SeaProbeMetres)
    for (double x = (tileX * MapRegions.TileSpacing) - half; x <= (tileX * MapRegions.TileSpacing) + half; x += SeaProbeMetres)
    {
        if (!map.Contains(x, z) || map.Sample(x, z).Elevation < GenerationConstants.WaterLevel + DryMarginMetres) return false;
    }

    return true;
}

static string Paged(Func<int, string> page)
{
    JsonArray all = [];
    int pages = 1;
    for (int k = 0; k < pages; k++)
    {
        JsonObject one = JsonNode.Parse(page(k))!.AsObject();
        pages = one["pages"]!.GetValue<int>();
        foreach (JsonNode? reach in one["reaches"]!.AsArray()) all.Add(reach!.DeepClone());
    }

    return new JsonObject { ["reaches"] = all }.ToJsonString();
}

static ProductContent TownContentFiles(string repo)
{
    // What the Towns lane reads: the town content and the few files its pieces reference outside it.
    string content = Path.Combine(repo, "content/game");
    IEnumerable<string> files = Directory.EnumerateFiles(Path.Combine(content, "towns"), "*", SearchOption.AllDirectories)
        .Concat(new[] { "models/scatter/fern-1.prop-mesh.json", "textures/fire-smoke.png", "textures/trees/fern-leaves.png" }.Select(file => Path.Combine(content, file)));
    ProductContentFile[] read = [.. files.Where(File.Exists).Select(file => new ProductContentFile(
        Encoding.UTF8.GetBytes(Path.GetRelativePath(content, file).Replace('\\', '/')), File.ReadAllBytes(file)))];
    return new(read);
}

static string Repository()
{
    for (string? directory = Directory.GetCurrentDirectory(); directory is not null; directory = Path.GetDirectoryName(directory))
        if (File.Exists(Path.Combine(directory, "authoring/tools/golden-seed/golden-seed.json"))) return directory;
    throw new InvalidOperationException("Run the exporter from inside the repository.");
}

static string EnginePair(string repo)
{
    string props = File.ReadAllText(Path.Combine(repo, "Directory.Build.props"));
    int start = props.IndexOf("<RustyEnginePackageVersion>", StringComparison.Ordinal) + "<RustyEnginePackageVersion>".Length;
    return props[start..props.IndexOf('<', start)];
}

static string Git(string repo, string arguments)
{
    using Process process = Process.Start(new ProcessStartInfo("git", arguments) { WorkingDirectory = repo, RedirectStandardOutput = true })!;
    string text = process.StandardOutput.ReadToEnd().Trim();
    process.WaitForExit();
    return text;
}

static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

static string Slug(string name) => System.Text.RegularExpressions.Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');

static string ReadGzip(string path)
{
    using GZipStream stream = new(File.OpenRead(path), CompressionMode.Decompress);
    using StreamReader reader = new(stream, Encoding.UTF8);
    return reader.ReadToEnd();
}

static void WriteGzip(string path, string text)
{
    string partial = path + ".partial";
    using (GZipStream stream = new(File.Create(partial), CompressionLevel.Optimal))
        stream.Write(Encoding.UTF8.GetBytes(text));
    File.Move(partial, path, true);
}

static Dictionary<string, string> Options(string[] values)
{
    Dictionary<string, string> found = [];
    for (int k = 0; k < values.Length; k++)
    {
        if (!values[k].StartsWith("--", StringComparison.Ordinal)) continue;
        found[values[k][2..]] = k + 1 < values.Length && !values[k + 1].StartsWith("--", StringComparison.Ordinal) ? values[++k] : "true";
    }

    return found;
}

static void PrefetchRegionTiles(IEnumerable<(int X, int Z)> keys, Action<(int X, int Z)> build, int regionWorkers)
{
    Parallel.ForEach(keys, new ParallelOptions { MaxDegreeOfParallelism = regionWorkers }, key =>
    {
        try
        {
            build(key);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            // Keep per-tile failure recovery intact (#11184 R11184-1): a failing region build must not abort
            // the export during speculative prefetch; any tile that actually reads it hits the per-tile try/catch.
        }
    });
}

static bool CheckPrefetchRecovery(Action<string> log)
{
    // Verify with one failing region build (#11184 R11184-1): prefetch does not abort, unrelated tiles export,
    // and tiles that actually read the failing region are caught and marked failed.
    (int X, int Z) broken = (1, 0);
    System.Collections.Concurrent.ConcurrentDictionary<(int X, int Z), Lazy<string>> cache = new();
    string ReadRegion((int X, int Z) key) => cache.GetOrAdd(key, k => new Lazy<string>(() =>
        k == broken ? throw new InvalidOperationException($"simulated region failure at {k.X},{k.Z}") : $"region:{k.X},{k.Z}",
        LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    (int X, int Z)[] prefetched = [(0, 0), (1, 0), (2, 0), (3, 0)];
    PrefetchRegionTiles(prefetched, key => _ = ReadRegion(key), regionWorkers: 2);

    // Tile (0,0) reads only (0,0); tile (1,0) reads broken (1,0); tile (2,0) reads broken (1,0) & (2,0); tile (3,0) reads only (3,0).
    (string Name, (int X, int Z)[] Regions)[] tiles =
    [
        ("0_0", [(0, 0)]),
        ("1_0", [(1, 0)]),
        ("2_0", [(1, 0), (2, 0)]),
        ("3_0", [(3, 0)]),
    ];
    List<string> exported = [];
    Dictionary<string, string> failed = [];
    foreach ((string name, (int X, int Z)[] required) in tiles)
    {
        try
        {
            foreach ((int X, int Z) region in required) _ = ReadRegion(region);
            exported.Add(name);
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            failed[name] = failure.Message;
        }
    }

    bool ok = exported.SequenceEqual(["0_0", "3_0"])
        && failed.Count == 2 && failed.ContainsKey("1_0") && failed.ContainsKey("2_0")
        && failed["1_0"].Contains("simulated region failure", StringComparison.Ordinal)
        && cache[(0, 0)].IsValueCreated && cache[(3, 0)].IsValueCreated;
    log($"prefetch recovery check: {(ok ? "PASS" : "FAIL")} (exported=[{string.Join(",", exported)}] failed=[{string.Join(",", failed.Keys)}])");
    return ok;
}

static JsonObject LayerStamps() => new()
{
    ["geography"] = GoldenSeedSource.GeographyStamp.ToString("x16", CultureInfo.InvariantCulture),
    ["macroDrainage"] = GoldenSeedSource.MacroDrainageStamp.ToString("x16", CultureInfo.InvariantCulture),
    ["tile"] = GoldenSeedSource.TileStamp.ToString("x16", CultureInfo.InvariantCulture),
    ["towns"] = GoldenSeedSource.TownsStamp.ToString("x16", CultureInfo.InvariantCulture),
    ["underground"] = GoldenSeedSource.UndergroundStamp.ToString("x16", CultureInfo.InvariantCulture),
    ["cave"] = GoldenSeedSource.CaveStamp.ToString("x16", CultureInfo.InvariantCulture),
    ["relief"] = GoldenSeedSource.ReliefStamp.ToString("x16", CultureInfo.InvariantCulture),
};

static bool CheckLayerStamps(Action<string> log)
{
    // Verify layer-scoped source stamp isolation and completeness (#12640, R12640-1, R12640-2):
    // each layer hashes its real product + exporter + content inputs without leaking unrelated layers,
    // and every compiled product file is accounted for either in a layer stamp or in the explicit helper allowlist.
    List<string> problems = [];
    void Require(bool condition, string message) { if (!condition) problems.Add(message); }

    Require(GoldenSeedSource.GeographyStamp != 0, "GeographyStamp must be non-zero");
    Require(GoldenSeedSource.MacroDrainageStamp != 0, "MacroDrainageStamp must be non-zero");
    Require(GoldenSeedSource.TileStamp != 0, "TileStamp must be non-zero");
    Require(GoldenSeedSource.TownsStamp != 0, "TownsStamp must be non-zero");
    Require(GoldenSeedSource.UndergroundStamp != 0, "UndergroundStamp must be non-zero");
    Require(GoldenSeedSource.CaveStamp != 0, "CaveStamp must be non-zero");
    Require(GoldenSeedSource.ReliefStamp != 0, "ReliefStamp must be non-zero");
    Require(GoldenSeedSource.GeographyStamp != GoldenSeedSource.TileStamp, "GeographyStamp and TileStamp must differ");
    Require(GoldenSeedSource.TileStamp != GoldenSeedSource.TownsStamp, "TileStamp and TownsStamp must differ");
    Require(GoldenSeedSource.TileStamp != GoldenSeedSource.CaveStamp, "TileStamp and CaveStamp must differ");
    Require(GoldenSeedSource.TownsStamp != GoldenSeedSource.CaveStamp, "TownsStamp and CaveStamp must differ");

    HashSet<string> geo = new(GoldenSeedSource.GeographyInputs, StringComparer.Ordinal);
    HashSet<string> macro = new(GoldenSeedSource.MacroDrainageInputs, StringComparer.Ordinal);
    HashSet<string> tile = new(GoldenSeedSource.TileInputs, StringComparer.Ordinal);
    HashSet<string> towns = new(GoldenSeedSource.TownsInputs, StringComparer.Ordinal);
    HashSet<string> underground = new(GoldenSeedSource.UndergroundInputs, StringComparer.Ordinal);
    HashSet<string> cave = new(GoldenSeedSource.CaveInputs, StringComparer.Ordinal);
    HashSet<string> relief = new(GoldenSeedSource.ReliefInputs, StringComparer.Ordinal);

    // GeographyStamp: Layers 1-2 + geography exporters (FarmlandExport, WorldExport, MapColours, AncientTowers crowns for places.json).
    Require(geo.Contains("src/CraftSurvive.Game/Modules/Terrain/TerrainConfiguration.cs"), "GeographyInputs missing TerrainConfiguration.cs");
    Require(geo.Contains("content/game/settlements/names.json"), "GeographyInputs missing settlements/names.json");
    Require(geo.Contains("authoring/tools/golden-seed/FarmlandExport.cs"), "GeographyInputs missing FarmlandExport.cs");
    Require(geo.Contains("src/CraftSurvive.Game/Modules/World/WorldExport.cs"), "GeographyInputs missing WorldExport.cs");
    Require(geo.Contains("src/CraftSurvive.Game/Modules/World/MapColours.cs"), "GeographyInputs missing MapColours.cs");
    Require(geo.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/AncientTowers.cs"), "GeographyInputs missing AncientTowers.cs");
    Require(geo.Any(p => p.StartsWith("src/CraftSurvive.Game/Modules/WorldGen/Land/", StringComparison.Ordinal)), "GeographyInputs missing WorldGen/Land/");
    Require(geo.Any(p => p.StartsWith("src/CraftSurvive.Game/Modules/WorldGen/Macro/", StringComparison.Ordinal)), "GeographyInputs missing WorldGen/Macro/");
    Require(!geo.Any(p => p.Contains("/WorldGen/Walked/", StringComparison.Ordinal) && !p.EndsWith("/AncientTowers.cs", StringComparison.Ordinal)), "GeographyInputs must not include walked terrain files beyond AncientTowers.cs");
    Require(!geo.Any(p => p.Contains("/Modules/Towns/", StringComparison.Ordinal)), "GeographyInputs must not include Modules/Towns/");
    Require(!geo.Any(p => p.Contains("/Modules/Dungeons/", StringComparison.Ordinal)), "GeographyInputs must not include Modules/Dungeons/");
    Require(!geo.Any(p => p.StartsWith("content/game/towns/", StringComparison.Ordinal)), "GeographyInputs must not include content/game/towns/");
    Require(!geo.Contains("content/game/flora/catalog.json"), "GeographyInputs must not include flora/catalog.json");
    Require(!geo.Contains("Directory.Build.props"), "GeographyInputs must not include Directory.Build.props");
    Require(geo.IsSubsetOf(macro), "MacroDrainageInputs must include GeographyInputs");

    // TileStamp (R12640-2): narrow tile-placement inputs + WorldExport.Tile.cs only.
    // Must NOT include CaveInterior.cs, non-tile WorldExport.cs, Towns, Dungeons, Player, or Directory.Build.props.
    Require(tile.Contains("src/CraftSurvive.Game/Modules/World/WorldExport.Tile.cs"), "TileInputs missing WorldExport.Tile.cs");
    Require(tile.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/PoiPlacement.cs"), "TileInputs missing PoiPlacement.cs");
    Require(tile.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/CrossingPlacement.cs"), "TileInputs missing CrossingPlacement.cs");
    Require(tile.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/PlannedUnderground.cs"), "TileInputs missing PlannedUnderground.cs");
    Require(tile.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/UndergroundPlan.cs"), "TileInputs missing UndergroundPlan.cs");
    Require(tile.Contains("content/game/flora/catalog.json"), "TileInputs missing flora/catalog.json");
    Require(!tile.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/CaveInterior.cs"), "TileInputs must not include CaveInterior.cs");
    Require(!tile.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/PoiStructures.cs"), "TileInputs must not include PoiStructures.cs");
    Require(!tile.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/TowerUnderways.cs"), "TileInputs must not include TowerUnderways.cs");
    Require(!tile.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/TowerInteriors.cs"), "TileInputs must not include TowerInteriors.cs");
    Require(!tile.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/AncientTowers.cs"), "TileInputs must not include AncientTowers.cs");
    Require(!tile.Contains("src/CraftSurvive.Game/Modules/World/WorldExport.cs"), "TileInputs must not include non-tile WorldExport.cs");
    Require(!tile.Any(p => p.StartsWith("content/game/towns/", StringComparison.Ordinal)), "TileInputs must not include content/game/towns/");
    Require(!tile.Any(p => p.Contains("/Modules/Towns/", StringComparison.Ordinal)), "TileInputs must not include Modules/Towns/");
    Require(!tile.Any(p => p.Contains("/Modules/Dungeons/", StringComparison.Ordinal)), "TileInputs must not include Modules/Dungeons/");
    Require(!tile.Any(p => p.Contains("/Modules/Player/", StringComparison.Ordinal)), "TileInputs must not include Modules/Player/");
    Require(!tile.Contains("Directory.Build.props"), "TileInputs must not include Directory.Build.props");

    // TownsStamp (R12640-4): Towns sources + town JSON + town exporters + walked karst/underground plan, isolated from Dungeons and CaveInterior.
    Require(towns.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/PlannedUnderground.cs"), "TownsInputs missing PlannedUnderground.cs");
    Require(towns.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/UndergroundPlan.cs"), "TownsInputs missing UndergroundPlan.cs");
    Require(towns.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/UndergroundNetworks.cs"), "TownsInputs missing UndergroundNetworks.cs");
    Require(towns.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/DeepDrains.cs"), "TownsInputs missing DeepDrains.cs");
    Require(towns.Any(p => p.Contains("/Modules/Towns/", StringComparison.Ordinal)), "TownsInputs missing Modules/Towns/");
    Require(towns.Any(p => p.StartsWith("content/game/towns/", StringComparison.Ordinal)), "TownsInputs missing content/game/towns/");
    Require(towns.Contains("authoring/tools/golden-seed/TownCensus.cs"), "TownsInputs missing TownCensus.cs");
    Require(!towns.Any(p => p.Contains("/Modules/Dungeons/", StringComparison.Ordinal)), "TownsInputs must not include Modules/Dungeons/");
    Require(!towns.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/CaveInterior.cs"), "TownsInputs must not include CaveInterior.cs");

    // CaveStamp (R12640-5): CaveInterior + tower underway/interior/crown planning + Dungeons + CaveView/SystemView, isolated from Towns.
    Require(cave.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/CaveInterior.cs"), "CaveInputs missing CaveInterior.cs");
    Require(cave.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/TowerUnderways.cs"), "CaveInputs missing TowerUnderways.cs");
    Require(cave.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/TowerInteriors.cs"), "CaveInputs missing TowerInteriors.cs");
    Require(cave.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/AncientTowers.cs"), "CaveInputs missing AncientTowers.cs");
    Require(cave.Any(p => p.Contains("/Modules/Dungeons/", StringComparison.Ordinal)), "CaveInputs missing Modules/Dungeons/");
    Require(cave.Contains("authoring/tools/golden-seed/CaveView.cs"), "CaveInputs missing CaveView.cs");
    Require(cave.Contains("authoring/tools/golden-seed/SystemView.cs"), "CaveInputs missing SystemView.cs");
    Require(!cave.Any(p => p.StartsWith("content/game/towns/", StringComparison.Ordinal)), "CaveInputs must not include content/game/towns/");
    Require(!cave.Any(p => p.Contains("/Modules/Towns/", StringComparison.Ordinal)), "CaveInputs must not include Modules/Towns/");

    // UndergroundStamp and ReliefStamp (R12640-4): include their own exporters + PlannedUnderground/karst plan, isolated from Towns, Dungeons, and CaveInterior.
    Require(underground.Contains("authoring/tools/golden-seed/UndergroundExport.cs"), "UndergroundInputs missing UndergroundExport.cs");
    Require(relief.Contains("authoring/tools/golden-seed/ReliefExport.cs"), "ReliefInputs missing ReliefExport.cs");
    Require(relief.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/PlannedUnderground.cs"), "ReliefInputs missing PlannedUnderground.cs");
    Require(relief.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/UndergroundPlan.cs"), "ReliefInputs missing UndergroundPlan.cs");
    Require(relief.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/UndergroundNetworks.cs"), "ReliefInputs missing UndergroundNetworks.cs");
    Require(relief.Contains("src/CraftSurvive.Game/Modules/WorldGen/Walked/DeepDrains.cs"), "ReliefInputs missing DeepDrains.cs");
    Require(!underground.Any(p => p.StartsWith("content/game/towns/", StringComparison.Ordinal) || p.Contains("/Modules/Towns/", StringComparison.Ordinal) || p.Contains("/Modules/Dungeons/", StringComparison.Ordinal) || p.EndsWith("/CaveInterior.cs", StringComparison.Ordinal)),
        "UndergroundInputs must not include Towns, Dungeons, or CaveInterior");
    Require(!relief.Any(p => p.StartsWith("content/game/towns/", StringComparison.Ordinal) || p.Contains("/Modules/Towns/", StringComparison.Ordinal) || p.Contains("/Modules/Dungeons/", StringComparison.Ordinal) || p.EndsWith("/CaveInterior.cs", StringComparison.Ordinal)),
        "ReliefInputs must not include Towns, Dungeons, or CaveInterior");

    // Completeness: every compiled product source is either in at least one layer stamp or in the explicit helper/subcommand allowlist.
    HashSet<string> covered = new(StringComparer.Ordinal);
    covered.UnionWith(geo);
    covered.UnionWith(macro);
    covered.UnionWith(tile);
    covered.UnionWith(towns);
    covered.UnionWith(underground);
    covered.UnionWith(cave);
    covered.UnionWith(relief);
    HashSet<string> nonLayerHelpers = new(StringComparer.Ordinal)
    {
        // Pristine chunk fingerprint, live controller walk, and player body helpers.
        "src/CraftSurvive.Game/Modules/Terrain/TerrainChunk.cs",
        "src/CraftSurvive.Game/Modules/Terrain/TerrainGenerationFingerprint.cs",
        "src/CraftSurvive.Game/Modules/Terrain/TerrainGenerationGoldens.cs",
        "src/CraftSurvive.Game/Modules/Terrain/VoxelMaterialRules.cs",
        "src/CraftSurvive.Game/Modules/Terrain/TerrainSurfaces.cs",
        "src/CraftSurvive.Game/Modules/World/ProductIds.cs",
        "src/CraftSurvive.Game/Modules/Player/PlayerBody.cs",
        // Non-tile Walked geometry/study/structure files used only by specialised census/export subcommands (canyon-structures, influences, controller walk).
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/CanyonBridgeKit.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/CanyonBridgePlan.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/CanyonStructures.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/DiggerWaterWorks.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/Excavations.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/LandscapeStudies.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/Megastructures.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/PlaceLayouts.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/PoiStructures.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/RuinRemnants.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/StructurePasses.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/TerrainDensity.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/TerrainInfluences.cs",
        "src/CraftSurvive.Game/Modules/WorldGen/Walked/TerrainTree.cs",
    };
    List<string> unaccounted = [.. GoldenSeedSource.AllCompiledProductInputs.Where(p => !covered.Contains(p) && !nonLayerHelpers.Contains(p))];
    Require(unaccounted.Count == 0, $"Unaccounted compiled product files not assigned to any layer stamp: {string.Join(", ", unaccounted)}");

    bool ok = problems.Count == 0;
    log($"layer stamps check: {(ok ? "PASS" : "FAIL")} (geo={GoldenSeedSource.GeographyStamp:x16}/{geo.Count} macro={GoldenSeedSource.MacroDrainageStamp:x16}/{macro.Count} tile={GoldenSeedSource.TileStamp:x16}/{tile.Count} towns={GoldenSeedSource.TownsStamp:x16}/{towns.Count} ug={GoldenSeedSource.UndergroundStamp:x16}/{underground.Count} cave={GoldenSeedSource.CaveStamp:x16}/{cave.Count} relief={GoldenSeedSource.ReliefStamp:x16}/{relief.Count})");
    foreach (string problem in problems) log("  ERROR: " + problem);
    return ok;
}

static ulong PlacementDrawFingerprint(TerrainRecipe recipe, ITerrainDraws draws)
{
    // Placement-specific runtime KeyedRng & site/crossing probe (#12640 R12640-3): catches any Engine KeyedRng
    // or placement change without hashing voxel chunks or PoiStructures voxel materials.
    const ulong FnvOffsetBasis = 14695981039346656037UL;
    const ulong FnvPrime = 1099511628211UL;
    static ulong Mix(ulong h, ulong value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        foreach (byte b in bytes) h = unchecked((h ^ b) * FnvPrime);
        return h;
    }

    TerrainGeneratorContract contract = recipe.Contract;
    ulong hash = FnvOffsetBasis;
    hash = Mix(hash, contract.Version);
    hash = Mix(hash, contract.Seed);
    hash = Mix(hash, (ulong)contract.Extent);
    hash = Mix(hash, TerrainGeneratorContract.PoiSeedVersion);
    hash = Mix(hash, TerrainGeneratorContract.CrossingSeedVersion);

    string[] poiPurposes = ["poi.present", "poi.offset.x", "poi.offset.z", "poi.kind", "poi.height", "poi.variant"];
    string[] crossingPurposes = ["crossing.present", "crossing.pick", "crossing.row", "crossing.column"];
    const long ProbeRadius = 2;
    for (long cx = -ProbeRadius; cx <= ProbeRadius; cx++)
    for (long cz = -ProbeRadius; cz <= ProbeRadius; cz++)
    {
        foreach (string p in poiPurposes)
            hash = Mix(hash, (ulong)contract.DrawLong(draws, p, cx, cz, 0, PoiConstants.DistributionDrawScale - 1, TerrainGeneratorContract.PoiSeedVersion));
        foreach (string p in crossingPurposes)
            hash = Mix(hash, (ulong)contract.DrawLong(draws, p, cx, cz, 0, PoiConstants.DistributionDrawScale - 1, TerrainGeneratorContract.CrossingSeedVersion));

        PoiSite[] sites = [.. recipe.Placement.SitesAt(cx, cz)];
        hash = Mix(hash, (ulong)sites.Length);
        foreach (PoiSite site in sites)
        {
            foreach (long value in (ReadOnlySpan<long>)[site.CellX, site.CellZ, (long)site.Kind, site.X, site.Z, site.Ground, site.Height, site.Variant, site.Aspect])
                hash = Mix(hash, (ulong)value);
        }

        if (recipe.Crossings.SiteAt(cx, cz) is CrossingSite crossing)
        {
            foreach (long value in (ReadOnlySpan<long>)[crossing.CellX, crossing.CellZ, crossing.FromX, crossing.FromZ, crossing.ToX, crossing.ToZ, crossing.DeckY, crossing.AlongX ? 1 : 0, (long)crossing.Style])
                hash = Mix(hash, (ulong)value);
        }
        else
        {
            hash = Mix(hash, 0);
        }
    }

    return hash;
}

static void Log(string text) => Console.WriteLine(text);
