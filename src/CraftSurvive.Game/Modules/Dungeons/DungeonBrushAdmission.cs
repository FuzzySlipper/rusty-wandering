using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Terrain;
using Rusty.Engine;

namespace CraftSurvive.Game.Modules.Dungeons;

/// <summary>
/// Shared material-hardness admission for loaded-dungeon density brushes (<c>craft.dungeon.blast</c> and both
/// <c>craft.dungeon.chamber</c> modes, #11289 R11289-1): evaluates generated Ancient ruin masonry and block
/// hardness before writing densities to the Engine so surviving ruin voxels never yield while ordinary cave
/// rock still carves cleanly.
/// </summary>
internal static class DungeonBrushAdmission
{
    internal const int BrushMarginVoxels = 2;

    internal sealed record BrushResult(bool Refused, string? RefusalDetail, VoxelDensityReceipt Receipt, int ProtectedSkipped);

    /// <summary>
    /// Resolves cell hardness for a voxel inside a loaded dungeon's layout: generated Ancient ruin masonry
    /// (<see cref="DungeonSurfaces.RuinMasonry"/>: <see cref="BlockId.Brick"/>, <see cref="BlockId.Cobblestone"/>,
    /// and <see cref="BlockId.Planks"/>-slot ruin slabs) is <see cref="MaterialHardness.Unbreakable"/>;
    /// ordinary cave rock and other materials use <see cref="BlockRegistry"/> hardness.
    /// </summary>
    internal static CellHardness ResolveCellHardness(DungeonLayout layout, int volX, int volY, int volZ, BlockId liveBlock)
    {
        if (liveBlock == BlockId.Air)
            return new CellHardness(MaterialHardness.None, "air", IsAncientMasonry: false);

        if (layout.Volume.Contains(volX, volY, volZ))
        {
            BlockId generated = layout.Volume.At(volX, volY, volZ);
            if (DungeonSurfaces.RuinMasonry(generated))
                return CellHardness.AncientMasonry("Ancient ruin masonry");
        }

        if (DungeonSurfaces.RuinMasonry(liveBlock))
            return CellHardness.AncientMasonry("Ancient ruin masonry");

        return CellHardness.FromBlock(BlockRegistry.Get(liveBlock));
    }

    internal static (int X, int Y, int Z) ToLayoutVoxel(Rusty.Engine.VoxelAddress sessionVoxel, double voxelSize)
    {
        double vx = ((sessionVoxel.X + 0.5d) * voxelSize) - DungeonCollision.Origin.X;
        double vy = ((sessionVoxel.Y + 0.5d) * voxelSize) - DungeonCollision.Origin.Y;
        double vz = ((sessionVoxel.Z + 0.5d) * voxelSize) - DungeonCollision.Origin.Z;
        return (
            (int)Math.Floor(vx / voxelSize),
            (int)Math.Floor(vy / voxelSize),
            (int)Math.Floor(vz / voxelSize));
    }

    internal static bool IsProtected(DungeonLayout layout, IEngineContext engine, SpatialSession session,
        Rusty.Engine.VoxelAddress sessionVoxel, float strength)
    {
        VoxelReadout read = engine.Voxel.Read(new VoxelReadRequest(session, sessionVoxel));
        if (!read.Present) return false;
        BlockId liveBlock = (BlockId)read.MaterialSlot;
        if (liveBlock == BlockId.Air) return false;
        (int lx, int ly, int lz) = ToLayoutVoxel(sessionVoxel, layout.VoxelSize);
        CellHardness hardness = ResolveCellHardness(layout, lx, ly, lz, liveBlock);
        return strength < hardness.Hardness;
    }

    /// <summary>
    /// Applies a spherical density subtract brush (<c>craft.dungeon.blast</c>) gated by cell hardness.
    /// Uses the native sphere brush when no protected voxels lie in the brush region; masks protected
    /// voxels out via a region write when overlapping Ancient ruin masonry or Bedrock.
    /// </summary>
    internal static BrushResult ApplyBlast(IEngineContext engine, SpatialSession session, DungeonLayout layout,
        Vector3 centre, float radius, float strength, BlockId brushMaterial)
    {
        float voxel = (float)layout.VoxelSize;
        Vector3 extent = new(radius);
        (Rusty.Engine.VoxelAddress min, (uint X, uint Y, uint Z) size) = RegionBounds(centre, extent, voxel);
        ReadOnlyMemory<VoxelDensitySample> before = engine.Voxel.ReadDensities(new VoxelDensityReadRequest(session, min, size.X, size.Y, size.Z));
        ReadOnlySpan<VoxelDensitySample> samples = before.Span;

        bool[] protectedMask = new bool[samples.Length];
        int protectedInBrush = 0, clearableInBrush = 0;
        int idx = 0;
        for (uint z = 0; z < size.Z; z++)
        for (uint y = 0; y < size.Y; y++)
        for (uint x = 0; x < size.X; x++)
        {
            Vector3 at = new((min.X + x + 0.5f) * voxel, (min.Y + y + 0.5f) * voxel, (min.Z + z + 0.5f) * voxel);
            float subtract = (radius - Vector3.Distance(at, centre)) / voxel;
            if (subtract > samples[idx].Density)
            {
                Rusty.Engine.VoxelAddress cell = new(min.X + x, min.Y + y, min.Z + z);
                if (IsProtected(layout, engine, session, cell, strength))
                {
                    protectedMask[idx] = true;
                    protectedInBrush++;
                }
                else if (samples[idx].Density < 0f)
                {
                    clearableInBrush++;
                }
            }

            idx++;
        }

        if (protectedInBrush == 0)
        {
            VoxelDensityReceipt fast = engine.Voxel.ApplyDensityEdits(new VoxelDensityTransaction(
                session, new[] { VoxelDensityEdit.Sphere(centre, radius, VoxelDensityOperation.Subtract, (uint)brushMaterial) }));
            return new BrushResult(false, null, fast, 0);
        }

        if (clearableInBrush == 0)
        {
            return new BrushResult(true, "Ancient ruin masonry does not yield to your blast.", default, protectedInBrush);
        }

        float[] densities = new float[samples.Length];
        idx = 0;
        for (uint z = 0; z < size.Z; z++)
        for (uint y = 0; y < size.Y; y++)
        for (uint x = 0; x < size.X; x++)
        {
            if (protectedMask[idx])
            {
                densities[idx] = samples[idx].Density;
            }
            else
            {
                Vector3 at = new((min.X + x + 0.5f) * voxel, (min.Y + y + 0.5f) * voxel, (min.Z + z + 0.5f) * voxel);
                float subtract = (radius - Vector3.Distance(at, centre)) / voxel;
                densities[idx] = MathF.Max(samples[idx].Density, subtract);
            }

            idx++;
        }

        VoxelDensityReceipt masked = engine.Voxel.ApplyDensityEdits(new VoxelDensityTransaction(
            session, new[] { VoxelDensityEdit.Region(min, size, 0, (uint)densities.Length) }, densities, ReadOnlyMemory<uint>.Empty));
        return new BrushResult(false, null, masked, protectedInBrush);
    }

    /// <summary>
    /// Applies a rounded-box chamber carve (<c>craft.dungeon.chamber</c>, stamp or region mode) gated by cell hardness.
    /// Leaves protected Ancient ruin masonry and Bedrock untouched while carving ordinary rock cleanly.
    /// </summary>
    internal static BrushResult ApplyChamber(IEngineContext engine, SpatialSession session, DungeonLayout layout,
        Vector3 centre, Vector3 half, float rounding, bool stamp, float strength, BlockId brushMaterial)
    {
        float voxel = (float)layout.VoxelSize;
        (Rusty.Engine.VoxelAddress min, (uint X, uint Y, uint Z) size) = RegionBounds(centre, half, voxel);
        ReadOnlyMemory<VoxelDensitySample> before = engine.Voxel.ReadDensities(new VoxelDensityReadRequest(session, min, size.X, size.Y, size.Z));
        ReadOnlySpan<VoxelDensitySample> samples = before.Span;

        bool[] protectedMask = new bool[samples.Length];
        int protectedInBrush = 0, clearableInBrush = 0;
        int idx = 0;
        for (uint z = 0; z < size.Z; z++)
        for (uint y = 0; y < size.Y; y++)
        for (uint x = 0; x < size.X; x++)
        {
            Vector3 at = new((min.X + x + 0.5f) * voxel, (min.Y + y + 0.5f) * voxel, (min.Z + z + 0.5f) * voxel);
            float subtract = -RoundedBoxDistance(at - centre, half, rounding) / voxel;
            if (subtract > samples[idx].Density)
            {
                Rusty.Engine.VoxelAddress cell = new(min.X + x, min.Y + y, min.Z + z);
                if (IsProtected(layout, engine, session, cell, strength))
                {
                    protectedMask[idx] = true;
                    protectedInBrush++;
                }
                else if (samples[idx].Density < 0f)
                {
                    clearableInBrush++;
                }
            }

            idx++;
        }

        if (protectedInBrush == 0 && stamp)
        {
            using Rusty.Engine.Implicit.ImplicitRecipe recipe = new(engine.ImplicitSurfaces);
            Vector3 round = new(rounding);
            ImplicitNode chamber = recipe.Offset(recipe.Box(centre - half + round, centre + half - round), rounding);
            VoxelDensityReceipt fast = engine.Voxel.StampImplicit(new VoxelImplicitStampRequest(session, recipe.Field, chamber,
                centre - half, centre + half, VoxelDensityOperation.Subtract, 0f, (uint)brushMaterial));
            return new BrushResult(false, null, fast, 0);
        }

        if (protectedInBrush > 0 && clearableInBrush == 0)
        {
            return new BrushResult(true, "Ancient ruin masonry does not yield to your chamber brush.", default, protectedInBrush);
        }

        float[] densities = new float[samples.Length];
        idx = 0;
        for (uint z = 0; z < size.Z; z++)
        for (uint y = 0; y < size.Y; y++)
        for (uint x = 0; x < size.X; x++)
        {
            if (protectedMask[idx])
            {
                densities[idx] = samples[idx].Density;
            }
            else
            {
                Vector3 at = new((min.X + x + 0.5f) * voxel, (min.Y + y + 0.5f) * voxel, (min.Z + z + 0.5f) * voxel);
                float subtract = -RoundedBoxDistance(at - centre, half, rounding) / voxel;
                densities[idx] = MathF.Max(samples[idx].Density, subtract);
            }

            idx++;
        }

        VoxelDensityReceipt masked = engine.Voxel.ApplyDensityEdits(new VoxelDensityTransaction(
            session, new[] { VoxelDensityEdit.Region(min, size, 0, (uint)densities.Length) }, densities, ReadOnlyMemory<uint>.Empty));
        return new BrushResult(false, null, masked, protectedInBrush);
    }

    internal static float RoundedBoxDistance(Vector3 point, Vector3 half, float rounding)
    {
        Vector3 q = Vector3.Abs(point) - (half - new Vector3(rounding));
        return Vector3.Max(q, Vector3.Zero).Length() + MathF.Min(MathF.Max(q.X, MathF.Max(q.Y, q.Z)), 0f) - rounding;
    }

    private static (Rusty.Engine.VoxelAddress Min, (uint X, uint Y, uint Z) Size) RegionBounds(Vector3 centre, Vector3 half, float voxel)
    {
        Vector3 low = ((centre - half) / voxel) - new Vector3(BrushMarginVoxels);
        Vector3 high = ((centre + half) / voxel) + new Vector3(BrushMarginVoxels);
        Rusty.Engine.VoxelAddress min = new((long)MathF.Floor(low.X), (long)MathF.Floor(low.Y), (long)MathF.Floor(low.Z));
        (uint X, uint Y, uint Z) size = (
            (uint)(MathF.Floor(high.X) - min.X + 1),
            (uint)(MathF.Floor(high.Y) - min.Y + 1),
            (uint)(MathF.Floor(high.Z) - min.Z + 1));
        return (min, size);
    }
}
