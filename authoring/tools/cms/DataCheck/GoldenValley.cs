using System.Buffers.Binary;
using System.Text.Json;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Resolves valley keys, <see cref="ValleyGeography"/>, and primary settler shading over a golden-seed export
/// (<c>drainage.json</c>, <c>manifest.json</c>, and optional <c>continent/*</c> rasters) so Studio's offline Culture
/// and People previews match <c>WorldValley.Resolve</c> in the game (#11726).
/// </summary>
internal sealed class GoldenValley
{
    private const byte SeaWaterCode = 1;

    private readonly int[] downstream;
    private readonly double[] catchment;
    private readonly string[] reachKeys;
    private readonly bool[] isMouth;
    private readonly double[][] points;
    private readonly int keldMouth;
    private readonly double radius;
    private readonly int pixels;
    private readonly double metresPerPixel;
    private readonly byte[]? biomeRaster;
    private readonly byte[]? waterRaster;
    private readonly byte[]? elevationBytes;
    private readonly byte[]? moistureBytes;

    private GoldenValley(
        int[] downstream,
        double[] catchment,
        string[] reachKeys,
        bool[] isMouth,
        double[][] points,
        int keldMouth,
        double radius,
        int pixels,
        double metresPerPixel,
        byte[]? biomeRaster,
        byte[]? waterRaster,
        byte[]? elevationBytes,
        byte[]? moistureBytes)
    {
        this.downstream = downstream;
        this.catchment = catchment;
        this.reachKeys = reachKeys;
        this.isMouth = isMouth;
        this.points = points;
        this.keldMouth = keldMouth;
        this.radius = radius;
        this.pixels = pixels;
        this.metresPerPixel = metresPerPixel;
        this.biomeRaster = biomeRaster;
        this.waterRaster = waterRaster;
        this.elevationBytes = elevationBytes;
        this.moistureBytes = moistureBytes;
    }

    internal int ReachCount => downstream.Length;
    internal double Catchment(int reach) => catchment[reach];
    internal double[] Points(int reach) => points[reach];

    internal static GoldenValley Load(string golden)
    {
        using JsonDocument drainage = JsonDocument.Parse(File.ReadAllText(Path.Combine(golden, "drainage.json")));
        JsonElement[] reaches = [.. drainage.RootElement.GetProperty("reaches").EnumerateArray()];
        int[] downstream = new int[reaches.Length];
        double[] catchment = new double[reaches.Length];
        string[] reachKeys = new string[reaches.Length];
        bool[] isMouth = new bool[reaches.Length];
        double[][] points = new double[reaches.Length][];

        for (int k = 0; k < reaches.Length; k++)
        {
            JsonElement reach = reaches[k];
            int id = reach.GetProperty("id").GetInt32();
            if (id != k) throw new InvalidDataException($"drainage.json lists reach {id} at {k}.");
            downstream[k] = reach.TryGetProperty("downstream", out JsonElement d) && d.ValueKind == JsonValueKind.Number ? d.GetInt32() : -1;
            catchment[k] = reach.GetProperty("catchmentKm2").GetDouble();
            reachKeys[k] = reach.GetProperty("key").GetString() ?? "";
            isMouth[k] = (reach.TryGetProperty("mouth", out JsonElement m) && m.ValueKind == JsonValueKind.True) || downstream[k] < 0;
            points[k] = reach.TryGetProperty("points", out JsonElement p) && p.ValueKind == JsonValueKind.Array
                ? [.. p.EnumerateArray().Select(item => item.GetDouble())]
                : [];
        }

        int keldMouth = -1;
        double largestMouthCatchment = 0;
        for (int k = 0; k < reaches.Length; k++)
        {
            if (isMouth[k] && catchment[k] >= TownCulture.TrunkCatchmentKm2 && catchment[k] > largestMouthCatchment)
            {
                largestMouthCatchment = catchment[k];
                keldMouth = k;
            }
        }

        double radius = 0;
        int pixels = 0;
        double metresPerPixel = 0;
        string manifestPath = Path.Combine(golden, "manifest.json");
        if (File.Exists(manifestPath))
        {
            using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
            if (manifest.RootElement.TryGetProperty("world", out JsonElement worldEl)
                && worldEl.TryGetProperty("radius", out JsonElement radEl) && radEl.ValueKind == JsonValueKind.Number)
            {
                radius = radEl.GetDouble();
            }

            if (manifest.RootElement.TryGetProperty("continent", out JsonElement contEl) && contEl.ValueKind == JsonValueKind.Object)
            {
                if (contEl.TryGetProperty("pixels", out JsonElement pxEl) && pxEl.ValueKind == JsonValueKind.Number)
                    pixels = pxEl.GetInt32();
                if (contEl.TryGetProperty("metresPerPixel", out JsonElement mppEl) && mppEl.ValueKind == JsonValueKind.Number)
                    metresPerPixel = mppEl.GetDouble();
            }
        }

        byte[]? biome = TryReadRaster(Path.Combine(golden, "continent", "biome.u8"), pixels * pixels);
        byte[]? water = TryReadRaster(Path.Combine(golden, "continent", "water.u8"), pixels * pixels);
        byte[]? elev = TryReadRaster(Path.Combine(golden, "continent", "elevation.f32"), pixels * pixels * 4);
        byte[]? moist = TryReadRaster(Path.Combine(golden, "continent", "moisture.f32"), pixels * pixels * 4);

        return new GoldenValley(downstream, catchment, reachKeys, isMouth, points, keldMouth, radius, pixels, metresPerPixel,
            biome, water, elev, moist);
    }

    internal (string ValleyKey, ValleyGeography Geography) Resolve(int reach, double x, double z)
    {
        int valleyReach = ValleyRegion.ValleyReach(reach, k => downstream[k], k => catchment[k], downstream.Length);
        string key;
        double vx, vz;
        if (valleyReach >= 0)
        {
            key = reachKeys[valleyReach];
            double[] pts = points[valleyReach];
            if (pts.Length >= 2)
            {
                int mid = (pts.Length / 2) & ~1;
                vx = pts[mid];
                vz = pts[mid + 1];
            }
            else
            {
                (vx, vz) = (x, z);
            }
        }
        else
        {
            key = ValleyRegion.Key(-1, _ => -1, _ => 0, _ => "", 0, x, z);
            (vx, vz) = ValleyRegion.CellCentre(x, z);
        }

        MapBiome? biome = SampleBiome(vx, vz);
        double? elevation = SampleFloat(elevationBytes, vx, vz);
        double? moisture = SampleFloat(moistureBytes, vx, vz);
        bool onKeld = valleyReach >= 0
            && keldMouth >= 0
            && ValleyRegion.MouthReach(valleyReach, k => downstream[k], downstream.Length) == keldMouth;
        double catchKm2 = valleyReach >= 0 ? catchment[valleyReach] : 0;
        bool mouth = valleyReach >= 0 && isMouth[valleyReach];
        bool nearSea = mouth || (waterRaster is not null && ValleyRegion.IsNearSea(vx, vz, IsSea));
        double? normX = radius > 0 ? vx / radius : null;
        double? normZ = radius > 0 ? vz / radius : null;

        ValleyGeography geography = ValleyRegion.Classify(
            biome, elevation, moisture, onKeld, valleyReach >= 0, catchKm2, mouth, nearSea, normX, normZ);
        return (key, geography);
    }

    private int PixelIndex(double x, double z)
    {
        int px = Math.Clamp((int)Math.Floor((x + radius) / metresPerPixel), 0, pixels - 1);
        int pz = Math.Clamp((int)Math.Floor((z + radius) / metresPerPixel), 0, pixels - 1);
        return (pz * pixels) + px;
    }

    private MapBiome? SampleBiome(double x, double z)
    {
        if (biomeRaster is null || pixels <= 0 || metresPerPixel <= 0) return null;
        byte raw = biomeRaster[PixelIndex(x, z)];
        return Enum.IsDefined((MapBiome)raw) ? (MapBiome)raw : null;
    }

    private double? SampleFloat(byte[]? bytes, double x, double z)
    {
        if (bytes is null || pixels <= 0 || metresPerPixel <= 0) return null;
        int offset = PixelIndex(x, z) * 4;
        return BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset, 4));
    }

    private bool IsSea(double x, double z) =>
        waterRaster is not null && pixels > 0 && metresPerPixel > 0 && waterRaster[PixelIndex(x, z)] == SeaWaterCode;

    private static byte[]? TryReadRaster(string path, int expectedBytes)
    {
        if (expectedBytes <= 0 || !File.Exists(path)) return null;
        byte[] data = File.ReadAllBytes(path);
        return data.Length == expectedBytes ? data : null;
    }
}
