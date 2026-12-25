using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>
/// Pure wild plant, shrub, deadwood, snow rock, and sapling placement over one vegetation tile (#10032, #10034, #12661),
/// shared by <see cref="PlantTiles"/> and managed checks. Every town's pad and apron (<see cref="TerrainRecipe.InTown"/>)
/// stays clear, matching <see cref="TerrainRecipe"/> wild-tree suppression.
/// </summary>
internal static class PlantPlacement
{
    internal const int CellMetres = Forest.PlantCellMetres;
    internal const float Sink = 0.1f;
    internal const double ScaleMinimum = 0.8, ScaleMaximum = 1.2;
    internal const double DeadwoodScaleMinimum = 0.9, DeadwoodScaleMaximum = 1.1;
    internal const double RockScaleMinimum = 0.6, RockScaleMaximum = 1.5;
    /// <summary>A sapling stands this tall, whatever its species grows to.</summary>
    internal const double SaplingHeightMinimum = 1.2, SaplingHeightMaximum = 3.6;

    /// <summary>Layer keys: one per plant species variant, and one per tree species for its saplings.</summary>
    internal const uint PlantBase = 0x400, VariantsPerSpecies = 4, SaplingBase = 0x600;

    /// <summary>Where in its cell a plant stands, and its variant, turn and size, are hashed from the world's seed mixed with this.</summary>
    internal const ulong PlacementSeed = 0x5EED_F10A_0000_0001UL;

    /// <summary>A log or trunk lies only where the ground under both ends is within this of its middle's: on a slope one end would float.</summary>
    private const double DeadwoodEndTolerance = 0.3;

    /// <summary>
    /// Deadwood taller than the player's step also needs the ground either side of its middle within this: from
    /// the uphill side it would otherwise be low enough to step onto.
    /// </summary>
    private const double DeadwoodSideTolerance = 0.2, DeadwoodSideMetres = 1.5;

    internal static uint PlantKey(ushort species, int variant) => PlantBase + ((uint)species * VariantsPerSpecies) + (uint)variant;

    internal static uint SaplingKey(ushort species) => SaplingBase + species;

    internal static bool IsSaplingKey(uint key) => key >= SaplingBase;

    internal static ushort SaplingSpecies(uint key) => (ushort)(key - SaplingBase);

    internal static ushort PlantSpecies(uint key) => (ushort)((key - PlantBase) / VariantsPerSpecies);

    /// <summary>
    /// Whether a wild plant or sapling may root in a column's top: meadow, forest floor or dry sand, never on a town's
    /// pad or apron (#12661) nor a bed under water (#11466), whose sand it would stand on to show through the water's
    /// surface, the far field's opaque water most.
    /// </summary>
    internal static bool Soil(TerrainRecipe recipe, BlockId top, bool underwater, long x, long z) =>
        !underwater && !recipe.InTown(x, z) && top is BlockId.Grass or BlockId.DryGrass or BlockId.Sand or BlockId.Dirt;

    /// <summary>Populates <paramref name="records"/> with every wild plant, deadwood, snow rock, and sapling in one tile.</summary>
    internal static void Sample(
        TerrainRecipe recipe,
        VegetationGround ground,
        ulong placement,
        IReadOnlyDictionary<ushort, int> variantCounts,
        IReadOnlyDictionary<uint, (double Half, bool Blocking)> lying,
        double originX,
        double originZ,
        double size,
        List<VegetationRecord> records)
    {
        (long firstX, long lastX) = Cells(originX, size, CellMetres);
        (long firstZ, long lastZ) = Cells(originZ, size, CellMetres);
        List<(FloraSpecies Species, ulong Hash)> growing = [];
        for (long cellX = firstX; cellX <= lastX; cellX++)
        for (long cellZ = firstZ; cellZ <= lastZ; cellZ++)
        {
            long centreX = (cellX * CellMetres) + (CellMetres / 2), centreZ = (cellZ * CellMetres) + (CellMetres / 2);
            // A town's pad and apron stay clear of wild saplings, shrubs, deadwood and boulders (#12661), as wild trees do.
            if (recipe.InTown(centreX, centreZ)) continue;
            if (ground.At(centreX, centreZ) is not var (_, centreTop, geography, centreUnderwater)) continue;
            bool snow = centreTop == BlockId.Snow;
            if (!snow && !Soil(recipe, centreTop, centreUnderwater, centreX, centreZ)) continue;
            // Fields, their headlands and lanes grow no wild plants (#11428): the crops are CropTiles'.
            if (recipe.Forest.Cleared(centreX, centreZ) >= 1) continue;
            double canopy = recipe.Forest.Canopy(centreX, centreZ, geography);
            growing.Clear();
            recipe.Forest.Plants(cellX, cellZ, canopy, geography, growing);
            foreach ((FloraSpecies species, ulong hash) in growing)
            {
                // Rocks lie on snow and nothing else does.
                if ((species.Role == FloraRole.Rock) != snow) continue;
                int variant = (int)(Part(hash, Draw.Variant) * variantCounts[species.Id]);
                (double low, double high) = species.Role switch
                {
                    FloraRole.Deadwood => (DeadwoodScaleMinimum, DeadwoodScaleMaximum),
                    FloraRole.Rock => (RockScaleMinimum, RockScaleMaximum),
                    _ => (ScaleMinimum, ScaleMaximum),
                };
                double scale = low + ((high - low) * Part(hash, Draw.Scale));
                Place(recipe, ground, lying, originX, originZ, records, cellX, cellZ, CellMetres,
                    CombinedHash(placement, hash), PlantKey(species.Id, variant), scale, Sink, snow);
            }

            if (!snow && recipe.Forest.Sapling(cellX, cellZ, centreX, centreZ, canopy, geography, out ulong saplingHash) is FloraSpecies sapling)
            {
                double tall = SaplingHeightMinimum + ((SaplingHeightMaximum - SaplingHeightMinimum) * Part(saplingHash, Draw.Scale));
                Place(recipe, ground, lying, originX, originZ, records, cellX, cellZ, CellMetres,
                    CombinedHash(placement, saplingHash), SaplingKey(sapling.Id), tall / sapling.Height, Sink, false);
            }
        }
    }

    private static void Place(
        TerrainRecipe recipe,
        VegetationGround ground,
        IReadOnlyDictionary<uint, (double Half, bool Blocking)> lying,
        double originX,
        double originZ,
        List<VegetationRecord> records,
        long cellX,
        long cellZ,
        double cell,
        ulong hash,
        uint key,
        double scale,
        float sink,
        bool onSnow)
    {
        double x = (cellX + Part(hash, Draw.X)) * cell, z = (cellZ + Part(hash, Draw.Z)) * cell;
        long column = (long)Math.Floor(x), row = (long)Math.Floor(z);
        if (ground.At(column, row) is not var (height, top, _, underwater)
            || !(onSnow ? top == BlockId.Snow && !recipe.InTown(column, row) : Soil(recipe, top, underwater, column, row)))
            return;
        float yaw = (float)(Part(hash, Draw.Yaw) * Math.Tau);
        if (lying.TryGetValue(key, out (double Half, bool Blocking) shape))
        {
            // The mesh's +X turned by the yaw about +Y, as the Engine turns a record.
            double reach = shape.Half * scale, alongX = Math.Cos(yaw) * reach, alongZ = -Math.Sin(yaw) * reach;
            double acrossX = Math.Sin(yaw) * DeadwoodSideMetres, acrossZ = Math.Cos(yaw) * DeadwoodSideMetres;
            if (!Level(ground, x - alongX, z - alongZ, height, DeadwoodEndTolerance)
                || !Level(ground, x + alongX, z + alongZ, height, DeadwoodEndTolerance))
                return;
            if (shape.Blocking
                && (!Level(ground, x - acrossX, z - acrossZ, height, DeadwoodSideTolerance)
                    || !Level(ground, x + acrossX, z + acrossZ, height, DeadwoodSideTolerance)))
                return;
        }

        records.Add(new VegetationRecord(key,
            new Vector3((float)(x - originX), (float)(height - sink), (float)(z - originZ)), yaw, (float)scale));
    }

    private static bool Level(VegetationGround ground, double x, double z, double height, double tolerance) =>
        ground.At((long)Math.Floor(x), (long)Math.Floor(z)) is var (other, _, _, _) && Math.Abs(other - height) <= tolerance;

    private static (long First, long Last) Cells(double origin, double size, double cell) =>
        ((long)Math.Floor(origin / cell), (long)Math.Ceiling((origin + size) / cell) - 1);

    private static ulong CombinedHash(ulong placement, ulong hash) =>
        TerrainRecipe.CoordinateHash(placement, (long)hash, (long)(hash >> 32));

    private static double Part(ulong hash, Draw draw) =>
        TerrainRecipe.HashUnit(TerrainRecipe.CoordinateHash(hash, (long)draw, 0));

    /// <summary>The independent choices hashed from a record's own hash: where in its cell, which variant, its turn and size.</summary>
    private enum Draw
    {
        X = 1,
        Z,
        Variant,
        Yaw,
        Scale,
    }
}
