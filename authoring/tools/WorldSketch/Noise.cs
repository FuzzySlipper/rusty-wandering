namespace WorldSketch;

/// <summary>Seeded 3D gradient noise, sampled on the sphere so nothing seams at the date line or the poles.</summary>
internal sealed class Noise
{
    private const int Octaves = 5;
    private const double Lacunarity = 2.03;
    private const double Gain = 0.5;

    private readonly int[] perm = new int[512];
    private readonly double radiusKm;

    internal Noise(int seed, double radiusKm)
    {
        this.radiusKm = radiusKm;
        Random rng = new(seed);
        int[] p = [.. Enumerable.Range(0, 256)];
        for (int i = 255; i > 0; i--)
        {
            int k = rng.Next(i + 1);
            (p[i], p[k]) = (p[k], p[i]);
        }

        for (int i = 0; i < 512; i++) perm[i] = p[i & 255];
    }

    /// <summary>
    /// Fractal noise, about -1 to 1, with features about <paramref name="wavelengthKm"/> across; a higher
    /// <paramref name="gain"/> keeps more of the finer octaves, so the result is rougher.
    /// </summary>
    internal double Fbm(double lat, double lon, double wavelengthKm, double offset = 0, int octaves = Octaves, double gain = Gain)
    {
        (double x, double y, double z) = Geo.Unit(lat, lon);
        double f = radiusKm / wavelengthKm;
        double sum = 0, amplitude = 1, norm = 0;
        for (int o = 0; o < octaves; o++)
        {
            sum += amplitude * Perlin((x * f) + offset, (y * f) + (offset * 0.7), (z * f) - (offset * 1.3));
            norm += amplitude;
            amplitude *= gain;
            f *= Lacunarity;
        }

        return Math.Clamp(sum / norm * 1.8, -1, 1);
    }

    /// <summary>Fractal noise in 0 to 1.</summary>
    internal double Fbm01(double lat, double lon, double wavelengthKm, double offset = 0) =>
        0.5 + (0.5 * Fbm(lat, lon, wavelengthKm, offset));

    /// <summary>Ridged noise in 0 to 1: sharp crests where the gradient noise crosses zero.</summary>
    internal double Ridged(double lat, double lon, double wavelengthKm, double offset = 0)
    {
        (double x, double y, double z) = Geo.Unit(lat, lon);
        double f = radiusKm / wavelengthKm;
        double sum = 0, amplitude = 1, norm = 0;
        for (int o = 0; o < 4; o++)
        {
            double n = 1 - Math.Abs(Perlin((x * f) + offset, (y * f) - offset, (z * f) + (offset * 0.5)));
            sum += amplitude * n * n;
            norm += amplitude;
            amplitude *= Gain;
            f *= Lacunarity;
        }

        return sum / norm;
    }

    private double Perlin(double x, double y, double z)
    {
        double fx = Math.Floor(x), fy = Math.Floor(y), fz = Math.Floor(z);
        int xi = (int)fx & 255, yi = (int)fy & 255, zi = (int)fz & 255;
        x -= fx;
        y -= fy;
        z -= fz;
        double u = Fade(x), v = Fade(y), w = Fade(z);
        int a = perm[xi] + yi, aa = perm[a] + zi, ab = perm[a + 1] + zi;
        int b = perm[xi + 1] + yi, ba = perm[b] + zi, bb = perm[b + 1] + zi;
        return Geo.Lerp(
            Geo.Lerp(
                Geo.Lerp(Grad(perm[aa], x, y, z), Grad(perm[ba], x - 1, y, z), u),
                Geo.Lerp(Grad(perm[ab], x, y - 1, z), Grad(perm[bb], x - 1, y - 1, z), u),
                v),
            Geo.Lerp(
                Geo.Lerp(Grad(perm[aa + 1], x, y, z - 1), Grad(perm[ba + 1], x - 1, y, z - 1), u),
                Geo.Lerp(Grad(perm[ab + 1], x, y - 1, z - 1), Grad(perm[bb + 1], x - 1, y - 1, z - 1), u),
                v),
            w);
    }

    private static double Fade(double t) => t * t * t * ((t * ((t * 6) - 15)) + 10);

    private static double Grad(int hash, double x, double y, double z)
    {
        int h = hash & 15;
        double u = h < 8 ? x : y;
        double v = h < 4 ? y : (h == 12 || h == 14 ? x : z);
        return ((h & 1) == 0 ? u : -u) + ((h & 2) == 0 ? v : -v);
    }
}
