using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>
/// Walked-world members of <see cref="TerrainConfiguration"/> kept in Layer 3 (<c>Walked/</c>)
/// so the pure 3-field world identity in <c>Modules/Terrain/TerrainConfiguration.cs</c> does not
/// pull <see cref="TerrainGeneratorContract"/> or <see cref="TerrainRecipe"/> into Layers 1–2.
/// </summary>
internal readonly partial record struct TerrainConfiguration
{
    /// <summary>The versioned identity walked generation draws from.</summary>
    internal TerrainGeneratorContract Contract => new(Seed, GeneratorVersion, Size);

    internal TerrainRecipe CreateRecipe(ITerrainDraws draws) => new(this.Validate(), draws);

    internal TerrainRecipe CreateRecipe(ITerrainDraws draws, WorldMap map, Func<Settlement, TownGround?>? townGround = null) =>
        new(this.Validate(), draws, map, townGround);
}
