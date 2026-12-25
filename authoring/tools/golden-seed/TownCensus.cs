using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// The towns as the game lays them (#11404), for the census and the CMS Towns page: each settlement's key, kind and grid, the
/// block in each cell and its level, the largest step between two blocks, how far the water's edge stands from the waterfront the
/// measured shore set, how far the pad stays from a canyon's walls, and the pieces that stand over water or off the pad. Sites passed
/// over or with no plan are listed with why. Each town also gets its pieces as the game stands them and a patch of the walked ground
/// and water about it (1 m), so the CMS draws the town on its real ground without a running game.
/// </summary>
internal static class TownCensus
{
    /// <summary>How far past the pad's apron the ground patch reaches (m), and its sample step (m).</summary>
    private const double MarginMetres = 40, PatchStepMetres = 1;

    /// <summary>How far either side of the waterfront the water's edge is looked for (m), and the step it is looked for at.</summary>
    private const double ShoreSearchMetres = 40, ShoreStepMetres = 0.25;

    /// <summary>The pad is read for canyons on a grid of this step (m).</summary>
    private const double PadStepMetres = 4;

    /// <summary>Water shallower than this (m) is wet ground, not water a piece stands over.</summary>
    private const double WetMetres = 0.05;

    internal static string CacheKey(TerrainConfiguration configuration) => LayerCache.Hash(string.Create(CultureInfo.InvariantCulture,
        $"towns|{configuration.Seed}|{configuration.Size}|{configuration.GeneratorVersion}|{GoldenSeedSource.TownsStamp:x16}"));

    internal static bool TryReuse(string cacheKey, string output, string? cacheRoot, Action<string> log)
    {
        string folder = Path.Combine(output, "towns");
        if (MatchesDirectory(folder, cacheKey))
        {
            log($"towns: warm hit ({cacheKey}), reusing existing {folder}");
            return true;
        }

        if (!string.IsNullOrEmpty(cacheRoot))
        {
            string cached = Path.Combine(cacheRoot, "towns", cacheKey);
            if (File.Exists(Path.Combine(cached, LayerCache.CompleteMarker)) && MatchesDirectory(cached, cacheKey))
            {
                LayerCache.CopyDirectory(cached, folder);
                log($"towns: reused from cache ({cacheKey}) into {folder}");
                return true;
            }
        }

        return false;
    }

    private static bool MatchesDirectory(string folder, string expectedKey)
    {
        string indexPath = Path.Combine(folder, "index.json");
        if (!File.Exists(indexPath) || !File.Exists(Path.Combine(folder, "census.txt"))) return false;
        try
        {
            JsonObject? index = JsonNode.Parse(File.ReadAllText(indexPath))?.AsObject();
            if (index?["cacheKey"]?.GetValue<string>() != expectedKey) return false;
            foreach (JsonNode? town in index["towns"]?.AsArray() ?? [])
            {
                string? slug = town?["slug"]?.GetValue<string>();
                if (string.IsNullOrEmpty(slug)) return false;
                if (!File.Exists(Path.Combine(folder, slug + ".json"))
                    || !File.Exists(Path.Combine(folder, slug + ".ground.f32"))
                    || !File.Exists(Path.Combine(folder, slug + ".water.f32")))
                    return false;
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static int Run(WorldMap map, TerrainRecipe recipe, TownContent content, string output, Action<string> log, string? cacheRoot = null, string? cacheKey = null)
    {
        cacheKey ??= CacheKey(map.Configuration);
        string folder = Path.Combine(output, "towns");
        Directory.CreateDirectory(folder);
        foreach (string stale in Directory.EnumerateFiles(folder)) File.Delete(stale);
        MapRegions regions = MapRegions.For(map);
        double GroundAt(double x, double z) => recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)) + TerrainConstants.GroundTopFace;
        double SurfaceAt(double x, double z) => recipe.WaterSurfaceAt((long)Math.Floor(x), (long)Math.Floor(z));
        double DepthAt(double x, double z) => SurfaceAt(x, z) - recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z));

        StringBuilder census = new();
        JsonArray towns = [], rejected = [];
        void Line(string text)
        {
            census.AppendLine(text);
            log(text);
        }

        // Every walked place (#11452): the ports, towns and hold, then the further ports and villages of the settled land.
        // Timed as a world's start lays them (MapRegions.PrepareArrival): the towns, the settled land, then the rest seated.
        System.Diagnostics.Stopwatch seating = System.Diagnostics.Stopwatch.StartNew();
        Settlements.For(map);
        double townSeconds = seating.Elapsed.TotalSeconds;
        SettledLand.Country(map);
        double landSeconds = seating.Elapsed.TotalSeconds - townSeconds;
        IReadOnlyList<Settlement> walked = Settlements.Walked(map);
        double restSeconds = seating.Elapsed.TotalSeconds - townSeconds - landSeconds;
        log(string.Create(CultureInfo.InvariantCulture, $"{walked.Count} walked places ({string.Join(", ", walked.GroupBy(s => s.Kind).Select(g => $"{g.Count()} {g.Key}"))}) seated in {seating.Elapsed.TotalSeconds:F1} s: towns {townSeconds:F1} s, settled land {landSeconds:F1} s, villages and further ports {restSeconds:F1} s"));
        foreach (Settlement settlement in walked)
        {
            TownGround ground = settlement.Ground;
            TownGrid grid = ground.Grid;
            (int nominalColumns, int nominalRows) = TownGround.Sized(settlement.Kind, settlement.Key);
            string slug = settlement.Name.ToLowerInvariant().Replace(' ', '-');
            if (TownSite.For(settlement, content, GroundAt, DepthAt) is not TownSite site)
            {
                rejected.Add(new JsonObject { ["name"] = settlement.Name, ["kind"] = settlement.Kind.ToString(), ["x"] = Math.Round(settlement.X), ["z"] = Math.Round(settlement.Z), ["why"] = "no plan is laid for its kind" });
                Line($"{settlement.Name} ({settlement.Kind}): no town, no plan is laid for its kind");
                continue;
            }

            TownPlan plan = site.Plan;
            double drawn = TownStanding.Drawn(ground, GroundAt);
            IReadOnlyList<StoodPiece> pieces = TownStanding.Pieces(site, content.Kit, drawn), edges = TownStanding.Edges(site, content.Kit, drawn);

            double largest = grid.LargestStep;

            // Each cell's swaps (#11407): for every block it may swap to, the town's pieces that swap takes away (by their index in
            // its pieces) and the ones it stands, so the CMS shows the town before and after without laying it again.
            Dictionary<(int, int), JsonArray> swaps = [];
            string Identity(StoodPiece piece) => string.Create(CultureInfo.InvariantCulture,
                $"{piece.Kit.Key}@{piece.Origin.X:F2},{piece.Origin.Y:F2},{piece.Origin.Z:F2}/{piece.Turn.Y:F3},{piece.Turn.W:F3}");
            Dictionary<string, int> stoodAt = [];
            for (int stood = 0; stood < pieces.Count; stood++) stoodAt.TryAdd(Identity(pieces[stood]), stood);
            foreach ((int column, int row, PlanCell _) in plan.All())
                foreach (string choice in TownDevelopment.Choices(plan, content, column, row))
                {
                    TownSite grown = TownSite.For(settlement, content, GroundAt, DepthAt, [new TownSwap(column, row, choice, 0)])!;
                    IReadOnlyList<StoodPiece> after = TownStanding.Pieces(grown, content.Kit, drawn);
                    HashSet<string> standing = [.. after.Select(Identity)];
                    if (!swaps.TryGetValue((column, row), out JsonArray? choices)) swaps[(column, row)] = choices = [];
                    choices.Add(new JsonObject
                    {
                        ["variant"] = choice, ["block"] = PlanCell.Parse(choice).Block, ["role"] = content.Variants[choice].Role,
                        ["removed"] = new JsonArray([.. pieces.Select((piece, at) => (piece, at)).Where(entry => !standing.Contains(Identity(entry.piece))).Select(entry => (JsonNode)entry.at)]),
                        ["added"] = new JsonArray([.. after.Where(piece => !stoodAt.ContainsKey(Identity(piece))).Select(piece => (JsonNode)Stood(piece))]),
                    });
                }

            // The water's edge against the waterfront, along the middle of each row: + a dry strip past the quay, - water on the grid.
            JsonArray shore = [];
            for (int row = 0; row < grid.Rows; row++)
            {
                double across = grid.AcrossMin + ((row + .5) * TownGround.BlockMetres);
                double? edge = null;
                for (double along = TownGround.Waterfront - ShoreSearchMetres; along <= TownGround.Waterfront + ShoreSearchMetres; along += ShoreStepMetres)
                {
                    (double x, double z) = ground.World(along, across);
                    if (DepthAt(x, z) > WetMetres)
                    {
                        edge = Math.Round(along - TownGround.Waterfront, 2);
                        break;
                    }
                }

                shore.Add(edge);
            }

            // The pad's least clearance from a canyon's walls (m past where they end; negative on the walls or floor).
            double? rim = null;
            for (double dz = -ground.ReachMetres; dz <= ground.ReachMetres; dz += PadStepMetres)
                for (double dx = -ground.ReachMetres; dx <= ground.ReachMetres; dx += PadStepMetres)
                {
                    double x = ground.X + dx, z = ground.Z + dz;
                    if (ground.Weight(x, z) <= 0 || regions.CanyonAt(x, z) is not CanyonInfluence canyon) continue;
                    double clear = canyon.Distance - CanyonProfile.WallEnd(canyon);
                    rim = rim is double least ? Math.Min(least, clear) : clear;
                }

            // The grid's 2 m tiles with water standing on them (#11452): a stream across a village's blocks, or a shore inside its waterfront.
            int wetTiles = 0;
            for (double along = ground.Landward + (TownGround.SurfaceTileMetres / 2); along < TownGround.Waterfront; along += TownGround.SurfaceTileMetres)
                for (double across = grid.AcrossMin + (TownGround.SurfaceTileMetres / 2); across < ground.AcrossMax; across += TownGround.SurfaceTileMetres)
                {
                    (double x, double z) = ground.World(along, across);
                    if (DepthAt(x, z) > WetMetres) wetTiles++;
                }

            // Pieces (piers and mills aside, which stand out over the water as built, #11487) with a footprint corner over water,
            // or off the grid.
            JsonArray overWater = [], offPad = [];
            foreach (StoodPiece piece in pieces.Concat(edges))
            {
                if (piece.Placed?.Pier == true || piece.Kit.Wheel is not null) continue;
                Vector3 low = piece.Kit.Min, high = piece.Kit.Max;
                double deepest = 0, outside = 0;
                foreach (Vector3 corner in new Vector3[] { new(low.X, 0, low.Z), new(high.X, 0, high.Z), new(low.X, 0, high.Z), new(high.X, 0, low.Z) })
                {
                    (double x, _, double z) = piece.At(corner);
                    deepest = Math.Max(deepest, DepthAt(x, z));
                    (double along, double across) = ground.Local(x, z);
                    outside = Math.Max(outside, Math.Max(Math.Max(ground.Landward - along, along - TownGround.Waterfront), Math.Max(grid.AcrossMin - across, across - ground.AcrossMax)));
                }

                if (deepest > WetMetres) overWater.Add(new JsonObject { ["piece"] = piece.Kit.Key, ["x"] = Math.Round(piece.Origin.X, 1), ["z"] = Math.Round(piece.Origin.Z, 1), ["depth"] = Math.Round(deepest, 2) });
                if (outside > WetMetres) offPad.Add(new JsonObject { ["piece"] = piece.Kit.Key, ["x"] = Math.Round(piece.Origin.X, 1), ["z"] = Math.Round(piece.Origin.Z, 1), ["outside"] = Math.Round(outside, 2) });
            }

            List<string> problems = [.. TownPlanner.Problems(plan, content), .. TownStanding.Problems(site, content.Kit, GroundAt, DepthAt)];

            // The walked ground and water about the town, a square on the world's axes about the grid's middle.
            (double midX, double midZ) = ground.World((ground.Landward + TownGround.Waterfront) / 2, (grid.AcrossMin + ground.AcrossMax) / 2);
            double half = Math.Ceiling((Math.Sqrt(Square(grid.Columns * TownGround.BlockMetres) + Square(grid.Rows * TownGround.BlockMetres)) / 2) + TownGround.ApronMetres + MarginMetres);
            int side = (int)(2 * half / PatchStepMetres) + 1;
            double x0 = Math.Round(midX) - half, z0 = Math.Round(midZ) - half;
            float[] heights = new float[side * side], water = new float[side * side];
            Parallel.For(0, side, j =>
            {
                for (int i = 0; i < side; i++)
                {
                    double x = x0 + (i * PatchStepMetres), z = z0 + (j * PatchStepMetres);
                    double height = GroundAt(x, z), surface = SurfaceAt(x, z);
                    heights[(j * side) + i] = (float)height;
                    water[(j * side) + i] = surface - (height - TerrainConstants.GroundTopFace) > WetMetres ? (float)surface : float.NaN;
                }
            });
            File.WriteAllBytes(Path.Combine(folder, slug + ".ground.f32"), Bytes(heights));
            File.WriteAllBytes(Path.Combine(folder, slug + ".water.f32"), Bytes(water));

            (double arrivalX, double arrivalZ) = site.Arrival;
            JsonObject town = new()
            {
                ["key"] = settlement.Key, ["slug"] = slug, ["name"] = settlement.Name, ["kind"] = settlement.Kind.ToString(), ["reason"] = settlement.Reason.ToString(),
                ["inland"] = ground.Inland, ["x"] = Math.Round(ground.X, 1), ["z"] = Math.Round(ground.Z, 1), ["height"] = Math.Round(ground.Height, 2),
                ["facing"] = new JsonArray(Math.Round(ground.FacingX, 4), Math.Round(ground.FacingZ, 4)),
                ["measured"] = settlement.ShoreMeasured, ["palette"] = site.Palette, ["drawn"] = Math.Round(drawn, 3),
                ["arrival"] = new JsonObject { ["x"] = Math.Round(arrivalX, 1), ["z"] = Math.Round(arrivalZ, 1), ["side"] = plan.Arrival.ToString().ToLowerInvariant(), ["column"] = plan.ArrivalColumn, ["row"] = plan.ArrivalRow },
                ["grid"] = new JsonObject
                {
                    ["columns"] = grid.Columns, ["rows"] = grid.Rows, ["nominal"] = new JsonArray(nominalColumns, nominalRows), ["fit"] = grid.Fit.ToString(),
                    ["landward"] = ground.Landward, ["waterfront"] = TownGround.Waterfront, ["acrossMin"] = grid.AcrossMin, ["blockMetres"] = TownGround.BlockMetres,
                    ["largestStep"] = largest,
                },
                ["plan"] = new JsonObject { ["source"] = plan.Source, ["describe"] = plan.Describe },
                ["services"] = new JsonObject(site.ServiceNames.Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value))),
                ["keepers"] = new JsonObject(site.ServiceNames.Keys.Select(service => KeyValuePair.Create(service, (JsonNode?)content.Services[service].Role))),
                ["cells"] = new JsonArray([.. plan.All().Select(entry => (JsonNode)Cell(grid, entry.Column, entry.Row, entry.Cell, swaps.GetValueOrDefault((entry.Column, entry.Row))))]),
                ["pieces"] = new JsonArray([.. pieces.Select(piece => (JsonNode)Stood(piece))]),
                ["edges"] = new JsonArray([.. edges.Select(piece => (JsonNode)Stood(piece))]),
                ["census"] = new JsonObject
                {
                    ["shore"] = shore, ["rimClearance"] = rim is double r ? Math.Round(r, 1) : null, ["overWater"] = overWater, ["offPad"] = offPad, ["wetTiles"] = wetTiles,
                    ["problems"] = new JsonArray([.. problems.Select(problem => (JsonNode)problem)]),
                },
                ["patch"] = new JsonObject { ["x0"] = x0, ["z0"] = z0, ["step"] = PatchStepMetres, ["side"] = side, ["ground"] = $"towns/{slug}.ground.f32", ["water"] = $"towns/{slug}.water.f32" },
            };
            File.WriteAllText(Path.Combine(folder, slug + ".json"), town.ToJsonString());
            towns.Add(new JsonObject
            {
                ["key"] = settlement.Key, ["slug"] = slug, ["name"] = settlement.Name, ["kind"] = settlement.Kind.ToString(),
                ["x"] = Math.Round(ground.X), ["z"] = Math.Round(ground.Z), ["columns"] = grid.Columns, ["rows"] = grid.Rows, ["fit"] = grid.Fit.ToString(),
                ["largestStep"] = largest, ["rimClearance"] = rim is double c ? Math.Round(c, 1) : null, ["overWater"] = overWater.Count, ["offPad"] = offPad.Count, ["wetTiles"] = wetTiles,
                ["problems"] = problems.Count, ["shrunk"] = grid.Columns * grid.Rows < nominalColumns * nominalRows,
            });

            string Shore() => string.Join(" ", shore.Select(edge => edge is null ? "none" : edge.GetValue<double>().ToString("+0.0;-0.0", CultureInfo.InvariantCulture)));
            Line(string.Create(CultureInfo.InvariantCulture,
                $"{settlement.Name} ({settlement.Kind}, {settlement.Key}) at {ground.X:F0},{ground.Z:F0}: grid {grid.Columns}x{grid.Rows} {grid.Fit}{(grid.Columns * grid.Rows < nominalColumns * nominalRows ? $" (shrunk from {nominalColumns}x{nominalRows})" : "")}, plan {plan.Source}, arrival {plan.Arrival.ToString().ToLowerInvariant()} at column {plan.ArrivalColumn}"));
            foreach (string row in site.BlockRows()) Line("  " + row);

            Line(string.Create(CultureInfo.InvariantCulture,
                $"  largest step {largest:F0} m; water's edge past the waterfront by row (m): {(ground.Inland ? "inland" : Shore())}; rim clearance {(rim is double rc ? $"{rc:F0} m" : "no canyon near")}; {pieces.Count} pieces, {edges.Count} edge pieces; {swaps.Count} cells may swap; over water {overWater.Count}, off the pad {offPad.Count}, wet tiles {wetTiles}"));
            foreach (JsonNode? wet in overWater) Line($"    over water: {wet!["piece"]} at {wet["x"]},{wet["z"]}, {wet["depth"]} m deep");
            foreach (JsonNode? off in offPad) Line($"    off the pad: {off!["piece"]} at {off["x"]},{off["z"]}, {off["outside"]} m outside");
            foreach (string problem in problems) Line($"    problem: {problem}");
        }

        foreach (Settlement steep in Settlements.WalkedPassedOver(map))
        {
            rejected.Add(new JsonObject { ["name"] = steep.Name, ["kind"] = steep.Kind.ToString(), ["x"] = Math.Round(steep.X), ["z"] = Math.Round(steep.Z), ["why"] = steep.Ground.Grid.Fit == TownFit.Wet ? "water over even the least grid" : "too steep for even the least grid" });
            Line($"{steep.Name} ({steep.Kind}) at {steep.X:F0},{steep.Z:F0}: passed over, {(steep.Ground.Grid.Fit == TownFit.Wet ? "water over" : "too steep for")} even the least grid");
        }

        // Each kind's line (#11453): how many are laid, shrunk, passed over or unplanned, and how many stand a piece over water, off
        // their pad, or with a problem.
        foreach (IGrouping<string, JsonNode?> kind in towns.Concat(rejected).GroupBy(town => town!["kind"]!.GetValue<string>()).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            JsonNode[] laid = [.. kind.Where(town => town!["slug"] is not null)!];
            int Count(string field) => laid.Count(town => town[field]!.GetValue<int>() > 0);
            Line(string.Create(CultureInfo.InvariantCulture,
                $"kind {kind.Key}: {laid.Length} laid ({laid.Count(town => town["shrunk"]!.GetValue<bool>())} shrunk), {kind.Count() - laid.Length} not ({string.Join(", ", kind.Where(town => town!["why"] is not null).GroupBy(town => town!["why"]!.GetValue<string>()).Select(why => $"{why.Count()} {why.Key}"))}); {Count("overWater")} with a piece over water, {Count("offPad")} off the pad, {Count("problems")} with a problem"));
        }

        JsonObject index = new()
        {
            ["generatorVersion"] = map.Configuration.GeneratorVersion,
            ["seed"] = map.Configuration.Seed,
            ["size"] = map.Configuration.Size,
            ["townsStamp"] = GoldenSeedSource.TownsStamp.ToString("x16", CultureInfo.InvariantCulture),
            ["cacheKey"] = cacheKey,
            ["towns"] = towns,
            ["rejected"] = rejected,
        };
        File.WriteAllText(Path.Combine(folder, "index.json"), index.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(folder, "census.txt"), census.ToString());
        if (!string.IsNullOrEmpty(cacheRoot))
            LayerCache.SaveDirectory(folder, Path.Combine(cacheRoot, "towns", cacheKey));
        log($"wrote {towns.Count} towns and {rejected.Count} rejected sites to {folder} (key {cacheKey})");
        return 0;

        JsonObject Cell(TownGrid grid, int column, int row, PlanCell cell, JsonArray? swaps)
        {
            TownBlock block = content.Variants[cell.Variant];
            BlockTile[,] tiles = block.Ground;
            return new JsonObject
            {
                ["column"] = column, ["row"] = row, ["block"] = cell.Block, ["variant"] = cell.Variant, ["turn"] = cell.Turn, ["flip"] = cell.Flip,
                ["role"] = block.Role, ["level"] = grid.Level(column, row), ["swaps"] = swaps ?? [],
                // Rows across the town (the block's z), each tile from land to water (its x).
                ["ground"] = new JsonArray([.. Enumerable.Range(0, tiles.GetLength(0)).Select(z =>
                    (JsonNode)new string([.. Enumerable.Range(0, tiles.GetLength(1)).Select(x => TownBlock.Letter(tiles[z, x]))]))]),
            };
        }

        static JsonObject Stood(StoodPiece piece) => new()
        {
            ["piece"] = piece.Kit.Key, ["kind"] = piece.Kit.Kind, ["service"] = piece.Placed?.Service, ["pier"] = piece.Placed?.Pier ?? false,
            ["at"] = new JsonArray(Math.Round(piece.Origin.X, 3), Math.Round(piece.Origin.Y, 3), Math.Round(piece.Origin.Z, 3)),
            ["turn"] = new JsonArray(Math.Round(piece.Turn.X, 5), Math.Round(piece.Turn.Y, 5), Math.Round(piece.Turn.Z, 5), Math.Round(piece.Turn.W, 5)),
        };
    }

    private static double Square(double value) => value * value;

    private static byte[] Bytes(float[] values)
    {
        byte[] bytes = new byte[values.Length * sizeof(float)];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return bytes;
    }
}
