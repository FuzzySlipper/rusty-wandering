using System.Numerics;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Travel;

/// <summary>
/// The expedition's sled (#9473, Den design/overland-travel-mode): a place in the world. On the map it travels with the party
/// when the party set out from beside it; on foot it stays where the party left it. The goods on it are kept with the pack's.
/// </summary>
internal sealed class Sled(Vector2 position)
{
    /// <summary>The party takes the sled along, and the player can load it, from this close.</summary>
    internal const float ReachMetres = 12;

    internal Vector2 Position { get; private set; } = position;

    internal bool Within(Vector2 at) => Vector2.Distance(at, Position) <= ReachMetres;

    internal void MoveTo(Vector2 position) => Position = position;
}

/// <summary>
/// How a hitched sled changes travel. Runners glide on snow and ice and drag on rock, sand and through
/// forest; a load slows the whole march. Settled for slice 7; tuning to revisit with play.
/// </summary>
internal static class SledTravel
{
    /// <summary>A full sled marches this much slower than an empty one.</summary>
    internal const double FullLoadSlowdown = 0.5;

    internal static double Terrain(MapBiome biome) => biome switch
    {
        MapBiome.IceField => 0.7,
        MapBiome.Tundra => 0.8,
        MapBiome.Alpine => 1.4,
        MapBiome.Desert => 1.25,
        MapBiome.TemperateForest or MapBiome.BorealForest or MapBiome.Rainforest => 1.2,
        _ => 1,
    };

    internal static double LoadMultiplier(double loadFraction) => 1 + Math.Clamp(loadFraction, 0, 1) * FullLoadSlowdown;
}
