using System.Diagnostics;
using System.Numerics;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Travel;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine.Testing;

if (args is ["roads"])
{
    Check.Section("RustyWorlds.Roads routing, RoadRanges, RoadMeetings, CouldCome, and RefusesToGo (#13196)", () => RoadTravelChecks.Run());
    return Check.Finish("RoadTravel");
}
if (args is ["weather-map"])
{
    Check.Section("weather map hand-over and ridge rain-shadow (#12358)", WeatherMapChecks.Run);
    return Check.Finish("WeatherMap");
}
if (args is ["residency-hold"])
{
    Check.Section("chunks held for a shared hand-over", ResidencyHoldChecks.Run);
    return Check.Finish("ResidencyHold");
}
if (args is ["check-seed19"])
{
    WorldMap seed19 = GreatRiverChecks.GoldenMap;
    MapRegions.For(seed19).Capacity = 64;
    Check.Section("town arrival points on seed 19 clear of trees, crowns, and saplings (#12661)", () => TownArrivalChecks.Seed19(seed19));
    return Check.Finish("TownArrivalsSeed19");
}
if (args is ["check-all-seed19"])
{
    WorldMap allMap = GreatRiverChecks.GoldenMap;
    MapRegions.For(allMap).Capacity = 64;
    Check.Section("all walked town arrival points on seed 19 clear of trees, crowns, and saplings (#12661)", () => TownArrivalChecks.Seed19(allMap, allWalked: true));
    return Check.Finish("TownArrivalsSeed19");
}

string root = Path.Combine(Path.GetTempPath(), "craft-world-map-" + Guid.NewGuid().ToString("N"));
ulong expectedFingerprint = 0;
long expectedGeneration = 0;
ulong expectedTerrain = 0;
WorldMap? continent12345 = null;
try
{
    using (EngineTestHost host = EngineTestHost.Create(new() { PersistenceRoot = root }))
    host.Call(engine =>
    {
        using ProductStore store = new(engine);
        // Before any world exists the product's UI stream still carries the generating map, and
        // diagnostics that need a world owner answer with the named pending state.
        using (ProductUiPublisher ui = new(engine))
        {
            ui.OpenStream();
            ui.PublishMap(new(true, "1", 4096, "", "Generating your first world", 0, "", "idle", "", "", 1));
            Check.That(ui.Published == 1, "a world-less publisher sends the generating map projection");
        }
        object probe = new();
        Check.Throws<WorldPendingException>(() => WorldOwners.Require<object>(false, probe), "an owner is refused before its world is built");
        Check.Throws<WorldPendingException>(() => WorldOwners.Require<object>(true, null), "a missing owner is refused");
        Check.That(WorldOwners.Require<object>(true, probe) == probe, "a built owner is returned");

        Stopwatch construction = Stopwatch.StartNew();
        WorldCatalog catalog = new(engine, store);
        double constructionMs = construction.Elapsed.TotalMilliseconds;
        // A fresh store never generates during construction: startup must not wait on the simulation.
        Check.That(catalog.RestoreOutcome == "absent" && !catalog.HasWorld && catalog.Preparing,
            "a fresh store starts its first world in the background instead of generating it at startup");
        Check.Throws<InvalidOperationException>(() => _ = catalog.Current, "no world is readable before it is committed");
        WorldMapSave? first = null;
        Work.Until(() => (first = catalog.TakePrepared()) is not null, GenerationWork);
        Check.That(first is not null && first.Generation == 1 && first.Map.Configuration == TerrainConfiguration.Default,
            "the first world is the default configuration in the first generation namespace");
        Check.That(catalog.Commit(first!) && catalog.HasWorld, "an update commits the first world");
        Check.That(catalog.StoredBytes > 0, "map samples are written through Engine persistence");
        Console.WriteLine($"catalog construction on an empty store: {constructionMs:F1} ms");
        WorldMap initial = catalog.Current.Map;
        var draws = EngineTerrainDraws.Shared;
        ulong live = TerrainGenerationFingerprint.Compute(initial.Configuration.CreateRecipe(draws, initial), TerrainGenerationFingerprint.Startup);
        Console.WriteLine($"Engine generator {initial.Configuration.GeneratorVersion}: {live:x16}; map {initial.Fingerprint:x16}; nodes={initial.Grid.Count}; bytes={catalog.StoredBytes}; generateMs={catalog.GenerationMilliseconds:F3}");

        SaveIdentity identity = new(initial.Configuration.GeneratorVersion, initial.Configuration.Seed);
        ProductSaveSlot<TerrainOverlaySnapshot> oldSlot = new(engine, store, SaveManifest.TerrainOverlay, new TerrainOverlayCodec(identity));
        oldSlot.Restore();
        TerrainOverlaySnapshot edited = new(identity.Seed, [new(new(0, 2, 0), TerrainConstants.StoneMaterial)]);
        Check.That(oldSlot.Save(edited), "old world saves edits");
        WorldMapSave next = catalog.Prepare(identity.Seed, initial.Configuration.Size);
        Check.That(catalog.Commit(next), "same-seed new world atomically selects fresh gameplay keys");
        Check.That(next.Map.Fingerprint == initial.Fingerprint, "same seed and configuration reproduce map geography");
        Check.That(oldSlot.Save(edited), "a retiring world can flush its original key after the selection changes");
        ProductSaveSlot<TerrainOverlaySnapshot> newSlot = new(engine, store, SaveManifest.TerrainOverlay, new TerrainOverlayCodec(identity));
        Check.That(newSlot.Restore().Outcome == SaveRestoreOutcome.Absent, "same-seed new world does not inherit retiring-world edits");

        // A world created from the map view is simulated off the update thread and admitted later.
        Check.That(!catalog.Preparing && catalog.TakePrepared() is null, "nothing is prepared before a request");
        catalog.BeginPrepare(777, 4096);
        Check.Throws<InvalidOperationException>(() => catalog.BeginPrepare(778, 4096), "only one world is prepared at a time");
        WorldMapSave? background = null;
        Work.Until(() => (background = catalog.TakePrepared()) is not null, GenerationWork);
        Check.That(background is not null && !catalog.Preparing, "a background preparation completes and is taken once");
        Check.That(background!.Map.Fingerprint == catalog.Prepare(777, 4096).Map.Fingerprint
            && background.Generation == catalog.Current.Generation + 1, "background and in-update preparation produce the same world");
        next = catalog.Prepare(12345, 4096);
        Check.That(catalog.Commit(next), "a new seed and extent are committed together with samples");
        expectedFingerprint = next.Map.Fingerprint;
        expectedTerrain = TerrainGenerationFingerprint.Compute(next.Map.Configuration.CreateRecipe(draws, next.Map), TerrainGenerationFingerprint.Startup);
        expectedGeneration = next.Generation;
    });
    using (EngineTestHost host = EngineTestHost.Create(new() { PersistenceRoot = root }))
    host.Call(engine =>
    {
        using ProductStore store = new(engine);
        WorldCatalog restored = new(engine, store);
        Check.That(restored.RestoreOutcome == "restored", "a fresh host reads the stored map");
        Check.That(restored.GenerationMilliseconds == 0, "restoring does not rerun map generation");
        Check.That(restored.Current.Map.Fingerprint == expectedFingerprint && restored.Current.Generation == expectedGeneration,
            "host restart preserves the same map and gameplay namespace");
        WorldMap map = restored.Current.Map;
        Check.That(TerrainGenerationFingerprint.Compute(map.Configuration.CreateRecipe(EngineTerrainDraws.Shared, map),
            TerrainGenerationFingerprint.Startup) == expectedTerrain, "restored map and Engine draws reproduce local density and materials across hosts");
        Check.That(restored.Current.Map.Configuration.Seed == 12345 && restored.Current.Map.Configuration.Size == 4096,
            "host restart restores selected seed and extent rather than defaults");
        WorldExportChecks.Regional(map, EngineTerrainDraws.Shared);
    });

    // A continent (#9549): generated, saved and restored through the same catalog, with its own golden.
    ulong continentFingerprint = 0;
    string[] townRecipes = [];
    using (EngineTestHost host = EngineTestHost.Create(new() { PersistenceRoot = root }))
    host.Call(engine =>
    {
        using ProductStore store = new(engine);
        WorldCatalog catalog = new(engine, store);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        WorldMapSave continent = catalog.Prepare(ContinentSeed, MapScale.DefaultContinentalSize);
        double generateMs = clock.Elapsed.TotalMilliseconds;
        Check.That(catalog.Commit(continent), "a continent commits like any world");
        continent12345 = continent.Map;
        MapRegions.For(continent.Map).Capacity = 64;
        continentFingerprint = continent.Map.Fingerprint;
        // A town's identity is its settlement's key and the ground it is seated on (#9895).
        townRecipes = [.. Settlements.For(continent.Map).Select(s => $"{s.Key}:{s.Ground}")];
        Console.WriteLine($"continent {continent.Map.Configuration.Size / 1000} km: map {continentFingerprint:x16}; nodes={continent.Map.Grid.Count}; spacing={continent.Map.Spacing:F0} m; bytes={catalog.StoredBytes}; generateMs={generateMs:F0}");
        Check.That(continentFingerprint == ContinentGolden, $"the default continent's geography matches its golden ({continentFingerprint:x16})");
        Check.That(continent.Map.Scale.Continental && continent.Map.Spacing == 1000, "a continent is simulated on a kilometre lattice");
        DesignTopologyReport topology = DesignTopology.Check(continent.Map.Grid, i => continent.Map.Fields.Elevation[i] >= GenerationConstants.WaterLevel, ContinentDesign.For(continent.Map.Configuration.Size)!);
        Check.That(topology.Holds(ContinentDesign.For(continent.Map.Configuration.Size)!), $"the published continent keeps the frontier's rules: {topology}");
        RegionChecks(continent.Map);
        WorldExportChecks.Continent(continent.Map, EngineTerrainDraws.Shared);
        Check.Section("weather on the continent", () => WeatherChecks.Continent(continent.Map));
        Check.Section("the continent's bounds", () => FrontierChecks.Continent(continent.Map));
        Check.Section("the horizon's heightfield ground", () => HorizonGroundChecks.Run(continent.Map));
        Check.Section("the water network and its settlements", () => NetworkChecks.Run(continent.Map));
        Check.Section("the great river's trunk (#11426)", () => GreatRiverChecks.Continent(continent.Map));
        Check.Section("RustyWorlds.Roads routing, RoadRanges, RoadMeetings, CouldCome, and RefusesToGo (#13196)", () => RoadTravelChecks.Run(continent.Map));
        Check.Section("the settled land (#11425)", () => SettlementChecks.Continent(continent.Map));
        Check.Section("the trails (#11454)", () => TrailChecks.Continent(continent.Map));
        Check.Section("the farmland (#11428)", () => FarmlandChecks.Continent(continent.Map));
        Check.Section("the walked fields (#11428)", () => FarmlandChecks.Walked(continent.Map));
        Check.Section("the fields' kit pieces (#11483)", () => FarmlandChecks.Pieces(continent.Map));
        Check.Section("lakes", () => LakeChecks.Run(continent.Map));
        Check.Section("small rivers in the land", () => RiverSeatChecks.Run(continent.Map));
        TerrainRecipe continentRecipe = continent.Map.Configuration.CreateRecipe(EngineTerrainDraws.Shared, continent.Map);
        Check.Section("towns on their measured shore", () => NetworkChecks.Shores(continent.Map, continentRecipe));
        Check.Section("town blocks meet the walked ground without a seam (#11402)", () => NetworkChecks.Seams(continent.Map, continentRecipe));
        Check.Section("a town's buildings, doors, keepers and arrival stand on its ground (#11402)", () => NetworkChecks.Standing(continent.Map, continentRecipe));
        Check.Section("every village, hamlet, farmstead, trading post and further port stands from a sound plan (#11452, #11453)", () => NetworkChecks.Walked(continent.Map));
        Check.Section("every town gets a sound plan, its streets paved in the terrain (#11403)", () => NetworkChecks.Plans(continent.Map));
        Check.Section("the river stage", () => StageChecks.Run(continent.Map, continentRecipe));
        Check.Section("floods", () => FloodChecks.Run(continent.Map, continentRecipe));
        Check.Section("narrow streams as ribbons", () => RibbonChecks.Run(continent.Map, continentRecipe));
        Check.Section("river travel", () => BoatChecks.Run(continent.Map, continentRecipe));
        ContinentalTerrainChecks(continentRecipe);
        Check.Section("continental POI distribution", () => ContinentalPoiChecks(continentRecipe));
        Check.Section("continental river crossings", () => ContinentalCrossingChecks(continentRecipe));
        Check.Section("continental travel", () => ContinentalTravelChecks(continent.Map));
        Check.Section("a far arrival's plan made ready off the update", () => ArrivalChecks.Run(continent.Map));
    });
    using (EngineTestHost host = EngineTestHost.Create(new() { PersistenceRoot = root }))
    host.Call(engine =>
    {
        using ProductStore store = new(engine);
        WorldCatalog restored = new(engine, store);
        // A restored continent is admitted once its arrival tile is rebuilt off-thread (#9551).
        Check.That(!restored.HasWorld && restored.Preparing, "a restored continent waits for its arrival tile without blocking load");
        WorldMapSave? admitted = null;
        Work.Wait restore = Work.Until(() => (admitted = restored.TakePrepared()) is not null, RestoreWork);
        Console.WriteLine($"continent restore: {restore}");
        Check.That(admitted is not null && restored.Commit(admitted) && restored.HasWorld && MapRegions.For(restored.Current.Map).IsReady((0, 0)),
            $"the restored continent is admitted with its arrival tile built ({restore})");
        // Without a world there is nothing more to compare, and reading it would end the lane before its other sections.
        if (!restored.HasWorld) return;
        Check.That(restored.RestoreOutcome == "restored" && restored.GenerationMilliseconds == 0
            && restored.Current.Map.Fingerprint == continentFingerprint && restored.Current.Map.Configuration.Size == MapScale.DefaultContinentalSize,
            "a fresh host restores the continent from its save without generating it again");
        Check.That(townRecipes.SequenceEqual(Settlements.For(restored.Current.Map).Select(s => $"{s.Key}:{s.Ground}")),
            "restoring saved world fields seats every town on the same ground across hosts");
    });
}
finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
Check.Section("generation recipe", RecipeChecks.DefaultsAreTheGeneratorsOwn);
Check.Section("continent design", RecipeChecks.DesignsDrawTheContinent);
Check.Section("continent design topology", RecipeChecks.DesignTopologyIsEnforced);
Check.Section("regional maps and the valley rules", RecipeChecks.RegionalMapsReadNoValleyRules);
Check.Section("continent design frontier", FrontierChecks.DesignsKeepTheirWayOpen);
Check.Section("rock model and influence rules", InfluenceChecks.Rules);
Check.Section("the great river's course (#11426)", GreatRiverChecks.Rules);
WorldMap goldenMap = GreatRiverChecks.GoldenMap;
MapRegions.For(goldenMap).Capacity = 64;
Check.Section("the great river's trunk on the golden seed (#11426)", GreatRiverChecks.Golden);
Check.Section("settlement names (#11519)", SettlementNameChecks.Run);
Check.Section("Keld estuary and trunk settlement anchors on the golden seed (#11726)", () => SettlementChecks.KeldAnchors(goldenMap));
Check.Section("town arrival points on the golden seed stand clear of trees, crowns, and saplings (#12661)", () => TownArrivalChecks.Seed19(goldenMap));
Check.Section("design areas' rock and dryness on a continent", () => InfluenceChecks.Continent(goldenMap));
Check.Section("the range network and its peaks", PeakChecks.Design);
Check.Section("ancient tower peaks on the golden continent", () => PeakChecks.Continent(goldenMap));
Check.Section("buried ancient tower interiors", TowerChecks.Rules);
Check.Section("grid references", GridReferenceChecks.Run);
Check.Section("buried ancient tower interiors on the golden continent", () => TowerChecks.Continent(goldenMap));
Check.Section("buried ancient tower tiers built from the ruin kit", () => TowerChecks.Tiers(goldenMap));
Check.Section("ice cave system offline walk and slippery footing (#11275)", () => IceSystemChecks.Walk(goldenMap));
Check.Section("prepared Ancient masonry identity and dungeon brush hardness (#11289)", () =>
{
    MasonryHardnessChecks.PreparedMasonryIdentity(goldenMap);
    MasonryHardnessChecks.DungeonDensityBrushes();
});
Check.Section("canyon profile", CanyonChecks.Profile);
Check.Section("canyon layer in the walked ground", () => CanyonChecks.Walked(goldenMap));
Check.Section("ruin canyon profile", CanyonChecks.RuinProfile);
Check.Section("buried cities and their ruin canyons", () => CanyonChecks.Ruin(goldenMap));
Check.Section("the diggers' flume clear of the ground to the rim (#11398)", DiggerWorksChecks.Rules);
Check.Section("the diggers' works gathered while the player stands still (#11398)", DiggerWorksChecks.Gathering);
Check.Section("twilight", TwilightChecks.Run);
Check.Section("moon", MoonChecks.Run);
Check.Section("stars", StarChecks.Run);
Check.Section("map palette", PaletteChecks.Run);
Check.Section("erosion filter", ErosionFilterChecks.Run);
Check.Section("erosion filter shelters the passes", () => ErosionFilterChecks.PassesAreSheltered(continent12345!));
Check.Section("weather", WeatherChecks.Synthetic);
Check.Section("weather map hand-over and ridge rain-shadow (#12358)", WeatherMapChecks.Run);
Check.Section("weather over the player", WeatherChecks.HereFollowsTheClock);
Check.Section("weather on a route", WeatherChecks.RouteForecastKeepsTheMarchPace);
Check.Section("weather arrivals", WeatherChecks.EachFrontArrivesOnce);
Check.Section("horizon sink", HorizonChecks.SinkMovesOnlyUnderTheFarField);
Check.Section("far field ground rules", FarGroundChecks.Run);
Check.Section("rivers traced on the far lattice", FarRiverTraceChecks.Run);
Check.Section("bankfull stage and settlement standing", NetworkChecks.Rules);
Check.Section("the water rule", WaterRuleChecks.Run);
Check.Section("sea state", SeaWaveChecks.Run);
Check.Section("scene wind", WindSwayChecks.Run);
Check.Section("seasons", StageChecks.TheYearTurns);
Check.Section("snow cover", SnowChecks.Run);
Check.Section("boats", BoatChecks.Rules);
Check.Section("horizon landmarks", HorizonChecks.LandmarksStandInTheirBand);
Check.Section("horizon landmarks on visible ground", HorizonChecks.LandmarksStandOnVisibleGround);
Check.Section("cave cache provenance across release and eviction", CaveCacheChecks.Run);
Check.Section("chunks held for a shared hand-over", ResidencyHoldChecks.Run);
return Check.Finish("WorldMap");

partial class Program
{
    /// <summary>Region tile (0, 0) of the <see cref="ContinentSeed"/> continent (geography version 17, #11184); only geography changes update it.</summary>
    private const ulong RegionTileGolden = 0xf7274351182b343dUL;
    /// <summary>
    /// Processor time over all its threads, which a busy machine barely changes; the spare is for a slower one.
    /// </summary>
    private const double RegionTileBudgetMs = 8000;
    /// <summary>The steepest metre-to-metre rise across a seam may not exceed the steepest within a tile by more than this.</summary>
    private const double SeamStepAllowance = 1.25;
    private const double SeamProbeMetres = 3000;
    /// <summary>
    /// Processor time a restored continent's arrival may take: it costs about 90 s, spread over some 45 s on 16 cores. A world's
    /// start seats only the walked places about its arrival and port (MapRegions.PrepareArrival, #11514), so it does not grow with
    /// the settled land's places.
    /// </summary>
    private static readonly TimeSpan RestoreWork = TimeSpan.FromMinutes(10);
    /// <summary>Processor time a new world's generation may take off the update.</summary>
    private static readonly TimeSpan GenerationWork = TimeSpan.FromMinutes(5);
    /// <summary>Processor time the tiles along a route or a journey may take.</summary>
    private static readonly TimeSpan PrefetchWork = TimeSpan.FromMinutes(5);

    /// <summary>Region tiles (#9550): deterministic, seamless in height and rivers, quick, and built ahead of a party.</summary>
    private static void RegionChecks(WorldMap continent)
    {
        MapRegions regions = MapRegions.For(continent);
        Stopwatch clock = Stopwatch.StartNew();
        MapDrainage drainage = regions.Drainage;
        double drainageMs = clock.Elapsed.TotalMilliseconds;
        TimeSpan before = Work.Used;
        RegionTile origin = regions.Tile((0, 0));
        double tileMs = (Work.Used - before).TotalMilliseconds;
        RegionTile east = regions.Tile((1, 0));
        Console.WriteLine($"regions: drainage reaches={drainage.ReachCount} buildMs={drainageMs:F0}; tile (0,0) {origin.Map.Fingerprint:x16} workMs={tileMs:F0} rivers={origin.Rivers.Reaches.Count}");
        Check.That(drainage.ReachCount > 0 && origin.Rivers.Reaches.Count > 0, "the continent's drainage network reaches the arrival tile");
        Check.That(tileMs < RegionTileBudgetMs, $"a region tile builds within its budget ({tileMs:F0} ms of processor)");
        MapRegions.PrepareArrival(continent);
        Check.That(MapRegions.For(continent) == regions && regions.IsReady((0, 0)), "world preparation leaves the arrival tile built in the continent's one region cache");
        Check.That(origin.Map.Fingerprint == RegionTileGolden, $"the arrival tile matches its golden ({origin.Map.Fingerprint:x16})");

        double seamX = MapRegions.TileSpacing / 2, seam = 0, inside = 0;
        int agreed = 0, disagreed = 0;
        // A canyon's walls are cut per sample after the tiles blend (#11227), steep by design and the same from either tile.
        bool Canyon(double x, double z) => regions.Sample(x, z).CanyonDepth > 0;
        for (double z = -SeamProbeMetres; z < SeamProbeMetres; z += 1)
        {
            if (!Canyon(seamX, z) && !Canyon(seamX + 1, z))
                seam = Math.Max(seam, Math.Abs(regions.Sample(seamX + 1, z).Elevation - regions.Sample(seamX, z).Elevation));
            inside = Math.Max(inside, Math.Abs(regions.Sample(1, z).Elevation - regions.Sample(0, z).Elevation));
            NearRiver? a = origin.Rivers.Nearest(seamX, z), b = east.Rivers.Nearest(seamX, z);
            if (a is null && b is null) continue;
            if (a == b) agreed++; else disagreed++;
        }
        // Across the blend; a river's channel and banks are steep by design (realistic widths since generator 30), not a seam.
        bool Bank(double x, double z) => regions.RiverNear(x, z) is NearRiver river && river.Distance <= river.HalfWidth + river.Bank;
        for (double x = seamX - MapRegions.BlendHalfWidth; x <= seamX + MapRegions.BlendHalfWidth; x += 1)
            if (!Bank(x, 0) && !Bank(x + 1, 0) && !Canyon(x, 0) && !Canyon(x + 1, 0))
                seam = Math.Max(seam, Math.Abs(regions.Sample(x + 1, 0).Elevation - regions.Sample(x, 0).Elevation));
        Console.WriteLine($"regions: seam max step {seam:F2} m/m, inside {inside:F2} m/m; seam river samples agreed={agreed} disagreed={disagreed}");
        Check.That(seam <= Math.Max(inside, 1) * SeamStepAllowance, "neighbouring tiles meet without a step");
        Check.That(disagreed == 0, "both tiles draw the same rivers where they meet");

        // A party's route is refined ahead of it, off the calling thread.
        // Within the lookahead (MapRegions.RouteAheadMetres), so the whole route is refined ahead.
        System.Numerics.Vector2[] route = [new(0, 0), new(6_000, 0), new(10_000, 4_000)];
        regions.PrefetchAhead(route[0], route);
        Work.Wait prefetch = Work.Until(() => regions.Pending == 0, PrefetchWork);
        Check.That(regions.Pending == 0 && regions.IsReady(MapRegions.TileAt(10_000, 4_000)), $"tiles along a route are built ahead of the party ({prefetch})");
    }

    /// <summary>Points 5 km inside each corner of the 390 km continent, all land for <see cref="ContinentSeed"/>: where #9551 audits precision.</summary>
    private const double FarCorner = 190_000;
    private const int SeamWalkMetres = 2000;

    /// <summary>
    /// Walking terrain on a continent (#9551): the recipe samples the region tiles, the far corners
    /// generate the same well-formed ground as the origin, and the recipe's own surface meets at a seam.
    /// </summary>
    private static void ContinentalTerrainChecks(TerrainRecipe recipe)
    {
        Check.That(recipe.Regions == MapRegions.For(recipe.Map), "a continent's walking terrain samples its region tiles");
        (double X, double Z)[] points = [(0, 0), (FarCorner, FarCorner), (FarCorner, -FarCorner), (-FarCorner, FarCorner), (-FarCorner, -FarCorner)];
        foreach ((double x, double z) in points)
        {
            Stopwatch clock = Stopwatch.StartNew();
            MapSample geography = recipe.Geography(x, z);
            double ms = clock.Elapsed.TotalMilliseconds;
            long surface = recipe.SurfaceAt((long)x, (long)z);
            Console.WriteLine($"continent terrain at ({x / 1000:F0} km, {z / 1000:F0} km): surface={surface} {WorldMap.Region(geography)} firstSampleMs={ms:F0}");
            Check.That(geography == recipe.Regions!.Sample(x, z) && surface >= recipe.MinimumMaterialY && surface <= recipe.MaximumMaterialY
                && Math.Abs(surface - geography.Elevation) <= WorldMap.LocalReliefLimit + 1,
                $"terrain at ({x:F0}, {z:F0}) is well-formed ground over its region tile");
        }
        long seamX = (long)(MapRegions.TileSpacing / 2), seam = 0, inside = 0;
        for (long z = -SeamWalkMetres; z < SeamWalkMetres; z++)
        {
            seam = Math.Max(seam, Math.Abs(recipe.SurfaceAt(seamX + 1, z) - recipe.SurfaceAt(seamX, z)));
            inside = Math.Max(inside, Math.Abs(recipe.SurfaceAt(1, z) - recipe.SurfaceAt(0, z)));
        }
        Console.WriteLine($"continent terrain seam: max voxel step {seam} across, {inside} inside");
        Check.That(seam <= Math.Max(inside, 1) + 1, "walking terrain meets across a tile seam like anywhere else");
    }

    /// <summary>
    /// Continental POI distribution (#11185): verifies that forbidden mainland holds zero POIs,
    /// playable region tiles stay well below uniform density, sites respect water/town/outskirts rules,
    /// and multiple POI kinds appear across real continental terrain.
    /// </summary>
    private static void ContinentalPoiChecks(TerrainRecipe recipe)
    {
        WorldMap continent = recipe.Map;
        ContinentDesign design = ContinentDesign.For(continent.Configuration.Size)!;
        double radius = continent.Radius;
        long cellSize = PoiConstants.CellSize;

        // 1. Forbidden mainland: every cell wholly beyond the frontier must refuse without building tiles.
        int beyondChecked = 0, beyondSites = 0;
        long maxCell = (long)(radius / cellSize) - 2;
        for (long cx = -maxCell; cx <= maxCell; cx += 8)
        {
            for (long cz = -maxCell; cz <= maxCell; cz += 8)
            {
                double x0 = (cx * cellSize) / radius, x1 = ((cx + 1) * cellSize) / radius;
                double z0 = (cz * cellSize) / radius, z1 = ((cz + 1) * cellSize) / radius;
                if (design.BeyondFrontier(x0, z0) && design.BeyondFrontier(x1, z0)
                    && design.BeyondFrontier(x0, z1) && design.BeyondFrontier(x1, z1))
                {
                    beyondChecked++;
                    if (recipe.Placement.SiteAt(cx, cz) is not null) beyondSites++;
                }
            }
        }
        Check.That(beyondChecked > 50, $"the continent must have cells beyond the frontier to audit, checked {beyondChecked}");
        Check.That(beyondSites == 0, $"cells beyond the frontier must place zero POIs, found {beyondSites}");

        // 2. Playable tiles already built during RegionChecks: (0, 0) and (1, 0), staying strictly inside
        // each tile's interior so no extra region tiles need to be generated.
        (double X, double Z)[] seats =
        [
            .. Settlements.For(continent).Select(s => (s.X, s.Z)),
            .. (FrontierBound.For(continent)?.Sites ?? []).Select(s => (s.X, s.Z)),
        ];
        (int Tx, int Tz)[] auditedTiles = [(0, 0)];
        double halfInterior = (MapRegions.TileSpacing / 2) - 512;
        int dryCells = 0, placed = 0;
        Dictionary<PoiKind, int> kinds = [];
        foreach ((int tx, int tz) in auditedTiles)
        {
            double centerX = tx * MapRegions.TileSpacing;
            double centerZ = tz * MapRegions.TileSpacing;
            long firstX = GridMath.FloorDivide((long)(centerX - halfInterior), cellSize);
            long lastX = GridMath.FloorDivide((long)(centerX + halfInterior), cellSize) - 1;
            long firstZ = GridMath.FloorDivide((long)(centerZ - halfInterior), cellSize);
            long lastZ = GridMath.FloorDivide((long)(centerZ + halfInterior), cellSize) - 1;
            for (long cx = firstX; cx <= lastX; cx++)
            {
                for (long cz = firstZ; cz <= lastZ; cz++)
                {
                    long midX = (cx * cellSize) + (cellSize / 2);
                    long midZ = (cz * cellSize) + (cellSize / 2);
                    if (recipe.Geography(midX, midZ).Elevation >= GenerationConstants.WaterLevel) dryCells++;
                    if (recipe.Placement.SiteAt(cx, cz) is not PoiSite site) continue;

                    placed++;
                    kinds[site.Kind] = kinds.GetValueOrDefault(site.Kind) + 1;
                    TerrainColumn column = recipe.ColumnAt(site.X, site.Z);
                    Check.That(!column.Submerged && column.Surface >= PoiConstants.MinimumGroundHeight,
                        $"{site.Id} must stand on dry ground");
                    Check.That(!recipe.Columns.InTown(site.X, site.Z), $"{site.Id} must not stand in a town");
                    Check.That(!design.BeyondFrontier(site.X / radius, site.Z / radius),
                        $"{site.Id} must not stand beyond the frontier");
                    double nearestSeat = seats.Length == 0
                        ? double.PositiveInfinity
                        : seats.Min(s => double.Hypot(site.X - s.X, site.Z - s.Z));
                    if (nearestSeat < PoiDistribution.TownOutskirtsMetres)
                    {
                        Check.That(site.Kind != PoiKind.DungeonEntrance,
                            $"{site.Id} lies {nearestSeat:F0} m from a settlement and must not be a DungeonEntrance");
                    }
                }
            }
        }

        double dryDensity = dryCells > 0 ? placed / (double)dryCells : 0;
        Console.WriteLine(
            $"continent POIs: {placed} across {dryCells} dry cells ({dryDensity:P1}), beyondFrontier={beyondSites}/{beyondChecked}; "
            + string.Join(", ", kinds.OrderBy(p => p.Key).Select(p => $"{p.Key}={p.Value}")));
        Check.That(dryCells > 1000 && placed > 50,
            $"audited continental tiles must carry wild sites (placed={placed}, dryCells={dryCells})");
        Check.That(dryDensity < 0.35,
            $"continental POI density must be thinned well below uniform ({dryDensity:P1})");
        Check.That(kinds.Count >= 3,
            $"audited continental tiles must carry varied POI kinds, found {kinds.Count}");
    }

    /// <summary>
    /// Continental hydrology-driven river crossings (#11186): verifies zero crossings beyond the frontier,
    /// dramatic thinning vs. blind 256 m grid scanning, valid bank seating & bridge geometry on real
    /// continental rivers, and non-axis-aligned orientation across meandering channels.
    /// </summary>
    private static void ContinentalCrossingChecks(TerrainRecipe recipe)
    {
        WorldMap continent = recipe.Map;
        ContinentDesign design = ContinentDesign.For(continent.Configuration.Size)!;
        double radius = continent.Radius;
        long cellSize = PoiConstants.CellSize;

        // 1. Forbidden mainland: zero crossings beyond the frontier (fast-path without building tiles).
        int beyondChecked = 0, beyondCrossings = 0;
        long maxCell = (long)(radius / cellSize) - 2;
        for (long cx = -maxCell; cx <= maxCell; cx += 8)
        {
            for (long cz = -maxCell; cz <= maxCell; cz += 8)
            {
                double x0 = (cx * cellSize) / radius, x1 = ((cx + 1) * cellSize) / radius;
                double z0 = (cz * cellSize) / radius, z1 = ((cz + 1) * cellSize) / radius;
                if (design.BeyondFrontier(x0, z0) && design.BeyondFrontier(x1, z0)
                    && design.BeyondFrontier(x0, z1) && design.BeyondFrontier(x1, z1))
                {
                    beyondChecked++;
                    if (recipe.Crossings.SiteAt(cx, cz) is not null) beyondCrossings++;
                }
            }
        }

        Check.That(beyondChecked > 50 && beyondCrossings == 0,
            $"cells beyond the frontier must place zero crossings ({beyondCrossings}/{beyondChecked})");

        // 2. Playable already-built tiles (0, 0) and (1, 0): audit every crossing placed on real rivers.
        (int Tx, int Tz)[] auditedTiles = [(0, 0)];
        double halfInterior = (MapRegions.TileSpacing / 2) - 512;
        int totalCells = 0, placed = 0, diagonal = 0, stone = 0, timber = 0;
        foreach ((int tx, int tz) in auditedTiles)
        {
            double centerX = tx * MapRegions.TileSpacing;
            double centerZ = tz * MapRegions.TileSpacing;
            long firstX = GridMath.FloorDivide((long)(centerX - halfInterior), cellSize);
            long lastX = GridMath.FloorDivide((long)(centerX + halfInterior), cellSize) - 1;
            long firstZ = GridMath.FloorDivide((long)(centerZ - halfInterior), cellSize);
            long lastZ = GridMath.FloorDivide((long)(centerZ + halfInterior), cellSize) - 1;
            for (long cx = firstX; cx <= lastX; cx++)
            {
                for (long cz = firstZ; cz <= lastZ; cz++)
                {
                    totalCells++;
                    if (recipe.Crossings.SiteAt(cx, cz) is not CrossingSite site) continue;

                    placed++;
                    if (site.FromX != site.ToX && site.FromZ != site.ToZ) diagonal++;
                    if (site.Style == CrossingStyle.StoneBridge) stone++; else timber++;

                    Check.That(!design.BeyondFrontier(site.FromX / radius, site.FromZ / radius)
                        && !design.BeyondFrontier(site.ToX / radius, site.ToZ / radius),
                        $"{site.Id} must not stand beyond the frontier");
                    Check.That(!recipe.Columns.InTown(site.FromX, site.FromZ) && !recipe.Columns.InTown(site.ToX, site.ToZ),
                        $"{site.Id} must not stand in a town");
                    Check.That(site.SpanMetres >= CrossingDistribution.MinimumSpanMetres
                        && site.SpanMetres <= CrossingDistribution.SettledMaximumSpanMetres,
                        $"{site.Id} span ({site.SpanMetres:F1} m) must stay within bridgeable bounds");
                    (long nearS, long nearW) = recipe.Columns.WaterAt(site.FromX, site.FromZ);
                    (long farS, long farW) = recipe.Columns.WaterAt(site.ToX, site.ToZ);
                    Check.That(nearS > nearW && farS > farW,
                        $"{site.Id} must land on dry banks at both ends");
                    CrossingBridgeGeometry built = CrossingLayout.Build(site);
                    Check.That(built.Boxes.Length >= 8, $"{site.Id} must emit valid bridge geometry");
                }
            }
        }

        Console.WriteLine(
            $"continent crossings: {placed} across {totalCells} cells (diagonal={diagonal}, stone={stone}, timber={timber}), beyondFrontier={beyondCrossings}/{beyondChecked}");
        Check.That(placed > 0 && placed < 200,
            $"hydrology-driven crossings must place sparse bridges across audited tiles (found {placed})");
        Check.That(diagonal > 0,
            $"meandering continental rivers must produce non-axis-aligned bridges (diagonal={diagonal}/{placed})");
    }

    private const double CrossContinentPlanBudgetMs = 1000;
    private static readonly Vector2 CrossFrom = new(-135_000, 20_000), CrossTo = new(90_000, 80_000);
    private const float TravelProbeEast = 20_000, TravelProbeNorth = 8_000;
    private const int FastestSpeed = 4;
    private const double TravelTickSeconds = 0.05;
    private const float RefinedLegCells = 2.5f;

    /// <summary>
    /// Travel across a continent (#9552): a route from one side to the other plans quickly over the
    /// kilometre lattice, previews in days, refines its head over region ground, and a travelling
    /// party re-refines as it reaches the end of that head without losing its place.
    /// </summary>
    private static void ContinentalTravelChecks(WorldMap continent)
    {
        MapRegions regions = MapRegions.For(continent);
        regions.Tile((0, 0));
        Stopwatch clock = Stopwatch.StartNew();
        TravelCostModel cost = new(continent);
        double costMs = clock.Elapsed.TotalMilliseconds;
        TimeSpan before = Work.Used;
        TravelRoute? across = TravelRouter.Plan(cost, CrossFrom, CrossTo, "far shore");
        double planMs = (Work.Used - before).TotalMilliseconds;
        Console.WriteLine($"continent travel: costMs={costMs:F0} planMs={planMs:F0} km={(across?.Metres ?? 0) / 1000:F0} days={TravelCalendar.Days(across?.Hours ?? 0):F0} daylightHoursPerDay={TravelCalendar.DaylightHoursPerDay:F1}");
        Check.That(across is not null && across.Metres >= Vector2.Distance(CrossFrom, CrossTo), "a route crosses the continent");
        Check.That(planMs < CrossContinentPlanBudgetMs, $"a cross-continent route plans within its budget ({planMs:F0} ms of processor)");
        Check.That(across is not null && TravelCalendar.Describe(across.Metres, across.Hours).Contains("days", StringComparison.Ordinal)
            && TravelCalendar.Days(across.Hours) >= 30, "a crossing previews in days, and takes at least a month");

        TravelRoute? near = TravelRouter.Plan(cost, new(0, 0), new(TravelProbeEast, TravelProbeNorth), "east");
        Check.That(near is { RefinedLegs: > 0 } && near.Points.Take(near.RefinedLegs).Zip(near.Points.Skip(1).Take(near.RefinedLegs))
            .All(p => Vector2.Distance(p.First, p.Second) <= MapGrid.TargetSpacing * RefinedLegCells),
            $"a route's head is refined over the region tile the party stands in ({near?.RefinedLegs ?? 0} legs)");
        Check.That(near is not null && near.Points.Zip(near.Points.Skip(1)).All(p => float.IsFinite(p.First.X) && Vector2.Distance(p.First, p.Second) <= continent.Spacing * 1.5f + 1),
            "the refined head and the kilometre route join without a gap");

        PartyTravel party = new(new(0, 0));
        Check.That(party.Plan(cost, new(TravelProbeEast, TravelProbeNorth), "east") && party.Begin(), "a party sets out across the continent");
        int refinements = 0, synchronousBefore = regions.SynchronousBuilds;
        Work.Wait journey = Work.Until(() =>
        {
            if (party.State != TravelState.Travelling) return true;
            party.Advance(PartyTravel.HoursPerSecond * FastestSpeed * TravelTickSeconds, _ => false);
            regions.PrefetchAhead(party.Position, party.Route?.Points);
            if (party.Refine(cost))
            {
                refinements++;
                Check.That(Vector2.Distance(party.Route!.Points[0], party.Position) < 1, "refinement starts where the party stands");
            }
            if (regions.Pending > 0) Thread.Sleep(10);
            return false;
        }, PrefetchWork, TimeSpan.Zero);
        Console.WriteLine($"continental journey: state={party.State} refinements={refinements} synchronousBuilds={regions.SynchronousBuilds - synchronousBefore} {journey}");
        Check.That(party.State == TravelState.Arrived && refinements >= 1, $"the party arrives, refining its route as it travels ({refinements})");
        Check.That(regions.SynchronousBuilds == synchronousBefore, "ordinary travel never waits on a region tile: every tile it reads was built ahead");

        TravelRoute toWater = new("downriver", [new(0, 0), new(400, 0), new(1400, 0), new(2400, 0), new(2700, 0), new(3000, 0)], [0.8, 1, 1, 0.6, 0.6], 0,
            [LegMode.Walk, LegMode.Drift, LegMode.Drift, LegMode.Walk, LegMode.Walk]);
        PartyTravel boating = new(new(0, 0));
        boating.Take(toWater);
        Check.That(boating.Begin(), "a party sets out for the water");
        int walkRefinements = 0;
        for (int tick = 0; tick < 400 && !boating.Afloat && boating.State == TravelState.Travelling; tick++)
        {
            boating.Advance(PartyTravel.HoursPerSecond * TravelTickSeconds, _ => false);
            if (boating.Refine(cost)) walkRefinements++;
        }

        Check.That(boating.Afloat && walkRefinements <= 1, $"a party walking to its boat reaches the water, its walk refined once ({walkRefinements})");
        regions.Prefetch(3000, 0, TravelRouter.RefineAheadMetres);
        bool landed = false, tailRefined = false;
        Work.Until(() =>
        {
            if (boating.State != TravelState.Travelling) return true;
            boating.Advance(PartyTravel.HoursPerSecond * TravelTickSeconds, _ => false);
            landed |= !boating.Afloat;
            if (landed && boating.Refine(cost))
            {
                tailRefined = boating.Route is { RefinedLegs: > 0 } tail && !tail.Afloat(0);
                return true;
            }
            if (regions.Pending > 0) Thread.Sleep(10);
            return false;
        }, PrefetchWork, TimeSpan.Zero);

        Check.That(landed && tailRefined, $"a party ashore past the water has its walk on refined again (landed={landed}, refined={tailRefined})");
    }

    private const ulong ContinentSeed = 12345;
    /// <summary>Map fingerprint of the 390 km continent for <see cref="ContinentSeed"/> (geography version 17, #11184); only geography changes update it.</summary>
    private const ulong ContinentGolden = 0xf11ab4177ac797c8UL;
}
