using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Modules.Terrain;

/// <summary>
/// Player-edit overlay paths for <see cref="TerrainChunkGenerator"/> (#12640): separated from the
/// pristine generator in <see cref="TerrainChunk"/> so offline tools that only sample pristine terrain
/// do not pull in edit/overlay/tree-felling policy files.
/// </summary>
internal sealed partial class TerrainChunkGenerator
{
    internal TerrainChunk Generate(TerrainChunkAddress address, TerrainOverlaySnapshot overlay) => Generate(address, overlay, true);

    /// <summary>
    /// A chunk generated afresh, never read from the cache (#10907): what a worker generates, since the cache is the Engine's
    /// persistence and the update thread's alone.
    /// </summary>
    internal TerrainChunk GenerateUncached(TerrainChunkAddress address, TerrainOverlaySnapshot overlay) => Generate(address, overlay, false);

    private TerrainChunk Generate(TerrainChunkAddress address, TerrainOverlaySnapshot overlay, bool useCache)
    {
        // Read-through: a chunk this world already generated comes back from the store
        // instead of being computed again. The cache is an optimisation, so a miss is
        // simply generation - and a hit is only trusted because the cache refuses any
        // payload whose shape does not match a chunk.
        ArgumentNullException.ThrowIfNull(overlay);
        ushort[]? cached = null;
        // A chunk a tendril or a cave reaches is never read from the cache (#10889): its densities are the cave's, and a
        // cave admitted since changes it.
        if (useCache && cache is not null && !overlay.TouchesChunk(address) && Cacheable(address) && cache.TryRead(address, out ushort[] found))
        {
            CacheHits++;
            cached = found;
        }

        ushort[] materials = cached ?? new ushort[TerrainConstants.ChunkVolume];
        float[] densities = new float[TerrainConstants.ChunkVolume];
        VoxelAddress origin = address.Origin;
        // The chunk column's map samples, shared by the chunks stacked in it (a cave's box is several deep, #10889).
        (TerrainColumn[] columns, double[] heights) = Columns(address.X, address.Z, origin);
        // Overlapping places, crossings, caves, and trees gathered once per chunk (#11179).
        TerrainRecipe.ChunkFeatures features = cached is null ? recipe.PrepareChunkFeatures(address) : default;
        for (int z = 0; z < TerrainConstants.ChunkEdgeLength; z++)
        {
            for (int x = 0; x < TerrainConstants.ChunkEdgeLength; x++)
            {
                int at = (z * TerrainConstants.ChunkEdgeLength) + x;
                TerrainColumn column = columns[at];
                double height = heights[at];
                for (int y = 0; y < TerrainConstants.ChunkEdgeLength; y++)
                {
                    VoxelAddress voxel = new(origin.X + x, origin.Y + y, origin.Z + z);
                    int index = ToIndex(x, y, z);
                    float? underground = null;
                    ushort generated = cached is not null ? cached[index] : recipe.GeneratedAt(voxel, column, height, in features, out underground);
                    ushort material = overlay.TryGetMaterial(voxel, out ushort overridden)
                        ? overridden
                        : generated;
                    materials[index] = material;
                    densities[index] = Density(voxel.Y, height, generated, material, underground);
                }
            }
        }

        return new TerrainChunk(address, materials, densities);
    }

    /// <summary>
    /// An edited chunk without generating it again (#9578): the previous payload with only the
    /// edited voxels recomputed, each from its generated material, its column's height and the
    /// overlay - exactly what <see cref="Generate"/> would produce for them.
    /// </summary>
    internal TerrainChunk Patch(TerrainChunk previous, IEnumerable<VoxelAddress> edited, TerrainOverlaySnapshot overlay)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(overlay);
        ushort[] materials = previous.Materials.ToArray();
        float[] densities = previous.Densities.ToArray();
        VoxelAddress origin = previous.Address.Origin;
        // An edit's cells share columns (a blast's sphere, a burnt surface and the ground beneath it), and a column's
        // query samples the map several times, so each is asked once (#10407).
        Dictionary<(long X, long Z), (TerrainColumn Column, double Height)> columns = [];
        foreach (VoxelAddress voxel in edited)
        {
            if (voxel.Chunk != previous.Address) continue;
            if (!columns.TryGetValue((voxel.X, voxel.Z), out (TerrainColumn Column, double Height) column))
            {
                column = columns[(voxel.X, voxel.Z)] = recipe.ColumnAndHeightAt(voxel.X, voxel.Z);
            }

            int index = ToIndex((int)(voxel.X - origin.X), (int)(voxel.Y - origin.Y), (int)(voxel.Z - origin.Z));
            ushort generated = recipe.GeneratedAt(voxel, column.Column, column.Height, out float? underground);
            ushort material = overlay.TryGetMaterial(voxel, out ushort overridden) ? overridden : generated;
            materials[index] = material;
            densities[index] = Density(voxel.Y, column.Height, generated, material, underground);
        }

        return new TerrainChunk(previous.Address, materials, densities);
    }
}
