using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// A cave under the world, generated (or read from the store) and ready to be read into the walking session's chunks
/// (#10889): what dresses it (its layout, without the voxels it was generated in), its voxels in its own frame, and the
/// walking session's chunks that hold its air. A freshly generated one carries its encoding for the store.
/// </summary>
internal sealed record UndergroundCave(DungeonLayout Layout, CaveInterior Interior, HashSet<TerrainChunkAddress> Shell)
{
    /// <summary>The cave encoded for the store, made off the update when it was generated; null once stored, or when read from it.</summary>
    internal byte[]? Encoded { get; init; }
}
