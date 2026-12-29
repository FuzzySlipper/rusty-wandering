using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Containers;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>
/// Everything the expedition owns together with its survival tracks, in one Engine
/// <see cref="InventoryStore"/> and one atomic save (#11804, #12503, #12510): the pack, the gear worn,
/// the goods on the sled, and hunger/breath/wetness/chill. Goods moving between the pack and the sled
/// and rations eaten to restore hunger are saved together in a single write, so whenever the game stops
/// they always agree. Where the sled stands is <c>SledStore</c>'s.
/// </summary>
internal sealed class Holdings
{
    private static readonly InventoryCapacityLimit[] PackLimits = [new(ItemCatalog.Carry, ItemCatalog.CarryLimit)];
    private static readonly InventoryCapacityLimit[] SledLimits = [new(ItemCatalog.SledSpace, ItemCatalog.SledLimit)];

    private readonly record struct SavedSurvival(double Satiety, double Breath, double Wetness, double Chill)
    {
        internal static SavedSurvival From(SurvivalState state) => new(
            state.Satiety == 0d ? 0d : state.Satiety,
            state.Breath == 0d ? 0d : state.Breath,
            state.Wetness == 0d ? 0d : state.Wetness,
            state.Chill == 0d ? 0d : state.Chill);
    }

    private readonly InventoryStore store = new();
    private readonly ItemMarks marks = new();
    private readonly ItemContainers containers;
    private readonly Container pack;
    private readonly Container sled = new(new EntityId(ProductIds.SledObject));
    private readonly Dictionary<EquipmentSlot, CatalogItem> worn = [];
    private readonly Dictionary<EquipmentSlot, Mark> wornMarks = [];
    private readonly ProductSaveSlot<CarriedItems> slot;
    private bool started;
    private SurvivalState survival = SurvivalState.Fresh;
    private (ulong Goods, ulong Worn, SavedSurvival Survival) saved;
    private ulong wornMarksRevision;
    private IReadOnlyList<ItemCount> sledGoods = [];
    private ulong? sledGoodsAt;

    internal Holdings(IEngineContext engine, ProductStore saves, SaveIdentity identity)
    {
        slot = new ProductSaveSlot<CarriedItems>(engine, saves, SaveManifest.PlayerInventory, new InventoryCodec(identity));
        containers = new ItemContainers(store, ResolveDefinition, marks: marks);
        pack = new PackContainer(getReserved: () => ReservedHotbarSlots?.Invoke());
    }

    /// <summary>Hotbar slots reserved for non-item actions, consulted by <see cref="Pack"/>'s fill order in every <see cref="RustyWorlds.Handling.Deal"/> (#12729, #13113).</summary>
    internal Func<IReadOnlySet<int>?>? ReservedHotbarSlots { get; set; }

    /// <summary>Shared ownership marks attached to <see cref="Containers"/> (<see cref="RustyWorlds.Handling.Ownership"/>, #13113).</summary>
    internal ItemMarks Marks => marks;

    /// <summary>
    /// Authoritative 64-bit fingerprint covering every ownership mark across pack slots, sled stacks, and worn gear (#13113 R13113-1, R13113-2).
    /// Changes automatically whenever any mark is added, cleared, split, or moved — even through <see cref="ContainerEdit"/> directly.
    /// </summary>
    internal ulong MarksRevision
    {
        get
        {
            const ulong OffsetBasis = 14695981039346656037UL;
            const ulong Prime = 1099511628211UL;
            ulong hash = OffsetBasis;

            static ulong Mix(ulong h, ulong value) => (h ^ value) * Prime;
            static ulong MixString(ulong h, string? text)
            {
                if (string.IsNullOrEmpty(text)) return Mix(h, 0UL);
                for (int i = 0; i < text.Length; i++)
                    h = Mix(h, text[i]);
                return Mix(h, (ulong)text.Length);
            }

            if (store.TryGetInventory(pack.Owner, out _))
            {
                foreach (InventoryStack stack in store.View(pack.Owner).Stacks.OrderBy(s => InventorySlots.SlotOf(s.Id)))
                {
                    Mark mark = marks.Of(new StackPlace(pack.Owner, stack.Id));
                    if (mark == Mark.None) continue;
                    hash = Mix(hash, 1UL);
                    hash = Mix(hash, (ulong)InventorySlots.SlotOf(stack.Id));
                    hash = Mix(hash, stack.Quantity);
                    hash = Mix(hash, (ulong)(mark.With ?? Leave.No));
                    hash = MixString(hash, mark.Of.Group);
                }
            }

            if (store.TryGetInventory(sled.Owner, out _))
            {
                foreach (InventoryStack stack in store.View(sled.Owner).Stacks.OrderBy(s => s.Id.Value, StringComparer.Ordinal))
                {
                    Mark mark = marks.Of(new StackPlace(sled.Owner, stack.Id));
                    if (mark == Mark.None) continue;
                    hash = Mix(hash, 2UL);
                    hash = Mix(hash, (ulong)ItemCatalog.Of(stack.Definition).Code);
                    hash = Mix(hash, stack.Quantity);
                    hash = Mix(hash, (ulong)(mark.With ?? Leave.No));
                    hash = MixString(hash, mark.Of.Group);
                }
            }

            foreach (EquipmentSlot eqSlot in EquipmentSlots.All)
            {
                if (!wornMarks.TryGetValue(eqSlot, out Mark mark) || mark == Mark.None) continue;
                hash = Mix(hash, 3UL);
                hash = Mix(hash, (ulong)eqSlot);
                hash = Mix(hash, (ulong)(mark.With ?? Leave.No));
                hash = MixString(hash, mark.Of.Group);
            }

            return unchecked(hash ^ wornMarksRevision);
        }
    }

    /// <summary>Ownership mark carried by the item currently worn in <paramref name="where"/>, or <see cref="Mark.None"/> (#13113 R13113-2).</summary>
    internal Mark WornMarkOf(EquipmentSlot where) => wornMarks.TryGetValue(where, out Mark mark) ? mark : Mark.None;

    /// <summary>Sets or clears the ownership mark carried by worn gear in <paramref name="where"/> (#13113 R13113-2).</summary>
    internal void SetWornMark(EquipmentSlot where, Mark mark)
    {
        Mark existing = WornMarkOf(where);
        if (Equals(existing, mark)) return;
        if (mark == Mark.None) wornMarks.Remove(where);
        else wornMarks[where] = mark;
        wornMarksRevision++;
    }

    /// <summary>Clears all worn-gear ownership marks (used on restart and before save restore, #13113 R13113-2).</summary>
    internal void ClearWornMarks()
    {
        if (wornMarks.Count == 0) return;
        wornMarks.Clear();
        wornMarksRevision++;
    }

    /// <summary>Returns a pack <see cref="Container"/> honouring <paramref name="keepFree"/> reserved hotbar slots.</summary>
    internal Container PackFor(IReadOnlySet<int>? keepFree) =>
        keepFree is null || keepFree.Count == 0 ? pack : new PackContainer(keepFree);

    /// <summary>
    /// Splits restored unmarked sled stacks to reconstruct saved marked stacks without changing total sled counts (#13113 R13113-2).
    /// </summary>
    internal void ApplyRestoredSledMarks(IEnumerable<(CatalogItem Item, int Count, Mark Mark)> markedGoods)
    {
        ArgumentNullException.ThrowIfNull(markedGoods);
        ulong prevRev = store.Revision;
        bool wasGoodsUnsaved = GoodsUnsaved;

        Dictionary<CatalogItem, int> remaining = [];
        foreach (InventoryStack stack in store.View(sled.Owner).Stacks)
        {
            if (stack.Quantity == 0) continue;
            CatalogItem item = ItemCatalog.Of(stack.Definition);
            remaining[item] = remaining.TryGetValue(item, out int prev) ? prev + (int)stack.Quantity : (int)stack.Quantity;
        }

        List<InventoryStack> nextStacks = [];
        List<(InventoryStackId Id, Mark Mark)> stackMarks = [];
        int seq = 0;

        foreach ((CatalogItem item, int count, Mark mark) in markedGoods)
        {
            if (count <= 0 || mark == Mark.None || !remaining.TryGetValue(item, out int avail) || avail <= 0)
                continue;
            int take = Math.Min(count, avail);
            remaining[item] = avail - take;
            for (int left = take; left > 0;)
            {
                int chunk = (int)Math.Min((ulong)left, item.MaxStack);
                InventoryStackId stackId = InventoryStackId.Parse($"stack.{++seq}");
                nextStacks.Add(new InventoryStack(stackId, item.DefinitionId, (ulong)chunk));
                stackMarks.Add((stackId, mark));
                left -= chunk;
            }
        }

        foreach (KeyValuePair<CatalogItem, int> entry in remaining.OrderBy(kv => kv.Key.Code))
        {
            for (int left = entry.Value; left > 0;)
            {
                int chunk = (int)Math.Min((ulong)left, entry.Key.MaxStack);
                InventoryStackId stackId = InventoryStackId.Parse($"stack.{++seq}");
                nextStacks.Add(new InventoryStack(stackId, entry.Key.DefinitionId, (ulong)chunk));
                left -= chunk;
            }
        }

        if (store.TryGetInventory(sled.Owner, out _))
            containers.Retire(sled);
        containers.Restore(sled, new ContainerContents(nextStacks, []), SledLimits);
        foreach ((InventoryStackId id, Mark mark) in stackMarks)
            marks.Set(new StackPlace(sled.Owner, id), mark);
        sledGoodsAt = null;

        if (!wasGoodsUnsaved && saved.Goods == prevRev)
            saved = (store.Revision, saved.Worn, saved.Survival);
    }

    private static ItemDefinition ResolveDefinition(ItemDefinitionId item) =>
        Trading.FrontierCurrency.TryGetDefinition(item, out ItemDefinition coin) ? coin : ItemCatalog.Of(item).Definition;

    /// <summary>Default starting tools placed in the pack (never in hand; Frontier Blade stays equipped in MainHand, #12727).</summary>
    internal static readonly SlotContents[] StartingPackTools =
    [
        new(InventorySlots.HotbarSlots, ItemCatalog.Pickaxe, 1),
        new(InventorySlots.HotbarSlots + 1, ItemCatalog.BlacksmithHammer, 1),
    ];

    /// <summary>
    /// Takes up what was saved (idempotent: shared by <see cref="SurvivalModule"/> and <see cref="InventoryModule"/>).
    /// Without a save it can read, an expedition starts fed and breathing, armed with the Frontier Blade and carrying a
    /// pickaxe and blacksmith hammer in its pack (#12727, #12510).
    /// </summary>
    internal void Start()
    {
        if (started) return;
        started = true;
        CarriedItems owned = slot.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: CarriedItems restored }
            ? restored
            : new CarriedItems(StartingPackTools, [new EquippedItem(EquipmentSlot.MainHand, ItemCatalog.Blade)], [], SurvivalState.Fresh);
        containers.Restore(pack, new ContainerContents(
            [.. owned.Slots.Select(held => new InventoryStack(InventorySlots.Stack(held.Slot), held.Item.DefinitionId, (ulong)held.Count))], []), PackLimits);
        containers.Restore(sled, new ContainerContents([.. SledStacks(owned.Sled)], []), SledLimits);
        foreach (EquippedItem entry in owned.Worn) worn[entry.Slot] = entry.Item;
        survival = owned.Survival;
        WornRevision++;
        saved = (store.Revision, WornRevision, SavedSurvival.From(survival));
    }

    /// <summary>Survival tracks restored from the shared atomic save (or <see cref="SurvivalState.Fresh"/>).</summary>
    internal SurvivalState RestoredSurvival => survival;

    /// <summary>Records the latest survival tracks owned by <see cref="SurvivalModule"/> so the next atomic save persists them with goods (#12510).</summary>
    internal void SyncSurvival(SurvivalState current) => survival = current;

    /// <summary>Underlying Rusty Worlds item containers shared with <see cref="RustyWorlds.Handling.PackUses"/> and <c>WorldThingsModule</c> (#12730, #13108).</summary>
    internal ItemContainers Containers => containers;

    /// <summary>Underlying Engine <see cref="InventoryStore"/> backing pack, sled, and world containers (#13108).</summary>
    internal InventoryStore Store => store;

    /// <summary>Underlying pack container shared with <see cref="RustyWorlds.Handling.HoldsThings"/> and <see cref="RustyWorlds.Handling.PackUses"/> (#12730).</summary>
    internal Container Pack => pack;

    /// <summary>Underlying sled cargo container shared with <see cref="InventoryModule"/> and <see cref="WanderingPackScreen"/> (#13110).</summary>
    internal Container Sled => sled;

    /// <summary>What the pack holds, in slot order.</summary>
    internal IReadOnlyList<SlotContents> Held() => Slots(store.View(pack.Owner));

    /// <summary>What the pack holds partway through an edit.</summary>
    internal IReadOnlyList<SlotContents> Held(ContainerEdit edit) => Slots(edit.Inventory.View(pack.Owner));

    /// <summary>What the pack weighs, against <see cref="ItemCatalog.CarryLimit"/>.</summary>
    internal ulong PackLoad => store.View(pack.Owner).Capacity.FirstOrDefault(usage => usage.Metric == ItemCatalog.Carry).Used;

    internal IReadOnlyDictionary<EquipmentSlot, CatalogItem> Worn => worn;

    /// <summary>Changes whenever something is put on or taken off.</summary>
    internal ulong WornRevision { get; private set; }

    /// <summary>Puts gear on, or takes it off with null. What it came from or goes back to is the caller's own edit.</summary>
    internal void Wear(EquipmentSlot where, CatalogItem? item)
    {
        if (item is null) worn.Remove(where);
        else worn[where] = item;
        WornRevision++;
    }

    /// <summary>The goods on the sled, one count per kind in the catalogue's order. It is read every update, so it is kept until something changes.</summary>
    internal IReadOnlyList<ItemCount> SledGoods
    {
        get
        {
            if (sledGoodsAt != store.Revision)
            {
                sledGoods = [.. store.View(sled.Owner).Stacks.GroupBy(stack => ItemCatalog.Of(stack.Definition), stack => (int)stack.Quantity)
                    .Select(kind => new ItemCount(kind.Key, kind.Sum())).OrderBy(goods => goods.Item.Code)];
                sledGoodsAt = store.Revision;
            }

            return sledGoods;
        }
    }

    /// <summary>How many things the sled holds, against <see cref="ItemCatalog.SledLimit"/>.</summary>
    internal int SledLoad => SledGoods.Sum(goods => goods.Count);

    internal int OnSled(CatalogItem item) => SledGoods.FirstOrDefault(goods => goods.Item == item).Count;

    /// <summary>Moves up to this many of an item from the pack to the sled; returns how many there was space for.</summary>
    internal int Stow(CatalogItem item, int count) => Move(pack, sled, item, count);

    /// <summary>Moves up to this many of an item from the sled to the pack; returns how many the pack could take.</summary>
    internal int Unstow(CatalogItem item, int count, IReadOnlySet<int>? keepFree = null) =>
        Move(sled, keepFree is null || keepFree.Count == 0 ? pack : new PackContainer(keepFree), item, count);

    /// <summary>Uses up one of an item on the sled, or returns false when it holds none.</summary>
    internal bool UseFromSled(CatalogItem item)
    {
        using ContainerEdit edit = containers.Edit();
        edit.Use(sled, item.DefinitionId, 1);
        return edit.Publish();
    }

    /// <summary>Uses up some of an item in the pack as part of an edit, the hotbar's last.</summary>
    internal void Use(ContainerEdit edit, CatalogItem item, int count) => edit.Use(pack, item.DefinitionId, (ulong)count);

    /// <summary>Takes a count out of one of the pack's slots as part of an edit.</summary>
    internal void Take(ContainerEdit edit, SlotChange change) =>
        edit.Inventory.Consume(pack.Owner, InventorySlots.Stack(change.Slot), (ulong)change.Count);

    /// <summary>
    /// Puts new items into the pack as part of an edit, by its fill order. Empty slots in <paramref name="keepFree"/> are taken
    /// only when no other is left. The edit is refused if they don't all fit, unless asked for what fits.
    /// </summary>
    internal ContainerAddition Add(ContainerEdit edit, CatalogItem item, int count, IReadOnlySet<int>? keepFree = null, WhenFull whenFull = WhenFull.RefuseAll) =>
        edit.Add(keepFree is null ? pack : new PackContainer(keepFree), item.DefinitionId, (ulong)count, whenFull);

    /// <summary>Puts items into one of the pack's slots as part of an edit.</summary>
    internal void Give(ContainerEdit edit, SlotChange change) =>
        edit.Inventory.Grant(pack.Owner, change.Item.Definition, InventorySlots.Stack(change.Slot), (ulong)change.Count);

    /// <summary>
    /// Changes the pack in one edit: all of it happens or none does. <paramref name="change"/> may stop it with a reason of its
    /// own. Returns why it didn't happen, or null when it is done.
    /// </summary>
    internal string? Change(Func<ContainerEdit, string?> change)
    {
        try
        {
            using ContainerEdit edit = containers.Edit();
            if (change(edit) is string stopped) return stopped;
            return edit.Publish() ? null : Why(edit.Refusal);
        }
        catch (MechanicsException refusal)
        {
            return refusal.Reason.ToString();
        }
    }

    /// <summary>Resets the pack to the expedition's starting tools and leaves the traveller armed with the Frontier Blade. The sled keeps its goods.</summary>
    internal void StartOver()
    {
        using ContainerEdit edit = containers.Edit();
        edit.Empty(pack);
        foreach (SlotContents tool in StartingPackTools)
        {
            Give(edit, new SlotChange(tool.Slot, tool.Item, tool.Count));
        }
        edit.Publish();
        for (int s = 0; s < InventorySlots.Count; s++)
            marks.Set(new StackPlace(pack.Owner, InventorySlots.Stack(s)), Mark.None);
        worn.Clear();
        ClearWornMarks();
        Wear(EquipmentSlot.MainHand, ItemCatalog.Blade);
    }

    /// <summary>Whether pack, worn gear, or sled goods changed since the last atomic save (distinct from passive hunger drift).</summary>
    internal bool GoodsUnsaved => saved.Goods != store.Revision || saved.Worn != WornRevision;

    /// <summary>Whether anything changed (goods, worn gear, or survival tracks) since the last atomic save.</summary>
    internal bool Unsaved => saved != (store.Revision, WornRevision, SavedSurvival.From(survival));

    /// <summary>Saves pack, worn gear, sled goods, and survival tracks as one atomic record. Returns whether it was written; if not, it still counts as unsaved.</summary>
    internal bool Save()
    {
        SavedSurvival snapshot = SavedSurvival.From(survival);
        if (!slot.Save(new CarriedItems(Held(), Equipped(), SledGoods, survival))) return false;
        saved = (store.Revision, WornRevision, snapshot);
        return true;
    }

    /// <summary>Writes the shared record only if goods, worn gear, or survival tracks changed since the last write.</summary>
    internal bool SaveIfUnsaved() => !Unsaved || Save();

    /// <summary>What is worn, in canonical slot order.</summary>
    internal IReadOnlyList<EquippedItem> Equipped() => [.. EquipmentSlots.All.Where(worn.ContainsKey).Select(where => new EquippedItem(where, worn[where]))];

    internal string SaveReadout => $"restore={slot.RestoreOutcome} saves={slot.Saves} failure={slot.LastFailure ?? "none"}";

    internal string SledReadout => $"load={SledLoad}/{ItemCatalog.SledLimit} cargo=[{(SledGoods.Count == 0 ? "empty"
        : string.Join(", ", SledGoods.Select(goods => $"{goods.Count} {goods.Item.Name.ToLowerInvariant()}")))}]";

    /// <summary>Says why an edit was refused, in the words the Engine's own refusals use for the same thing.</summary>
    private static string Why(ContainerStop stop) => stop switch
    {
        ContainerStop.Limit => MechanicsRefusal.Capacity.ToString(),
        ContainerStop.Slots => InventorySlots.NoFreeSlot,
        _ => stop.ToString(),
    };

    private int Move(Container from, Container to, CatalogItem item, int count)
    {
        if (count <= 0) return 0;
        using ContainerEdit edit = containers.Edit();
        ContainerMove move = edit.Move(from, to, item.DefinitionId, (ulong)count, WhenFull.MoveWhatFits);
        if (move.Moved > 0) edit.Publish();
        return (int)move.Moved;
    }

    private static IReadOnlyList<SlotContents> Slots(InventoryView view) => [.. view.Stacks
        .Select(stack => new SlotContents(InventorySlots.SlotOf(stack.Id), ItemCatalog.Of(stack.Definition), (int)stack.Quantity))
        .OrderBy(contents => contents.Slot)];

    /// <summary>Lays saved counts out as stacks no larger than the pack's.</summary>
    private static IEnumerable<InventoryStack> SledStacks(IReadOnlyList<ItemCount> goods)
    {
        int number = 0;
        foreach (ItemCount kind in goods)
        {
            for (ulong left = (ulong)kind.Count; left > 0;)
            {
                ulong amount = Math.Min(left, kind.Item.MaxStack);
                yield return new InventoryStack(InventoryStackId.Parse($"stack.{++number}"), kind.Item.DefinitionId, amount);
                left -= amount;
            }
        }
    }

    /// <summary>The hotbar and the pack's slots. They fill in order and are used up by <see cref="InventorySlots.SpendRank"/>.</summary>
    private sealed class PackContainer : Container
    {
        private readonly IReadOnlySet<int>? keepFree;
        private readonly Func<IReadOnlySet<int>?>? getReserved;

        internal PackContainer(IReadOnlySet<int>? keepFree = null, Func<IReadOnlySet<int>?>? getReserved = null)
            : base(new EntityId(ProductIds.PlayerEntity))
        {
            this.keepFree = keepFree;
            this.getReserved = getReserved;
            Slots = [.. Enumerable.Range(0, InventorySlots.Count).Select(InventorySlots.Stack)];
        }

        public override IEnumerable<InventoryStackId> FillOrder(InventoryView contents, InventoryStack arriving)
        {
            IEnumerable<InventoryStackId> order = base.FillOrder(contents, arriving);
            IReadOnlySet<int>? reserved = keepFree ?? getReserved?.Invoke();
            if (reserved is null || reserved.Count == 0) return order;
            HashSet<InventoryStackId> held = [.. contents.Stacks.Select(stack => stack.Id)];
            return order.OrderBy(slot => !held.Contains(slot) && reserved.Contains(InventorySlots.SlotOf(slot)));
        }

        public override IEnumerable<InventoryStack> EmptyOrder(InventoryView contents) =>
            contents.Stacks.OrderBy(stack => InventorySlots.SpendRank(InventorySlots.SlotOf(stack.Id)));
    }
}
