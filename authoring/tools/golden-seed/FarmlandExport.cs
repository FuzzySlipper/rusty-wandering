using System.Text.Json.Nodes;
using CraftSurvive.Game.Modules.WorldGen;

namespace GoldenSeed;

/// <summary>
/// The farmland's layers for the CMS atlas (#11428), written into an export folder by the export and by <c>golden-seed farmland
/// --out</c>: <c>continent/farmland.u8</c>, each continent pixel's band; <c>windows/ID.farmland.u8</c>, each walking-detail
/// window sample's band; and <c>farmland.json</c>, every hinterland with its reaches and its area in each band.
/// </summary>
internal static class FarmlandExport
{
    /// <summary>A continent pixel is read at this many points a side; it takes the commonest band among them if at least this share is farmed or scrub.</summary>
    private const int PixelSamples = 4;
    private const double LeastCover = 0.25;

    /// <summary>Writes the continent's band raster and the hinterland list into an export folder.</summary>
    internal static void Write(WorldMap map, Farmland farmland, string folder, int pixels)
    {
        byte[] bands = new byte[pixels * pixels];
        double pixel = map.Radius * 2 / pixels, sample = pixel / PixelSamples;
        int bandCount = Enum.GetValues<FarmBand>().Length;
        Parallel.For(0, pixels, row =>
        {
            int[] counts = new int[bandCount];
            for (int column = 0; column < pixels; column++)
            {
                Array.Clear(counts);
                double west = -map.Radius + (column * pixel), north = -map.Radius + (row * pixel);
                for (int sz = 0; sz < PixelSamples; sz++)
                for (int sx = 0; sx < PixelSamples; sx++)
                    counts[(int)farmland.At(west + ((sx + 0.5) * sample), north + ((sz + 0.5) * sample)).Band]++;
                int covered = (PixelSamples * PixelSamples) - counts[(int)FarmBand.None];
                if (covered < LeastCover * PixelSamples * PixelSamples) continue;
                int best = 1;
                for (int b = 2; b < bandCount; b++) if (counts[b] > counts[best]) best = b;
                bands[(row * pixels) + column] = (byte)best;
            }
        });
        Directory.CreateDirectory(Path.Combine(folder, "continent"));
        File.WriteAllBytes(Path.Combine(folder, "continent", "farmland.u8"), bands);

        int[,] tally = farmland.Tally();
        double nodeKm2 = farmland.Grid.Spacing * farmland.Grid.Spacing / 1e6;
        JsonArray hinterlands = [];
        foreach (Hinterland h in farmland.Hinterlands)
            hinterlands.Add(new JsonObject
            {
                ["key"] = h.Settlement.Key, ["name"] = h.Settlement.Name, ["kind"] = h.Settlement.Kind.ToString(),
                ["x"] = Math.Round(h.Settlement.X), ["z"] = Math.Round(h.Settlement.Z),
                ["close"] = Math.Round(h.CloseMetres), ["infield"] = Math.Round(h.InfieldMetres), ["outfield"] = Math.Round(h.OutfieldMetres), ["scrub"] = Math.Round(h.ScrubMetres),
                ["km2"] = new JsonObject
                {
                    ["close"] = Math.Round(tally[h.Index, (int)FarmBand.Close] * nodeKm2, 2), ["infield"] = Math.Round(tally[h.Index, (int)FarmBand.Infield] * nodeKm2, 2),
                    ["outfield"] = Math.Round(tally[h.Index, (int)FarmBand.Outfield] * nodeKm2, 2), ["scrub"] = Math.Round(tally[h.Index, (int)FarmBand.Scrub] * nodeKm2, 2),
                },
            });
        File.WriteAllText(Path.Combine(folder, "farmland.json"), new JsonObject
        {
            ["bands"] = new JsonArray([.. Enum.GetNames<FarmBand>().Select(name => (JsonNode)name)]),
            ["unfarmed"] = new JsonArray([.. SettledLand.All(map).Where(s => !farmland.Hinterlands.Any(h => h.Settlement.Key == s.Key)).Select(s => (JsonNode)s.Key)]),
            ["hinterlands"] = hinterlands,
        }.ToJsonString());
    }

    /// <summary>Writes one walking-detail window's bands: a sample every <paramref name="step"/> metres over its square, rows running +Z.</summary>
    internal static void WriteWindow(Farmland farmland, string folder, string id, double x, double z, long half, long step)
    {
        int side = (int)((2 * half / step) + 1);
        byte[] bands = new byte[side * side];
        Parallel.For(0, side, row =>
        {
            for (int column = 0; column < side; column++)
                bands[(row * side) + column] = (byte)farmland.At(x - half + (column * step), z - half + (row * step)).Band;
        });
        Directory.CreateDirectory(Path.Combine(folder, "windows"));
        File.WriteAllBytes(Path.Combine(folder, "windows", id + ".farmland.u8"), bands);
    }
}
