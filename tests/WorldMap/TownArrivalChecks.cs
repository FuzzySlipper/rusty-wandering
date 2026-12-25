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

        if (expectPortLee) Check.That(sawPortLee, "Port Lee was included in the seed 19 arrival check");
        Check.That(checkedTowns > 0, $"checked {checkedTowns} town arrival points");
        Check.That(failures.Count == 0,
            failures.Count == 0
                ? $"all {checkedTowns} checked town arrival points are clear of wild trees, crowns, saplings, shrubs, and deadwood"
                : string.Join("; ", failures));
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
