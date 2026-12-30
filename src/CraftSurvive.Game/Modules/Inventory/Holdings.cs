using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Containers;
using RustyWorlds.Handling;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>
/// Distinguishes how a transfer or trade selects among fungible and followed copies of an item (#13247 R13247-2):
/// <see cref="Any"/> for unrestricted bulk requests (such as Take All), <see cref="UnnamedOnly"/> when the player
/// explicitly chose an ordinary displayed line, or <see cref="Named"/> when the player chose a specific followed item.
/// </summary>
internal readonly record struct FollowedSelection
{
    private readonly bool unnamedOnly;
    private readonly string? name;

    private FollowedSelection(bool unnamedOnly, string? name)
    {
        this.unnamedOnly = unnamedOnly;
        this.name = name;
    }

    /// <summary>Unrestricted bulk request: any matching stack is eligible.</summary>
    internal static FollowedSelection Any => default;

    /// <summary>Explicitly selected ordinary (unfollowed) lot: never matches a followed named item.</summary>
    internal static FollowedSelection UnnamedOnly => new(unnamedOnly: true, name: null);

    /// <summary>Explicitly selected followed item: matches only the lot carrying <paramref name="name"/>.</summary>
    internal static FollowedSelection Named(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new(unnamedOnly: false, name: name);
    }

    /// <summary>Builds an explicit lot selection from a displayed line's optional followed name.</summary>
    internal static FollowedSelection FromLineName(string? followedName) =>
        string.IsNullOrEmpty(followedName) ? UnnamedOnly : Named(followedName);

    /// <summary>Resolves an optional explicit selection alongside the legacy optional followed name parameter.</summary>
    internal static FollowedSelection Resolve(FollowedSelection? selection, string? preferredFollowedName) =>
        selection ?? (!string.IsNullOrEmpty(preferredFollowedName) ? Named(preferredFollowedName) : Any);

    internal bool IsAny => !unnamedOnly && name is null;
    internal bool IsUnnamedOnly => unnamedOnly;
    internal string? FollowedName => name;

    internal bool Matches(string? actualFollowedName) =>
        name is not null ? string.Equals(actualFollowedName, name, StringComparison.Ordinal)
        : unnamedOnly ? actualFollowedName is null
        : true;
}

/// <summary>
/// Everything the expedition owns together with its survival tracks, in one Engine
/// <see cref="InventoryStore"/> and one atomic save (#11804, #12503, #12510, #13247): the pack, the gear worn,
/// the goods on the sled, hunger/breath/wetness/chill, and named-item provenance (<see cref="Histories"/>).
/// Goods moving between the pack, worn gear, sled, world containers, and shop counters share one
/// <see cref="HoldingsProvenance"/> so followed items keep unbroken identity across deals, chests, sleep, and saves.
/// </summary>
internal sealed class Holdings
{
    private static readonly InventoryCapacityLimit[] PackLimits = [new(ItemCatalog.Carry, ItemCatalog.CarryLimit)];
    private static readonly InventoryCapacityLimit[] SledLimits = [new(ItemCatalog.SledSpace, ItemCatalog.SledLimit)];

    private static readonly InventoryStackId[] WornStackIds =
        [.. Enumerable.Range(0, EquipmentSlots.Count).Select(i => InventoryStackId.Parse($"worn.{i}"))];

    internal static readonly InventoryStackId WornSwapStack = InventoryStackId.Parse("worn.swap");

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
    private readonly Container pack;
    private readonly Container sled = new(new EntityId(ProductIds.SledObject));
    private readonly Container wornContainer = new(new EntityId(ProductIds.WornGearContainer));
    private readonly HoldingsProvenance provenance;
    private readonly ItemContainers containers;
    private readonly Dictionary<EquipmentSlot, CatalogItem> worn = [];
    private readonly Dictionary<EquipmentSlot, Mark> wornMarks = [];
    private readonly Dictionary<EquipmentSlot, EntityId> wornUniqueEntities = [];
    private readonly ProductSaveSlot<CarriedItems> slot;
    private readonly ProductSaveSlot<ItemHistoriesSnapshot> historiesSlot;
    private bool started;
    private bool hadSavedHistories;
    private SurvivalState survival = SurvivalState.Fresh;
    private (ulong Goods, ulong Worn, SavedSurvival Survival) saved;
    private ulong savedHistoriesFingerprint;
    private ulong wornMarksRevision;
    private IReadOnlyList<ItemCount> sledGoods = [];
    private ulong? sledGoodsAt;

    internal Holdings(IEngineContext engine, ProductStore saves, SaveIdentity identity)
    {
        slot = new ProductSaveSlot<CarriedItems>(engine, saves, SaveManifest.PlayerInventory, new InventoryCodec(identity));
        historiesSlot = new ProductSaveSlot<ItemHistoriesSnapshot>(engine, saves, SaveManifest.ItemHistories, new ItemHistoriesCodec(identity));
        pack = new PackContainer(getReserved: () => ReservedHotbarSlots?.Invoke());
        provenance = new HoldingsProvenance(store, ResolveDefinition, marks, pack, sled, wornContainer);
        containers = provenance.Containers;
    }

    /// <summary>Stack id inside <see cref="WornContainer"/> for <paramref name="slot"/>.</summary>
    internal static InventoryStackId WornStack(EquipmentSlot slot) => WornStackIds[(int)slot];

    /// <summary>Equipment slot index for a <see cref="WornContainer"/> stack id, or -1 if none.</summary>
    internal static int WornSlotOf(InventoryStackId stack)
    {
        for (int i = 0; i < WornStackIds.Length; i++)
            if (WornStackIds[i].Equals(stack)) return i;
        return -1;
    }

    /// <summary>Equipment slot index for a unique item entity currently inside <see cref="WornContainer"/>, or -1 if none (#13247 R13247-1).</summary>
    internal int WornSlotOf(EntityId uniqueEntity)
    {
        foreach (KeyValuePair<EquipmentSlot, EntityId> pair in wornUniqueEntities)
            if (pair.Value.Equals(uniqueEntity)) return (int)pair.Key;
        return -1;
    }

    /// <summary>Hotbar slots reserved for non-item actions, consulted by <see cref="Pack"/>'s fill order in every <see cref="RustyWorlds.Handling.Deal"/> (#12729, #13113).</summary>
    internal Func<IReadOnlySet<int>?>? ReservedHotbarSlots { get; set; }

    /// <summary>Shared ownership marks attached to <see cref="Containers"/> (<see cref="RustyWorlds.Handling.Ownership"/>, #13113).</summary>
    internal ItemMarks Marks => marks;

    /// <summary>Single authoritative Rusty Worlds provenance bridge shared across Holdings, Things, Trade, and PackUses (#13247).</summary>
    internal HoldingsProvenance Provenance => provenance;

    /// <summary>Shared named-item provenance tracker attached to <see cref="Containers"/> (#13247).</summary>
    internal Histories Histories => provenance.Histories;

    /// <summary>Dedicated container backing currently worn/wielded gear so followed items stay tracked across equip/unequip (#13247).</summary>
    internal Container WornContainer => wornContainer;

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
                Mark mark = WornMarkOf(eqSlot);
                if (mark == Mark.None) continue;
                hash = Mix(hash, 3UL);
                hash = Mix(hash, (ulong)eqSlot);
                hash = Mix(hash, (ulong)(mark.With ?? Leave.No));
                hash = MixString(hash, mark.Of.Group);
            }

            return unchecked(hash ^ wornMarksRevision);
        }
    }

    /// <summary>Authoritative 64-bit fingerprint covering every followed item's history and live container binding (#13247).</summary>
    internal ulong HistoriesRevision => ComputeHistoriesFingerprint();

    /// <summary>Ownership mark carried by the item currently worn in <paramref name="where"/>, or <see cref="Mark.None"/> (#13113 R13113-2).</summary>
    internal Mark WornMarkOf(EquipmentSlot where)
    {
        if (wornMarks.TryGetValue(where, out Mark cached) && cached != Mark.None)
            return cached;
        if (!store.TryGetInventory(wornContainer.Owner, out _))
            return Mark.None;
        if (wornUniqueEntities.TryGetValue(where, out EntityId uid))
            return marks.Of(uid);
        return marks.Of(new StackPlace(wornContainer.Owner, WornStack(where)));
    }

    /// <summary>Sets or clears the ownership mark carried by worn gear in <paramref name="where"/> (#13113 R13113-2).</summary>
    internal void SetWornMark(EquipmentSlot where, Mark mark)
    {
        if (store.TryGetInventory(wornContainer.Owner, out _))
        {
            marks.Set(new StackPlace(wornContainer.Owner, WornStack(where)), mark);
            if (wornUniqueEntities.TryGetValue(where, out EntityId uid))
                marks.Set(uid, mark);
        }

        Mark existing = wornMarks.TryGetValue(where, out Mark prev) ? prev : Mark.None;
        if (Equals(existing, mark)) return;
        if (mark == Mark.None) wornMarks.Remove(where);
        else wornMarks[where] = mark;
        wornMarksRevision++;
    }

    /// <summary>Clears all worn-gear ownership marks (used on restart and before save restore, #13113 R13113-2).</summary>
    internal void ClearWornMarks()
    {
        if (store.TryGetInventory(wornContainer.Owner, out _))
        {
            for (int i = 0; i < WornStackIds.Length; i++)
                marks.Set(new StackPlace(wornContainer.Owner, WornStackIds[i]), Mark.None);
            foreach (EntityId uid in wornUniqueEntities.Values)
                marks.Set(uid, Mark.None);
        }

        if (wornMarks.Count == 0) return;
        wornMarks.Clear();
        wornMarksRevision++;
    }

    /// <summary>Returns a pack <see cref="Container"/> honouring <paramref name="keepFree"/> reserved hotbar slots and preserving <see cref="Container.Holder"/>.</summary>
    internal Container PackFor(IReadOnlySet<int>? keepFree) =>
        keepFree is null || keepFree.Count == 0
            ? pack
            : new PackContainer(keepFree) { Holder = pack.Holder };

    /// <summary>
    /// Splits restored unmarked sled stacks to reconstruct saved marked stacks without changing total sled counts (#13113 R13113-2),
    /// while preserving any followed item names already bound on the sled (#13247).
    /// </summary>
    internal void ApplyRestoredSledMarks(IEnumerable<(CatalogItem Item, int Count, Mark Mark)> markedGoods)
    {
        ArgumentNullException.ThrowIfNull(markedGoods);
        ulong prevRev = store.Revision;
        bool wasGoodsUnsaved = GoodsUnsaved;

        List<(CatalogItem Item, string Name, Mark Mark)> followedStacks = [];
        List<(ItemState State, string? Name, Mark Mark)> existingUniques = [];
        Dictionary<CatalogItem, int> remaining = [];

        InventoryView currentView = store.View(sled.Owner);
        foreach (InventoryStack stack in currentView.Stacks)
        {
            if (stack.Quantity == 0) continue;
            CatalogItem item = ItemCatalog.Of(stack.Definition);
            StackPlace place = new(sled.Owner, stack.Id);
            if (Histories.NameOf(place) is string name)
            {
                followedStacks.Add((item, name, marks.Of(place)));
                if (stack.Quantity > 1)
                {
                    int extra = (int)(stack.Quantity - 1);
                    remaining[item] = remaining.TryGetValue(item, out int prev) ? prev + extra : extra;
                }
                continue;
            }
            remaining[item] = remaining.TryGetValue(item, out int p) ? p + (int)stack.Quantity : (int)stack.Quantity;
        }

        foreach (UniqueInventoryItem u in currentView.UniqueItems)
        {
            if (store.TryGetItem(u.Entity, out ItemState? state) && state is not null)
                existingUniques.Add((state, Histories.NameOf(u.Entity), marks.Of(u.Entity)));
        }

        List<InventoryStack> nextStacks = [];
        List<(InventoryStackId Id, Mark Mark)> stackMarks = [];
        List<(InventoryStackId Id, string Name)> stackNames = [];
        int seq = 0;

        foreach ((CatalogItem item, string name, Mark existingMark) in followedStacks)
        {
            InventoryStackId stackId = InventoryStackId.Parse($"stack.{++seq}");
            nextStacks.Add(new InventoryStack(stackId, item.DefinitionId, 1UL));
            stackNames.Add((stackId, name));
            if (existingMark != Mark.None) stackMarks.Add((stackId, existingMark));
        }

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
        containers.Restore(sled, new ContainerContents(nextStacks, [.. existingUniques.Select(u => u.State)]), SledLimits);
        foreach ((InventoryStackId id, Mark mark) in stackMarks)
            marks.Set(new StackPlace(sled.Owner, id), mark);
        foreach ((InventoryStackId id, string name) in stackNames)
            Histories.Set(new StackPlace(sled.Owner, id), name);
        foreach ((ItemState state, string? name, Mark mark) in existingUniques)
        {
            if (mark != Mark.None) marks.Set(state.Entity, mark);
            if (name is not null) Histories.Set(state.Entity, name);
        }
        sledGoodsAt = null;

        if (!wasGoodsUnsaved && saved.Goods == prevRev)
            saved = (store.Revision, saved.Worn, saved.Survival);
    }

    private static ItemDefinition ResolveDefinition(ItemDefinitionId item) =>
        Trading.FrontierCurrency.TryGetDefinition(item, out ItemDefinition coin) ? coin
        : ItemCatalog.TryOfUnique(item, out CatalogItem unique) ? ItemCatalog.UniqueDefinitionOf(unique)
        : ItemCatalog.Of(item).Definition;

    /// <summary>Default starting tools placed in the pack (never in hand; Frontier Blade stays equipped in MainHand, #12727).</summary>
    internal static readonly SlotContents[] StartingPackTools =
    [
        new(InventorySlots.HotbarSlots, ItemCatalog.Pickaxe, 1),
        new(InventorySlots.HotbarSlots + 1, ItemCatalog.BlacksmithHammer, 1),
    ];

    /// <summary>
    /// Takes up what was saved (idempotent: shared by <see cref="SurvivalModule"/> and <see cref="InventoryModule"/>).
    /// Restores <see cref="SaveManifest.ItemHistories"/> FIRST so every followed item name can bind onto its restored
    /// container stack/unique item cleanly (<c>docs/quests-in-code.md</c>, #13247).
    /// </summary>
    internal void Start()
    {
        if (started) return;
        started = true;

        // 1. Histories MUST be restored before any container with followed item names is read.
        ItemHistoriesSnapshot? restoredHistories = historiesSlot.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: ItemHistoriesSnapshot hist }
            ? hist
            : null;
        if (restoredHistories is not null)
        {
            hadSavedHistories = true;
            Histories.Restore(restoredHistories.Histories);
            provenance.QueueRestoredBindings(restoredHistories.Bindings);
        }
        else
        {
            hadSavedHistories = false;
            Histories.Restore(null);
        }

        // 2. Restore pack, sled, worn gear, and survival tracks from PlayerInventory.
        CarriedItems owned = slot.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: CarriedItems restored }
            ? restored
            : new CarriedItems(StartingPackTools, [new EquippedItem(EquipmentSlot.MainHand, ItemCatalog.Blade)], [], SurvivalState.Fresh);

        List<InventoryStack> packStacks = [.. owned.Slots.Select(held => new InventoryStack(InventorySlots.Stack(held.Slot), held.Item.DefinitionId, (ulong)held.Count))];
        List<ItemState> packUniques = [];
        List<(EntityId Id, string Name)> packUniqueNames = [];
        List<(InventoryStackId Id, string Name)> packStackNames = [];

        List<InventoryStack> wornStacks = [.. owned.Worn.Select(entry => new InventoryStack(WornStack(entry.Slot), entry.Item.DefinitionId, 1UL))];
        List<ItemState> wornUniques = [];
        List<(EntityId Id, string Name)> wornUniqueNames = [];
        List<(InventoryStackId Id, string Name)> wornStackNames = [];
        wornUniqueEntities.Clear();

        List<InventoryStack> sledStacks = [.. SledStacks(owned.Sled)];
        List<ItemState> sledUniques = [];
        List<(EntityId Id, string Name)> sledUniqueNames = [];
        List<(InventoryStackId Id, string Name)> sledStackNames = [];

        if (restoredHistories is not null)
        {
            int sledFollowedSeq = 1;
            foreach (SavedFollowedBinding b in restoredHistories.Bindings)
            {
                if (Histories.Of(b.Name) is not { IsOver: false }) continue;
                if (!ItemCatalog.TryFind(b.ItemCode, out CatalogItem item)) continue;

                switch (b.Location)
                {
                    case FollowedBindingLocation.PackSlot:
                        if (b.IsUnique)
                        {
                            EntityId uid = provenance.AllocateUniqueItemEntity();
                            packUniques.Add(new ItemState(uid, ItemCatalog.UniqueDefinitionOf(item)));
                            packUniqueNames.Add((uid, b.Name));
                        }
                        else if (InventorySlots.IsSlot(b.SlotIndex))
                        {
                            InventoryStackId stackId = InventorySlots.Stack(b.SlotIndex);
                            if (packStacks.Any(s => s.Id == stackId && s.Definition == item.DefinitionId && s.Quantity == 1))
                                packStackNames.Add((stackId, b.Name));
                        }
                        break;

                    case FollowedBindingLocation.WornSlot:
                        if (EquipmentSlots.IsValid((EquipmentSlot)b.SlotIndex))
                        {
                            EquipmentSlot eqSlot = (EquipmentSlot)b.SlotIndex;
                            InventoryStackId stackId = WornStack(eqSlot);
                            if (b.IsUnique)
                            {
                                // Reconcile with base worn entry so the equipment slot holds only the transformed unique item (#13247 R13247-1).
                                int baseIdx = wornStacks.FindIndex(s => s.Id == stackId && s.Definition == item.DefinitionId);
                                if (baseIdx >= 0)
                                {
                                    wornStacks.RemoveAt(baseIdx);
                                    EntityId uid = provenance.AllocateUniqueItemEntity();
                                    wornUniques.Add(new ItemState(uid, ItemCatalog.UniqueDefinitionOf(item)));
                                    wornUniqueNames.Add((uid, b.Name));
                                    wornUniqueEntities[eqSlot] = uid;
                                }
                            }
                            else
                            {
                                if (wornStacks.Any(s => s.Id == stackId && s.Definition == item.DefinitionId))
                                    wornStackNames.Add((stackId, b.Name));
                            }
                        }
                        break;

                    case FollowedBindingLocation.Sled:
                        if (b.IsUnique)
                        {
                            // SledGoods counts unique items in PlayerInventory.Sled; deduct 1 from unnamed base sled stacks so reload never duplicates (#13247 R13247-1).
                            bool reconciled = false;
                            for (int i = 0; i < sledStacks.Count; i++)
                            {
                                if (sledStacks[i].Definition != item.DefinitionId || sledStacks[i].Quantity == 0) continue;
                                if (sledStackNames.Any(n => n.Id == sledStacks[i].Id)) continue;
                                if (sledStacks[i].Quantity == 1)
                                    sledStacks.RemoveAt(i);
                                else
                                    sledStacks[i] = new InventoryStack(sledStacks[i].Id, sledStacks[i].Definition, sledStacks[i].Quantity - 1);
                                reconciled = true;
                                break;
                            }
                            if (reconciled)
                            {
                                EntityId uid = provenance.AllocateUniqueItemEntity();
                                sledUniques.Add(new ItemState(uid, ItemCatalog.UniqueDefinitionOf(item)));
                                sledUniqueNames.Add((uid, b.Name));
                            }
                        }
                        else
                        {
                            // Split 1 piece off an unnamed matching sled stack so the followed item occupies its own 1-piece stack.
                            for (int i = 0; i < sledStacks.Count; i++)
                            {
                                if (sledStacks[i].Definition != item.DefinitionId || sledStacks[i].Quantity == 0) continue;
                                if (sledStackNames.Any(n => n.Id == sledStacks[i].Id)) continue;
                                if (sledStacks[i].Quantity == 1)
                                {
                                    sledStackNames.Add((sledStacks[i].Id, b.Name));
                                    break;
                                }
                                sledStacks[i] = new InventoryStack(sledStacks[i].Id, sledStacks[i].Definition, sledStacks[i].Quantity - 1);
                                InventoryStackId followedId = InventoryStackId.Parse($"sled.followed.{sledFollowedSeq++}");
                                sledStacks.Add(new InventoryStack(followedId, item.DefinitionId, 1UL));
                                sledStackNames.Add((followedId, b.Name));
                                break;
                            }
                        }
                        break;
                }
            }
        }

        ReplaceContainer(pack, new ContainerContents(packStacks, packUniques), PackLimits);
        foreach ((InventoryStackId id, string name) in packStackNames)
            Histories.Set(new StackPlace(pack.Owner, id), name);
        foreach ((EntityId id, string name) in packUniqueNames)
            Histories.Set(id, name);

        ReplaceContainer(sled, new ContainerContents(sledStacks, sledUniques), SledLimits);
        foreach ((InventoryStackId id, string name) in sledStackNames)
            Histories.Set(new StackPlace(sled.Owner, id), name);
        foreach ((EntityId id, string name) in sledUniqueNames)
            Histories.Set(id, name);

        ReplaceContainer(wornContainer, new ContainerContents(wornStacks, wornUniques), []);
        foreach ((InventoryStackId id, string name) in wornStackNames)
            Histories.Set(new StackPlace(wornContainer.Owner, id), name);
        foreach ((EntityId id, string name) in wornUniqueNames)
            Histories.Set(id, name);

        worn.Clear();
        foreach (EquippedItem entry in owned.Worn) worn[entry.Slot] = entry.Item;
        survival = owned.Survival;
        WornRevision++;
        saved = (store.Revision, WornRevision, SavedSurvival.From(survival));
        savedHistoriesFingerprint = ComputeHistoriesFingerprint();
    }

    /// <summary>Survival tracks restored from the shared atomic save (or <see cref="SurvivalState.Fresh"/>).</summary>
    internal SurvivalState RestoredSurvival => survival;

    /// <summary>Records the latest survival tracks owned by <see cref="SurvivalModule"/> so the next atomic save persists them with goods (#12510).</summary>
    internal void SyncSurvival(SurvivalState current) => survival = current;

    /// <summary>Underlying Rusty Worlds item containers shared with <see cref="RustyWorlds.Handling.PackUses"/> and <c>WorldThingsModule</c> (#12730, #13108).</summary>
    internal ItemContainers Containers => containers;

    /// <summary>Underlying Engine <see cref="InventoryStore"/> backing pack, worn gear, sled, and world containers (#13108, #13247).</summary>
    internal InventoryStore Store => store;

    /// <summary>Underlying pack container shared with <see cref="RustyWorlds.Handling.HoldsThings"/> and <see cref="RustyWorlds.Handling.PackUses"/> (#12730).</summary>
    internal Container Pack => pack;

    /// <summary>Underlying sled cargo container shared with <see cref="InventoryModule"/> and <see cref="WanderingPackScreen"/> (#13110).</summary>
    internal Container Sled => sled;

    /// <summary>What the pack holds, in slot order.</summary>
    internal IReadOnlyList<SlotContents> Held() => Slots(store.View(pack.Owner));

    /// <summary>What the pack holds partway through an edit.</summary>
    internal IReadOnlyList<SlotContents> Held(ContainerEdit edit) => Slots(edit.Inventory.View(pack.Owner));

    /// <summary>Unique items currently held inside the pack (e.g. items transformed via <see cref="ContainerEdit.Becomes"/>, #13247).</summary>
    internal IReadOnlyList<UniqueInventoryItem> UniqueHeld() => store.View(pack.Owner).UniqueItems;

    /// <summary>Unique items currently stowed on the sled (e.g. transformed via <see cref="ContainerEdit.Becomes"/>, #13247 R13247-1).</summary>
    internal IReadOnlyList<UniqueInventoryItem> UniqueSled() => store.View(sled.Owner).UniqueItems;

    /// <summary>Unique items currently worn in equipment slots (e.g. transformed via <see cref="ContainerEdit.Becomes"/>, #13247 R13247-1).</summary>
    internal IReadOnlyList<UniqueInventoryItem> UniqueWorn() => store.View(wornContainer.Owner).UniqueItems;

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

    /// <summary>
    /// Equips the gear item in <paramref name="packSlot"/> into <paramref name="targetSlot"/> by moving it between
    /// <see cref="Pack"/> and <see cref="WornContainer"/> in one atomic <see cref="ContainerEdit"/> so both
    /// <see cref="Histories"/> provenance and <see cref="ItemMarks"/> travel seamlessly (#13247).
    /// </summary>
    internal string? EquipFromPackSlot(int packSlot, EquipmentSlot targetSlot, CatalogItem candidate, CatalogItem? previous)
    {
        InventoryStackId fromStack = InventorySlots.Stack(packSlot);
        InventoryStackId wornStack = WornStack(targetSlot);
        bool hasWornStack = store.TryGetInventory(wornContainer.Owner, out _)
            && store.View(wornContainer.Owner).Stacks.Any(s => s.Id == wornStack);
        bool hasWornUnique = wornUniqueEntities.TryGetValue(targetSlot, out EntityId previousUniqueId)
            && store.TryGetInventory(wornContainer.Owner, out _)
            && store.View(wornContainer.Owner).UniqueItems.Any(u => u.Entity.Equals(previousUniqueId));

        string? failed = Change(edit =>
        {
            if (previous is null || (!hasWornStack && !hasWornUnique))
            {
                edit.Cause = new Cause("equipped", provenance.PlayerActor);
                ContainerMove moved = edit.MoveStack(pack, wornContainer, fromStack, 1UL, WhenFull.RefuseAll, onto: wornStack);
                return moved.Moved == 1UL ? null : Why(moved.Stop);
            }

            // Atomic swap: move incoming pack item to temporary slot in WornContainer (freeing pack slot & load),
            // move previously worn item back into pack, then slide incoming item into its equipment slot.
            edit.Cause = new Cause("equipped", provenance.PlayerActor);
            ContainerMove toSwap = edit.MoveStack(pack, wornContainer, fromStack, 1UL, WhenFull.RefuseAll, onto: WornSwapStack);
            if (toSwap.Moved != 1UL) return Why(toSwap.Stop);

            edit.Cause = new Cause("unequipped", provenance.PlayerActor);
            ContainerMove returned = hasWornUnique
                ? edit.MoveUnique(wornContainer, pack, previousUniqueId, WhenFull.RefuseAll)
                : edit.MoveStack(wornContainer, pack, wornStack, 1UL, WhenFull.RefuseAll, onto: fromStack);
            if (returned.Moved != 1UL) return Why(returned.Stop);

            edit.Cause = new Cause("equipped", provenance.PlayerActor);
            ContainerMove settled = edit.Rearrange(wornContainer, WornSwapStack, wornStack, 1UL, swaps: false, joins: false);
            return settled.Moved == 1UL ? null : Why(settled.Stop);
        });

        if (failed is not null) return failed;

        wornUniqueEntities.Remove(targetSlot);
        Wear(targetSlot, candidate);
        SyncWornMarkFromContainer(targetSlot);
        return null;
    }

    /// <summary>
    /// Unequips the gear item in <paramref name="equipSlot"/> back into <see cref="Pack"/> in one atomic
    /// <see cref="ContainerEdit"/> so <see cref="Histories"/> provenance and <see cref="ItemMarks"/> travel intact (#13247).
    /// </summary>
    internal string? UnequipToPackSlot(
        EquipmentSlot equipSlot,
        CatalogItem wornItem,
        int targetPackSlot,
        IReadOnlySet<int>? keepFree,
        out int placedSlot)
    {
        placedSlot = -1;
        InventoryStackId wornStack = WornStack(equipSlot);
        bool hasWornStack = store.TryGetInventory(wornContainer.Owner, out _)
            && store.View(wornContainer.Owner).Stacks.Any(s => s.Id == wornStack);
        bool hasWornUnique = wornUniqueEntities.TryGetValue(equipSlot, out EntityId wornUniqueId)
            && store.TryGetInventory(wornContainer.Owner, out _)
            && store.View(wornContainer.Owner).UniqueItems.Any(u => u.Entity.Equals(wornUniqueId));

        int resolvedSlot = -1;
        string? failed = Change(edit =>
        {
            edit.Cause = new Cause("unequipped", provenance.PlayerActor);
            if (hasWornUnique)
            {
                Container dest = targetPackSlot >= 0 ? pack : PackFor(keepFree);
                ContainerMove moved = edit.MoveUnique(wornContainer, dest, wornUniqueId, WhenFull.RefuseAll);
                if (moved.Moved != 1UL) return Why(moved.Stop);
                return null;
            }
            if (hasWornStack)
            {
                Container dest = targetPackSlot >= 0 ? pack : PackFor(keepFree);
                InventoryStackId? onto = targetPackSlot >= 0 ? InventorySlots.Stack(targetPackSlot) : null;
                ContainerMove moved = edit.MoveStack(wornContainer, dest, wornStack, 1UL, WhenFull.RefuseAll, onto: onto);
                if (moved.Moved != 1UL) return Why(moved.Stop);
                resolvedSlot = moved.Stacks.Count > 0 ? InventorySlots.SlotOf(moved.Stacks[0].To) : targetPackSlot;
                return null;
            }

            // Fallback when a legacy caller called Wear() directly without populating WornContainer.
            if (targetPackSlot >= 0)
            {
                Give(edit, new SlotChange(targetPackSlot, wornItem, 1));
                resolvedSlot = targetPackSlot;
                return null;
            }

            ContainerAddition added = Add(edit, wornItem, 1, keepFree);
            if (added.Added != 1UL) return Why(added.Stop);
            resolvedSlot = InventorySlots.SlotOf(added.Stacks[0].Id);
            return null;
        });

        if (failed is not null) return failed;

        placedSlot = resolvedSlot;
        wornUniqueEntities.Remove(equipSlot);
        Wear(equipSlot, null);
        SetWornMark(equipSlot, Mark.None);
        return null;
    }

    private void SyncWornMarkFromContainer(EquipmentSlot eqSlot)
    {
        Mark mark = !store.TryGetInventory(wornContainer.Owner, out _)
            ? Mark.None
            : wornUniqueEntities.TryGetValue(eqSlot, out EntityId uid)
                ? marks.Of(uid)
                : marks.Of(new StackPlace(wornContainer.Owner, WornStack(eqSlot)));
        Mark prev = wornMarks.TryGetValue(eqSlot, out Mark cached) ? cached : Mark.None;
        if (Equals(prev, mark)) return;
        if (mark == Mark.None) wornMarks.Remove(eqSlot);
        else wornMarks[eqSlot] = mark;
        wornMarksRevision++;
    }

    /// <summary>The goods on the sled, one count per kind in the catalogue's order. It is read every update, so it is kept until something changes.</summary>
    internal IReadOnlyList<ItemCount> SledGoods
    {
        get
        {
            if (sledGoodsAt != store.Revision)
            {
                InventoryView view = store.View(sled.Owner);
                Dictionary<CatalogItem, int> totals = [];
                foreach (InventoryStack stack in view.Stacks)
                {
                    CatalogItem item = ItemCatalog.Of(stack.Definition);
                    totals[item] = totals.TryGetValue(item, out int prev) ? prev + (int)stack.Quantity : (int)stack.Quantity;
                }
                foreach (UniqueInventoryItem u in view.UniqueItems)
                {
                    CatalogItem item = ItemCatalog.Of(u.Definition);
                    totals[item] = totals.TryGetValue(item, out int prev) ? prev + 1 : 1;
                }
                sledGoods = [.. totals.Select(kv => new ItemCount(kv.Key, kv.Value)).OrderBy(goods => goods.Item.Code)];
                sledGoodsAt = store.Revision;
            }

            return sledGoods;
        }
    }

    /// <summary>How many things the sled holds, against <see cref="ItemCatalog.SledLimit"/>.</summary>
    internal int SledLoad => SledGoods.Sum(goods => goods.Count);

    internal int OnSled(CatalogItem item) => SledGoods.FirstOrDefault(goods => goods.Item == item).Count;

    /// <summary>Moves up to this many of an item from the pack to the sled; returns how many there was space for.</summary>
    internal int Stow(CatalogItem item, int count) =>
        Move(pack, sled, item, count, new Cause(Became.PutIn, provenance.PlayerActor));

    /// <summary>Moves up to this many of an item from the sled to the pack; returns how many the pack could take.</summary>
    internal int Unstow(CatalogItem item, int count, IReadOnlySet<int>? keepFree = null) =>
        Move(sled, PackFor(keepFree), item, count, new Cause(Became.Taken, provenance.PlayerActor));

    /// <summary>Uses up one of an item on the sled, or returns false when it holds none.</summary>
    internal bool UseFromSled(CatalogItem item, Cause? cause = null)
    {
        using ContainerEdit edit = containers.Edit(cause ?? new Cause("eaten", provenance.PlayerActor));
        edit.Use(sled, item.DefinitionId, 1);
        return edit.Publish();
    }

    /// <summary>Uses up some of an item in the pack as part of an edit, the hotbar's last.</summary>
    internal void Use(ContainerEdit edit, CatalogItem item, int count) => edit.Use(pack, item.DefinitionId, (ulong)count);

    /// <summary>Takes a count out of one of the pack's slots as part of an edit through <see cref="ContainerEdit.UseStack"/> so <see cref="Histories"/> hears every consumption (#13247).</summary>
    internal void Take(ContainerEdit edit, SlotChange change) =>
        edit.UseStack(pack, InventorySlots.Stack(change.Slot), (ulong)change.Count);

    /// <summary>
    /// Puts new items into the pack as part of an edit, by its fill order. Empty slots in <paramref name="keepFree"/> are taken
    /// only when no other is left. The edit is refused if they don't all fit, unless asked for what fits.
    /// </summary>
    internal ContainerAddition Add(ContainerEdit edit, CatalogItem item, int count, IReadOnlySet<int>? keepFree = null, WhenFull whenFull = WhenFull.RefuseAll) =>
        edit.Add(PackFor(keepFree), item.DefinitionId, (ulong)count, whenFull);

    /// <summary>Puts items into one of the pack's slots as part of an edit.</summary>
    internal void Give(ContainerEdit edit, SlotChange change) =>
        edit.Inventory.Grant(pack.Owner, change.Item.Definition, InventorySlots.Stack(change.Slot), (ulong)change.Count);

    /// <summary>
    /// Changes the pack in one edit: all of it happens or none does. <paramref name="change"/> may stop it with a reason of its
    /// own. Returns why it didn't happen, or null when it is done.
    /// </summary>
    internal string? Change(Func<ContainerEdit, string?> change, Cause? cause = null)
    {
        try
        {
            using ContainerEdit edit = containers.Edit(cause);
            if (change(edit) is string stopped) return stopped;
            return edit.Publish() ? null : Why(edit.Refusal);
        }
        catch (MechanicsException refusal)
        {
            return refusal.Reason.ToString();
        }
    }

    // --- Named-item provenance helpers (RustyWorlds.Containers.Histories, #13247) ---

    /// <summary>Name of the followed item in pack slot <paramref name="slot"/>, or null when unfollowed.</summary>
    internal string? FollowedNameOfSlot(int slot) =>
        InventorySlots.IsSlot(slot) && store.TryGetInventory(pack.Owner, out _)
            ? Histories.NameOf(new StackPlace(pack.Owner, InventorySlots.Stack(slot)))
            : null;

    /// <summary>True when pack slot <paramref name="slot"/> holds a followed named item.</summary>
    internal bool IsFollowedSlot(int slot) => FollowedNameOfSlot(slot) is not null;

    /// <summary>Name of the followed item currently worn in <paramref name="eqSlot"/>, or null.</summary>
    internal string? FollowedNameOfWorn(EquipmentSlot eqSlot)
    {
        if (!store.TryGetInventory(wornContainer.Owner, out _)) return null;
        if (wornUniqueEntities.TryGetValue(eqSlot, out EntityId uid) && Histories.NameOf(uid) is string uniqueName)
            return uniqueName;
        return Histories.NameOf(new StackPlace(wornContainer.Owner, WornStack(eqSlot)));
    }

    /// <summary>Moves a worn item (fungible stack or transformed unique) directly onto the sled in one atomic edit (#13247 R13247-1).</summary>
    internal string? MoveWornToSled(EquipmentSlot eqSlot, CatalogItem item)
    {
        bool hasWornUnique = wornUniqueEntities.TryGetValue(eqSlot, out EntityId wornUid)
            && store.TryGetInventory(wornContainer.Owner, out _)
            && store.View(wornContainer.Owner).UniqueItems.Any(u => u.Entity.Equals(wornUid));
        InventoryStackId wornStack = WornStack(eqSlot);
        bool hasWornStack = store.TryGetInventory(wornContainer.Owner, out _)
            && store.View(wornContainer.Owner).Stacks.Any(s => s.Id == wornStack);

        string? failed = Change(edit =>
        {
            if (hasWornUnique)
            {
                ContainerMove mv = edit.MoveUnique(wornContainer, sled, wornUid, WhenFull.RefuseAll);
                return mv.Moved == 1UL ? null : "The sled is full.";
            }
            if (hasWornStack)
            {
                ContainerMove mv = edit.MoveStack(wornContainer, sled, wornStack, 1UL, WhenFull.RefuseAll);
                return mv.Moved == 1UL ? null : "The sled is full.";
            }

            Mark wornMark = WornMarkOf(eqSlot);
            edit.Add(sled, item.DefinitionId, 1UL, WhenFull.RefuseAll,
                mark: wornMark == Mark.None ? null : wornMark);
            return null;
        }, new Cause(Became.PutIn, provenance.PlayerActor));

        if (failed is not null) return failed;
        wornUniqueEntities.Remove(eqSlot);
        Wear(eqSlot, null);
        SetWornMark(eqSlot, Mark.None);
        return null;
    }

    /// <summary>Begins following one item in pack slot <paramref name="slot"/> under <paramref name="name"/> (splitting 1 piece out if stacked).</summary>
    internal bool FollowPackSlot(int slot, string name, Cause? first = null)
    {
        if (!InventorySlots.IsSlot(slot) || string.IsNullOrWhiteSpace(name)) return false;
        using ContainerEdit edit = containers.Edit();
        return edit.Follow(pack, InventorySlots.Stack(slot), name, first) && edit.Publish();
    }

    /// <summary>
    /// Adds one <paramref name="item"/> into the player's pack and begins following it under <paramref name="name"/> in
    /// one atomic <see cref="ContainerEdit"/> (staying unstacked with its own identity, #13247).
    /// </summary>
    internal bool AddFollowedItem(
        CatalogItem item,
        string name,
        Cause? first = null,
        IReadOnlySet<int>? keepFree = null,
        bool asUnique = false)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (Histories.Of(name) is not null) return false;

        using ContainerEdit edit = containers.Edit();
        Container targetPack = PackFor(keepFree);
        if (asUnique)
        {
            EntityId uid = provenance.AllocateUniqueItemEntity();
            ItemState state = new(uid, ItemCatalog.UniqueDefinitionOf(item));
            if (!edit.AddUnique(targetPack, state)) return false;
            if (!edit.Follow(targetPack, uid, name, first)) return false;
            return edit.Publish();
        }

        // Place onto a free pack slot so it never joins an existing stack before Follow() splits it.
        IReadOnlySet<int>? reserved = keepFree ?? ReservedHotbarSlots?.Invoke();
        InventoryView view = edit.Inventory.View(pack.Owner);
        HashSet<InventoryStackId> occupied = [.. view.Stacks.Select(s => s.Id)];
        int freeSlot = -1;
        for (int pass = 0; pass < 2 && freeSlot < 0; pass++)
        {
            for (int s = 0; s < InventorySlots.Count; s++)
            {
                if (occupied.Contains(InventorySlots.Stack(s))) continue;
                bool isReserved = reserved is not null && reserved.Contains(s);
                if (pass == 0 && isReserved) continue;
                freeSlot = s;
                break;
            }
        }
        if (freeSlot < 0) return false;
        if (PackLoad + item.CarryCost > ItemCatalog.CarryLimit) return false;

        InventoryStackId stackId = InventorySlots.Stack(freeSlot);
        edit.Inventory.Grant(pack.Owner, item.Definition, stackId, 1UL);
        if (!edit.Follow(targetPack, stackId, name, first)) return false;
        return edit.Publish();
    }

    /// <summary>
    /// Transforms a followed item currently carried by the player (pack, worn gear, or sled) into a unique
    /// <paramref name="intoItem"/> via <see cref="ContainerEdit.Becomes"/> in one atomic edit so its provenance
    /// name carries forward seamlessly (#13247).
    /// </summary>
    internal bool TransformFollowedItem(string name, CatalogItem intoItem, Cause? how = null)
    {
        if (Histories.Of(name) is not { IsOver: false }) return false;

        Container[] searchOrder = [pack, wornContainer, sled];
        foreach (Container container in searchOrder)
        {
            if (!store.TryGetInventory(container.Owner, out _)) continue;
            InventoryView view = store.View(container.Owner);

            foreach (InventoryStack stack in view.Stacks)
            {
                if (!string.Equals(Histories.NameOf(new StackPlace(container.Owner, stack.Id)), name, StringComparison.Ordinal))
                    continue;
                int wornIdx = ReferenceEquals(container, wornContainer) ? WornSlotOf(stack.Id) : -1;
                if (ReferenceEquals(container, wornContainer))
                {
                    if (wornIdx < 0 || !EquipmentSlots.IsValid((EquipmentSlot)wornIdx)) return false;
                    if (intoItem.Gear is null || intoItem.Gear.Slot != (EquipmentSlot)wornIdx) return false;
                }
                Mark priorMark = marks.Of(new StackPlace(container.Owner, stack.Id));
                using ContainerEdit edit = containers.Edit(how ?? new Cause(Became.MadeInto, provenance.PlayerActor));
                if (!edit.UseStack(container, stack.Id, 1UL)) return false;
                EntityId nextId = provenance.AllocateUniqueItemEntity();
                ItemState nextState = new(nextId, ItemCatalog.UniqueDefinitionOf(intoItem));
                if (!edit.AddUnique(container, nextState)) return false;
                if (!edit.Becomes(name, container, nextId, how ?? new Cause(Became.MadeInto, provenance.PlayerActor))) return false;
                if (!edit.Publish()) return false;
                if (priorMark != Mark.None) marks.Set(nextId, priorMark);
                if (ReferenceEquals(container, wornContainer))
                {
                    EquipmentSlot eqSlot = (EquipmentSlot)wornIdx;
                    wornUniqueEntities[eqSlot] = nextId;
                    Wear(eqSlot, intoItem);
                    SyncWornMarkFromContainer(eqSlot);
                }
                return true;
            }

            foreach (UniqueInventoryItem u in view.UniqueItems)
            {
                if (!string.Equals(Histories.NameOf(u.Entity), name, StringComparison.Ordinal))
                    continue;
                int wornIdx = ReferenceEquals(container, wornContainer) ? WornSlotOf(u.Entity) : -1;
                if (ReferenceEquals(container, wornContainer))
                {
                    if (wornIdx < 0 || !EquipmentSlots.IsValid((EquipmentSlot)wornIdx)) return false;
                    if (intoItem.Gear is null || intoItem.Gear.Slot != (EquipmentSlot)wornIdx) return false;
                }
                Mark priorMark = marks.Of(u.Entity);
                using ContainerEdit edit = containers.Edit(how ?? new Cause(Became.MadeInto, provenance.PlayerActor));
                if (!edit.UseUnique(container, u.Entity)) return false;
                EntityId nextId = provenance.AllocateUniqueItemEntity();
                ItemState nextState = new(nextId, ItemCatalog.UniqueDefinitionOf(intoItem));
                if (!edit.AddUnique(container, nextState)) return false;
                if (!edit.Becomes(name, container, nextId, how ?? new Cause(Became.MadeInto, provenance.PlayerActor))) return false;
                if (!edit.Publish()) return false;
                if (priorMark != Mark.None) marks.Set(nextId, priorMark);
                if (ReferenceEquals(container, wornContainer))
                {
                    EquipmentSlot eqSlot = (EquipmentSlot)wornIdx;
                    wornUniqueEntities[eqSlot] = nextId;
                    Wear(eqSlot, intoItem);
                    SyncWornMarkFromContainer(eqSlot);
                }
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the player currently carries the followed item <paramref name="name"/> in their pack, worn gear, or sled.</summary>
    internal bool CarriesFollowed(string name, bool includeSled = true)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        Container[] containersToCheck = includeSled ? [pack, wornContainer, sled] : [pack, wornContainer];
        foreach (Container container in containersToCheck)
        {
            if (!store.TryGetInventory(container.Owner, out _)) continue;
            InventoryView view = store.View(container.Owner);
            foreach (InventoryStack stack in view.Stacks)
                if (string.Equals(Histories.NameOf(new StackPlace(container.Owner, stack.Id)), name, StringComparison.Ordinal))
                    return true;
            foreach (UniqueInventoryItem u in view.UniqueItems)
                if (string.Equals(Histories.NameOf(u.Entity), name, StringComparison.Ordinal))
                    return true;
        }
        return false;
    }

    /// <summary>Consumes/removes a followed item from pack, worn gear, or sled with an explicit <see cref="Cause"/> (e.g. delivered, returned, discarded).</summary>
    internal bool ConsumeFollowedItem(string name, Cause cause, bool includeSled = true)
    {
        if (Histories.Of(name) is not { IsOver: false }) return false;
        Container[] containersToCheck = includeSled ? [pack, wornContainer, sled] : [pack, wornContainer];
        foreach (Container container in containersToCheck)
        {
            if (!store.TryGetInventory(container.Owner, out _)) continue;
            InventoryView view = store.View(container.Owner);
            foreach (InventoryStack stack in view.Stacks)
            {
                if (!string.Equals(Histories.NameOf(new StackPlace(container.Owner, stack.Id)), name, StringComparison.Ordinal))
                    continue;
                using ContainerEdit edit = containers.Edit(cause);
                if (!edit.UseStack(container, stack.Id, 1UL) || !edit.Publish()) return false;
                if (ReferenceEquals(container, wornContainer))
                {
                    int wornIdx = WornSlotOf(stack.Id);
                    if (wornIdx >= 0 && EquipmentSlots.IsValid((EquipmentSlot)wornIdx))
                    {
                        Wear((EquipmentSlot)wornIdx, null);
                        SetWornMark((EquipmentSlot)wornIdx, Mark.None);
                    }
                }
                return true;
            }
            foreach (UniqueInventoryItem u in view.UniqueItems)
            {
                if (!string.Equals(Histories.NameOf(u.Entity), name, StringComparison.Ordinal))
                    continue;
                int wornIdx = ReferenceEquals(container, wornContainer) ? WornSlotOf(u.Entity) : -1;
                using ContainerEdit edit = containers.Edit(cause);
                if (!edit.UseUnique(container, u.Entity) || !edit.Publish()) return false;
                if (ReferenceEquals(container, wornContainer) && wornIdx >= 0 && EquipmentSlots.IsValid((EquipmentSlot)wornIdx))
                {
                    EquipmentSlot eqSlot = (EquipmentSlot)wornIdx;
                    wornUniqueEntities.Remove(eqSlot);
                    Wear(eqSlot, null);
                    SetWornMark(eqSlot, Mark.None);
                }
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Replaces the pack's slot layout using <see cref="ItemContainers.Retire"/> + <see cref="ItemContainers.Restore"/>
    /// (never <see cref="ContainerEdit.Empty"/>) so followed item histories and ownership marks remain intact (#13247).
    /// </summary>
    internal void ReplacePackLayout(
        IReadOnlyList<SlotContents> layout,
        IReadOnlyDictionary<int, Mark>? slotMarks = null,
        IReadOnlyDictionary<int, string>? slotNames = null)
    {
        // Preserve any unique items currently in the pack across slot rearrangement.
        List<(ItemState State, Mark Mark, string? Name)> uniques = [];
        if (store.TryGetInventory(pack.Owner, out _))
        {
            foreach (UniqueInventoryItem u in store.View(pack.Owner).UniqueItems)
            {
                if (store.TryGetItem(u.Entity, out ItemState? st) && st is not null)
                    uniques.Add((st, marks.Of(u.Entity), Histories.NameOf(u.Entity)));
            }
        }

        List<InventoryStack> stacks =
        [
            .. layout
                .Where(s => s.Count > 0)
                .Select(s => new InventoryStack(InventorySlots.Stack(s.Slot), s.Item.DefinitionId, (ulong)s.Count)),
        ];

        ReplaceContainer(pack, new ContainerContents(stacks, [.. uniques.Select(u => u.State)]), PackLimits);

        for (int s = 0; s < InventorySlots.Count; s++)
        {
            StackPlace place = new(pack.Owner, InventorySlots.Stack(s));
            Mark nextMark = slotMarks is not null && slotMarks.TryGetValue(s, out Mark foundMark) ? foundMark : Mark.None;
            marks.Set(place, nextMark);
            if (slotNames is not null && slotNames.TryGetValue(s, out string? foundName) && !string.IsNullOrEmpty(foundName))
                Histories.Set(place, foundName);
        }

        foreach ((ItemState state, Mark mark, string? name) in uniques)
        {
            if (mark != Mark.None) marks.Set(state.Entity, mark);
            if (name is not null) Histories.Set(state.Entity, name);
        }
    }

    /// <summary>
    /// Resets the pack to the expedition's starting tools and leaves the traveller armed with the Frontier Blade
    /// using <see cref="ItemContainers.Retire"/> (never emptying, #13247). The sled keeps its goods.
    /// </summary>
    internal void StartOver()
    {
        List<InventoryStack> startingPack =
        [
            .. StartingPackTools.Select(t => new InventoryStack(InventorySlots.Stack(t.Slot), t.Item.DefinitionId, (ulong)t.Count)),
        ];
        ReplaceContainer(pack, new ContainerContents(startingPack, []), PackLimits);

        for (int s = 0; s < InventorySlots.Count; s++)
            marks.Set(new StackPlace(pack.Owner, InventorySlots.Stack(s)), Mark.None);

        ReplaceContainer(wornContainer, new ContainerContents([new InventoryStack(WornStack(EquipmentSlot.MainHand), ItemCatalog.Blade.DefinitionId, 1UL)], []), []);
        wornUniqueEntities.Clear();
        worn.Clear();
        ClearWornMarks();
        Wear(EquipmentSlot.MainHand, ItemCatalog.Blade);
    }

    /// <summary>Whether pack, worn gear, or sled goods changed since the last atomic save (distinct from passive hunger drift).</summary>
    internal bool GoodsUnsaved => saved.Goods != store.Revision || saved.Worn != WornRevision;

    /// <summary>Whether followed item histories or bindings need to be saved under <see cref="SaveManifest.ItemHistories"/>.</summary>
    internal bool HistoriesUnsaved =>
        (Histories.All.Count > 0 || hadSavedHistories) && ComputeHistoriesFingerprint() != savedHistoriesFingerprint;

    /// <summary>Whether anything changed (goods, worn gear, or survival tracks) since the last atomic save.</summary>
    internal bool Unsaved => saved != (store.Revision, WornRevision, SavedSurvival.From(survival));

    /// <summary>
    /// Saves pack, worn gear, sled goods, and survival tracks as one atomic record.
    /// Persists <see cref="SaveManifest.ItemHistories"/> only when named items are followed (or previously saved),
    /// keeping zero extra write overhead when nothing is followed (<c>docs/quests-in-code.md</c>, #13247).
    /// </summary>
    internal bool Save()
    {
        SavedSurvival snapshot = SavedSurvival.From(survival);
        if (!slot.Save(new CarriedItems(Held(), Equipped(), SledGoods, survival))) return false;
        saved = (store.Revision, WornRevision, snapshot);
        if (HistoriesUnsaved)
            return SaveHistoriesNow();
        return true;
    }

    /// <summary>Writes <see cref="SaveManifest.ItemHistories"/> with current <see cref="Histories.Read"/> and live followed bindings.</summary>
    internal bool SaveHistoriesNow()
    {
        IReadOnlyList<History> all = Histories.Read();
        List<SavedFollowedBinding> bindings = provenance.CaptureBindings(pack, sled, wornContainer, WornSlotOf);
        if (!historiesSlot.Save(new ItemHistoriesSnapshot(all, bindings)))
            return false;
        hadSavedHistories = all.Count > 0 || bindings.Count > 0;
        savedHistoriesFingerprint = ComputeHistoriesFingerprint();
        return true;
    }

    /// <summary>Writes <see cref="SaveManifest.ItemHistories"/> only when histories or followed bindings changed.</summary>
    internal bool SaveHistoriesIfUnsaved() => !HistoriesUnsaved || SaveHistoriesNow();

    /// <summary>Writes the shared record only if goods, worn gear, survival tracks, or histories changed since the last write.</summary>
    internal bool SaveIfUnsaved()
    {
        bool ok = !Unsaved || Save();
        ok &= SaveHistoriesIfUnsaved();
        return ok;
    }

    /// <summary>What is worn, in canonical slot order.</summary>
    internal IReadOnlyList<EquippedItem> Equipped() => [.. EquipmentSlots.All.Where(worn.ContainsKey).Select(where => new EquippedItem(where, worn[where]))];

    internal string SaveReadout => $"restore={slot.RestoreOutcome} saves={slot.Saves} failure={slot.LastFailure ?? "none"}";

    internal string SledReadout => $"load={SledLoad}/{ItemCatalog.SledLimit} cargo=[{(SledGoods.Count == 0 ? "empty"
        : string.Join(", ", SledGoods.Select(goods => $"{goods.Count} {goods.Item.Name.ToLowerInvariant()}")))}]";

    private void ReplaceContainer(Container container, ContainerContents contents, IEnumerable<InventoryCapacityLimit> limits)
    {
        if (store.TryGetInventory(container.Owner, out _))
            containers.Retire(container);
        containers.Restore(container, contents, limits);
    }

    private ulong ComputeHistoriesFingerprint()
    {
        if (Histories.All.Count == 0) return 0UL;
        const ulong OffsetBasis = 14695981039346656037UL;
        const ulong Prime = 1099511628211UL;
        ulong hash = OffsetBasis;

        static ulong Mix(ulong h, ulong value) => (h ^ value) * Prime;
        static ulong MixString(ulong h, string? text)
        {
            if (string.IsNullOrEmpty(text)) return Mix(h, 0UL);
            for (int i = 0; i < text.Length; i++) h = Mix(h, text[i]);
            return Mix(h, (ulong)text.Length);
        }

        foreach (History h in Histories.All.OrderBy(one => one.Name, StringComparer.Ordinal))
        {
            hash = MixString(hash, h.Name);
            hash = Mix(hash, (ulong)h.Ever);
            hash = Mix(hash, (ulong)h.Lines.Count);
            hash = Mix(hash, h.IsAwaited ? 1UL : 0UL);
            Happened last = h.Last;
            hash = MixString(hash, last.What);
            hash = Mix(hash, BitConverter.DoubleToUInt64Bits(last.At));
            hash = Mix(hash, last.IsEnd ? 1UL : 0UL);
            hash = MixString(hash, last.In?.Thing);
            hash = Mix(hash, last.In?.Person?.Value ?? 0UL);
        }

        foreach (SavedFollowedBinding b in provenance.CaptureBindings(pack, sled, wornContainer, WornSlotOf)
            .OrderBy(one => one.Name, StringComparer.Ordinal))
        {
            hash = MixString(hash, b.Name);
            hash = Mix(hash, (ulong)b.Location);
            hash = MixString(hash, b.ContainerId);
            hash = Mix(hash, (ulong)b.SlotIndex);
            hash = Mix(hash, (ulong)b.ItemCode);
            hash = Mix(hash, b.IsUnique ? 1UL : 0UL);
        }

        return hash;
    }

    /// <summary>Says why an edit was refused, in the words the Engine's own refusals use for the same thing.</summary>
    private static string Why(ContainerStop stop) => stop switch
    {
        ContainerStop.Limit => MechanicsRefusal.Capacity.ToString(),
        ContainerStop.Slots => InventorySlots.NoFreeSlot,
        _ => stop.ToString(),
    };

    private int Move(Container from, Container to, CatalogItem item, int count, Cause cause)
    {
        if (count <= 0) return 0;
        using ContainerEdit edit = containers.Edit(cause);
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
