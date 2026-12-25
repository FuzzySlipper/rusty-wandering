using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>
/// The world this run generates: its seed, its extent and the generator version. The product has
/// one scene - the generated world - and this is its identity. Pure value data shared down into
/// Layer 1 geography without pulling in <see cref="TerrainRecipe"/> or Engine-backed draws.
/// </summary>
internal readonly partial record struct TerrainConfiguration(ulong Seed, int Size, uint GeneratorVersion)
{
    internal const ulong DefaultSeed = 0x4352_4146_5453_5552UL;
    internal const int DefaultSize = 10_240;
    internal const int MinimumSize = 32;
    internal const int MaximumSize = MapScale.ContinentalMaximumSize;
    internal const uint CurrentGeneratorVersion = 111;
    internal const uint GeographySeedVersion = 17;
    internal const ulong VersionSpread = 0x9e3779b97f4a7c15UL;

    /// <summary>The starting world when no compatible map has been saved.</summary>
    internal static TerrainConfiguration Default => new(DefaultSeed, DefaultSize, CurrentGeneratorVersion);

    internal TerrainConfiguration(ulong seed, int size)
        : this(seed, size, CurrentGeneratorVersion)
    {
    }

    /// <summary>The stable geography noise seed derived from <see cref="Seed"/> and <see cref="GeographySeedVersion"/>.</summary>
    internal ulong GeographyNoiseSeed => Seed ^ unchecked(GeographySeedVersion * VersionSpread);

    internal TerrainConfiguration Validate()
    {
        if (Size < MinimumSize || Size > MaximumSize || !MapScale.IsValidSize(Size))
        {
            throw new ArgumentOutOfRangeException(nameof(Size), Size,
                $"Terrain size must be a regional {MinimumSize}..={MapScale.RegionalMaximumSize} or a continental {MapScale.ContinentalMinimumSize}..={MapScale.ContinentalMaximumSize}.");
        }

        if ((Size & 1) != 0)
        {
            throw new ArgumentException("Terrain size must be even.", nameof(Size));
        }

        return this;
    }
}
