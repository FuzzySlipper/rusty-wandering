using System.Numerics;

namespace CraftSurvive.Game.Modules.Towns;

/// <summary>
/// One change in a town's development (#11407): the block variant laid in a cell of its plan in place of the one the rules laid there,
/// since a day of the world's clock (<see cref="Sky.WorldTime.Day"/>).
/// </summary>
internal readonly record struct TownSwap(int Column, int Row, string Variant, long Since);

/// <summary>
/// How a town visibly changes (#11407; den-wiki wandering-years/town-development, "How a town visibly changes"): a block of its plan is
/// swapped for another of its swap group, the blocks that share its <see cref="TownBlock.SlotSignature"/>, such as a building lot
/// becoming a house. Daggerfall's location variants swap blocks the same way (rusty-dagger <c>DaggerfallLocationAssembly.Swapped</c>).
/// A town's plan is laid from its key as ever (<see cref="TownPlanner.For"/>) and its development, the swaps, laid over it: the same
/// key and swaps give the same town, so a revisit is the town it was until it changes again. A swap keeps every slot's place, footprint
/// and service and the block's sides and ground, so the walked ground under the town and its services stay as they were; a slot whose
/// type and fills a swap keeps keeps its building, and any other draws its building and interior anew from the town's key and the block
/// swapped in. What decides a swap is still open (Town development, "Open boundaries"): swaps are made by hand for now.
/// </summary>
internal static class TownDevelopment
{
    /// <summary>
    /// Each variant's swap group: the variants of other blocks with its signature, in key order (a block's own flip that lays the same
    /// slots is no change to its town); a variant with none is absent.
    /// </summary>
    internal static Dictionary<string, string[]> GroupsOf(IReadOnlyDictionary<string, TownBlock> variants)
    {
        Dictionary<string, string[]> groups = [];
        foreach (IGrouping<string, TownBlock> group in variants.Values.GroupBy(block => block.SlotSignature))
        {
            string[] keys = [.. group.Select(block => block.Key).Order(StringComparer.Ordinal)];
            foreach (string key in keys)
            {
                string[] others = [.. keys.Where(other => PlanCell.Parse(other).Block != PlanCell.Parse(key).Block)];
                if (others.Length > 0) groups[key] = others;
            }
        }

        return groups;
    }

    /// <summary>
    /// The variants a cell of a town's plan, as the rules laid it, may swap to: its swap group's, those built for the town's
    /// settlement type. The block the rules laid is not among them: a swap back to it is the swap undone.
    /// </summary>
    internal static string[] Choices(TownPlan laid, TownContent content, int column, int row) =>
        column < 0 || row < 0 || column >= laid.Columns || row >= laid.Rows
            || !content.SwapGroups.TryGetValue(laid.At(column, row).Variant, out string[]? group)
            ? []
            : [.. group.Where(variant => content.Variants[variant].Suits(laid.Kind))];

    /// <summary>Why a swap cannot be laid over a town's plan as the rules laid it, or none.</summary>
    internal static string? Refused(TownPlan laid, TownContent content, TownSwap swap)
    {
        if (swap.Column < 0 || swap.Row < 0 || swap.Column >= laid.Columns || swap.Row >= laid.Rows)
            return $"cell {swap.Column},{swap.Row} is off the town's {laid.Columns}x{laid.Rows} grid";
        string at = laid.At(swap.Column, swap.Row).Variant;
        return Choices(laid, content, swap.Column, swap.Row).Contains(swap.Variant) ? null
            : $"{swap.Variant} does not swap with {at} in a {laid.Kind}; it swaps with {Listed(Choices(laid, content, swap.Column, swap.Row))}";
    }

    /// <summary>
    /// A town's plan as its development has it: each swap's cell laid with its block, the plan as the rules laid it where it has none.
    /// Swaps are laid in order, a later one in a cell replacing an earlier, and one back to the block the rules laid undoing it; one
    /// that no longer swaps (a save that outlived its blocks) is left out. <paramref name="identity"/> is the town's key's (<see cref="TownPlanner.Hash"/>), which every draw is made from.
    /// </summary>
    internal static TownPlan Developed(TownPlan laid, IReadOnlyList<TownSwap> swaps, TownContent content, ulong identity)
    {
        Dictionary<(int Column, int Row), TownSwap> latest = [];
        foreach (TownSwap swap in swaps)
        {
            // A swap back to the block the rules laid undoes the cell's swap.
            bool onGrid = swap.Column >= 0 && swap.Row >= 0 && swap.Column < laid.Columns && swap.Row < laid.Rows;
            if (onGrid && swap.Variant == laid.At(swap.Column, swap.Row).Variant) latest.Remove((swap.Column, swap.Row));
            else if (Refused(laid, content, swap) is null) latest[(swap.Column, swap.Row)] = swap;
        }

        if (latest.Count == 0) return laid;

        PlanCell[] cells = [.. laid.Cells];
        foreach (TownSwap swap in latest.Values) cells[(swap.Column * laid.Rows) + swap.Row] = PlanCell.Parse(swap.Variant);
        Dictionary<(int, int, string), string> fills = new(laid.Fills), interiors = new(laid.Interiors);
        Dictionary<(int, int, string), Upkeep> upkeeps = new(laid.Upkeeps);
        foreach (((int column, int row), TownSwap swap) in latest.OrderBy(entry => entry.Key))
        {
            TownBlock from = content.Variants[laid.At(column, row).Variant], to = content.Variants[swap.Variant];
            foreach (BlockBuilding building in from.Buildings)
            {
                fills.Remove((column, row, building.Slot));
                interiors.Remove((column, row, building.Slot));
                upkeeps.Remove((column, row, building.Slot));
            }

            foreach (BlockBuilding building in to.Buildings)
            {
                (int, int, string) slot = (column, row, building.Slot);
                BlockBuilding? was = from.Buildings.FirstOrDefault(other => other.Slot == building.Slot);
                bool kept = was is not null && was.Type == building.Type && was.Fill.SequenceEqual(building.Fill);
                string fill = kept ? laid.Fills[slot] : Fill(building, to, column, row, swap.Variant);
                fills[slot] = fill;
                upkeeps[slot] = TownWealth.UpkeepOf(laid.Fortune, TownWealth.CareOf(identity, column, row, building.Slot));
                if (kept && laid.Interiors.TryGetValue(slot, out string? interior)) interiors[slot] = interior;
                else if (building.Service is string trade && content.Kit[fill].Space is not null)
                {
                    TownInterior[] fitting = [.. content.Interiors.Values.Where(room => room.Trade == trade && room.Fits(content.Kit[fill]))
                        .OrderBy(room => room.Key, StringComparer.Ordinal)];
                    if (fitting.Length > 0)
                        interiors[slot] = fitting[(int)(TownPlanner.Draw(identity, $"interior/{column}/{row}/{building.Slot}/{swap.Variant}") % (ulong)fitting.Length)].Key;
                }
            }
        }

        return laid with { Cells = cells, Fills = fills, Interiors = interiors, Upkeeps = upkeeps, Swaps = [.. latest.Values.OrderBy(swap => (swap.Column, swap.Row))] };

        // A slot's building drawn as the rules draw it (TownPlanner.Finish), from the block swapped in: built for the town's type and
        // its block's wealth, and not one already standing next door while another remains.
        string Fill(BlockBuilding building, TownBlock block, int column, int row, string variant)
        {
            string[] suited = TownPlanner.Worthy(TownPlanner.Suited(building, content, laid.Kind), content, TownWealth.At(laid.Wealth, block));
            Vector2 at = (new Vector2(column, row) * TownBlock.Metres) + building.At;
            string[] apart = [.. suited.Where(fill => !Standing(column, row).Any(other => other.Fill == fill && Vector2.Distance(other.At, at) < TownPlanner.NextDoorMetres))];
            string[] choices = apart.Length > 0 ? apart : suited;
            return choices[(int)(TownPlanner.Draw(identity, $"fill/{column}/{row}/{building.Slot}/{variant}") % (ulong)choices.Length)];
        }

        // The buildings standing in the town's other cells, where they stand in its plan.
        IEnumerable<(Vector2 At, string Fill)> Standing(int column, int row) =>
            Enumerable.Range(0, laid.Columns).SelectMany(c => Enumerable.Range(0, laid.Rows).Select(r => (c, r)))
                .Where(cell => cell != (column, row))
                .SelectMany(cell => content.Variants[cells[(cell.c * laid.Rows) + cell.r].Variant].Buildings
                    .Where(other => fills.ContainsKey((cell.c, cell.r, other.Slot)))
                    .Select(other => ((new Vector2(cell.c, cell.r) * TownBlock.Metres) + other.At, fills[(cell.c, cell.r, other.Slot)])));
    }

    private static string Listed(string[] variants) => variants.Length == 0 ? "none" : string.Join(", ", variants);
}
