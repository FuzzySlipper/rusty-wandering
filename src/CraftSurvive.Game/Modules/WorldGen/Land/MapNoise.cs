using System.Numerics;
using RustyWorlds.Land;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// Seeded 2D noise for fields as wide as the map. The gradient noise is Rusty Worlds', so that the land's steps and what this game
/// lays over them read one field. The value noise and the hash are the game's own.
/// </summary>
internal static class MapNoise
{
    /// <summary>Gradient noise, roughly -1 to 1, at metres divided by a wavelength.</summary>
    internal static double Gradient(ulong seed, double x, double z) => LandNoise.Gradient(seed, x, z);

    /// <summary>Several octaves of it, of which only the first <paramref name="terms"/> count: what a coarser lattice can show of the same field.</summary>
    internal static double Fbm(ulong seed, double x, double z, int octaves, double persistence, int terms = int.MaxValue) =>
        LandNoise.Fbm(seed, x, z, octaves, persistence, terms);

    /// <summary>Sharp-crested ridges, 0 to 1.</summary>
    internal static double Ridged(ulong seed, double x, double z, int octaves, double persistence) => LandNoise.Ridged(seed, x, z, octaves, persistence);

    internal static double Smooth(double v) => LandNoise.Smooth(v);

    /// <summary>Smoothstep-interpolated 2D value noise in [0, 1] at a metre scale.</summary>
    internal static double Value(ulong seed, double x, double z, int scale)
    {
        long cellX = (long)Math.Floor(x / scale);
        long cellZ = (long)Math.Floor(z / scale);
        double localX = (x - cellX * scale) / scale;
        double localZ = (z - cellZ * scale) / scale;
        double blendX = Smooth(localX);
        double blendZ = Smooth(localZ);
        double near = Lerp(HashUnit(CoordinateHash(seed, cellX, cellZ)),
            HashUnit(CoordinateHash(seed, cellX + 1, cellZ)), blendX);
        double far = Lerp(HashUnit(CoordinateHash(seed, cellX, cellZ + 1)),
            HashUnit(CoordinateHash(seed, cellX + 1, cellZ + 1)), blendX);
        return Lerp(near, far, blendZ);
    }

    private static double Lerp(double left, double right, double amount) => left + ((right - left) * amount);

    internal static double HashUnit(ulong value) => (value >> GenerationConstants.HashFractionShift)
        / (double)GenerationConstants.HashFractionMaximum;

    internal static ulong CoordinateHash(ulong seed, long x, long z)
    {
        unchecked
        {
            ulong value = seed ^ ((ulong)x * GenerationConstants.CoordinateXMultiplier);
            value ^= BitOperations.RotateLeft((ulong)z, GenerationConstants.CoordinateRotation)
                * GenerationConstants.CoordinateZMultiplier;
            value ^= value >> GenerationConstants.FirstHashShift;
            value *= GenerationConstants.CoordinateZMultiplier;
            value ^= value >> GenerationConstants.SecondHashShift;
            return (value * GenerationConstants.CoordinateHashMultiplier) ^ (value >> GenerationConstants.FinalHashShift);
        }
    }

    internal static double Unit(ulong seed, long a, long b) => HashUnit(CoordinateHash(seed, a, b));
}
