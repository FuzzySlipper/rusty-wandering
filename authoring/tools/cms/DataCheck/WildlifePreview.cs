using System.Globalization;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.Birds;
using CraftSurvive.Game.Modules.Wildlife;
using CraftSurvive.Game.Modules.WorldGen;
using RustyWorlds.Land;

/// <summary>
/// The wildlife preview (#10616): runs the product's own <see cref="WildlifeSeeding"/> over the golden seed's continent
/// (<c>continent/biome.u8</c>, <c>continent/water.u8</c>, <c>places.json</c>, <c>drainage.json</c>) and reads
/// <c>content/game/wildlife/kinds.json</c> and <c>content/game/birds/birds.json</c> through the product's own parsers,
/// so the Studio/CMS Wildlife map shows what the game would seed.
/// </summary>
internal static class WildlifePreview
{
    /// <summary>Matches <c>Towns.SanctuaryMetres</c>: no wildlife herd calls home inside a town's sanctuary.</summary>
    private const double SanctuaryMetres = 160;

    /// <summary>Viewport queries cap at this many regions along a side so a zoomed-out query stays bounded.</summary>
    private const int MaxViewportRegionsPerSide = 64;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class GoldenWorldData
    {
        internal ulong Seed { get; init; }
        internal double Size { get; init; }
        internal double Radius { get; init; }
        internal int GeneratorVersion { get; init; }
        internal int Pixels { get; init; }
        internal double MetresPerPixel { get; init; }
        internal required string[] Biomes { get; init; }
        internal required string[] BiomeColours { get; init; }
        internal required byte[] Biome { get; init; }
        internal required byte[] Water { get; init; }
        internal required (double X, double Z)[] Towns { get; init; }
        internal DrainageShape? Drainage { get; init; }
        internal Dictionary<int, RiverBank[]> RiverBankCache { get; } = [];

        internal MapBiome BiomeAt(double x, double z)
        {
            int px = Math.Clamp((int)Math.Floor((x + Radius) / MetresPerPixel), 0, Pixels - 1);
            int pz = Math.Clamp((int)Math.Floor((z + Radius) / MetresPerPixel), 0, Pixels - 1);
            byte raw = Biome[(pz * Pixels) + px];
            return Enum.IsDefined((MapBiome)raw) ? (MapBiome)raw : MapBiome.Sea;
        }

        internal bool Excluded(double x, double z)
        {
            double r2 = SanctuaryMetres * SanctuaryMetres;
            for (int i = 0; i < Towns.Length; i++)
            {
                double dx = Towns[i].X - x, dz = Towns[i].Z - z;
                if ((dx * dx) + (dz * dz) < r2) return true;
            }

            return false;
        }

        /// <summary>
        /// Gameplay-equivalent shaped, wet river banks in ascending reach order (#10616), matching <see cref="WildlifeModule"/>.
        /// </summary>
        internal IReadOnlyList<RiverBank> RiversIn(double minX, double minZ, double maxX, double maxZ)
        {
            if (Drainage is null) return [];
            return WildlifeRivers.RiversIn(Drainage.ReachesWithin(minX, minZ, maxX, maxZ), Drainage.Shaped, RiverBankCache, minX, minZ, maxX, maxZ);
        }
    }

    /// <summary>Matches the drainage's own seed for a world (<c>TerrainGeneratorContract.GeographyNoiseSeed</c>) for drainage.json fallback.</summary>
    private static ulong FallbackShapeSeed(ulong worldSeed) =>
        RiverNetwork.BendSeed(worldSeed ^ unchecked(17UL * 0x9e3779b97f4a7c15UL));

    private static GoldenWorldData LoadGolden(string golden, bool needRivers)
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(golden, "manifest.json")));
        JsonElement world = manifest.RootElement.GetProperty("world");
        JsonElement continent = manifest.RootElement.GetProperty("continent");
        ulong seed = world.GetProperty("seed").GetUInt64();
        double size = world.GetProperty("size").GetDouble();
        double radius = world.GetProperty("radius").GetDouble();
        int generatorVersion = world.TryGetProperty("generatorVersion", out JsonElement gv) && gv.ValueKind == JsonValueKind.Number ? gv.GetInt32() : 0;
        double drainageSpacing = world.TryGetProperty("drainageSpacing", out JsonElement ds) && ds.ValueKind == JsonValueKind.Number ? ds.GetDouble() : 250.0;
        int pixels = continent.GetProperty("pixels").GetInt32();
        double metresPerPixel = continent.GetProperty("metresPerPixel").GetDouble();
        string[] biomes = world.TryGetProperty("biomes", out JsonElement bEl)
            ? [.. bEl.EnumerateArray().Select(e => e.GetString() ?? "")]
            : Enum.GetNames<MapBiome>();
        string[] biomeColours = world.TryGetProperty("biomeColours", out JsonElement cEl)
            ? [.. cEl.EnumerateArray().Select(e => e.GetString() ?? "#6f6a62")]
            : [.. Enumerable.Repeat("#6f6a62", biomes.Length)];

        byte[] biome = File.ReadAllBytes(Path.Combine(golden, "continent", "biome.u8"));
        byte[] water = File.ReadAllBytes(Path.Combine(golden, "continent", "water.u8"));
        if (biome.Length != pixels * pixels) throw new InvalidDataException($"continent/biome.u8 length {biome.Length} does not match {pixels}x{pixels}.");
        if (water.Length != pixels * pixels) throw new InvalidDataException($"continent/water.u8 length {water.Length} does not match {pixels}x{pixels}.");

        List<(double X, double Z)> towns = [];
        string placesPath = Path.Combine(golden, "places.json");
        if (File.Exists(placesPath))
        {
            using JsonDocument places = JsonDocument.Parse(File.ReadAllText(placesPath));
            if (places.RootElement.TryGetProperty("towns", out JsonElement townsEl))
            {
                foreach (JsonElement town in townsEl.EnumerateArray())
                {
                    towns.Add((town.GetProperty("x").GetDouble(), town.GetProperty("z").GetDouble()));
                }
            }
        }

        DrainageShape? drainage = null;
        if (needRivers)
        {
            string shapePath = Path.Combine(golden, "drainage-shape.bin");
            string drainagePath = Path.Combine(golden, "drainage.json");
            if (File.Exists(shapePath))
            {
                drainage = DrainageShape.Read(shapePath);
            }
            else if (File.Exists(drainagePath))
            {
                drainage = LoadDrainageFromJson(drainagePath, drainageSpacing, FallbackShapeSeed(seed));
            }
        }

        return new GoldenWorldData
        {
            Seed = seed,
            Size = size,
            Radius = radius,
            GeneratorVersion = generatorVersion,
            Pixels = pixels,
            MetresPerPixel = metresPerPixel,
            Biomes = biomes,
            BiomeColours = biomeColours,
            Biome = biome,
            Water = water,
            Towns = [.. towns],
            Drainage = drainage,
        };
    }

    /// <summary>
    /// Fallback when an export or scratch fixture has <c>drainage.json</c> without <c>drainage-shape.bin</c>: parses lattice
    /// nodes and dry intervals (<c>dry: [from, to, ...]</c>) so reaches still go through <see cref="RiverShaping.Shape"/> and
    /// <see cref="WildlifeRivers.Banks"/> with dry stretches excluded.
    /// </summary>
    private static DrainageShape LoadDrainageFromJson(string drainagePath, double spacing, ulong shapeSeed)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(drainagePath));
        List<(int Id, RiverPoint[] Lattice)> reaches = [];
        if (doc.RootElement.TryGetProperty("reaches", out JsonElement reachesEl))
        {
            int fallbackId = 0;
            foreach (JsonElement reach in reachesEl.EnumerateArray())
            {
                int id = reach.TryGetProperty("id", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.Number ? idEl.GetInt32() : fallbackId;
                fallbackId++;
                if (!reach.TryGetProperty("points", out JsonElement ptsEl)) continue;
                double halfWidth = reach.TryGetProperty("width", out JsonElement wEl) && wEl.ValueKind == JsonValueKind.Number
                    ? wEl.GetDouble() / 2.0
                    : 2.0;
                double[] pts = [.. ptsEl.EnumerateArray().Select(p => p.GetDouble())];
                int nodeCount = pts.Length / 2;
                if (nodeCount < 2) continue;
                bool[] dry = new bool[nodeCount];
                if (reach.TryGetProperty("dry", out JsonElement dryEl) && dryEl.ValueKind == JsonValueKind.Array)
                {
                    int[] spans = [.. dryEl.EnumerateArray().Select(e => e.GetInt32())];
                    for (int s = 0; s + 1 < spans.Length; s += 2)
                    {
                        int from = Math.Clamp(spans[s], 0, nodeCount);
                        int to = Math.Clamp(spans[s + 1], 0, nodeCount);
                        for (int k = from; k < to; k++) dry[k] = true;
                    }
                }

                RiverPoint[] nodes = new RiverPoint[nodeCount];
                for (int k = 0; k < nodeCount; k++)
                {
                    nodes[k] = new RiverPoint(pts[k * 2], pts[(k * 2) + 1], GenerationConstants.WaterLevel, halfWidth, 0, dry[k] ? 0 : 1);
                }

                reaches.Add((id, nodes));
            }
        }

        return DrainageShape.FromLattice(spacing, shapeSeed, reaches);
    }

    /// <summary>Computes approximate distance to sea (in metres) for every pixel via 4-connected BFS.</summary>
    private static float[] SeaDistanceMetres(byte[] water, int pixels, double metresPerPixel)
    {
        int total = pixels * pixels;
        int[] steps = new int[total];
        Array.Fill(steps, -1);
        int[] queue = new int[total];
        int head = 0, tail = 0;
        for (int i = 0; i < total; i++)
        {
            if (water[i] == 1)
            {
                steps[i] = 0;
                queue[tail++] = i;
            }
        }

        while (head < tail)
        {
            int cur = queue[head++];
            int cx = cur % pixels, cy = cur / pixels;
            int nextStep = steps[cur] + 1;
            if (cx > 0 && steps[cur - 1] < 0) { steps[cur - 1] = nextStep; queue[tail++] = cur - 1; }
            if (cx + 1 < pixels && steps[cur + 1] < 0) { steps[cur + 1] = nextStep; queue[tail++] = cur + 1; }
            if (cy > 0 && steps[cur - pixels] < 0) { steps[cur - pixels] = nextStep; queue[tail++] = cur - pixels; }
            if (cy + 1 < pixels && steps[cur + pixels] < 0) { steps[cur + pixels] = nextStep; queue[tail++] = cur + pixels; }
        }

        float[] metres = new float[total];
        float stepM = (float)metresPerPixel;
        for (int i = 0; i < total; i++) metres[i] = steps[i] < 0 ? float.PositiveInfinity : steps[i] * stepM;
        return metres;
    }

    private static string HexColour(uint srgb) => string.Create(CultureInfo.InvariantCulture, $"#{srgb & 0xFFFFFF:x6}");

    private static string PrettyId(string id)
    {
        if (string.IsNullOrEmpty(id)) return id;
        return char.ToUpperInvariant(id[0]) + id[1..].Replace('-', ' ');
    }

    private static string PressedName(PressedResponse pressed) => pressed switch
    {
        PressedResponse.Flee => "flee",
        PressedResponse.Stand => "stand",
        PressedResponse.DisplayCharge => "display-charge",
        PressedResponse.Hunt => "hunt",
        PressedResponse.Hunker => "hunker",
        PressedResponse.TakeToWater => "take-to-water",
        _ => pressed.ToString().ToLowerInvariant(),
    };

    internal static string Run(WildlifeCatalog wildlife, BirdCatalog birds, PartyCatalog parties, string golden)
    {
        double regionMetres = wildlife.Placement.RegionMetres;
        GoldenWorldData world = LoadGolden(golden, needRivers: true);
        int pixels = world.Pixels;
        double pixelKm2 = (world.MetresPerPixel / 1000.0) * (world.MetresPerPixel / 1000.0);

        WildlifeKind[] overworldKinds = [.. wildlife.Kinds.Where(k => k.Population.HerdsPerSquareKilometre > 0 || k.Habitat.Count > 0)];
        WildlifeKind[] neutralKinds = [.. overworldKinds.Where(k => k.Pressed != PressedResponse.Hunt)];
        WildlifeKind[] hostileKinds = [.. overworldKinds.Where(k => k.Pressed == PressedResponse.Hunt)];
        HashSet<string> hostileIds = [.. hostileKinds.Select(k => k.Id)];
        Dictionary<string, WildlifeKind> kindById = overworldKinds.ToDictionary(k => k.Id);

        // Biome area & sea distance for birds.
        float[] seaDist = SeaDistanceMetres(world.Water, pixels, world.MetresPerPixel);
        MapBiome[] allBiomes = Enum.GetValues<MapBiome>();
        int biomeCount = allBiomes.Length;
        int[] biomePixels = new int[biomeCount];
        int landPixels = 0;
        double neutralOnlyKm2 = 0, hostileOnlyKm2 = 0, overlapKm2 = 0, emptyKm2 = 0;

        bool[] biomeHasNeutral = new bool[biomeCount];
        bool[] biomeHasHostile = new bool[biomeCount];
        foreach (MapBiome b in allBiomes)
        {
            biomeHasNeutral[(int)b] = neutralKinds.Any(k => k.HabitatWeight(b) > 0);
            biomeHasHostile[(int)b] = hostileKinds.Any(k => k.HabitatWeight(b) > 0);
        }

        Dictionary<string, double> kindCountryKm2 = overworldKinds.ToDictionary(k => k.Id, _ => 0.0);
        Dictionary<string, double> kindWeightedKm2 = overworldKinds.ToDictionary(k => k.Id, _ => 0.0);
        Dictionary<string, double> birdCountryKm2 = [];
        foreach (BirdKind bk in birds.Kinds) birdCountryKm2[bk.Id] = 0;
        foreach (PartyKind pk in parties.Kinds) birdCountryKm2[pk.Id] = 0;

        for (int i = 0; i < world.Biome.Length; i++)
        {
            int bi = world.Biome[i];
            if (bi < biomeCount) biomePixels[bi]++;
            if (world.Water[i] == 1 || bi == (int)MapBiome.Sea) continue;
            landPixels++;
            MapBiome mb = (MapBiome)bi;
            bool n = biomeHasNeutral[bi], h = biomeHasHostile[bi];
            if (n && h) overlapKm2 += pixelKm2;
            else if (n) neutralOnlyKm2 += pixelKm2;
            else if (h) hostileOnlyKm2 += pixelKm2;
            else emptyKm2 += pixelKm2;

            foreach (WildlifeKind k in overworldKinds)
            {
                double w = k.HabitatWeight(mb);
                if (w > 0)
                {
                    kindCountryKm2[k.Id] += pixelKm2;
                    kindWeightedKm2[k.Id] += pixelKm2 * w;
                }
            }

            float distToSea = seaDist[i];
            foreach (BirdKind bk in birds.Kinds)
            {
                if (bk.Habitat.GetValueOrDefault(mb) > 0 && (bk.Sea is null || distToSea <= bk.Sea.WithinMetres))
                    birdCountryKm2[bk.Id] += pixelKm2;
            }

            foreach (PartyKind pk in parties.Kinds)
            {
                if (pk.Habitat.GetValueOrDefault(mb) > 0) birdCountryKm2[pk.Id] += pixelKm2;
            }
        }

        // Seed every land region on the golden seed with the product's exact WildlifeSeeding.Seed.
        int minRx = (int)Math.Floor(-world.Radius / regionMetres);
        int maxRx = (int)Math.Floor((world.Radius - 1) / regionMetres);
        int minRz = minRx, maxRz = maxRx;

        Dictionary<string, int> seededHerds = overworldKinds.ToDictionary(k => k.Id, _ => 0);
        Dictionary<string, int> seededAnimals = overworldKinds.ToDictionary(k => k.Id, _ => 0);
        Dictionary<string, Dictionary<MapBiome, int>> seededByBiome = overworldKinds.ToDictionary(k => k.Id, _ => new Dictionary<MapBiome, int>());
        int[] biomeNeutralHerds = new int[biomeCount];
        int[] biomeHostileHerds = new int[biomeCount];
        JsonArray hostileHomes = [];

        Func<double, double, MapBiome> biomeAt = world.BiomeAt;
        Func<double, double, bool> excluded = world.Excluded;
        Func<double, double, double, double, IReadOnlyList<RiverBank>>? riversIn = world.Drainage is null ? null : world.RiversIn;

        int totalNeutralHerds = 0, totalNeutralAnimals = 0, totalHostileHerds = 0, totalHostileAnimals = 0;

        for (int rz = minRz; rz <= maxRz; rz++)
        {
            double z0 = rz * regionMetres;
            for (int rx = minRx; rx <= maxRx; rx++)
            {
                double x0 = rx * regionMetres;
                // Quick land check on the region's 4 corners + centre before calling Seed.
                if (biomeAt(x0 + (regionMetres * 0.5), z0 + (regionMetres * 0.5)) == MapBiome.Sea
                    && biomeAt(x0 + 1, z0 + 1) == MapBiome.Sea
                    && biomeAt(x0 + regionMetres - 1, z0 + 1) == MapBiome.Sea
                    && biomeAt(x0 + 1, z0 + regionMetres - 1) == MapBiome.Sea
                    && biomeAt(x0 + regionMetres - 1, z0 + regionMetres - 1) == MapBiome.Sea)
                {
                    continue;
                }

                RegionPopulation pop = WildlifeSeeding.Seed(new WildlifeRegion(rx, rz), world.Seed, wildlife, biomeAt, excluded, riversIn);
                foreach (HerdRecord herd in pop.Herds)
                {
                    seededHerds[herd.KindId]++;
                    seededAnimals[herd.KindId] += herd.Founding;
                    MapBiome atBiome = biomeAt(herd.Home.X, herd.Home.Y);
                    Dictionary<MapBiome, int> perBiome = seededByBiome[herd.KindId];
                    perBiome[atBiome] = perBiome.GetValueOrDefault(atBiome) + 1;
                    bool isHostile = hostileIds.Contains(herd.KindId);
                    if (isHostile)
                    {
                        biomeHostileHerds[(int)atBiome]++;
                        totalHostileHerds++;
                        totalHostileAnimals += herd.Founding;
                        WildlifeKind kind = kindById[herd.KindId];
                        hostileHomes.Add(new JsonObject
                        {
                            ["key"] = herd.Key,
                            ["kindId"] = herd.KindId,
                            ["x"] = Math.Round(herd.Home.X, 1),
                            ["z"] = Math.Round(herd.Home.Y, 1),
                            ["founding"] = herd.Founding,
                            ["rangeMetres"] = kind.Population.RangeMetres,
                            ["biome"] = atBiome.ToString(),
                        });
                    }
                    else
                    {
                        biomeNeutralHerds[(int)atBiome]++;
                        totalNeutralHerds++;
                        totalNeutralAnimals += herd.Founding;
                    }
                }
            }
        }

        // Build kinds array.
        JsonArray kindsJson = [];
        foreach (WildlifeKind k in overworldKinds)
        {
            kindsJson.Add(new JsonObject
            {
                ["id"] = k.Id,
                ["name"] = k.Name,
                ["group"] = k.Pressed == PressedResponse.Hunt ? "hostile" : "neutral",
                ["pressed"] = PressedName(k.Pressed),
                ["riverBound"] = k.Pressed == PressedResponse.TakeToWater,
                ["colour"] = HexColour(k.Body.SrgbColour),
                ["habitat"] = new JsonObject(k.Habitat.OrderByDescending(p => p.Value).Select(p => KeyValuePair.Create(p.Key.ToString(), (JsonNode?)p.Value))),
                ["social"] = new JsonObject
                {
                    ["shape"] = k.Social.ToString().ToLowerInvariant(),
                    ["min"] = k.GroupMinimum,
                    ["max"] = k.GroupMaximum,
                },
                ["population"] = new JsonObject
                {
                    ["herdsPerKm2"] = k.Population.HerdsPerSquareKilometre,
                    ["rangeMetres"] = k.Population.RangeMetres,
                    ["recoveryDays"] = k.Population.RecoveryDays,
                },
                ["schedule"] = k.Schedule.Name,
                ["seededHerds"] = seededHerds[k.Id],
                ["seededAnimals"] = seededAnimals[k.Id],
                ["countryKm2"] = Math.Round(kindCountryKm2[k.Id], 1),
                ["weightedKm2"] = Math.Round(kindWeightedKm2[k.Id], 1),
                ["byBiome"] = new JsonObject(seededByBiome[k.Id].OrderByDescending(p => p.Value).Select(p => KeyValuePair.Create(p.Key.ToString(), (JsonNode?)p.Value))),
            });
        }

        // Build birds array (sky flights + ground parties).
        JsonArray birdsJson = [];
        foreach (BirdKind bk in birds.Kinds)
        {
            birdsJson.Add(new JsonObject
            {
                ["id"] = bk.Id,
                ["name"] = PrettyId(bk.Id),
                ["group"] = "birds",
                ["kind"] = "sky",
                ["habitat"] = new JsonObject(bk.Habitat.OrderByDescending(p => p.Value).Select(p => KeyValuePair.Create(p.Key.ToString(), (JsonNode?)p.Value))),
                ["seasons"] = new JsonArray([.. bk.Seasons.Select(s => (JsonNode)s.ToString())]),
                ["hours"] = new JsonArray(bk.Hours.Least, bk.Hours.Most),
                ["seaWithinMetres"] = bk.Sea?.WithinMetres,
                ["flockMin"] = bk.Flock.Least,
                ["flockMax"] = bk.Flock.Most,
                ["countryKm2"] = Math.Round(birdCountryKm2[bk.Id], 1),
            });
        }

        foreach (PartyKind pk in parties.Kinds)
        {
            birdsJson.Add(new JsonObject
            {
                ["id"] = pk.Id,
                ["name"] = PrettyId(pk.Id),
                ["group"] = "birds",
                ["kind"] = "ground",
                ["habitat"] = new JsonObject(pk.Habitat.OrderByDescending(p => p.Value).Select(p => KeyValuePair.Create(p.Key.ToString(), (JsonNode?)p.Value))),
                ["seasons"] = new JsonArray([.. pk.Seasons.Select(s => (JsonNode)s.ToString())]),
                ["hours"] = new JsonArray(pk.Hours.Least, pk.Hours.Most),
                ["seaWithinMetres"] = null,
                ["flockMin"] = pk.Least,
                ["flockMax"] = pk.Most,
                ["countryKm2"] = Math.Round(birdCountryKm2[pk.Id], 1),
            });
        }

        // Underground roster (cave hunters, cave ambient, fog foes, ruin life).
        Dictionary<string, (string Layer, string Site)> ruinByKind = wildlife.RuinLife.Kinds.ToDictionary(r => r.Kind, r => (r.Layer.ToString().ToLowerInvariant(), r.Site.ToString().ToLowerInvariant()));
        JsonArray undergroundJson = [];
        foreach (WildlifeKind k in wildlife.Kinds.Where(k => k.Population.HerdsPerSquareKilometre <= 0 && k.Habitat.Count == 0))
        {
            string category;
            string lives;
            if (k.Cave is { } cave)
            {
                category = "cave-hostile";
                lives = cave.Lives.ToString();
            }
            else if (k.Hunt?.Fog is not null)
            {
                category = "fog";
                lives = "foul-sump";
            }
            else if (ruinByKind.TryGetValue(k.Id, out var ruinInfo))
            {
                category = "ruin";
                lives = $"{ruinInfo.Layer} ({ruinInfo.Site})";
            }
            else
            {
                category = "other";
                lives = "special";
            }

            undergroundJson.Add(new JsonObject
            {
                ["id"] = k.Id,
                ["name"] = k.Name,
                ["category"] = category,
                ["lives"] = lives,
                ["groupMin"] = k.GroupMinimum,
                ["groupMax"] = k.GroupMaximum,
                ["colour"] = HexColour(k.Body.SrgbColour),
            });
        }

        foreach (CaveAmbientKind ca in wildlife.CaveAmbient)
        {
            undergroundJson.Add(new JsonObject
            {
                ["id"] = ca.Id,
                ["name"] = ca.Name,
                ["category"] = "cave-ambient",
                ["lives"] = ca.Cave.Lives.ToString(),
                ["groupMin"] = ca.GroupMinimum,
                ["groupMax"] = ca.GroupMaximum,
                ["colour"] = HexColour(ca.Body.SrgbColour),
            });
        }

        // Per-biome chart rows.
        double landKm2 = landPixels * pixelKm2;
        JsonArray biomesJson = [];
        foreach (MapBiome b in allBiomes)
        {
            int bi = (int)b;
            double areaKm2 = biomePixels[bi] * pixelKm2;
            string[] nKinds = [.. neutralKinds.Where(k => k.HabitatWeight(b) > 0).Select(k => k.Id)];
            string[] hKinds = [.. hostileKinds.Where(k => k.HabitatWeight(b) > 0).Select(k => k.Id)];
            string[] bKinds = [.. birds.Kinds.Where(k => k.Habitat.GetValueOrDefault(b) > 0).Select(k => k.Id).Concat(parties.Kinds.Where(k => k.Habitat.GetValueOrDefault(b) > 0).Select(k => k.Id))];
            double nDensity = neutralKinds.Sum(k => k.Population.HerdsPerSquareKilometre * k.HabitatWeight(b));
            double hDensity = hostileKinds.Sum(k => k.Population.HerdsPerSquareKilometre * k.HabitatWeight(b));
            string status = b == MapBiome.Sea
                ? "sea"
                : nKinds.Length > 0 && hKinds.Length > 0 ? "overlap"
                : nKinds.Length > 0 ? "neutral"
                : hKinds.Length > 0 ? "hostile"
                : "empty";

            biomesJson.Add(new JsonObject
            {
                ["index"] = bi,
                ["name"] = b.ToString(),
                ["colour"] = bi < world.BiomeColours.Length ? world.BiomeColours[bi] : "#6f6a62",
                ["areaKm2"] = Math.Round(areaKm2, 1),
                ["landShare"] = b == MapBiome.Sea || landKm2 <= 0 ? 0 : Math.Round(areaKm2 / landKm2, 4),
                ["status"] = status,
                ["neutralKinds"] = new JsonArray([.. nKinds.Select(id => (JsonNode)id)]),
                ["hostileKinds"] = new JsonArray([.. hKinds.Select(id => (JsonNode)id)]),
                ["birdKinds"] = new JsonArray([.. bKinds.Select(id => (JsonNode)id)]),
                ["neutralDensity"] = Math.Round(nDensity, 4),
                ["hostileDensity"] = Math.Round(hDensity, 4),
                ["seededNeutralHerds"] = biomeNeutralHerds[bi],
                ["seededHostileHerds"] = biomeHostileHerds[bi],
            });
        }

        JsonObject result = new()
        {
            ["world"] = new JsonObject
            {
                ["seed"] = world.Seed,
                ["size"] = world.Size,
                ["radius"] = world.Radius,
                ["generatorVersion"] = world.GeneratorVersion,
                ["pixels"] = world.Pixels,
                ["metresPerPixel"] = world.MetresPerPixel,
            },
            ["placement"] = new JsonObject
            {
                ["regionMetres"] = wildlife.Placement.RegionMetres,
                ["biomeSamplesPerSide"] = wildlife.Placement.BiomeSamplesPerSide,
                ["sanctuaryMetres"] = SanctuaryMetres,
                ["riverRegions"] = world.Drainage?.ReachCount ?? 0,
            },
            ["summary"] = new JsonObject
            {
                ["landKm2"] = Math.Round(landKm2, 1),
                ["neutralOnlyKm2"] = Math.Round(neutralOnlyKm2, 1),
                ["hostileOnlyKm2"] = Math.Round(hostileOnlyKm2, 1),
                ["overlapKm2"] = Math.Round(overlapKm2, 1),
                ["emptyKm2"] = Math.Round(emptyKm2, 1),
                ["totalNeutralHerds"] = totalNeutralHerds,
                ["totalNeutralAnimals"] = totalNeutralAnimals,
                ["totalHostileHerds"] = totalHostileHerds,
                ["totalHostileAnimals"] = totalHostileAnimals,
            },
            ["kinds"] = kindsJson,
            ["birds"] = birdsJson,
            ["underground"] = undergroundJson,
            ["biomes"] = biomesJson,
            ["hostileHomes"] = hostileHomes,
        };
        return result.ToJsonString(JsonOptions);
    }

    /// <summary>Seeds exact herds (both neutral and hostile) in a world-coordinate viewport rectangle.</summary>
    internal static string HerdsInBox(WildlifeCatalog wildlife, string golden, double minX, double minZ, double maxX, double maxZ)
    {
        double regionMetres = wildlife.Placement.RegionMetres;
        if (maxX < minX) (minX, maxX) = (maxX, minX);
        if (maxZ < minZ) (minZ, maxZ) = (maxZ, minZ);
        GoldenWorldData world = LoadGolden(golden, needRivers: true);

        int rMinX = Math.Max((int)Math.Floor(-world.Radius / regionMetres), (int)Math.Floor(minX / regionMetres));
        int rMaxX = Math.Min((int)Math.Floor((world.Radius - 1) / regionMetres), (int)Math.Floor(maxX / regionMetres));
        int rMinZ = Math.Max((int)Math.Floor(-world.Radius / regionMetres), (int)Math.Floor(minZ / regionMetres));
        int rMaxZ = Math.Min((int)Math.Floor((world.Radius - 1) / regionMetres), (int)Math.Floor(maxZ / regionMetres));

        bool truncated = false;
        if (rMaxX - rMinX + 1 > MaxViewportRegionsPerSide)
        {
            int mid = (rMinX + rMaxX) / 2;
            rMinX = mid - (MaxViewportRegionsPerSide / 2);
            rMaxX = rMinX + MaxViewportRegionsPerSide - 1;
            truncated = true;
        }

        if (rMaxZ - rMinZ + 1 > MaxViewportRegionsPerSide)
        {
            int mid = (rMinZ + rMaxZ) / 2;
            rMinZ = mid - (MaxViewportRegionsPerSide / 2);
            rMaxZ = rMinZ + MaxViewportRegionsPerSide - 1;
            truncated = true;
        }

        Dictionary<string, WildlifeKind> kindById = wildlife.Kinds.ToDictionary(k => k.Id);
        Func<double, double, MapBiome> biomeAt = world.BiomeAt;
        Func<double, double, bool> excluded = world.Excluded;
        Func<double, double, double, double, IReadOnlyList<RiverBank>>? riversIn = world.Drainage is null ? null : world.RiversIn;

        JsonArray herds = [];
        int regions = 0;
        for (int rz = rMinZ; rz <= rMaxZ; rz++)
        {
            for (int rx = rMinX; rx <= rMaxX; rx++)
            {
                regions++;
                RegionPopulation pop = WildlifeSeeding.Seed(new WildlifeRegion(rx, rz), world.Seed, wildlife, biomeAt, excluded, riversIn);
                foreach (HerdRecord herd in pop.Herds)
                {
                    if (herd.Home.X < minX || herd.Home.X > maxX || herd.Home.Y < minZ || herd.Home.Y > maxZ) continue;
                    WildlifeKind kind = kindById[herd.KindId];
                    herds.Add(new JsonObject
                    {
                        ["key"] = herd.Key,
                        ["kindId"] = herd.KindId,
                        ["group"] = kind.Pressed == PressedResponse.Hunt ? "hostile" : "neutral",
                        ["x"] = Math.Round(herd.Home.X, 1),
                        ["z"] = Math.Round(herd.Home.Y, 1),
                        ["founding"] = herd.Founding,
                        ["rangeMetres"] = kind.Population.RangeMetres,
                        ["biome"] = biomeAt(herd.Home.X, herd.Home.Y).ToString(),
                    });
                }
            }
        }

        JsonObject result = new()
        {
            ["regions"] = regions,
            ["truncated"] = truncated,
            ["herds"] = herds,
        };
        return result.ToJsonString(JsonOptions);
    }
}
