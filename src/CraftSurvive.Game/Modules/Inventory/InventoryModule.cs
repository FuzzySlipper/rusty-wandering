using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine.Mechanics;
using RustyWorlds.Containers;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>
/// What the player does with what they carry (<see cref="Holdings"/>), one stack to a slot
/// (<see cref="InventorySlots"/>: the hotbar and the pack). It takes in what creatures drop and what
/// a place's cache holds on a first reach, moves stacks between slots as the player drags them and
/// goods to and from the sled, crafts by recipe, and uses items: food through survival, bandages
/// through the player's vitals, torches when a light is placed. Every change is one edit, all of it
/// or none. It publishes the slots and recipes to the UI and decides when they are saved.
/// </summary>
internal sealed class InventoryModule : IProductModule
{
    /// <summary>A changed inventory is saved within a second.</summary>
    internal const long SaveDelaySteps = 60;

    /// <summary>Player-facing refusal when a discard targets a slot whose item changed since the prompt opened (#12779).</summary>
    internal const string DiscardSlotChangedRefusal = "That slot changed — nothing was discarded.";

    /// <summary>Player-facing refusal when a move targets a slot whose item changed since the drag or action began (#12779).</summary>
    internal const string MoveSlotChangedRefusal = "That slot changed — nothing was moved.";

    private readonly Holdings holdings;
    private readonly PlayerController player;
    private readonly DiscoveryModule discovery;
    private readonly SurvivalModule survival;
    private readonly ProductUiPublisher ui;
    private readonly Cues cues;
    private readonly ulong seed;
    private long changedAtStep = long.MinValue;
    private long crafted;
    private long refused;
    private long leftBehind;
    private const int MaximumPassiveOutcomes = 8;
    private long caches;
    private string last = "none";
    private long passiveOutcomeId;
    private readonly List<UiOutcomeEntry> passiveOutcomes = [];
    private IReadOnlyList<UiOutcomeEntry> passiveSnapshot = [];
    private long passiveSnapshotId;
    private string? dropRulesSource;
    private ulong dropRulesEquipmentRevision = ulong.MaxValue;
    private ulong dropRulesLoad = ulong.MaxValue;
    private IReadOnlyList<SlotDropRule>? dropRulesSnapshot;
    private string? equipmentSnapshotSlotsSource;
    private ulong equipmentSnapshotRevision = ulong.MaxValue;
    private ulong equipmentSnapshotLoad = ulong.MaxValue;
    private IReadOnlyList<EquippedSlotUiFact>? equipmentSnapshot;
    private EquipmentSummaryUiFact? equipmentSummarySnapshot;
    private InventoryUiFacts? published;

    /// <summary>The hotbar slot the player has selected, whose item the use action uses.</summary>
    private int selected;

    /// <summary>Raised whenever equipped gear changes (including start/restore/restart) so Combat, Armour, and Survival stay in sync (#11804).</summary>
    internal event Action<EquipmentTotals>? EquipmentChanged;

    /// <summary>
    /// Hotbar slots currently bound to non-item requests (formulas, actions, techniques, named shortcuts),
    /// kept free by arriving pickups, crafts, loot, sled transfers, and auto-unequips unless no other slot is free (#12729).
    /// </summary>
    internal Func<IReadOnlySet<int>?>? ReservedHotbarSlots { get; set; }

    /// <summary>Raised whenever pack/hotbar slot contents change so the shared hotbar stays in lockstep (#12729).</summary>
    internal event Action? SlotsChanged;

    /// <summary>Underlying holdings store shared with <see cref="Actions.WanderingPackUses"/> (#12730).</summary>
    internal Holdings Holdings => holdings;

    /// <summary>Optional pack-use handler routing <see cref="Use"/> through <see cref="RustyWorlds.Handling.PackUses"/> (#12730).</summary>
    internal Func<string, int, (bool Handled, bool Refused, string Outcome)>? PackUseHandler { get; set; }

    /// <summary>When <see langword="true"/>, <see cref="ExpeditionAutosave"/> schedules periodic and teardown saves instead of standalone timers.</summary>
    internal bool AutosaveManaged { get; set; }

    /// <summary>Notified when pack, worn gear, sled goods, or survival tracks have unsaved changes under <see cref="AutosaveManaged"/>.</summary>
    internal Action? OnProvisionsChanged { get; set; }

    /// <summary>Lays dropped or overflow items into a real ground bag through <c>WorldThingsModule</c> (#13108).</summary>
    internal Func<CatalogItem, int, bool>? OnDropToWorld { get; set; }

    /// <summary>Moves dropped items directly from a pack slot into a ground bag in one edit so followed provenance stays intact (#13247).</summary>
    internal Func<int, CatalogItem, int, bool>? OnDropSlotToWorld { get; set; }

    /// <summary>Handles a first-visit POI supply cache through <c>WorldThingsModule</c> so overflow stays in the cache (#13108).</summary>
    internal Func<PoiSite, IReadOnlyList<ItemCount>, string?>? OnPoiCacheDiscovered { get; set; }

    /// <summary>Raised whenever inventory contents or provenance change (used by <c>QuestsModule</c> to tell <see cref="RustyWorlds.Questing.Quests"/>, #13247).</summary>
    internal event Action? OnInventoryMutated;

    /// <summary>Refreshes published inventory facts and raises <see cref="SlotsChanged"/> after an external container edit (e.g. <see cref="RustyWorlds.Handling.PackUses"/>, #12730).</summary>
    internal void NotifyExternalChange(string? outcome = null)
    {
        if (!string.IsNullOrWhiteSpace(outcome))
            last = outcome;
        Publish();
    }

    internal InventoryModule(Holdings holdings, ulong seed, PlayerController player,
        DiscoveryModule discovery, SurvivalModule survival, ProductUiPublisher ui, Cues cues)
    {
        this.holdings = holdings ?? throw new ArgumentNullException(nameof(holdings));
        this.cues = cues ?? throw new ArgumentNullException(nameof(cues));
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        this.survival = survival ?? throw new ArgumentNullException(nameof(survival));
        this.ui = ui ?? throw new ArgumentNullException(nameof(ui));
        this.seed = seed;
    }

    /// <summary>Aggregate combat and weather bonuses from all currently worn gear (#11804).</summary>
    internal EquipmentTotals Totals => EquipmentTotals.From(holdings.Worn.Values);

    /// <summary>Currently occupied equipment slots in canonical order (#11804).</summary>
    internal IReadOnlyList<EquippedItem> Equipped() => holdings.Equipped();

    public void Start()
    {
        holdings.Start();
        EquipmentChanged?.Invoke(Totals);
        Publish();
    }

    private World.Deferral discoveryDeferral;

    public void Update(ProductStep step)
    {
        bool dropped = false;
        while (player.Progress.TryTakeDrop(out LootDrop drop))
        {
            dropped = true;
            if (ItemCatalog.TryFind(drop.ItemId, out CatalogItem item))
            {
                if (OnDropToWorld is not null)
                {
                    TakeWhatFitsOrDrop(item, drop.Quantity);
                }
                else
                {
                    Take([new ItemCount(item, drop.Quantity)], $"picked up {drop.Quantity} {item.Id}");
                }
                cues.Raise(Cue.Pickup);
            }
        }

        // What a kill gave is kept as soon as the kill is, which the herd's count is already (#12607).
        if (dropped) SaveNow();

        // A place's cache is taken in a light update (#10907): taking it publishes the inventory; a few updates later is the same.
        while (discoveryDeferral.Runs() && discovery.TryTakeFirstVisit(out PoiSite site))
        {
            ItemCount[] cache = SupplyCache.For(seed, site);
            caches++;
            if (OnPoiCacheDiscovered is not null)
            {
                string? outcome = OnPoiCacheDiscovered(site, cache);
                if (!string.IsNullOrEmpty(outcome))
                {
                    last = outcome;
                    RecordPassiveOutcome(outcome, "ok");
                }
            }
            else
            {
                Take(cache, $"found a cache at the {site.Kind}: {Describe(cache)}");
            }
            cues.Raise(Cue.Discovery);
        }

        if (AutosaveManaged)
        {
            if (holdings.GoodsUnsaved)
                OnProvisionsChanged?.Invoke();
        }
        else if (holdings.Unsaved)
        {
            if (changedAtStep == long.MinValue)
            {
                changedAtStep = step.Step;
            }
            else if (step.Step - changedAtStep >= SaveDelaySteps)
            {
                Save();
            }
        }

        Publish();
    }

    /// <summary>A fresh session carries nothing and starts armed with the Frontier Blade. The sled keeps its goods.</summary>
    public void Restart()
    {
        holdings.StartOver();
        crafted = refused = leftBehind = caches = 0;
        selected = 0;
        last = "none";
        passiveOutcomeId = 0;
        passiveOutcomes.Clear();
        passiveSnapshot = [];
        passiveSnapshotId = 0;
        Save();
        EquipmentChanged?.Invoke(Totals);
        Publish();
    }

    public void Dispose()
    {
        if (!AutosaveManaged) SaveNow();
    }

    /// <summary>Saves what the expedition owns together with its survival tracks if any of it changed (#12510).</summary>
    internal bool SaveNow()
    {
        if (!holdings.Unsaved) return true;
        return Save();
    }

    /// <summary>How many requests the inventory has refused, so a caller can tell a refusal from its answer.</summary>
    internal long Refused => refused;

    /// <summary>How many of an item the player carries, across every slot.</summary>
    internal int Count(CatalogItem item) => Held().Where(contents => contents.Item == item).Sum(contents => contents.Count);

    /// <summary>The selected hotbar slot.</summary>
    internal int Selected => selected;

    /// <summary>What the selected hotbar slot holds, or null when it is empty.</summary>
    internal SlotContents? SelectedContents => Held().FirstOrDefault(contents => contents.Slot == selected) is { Count: > 0 } found ? found : null;

    /// <summary>
    /// Selects a hotbar slot: the one picked (when one is), then some steps along the hotbar,
    /// wrapping at either end, as the wheel or the bumpers step it.
    /// </summary>
    internal void Select(int pick, int steps)
    {
        int now = InventorySlots.IsHotbar(pick) ? pick : selected;
        now = ((now + steps) % InventorySlots.HotbarSlots + InventorySlots.HotbarSlots) % InventorySlots.HotbarSlots;
        if (now != selected)
        {
            selected = now;
            Publish();
        }
    }

    /// <summary>What each occupied slot holds, in slot order.</summary>
    internal IReadOnlyList<SlotContents> Held() => holdings.Held();

    /// <summary>
    /// Moves a stack, or <paramref name="count"/> of it (zero for all), from one slot to another, as
    /// the player drags it: into an empty slot, onto the same kind, or swapping with another kind.
    /// When <paramref name="expectedItemId"/> is given, refuses without touching either slot if
    /// <paramref name="from"/> is now empty or holds a different item (#12779).
    /// </summary>
    internal string Move(int from, int to, int count, string? expectedItemId = null)
    {
        if (!InventorySlots.IsSlot(from) || !InventorySlots.IsSlot(to))
        {
            return Refuse($"move refused: there is no slot {(InventorySlots.IsSlot(from) ? to : from)}");
        }

        IReadOnlyList<SlotContents> held = Held();
        if (!string.IsNullOrEmpty(expectedItemId))
        {
            SlotContents? source = held.FirstOrDefault(contents => contents.Slot == from) is { Count: > 0 } found ? found : null;
            if (source is not SlotContents moving || !string.Equals(moving.Item.Id, expectedItemId, StringComparison.Ordinal))
            {
                return Refuse(MoveSlotChangedRefusal);
            }
        }

        SlotPlan plan = InventorySlots.PlanMove(held, from, to, count);
        if (plan.Refusal is string why)
        {
            return Refuse($"move refused: {why}");
        }

        // Preserve ownership marks and followed item names across pack slot moves (#13113, #13247).
        StackPlace fromPlace = new(holdings.Pack.Owner, InventorySlots.Stack(from));
        StackPlace toPlace = new(holdings.Pack.Owner, InventorySlots.Stack(to));
        Mark fromMark = holdings.Marks.Of(fromPlace);
        Mark toMark = holdings.Marks.Of(toPlace);
        string? fromName = holdings.FollowedNameOfSlot(from);
        string? toName = holdings.FollowedNameOfSlot(to);
        SlotContents? targetBefore = held.FirstOrDefault(contents => contents.Slot == to) is { Count: > 0 } occTo ? occTo : null;
        bool mergingSameKind = targetBefore is SlotContents existingTo && plan.Taken.Count == 1 && existingTo.Item == plan.Taken[0].Item;
        if (mergingSameKind && !Equals(fromMark, toMark))
        {
            return Refuse("move refused: goods with different owners cannot be stacked together");
        }

        if (mergingSameKind && (fromName is not null || toName is not null))
        {
            return Refuse("move refused: named items cannot be stacked together");
        }

        // Route pack rearrangements through ContainerEdit.Rearrange so followed item names and ownership marks travel intact (#13247).
        int movedQty = plan.Taken[0].Count;
        string? failed = holdings.Change(edit =>
        {
            ContainerMove rearranged = edit.Rearrange(
                holdings.Pack,
                InventorySlots.Stack(from),
                InventorySlots.Stack(to),
                (ulong)movedQty,
                swaps: true,
                joins: true);
            return rearranged.Moved == (ulong)movedQty ? null : rearranged.Stop.ToString();
        });
        if (failed is not null)
        {
            return Refuse($"move refused: {failed}");
        }

        last = $"moved {plan.Given[0].Count} {plan.Given[0].Item.Id} to slot {plan.Given[0].Slot}";
        Publish();
        return last;
    }

    /// <summary>
    /// Crafts one recipe as one inventory edit: every input is consumed and the output granted, or
    /// nothing changes and the refusal says why.
    /// </summary>
    internal string Craft(string recipeId)
    {
        if (!Recipes.TryFind(recipeId, out Recipe recipe))
        {
            return Refuse($"craft refused: \"{recipeId}\" is not a recipe");
        }

        foreach (ItemCount input in recipe.Inputs)
        {
            if (Count(input.Item) < input.Count)
            {
                return Refuse($"craft {recipe.Id} refused: needs {input.Count} {input.Item.Id}, carrying {Count(input.Item)}");
            }
        }

        string? failed = holdings.Change(edit =>
        {
            foreach (ItemCount input in recipe.Inputs)
            {
                holdings.Use(edit, input.Item, input.Count);
            }

            if (!InventorySlots.HaveSpace(holdings.Held(edit), recipe.Output))
            {
                return $"no slot for the {recipe.Output.Item.Id}";
            }

            holdings.Add(edit, recipe.Output.Item, recipe.Output.Count, ReservedHotbarSlots?.Invoke());
            return null;
        }, new Cause("crafted", holdings.Provenance.PlayerActor, recipe.Id));
        if (failed is not null)
        {
            return Refuse($"craft {recipe.Id} refused: {failed}");
        }

        crafted++;
        last = $"crafted {recipe.Describe()}";
        Publish();
        return last;
    }

    /// <summary>
    /// Uses one of an item: eats food or applies a bandage, from <paramref name="fromSlot"/> when it
    /// holds that kind. Routes through <see cref="RustyWorlds.Handling.PackUses"/> when wired (#12730).
    /// </summary>
    internal string Use(string itemId, int fromSlot = -1)
    {
        if (PackUseHandler is { } handler)
        {
            (bool handled, bool wasRefused, string outcome) = handler(itemId, fromSlot);
            if (handled)
            {
                if (wasRefused) return Refuse(outcome);
                last = outcome;
                Publish();
                return outcome;
            }
        }

        if (!ItemCatalog.TryFind(itemId, out CatalogItem item))
        {
            return Refuse($"use refused: \"{itemId}\" is not an item");
        }

        if (item.Use is not (ItemUse.Food or ItemUse.Healing))
        {
            return Refuse($"use refused: {item.Id} is not eaten or applied");
        }

        if (item.Use == ItemUse.Food && survival.State.Satiety >= SurvivalRules.MaximumSatiety)
        {
            return Refuse("use refused: already full");
        }

        if (item.Use == ItemUse.Healing && player.Vitals.State.Health >= player.Vitals.MaximumHealth)
        {
            return Refuse("use refused: already at full health");
        }

        Cause useCause = new(item.Use == ItemUse.Food ? "eaten" : "applied", holdings.Provenance.PlayerActor);
        if (!Spend(item, fromSlot, useCause))
        {
            return Refuse($"use refused: carrying no {item.Id}");
        }

        if (item.Use == ItemUse.Food)
        {
            survival.Eat(item.Value);
            last = $"ate a {item.Id}";
        }
        else
        {
            player.Vitals.Heal((int)item.Value);
            last = $"applied a {item.Id}";
        }

        Publish();
        return last;
    }

    /// <summary>Spends one of an item, from a slot when it is asked and holds one, or returns false when none is carried.</summary>
    internal bool Spend(CatalogItem item, int fromSlot = -1, Cause? cause = null)
    {
        bool fromThere = Held().Any(contents => contents.Slot == fromSlot && contents.Item == item);
        string? failed = holdings.Change(edit =>
        {
            if (fromThere) holdings.Take(edit, new SlotChange(fromSlot, item, 1));
            else holdings.Use(edit, item, 1);
            return null;
        }, cause ?? new Cause(Became.UsedUp, holdings.Provenance.PlayerActor));
        if (failed is not null)
        {
            return false;
        }

        if (fromThere && !Held().Any(s => s.Slot == fromSlot && s.Count > 0))
            holdings.Marks.Set(new StackPlace(holdings.Pack.Owner, InventorySlots.Stack(fromSlot)), Mark.None);

        Publish();
        return true;
    }

    /// <summary>
    /// Permanently discards <paramref name="count"/> (or the whole stack when 0) from <paramref name="slot"/> (#11784).
    /// When <paramref name="expectedItemId"/> is given, refuses without touching the slot if it is now empty or holds
    /// a different item (#12779).
    /// </summary>
    internal string Drop(int slot, int count = 0, string? expectedItemId = null)
    {
        if (!InventorySlots.IsSlot(slot))
        {
            return Refuse($"discard refused: there is no slot {slot}");
        }

        bool checksItem = !string.IsNullOrEmpty(expectedItemId);
        SlotContents? found = Held().FirstOrDefault(contents => contents.Slot == slot) is { Count: > 0 } occupied ? occupied : null;
        if (found is not SlotContents dropping)
        {
            return Refuse(checksItem ? DiscardSlotChangedRefusal : $"discard refused: slot {slot} is empty");
        }

        if (checksItem && !string.Equals(dropping.Item.Id, expectedItemId, StringComparison.Ordinal))
        {
            return Refuse(DiscardSlotChangedRefusal);
        }

        StackPlace dropPlace = new(holdings.Pack.Owner, InventorySlots.Stack(slot));
        Mark dropMark = holdings.Marks.Of(dropPlace);
        if (dropMark != Mark.None)
        {
            // Ground bags do not persist per-stack ownership marks; refuse marked drops before mutating the pack (#13113 R13113-4).
            return Refuse("drop refused: you cannot drop goods that aren't yours");
        }

        int amount = count <= 0 ? dropping.Count : Math.Min(count, dropping.Count);
        if (OnDropSlotToWorld is not null && OnDropSlotToWorld(slot, dropping.Item, amount))
        {
            last = $"dropped {amount} {dropping.Item.Id}";
            Publish();
            return last;
        }

        if (holdings.Change(edit =>
            {
                holdings.Take(edit, new SlotChange(slot, dropping.Item, amount));
                return null;
            }, new Cause(OnDropToWorld is not null ? Became.PutDown : "discarded", holdings.Provenance.PlayerActor)) is string failed)
        {
            return Refuse($"discard refused: {failed}");
        }

        if (OnDropToWorld is not null && OnDropToWorld(dropping.Item, amount))
        {
            last = $"dropped {amount} {dropping.Item.Id}";
        }
        else
        {
            last = $"discarded {amount} {dropping.Item.Id}";
        }
        Publish();
        return last;
    }

    private void TakeWhatFitsOrDrop(CatalogItem item, int quantity)
    {
        if (quantity <= 0) return;
        int taken = 0;
        holdings.Change(edit =>
        {
            ContainerAddition added = holdings.Add(edit, item, quantity, whenFull: WhenFull.MoveWhatFits);
            taken = (int)added.Added;
            return null;
        });
        int overflow = quantity - taken;
        if (overflow > 0)
            OnDropToWorld?.Invoke(item, overflow);

        string summary = overflow == 0
            ? $"picked up {taken} {item.Id}"
            : taken > 0
                ? $"picked up {taken} {item.Id}; {overflow} left in ground bag"
                : $"pack full: {overflow} {item.Id} left in ground bag";
        last = summary;
        RecordPassiveOutcome(summary, overflow > 0 ? "warn" : "ok");
    }

    /// <summary>Publishes updated pack contents after an external <see cref="Holdings"/> transfer (e.g. world cache/bag take, #13108).</summary>
    internal void RefreshAfterExternalTransfer()
    {
        Publish();
    }

    /// <summary>
    /// Sorts pack slots from <paramref name="fromSlot"/> onward (defaulting to <see cref="InventorySlots.HotbarSlots"/>
    /// so hotbar slots 0..8 are left alone, #13110): merges partial stacks up to <see cref="CatalogItem.MaxStack"/>
    /// and orders by category then catalogue code in one atomic inventory edit.
    /// </summary>
    internal string SortPack(int fromSlot = InventorySlots.HotbarSlots)
    {
        int start = Math.Clamp(fromSlot, 0, InventorySlots.Count);
        IReadOnlyList<SlotContents> held = Held();
        List<SlotContents> sorted = [];
        Dictionary<int, Mark> preservedMarks = [];
        Dictionary<int, string> preservedNames = [];
        List<(SlotContents Contents, Mark Mark, string? Name)> unmergedTail = [];
        Dictionary<CatalogItem, int> totals = [];

        foreach (SlotContents slot in held)
        {
            if (slot.Count <= 0) continue;
            StackPlace place = new(holdings.Pack.Owner, InventorySlots.Stack(slot.Slot));
            Mark mark = holdings.Marks.Of(place);
            string? followedName = holdings.Histories.NameOf(place);
            if (slot.Slot < start)
            {
                sorted.Add(slot);
                if (mark != Mark.None) preservedMarks[slot.Slot] = mark;
                if (followedName is not null) preservedNames[slot.Slot] = followedName;
                continue;
            }

            if (mark != Mark.None || followedName is not null)
            {
                // Keep marked/unowned and named followed stacks separate so sorting never merges them (#13113, #13247).
                unmergedTail.Add((slot, mark, followedName));
                continue;
            }

            totals[slot.Item] = totals.TryGetValue(slot.Item, out int existing) ? existing + slot.Count : slot.Count;
        }

        List<SlotContents> tail = [];
        int cursor = start;
        foreach (KeyValuePair<CatalogItem, int> entry in totals.OrderBy(kv => SortCategoryOrder(kv.Key.Use)).ThenBy(kv => kv.Key.Code))
        {
            int left = entry.Value;
            int max = (int)entry.Key.MaxStack;
            while (left > 0 && cursor < InventorySlots.Count)
            {
                int amount = Math.Min(left, max);
                tail.Add(new SlotContents(cursor++, entry.Key, amount));
                left -= amount;
            }
        }

        foreach ((SlotContents item, Mark mark, string? name) in unmergedTail
            .OrderBy(m => SortCategoryOrder(m.Contents.Item.Use))
            .ThenBy(m => m.Contents.Item.Code)
            .ThenBy(m => m.Name ?? string.Empty, StringComparer.Ordinal))
        {
            if (cursor >= InventorySlots.Count) break;
            tail.Add(new SlotContents(cursor, item.Item, item.Count));
            if (mark != Mark.None) preservedMarks[cursor] = mark;
            if (name is not null) preservedNames[cursor] = name;
            cursor++;
        }

        sorted.AddRange(tail);
        if (CommitPackLayout(sorted, "sorted pack", preservedMarks, preservedNames) is string failed)
            return Refuse($"sort refused: {failed}");
        return last;
    }

    /// <summary>
    /// Atomically commits a full 36-slot pack arrangement (e.g. from <see cref="WanderingPackScreen"/> same-side
    /// arrange, hotbar swap, or sort, #13110). Verifies total item counts match <see cref="Holdings.Held"/> before
    /// touching the container, uses <see cref="ItemContainers.Retire"/> rather than emptying (#13247), and
    /// re-applies any <paramref name="slotMarks"/> and <paramref name="slotNames"/> (#13113, #13247).
    /// </summary>
    internal string? CommitPackLayout(
        IReadOnlyList<SlotContents> layout,
        string outcome,
        IReadOnlyDictionary<int, Mark>? slotMarks = null,
        IReadOnlyDictionary<int, string>? slotNames = null)
    {
        Dictionary<CatalogItem, int> expected = [];
        foreach (SlotContents slot in Held())
        {
            if (slot.Count <= 0) continue;
            expected[slot.Item] = expected.TryGetValue(slot.Item, out int c) ? c + slot.Count : slot.Count;
        }

        Dictionary<CatalogItem, int> incoming = [];
        HashSet<int> seenSlots = [];
        foreach (SlotContents slot in layout)
        {
            if (slot.Count <= 0) continue;
            if (!InventorySlots.IsSlot(slot.Slot) || !seenSlots.Add(slot.Slot) || (ulong)slot.Count > slot.Item.MaxStack)
                return "invalid pack slot layout";
            incoming[slot.Item] = incoming.TryGetValue(slot.Item, out int c) ? c + slot.Count : slot.Count;
        }

        if (expected.Count != incoming.Count || expected.Any(kv => !incoming.TryGetValue(kv.Key, out int got) || got != kv.Value))
            return "pack contents changed";

        holdings.ReplacePackLayout(layout, slotMarks, slotNames);
        last = outcome;
        Publish();
        return null;
    }

    /// <summary>
    /// Moves up to <paramref name="count"/> from a specific pack slot onto the sled (#13110), saving atomically.
    /// When <paramref name="followedSelection"/> is supplied, verifies the source slot matches the selected named or unnamed lot (#13247 R13247-2).
    /// </summary>
    internal string TransferSlotToSled(int fromSlot, CatalogItem item, int count, out int moved, FollowedSelection? followedSelection = null)
    {
        moved = 0;
        if (!InventorySlots.IsSlot(fromSlot) || count <= 0)
            return "Choose something to stow.";

        SlotContents? source = Held().FirstOrDefault(c => c.Slot == fromSlot && c.Item == item) is { Count: > 0 } found ? found : null;
        if (source is not SlotContents existing)
            return "It isn't there any more.";

        FollowedSelection effective = followedSelection ?? FollowedSelection.Any;
        if (!effective.IsAny && !effective.Matches(holdings.FollowedNameOfSlot(fromSlot)))
            return "It isn't there any more.";

        int room = Math.Max(0, ItemCatalog.SledLimit - holdings.SledLoad);
        int wanted = Math.Min(count, existing.Count);
        int amount = Math.Min(wanted, room);
        if (amount <= 0)
            return "The sled is full.";

        string? failed = holdings.Change(edit =>
        {
            ContainerMove move = edit.MoveStack(
                holdings.Pack,
                holdings.Sled,
                InventorySlots.Stack(fromSlot),
                (ulong)amount,
                WhenFull.RefuseAll);
            return move.Moved == (ulong)amount ? null : "The sled is full.";
        }, new Cause(Became.PutIn, holdings.Provenance.PlayerActor));
        if (failed is not null)
            return "The sled is full.";

        moved = amount;
        last = $"stowed {moved} {item.Id}";
        Publish();
        SaveNow();
        string name = item.Name.ToLowerInvariant();
        return moved < wanted
            ? $"Stowed {moved} of {wanted} {name} on the sled; the sled is full."
            : $"Stowed {moved} {name} on the sled.";
    }

    /// <summary>
    /// Moves up to <paramref name="count"/> from the sled into <paramref name="targetSlot"/> (or auto-fills when -1, #13110),
    /// preserving ownership marks, refusing mixed-owner merges (#13113 R13113-2), and respecting explicit named/unnamed lot selection (#13247 R13247-2).
    /// </summary>
    internal string TransferFromSledToSlot(
        CatalogItem item,
        int count,
        int targetSlot,
        out int moved,
        Mark? preferredMark = null,
        string? preferredFollowedName = null,
        FollowedSelection? followedSelection = null)
    {
        moved = 0;
        if (count <= 0)
            return "Choose something to take.";

        FollowedSelection effective = FollowedSelection.Resolve(followedSelection, preferredFollowedName);
        Cause takeCause = new(Became.Taken, holdings.Provenance.PlayerActor);
        InventoryView sledView = holdings.Store.View(holdings.Sled.Owner);

        if (effective.FollowedName is string exactName)
        {
            InventoryStack? followedStack = null;
            foreach (InventoryStack candidate in sledView.Stacks)
            {
                if (candidate.Definition == item.DefinitionId && candidate.Quantity > 0
                    && string.Equals(holdings.Histories.NameOf(new StackPlace(holdings.Sled.Owner, candidate.Id)), exactName, StringComparison.Ordinal))
                {
                    followedStack = candidate;
                    break;
                }
            }

            UniqueInventoryItem? followedUnique = null;
            if (followedStack is null)
            {
                foreach (UniqueInventoryItem candidate in sledView.UniqueItems)
                {
                    if (ItemCatalog.Of(candidate.Definition) == item
                        && string.Equals(holdings.Histories.NameOf(candidate.Entity), exactName, StringComparison.Ordinal))
                    {
                        followedUnique = candidate;
                        break;
                    }
                }
            }

            if (followedStack is null && followedUnique is null)
                return "It isn't there any more.";

            if (holdings.PackLoad + item.CarryCost > ItemCatalog.CarryLimit)
                return "The pack is full.";

            if (followedStack is InventoryStack { Quantity: > 0 } exact)
            {
                if (InventorySlots.IsSlot(targetSlot))
                {
                    SlotContents? existingAtTarget = Held().FirstOrDefault(c => c.Slot == targetSlot) is { Count: > 0 } occ ? occ : null;
                    if (existingAtTarget is not null)
                        return existingAtTarget.Value.Item == item ? "Named items cannot be stacked together." : "Something else lies there.";
                }

                Container dest = InventorySlots.IsSlot(targetSlot) ? holdings.Pack : holdings.PackFor(ReservedHotbarSlots?.Invoke());
                InventoryStackId? onto = InventorySlots.IsSlot(targetSlot) ? InventorySlots.Stack(targetSlot) : null;
                string? exactFailed = holdings.Change(edit =>
                {
                    ContainerMove move = edit.MoveStack(holdings.Sled, dest, exact.Id, 1UL, WhenFull.RefuseAll, onto: onto);
                    return move.Moved == 1UL ? null : "The pack is full.";
                }, takeCause);
                if (exactFailed is not null) return exactFailed;
            }
            else if (followedUnique is UniqueInventoryItem exactUnique)
            {
                Container dest = InventorySlots.IsSlot(targetSlot) ? holdings.Pack : holdings.PackFor(ReservedHotbarSlots?.Invoke());
                string? exactFailed = holdings.Change(edit =>
                {
                    ContainerMove move = edit.MoveUnique(holdings.Sled, dest, exactUnique.Entity, WhenFull.RefuseAll);
                    return move.Moved == 1UL ? null : "The pack is full.";
                }, takeCause);
                if (exactFailed is not null) return exactFailed;
            }

            moved = 1;
            last = $"took 1 {item.Id}";
            Publish();
            SaveNow();
            return $"Took {exactName} from the sled.";
        }

        List<(InventoryStack Stack, Mark Mark, string? FollowedName)> sledStacks =
        [
            .. sledView.Stacks
                .Where(s => s.Definition == item.DefinitionId && s.Quantity > 0)
                .Select(s =>
                {
                    StackPlace place = new(holdings.Sled.Owner, s.Id);
                    return (s, holdings.Marks.Of(place), holdings.Histories.NameOf(place));
                })
                .Where(entry => effective.Matches(entry.Item3)),
        ];

        int available = effective.IsUnnamedOnly
            ? sledStacks.Sum(s => (int)s.Stack.Quantity)
            : holdings.OnSled(item);
        int wanted = Math.Min(count, available);
        if (wanted <= 0)
            return "It isn't there any more.";

        ulong carryRoom = holdings.PackLoad >= ItemCatalog.CarryLimit ? 0UL : (ItemCatalog.CarryLimit - holdings.PackLoad) / Math.Max(1UL, item.CarryCost);
        int byWeight = (int)Math.Min((ulong)wanted, carryRoom);
        if (byWeight <= 0)
            return "The pack is full.";

        if (InventorySlots.IsSlot(targetSlot))
        {
            SlotContents? existing = Held().FirstOrDefault(c => c.Slot == targetSlot) is { Count: > 0 } found ? found : null;
            int slotRoom = existing is null
                ? (int)item.MaxStack
                : existing.Value.Item == item ? Math.Max(0, (int)item.MaxStack - existing.Value.Count) : 0;
            if (slotRoom <= 0)
                return existing is not null && existing.Value.Item != item ? "Something else lies there." : "That stack is full.";

            List<(InventoryStack Stack, Mark Mark, string? FollowedName)> slotCandidates = existing is not null
                ? [.. sledStacks.Where(s => s.FollowedName is null)]
                : sledStacks;

            Mark chosenMark;
            if (existing is not null)
            {
                if (holdings.IsFollowedSlot(targetSlot))
                    return "Named items cannot be stacked together.";
                if (slotCandidates.Count == 0)
                    return "Named items cannot be stacked together.";
                Mark targetMark = holdings.Marks.Of(new StackPlace(holdings.Pack.Owner, InventorySlots.Stack(targetSlot)));
                if (preferredMark is Mark pref && !Equals(pref, targetMark))
                    return "Goods with different owners cannot be stacked together.";
                if (!slotCandidates.Any(s => Equals(s.Mark, targetMark)))
                    return "Goods with different owners cannot be stacked together.";
                chosenMark = targetMark;
            }
            else if (preferredMark is Mark pref && slotCandidates.Any(s => Equals(s.Mark, pref)))
            {
                chosenMark = pref;
            }
            else if (preferredMark is Mark && effective.IsUnnamedOnly)
            {
                return "It isn't there any more.";
            }
            else if (slotCandidates.Count > 0)
            {
                chosenMark = slotCandidates[0].Mark;
            }
            else
            {
                return "It isn't there any more.";
            }

            List<InventoryStack> matching =
            [
                .. slotCandidates
                    .Where(s => Equals(s.Mark, chosenMark))
                    .OrderBy(s => s.FollowedName is not null)
                    .Select(s => s.Stack),
            ];
            int matchingTotal = matching.Sum(s => (int)s.Quantity);
            int amount = Math.Min(Math.Min(byWeight, slotRoom), matchingTotal);
            if (amount <= 0)
                return "That stack is full.";

            InventoryStackId onto = InventorySlots.Stack(targetSlot);
            string? failed = holdings.Change(edit =>
            {
                int left = amount;
                for (int i = 0; i < matching.Count && left > 0; i++)
                {
                    ulong take = (ulong)Math.Min(left, (int)matching[i].Quantity);
                    ContainerMove move = edit.MoveStack(holdings.Sled, holdings.Pack, matching[i].Id, take, WhenFull.RefuseAll, onto: onto);
                    if (move.Moved != take) return "The pack is full.";
                    left -= (int)move.Moved;
                }
                return left == 0 ? null : "The pack is full.";
            }, takeCause);
            if (failed is not null)
                return failed;

            moved = amount;
        }
        else if (effective.IsUnnamedOnly || (preferredMark is Mark prefCheck && sledStacks.Any(s => Equals(s.Mark, prefCheck))))
        {
            List<InventoryStack> matching = preferredMark is Mark pref
                ? [.. sledStacks.Where(s => Equals(s.Mark, pref)).Select(s => s.Stack)]
                : [.. sledStacks.Select(s => s.Stack)];
            if (matching.Count == 0)
                return "It isn't there any more.";

            Container dest = holdings.PackFor(ReservedHotbarSlots?.Invoke());
            int totalMoved = 0;
            holdings.Change(edit =>
            {
                int left = byWeight;
                for (int i = 0; i < matching.Count && left > 0; i++)
                {
                    ulong take = (ulong)Math.Min(left, (int)matching[i].Quantity);
                    ContainerMove move = edit.MoveStack(holdings.Sled, dest, matching[i].Id, take, WhenFull.MoveWhatFits);
                    totalMoved += (int)move.Moved;
                    left -= (int)move.Moved;
                    if (move.Moved < take) break;
                }
                return totalMoved > 0 ? null : "The pack is full.";
            }, takeCause);
            if (totalMoved <= 0)
                return "The pack is full.";
            moved = totalMoved;
        }
        else
        {
            moved = holdings.Unstow(item, wanted, ReservedHotbarSlots?.Invoke());
            if (moved <= 0)
                return "The pack is full.";
        }

        last = $"took {moved} {item.Id}";
        Publish();
        SaveNow();
        string name = item.Name.ToLowerInvariant();
        return moved < wanted
            ? $"Took {moved} of {wanted} {name} from the sled; the pack is full."
            : $"Took {moved} {name} from the sled.";
    }

    private static int SortCategoryOrder(ItemUse use) => use switch
    {
        ItemUse.Equipment => 0,
        ItemUse.Food => 1,
        ItemUse.Healing => 2,
        ItemUse.Light => 3,
        _ => 4,
    };

    /// <summary>
    /// Equips the wearable item in <paramref name="slot"/> into its matching <see cref="EquipmentSlot"/> (#11804).
    /// When <paramref name="targetSlot"/> is provided (e.g. drag-to-socket), validates that the item fits that socket.
    /// Swaps any previously equipped item cleanly back into the pack as one atomic inventory edit.
    /// </summary>
    internal string Equip(int slot, EquipmentSlot? targetSlot = null)
    {
        if (!InventorySlots.IsSlot(slot))
        {
            return Refuse($"equip refused: there is no slot {slot}");
        }

        IReadOnlyList<SlotContents> held = Held();
        SlotContents? found = held.FirstOrDefault(contents => contents.Slot == slot) is { Count: > 0 } occupied ? occupied : null;
        if (found is not SlotContents candidate)
        {
            return Refuse($"equip refused: slot {slot} is empty");
        }

        if (candidate.Item.Gear is not GearProfile gear)
        {
            return Refuse($"equip refused: {candidate.Item.Name.ToLowerInvariant()} cannot be equipped");
        }

        if (targetSlot is EquipmentSlot expected && expected != gear.Slot)
        {
            return Refuse($"equip refused: {candidate.Item.Name} fits {EquipmentSlots.Label(gear.Slot)}, not {EquipmentSlots.Label(expected)}");
        }

        // Gear moves atomically between Pack and WornContainer so followed provenance and marks travel intact (#13113, #13247).
        holdings.Worn.TryGetValue(gear.Slot, out CatalogItem? previous);
        if (holdings.EquipFromPackSlot(slot, gear.Slot, candidate.Item, previous) is string failed)
        {
            return Refuse($"equip refused: {failed}");
        }

        last = previous is not null
            ? $"equipped {candidate.Item.Name} (stowed {previous.Name})"
            : $"equipped {candidate.Item.Name}";
        EquipmentChanged?.Invoke(Totals);
        Publish();
        return last;
    }

    /// <summary>Unequips the worn item in <paramref name="equipSlot"/> back into the pack (#11804).</summary>
    internal string Unequip(EquipmentSlot equipSlot, int targetSlot = -1) =>
        Unequip(equipSlot, targetSlot, out _, avoidSlots: null);

    /// <summary>
    /// Unequips the worn item in <paramref name="equipSlot"/> back into the pack (#11804), returning the
    /// destination slot in <paramref name="placedSlot"/> (-1 on refusal). Automatic placement prefers empty
    /// slots outside <paramref name="avoidSlots"/> (e.g. formula/action-bound hotbar slots, R11804-4).
    /// </summary>
    internal string Unequip(EquipmentSlot equipSlot, int targetSlot, out int placedSlot, IReadOnlySet<int>? avoidSlots = null)
    {
        placedSlot = -1;
        if (!EquipmentSlots.IsValid(equipSlot))
        {
            return Refuse("unequip refused: unknown equipment slot");
        }

        if (!holdings.Worn.TryGetValue(equipSlot, out CatalogItem? worn))
        {
            return Refuse($"unequip refused: nothing is equipped in {EquipmentSlots.Label(equipSlot)}");
        }

        IReadOnlyList<SlotContents> held = Held();
        if (targetSlot >= 0)
        {
            if (!InventorySlots.IsSlot(targetSlot))
            {
                return Refuse($"unequip refused: there is no slot {targetSlot}");
            }

            SlotContents? existing = held.FirstOrDefault(contents => contents.Slot == targetSlot) is { Count: > 0 } occupied ? occupied : null;
            if (existing is SlotContents swapping)
            {
                if (swapping.Item.Gear?.Slot == equipSlot && swapping.Count == 1)
                {
                    if (holdings.EquipFromPackSlot(targetSlot, equipSlot, swapping.Item, worn) is string swapFailed)
                    {
                        return Refuse($"unequip refused: {swapFailed}");
                    }

                    placedSlot = targetSlot;
                    last = $"equipped {swapping.Item.Name} (stowed {worn.Name})";
                    EquipmentChanged?.Invoke(Totals);
                    Publish();
                    return last;
                }

                return Refuse($"unequip refused: slot {targetSlot} is occupied");
            }

            if (holdings.UnequipToPackSlot(equipSlot, worn, targetSlot, avoidSlots, out placedSlot) is string directFailed)
            {
                return Refuse($"unequip refused: {directFailed}");
            }
        }
        else
        {
            if (!InventorySlots.HaveSpace(held, new ItemCount(worn, 1)))
            {
                return Refuse($"unequip refused: no free pack slot for {worn.Name}");
            }

            IReadOnlySet<int>? keepFree = avoidSlots ?? ReservedHotbarSlots?.Invoke();
            if (holdings.UnequipToPackSlot(equipSlot, worn, -1, keepFree, out placedSlot) is string failed)
            {
                return Refuse($"unequip refused: {failed}");
            }
        }

        last = $"unequipped {worn.Name}";
        EquipmentChanged?.Invoke(Totals);
        Publish();
        return last;
    }

    /// <summary>
    /// Takes in as many new items as fit the carry limit and the free slots, up to a count, as one
    /// edit; returns how many came in (a town's resupply).
    /// </summary>
    internal int Receive(CatalogItem item, int count)
    {
        int fits = 0;
        IReadOnlySet<int>? keepFree = ReservedHotbarSlots?.Invoke();
        if (count <= 0 || holdings.Change(edit =>
            {
                fits = (int)holdings.Add(edit, item, count, keepFree, whenFull: WhenFull.MoveWhatFits).Added;
                return fits == 0 ? InventorySlots.NoFreeSlot : null;
            }) is not null)
        {
            return 0;
        }

        last = $"took {fits} {item.Id}";
        Publish();
        return fits;
    }

    /// <summary>
    /// Stows items from the pack on the sled, or takes them back, as many as fit, and saves (#9473; optional count, #11784).
    /// Returns what to tell the player. Whether they stand near enough to the sled is the caller's to check.
    /// </summary>
    internal string SledTransfer(string op, string itemId, int? requestedCount)
    {
        if (!ItemCatalog.TryFind(itemId, out CatalogItem item)) throw new FormatException("Choose something to move.");
        if (requestedCount is <= 0) throw new FormatException("Transfer count must be at least 1.");
        bool stow = op switch { "stow" => true, "take" => false, _ => throw new FormatException("Stow or take.") };
        int there = stow ? Count(item) : holdings.OnSled(item);
        int wanted = Math.Min(requestedCount ?? there, there);
        int moved = stow ? holdings.Stow(item, wanted) : holdings.Unstow(item, wanted, ReservedHotbarSlots?.Invoke());
        if (moved > 0)
        {
            if (!stow) last = $"took {moved} {item.Id}";
            Publish();
        }

        SaveNow();
        string name = item.Name.ToLowerInvariant();
        return (stow, moved) switch
        {
            (true, 0) => "The sled is full.",
            (true, _) when moved < wanted => $"Stowed {moved} of {wanted} {name} on the sled; the sled is full.",
            (true, _) => $"Stowed {moved} {name} on the sled.",
            (false, 0) => "The pack is full.",
            (false, _) when moved < wanted => $"Took {moved} of {wanted} {name} from the sled; the pack is full.",
            (false, _) => $"Took {moved} {name} from the sled.",
        };
    }

    /// <summary>Gives the player items, for a live check of crafting and use.</summary>
    internal string Grant(string itemId, int count)
    {
        if (!ItemCatalog.TryFind(itemId, out CatalogItem item) || count <= 0)
        {
            return Refuse($"grant refused: {count} \"{itemId}\"");
        }

        Take([new ItemCount(item, count)], $"granted {count} {item.Id}");
        return Readout();
    }

    internal string Readout() =>
        $"inventory carrying=[{Carried()}] equipped=[{EquippedSummary()}] carry={holdings.PackLoad}/{ItemCatalog.CarryLimit} crafted={crafted} refused={refused} leftBehind={leftBehind} caches={caches} last={last} {holdings.SaveReadout}";

    /// <summary>Takes items in as one edit; when they do not all fit, they are left behind together and counted.</summary>
    private void Take(IReadOnlyList<ItemCount> items, string outcome)
    {
        IReadOnlySet<int>? keepFree = ReservedHotbarSlots?.Invoke();
        string? failed = !InventorySlots.HaveSpace(Held(), items) ? InventorySlots.NoFreeSlot : holdings.Change(edit =>
        {
            foreach (ItemCount taken in items) holdings.Add(edit, taken.Item, taken.Count, keepFree);
            return null;
        });
        if (failed is null)
        {
            last = outcome;
            RecordPassiveOutcome(outcome, "ok");
            Publish();
            return;
        }

        leftBehind += items.Sum(carried => carried.Count);
        last = $"{outcome} - left behind: {failed}";
        RecordPassiveOutcome(last, "warn");
    }

    private void RecordPassiveOutcome(string text, string tone)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        passiveOutcomes.Add(new UiOutcomeEntry(++passiveOutcomeId, text, tone));
        while (passiveOutcomes.Count > MaximumPassiveOutcomes) passiveOutcomes.RemoveAt(0);
    }

    /// <summary>
    /// Carries out a plan as one edit: everything taken out first, so a swap never holds both stacks
    /// at once, then everything put in. Returns why the Engine refused it, or null when it is done.
    /// </summary>
    private string? Apply(IReadOnlyList<SlotChange> taken, IReadOnlyList<SlotChange> given) => holdings.Change(edit =>
    {
        foreach (SlotChange change in taken) holdings.Take(edit, change);
        foreach (SlotChange change in given) holdings.Give(edit, change);
        return null;
    });

    private string Refuse(string outcome)
    {
        refused++;
        last = outcome;
        Publish();
        return outcome;
    }

    private bool Save()
    {
        if (!holdings.Save()) return false;
        changedAtStep = long.MinValue;
        return true;
    }

    private string Carried() => string.Join(", ", ItemCatalog.All.Where(item => Count(item) > 0).Select(item => $"{item.Id} {Count(item)}"));

    private string EquippedSummary() => string.Join(", ", Equipped().Select(entry => $"{EquipmentSlots.Id(entry.Slot)}={entry.Item.Id}"));

    private bool Craftable(Recipe recipe) => recipe.Inputs.All(input => Count(input.Item) >= input.Count);

    /// <summary>What an item is for, as the UI names it.</summary>
    private static string UseName(ItemUse use) => use switch
    {
        ItemUse.Food => "food",
        ItemUse.Healing => "healing",
        ItemUse.Light => "light",
        ItemUse.Equipment => "equipment",
        _ => "material",
    };

    private static string Describe(IEnumerable<ItemCount> items) => string.Join(", ", items.Select(item => $"{item.Count} {item.Item.Id}"));

    private IReadOnlyList<SlotDropRule> BuildSlotDropRules(IReadOnlyList<SlotContents> held, ulong currentLoad)
    {
        List<SlotDropRule> rules = new(held.Count);
        foreach (SlotContents source in held)
        {
            if (source.Count <= 0) continue;
            List<int> move = [];
            List<int> split = [];
            int half = source.Count > 1 ? (source.Count + 1) / 2 : 0;
            for (int to = 0; to < InventorySlots.Count; to++)
            {
                if (InventorySlots.PlanMove(held, source.Slot, to, 0).Refusal is null) move.Add(to);
                if (half > 0 && InventorySlots.PlanMove(held, source.Slot, to, half).Refusal is null) split.Add(to);
            }

            string equipSlot = source.Item.Gear is GearProfile gear
                && InventorySlots.CanEquip(holdings.Worn, currentLoad, source)
                ? EquipmentSlots.Id(gear.Slot)
                : string.Empty;
            rules.Add(new SlotDropRule(source.Slot, move, split, equipSlot));
        }

        return rules;
    }

    private void RefreshEquipmentSnapshots(IReadOnlyList<SlotContents> held, string slotsText, ulong currentLoad)
    {
        if (equipmentSnapshotRevision == holdings.WornRevision
            && equipmentSnapshotLoad == currentLoad
            && string.Equals(equipmentSnapshotSlotsSource, slotsText, StringComparison.Ordinal)
            && equipmentSnapshot is not null
            && equipmentSummarySnapshot is not null)
        {
            return;
        }

        List<EquippedSlotUiFact> slots = new(EquipmentSlots.Count);
        foreach (EquipmentSlot eq in EquipmentSlots.All)
        {
            string slotId = EquipmentSlots.Id(eq);
            string label = EquipmentSlots.Label(eq);
            if (holdings.Worn.TryGetValue(eq, out CatalogItem? item) && item.Gear is GearProfile gear)
            {
                IReadOnlyList<int> unequipTargets = InventorySlots.PlanUnequipTargets(held, currentLoad, eq, item);
                slots.Add(new EquippedSlotUiFact(
                    slotId,
                    label,
                    Equipped: true,
                    ItemId: item.Id,
                    ItemName: item.Name,
                    Armour: gear.Armour,
                    GuardBonus: gear.GuardBonus,
                    Warmth: gear.Warmth,
                    Waterproof: gear.Waterproof,
                    WeaponId: gear.WeaponId,
                    Summary: gear.Summary,
                    UnequipTargets: unequipTargets));
            }
            else
            {
                slots.Add(new EquippedSlotUiFact(slotId, label, Equipped: false, UnequipTargets: []));
            }
        }

        EquipmentTotals totals = Totals;
        string weaponName = holdings.Worn.TryGetValue(EquipmentSlot.MainHand, out CatalogItem? main) ? main.Name : "Unarmed";
        equipmentSnapshot = slots;
        equipmentSummarySnapshot = new EquipmentSummaryUiFact(totals.Armour, totals.GuardBonus, totals.Warmth, totals.Waterproof, weaponName);
        equipmentSnapshotRevision = holdings.WornRevision;
        equipmentSnapshotLoad = currentLoad;
        equipmentSnapshotSlotsSource = slotsText;
    }

    /// <summary>Publishes what is carried, what is worn, what can be made, and what can be used, when any of it changed.</summary>
    private void Publish()
    {
        if (passiveSnapshotId != passiveOutcomeId)
        {
            passiveSnapshot = [.. passiveOutcomes];
            passiveSnapshotId = passiveOutcomeId;
        }

        IReadOnlyList<SlotContents> held = Held();
        ulong currentLoad = holdings.PackLoad;
        string slotsText = string.Join(";", held.Select(contents =>
            $"{contents.Slot}|{contents.Item.Id}|{holdings.FollowedNameOfSlot(contents.Slot) ?? contents.Item.Name}|{contents.Count}|{UseName(contents.Item.Use)}"));
        bool slotsChanged = !string.Equals(dropRulesSource, slotsText, StringComparison.Ordinal);

        RefreshEquipmentSnapshots(held, slotsText, currentLoad);

        if (slotsChanged
            || dropRulesEquipmentRevision != holdings.WornRevision
            || dropRulesLoad != currentLoad)
        {
            dropRulesSource = slotsText;
            dropRulesEquipmentRevision = holdings.WornRevision;
            dropRulesLoad = currentLoad;
            dropRulesSnapshot = BuildSlotDropRules(held, currentLoad);
            if (slotsChanged)
            {
                SlotsChanged?.Invoke();
                OnInventoryMutated?.Invoke();
            }
        }

        InventoryUiFacts facts = new(
            Carried(),
            slotsText,
            string.Join(";", Recipes.All.Select(recipe =>
                $"{recipe.Id}|{recipe.Output.Item.Name}|{recipe.Output.Count}|{string.Join("+", recipe.Inputs.Select(input => $"{input.Item.Name}*{input.Count}"))}|{(Craftable(recipe) ? 1 : 0)}")),
            currentLoad,
            ItemCatalog.CarryLimit,
            Count(ItemCatalog.Torch),
            last)
        {
            HotbarSlots = InventorySlots.HotbarSlots,
            PackSlots = InventorySlots.PackSlots,
            Selected = selected,
            PassiveOutcomeId = passiveOutcomeId,
            PassiveOutcomes = passiveSnapshot,
            SlotDropRules = dropRulesSnapshot,
            Equipment = equipmentSnapshot,
            EquipmentSummary = equipmentSummarySnapshot,
        };
        if (published != facts)
        {
            published = facts;
            ui.PublishInventory(facts);
        }
    }
}
