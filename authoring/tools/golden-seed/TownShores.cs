using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Towns against their shores (#10004): for each settlement a plan of the walked geography about its waterfront, before any pad
/// is laid, with the waterfront where the estimate stood it and where the measured shore stands it now, and the town's piers. Water
/// is blue (deeper darker), land shaded by its height over the water; the estimate is yellow, the measured seat and piers red. A
/// census line a town says how far the estimate was off, where each pier ends, its grid and its plan of blocks (#11403).
/// </summary>
internal static class TownShores
{
    private const double PlanMetres = 128, PixelMetres = 0.25, LineHalfMetres = 30, Stroke = 0.35;
    private static readonly byte[] Estimate = [0xF2, 0xC9, 0x4C], Measured = [0xE0, 0x3A, 0x3A], Seat = [0xFF, 0xFF, 0xFF];

    internal static int Run(WorldMap map, TerrainRecipe recipe, TownContent content, string output, Action<string> log)
    {
        Directory.CreateDirectory(output);
        MapRegions regions = MapRegions.For(map);
        MapDrainage drainage = regions.Drainage;
        ulong seed = map.Configuration.Contract.GeographyNoiseSeed;
        double GroundAt(double x, double z) => recipe.ContinuousHeightAt((long)Math.Floor(x), (long)Math.Floor(z)) + TerrainConstants.GroundTopFace;
        double DepthAt(double x, double z)
        {
            long column = (long)Math.Floor(x), row = (long)Math.Floor(z);
            return recipe.WaterSurfaceAt(column, row) - recipe.ContinuousHeightAt(column, row);
        }

        IReadOnlyList<Settlement> chosen = Settlements.Choose(map, ContinentDesign.For(map.Configuration.Size), drainage);
        StringBuilder census = new();
        foreach (Settlement seated in Settlements.For(map))
        {
            Settlement estimate = Settlements.Seat(chosen.Single(s => s.Name == seated.Name), drainage.Shaped(seated.Reach));
            TownSite? now = TownSite.For(seated, content, GroundAt, DepthAt);
            TownGround ground = seated.Ground;
            double off = ((estimate.Ground.X - ground.X) * ground.FacingX) + ((estimate.Ground.Z - ground.Z) * ground.FacingZ);
            (double X, double Z) front = (ground.X + (ground.FacingX * TownGround.Waterfront), ground.Z + (ground.FacingZ * TownGround.Waterfront));

            int pixels = (int)(PlanMetres / PixelMetres);
            byte[] rgb = new byte[pixels * pixels * 3];
            double Left(int column) => front.X - (PlanMetres / 2) + ((column + 0.5) * PixelMetres);
            double Top(int row) => front.Z - (PlanMetres / 2) + ((row + 0.5) * PixelMetres);
            Parallel.For(0, pixels, row =>
            {
                for (int column = 0; column < pixels; column++)
                {
                    double x = Left(column), z = Top(row);
                    MapSample sample = regions.Sample(x, z);
                    double surface = WaterRules.Surface(sample), natural = TerrainRecipe.NaturalGround(seed, sample, x, z);
                    double over = natural - surface;
                    byte[] colour = over < 0
                        ? Mix([0x5C, 0x9C, 0xD6], [0x1E, 0x3F, 0x73], Math.Clamp(-over / 3, 0, 1))
                        : Mix([0xA9, 0xC2, 0x7A], [0x6E, 0x5A, 0x3E], Math.Clamp(over / 8, 0, 1));
                    colour.CopyTo(rgb, ((row * pixels) + column) * 3);
                }
            });

            void Segment((double X, double Z) a, (double X, double Z) b, byte[] colour, double half)
            {
                double length = Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Z - a.Z, 2));
                for (double t = 0; t <= length; t += PixelMetres / 2)
                {
                    double x = a.X + ((b.X - a.X) * t / Math.Max(length, 1e-9)), z = a.Z + ((b.Z - a.Z) * t / Math.Max(length, 1e-9));
                    for (double dz = -half; dz <= half; dz += PixelMetres)
                        for (double dx = -half; dx <= half; dx += PixelMetres)
                        {
                            int column = (int)Math.Floor((x + dx - front.X + (PlanMetres / 2)) / PixelMetres), row = (int)Math.Floor((z + dz - front.Z + (PlanMetres / 2)) / PixelMetres);
                            if (column >= 0 && row >= 0 && column < pixels && row < pixels) colour.CopyTo(rgb, ((row * pixels) + column) * 3);
                        }
                }
            }

            void Waterfront(TownGround at, byte[] colour)
            {
                (double X, double Z) centre = (at.X + (at.FacingX * TownGround.Waterfront), at.Z + (at.FacingZ * TownGround.Waterfront));
                Segment((centre.X - (at.FacingZ * LineHalfMetres), centre.Z + (at.FacingX * LineHalfMetres)),
                    (centre.X + (at.FacingZ * LineHalfMetres), centre.Z - (at.FacingX * LineHalfMetres)), colour, Stroke);
                Segment((at.X, at.Z), (at.X, at.Z), Seat, 1);
            }

            // The plan's piers as the town stands them: fitted to the measured water, or dropped where none is deep enough.
            string Piers(TownSite? site)
            {
                if (site is null) return "no plan";
                List<string> ends = [];
                foreach (TownPiece pier in site.Pieces.Where(piece => piece.Pier))
                {
                    Vector3 along = Vector3.Transform(Vector3.UnitX, site.Frame.Turn(pier.Yaw)) * content.Kit[pier.Piece].Max.X;
                    (double x, _, double z) = site.Frame.World(pier.At);
                    Segment((x, z), (x + along.X, z + along.Z), Measured, 1.6);
                    ends.Add(string.Create(CultureInfo.InvariantCulture, $"{pier.Piece} ends over {Math.Max(0, DepthAt(x + along.X, z + along.Z)):F1} m of water"));
                }

                int laid = site.Plan.All().Sum(cell => content.Variants[cell.Cell.Variant].Pieces.Count(piece => piece.Pier));
                if (laid > ends.Count) ends.Add($"{laid - ends.Count} of {laid} piers dropped: no water deep enough within their slide");
                return ends.Count == 0 ? "no pier" : string.Join(", ", ends);
            }

            string piers = Piers(now);
            Waterfront(estimate.Ground, Estimate);
            Waterfront(ground, Measured);
            string name = seated.Name.ToLowerInvariant().Replace(' ', '-');
            WritePng(Path.Combine(output, $"{name}.png"), pixels, pixels, rgb);
            string line = string.Create(CultureInfo.InvariantCulture,
                $"{seated.Name} ({seated.Kind}) at {seated.X:F0},{seated.Z:F0} facing {seated.Ground.FacingX:F2},{seated.Ground.FacingZ:F2}: {(seated.ShoreMeasured ? "measured" : "ESTIMATED")}, estimate {off:+0.0;-0.0} m off the measured waterfront; piers: {piers}; {Grid(seated.Ground.Grid)}; {(now is null ? "no plan" : $"plan {now.Plan.Source}, arrival {now.Plan.Arrival} at column {now.Plan.ArrivalColumn}: {now.Plan.Describe}")}");
            census.AppendLine(line);
            log(line);
        }

        foreach (Settlement steep in Settlements.PassedOver(map))
        {
            string line = $"{steep.Name} ({steep.Kind}): passed over, too steep; {Grid(steep.Ground.Grid)}";
            census.AppendLine(line);
            log(line);
        }

        File.WriteAllText(Path.Combine(output, "town-shores.txt"), census.ToString());
        return 0;
    }

    private static byte[] Mix(byte[] a, byte[] b, double t) => [.. a.Zip(b, (x, y) => (byte)Math.Round(x + ((y - x) * t)))];

    /// <summary>An 8-bit RGB PNG, rows unfiltered.</summary>
    private static void WritePng(string path, int width, int height, byte[] rgb)
    {
        using MemoryStream raw = new();
        using (ZLibStream zlib = new(raw, CompressionLevel.Optimal, leaveOpen: true))
            for (int row = 0; row < height; row++)
            {
                zlib.WriteByte(0);
                zlib.Write(rgb, row * width * 3, width * 3);
            }

        using FileStream file = File.Create(path);
        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        byte[] header = new byte[13];
        BinaryPrimitivesBigEndian(header, 0, width);
        BinaryPrimitivesBigEndian(header, 4, height);
        header[8] = 8;
        header[9] = 2;
        Chunk(file, "IHDR", header);
        Chunk(file, "IDAT", raw.ToArray());
        Chunk(file, "IEND", []);
    }

    private static void Chunk(Stream file, string type, byte[] data)
    {
        byte[] length = new byte[4];
        BinaryPrimitivesBigEndian(length, 0, data.Length);
        file.Write(length);
        byte[] typed = [.. Encoding.ASCII.GetBytes(type), .. data];
        file.Write(typed);
        byte[] crc = new byte[4];
        BinaryPrimitivesBigEndian(crc, 0, (int)Crc(typed));
        file.Write(crc);
    }

    private static void BinaryPrimitivesBigEndian(byte[] buffer, int offset, int value) =>
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset), value);

    private static uint Crc(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }

        return ~crc;
    }

    /// <summary>A town's grid (#11402): its size, how it fit, and its blocks' levels, landward column first, each column's rows across.</summary>
    private static string Grid(TownGrid grid) => string.Create(CultureInfo.InvariantCulture,
        $"grid {grid.Columns}x{grid.Rows} {grid.Fit}, levels {string.Join(" | ", Enumerable.Range(0, grid.Columns).Select(c => string.Join(" ", Enumerable.Range(0, grid.Rows).Select(r => grid.Level(c, r).ToString("F0", CultureInfo.InvariantCulture)))))}");
}
