using System.Buffers.Binary;
using System.Security.Cryptography;
using CraftSurvive.Game.Modules.Content;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.WorldGen;

namespace CraftSurvive.Game.Tests;

/// <summary>The overlay's capacity, the edit transaction's order, and the per-chunk index and snapshot cache.</summary>
internal static class OverlayChecks
{
    internal static void Run()
    {
        // The overlay's capacity is decided at admission, before any Engine call: an edit that would
        // exceed it is refused with a typed reason, and an edit that overwrites cells already held costs
        // no new entries. Per-chunk counts answer "does the player touch this chunk" and agree with the
        // sorted snapshot, which is rebuilt only when the overlay changes.
        {
            ulong seed = TerrainConstants.DefaultSeed;
            TerrainOverlayState full = new(seed);
            int held = TerrainConstants.MaximumOverlayEntries - 2;
            TerrainOverlayEntry[] entries = Enumerable.Range(0, held)
                .Select(i => new TerrainOverlayEntry(new VoxelAddress(i % 256, 20 + (i / 65536), i / 256), TerrainConstants.StoneMaterial))
                .ToArray();
            full.Restore(new TerrainOverlaySnapshot(seed, entries));
            TerrainEditRequest three = TerrainEditRequest.FromCells(
                [new VoxelAddress(-1, 40, 0), new VoxelAddress(-2, 40, 0), new VoxelAddress(-3, 40, 0)], TerrainEditKind.Set, TerrainConstants.StoneMaterial);
            Check.That(TerrainEditAdmission.Admit(three, null, full) is TerrainEditRejected { Reason: TerrainEditRejectionReason.OverlayFull },
                "an edit past the overlay's capacity must be refused at admission, before the Engine");
            TerrainEditRequest two = TerrainEditRequest.FromCells(
                [new VoxelAddress(-1, 40, 0), new VoxelAddress(-2, 40, 0)], TerrainEditKind.Set, TerrainConstants.StoneMaterial);
            Check.That(TerrainEditAdmission.Admit(two, null, full) is TerrainEditAccepted, "an edit that exactly fills the overlay must be admitted");
            TerrainEditRequest rewrite = TerrainEditRequest.FromCells(
                [entries[0].Address, entries[1].Address, entries[2].Address], TerrainEditKind.Clear, TerrainConstants.EmptyMaterial);
            Check.That(TerrainEditAdmission.Admit(rewrite, null, full) is TerrainEditAccepted, "rewriting held cells must not count against capacity");
            // An unyielding cell (a tower gate's shell from outside, #11260) refuses the whole edit, dependents included, before the Engine.
            VoxelAddress shellCell = new(-5, 40, 0);
            TerrainEditRequest dig = TerrainEditRequest.FromCells([new VoxelAddress(-4, 40, 0)], TerrainEditKind.Clear, TerrainConstants.EmptyMaterial);
            Check.That(TerrainEditAdmission.Admit(dig, null, null, _ => [new TerrainVoxelEdit(shellCell, TerrainConstants.EmptyMaterial)],
                    edits => edits.Any(e => e.Address == shellCell) ? shellCell : null) is TerrainEditRejected { Reason: TerrainEditRejectionReason.Unyielding } refusal
                && refusal.Address == shellCell && TerrainEditAdmission.Admit(dig, null, null, null, edits => edits.Any(e => e.Address == shellCell) ? shellCell : null) is TerrainEditAccepted,
                "an edit that would change an unyielding cell, itself or through its dependents, is refused; one that does not is admitted");

            // The transaction the edit service runs: an edit past capacity never reaches the Engine step,
            // and a cell named twice is one cell to admission, the Engine and the overlay alike, so an
            // edit admitted one entry short of the cap is recorded rather than thrown after the Engine.
            int engineCalls = 0;
            int engineCells = 0;
            bool EngineAccepts(TerrainEditAccepted accepted)
            {
                engineCalls++;
                engineCells += accepted.Edits.Count;
                return true;
            }

            Check.That(TerrainEditTransaction.Run(three, null, full, EngineAccepts) is TerrainEditRefused { Rejection.Reason: TerrainEditRejectionReason.OverlayFull }
                && engineCalls == 0 && full.Count == held, "an edit past capacity must be refused with OverlayFull and make no Engine call");
            VoxelAddress twice = new(-5, 40, 0);
            TerrainEditRequest duplicated = TerrainEditRequest.FromCells(
                [new VoxelAddress(-4, 40, 0), twice, twice], TerrainEditKind.Set, TerrainConstants.StoneMaterial);
            Check.That(TerrainEditTransaction.Run(duplicated, null, full, EngineAccepts) is TerrainEditRecorded { Receipt.AppliedEdits.Count: 2 }
                && engineCalls == 1 && engineCells == 2 && full.Count == TerrainConstants.MaximumOverlayEntries,
                "a cell named twice must be one edit, admitted and recorded without exceeding the cap");
            Check.That(TerrainEditTransaction.Run(TerrainEditRequest.FromCells([new VoxelAddress(-6, 40, 0)], TerrainEditKind.Set, TerrainConstants.StoneMaterial),
                    null, full, EngineAccepts) is TerrainEditRefused && engineCalls == 1,
                "a full overlay must refuse the next new cell without an Engine call");
            Check.That(TerrainEditTransaction.Run(rewrite, null, full, _ => false) is TerrainEditUnchanged && full.TryGetMaterial(entries[0].Address, out ushort kept) && kept == TerrainConstants.StoneMaterial,
                "an edit the Engine found nothing to change in must leave the overlay alone");

            TerrainOverlayState small = new(seed);
            TerrainOverlaySnapshot empty = small.Snapshot();
            Check.That(ReferenceEquals(empty, small.Snapshot()), "an unchanged overlay must hand back the same snapshot");
            small.Apply((TerrainEditAccepted)TerrainEditAdmission.Admit(TerrainEditRequest.FromCells(
                [new VoxelAddress(5, 3, 5), new VoxelAddress(40, 3, 5)], TerrainEditKind.Clear, TerrainConstants.EmptyMaterial)));
            TerrainOverlaySnapshot after = small.Snapshot();
            Check.That(!ReferenceEquals(empty, after) && after.Entries.Length == 2, "an edit must rebuild the snapshot");
            foreach (TerrainChunkAddress chunk in new[] { new VoxelAddress(5, 3, 5).Chunk, new VoxelAddress(40, 3, 5).Chunk, new TerrainChunkAddress(9, 0, 9) })
            {
                Check.That(small.TouchesChunk(chunk) == after.TouchesChunk(chunk), $"per-chunk counts disagree with the snapshot at {chunk}");
            }

            // The state's snapshot, taken without sorting or checking again (#10407), is the canonical one its entries make.
            TerrainOverlaySnapshot trusted = full.Snapshot();
            TerrainOverlaySnapshot checkedOne = new(seed, [.. trusted.Entries.Reverse()]);
            Check.That(trusted.Entries.SequenceEqual(checkedOne.Entries) && trusted.View.Length == checkedOne.Entries.Length,
                "the overlay's own snapshot is in canonical order, as the checking constructor would make it");

            // An edit back to what the recipe made releases the cell's override (#10296: a scar growing back),
            // and transitioning BurntGround -> SproutingGround in place takes zero extra entries (#10400).
            VoxelAddress scar = new(70, 9, -12);
            TerrainOverlayState healing = new(seed, address => address == scar ? TerrainConstants.GrassMaterial : TerrainConstants.StoneMaterial);
            TerrainEditAccepted Set(ushort material) => new([new TerrainVoxelEdit(scar, material)]);
            healing.Apply(Set((ushort)BlockId.BurntGround));
            Check.That(healing.Count == 1 && healing.TouchesChunk(scar.Chunk) && healing.TouchesColumn(scar.X, scar.Z), "a charred cell takes one override");
            healing.Apply(Set((ushort)BlockId.SproutingGround));
            Check.That(healing.Count == 1 && healing.TryGetMaterial(scar, out ushort sprouting) && sprouting == (ushort)BlockId.SproutingGround,
                "transitioning BurntGround -> SproutingGround keeps the same single override with zero extra entries");
            Check.That(healing.Admits([new TerrainVoxelEdit(scar, TerrainConstants.GrassMaterial)]), "an edit back to the recipe is admitted");
            healing.Apply(Set(TerrainConstants.GrassMaterial));
            Check.That(healing.Count == 0 && !healing.TouchesChunk(scar.Chunk) && !healing.TouchesColumn(scar.X, scar.Z)
                && !healing.TryGetMaterial(scar, out _), "setting it back to what the recipe made releases the override, chunk and column");
            healing.Apply(Set(TerrainConstants.GrassMaterial));
            Check.That(healing.Count == 0, "an edit to what the recipe made takes no override");
            healing.Apply(Set(TerrainConstants.DirtMaterial));
            Check.That(healing.Count == 1 && healing.Snapshot().Entries.Single().Material == TerrainConstants.DirtMaterial, "a released cell can be changed again");

            Console.WriteLine($"Overlay: capacity refused at admission at {TerrainConstants.MaximumOverlayEntries} entries; chunk index and cached snapshot agree.");
        }

        // Material hardness and Ancient masonry protection (#11289): every block declares a hardness tier,
        // modification actions carry a strength, and Ancient masonry & bedrock resist every finite strength.
        {
            Check.Equal(MaterialHardness.None, BlockRegistry.Get(BlockId.Air).Hardness, "air has zero hardness");
            Check.Equal(MaterialHardness.None, BlockRegistry.Get(BlockId.Water).Hardness, "water has zero hardness");
            Check.Equal(MaterialHardness.Soft, BlockRegistry.Get(BlockId.Dirt).Hardness, "dirt is soft hardness");
            Check.Equal(MaterialHardness.Timber, BlockRegistry.Get(BlockId.Log).Hardness, "log is timber hardness");
            Check.Equal(MaterialHardness.Stone, BlockRegistry.Get(BlockId.Stone).Hardness, "stone is stone hardness");
            Check.Equal(MaterialHardness.Unbreakable, BlockRegistry.Get(BlockId.Bedrock).Hardness, "bedrock is unbreakable");

            VoxelAddress dirtCell = new(1, 20, 1);
            VoxelAddress timberCell = new(2, 20, 1);
            VoxelAddress stoneCell = new(3, 20, 1);
            VoxelAddress ancientCell = new(4, 20, 1);
            VoxelAddress bedrockCell = new(5, 20, 1);

            CellHardness Hardness(VoxelAddress cell) =>
                cell == dirtCell ? CellHardness.FromBlock(BlockRegistry.Get(BlockId.Dirt))
                : cell == timberCell ? CellHardness.FromBlock(BlockRegistry.Get(BlockId.Log))
                : cell == stoneCell ? CellHardness.FromBlock(BlockRegistry.Get(BlockId.Stone))
                : cell == ancientCell ? CellHardness.AncientMasonry("Ancient tower gate")
                : cell == bedrockCell ? CellHardness.FromBlock(BlockRegistry.Get(BlockId.Bedrock))
                : CellHardness.None;

            // Soft tool (1.5): breaks dirt, refuses timber & stone.
            Check.That(TerrainEditAdmission.Admit(TerrainEditRequest.Clear(dirtCell, 0, TerrainEditStrength.SoftTool), cellHardness: Hardness) is TerrainEditAccepted,
                "soft tool breaks soft earth");
            Check.That(TerrainEditAdmission.Admit(TerrainEditRequest.Clear(timberCell, 0, TerrainEditStrength.SoftTool), cellHardness: Hardness) is TerrainEditRejected { Reason: TerrainEditRejectionReason.TooHard } timberRefusal
                && !string.IsNullOrWhiteSpace(timberRefusal.Detail),
                "soft tool is refused by timber with TooHard and readable detail");
            Check.That(TerrainEditAdmission.Admit(TerrainEditRequest.Clear(stoneCell, 0, TerrainEditStrength.SoftTool), cellHardness: Hardness) is TerrainEditRejected { Reason: TerrainEditRejectionReason.TooHard },
                "soft tool is refused by stone");

            // Timber tool (2.5): breaks dirt & timber, refuses stone.
            Check.That(TerrainEditAdmission.Admit(TerrainEditRequest.Clear(timberCell, 0, TerrainEditStrength.TimberTool), cellHardness: Hardness) is TerrainEditAccepted,
                "timber tool breaks timber");
            Check.That(TerrainEditAdmission.Admit(TerrainEditRequest.Clear(stoneCell, 0, TerrainEditStrength.TimberTool), cellHardness: Hardness) is TerrainEditRejected { Reason: TerrainEditRejectionReason.TooHard },
                "timber tool is refused by stone");

            // Default dig / pick (3.5): breaks dirt, timber, and stone; refuses Ancient masonry & bedrock.
            Check.That(TerrainEditAdmission.Admit(TerrainEditRequest.Clear(stoneCell, 0, TerrainEditStrength.DefaultDig), cellHardness: Hardness) is TerrainEditAccepted,
                "default pick dig breaks ordinary stone");
            Check.That(TerrainEditAdmission.Admit(TerrainEditRequest.Clear(ancientCell, 0, TerrainEditStrength.DefaultDig), cellHardness: Hardness) is TerrainEditRejected { Reason: TerrainEditRejectionReason.Unyielding } ancientRefusal
                && ancientRefusal.Detail is not null && ancientRefusal.Detail.Contains("Ancient", StringComparison.OrdinalIgnoreCase),
                "default pick dig is refused by Ancient masonry with Unyielding and readable detail");
            Check.That(TerrainEditAdmission.Admit(TerrainEditRequest.Clear(bedrockCell, 0, TerrainEditStrength.DefaultDig), cellHardness: Hardness) is TerrainEditRejected { Reason: TerrainEditRejectionReason.TooHard },
                "default pick dig is refused by bedrock");

            // Even a massive finite tool strength (1000) never nicks Ancient masonry or bedrock.
            Check.That(TerrainEditAdmission.Admit(TerrainEditRequest.Clear(ancientCell, 0, 1000f), cellHardness: Hardness) is TerrainEditRejected { Reason: TerrainEditRejectionReason.Unyielding },
                "no finite tool strength overcomes Ancient masonry");
            Check.That(TerrainEditAdmission.Admit(TerrainEditRequest.Clear(bedrockCell, 0, 1000f), cellHardness: Hardness) is TerrainEditRejected { Reason: TerrainEditRejectionReason.TooHard },
                "no finite tool strength overcomes bedrock");

            // BlastCharge.Plan respects cell hardness: nearby dirt & stone break while Ancient masonry stays intact.
            BlastCharge blast = BlastCharge.Plan(
                stoneCell,
                radius: 2,
                materialAt: c => c == dirtCell ? (ushort)BlockId.Dirt
                    : c == timberCell ? (ushort)BlockId.Log
                    : c == stoneCell ? (ushort)BlockId.Stone
                    : c == ancientCell ? (ushort)BlockId.Brick
                    : c == bedrockCell ? (ushort)BlockId.Bedrock
                    : (ushort)BlockId.Air,
                hardnessAt: Hardness);
            Check.That(blast.Cleared.Contains(stoneCell) && blast.Cleared.Contains(timberCell), "blast still clears ordinary stone and timber");
            Check.That(!blast.Cleared.Contains(ancientCell) && !blast.Cleared.Contains(bedrockCell), "blast never includes Ancient masonry or bedrock");

            Console.WriteLine("Hardness (#11289): tool strength thresholds, Ancient masonry Unyielding refusal, and blast protection verified.");
        }
    }
}
