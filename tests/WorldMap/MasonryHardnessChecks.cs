using System.Numerics;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;
using CraftSurvive.Game.Tests;
using Rusty.Engine;
using Rusty.Engine.Testing;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

/// <summary>
/// Verification for #11289 review findings R11289-1 and R11289-2:
/// 1. Preserved Ancient masonry identity through cave preparation: megastructure structural masonry refuses a pick
///    while prepared megastructure loose approach rubble yields; excavation surviving brick refuses a pick even after
///    preparation remaps Brick to Rubble while digger cobblestone / fill yields; <see cref="CaveCodec"/> round-trips
///    the <see cref="CaveInterior.AncientMasonry"/> mask intact.
/// 2. Loaded-dungeon density brushes (<see cref="DungeonBrushAdmission.ApplyBlast"/> and both
///    <see cref="DungeonBrushAdmission.ApplyChamber"/> modes) enforce the same hardness rule against a live Engine
///    <see cref="SpatialSession"/>: overlapping ruin masonry stays solid while ordinary cave rock carves cleanly.
/// </summary>
internal static class MasonryHardnessChecks
{
    internal static void PreparedMasonryIdentity(WorldMap map)
    {
        TerrainRecipe recipe = new(map.Configuration, EngineTerrainDraws.Shared, map);
        PlannedUnderground planned = recipe.Underground;
        CaveUnderground caves = recipe.Caves;
        Func<double, double, double> ground = planned.Ground;
        TowerGates gates = new(() => planned, () => Vector3.Zero);

        PlannedUnderground.PlacedStructure? mega = null;
        PlannedUnderground.PlacedStructure? exc = null;
        foreach (BuriedCity city in MapRegions.For(map).Drainage.RuinPlan.Cities)
        {
            foreach (PlannedUnderground.PlacedStructure s in planned.StructuresNear(city.X, city.Z, city.Radius + 2000))
            {
                if (mega is null && s.Structure.Megastructure is not null) mega = s;
                if (exc is null && s.Structure.Excavation is not null) exc = s;
                if (mega is not null && exc is not null) break;
            }

            if (mega is not null && exc is not null) break;
        }

        Check.That(mega is not null && exc is not null, "golden continent has both a canyon megastructure and an excavation");
        if (mega is not null) VerifyMegastructure(mega, ground, caves, gates);
        if (exc is not null) VerifyExcavation(exc, ground, caves, gates);
    }

    private static void VerifyMegastructure(PlannedUnderground.PlacedStructure placed, Func<double, double, double> ground,
        CaveUnderground caves, TowerGates gates)
    {
        bool foundAncient = false, foundLooseRubble = false;
        for (int b = 0; b < placed.Boxes.Count && (!foundAncient || !foundLooseRubble); b++)
        {
            CavePlacement placement = placed.Boxes[b];
            MegastructureBoxes.Built built = MegastructureBoxes.Build(placed.Structure, b, ground);
            UndergroundCave prepared = MegastructureBoxes.Prepare(placed.Structure, b, placement, ground);
            caves.Admit(placement, prepared.Interior);

            // Round-trip CaveCodec Format 6 on the first box with Ancient masonry.
            if (b == 0 && prepared.Interior.AncientMasonry is byte[] origMask)
            {
                UndergroundCave? decoded = CaveCodec.Decode(CaveCodec.Encode(prepared));
                Check.That(decoded is not null && decoded.Interior.AncientMasonry is byte[] back && origMask.SequenceEqual(back),
                    $"{placed.Structure.Id}: CaveCodec Format {CaveCodec.Format} round-trips AncientMasonry mask bit-for-bit");
            }

            DungeonVolume vol = built.Candidate.AllVoxels.Volume;
            for (int z = 0; z < CavePlacement.SizeZ && (!foundAncient || !foundLooseRubble); z++)
            for (int y = 0; y < CavePlacement.SizeY && (!foundAncient || !foundLooseRubble); y++)
            for (int x = 0; x < CavePlacement.SizeX && (!foundAncient || !foundLooseRubble); x++)
            {
                int at = prepared.Interior.Index(x, y, z);
                ushort mat = prepared.Interior.Materials[at];
                if (mat == CaveInterior.PassThrough || mat == (ushort)BlockId.Air) continue;
                BlockId pre = vol.At(x, y, z);
                Vector3 world = placement.ToWorld(new Vector3(x + 0.5f, y + 0.5f, z + 0.5f));
                VoxelAddress cell = new((long)MathF.Floor(world.X), (long)MathF.Floor(world.Y), (long)MathF.Floor(world.Z));
                if (!placement.InBox(cell.X, cell.Y, cell.Z, out int ci, out int cj, out int ck) || ci != x || cj != y || ck != z)
                    continue;

                if (!foundAncient && pre is BlockId.Stone or BlockId.Brick)
                {
                    CellHardness? ov = gates.HardnessOverride(cell, mat, caves);
                    Check.That(ov is { IsAncientMasonry: true, Label: "Ancient megastructure masonry" } && double.IsPositiveInfinity(ov.Value.Hardness),
                        $"{placed.Structure.Id} box {b}: prepared structural masonry ({pre} -> {(BlockId)mat}) refuses pick as Unbreakable (got {ov})");
                    foundAncient = true;
                }
                else if (!foundLooseRubble && pre == BlockId.Rubble && (BlockId)mat == BlockId.Rubble)
                {
                    CellHardness? ov = gates.HardnessOverride(cell, mat, caves);
                    double baseHardness = BlockRegistry.Get(BlockId.Rubble).Hardness;
                    Check.That(ov is null && TerrainEditStrength.DefaultDig >= baseHardness,
                        $"{placed.Structure.Id} box {b}: prepared loose approach Rubble stays diggable by normal pick (override={ov}, baseHardness={baseHardness})");
                    foundLooseRubble = true;
                }
            }
        }

        Check.That(foundAncient && foundLooseRubble,
            $"{placed.Structure.Id}: verified both prepared structural masonry ({foundAncient}) and prepared loose rubble ({foundLooseRubble})");
    }

    private static void VerifyExcavation(PlannedUnderground.PlacedStructure placed, Func<double, double, double> ground,
        CaveUnderground caves, TowerGates gates)
    {
        bool foundAncientBrick = false, foundDiggerCobble = false;
        for (int b = 0; b < placed.Boxes.Count && (!foundAncientBrick || !foundDiggerCobble); b++)
        {
            CavePlacement placement = placed.Boxes[b];
            ExcavationBoxes.Built built = ExcavationBoxes.Build(placed.Structure, b, ground);
            UndergroundCave prepared = ExcavationBoxes.Prepare(placed.Structure, b, placement, ground);
            caves.Admit(placement, prepared.Interior);

            DungeonVolume vol = built.Candidate.AllVoxels.Volume;
            for (int z = 0; z < CavePlacement.SizeZ && (!foundAncientBrick || !foundDiggerCobble); z++)
            for (int y = 0; y < CavePlacement.SizeY && (!foundAncientBrick || !foundDiggerCobble); y++)
            for (int x = 0; x < CavePlacement.SizeX && (!foundAncientBrick || !foundDiggerCobble); x++)
            {
                int at = prepared.Interior.Index(x, y, z);
                ushort mat = prepared.Interior.Materials[at];
                if (mat == CaveInterior.PassThrough || mat == (ushort)BlockId.Air) continue;
                BlockId pre = vol.At(x, y, z);
                Vector3 world = placement.ToWorld(new Vector3(x + 0.5f, y + 0.5f, z + 0.5f));
                VoxelAddress cell = new((long)MathF.Floor(world.X), (long)MathF.Floor(world.Y), (long)MathF.Floor(world.Z));
                if (!placement.InBox(cell.X, cell.Y, cell.Z, out int ci, out int cj, out int ck) || ci != x || cj != y || ck != z)
                    continue;

                if (!foundAncientBrick && pre == BlockId.Brick)
                {
                    // Brick was remapped to Rubble during UnderCaves.Prepare, yet AncientMasonry preserves its protection!
                    CellHardness? ov = gates.HardnessOverride(cell, mat, caves);
                    Check.That((BlockId)mat == BlockId.Rubble && ov is { IsAncientMasonry: true, Label: "Ancient ruin masonry" } && double.IsPositiveInfinity(ov.Value.Hardness),
                        $"{placed.Structure.Id} box {b}: prepared excavation Brick (stored as {(BlockId)mat}) still refuses pick as Ancient ruin masonry (got {ov})");
                    foundAncientBrick = true;
                }
                else if (!foundDiggerCobble && pre == BlockId.Cobblestone)
                {
                    CellHardness? ov = gates.HardnessOverride(cell, mat, caves);
                    Check.That(ov is null && TerrainEditStrength.DefaultDig >= BlockRegistry.Get((BlockId)mat).Hardness,
                        $"{placed.Structure.Id} box {b}: digger Cobblestone portal (stored as {(BlockId)mat}) remains diggable (got {ov})");
                    foundDiggerCobble = true;
                }
            }
        }

        Check.That(foundAncientBrick && foundDiggerCobble,
            $"{placed.Structure.Id}: verified both prepared excavation Brick ({foundAncientBrick}) and digger Cobblestone ({foundDiggerCobble})");
    }

    internal static void DungeonDensityBrushes()
    {
        using EngineTestHost host = EngineTestHost.Create();
        host.Call(engine =>
        {
            // Build a 1x1x1 chunk dungeon volume with ordinary cave Stone on x=0..7 and Ancient Brick ruin wall on x=8..13.
            DungeonVolume volume = new(1, 1, 1, BlockId.Stone);
            for (int z = 2; z < 14; z++)
            for (int y = 2; y < 14; y++)
            for (int x = 8; x < 14; x++)
            {
                volume.Set(x, y, z, y == 2 ? BlockId.Cobblestone : BlockId.Brick);
            }

            DungeonLayout layout = new("brush-hardness-test", volume, new(1, 3, 8), new(1, 3, 8), []);
            using SpatialSession session = DungeonCollision.CreateSession(engine, DungeonSurface.Faceted, 1d, natural: true);
            DungeonCollision.Admit(engine, session, volume, DungeonCollision.Chunks(volume), voxelSize: 1d);

            long baseY = (long)Math.Floor(DungeonCollision.Origin.Y);
            Rusty.Engine.VoxelAddress brickCell = new(9, baseY + 7, 8);
            Rusty.Engine.VoxelAddress cobbleCell = new(9, baseY + 2, 8);
            Rusty.Engine.VoxelAddress stoneCell = new(6, baseY + 7, 8);

            // 1. Blast overlapping BOTH ordinary Stone (x=6..7) and Ancient Brick (x=8..10): Stone clears, Brick stays solid.
            Vector3 overlapCentre = DungeonCollision.InSession(new Vector3(7.5f, 7.5f, 8.5f));
            DungeonBrushAdmission.BrushResult blastOverlap = DungeonBrushAdmission.ApplyBlast(
                engine, session, layout, overlapCentre, radius: 2.5f, TerrainEditStrength.Blast, BlockId.Stone);
            Check.That(!blastOverlap.Refused && blastOverlap.ProtectedSkipped > 0 && blastOverlap.Receipt.SolidityChanges > 0,
                $"overlapping dungeon blast carves rock ({blastOverlap.Receipt.SolidityChanges} cleared) while protecting ruin masonry ({blastOverlap.ProtectedSkipped} protected)");
            Check.That(engine.Voxel.Read(new VoxelReadRequest(session, brickCell)).MaterialSlot == (uint)BlockId.Brick,
                "Brick ruin voxel survived overlapping dungeon blast intact");
            Check.That(engine.Voxel.Read(new VoxelReadRequest(session, stoneCell)).MaterialSlot == (uint)BlockId.Air,
                "ordinary Stone rock voxel was carved by overlapping dungeon blast");

            // 2. Blast aimed strictly inside Ancient Brick wall: refused completely with 0 voxels changed.
            Vector3 pureRuinCentre = DungeonCollision.InSession(new Vector3(11.0f, 7.5f, 8.5f));
            DungeonBrushAdmission.BrushResult blastRuin = DungeonBrushAdmission.ApplyBlast(
                engine, session, layout, pureRuinCentre, radius: 1.5f, TerrainEditStrength.Blast, BlockId.Stone);
            Check.That(blastRuin.Refused && blastRuin.ProtectedSkipped > 0,
                $"dungeon blast wholly on Ancient ruin masonry is refused (refused={blastRuin.Refused}, protected={blastRuin.ProtectedSkipped})");

            // 3. Both chamber modes (stamp=true and stamp=false) overlapping Stone + Brick/Cobblestone leave ruin masonry intact.
            Vector3 chamberCentre = DungeonCollision.InSession(new Vector3(6.5f, 5.0f, 8.5f));
            Vector3 chamberHalf = new(3.5f, 3.0f, 3.5f);
            DungeonBrushAdmission.BrushResult chamberStamp = DungeonBrushAdmission.ApplyChamber(
                engine, session, layout, chamberCentre, chamberHalf, rounding: 1.5f, stamp: true, TerrainEditStrength.Blast, BlockId.Stone);
            DungeonBrushAdmission.BrushResult chamberRegion = DungeonBrushAdmission.ApplyChamber(
                engine, session, layout, chamberCentre, chamberHalf, rounding: 1.5f, stamp: false, TerrainEditStrength.Blast, BlockId.Stone);
            Check.That(!chamberStamp.Refused && chamberStamp.ProtectedSkipped > 0 && chamberRegion.ProtectedSkipped > 0,
                $"both chamber stamp ({chamberStamp.ProtectedSkipped} protected) and region ({chamberRegion.ProtectedSkipped} protected) enforce hardness admission");
            Check.That(engine.Voxel.Read(new VoxelReadRequest(session, brickCell)).MaterialSlot == (uint)BlockId.Brick
                && engine.Voxel.Read(new VoxelReadRequest(session, cobbleCell)).MaterialSlot == (uint)BlockId.Cobblestone,
                "surviving Brick and Cobblestone ruin masonry voxels stay intact after both chamber modes");

            // 4. Chamber wholly inside ordinary Stone (x=2..4) carves cleanly with 0 protected cells.
            Vector3 pureRockCentre = DungeonCollision.InSession(new Vector3(3.0f, 7.5f, 8.5f));
            DungeonBrushAdmission.BrushResult chamberRock = DungeonBrushAdmission.ApplyChamber(
                engine, session, layout, pureRockCentre, new Vector3(2.0f, 2.0f, 2.0f), rounding: 1.0f, stamp: true, TerrainEditStrength.Blast, BlockId.Stone);
            Check.That(!chamberRock.Refused && chamberRock.ProtectedSkipped == 0 && chamberRock.Receipt.SolidityChanges > 0,
                $"chamber stamp in ordinary cave rock still carves cleanly ({chamberRock.Receipt.SolidityChanges} cleared)");
        });
    }
}
