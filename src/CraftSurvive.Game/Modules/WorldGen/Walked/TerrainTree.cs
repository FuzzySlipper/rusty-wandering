using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;

namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>One generated tree: its trunk cell, its species (a flora catalog id), and how it is turned and sized.</summary>
/// <param name="GroundY">The first cell above its ground: the bottom of its trunk core.</param>
/// <param name="Species">The tree's species: its index in the flora catalog (#10032).</param>
/// <param name="Variant">A draw in [0, 1) choosing among the species' meshes.</param>
/// <param name="Scale">Size about the species' authored height.</param>
/// <param name="Yaw">Turn about the vertical, in radians.</param>
internal readonly record struct TerrainTree(long X, long GroundY, long Z, ushort Species, double Variant, double Scale, double Yaw)
{
    /// <summary>Whether a tree still stands: every core cell in place, on collidable ground.</summary>
    internal static bool Stands(TerrainTree tree, Func<VoxelAddress, ushort> materialAt) =>
        Core(tree).All(cell => materialAt(cell) == (ushort)BlockId.TreeCore)
        && BlockRegistry.TryGetBySlot(materialAt(Support(tree)), out BlockDefinition ground) && ground.Collidable;

    internal static IEnumerable<VoxelAddress> Core(TerrainTree tree)
    {
        for (long y = 0; y < GenerationConstants.TreeCoreHeight; y++)
        {
            yield return new VoxelAddress(tree.X, tree.GroundY + y, tree.Z);
        }
    }

    internal static VoxelAddress Support(TerrainTree tree) => new(tree.X, tree.GroundY - 1, tree.Z);
}
