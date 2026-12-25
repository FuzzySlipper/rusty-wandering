namespace CraftSurvive.Game.Modules.WorldGen;

/// <summary>
/// What a cave's interior holds once it is generated (#10889): its voxels in the cave's own (canonical) box, each a material
/// and a density magnitude, ready to be read into the overworld's chunks where the box lies. Immutable once made.
/// </summary>
internal sealed class CaveInterior
{
    internal CaveInterior(int sizeX, int sizeY, int sizeZ, ushort[] materials, float[] densities, byte[]? ancientMasonry = null)
    {
        if (materials.Length != sizeX * sizeY * sizeZ || densities.Length != materials.Length)
        {
            throw new ArgumentException("A cave interior needs one material and one density per voxel of its box.");
        }

        if (ancientMasonry is not null && ancientMasonry.Length != MaskLength(materials.Length))
        {
            throw new ArgumentException("An ancient masonry mask needs one bit per voxel of its box.");
        }

        SizeX = sizeX;
        SizeY = sizeY;
        SizeZ = sizeZ;
        Materials = materials;
        Densities = densities;
        AncientMasonry = ancientMasonry;
    }

    internal int SizeX { get; }
    internal int SizeY { get; }
    internal int SizeZ { get; }

    /// <summary>The canonical box's materials, x fastest, then y, then z.</summary>
    internal ushort[] Materials { get; }

    /// <summary>Each voxel's density magnitude in voxel units (its sign is the material's).</summary>
    internal float[] Densities { get; }

    /// <summary>
    /// Packed 1-bit-per-voxel mask preserving pre-prepare Ancient structural masonry identity through
    /// <see cref="Dungeons.CaveMaterials.Underground"/> remapping (#11289 R11289-2). Null when the box holds none.
    /// </summary>
    internal byte[]? AncientMasonry { get; }

    internal int Index(int i, int j, int k) => (((k * SizeY) + j) * SizeX) + i;

    internal bool IsAncientMasonryAt(int index) =>
        AncientMasonry is byte[] mask && ((mask[index >> 3] & (1 << (index & 7))) != 0);

    internal bool IsAncientMasonry(int i, int j, int k) =>
        IsAncientMasonryAt(Index(i, j, k));

    internal static int MaskLength(int voxelCount) => (voxelCount + 7) >> 3;

    internal static byte[] CreateMask(int voxelCount) => new byte[MaskLength(voxelCount)];

    internal static void SetMask(byte[] mask, int index) => mask[index >> 3] |= (byte)(1 << (index & 7));

    /// <summary>
    /// A voxel the interior leaves to the overworld (#11254): a buried ancient tower's tier holds only its own walls, rooms,
    /// stairs and shafts, and the mountain (or the sky over the summit) stands wherever else its box reaches.
    /// </summary>
    internal const ushort PassThrough = ushort.MaxValue;
}
