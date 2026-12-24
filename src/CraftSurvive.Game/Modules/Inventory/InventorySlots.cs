using Rusty.Engine.Mechanics;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>One occupied slot: which slot, what kind of item, and how many.</summary>
internal readonly record struct SlotContents(int Slot, CatalogItem Item, int Count);

/// <summary>One change a plan makes to a slot: a count taken out of it, or put into it.</summary>
internal readonly record struct SlotChange(int Slot, CatalogItem Item, int Count);

/// <summary>What a move does: what leaves which slots first, then what arrives; or why it cannot be done.</summary>
internal sealed record SlotPlan(IReadOnlyList<SlotChange> Taken, IReadOnlyList<SlotChange> Given, string? Refusal = null)
{
    internal static SlotPlan Refused(string why) => new([], [], why);
}

/// <summary>
/// Where carried things sit. The player has <see cref="HotbarSlots"/> hotbar slots and
/// <see cref="PackSlots"/> pack slots in one numbering, hotbar first; each holds one stack of one
/// kind, up to <see cref="ItemCatalog.StackMaximum"/>. A thing lives in exactly one slot: the hotbar
/// is slots of its own, not shortcuts to the pack. These rules are pure: they plan over what the
/// slots hold, and the inventory carries a plan out as one edit.
/// </summary>
internal static class InventorySlots
{
    internal const int HotbarSlots = 9;
    internal const int PackSlots = 27;
    internal const int Count = HotbarSlots + PackSlots;

    /// <summary>What the player is told when the slots have no space, whatever the weight.</summary>
    internal const string NoFreeSlot = "no free slot";

    private const string StackPrefix = "slot.";

    private static readonly InventoryStackId[] Stacks = [.. Enumerable.Range(0, Count).Select(slot => InventoryStackId.Parse($"{StackPrefix}{slot}"))];

    /// <summary>The Engine stack a slot is.</summary>
    internal static InventoryStackId Stack(int slot) => Stacks[slot];

    /// <summary>The slot an Engine stack is, or -1 when it is none of them.</summary>
    internal static int SlotOf(InventoryStackId stack)
    {
        for (int slot = 0; slot < Count; slot++)
        {
            if (Stacks[slot].Equals(stack))
            {
                return slot;
            }
        }

        return -1;
    }

    internal static bool IsSlot(int slot) => slot is >= 0 and < Count;

    internal static bool IsHotbar(int slot) => slot is >= 0 and < HotbarSlots;

    private static int Room(CatalogItem item) => (int)item.MaxStack;

    /// <summary>Whether the slots have space for all of these, whatever they weigh. Where they then go is the pack's own fill order.</summary>
    internal static bool HaveSpace(IReadOnlyList<SlotContents> held, params IReadOnlyList<ItemCount> arriving)
    {
        int empty = Count - held.Count;
        foreach (ItemCount kind in arriving)
        {
            int most = Room(kind.Item);
            int left = kind.Count - held.Where(contents => contents.Item == kind.Item).Sum(contents => most - contents.Count);
            if (left > 0) empty -= (left + most - 1) / most;
        }

        return empty >= 0;
    }

    /// <summary>
    /// The order slots give items up in, lowest first: the pack from its last slot back, then the hotbar, so what the player
    /// put on the hotbar is spent last.
    /// </summary>
    internal static int SpendRank(int slot) => IsHotbar(slot) ? Count - slot : -slot;

    /// <summary>
    /// Moves a stack, or some of it (<paramref name="count"/>, zero for all), from one slot to another:
    /// into an empty slot; onto a stack of the same kind, as much as it has room for; or, the whole
    /// stack only, swapping places with a stack of another kind.
    /// </summary>
    internal static SlotPlan PlanMove(IReadOnlyList<SlotContents> held, int from, int to, int count)
    {
        if (!IsSlot(from) || !IsSlot(to))
        {
            return SlotPlan.Refused($"there is no slot {(IsSlot(from) ? to : from)}");
        }

        if (from == to)
        {
            return SlotPlan.Refused("it is already there");
        }

        SlotContents? source = held.FirstOrDefault(contents => contents.Slot == from) is { Count: > 0 } found ? found : null;
        if (source is not SlotContents moving)
        {
            return SlotPlan.Refused($"slot {from} is empty");
        }

        int amount = count <= 0 ? moving.Count : Math.Min(count, moving.Count);
        SlotContents? target = held.FirstOrDefault(contents => contents.Slot == to) is { Count: > 0 } there ? there : null;
        if (target is not SlotContents onto)
        {
            return new SlotPlan([new(from, moving.Item, amount)], [new(to, moving.Item, amount)]);
        }

        if (onto.Item == moving.Item)
        {
            int moved = Math.Min(amount, Room(onto.Item) - onto.Count);
            return moved <= 0
                ? SlotPlan.Refused($"the {onto.Item.Id} in slot {to} is a full stack")
                : new SlotPlan([new(from, moving.Item, moved)], [new(to, moving.Item, moved)]);
        }

        return amount < moving.Count
            ? SlotPlan.Refused($"part of a stack cannot go onto the {onto.Item.Id} in slot {to}")
            : new SlotPlan(
                [new(from, moving.Item, moving.Count), new(to, onto.Item, onto.Count)],
                [new(to, moving.Item, moving.Count), new(from, onto.Item, onto.Count)]);
    }

    /// <summary>True when removing <paramref name="removedCost"/> and adding <paramref name="addedCost"/> stays within <see cref="ItemCatalog.CarryLimit"/> (#11804 R11804-1).</summary>
    internal static bool CanFitLoadDelta(ulong currentLoad, ulong removedCost, ulong addedCost)
    {
        if (addedCost <= removedCost) return true;
        ulong netIncrease = addedCost - removedCost;
        return currentLoad <= ItemCatalog.CarryLimit && netIncrease <= ItemCatalog.CarryLimit - currentLoad;
    }

    /// <summary>True when equipping <paramref name="source"/> into its matching slot (swapping any worn item) fits both slot and carry capacity (#11804 R11804-1).</summary>
    internal static bool CanEquip(
        IReadOnlyDictionary<EquipmentSlot, CatalogItem> equipped,
        ulong currentLoad,
        SlotContents source)
    {
        if (source.Count <= 0 || source.Item.Gear is not GearProfile gear) return false;
        if (!equipped.TryGetValue(gear.Slot, out CatalogItem? previous)) return true;
        return CanFitLoadDelta(currentLoad, source.Item.CarryCost, previous.CarryCost);
    }

    /// <summary>Computes every pack/hotbar slot that can legally accept unequipping or swapping <paramref name="worn"/> from <paramref name="equipSlot"/> (#11804 R11804-1).</summary>
    internal static IReadOnlyList<int> PlanUnequipTargets(
        IReadOnlyList<SlotContents> held,
        ulong currentLoad,
        EquipmentSlot equipSlot,
        CatalogItem worn)
    {
        Dictionary<int, SlotContents> bySlot = held.Where(c => c.Count > 0).ToDictionary(c => c.Slot);
        List<int> valid = [];
        for (int to = 0; to < Count; to++)
        {
            if (!bySlot.TryGetValue(to, out SlotContents existing))
            {
                if (CanFitLoadDelta(currentLoad, 0UL, worn.CarryCost)) valid.Add(to);
            }
            else if (existing.Item.Gear?.Slot == equipSlot && existing.Count == 1
                && CanFitLoadDelta(currentLoad, existing.Item.CarryCost, worn.CarryCost))
            {
                valid.Add(to);
            }
        }

        return valid;
    }
}
