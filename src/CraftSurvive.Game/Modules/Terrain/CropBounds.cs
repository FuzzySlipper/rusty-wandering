using System.Numerics;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>The layers the fields' own kit pieces are drawn in (#11483).</summary>
internal readonly record struct FieldPieceKeys(uint Gate, uint Rick, uint Scarecrow);

/// <summary>
/// One boundary tile on a worker: the enclosed fields the tile touches, and along each field's edges in the frame they were cut in
/// its boundary's pieces, kept where they fall inside the tile on the field's headland; a field lane through an edge leaves a gap,
/// its gateway, with a gate hung open at its side (#11483). Each field draws its west and north edges, and its east and south ones
/// only where no field lies beyond, so a shared edge is drawn once. Any field the tile touches may also stand its own pieces: a hay
/// meadow its hayricks, a grain field, one in <see cref="ScarecrowOneIn"/>, a scarecrow.
/// </summary>
internal sealed class CropBounds(TerrainRecipe recipe, FarmFields fields, VegetationGround ground, ulong placement,
    IReadOnlyDictionary<FieldBoundary, uint[]> keys, FieldPieceKeys pieces)
{
    /// <summary>The boundary tiles' size (m) and cells.</summary>
    internal const double TileMetres = 64;
    internal const uint TileCells = 8;

    /// <summary>Salted into the world's seed for the boundaries' draws.</summary>
    internal const ulong Seed = 0x5EED_F10A_0000_0004UL;

    /// <summary>Each boundary's spacing along a field's edge (m), how far a piece strays across it, and its size range.</summary>
    internal static readonly Dictionary<FieldBoundary, (double Spacing, double Stray, double Smallest, double Largest, float Sink)> Shapes = new()
    {
        [FieldBoundary.Hedge] = (0.85, 0.3, 0.9, 1.35, 0.1f),
        [FieldBoundary.Wall] = (2.35, 0, 1, 1, 0.05f),
        [FieldBoundary.Wattle] = (3.9, 0, 1, 1, 0.05f),
    };

    /// <summary>The widest a boundary's spacing gets: an edit re-asks the boundary tiles this far about it.</summary>
    internal const long SpacingMost = 4;

    /// <summary>
    /// The boundary records the live field would sample on a tile: for checks without an Engine. Each boundary kind's records come in
    /// the layer its <see cref="FieldBoundary"/> names, the pieces in <paramref name="pieces"/>.
    /// </summary>
    internal static List<VegetationRecord> On(TerrainRecipe recipe, FarmFields fields, VegetationTileRequest tile, FieldPieceKeys pieces)
    {
        Dictionary<FieldBoundary, uint[]> keys = Enum.GetValues<FieldBoundary>().Where(kind => kind != FieldBoundary.None).ToDictionary(kind => kind, kind => new[] { (uint)kind });
        List<VegetationRecord> records = [];
        new CropBounds(recipe, fields, new VegetationGround(recipe), recipe.Configuration.Seed ^ Seed, keys, pieces).Place(tile, records);
        return records;
    }

    private const double BoundProbeMetres = 4, OutsideMetres = 2;

    /// <summary>A gap is looked for this finely along an edge (m), and taken for a gateway only between these widths (m).</summary>
    private const double GateProbeMetres = 1, GateLeastMetres = 1.5, GateMostMetres = 12;

    /// <summary>The hanging post stands this far outside the lane, on the boundary's line (m).</summary>
    private const double GatePostMetres = 0.3;

    /// <summary>A gap's ends are found to this (m) before its post is set beside them.</summary>
    private const double GateEdgeMetres = 0.1;

    /// <summary>A hay meadow stands one to <see cref="RicksMost"/> hayricks; a grain field a scarecrow one in <see cref="ScarecrowOneIn"/>.</summary>
    private const int RicksMost = 3, ScarecrowOneIn = 2;

    /// <summary>A field's pieces stand within this share of its middle, on each side.</summary>
    private const double PieceSpread = 0.6, PieceSink = 0.05, PieceSmallest = 0.9, PieceLargest = 1.1;

    private const long RickSalt = 0x51C4, ScarecrowSalt = 0x5CA7;

    /// <summary>The tile's boundary and field pieces, each standing on the ground under it.</summary>
    internal void Place(VegetationTileRequest tile, List<VegetationRecord> records)
    {
        double size = tile.TileCells * tile.CellSize;
        Dictionary<ulong, FieldParcel> touched = [];
        int probes = (int)Math.Ceiling(size / BoundProbeMetres);
        for (int i = 0; i <= probes; i++)
        for (int j = 0; j <= probes; j++)
        {
            double px = Math.Min(tile.OriginX + (i * BoundProbeMetres), tile.OriginX + size), pz = Math.Min(tile.OriginZ + (j * BoundProbeMetres), tile.OriginZ + size);
            if (fields.At(px, pz) is (FarmGroundKind.Field or FarmGroundKind.Headland, FieldParcel parcel)) touched.TryAdd(parcel.Id, parcel);
        }

        foreach (FieldParcel parcel in touched.Values)
        {
            FieldPieces(tile, size, records, parcel);
            if (!fields.Enclosed(parcel) || fields.Farmland.At(parcel.CentreX, parcel.CentreZ).Owner is not Hinterland owner) continue;
            FieldBoundary kind = fields.BoundaryOf(owner);
            if (kind == FieldBoundary.None || !keys.TryGetValue(kind, out uint[]? layers) || layers.Length == 0) continue;
            double maxX = parcel.MinX + parcel.Width, maxZ = parcel.MinZ + parcel.Depth;
            Edge(tile, size, records, parcel, kind, layers, 0, parcel.MinX, parcel.MinZ, maxX, parcel.MinZ, 0, -1, always: true);
            Edge(tile, size, records, parcel, kind, layers, 1, parcel.MinX, parcel.MinZ, parcel.MinX, maxZ, -1, 0, always: true);
            Edge(tile, size, records, parcel, kind, layers, 2, maxX, parcel.MinZ, maxX, maxZ, 1, 0, always: false);
            Edge(tile, size, records, parcel, kind, layers, 3, parcel.MinX, maxZ, maxX, maxZ, 0, 1, always: false);
        }
    }

    /// <summary>A field's own pieces (#11483): a hay meadow's hayricks, a grain field's scarecrow, about its middle on its own ground.</summary>
    private void FieldPieces(VegetationTileRequest tile, double size, List<VegetationRecord> records, FieldParcel parcel)
    {
        ulong fieldHash = TerrainRecipe.CoordinateHash(placement, (long)parcel.Id, (long)(parcel.Id >> 32));
        (uint layer, int count) = parcel.Crop switch
        {
            CropKind.Hay => (pieces.Rick, 1 + (int)(TerrainRecipe.CoordinateHash(fieldHash, RickSalt, 0) % RicksMost)),
            CropKind.Grain when TerrainRecipe.CoordinateHash(fieldHash, ScarecrowSalt, 0) % ScarecrowOneIn == 0 => (pieces.Scarecrow, 1),
            _ => (0u, 0),
        };
        for (int i = 0; i < count; i++)
        {
            ulong hash = TerrainRecipe.CoordinateHash(fieldHash, i, (long)layer);
            // Spread along the field's diagonal, so a meadow's ricks stand apart.
            double along = (i + 0.5) / count, wander = CropPlanting.Part(hash, CropPlanting.Draw.Across) - 0.5;
            double u = 0.5 + (PieceSpread * (along - 0.5)) + (wander * 0.2), v = 0.5 + (PieceSpread * (CropPlanting.Part(hash, CropPlanting.Draw.Along) - 0.5));
            (double x, double z) = fields.Unwarp(parcel.MinX + (u * parcel.Width), parcel.MinZ + (v * parcel.Depth));
            if (x < tile.OriginX || z < tile.OriginZ || x >= tile.OriginX + size || z >= tile.OriginZ + size) continue;
            if (fields.At(x, z).Kind != FarmGroundKind.Field) continue;
            long column = (long)Math.Floor(x), line = (long)Math.Floor(z);
            if (recipe.OnTrail(column, line) || recipe.InTownYard(column, line)) continue;
            if (ground.At(column, line) is not var (height, top, _, underwater) || underwater || !CropPlanting.Arable(top)) continue;
            float yaw = (float)(CropPlanting.Part(hash, CropPlanting.Draw.Yaw) * Math.Tau);
            double scale = PieceSmallest + ((PieceLargest - PieceSmallest) * CropPlanting.Part(hash, CropPlanting.Draw.Scale));
            records.Add(new VegetationRecord(layer, new Vector3((float)(x - tile.OriginX), (float)(height - PieceSink), (float)(z - tile.OriginZ)), yaw, (float)scale));
        }
    }

    /// <summary>Where a lane's gap through an edge ends, from a probe on the lane, stepping <paramref name="way"/> along the edge.</summary>
    private double GapEnd(double ax, double az, double dx, double dz, double t, int way)
    {
        for (double step = GateEdgeMetres; step <= GateProbeMetres; step += GateEdgeMetres)
        {
            (double x, double z) = fields.Unwarp(ax + (dx * (t + (way * step))), az + (dz * (t + (way * step))));
            if (fields.At(x, z).Kind != FarmGroundKind.Lane) return t + (way * step);
        }

        return t + (way * GateProbeMetres);
    }

    /// <summary>
    /// The gates of one edge (#11483): where a field lane breaks it, a gate hung open on a post at the gap's side, swung in toward
    /// the field, so the lane keeps its way.
    /// </summary>
    private void Gates(VegetationTileRequest tile, double size, List<VegetationRecord> records, double ax, double az, double dx, double dz,
        double length, double nx, double nz, bool always)
    {
        // The gate's +Z is its +X turned a quarter left; it swings in toward the field, against the edge's outward normal.
        bool forward = ((-dz * -nx) + (dx * -nz)) > 0;
        double? start = null;
        for (double t = 0; t <= length + GateProbeMetres; t += GateProbeMetres)
        {
            (double ux, double uz) = fields.Unwarp(ax + (dx * t), az + (dz * t));
            bool lane = t <= length && fields.At(ux, uz).Kind == FarmGroundKind.Lane;
            if (lane)
            {
                start ??= t;
                continue;
            }

            if (start is not double from) continue;
            start = null;
            double to = t - GateProbeMetres, width = to - from + GateProbeMetres;
            if (from <= 0 || t > length || width < GateLeastMetres || width > GateMostMetres) continue;
            double post = forward ? GapEnd(ax, az, dx, dz, from, -1) - GatePostMetres : GapEnd(ax, az, dx, dz, to, 1) + GatePostMetres;
            double sign = forward ? 1 : -1;
            double wx = ax + (dx * post), wz = az + (dz * post);
            (double x, double z) = fields.Unwarp(wx, wz);
            if (x < tile.OriginX || z < tile.OriginZ || x >= tile.OriginX + size || z >= tile.OriginZ + size) continue;
            if (!always)
            {
                (double ox, double oz) = fields.Unwarp(wx + (nx * OutsideMetres), wz + (nz * OutsideMetres));
                if (fields.At(ox, oz).Kind is FarmGroundKind.Field or FarmGroundKind.Headland) continue;
            }

            long column = (long)Math.Floor(x), line = (long)Math.Floor(z);
            if (recipe.OnTrail(column, line) || recipe.InTownYard(column, line)) continue;
            if (ground.At(column, line) is not var (height, _, _, underwater) || underwater) continue;
            (double fx, double fz) = fields.Unwarp(wx + (sign * dx), wz + (sign * dz));
            float yaw = (float)Math.Atan2(-(fz - z), fx - x);
            records.Add(new VegetationRecord(pieces.Gate, new Vector3((float)(x - tile.OriginX), (float)(height - PieceSink), (float)(z - tile.OriginZ)), yaw, 1));
        }
    }

    /// <summary>One edge of a field, from one corner to another in the warped frame, its outward normal (nx, nz).</summary>
    private void Edge(VegetationTileRequest tile, double size, List<VegetationRecord> records, FieldParcel parcel, FieldBoundary kind, uint[] layers,
        int edge, double ax, double az, double bx, double bz, double nx, double nz, bool always)
    {
        (double spacing, double stray, double smallest, double largest, float sink) = Shapes[kind];
        double length = Math.Abs(bx - ax) + Math.Abs(bz - az), dx = (bx - ax) / length, dz = (bz - az) / length;
        // Cheap reject: the edge's world box (the warp moves a point a few metres at most) misses the tile.
        const double Slack = 10;
        if (Math.Max(ax, bx) < tile.OriginX - Slack || Math.Min(ax, bx) > tile.OriginX + size + Slack
            || Math.Max(az, bz) < tile.OriginZ - Slack || Math.Min(az, bz) > tile.OriginZ + size + Slack) return;
        ulong edgeHash = TerrainRecipe.CoordinateHash(placement, (long)parcel.Id, ((long)(parcel.Id >> 32) * 4) + edge);
        int count = (int)Math.Floor(length / spacing);
        for (int step = 0; step <= count; step++)
        {
            ulong hash = TerrainRecipe.CoordinateHash(edgeHash, step, 0);
            double t = Math.Min(length, (step + 0.5) * spacing);
            double across = stray * ((2 * CropPlanting.Part(hash, CropPlanting.Draw.Across)) - 1);
            double wx = ax + (dx * t) + (nx * across), wz = az + (dz * t) + (nz * across);
            (double x, double z) = fields.Unwarp(wx, wz);
            if (x < tile.OriginX || z < tile.OriginZ || x >= tile.OriginX + size || z >= tile.OriginZ + size) continue;
            if (fields.At(x, z).Kind != FarmGroundKind.Headland) continue;
            if (!always)
            {
                (double ox, double oz) = fields.Unwarp(wx + (nx * OutsideMetres), wz + (nz * OutsideMetres));
                if (fields.At(ox, oz).Kind is FarmGroundKind.Field or FarmGroundKind.Headland) continue;
            }

            long column = (long)Math.Floor(x), line = (long)Math.Floor(z);
            if (recipe.OnTrail(column, line) || recipe.InTownYard(column, line)) continue;
            if (ground.At(column, line) is not var (height, top, _, underwater) || underwater || !CropPlanting.Arable(top)) continue;
            float yaw;
            if (kind is FieldBoundary.Wattle or FieldBoundary.Wall)
            {
                // The panel's (or the wall run's) +X along the edge: the Engine turns +X by the yaw about +Y to (cos, -sin).
                (double fx, double fz) = fields.Unwarp(wx + dx, wz + dz);
                yaw = (float)Math.Atan2(-(fz - z), fx - x);
            }
            else
            {
                yaw = (float)(CropPlanting.Part(hash, CropPlanting.Draw.Yaw) * Math.Tau);
            }

            uint layer = layers[(int)(CropPlanting.Part(hash, CropPlanting.Draw.Variant) * layers.Length)];
            double scale = smallest + ((largest - smallest) * CropPlanting.Part(hash, CropPlanting.Draw.Scale));
            records.Add(new VegetationRecord(layer, new Vector3((float)(x - tile.OriginX), (float)(height - sink), (float)(z - tile.OriginZ)), yaw, (float)scale));
        }

        Gates(tile, size, records, ax, az, dx, dz, length, nx, nz, always);
    }
}
