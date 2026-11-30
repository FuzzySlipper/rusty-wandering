using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// The walked relief (#11264): the walking ground's height every <see cref="DefaultStep"/> metres over every region tile with
/// land, for the CMS relief view. It is its own command, so the regular export stays lean and the layer is rerun alone.
/// Each tile is a square of (spacing / step + 1)² heights about the region tile's centre, so neighbours share their edge
/// samples; rows run +Z (south) and columns +X (east). A height is int16 metres (<see cref="OffMap"/> off the map),
/// stored as the difference to the sample west of it in its row (the first as is, wrapping in int16) and gzipped.
/// </summary>
internal static class ReliefExport
{
    /// <summary>The default sample step: finer adds little in the CMS's measure (sub-raster relief 80.7 m at 32 m, 83.1 at 16).</summary>
    internal const int DefaultStep = 32;
    internal const short OffMap = short.MinValue;
    /// <summary>The manifest's format: bump when a tile's encoding changes, so the CMS refuses what it cannot read.</summary>
    private const int Format = 1;
    /// <summary>Region tiles built in parallel ahead of a row: each fills cores of its own and holds about 30 MB.</summary>
    private const int MostRegionWorkers = 4;
    private const int RegionWorkerShare = 4;

    internal static int Run(WorldMap map, TerrainRecipe recipe, int step, string output, int workers, Func<int, int, bool> allSea,
        JsonObject source, Action<string> log)
    {
        if (step <= 0 || MapRegions.TileSpacing % step != 0) throw new ArgumentException($"The relief step must divide the region tile spacing ({MapRegions.TileSpacing} m).");
        MapRegions regions = MapRegions.For(map);
        int side = (int)(MapRegions.TileSpacing / step) + 1;
        long radius = map.Configuration.Size / 2;
        (int lowX, int lowZ) = MapRegions.TileAt(-radius, -radius);
        (int highX, int highZ) = MapRegions.TileAt(radius, radius);
        string folder = Path.Combine(output, "relief");
        string work = folder + ".partial";
        if (Directory.Exists(work)) Directory.Delete(work, true);
        string tilesFolder = Path.Combine(work, step.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(tilesFolder);

        Stopwatch total = Stopwatch.StartNew();
        double regionSeconds = 0, sampleSeconds = 0;
        long bytes = 0;
        JsonArray written = [];
        int regionWorkers = Math.Clamp(workers / RegionWorkerShare, 1, MostRegionWorkers);
        for (int tz = lowZ; tz <= highZ; tz++)
        {
            List<int> row = [.. Enumerable.Range(lowX, highX - lowX + 1).Where(tx => !allSea(tx, tz))];
            if (row.Count == 0) continue;

            // The row's region tiles and their neighbours, built ahead in parallel as the export builds them.
            Stopwatch clock = Stopwatch.StartNew();
            HashSet<(int X, int Z)> needed = [];
            foreach (int tx in row)
            for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                if (!regions.IsReady((tx + dx, tz + dz))) needed.Add((tx + dx, tz + dz));
            Parallel.ForEach(needed, new ParallelOptions { MaxDegreeOfParallelism = regionWorkers }, key =>
            {
                try
                {
                    _ = regions.Tile(key);
                }
                catch (Exception failure) when (failure is not OutOfMemoryException)
                {
                    // A region tile that cannot be built fails the relief tile that reads it, below, not the whole run.
                }
            });
            regionSeconds += clock.Elapsed.TotalSeconds;

            clock.Restart();
            Parallel.ForEach(row, new ParallelOptions { MaxDegreeOfParallelism = workers }, tx =>
            {
                byte[] encoded = Encode(Sample(map, recipe, tx, tz, step, side), side);
                string path = Path.Combine(tilesFolder, $"{tx}_{tz}.i16.gz");
                using (FileStream file = File.Create(path))
                using (GZipStream gzip = new(file, CompressionLevel.Optimal))
                    gzip.Write(encoded);
                Interlocked.Add(ref bytes, new FileInfo(path).Length);
            });
            sampleSeconds += clock.Elapsed.TotalSeconds;
            foreach (int tx in row) written.Add(new JsonArray(tx, tz));
            log($"relief: row {tz} ({row.Count} tiles), {total.Elapsed.TotalSeconds:F0} s so far");
        }

        JsonObject manifest = new()
        {
            ["$comment"] = "The walked relief (#11264), from golden-seed relief: the walking ground's height every step metres over each region tile with land, for the CMS relief view. Tiles are side² int16 metres about the region tile's centre (tile * spacing), rows +Z, columns +X; each row is stored as differences to the sample west of it (the first as is, wrapping in int16), gzipped; -32768 is off the map.",
            ["format"] = Format,
            ["step"] = step,
            ["spacing"] = MapRegions.TileSpacing,
            ["side"] = side,
            ["offMap"] = OffMap,
            ["folder"] = step.ToString(CultureInfo.InvariantCulture),
            ["tiles"] = written,
            ["bytes"] = bytes,
            ["source"] = source,
            ["seconds"] = new JsonObject
            {
                ["total"] = Math.Round(total.Elapsed.TotalSeconds, 1),
                ["regions"] = Math.Round(regionSeconds, 1),
                ["sampling"] = Math.Round(sampleSeconds, 1),
            },
            ["workers"] = workers,
        };
        File.WriteAllText(Path.Combine(work, "manifest.json"), manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.Move(work, folder);
        log($"relief: {written.Count} tiles at {step} m, {bytes / 1e6:F0} MB, in {total.Elapsed.TotalSeconds:F0} s " +
            $"(regions {regionSeconds:F0} s, sampling {sampleSeconds:F0} s) to {folder}");
        return 0;
    }

    /// <summary>The walking ground's height over one region tile, side² samples about its centre.</summary>
    internal static short[] Sample(WorldMap map, TerrainRecipe recipe, int tileX, int tileZ, int step, int side)
    {
        (double centreX, double centreZ) = MapRegions.Centre((tileX, tileZ));
        long minX = (long)centreX - (long)(MapRegions.TileSpacing / 2), minZ = (long)centreZ - (long)(MapRegions.TileSpacing / 2);
        short[] heights = new short[side * side];
        for (int row = 0; row < side; row++)
        for (int column = 0; column < side; column++)
        {
            long x = minX + ((long)column * step), z = minZ + ((long)row * step);
            heights[(row * side) + column] = map.Contains(x, z)
                ? (short)Math.Clamp(recipe.ColumnAt(x, z).Surface, short.MinValue + 1, short.MaxValue)
                : OffMap;
        }

        return heights;
    }

    /// <summary>Each row as differences to the sample west of it, wrapping in int16; little-endian bytes.</summary>
    internal static byte[] Encode(short[] heights, int side)
    {
        short[] deltas = new short[heights.Length];
        for (int row = 0; row < side; row++)
        {
            short previous = 0;
            for (int column = 0; column < side; column++)
            {
                short value = heights[(row * side) + column];
                deltas[(row * side) + column] = unchecked((short)(value - previous));
                previous = value;
            }
        }

        return MemoryMarshal.AsBytes(deltas.AsSpan()).ToArray();
    }

    /// <summary>
    /// The tile encoding survives a round trip (#11264): steep steps both ways, the int16 extremes and off-map samples, which
    /// wrap in a row's differences. Run by <c>golden-seed check</c>.
    /// </summary>
    internal static bool CheckEncoding(Action<string> log)
    {
        const int side = 4;
        short[] heights = [OffMap, OffMap, 1200, 1180, short.MaxValue, -300, OffMap, 4, 0, 0, 0, 0, 5200, -12, short.MaxValue, OffMap];
        short[] back = Decode(Encode(heights, side), side);
        bool same = heights.AsSpan().SequenceEqual(back);
        log(same ? "relief encoding: round trip holds" : "relief encoding: round trip FAILED");
        return same;
    }

    /// <summary>The inverse of <see cref="Encode"/>, for the check.</summary>
    internal static short[] Decode(byte[] encoded, int side)
    {
        short[] deltas = MemoryMarshal.Cast<byte, short>(encoded).ToArray();
        short[] heights = new short[deltas.Length];
        for (int row = 0; row < side; row++)
        {
            short previous = 0;
            for (int column = 0; column < side; column++)
            {
                previous = unchecked((short)(previous + deltas[(row * side) + column]));
                heights[(row * side) + column] = previous;
            }
        }

        return heights;
    }
}
