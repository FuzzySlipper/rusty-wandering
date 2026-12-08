using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>
/// Where the walked fields' crops stand (#11428), one crop tile at a time on a worker: the fields the tile touches, found on a
/// <see cref="ProbeMetres"/> lattice, then each field's plants on its own lattice in its rows' frame (<see cref="FarmFields.Rows"/>),
/// kept where they fall inside the tile, inside that field and off its headland, on arable ground, and off a settlement trail
/// crossing it. A record names its crop, its field's sowing and a variant, never its phase (<see cref="CropTiles"/> sets the
/// looks by season). Pure hashes of the seed, and needs no Engine beyond the record types, so checks plant tiles as the field does.
/// </summary>
internal sealed class CropPlanting(TerrainRecipe recipe, FarmFields fields, VegetationGround ground)
{
    internal const double TileMetres = 32;
    internal const uint TileCells = 8;

    /// <summary>Layer keys: one per crop, sowing and variant.</summary>
    internal const uint CropBase = 0x900, Variants = 2;

    /// <summary>Each crop's spacing: across its rows and along them (m); hay and the fallow's weeds stand one to a cell of the first.</summary>
    private static readonly (double Across, double Along, bool InRows, double Kept)[] Spacing =
    [
        (0.6, 0.45, true, 1),
        (0.8, 0.5, true, 1),
        (0.8, 0.8, false, 1),
        (1.2, 1.2, false, 0.5),
    ];

    /// <summary>How far a plant strays from its place in a row: along it, and across it (shares of the spacing).</summary>
    private const double AlongJitter = 0.35, AcrossJitter = 0.08;

    /// <summary>The field probe's spacing (m): a field narrower than this could be missed, and none is (its shorter side is at least 12 m).</summary>
    private const double ProbeMetres = 2;

    private const float Sink = 0.05f;
    private const double ScaleMinimum = 0.85, ScaleMaximum = 1.15;
    private const ulong PlacementSeed = 0x5EED_F10A_0000_0003UL;

    /// <summary>The ground's top is read once a cell this size (m) for all the plants in it; their heights come from the tile's lattice.</summary>
    private const double SoilCellMetres = 2;

    private readonly ulong placement = recipe.Configuration.Seed ^ PlacementSeed;

    internal static uint Key(CropKind crop, int sowing, int variant) =>
        CropBase + (((((uint)crop * FarmCalendar.Sowings) + (uint)sowing) * Variants) + (uint)variant);

    /// <summary>The independent choices hashed from a plant's (or a boundary piece's) hash.</summary>
    internal enum Draw
    {
        Along = 1,
        Across,
        Variant,
        Yaw,
        Scale,
        Kept,
    }

    internal static double Part(ulong hash, Draw part) => TerrainRecipe.HashUnit(TerrainRecipe.CoordinateHash(hash, (long)part, 0));

    /// <summary>The tops a crop grows in: the tilled earth, or the grass of a hay field, never rock, sand or snow.</summary>
    internal static bool Arable(BlockId top) => top is BlockId.TrodEarth or BlockId.Grass or BlockId.DryGrass or BlockId.Dirt;

    /// <summary>The crop records the live field would sample on a tile, with the tile's height lattice read here: for checks without an Engine.</summary>
    internal static List<VegetationRecord> On(TerrainRecipe recipe, FarmFields fields, VegetationTileRequest tile)
    {
        VegetationGround ground = new(recipe);
        int side = tile.HeightSide;
        float[] heights = new float[side * side];
        ground.Fill(tile.SampleX(-1), tile.SampleZ(-1), tile.CellSize, side, heights, new byte[side * side]);
        List<VegetationRecord> records = [];
        new CropPlanting(recipe, fields, ground).Plant(tile, heights, records);
        return records;
    }

    /// <summary>Plants the tile's fields into <paramref name="records"/>, standing each plant on the tile's height lattice.</summary>
    internal void Plant(VegetationTileRequest tile, float[] lattice, List<VegetationRecord> records)
    {
        double size = tile.TileCells * tile.CellSize;
        Dictionary<ulong, FieldParcel> touched = [];
        int probes = (int)Math.Ceiling(size / ProbeMetres);
        for (int i = 0; i <= probes; i++)
        for (int j = 0; j <= probes; j++)
        {
            double px = Math.Min(tile.OriginX + (i * ProbeMetres), tile.OriginX + size), pz = Math.Min(tile.OriginZ + (j * ProbeMetres), tile.OriginZ + size);
            if (fields.At(px, pz) is (FarmGroundKind.Field or FarmGroundKind.Headland, FieldParcel parcel)) touched.TryAdd(parcel.Id, parcel);
        }

        Dictionary<(long X, long Z), bool> soil = [];
        Dictionary<(long X, long Z), bool> trodden = [];
        foreach (FieldParcel parcel in touched.Values) Plant(tile, size, parcel, lattice, records, soil, trodden);
    }

    /// <summary>
    /// Whether a point's column is on a settlement trail, read once a column into <paramref name="trodden"/>: a trail crossing a
    /// field keeps its own way, which the field's own lanes do not cover.
    /// </summary>
    private bool OnTrail(Dictionary<(long X, long Z), bool> trodden, double x, double z)
    {
        (long X, long Z) column = ((long)Math.Floor(x), (long)Math.Floor(z));
        if (trodden.TryGetValue(column, out bool known)) return known;
        bool onTrail = recipe.OnTrail(column.X, column.Z);
        trodden[column] = onTrail;
        return onTrail;
    }

    /// <summary>Whether a crop may grow at a point: its <see cref="SoilCellMetres"/> cell's ground, read once a tile into <paramref name="soil"/>.</summary>
    private bool Arable(Dictionary<(long X, long Z), bool> soil, double x, double z)
    {
        (long X, long Z) cell = ((long)Math.Floor(x / SoilCellMetres), (long)Math.Floor(z / SoilCellMetres));
        if (soil.TryGetValue(cell, out bool known)) return known;
        long column = (long)Math.Floor((cell.X + 0.5) * SoilCellMetres), line = (long)Math.Floor((cell.Z + 0.5) * SoilCellMetres);
        bool arable = ground.At(column, line) is var (_, top, _, underwater) && !underwater && Arable(top) && !recipe.InTownYard(column, line);
        soil[cell] = arable;
        return arable;
    }

    /// <summary>The drawn ground's height at a point of the tile, bilinear between its height lattice's samples.</summary>
    private static double HeightAt(VegetationTileRequest tile, float[] h, double x, double z)
    {
        int side = tile.HeightSide;
        double fx = Math.Clamp(((x - tile.OriginX) / tile.CellSize) + 1, 0, side - 1.000001), fz = Math.Clamp(((z - tile.OriginZ) / tile.CellSize) + 1, 0, side - 1.000001);
        int i = (int)fx, j = (int)fz;
        double u = fx - i, v = fz - j;
        return ((h[(j * side) + i] * (1 - u)) + (h[(j * side) + i + 1] * u)) * (1 - v)
            + ((h[((j + 1) * side) + i] * (1 - u)) + (h[((j + 1) * side) + i + 1] * u)) * v;
    }

    private void Plant(VegetationTileRequest tile, double size, FieldParcel parcel, float[] lattice, List<VegetationRecord> records,
        Dictionary<(long X, long Z), bool> soil, Dictionary<(long X, long Z), bool> trodden)
    {
        (double Across, double Along, bool InRows, double Kept) spacing = Spacing[(int)parcel.Crop];
        (double rx, double rz) = fields.Rows(parcel);
        (double ax, double az) = (-rz, rx);
        // The tile's corners in the rows' frame: u along the rows, v across them.
        double uMin = double.MaxValue, uMax = double.MinValue, vMin = double.MaxValue, vMax = double.MinValue;
        foreach ((double cx, double cz) in (ReadOnlySpan<(double, double)>)[(tile.OriginX, tile.OriginZ), (tile.OriginX + size, tile.OriginZ),
            (tile.OriginX, tile.OriginZ + size), (tile.OriginX + size, tile.OriginZ + size)])
        {
            double u = (cx * rx) + (cz * rz), v = (cx * ax) + (cz * az);
            uMin = Math.Min(uMin, u);
            uMax = Math.Max(uMax, u);
            vMin = Math.Min(vMin, v);
            vMax = Math.Max(vMax, v);
        }

        ulong fieldHash = TerrainRecipe.CoordinateHash(placement, (long)parcel.Id, (long)(parcel.Id >> 32));
        int sowing = FarmCalendar.Sowing(parcel);
        for (long row = (long)Math.Floor(vMin / spacing.Across); row <= (long)Math.Ceiling(vMax / spacing.Across); row++)
        for (long step = (long)Math.Floor(uMin / spacing.Along); step <= (long)Math.Ceiling(uMax / spacing.Along); step++)
        {
            ulong hash = TerrainRecipe.CoordinateHash(fieldHash, row, step);
            if (spacing.Kept < 1 && Part(hash, Draw.Kept) >= spacing.Kept) continue;
            double u, v;
            if (spacing.InRows)
            {
                u = (step + 0.5 + (AlongJitter * ((2 * Part(hash, Draw.Along)) - 1))) * spacing.Along;
                v = (row + (AcrossJitter * ((2 * Part(hash, Draw.Across)) - 1))) * spacing.Across;
            }
            else
            {
                u = (step + Part(hash, Draw.Along)) * spacing.Along;
                v = (row + Part(hash, Draw.Across)) * spacing.Across;
            }

            double x = (u * rx) + (v * ax), z = (u * rz) + (v * az);
            if (x < tile.OriginX || z < tile.OriginZ || x >= tile.OriginX + size || z >= tile.OriginZ + size) continue;
            if (fields.KindIn(parcel, x, z) != FarmGroundKind.Field) continue;
            if (!Arable(soil, x, z) || OnTrail(trodden, x, z)) continue;
            double height = HeightAt(tile, lattice, x, z);
            if (double.IsNaN(height)) continue;
            int variant = (int)(Part(hash, Draw.Variant) * Variants);
            double scale = ScaleMinimum + ((ScaleMaximum - ScaleMinimum) * Part(hash, Draw.Scale));
            records.Add(new VegetationRecord(Key(parcel.Crop, sowing, variant),
                new Vector3((float)(x - tile.OriginX), (float)(height - Sink), (float)(z - tile.OriginZ)), (float)(Part(hash, Draw.Yaw) * Math.Tau), (float)scale));
        }
    }
}
