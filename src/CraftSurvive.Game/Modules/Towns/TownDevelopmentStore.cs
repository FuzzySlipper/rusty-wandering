using System.Buffers;
using System.Globalization;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Persistence;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// Owns the expedition's town development (#11407): the blocks swapped into each town's plan, saved at once. A town without any is laid
/// as the rules lay it. Swaps are made by hand for now (craft.town.swap); what decides them is still open design.
/// </summary>
internal sealed class TownDevelopmentStore
{
    private readonly ProductSaveSlot<IReadOnlyList<StoredSwap>> slot;
    private readonly IReadOnlyDictionary<ulong, string> blocks;
    /// <summary>Replaced whole on a change, never edited: towns are stood off the update and read it there.</summary>
    private volatile StoredSwap[] stored = [];

    internal TownDevelopmentStore(IEngineContext engine, ProductStore store, SaveIdentity identity, TownContent content)
    {
        slot = new ProductSaveSlot<IReadOnlyList<StoredSwap>>(engine, store, SaveManifest.TownDevelopment, new TownDevelopmentCodec(identity));
        blocks = content.Blocks.Keys.ToDictionary(TownPlanner.Hash);
    }

    /// <summary>Takes up the saved development, before any town is stood.</summary>
    internal void Start()
    {
        if (slot.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: IReadOnlyList<StoredSwap> saved }) stored = [.. saved];
    }

    /// <summary>A town's swaps, by its key, in cell order; a swap whose block is no longer in the library is left out.</summary>
    internal IReadOnlyList<TownSwap> For(string town)
    {
        ulong key = TownPlanner.Hash(town);
        StoredSwap[] now = stored;
        return [.. now.Where(swap => swap.Town == key && blocks.ContainsKey(swap.Block))
            .Select(swap => new TownSwap(swap.Column, swap.Row, TownBlock.Variant(blocks[swap.Block], swap.Turn, swap.Flip), swap.Since))];
    }

    /// <summary>Lays a block in a town's cell since a day, replacing any swap there before; with none, the cell goes back to its plan.</summary>
    internal void Set(string town, int column, int row, PlanCell? cell, long day)
    {
        ulong key = TownPlanner.Hash(town);
        List<StoredSwap> next = [.. stored.Where(swap => !(swap.Town == key && swap.Column == column && swap.Row == row))];
        if (cell is PlanCell laid) next.Add(new(key, column, row, TownPlanner.Hash(laid.Block), laid.Turn, laid.Flip, day));
        next.Sort((a, b) => (a.Town, a.Column, a.Row).CompareTo((b.Town, b.Column, b.Row)));
        stored = [.. next];
        slot.Save(stored);
    }

    internal string Readout => string.Create(CultureInfo.InvariantCulture,
        $"swaps={stored.Length} towns={stored.Select(swap => swap.Town).Distinct().Count()} restore={slot.RestoreOutcome} saves={slot.Saves} failure={slot.LastFailure ?? "none"}");
}
