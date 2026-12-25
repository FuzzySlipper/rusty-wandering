using System.Globalization;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Tests;

/// <summary>
/// Verifies that every town's arrival point stands clear of wild tree trunks, overhanging crowns, saplings, shrubs,
/// deadwood, and snow rocks (#12661), using the production <see cref="TerrainRecipe.TreesIn"/> and
/// <see cref="PlantPlacement.Sample"/> directly.
/// </summary>
internal static class TownArrivalChecks
{
    private const double TreeSearchRadiusMetres = 30;
    private const double ArrivalPlantClearanceMetres = 6;
    private const double PlayerEyeHeightMetres = 1.62;
    private const double TreeSinkMetres = 0.25;
    private const double TreeCellCentre = 0.5;
    private const float EyeClearanceMarginMetres = 0.5f;
    private const double PlantTileSizeMetres = 64;
    private const double WildForestProbeOffsetMetres = 30;

    /// <summary>
    /// Checks Port Lee, Cold Torch (both previously hit by saplings at arrival), and every major settlement on the
    /// reference continent (seed 19, 551 km) — or every walked settlement when <paramref name="allWalked"/> is true.
    /// </summary>
    internal static void Seed19(WorldMap map, bool allWalked = false)
    {
        TownContent towns = LoadTowns();
        TerrainRecipe recipe = map.Configuration.CreateRecipe(EngineTerrainDraws.Shared, map, TownPlanner.Laid(towns));
        List<Settlement> targets = allWalked
            ? [.. Settlements.Walked(map).OrderBy(s => MapRegions.TileAt(s.X, s.Z))]
            : MajorPlusRegressions(map);
        CheckSettlements(recipe, towns, targets, expectPortLee: true);
    }

    /// <summary>Checks every settlement in <paramref name="settlements"/> on the given continent recipe.</summary>
    internal static void SettlementsClear(TerrainRecipe recipe, TownContent towns, IEnumerable<Settlement> settlements) =>
        CheckSettlements(recipe, towns, [.. settlements], expectPortLee: false);

    private static List<Settlement> MajorPlusRegressions(WorldMap map)
    {
        List<Settlement> selected = [.. Settlements.For(map)];
        HashSet<string> keys = [.. selected.Select(s => s.Key)];
        // Cold Torch (TradingPost on seed 19) previously stood 1.01 m from a 2.82 m laurel sapling (#12661).
        foreach (WalkedPlace place in Settlements.Walking(map).All)
        {
            if (place.Site.Name == "Cold Torch" && keys.Add(place.Site.Key))
            {
                Settlement seated = place.Seated;
                if (seated.Ground.Grid.Fit is not (TownFit.Steep or TownFit.Wet)) selected.Add(seated);
            }
        }

        return [.. selected.OrderBy(s => MapRegions.TileAt(s.X, s.Z))];
    }

    private static void CheckSettlements(TerrainRecipe recipe, TownContent towns, IReadOnlyList<Settlement> settlements, bool expectPortLee)
    {
        VegetationGround vegGround = new(recipe);
        Dictionary<ushort, int> variantCounts = recipe.Forest.Catalog.Species
            .Where(s => s.Role != FloraRole.Tree && s.Ecology is { Density: > 0 })
            .ToDictionary(s => s.Id, s => s.Variants.Count);
        Dictionary<uint, (double Half, bool Blocking)> lying = [];
        ulong placementSeed = recipe.Configuration.Seed ^ PlantPlacement.PlacementSeed;

        string repoContent = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../content/game"));
        Dictionary<string, (Vector3 Min, Vector3 Max)?> crownBounds = [];
        (Vector3 Min, Vector3 Max)? BoundsFor(FloraSpecies species, int variant)
        {
            string name = species.Variants[Math.Clamp(variant, 0, species.Variants.Count - 1)];
            string key = $"{species.Folder}/{name}";
            if (crownBounds.TryGetValue(key, out (Vector3 Min, Vector3 Max)? cached)) return cached;
            string path = Path.Combine(repoContent, "models", species.Folder, name + PropMesh.Suffix);
            if (!File.Exists(path)) return crownBounds[key] = null;
            byte[] bytes = File.ReadAllBytes(path);
            ProductContent single = new(new[] { new ProductContentFile(Encoding.UTF8.GetBytes("m"), bytes) });
            return crownBounds[key] = PropMesh.RoleBounds(single, "m", PropMaterials.LeavesRole);
        }

        double GroundAt(double x, double z) => recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)) + FarGround.GroundTopFace;
        double DepthAt(double x, double z) =>
            recipe.WaterSurfaceAt((long)Math.Floor(x), (long)Math.Floor(z)) - recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z));

        TownGround? portLeeGround = null;
        bool sawPortLee = false;
        int checkedTowns = 0;
        List<string> failures = [];
        List<TerrainTree> trees = [];
        List<VegetationRecord> plantRecords = [];

        foreach (Settlement settlement in settlements)
        {
            if (TownSite.For(settlement, towns, GroundAt, DepthAt) is not TownSite site) continue;
            checkedTowns++;
            (double ax, double az) = site.Arrival;
            double ay = GroundAt(ax, az);
            double eyeY = ay + PlayerEyeHeightMetres;

            if (settlement.Name == "Port Lee")
            {
                sawPortLee = true;
                portLeeGround = settlement.Ground;
                Check.That(Math.Abs(ax - -183876.1) < 2 && Math.Abs(az - 133449.0) < 2,
                    string.Create(CultureInfo.InvariantCulture, $"Port Lee arrival sits at the reference spot ({ax:F2}, {az:F2})"));
                Check.That(recipe.InTown((long)Math.Floor(ax), (long)Math.Floor(az)),
                    "Port Lee's arrival column lies inside the town's cleared pad/apron");
                // Sanity check that wild saplings/plants still grow outside Port Lee's apron in the surrounding forest.
                (double outAlong, double outAcross) = settlement.Ground.Local(ax, az);
                (double wildX, double wildZ) = settlement.Ground.World(outAlong, outAcross + WildForestProbeOffsetMetres);
                List<VegetationRecord> wildRecords = [];
                double wildOriginX = Math.Floor(wildX / PlantTileSizeMetres) * PlantTileSizeMetres;
                double wildOriginZ = Math.Floor(wildZ / PlantTileSizeMetres) * PlantTileSizeMetres;
                PlantPlacement.Sample(recipe, vegGround, placementSeed, variantCounts, lying, wildOriginX, wildOriginZ, PlantTileSizeMetres, wildRecords);
                Check.That(wildRecords.Count > 0,
                    $"PlantPlacement still populates wild forest flora outside Port Lee's apron ({wildRecords.Count} records in surrounding tile)");
            }

            // 1. Check every wild tree within 30 m: neither its trunk nor its crown may overlap the player's eye or arrival clearance.
            trees.Clear();
            recipe.TreesIn(
                (long)Math.Floor(ax - TreeSearchRadiusMetres),
                (long)Math.Floor(az - TreeSearchRadiusMetres),
                (long)Math.Ceiling(ax + TreeSearchRadiusMetres),
                (long)Math.Ceiling(az + TreeSearchRadiusMetres),
                trees);
            foreach (TerrainTree tree in trees)
            {
                double dx = (tree.X + TreeCellCentre) - ax, dz = (tree.Z + TreeCellCentre) - az;
                double dist = Math.Sqrt((dx * dx) + (dz * dz));
                FloraSpecies species = recipe.Forest.Catalog[tree.Species];
                int variant = Math.Min(species.Variants.Count - 1, (int)(tree.Variant * species.Variants.Count));
                double crownReach = 0;
                bool overlapsEye = false;
                if (BoundsFor(species, variant) is (Vector3 bmin, Vector3 bmax))
                {
                    double treeY = recipe.ContinuousHeightAt(tree.X, tree.Z) + FarGround.GroundTopFace - TreeSinkMetres;
                    Quaternion inv = Quaternion.Inverse(Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)tree.Yaw));
                    Vector3 rel = Vector3.Transform(
                        new Vector3((float)(ax - (tree.X + TreeCellCentre)), (float)(eyeY - treeY), (float)(az - (tree.Z + TreeCellCentre))),
                        inv) / (float)tree.Scale;
                    crownReach = Math.Max(Math.Max(Math.Abs(bmin.X), Math.Abs(bmax.X)), Math.Max(Math.Abs(bmin.Z), Math.Abs(bmax.Z))) * tree.Scale;
                    overlapsEye = rel.X >= bmin.X - EyeClearanceMarginMetres && rel.X <= bmax.X + EyeClearanceMarginMetres
                        && rel.Z >= bmin.Z - EyeClearanceMarginMetres && rel.Z <= bmax.Z + EyeClearanceMarginMetres
                        && rel.Y >= bmin.Y - EyeClearanceMarginMetres && rel.Y <= bmax.Y + EyeClearanceMarginMetres;
                }

                if (overlapsEye || dist < crownReach + 1.0)
                {
                    failures.Add(string.Create(CultureInfo.InvariantCulture,
                        $"{settlement.Name} ({settlement.Kind}): wild tree {species.Name} at ({tree.X},{tree.Z}) is {dist:F2} m from arrival (crown reach {crownReach:F2} m)"));
                }
            }

            // 2. Run the production PlantPlacement.Sample over the tile(s) covering ArrivalPlantClearanceMetres around arrival.
            double minOriginX = Math.Floor((ax - ArrivalPlantClearanceMetres) / PlantTileSizeMetres) * PlantTileSizeMetres;
            double maxOriginX = Math.Floor((ax + ArrivalPlantClearanceMetres) / PlantTileSizeMetres) * PlantTileSizeMetres;
            double minOriginZ = Math.Floor((az - ArrivalPlantClearanceMetres) / PlantTileSizeMetres) * PlantTileSizeMetres;
            double maxOriginZ = Math.Floor((az + ArrivalPlantClearanceMetres) / PlantTileSizeMetres) * PlantTileSizeMetres;
            for (double originX = minOriginX; originX <= maxOriginX; originX += PlantTileSizeMetres)
            for (double originZ = minOriginZ; originZ <= maxOriginZ; originZ += PlantTileSizeMetres)
            {
                plantRecords.Clear();
                PlantPlacement.Sample(recipe, vegGround, placementSeed, variantCounts, lying, originX, originZ, PlantTileSizeMetres, plantRecords);
                foreach (VegetationRecord record in plantRecords)
                {
                    double rx = originX + record.Position.X, rz = originZ + record.Position.Z;
                    double dist = Math.Sqrt(((rx - ax) * (rx - ax)) + ((rz - az) * (rz - az)));
                    if (dist < ArrivalPlantClearanceMetres)
                    {
                        string kind = PlantPlacement.IsSaplingKey(record.Layer)
                            ? $"sapling {recipe.Forest.Catalog[PlantPlacement.SaplingSpecies(record.Layer)].Name}"
                            : $"plant {recipe.Forest.Catalog[PlantPlacement.PlantSpecies(record.Layer)].Name}";
                        failures.Add(string.Create(CultureInfo.InvariantCulture,
                            $"{settlement.Name} ({settlement.Kind}): {kind} at ({rx:F2},{rz:F2}) is {dist:F2} m from arrival ({ax:F2},{az:F2})"));
                    }
                }
            }
        }

        if (expectPortLee)
        {
            Check.That(sawPortLee, "Port Lee was included in the seed 19 arrival check");
            if (portLeeGround is TownGround ground) VerifyWildTileParity(recipe, vegGround, variantCounts, ground);
        }

        Check.That(checkedTowns > 0, $"checked {checkedTowns} town arrival points");
        Check.That(failures.Count == 0,
            failures.Count == 0
                ? $"all {checkedTowns} checked town arrival points are clear of wild trees, crowns, saplings, shrubs, and deadwood"
                : string.Join("; ", failures));
    }

    /// <summary>
    /// Verifies bit-for-bit parity between <see cref="PlantPlacement.Sample"/> and the pre-#12661 <c>PlantTiles</c>
    /// draws (<c>X=1, Z=2, Variant=3, Yaw=4, Scale=5</c>) across a 128 m × 128 m wild forested patch inland of Port Lee
    /// (well outside every town pad and apron, R12661-1), including deadwood slope filtering and sapling records.
    /// </summary>
    private static void VerifyWildTileParity(
        TerrainRecipe recipe,
        VegetationGround vegGround,
        IReadOnlyDictionary<ushort, int> variantCounts,
        TownGround portLee)
    {
        const double InlandOffsetMetres = -320;
        const int PatchTilesPerSide = 2;
        const int CellM = Forest.PlantCellMetres;
        const float Sink = 0.1f;
        const double EndTol = 0.3, SideTol = 0.2, SideM = 1.5;

        (double patchX, double patchZ) = portLee.World(InlandOffsetMetres, 0);
        double baseOriginX = Math.Floor(patchX / PlantTileSizeMetres) * PlantTileSizeMetres;
        double baseOriginZ = Math.Floor(patchZ / PlantTileSizeMetres) * PlantTileSizeMetres;

        // Include deadwood lying footprints so slope checks and yaw/scale parity are exercised too.
        Dictionary<uint, (double Half, bool Blocking)> lying = [];
        foreach (FloraSpecies species in recipe.Forest.Catalog.Species.Where(s => s.Role == FloraRole.Deadwood && s.Ecology is { Density: > 0 }))
        {
            for (int v = 0; v < species.Variants.Count; v++)
                lying[PlantPlacement.PlantKey(species.Id, v)] = (1.6, true);
        }

        ulong placement = recipe.Configuration.Seed ^ PlantPlacement.PlacementSeed;
        int totalRecords = 0, deadwoodCount = 0, saplingCount = 0;
        double RefPart(ulong h, long part) => TerrainRecipe.HashUnit(TerrainRecipe.CoordinateHash(h, part, 0));
        bool RefLevel(double x, double z, double h, double tol) =>
            vegGround.At((long)Math.Floor(x), (long)Math.Floor(z)) is var (other, _, _, _) && Math.Abs(other - h) <= tol;
        bool RefSoil(BlockId top, bool uw, long x, long z) =>
            !uw && (top is BlockId.Grass or BlockId.DryGrass or BlockId.Sand || (top == BlockId.Dirt && !recipe.InTownYard(x, z)));

        for (int tx = 0; tx < PatchTilesPerSide; tx++)
        for (int tz = 0; tz < PatchTilesPerSide; tz++)
        {
            double originX = baseOriginX + (tx * PlantTileSizeMetres);
            double originZ = baseOriginZ + (tz * PlantTileSizeMetres);
            List<VegetationRecord> actual = [];
            PlantPlacement.Sample(recipe, vegGround, placement, variantCounts, lying, originX, originZ, PlantTileSizeMetres, actual);

            // Reference implementation matching 91f37394 PlantTiles.PlantSampler (Draw: X=1, Z=2, Variant=3, Yaw=4, Scale=5).
            List<VegetationRecord> expected = [];
            long firstX = (long)Math.Floor(originX / CellM), lastX = (long)Math.Ceiling((originX + PlantTileSizeMetres) / CellM) - 1;
            long firstZ = (long)Math.Floor(originZ / CellM), lastZ = (long)Math.Ceiling((originZ + PlantTileSizeMetres) / CellM) - 1;
            List<(FloraSpecies Species, ulong Hash)> growing = [];
            void RefPlace(long cx, long cz, ulong h, uint key, double scale, bool onSnow)
            {
                double x = (cx + RefPart(h, 1)) * CellM, z = (cz + RefPart(h, 2)) * CellM;
                long col = (long)Math.Floor(x), row = (long)Math.Floor(z);
                if (vegGround.At(col, row) is not var (height, top, _, uw) || !(onSnow ? top == BlockId.Snow : RefSoil(top, uw, col, row))) return;
                float yaw = (float)(RefPart(h, 4) * Math.Tau);
                if (lying.TryGetValue(key, out (double Half, bool Blocking) shape))
                {
                    double reach = shape.Half * scale, alongX = Math.Cos(yaw) * reach, alongZ = -Math.Sin(yaw) * reach;
                    double acrossX = Math.Sin(yaw) * SideM, acrossZ = Math.Cos(yaw) * SideM;
                    if (!RefLevel(x - alongX, z - alongZ, height, EndTol) || !RefLevel(x + alongX, z + alongZ, height, EndTol)) return;
                    if (shape.Blocking && (!RefLevel(x - acrossX, z - acrossZ, height, SideTol) || !RefLevel(x + acrossX, z + acrossZ, height, SideTol))) return;
                }

                expected.Add(new VegetationRecord(key, new Vector3((float)(x - originX), (float)(height - Sink), (float)(z - originZ)), yaw, (float)scale));
            }

            for (long cx = firstX; cx <= lastX; cx++)
            for (long cz = firstZ; cz <= lastZ; cz++)
            {
                long centreX = (cx * CellM) + (CellM / 2), centreZ = (cz * CellM) + (CellM / 2);
                if (vegGround.At(centreX, centreZ) is not var (_, centreTop, geo, centreUw)) continue;
                bool snow = centreTop == BlockId.Snow;
                if (!snow && !RefSoil(centreTop, centreUw, centreX, centreZ)) continue;
                if (recipe.Forest.Cleared(centreX, centreZ) >= 1) continue;
                double canopy = recipe.Forest.Canopy(centreX, centreZ, geo);
                growing.Clear();
                recipe.Forest.Plants(cx, cz, canopy, geo, growing);
                foreach ((FloraSpecies species, ulong hash) in growing)
                {
                    if ((species.Role == FloraRole.Rock) != snow) continue;
                    int variant = (int)(RefPart(hash, 3) * variantCounts[species.Id]);
                    (double low, double high) = species.Role switch
                    {
                        FloraRole.Deadwood => (0.9, 1.1),
                        FloraRole.Rock => (0.6, 1.5),
                        _ => (0.8, 1.2),
                    };
                    double scale = low + ((high - low) * RefPart(hash, 5));
                    ulong combined = TerrainRecipe.CoordinateHash(placement, (long)hash, (long)(hash >> 32));
                    RefPlace(cx, cz, combined, PlantPlacement.PlantKey(species.Id, variant), scale, snow);
                }

                if (!snow && recipe.Forest.Sapling(cx, cz, centreX, centreZ, canopy, geo, out ulong sapHash) is FloraSpecies sapling)
                {
                    double tall = 1.2 + ((3.6 - 1.2) * RefPart(sapHash, 5));
                    ulong combined = TerrainRecipe.CoordinateHash(placement, (long)sapHash, (long)(sapHash >> 32));
                    RefPlace(cx, cz, combined, PlantPlacement.SaplingKey(sapling.Id), tall / sapling.Height, false);
                }
            }

            Check.Equal(expected.Count, actual.Count, $"wild tile ({originX:F0},{originZ:F0}) record count matches pre-#12661 PlantTiles bit-for-bit");
            for (int i = 0; i < Math.Min(expected.Count, actual.Count); i++)
            {
                VegetationRecord a = actual[i], e = expected[i];
                if (lying.ContainsKey(a.Layer)) deadwoodCount++;
                if (PlantPlacement.IsSaplingKey(a.Layer)) saplingCount++;
                if (a.Layer != e.Layer || a.Position != e.Position || a.Yaw != e.Yaw || a.Scale != e.Scale)
                {
                    Check.That(false, string.Create(CultureInfo.InvariantCulture,
                        $"wild record[{i}] at ({originX:F0},{originZ:F0}) diverged: actual=({a.Layer},{a.Position},{a.Yaw},{a.Scale}) expected=({e.Layer},{e.Position},{e.Yaw},{e.Scale})"));
                    return;
                }
            }

            totalRecords += actual.Count;
        }

        Check.That(totalRecords > 50, $"wild parity patch holds substantial wild flora ({totalRecords} records)");
        Check.That(saplingCount > 0 && deadwoodCount > 0,
            $"wild patch parity verified {totalRecords} records bit-for-bit (including {saplingCount} saplings and {deadwoodCount} deadwood logs)");
    }

    private static TownContent LoadTowns()
    {
        string contentRoot = Path.Combine(AppContext.BaseDirectory, "Content");
        Dictionary<string, ReadOnlyMemory<byte>> files = Directory.GetFiles(contentRoot, "*", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(contentRoot, file).Replace('\\', '/'), file => (ReadOnlyMemory<byte>)File.ReadAllBytes(file));
        ProductContent content = new(files.Select(file => new ProductContentFile(Encoding.UTF8.GetBytes(file.Key), file.Value)).ToArray());
        return TownContent.Read(content);
    }
}
