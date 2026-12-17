using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Feedback;
using CraftSurvive.Game.Modules.Player;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Survival;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>
/// The one owner of what the player carries, held in the Engine's <see cref="InventoryStore"/> as
/// one stack per occupied slot (<see cref="InventorySlots"/>: the hotbar and the pack). It takes in
/// what creatures drop and what a place's cache holds on a first reach, moves stacks between slots
/// as the player drags them, crafts by recipe, and uses items: food through survival, bandages
/// through the player's vitals, torches when a light is placed. Every change is one inventory edit,
/// all of it or none. It publishes the slots and recipes to the UI and saves them.
/// </summary>
internal sealed class InventoryModule : IProductModule
{
    /// <summary>A changed inventory is saved within a second.</summary>
    internal const long SaveDelaySteps = 60;

    private readonly PlayerController player;
    private readonly DiscoveryModule discovery;
    private readonly SurvivalModule survival;
    private readonly ProductUiPublisher ui;
    private readonly Cues cues;
    private readonly ulong seed;
    private readonly ProductSaveSlot<CarriedItems> slot;
    private readonly EntityId owner = new(ProductIds.PlayerEntity);
    private readonly Dictionary<EquipmentSlot, CatalogItem> equipped = [];
    private InventoryStore store = new();
    private ulong savedRevision;
    private ulong equipmentRevision;
    private ulong savedEquipmentRevision;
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

    internal InventoryModule(IEngineContext engine, ProductStore saves, SaveIdentity identity, PlayerController player,
        DiscoveryModule discovery, SurvivalModule survival, ProductUiPublisher ui, Cues cues)
    {
        ArgumentNullException.ThrowIfNull(engine);
        this.cues = cues ?? throw new ArgumentNullException(nameof(cues));
        this.player = player ?? throw new ArgumentNullException(nameof(player));
        this.discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        this.survival = survival ?? throw new ArgumentNullException(nameof(survival));
        this.ui = ui ?? throw new ArgumentNullException(nameof(ui));
        seed = identity.Seed;
        slot = new ProductSaveSlot<CarriedItems>(engine, saves, SaveManifest.PlayerInventory, new InventoryCodec(identity));
    }

    /// <summary>Aggregate combat and weather bonuses from all currently worn gear (#11804).</summary>
    internal EquipmentTotals Totals => EquipmentTotals.From(equipped.Values);

    /// <summary>Currently occupied equipment slots in canonical order (#11804).</summary>
    internal IReadOnlyList<EquippedItem> Equipped() =>
        [.. EquipmentSlots.All.Where(equipped.ContainsKey).Select(s => new EquippedItem(s, equipped[s]))];

    public void Start()
    {
        Register();
        equipped.Clear();
        var restored = slot.Restore();
        if (restored is { Outcome: SaveRestoreOutcome.Restored, State: CarriedItems saved })
        {
            foreach (SlotContents contents in saved.Slots)
            {
                store.Grant(owner, contents.Item.Definition, InventorySlots.Stack(contents.Slot), (ulong)contents.Count);
            }

            if (saved.HasEquipment)
            {
                foreach (EquippedItem entry in saved.Worn)
                {
                    equipped[entry.Slot] = entry.Item;
                }
            }
            else
            {
                // Legacy schema 1/2 saves predate wearable equipment; arm with the starter Frontier Blade.
                equipped[EquipmentSlot.MainHand] = ItemCatalog.Blade;
            }
        }
        else if (restored.Outcome == SaveRestoreOutcome.Absent)
        {
            // A fresh expedition starts armed with the starter Frontier Blade (matching CombatModule's default).
            equipped[EquipmentSlot.MainHand] = ItemCatalog.Blade;
        }

        savedRevision = store.Revision;
        equipmentRevision++;
        savedEquipmentRevision = equipmentRevision;
        EquipmentChanged?.Invoke(Totals);
        Publish();
    }

    private World.Deferral discoveryDeferral;

    public void Update(ProductStep step)
    {
        while (player.Progress.TryTakeDrop(out LootDrop drop))
        {
            if (ItemCatalog.TryFind(drop.ItemId, out CatalogItem item))
            {
                Take([new ItemCount(item, drop.Quantity)], $"picked up {drop.Quantity} {item.Id}");
                cues.Raise(Cue.Pickup);
            }
        }

        // A place's cache is taken in a light update (#10907): taking it publishes the inventory; a few updates later is the same.
        while (discoveryDeferral.Runs() && discovery.TryTakeFirstVisit(out PoiSite site))
        {
            ItemCount[] cache = SupplyCache.For(seed, site);
            caches++;
            Take(cache, $"found a cache at the {site.Kind}: {Describe(cache)}");
            cues.Raise(Cue.Discovery);
        }

        if (store.Revision != savedRevision || equipmentRevision != savedEquipmentRevision)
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

    /// <summary>A fresh session carries nothing and starts armed with the Frontier Blade.</summary>
    public void Restart()
    {
        store = new InventoryStore();
        Register();
        equipped.Clear();
        equipped[EquipmentSlot.MainHand] = ItemCatalog.Blade;
        equipmentRevision++;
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

    public void Dispose() => SaveNow();

    /// <summary>Saves the carried items and equipped gear at once if either changed (map travel / shutdown).</summary>
    internal void SaveNow()
    {
        if (store.Revision != savedRevision || equipmentRevision != savedEquipmentRevision)
        {
            Save();
        }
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
    internal IReadOnlyList<SlotContents> Held() => [.. store.View(owner).Stacks
        .Select(stack => new SlotContents(InventorySlots.SlotOf(stack.Id), ItemCatalog.All.First(item => item.DefinitionId.Equals(stack.Definition)), (int)stack.Quantity))
        .OrderBy(contents => contents.Slot)];

    /// <summary>
    /// Moves a stack, or <paramref name="count"/> of it (zero for all), from one slot to another, as
    /// the player drags it: into an empty slot, onto the same kind, or swapping with another kind.
    /// </summary>
    internal string Move(int from, int to, int count)
    {
        SlotPlan plan = InventorySlots.PlanMove(Held(), from, to, count);
        if (plan.Refusal is string why)
        {
            return Refuse($"move refused: {why}");
        }

        if (Apply(plan.Taken, plan.Given) is string failed)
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

        List<SlotChange> taken = [];
        foreach (ItemCount input in recipe.Inputs)
        {
            taken.AddRange(InventorySlots.PlanSpend(After(Held(), taken), input.Item, input.Count)!);
        }

        if (InventorySlots.PlanTake(After(Held(), taken), [recipe.Output]) is not IReadOnlyList<SlotChange> given)
        {
            return Refuse($"craft {recipe.Id} refused: no slot for the {recipe.Output.Item.Id}");
        }

        if (Apply(taken, given) is string failed)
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
    /// holds that kind. Materials and torches are not used this way.
    /// </summary>
    internal string Use(string itemId, int fromSlot = -1)
    {
        if (!ItemCatalog.TryFind(itemId, out CatalogItem item))
        {
            return Refuse($"use refused: \"{itemId}\" is not an item");
        }

        if (item.Use is not (ItemUse.Food or ItemUse.Healing))
        {
            return Refuse($"use refused: {item.Id} is not eaten or applied");
        }

        if (item.Use == ItemUse.Healing && player.Vitals.State.Health >= player.Vitals.MaximumHealth)
        {
            return Refuse("use refused: already at full health");
        }

        if (!Spend(item, fromSlot))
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
    internal bool Spend(CatalogItem item, int fromSlot = -1)
    {
        if (InventorySlots.PlanSpend(Held(), item, 1, fromSlot) is not IReadOnlyList<SlotChange> taken || Apply(taken, []) is not null)
        {
            return false;
        }

        Publish();
        return true;
    }

    /// <summary>Permanently discards <paramref name="count"/> (or the whole stack when 0) from <paramref name="slot"/> (#11784).</summary>
    internal string Drop(int slot, int count = 0)
    {
        if (!InventorySlots.IsSlot(slot))
        {
            return Refuse($"discard refused: there is no slot {slot}");
        }

        SlotContents? found = Held().FirstOrDefault(contents => contents.Slot == slot) is { Count: > 0 } occupied ? occupied : null;
        if (found is not SlotContents dropping)
        {
            return Refuse($"discard refused: slot {slot} is empty");
        }

        int amount = count <= 0 ? dropping.Count : Math.Min(count, dropping.Count);
        if (Apply([new SlotChange(slot, dropping.Item, amount)], []) is string failed)
        {
            return Refuse($"discard refused: {failed}");
        }

        last = $"discarded {amount} {dropping.Item.Id}";
        Publish();
        return last;
    }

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

        SlotChange[] taken = [new SlotChange(slot, candidate.Item, 1)];
        IReadOnlyList<SlotChange> given = [];
        equipped.TryGetValue(gear.Slot, out CatalogItem? previous);
        if (previous is not null)
        {
            if (candidate.Count == 1)
            {
                given = [new SlotChange(slot, previous, 1)];
            }
            else if (InventorySlots.PlanTake(After(held, taken), [new ItemCount(previous, 1)]) is IReadOnlyList<SlotChange> planned)
            {
                given = planned;
            }
            else
            {
                return Refuse($"equip refused: no free pack slot to stow {previous.Name}");
            }
        }

        if (Apply(taken, given) is string failed)
        {
            return Refuse($"equip refused: {failed}");
        }

        equipped[gear.Slot] = candidate.Item;
        equipmentRevision++;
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

        if (!equipped.TryGetValue(equipSlot, out CatalogItem? worn))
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
                    if (Apply([new SlotChange(targetSlot, swapping.Item, 1)], [new SlotChange(targetSlot, worn, 1)]) is string swapFailed)
                    {
                        return Refuse($"unequip refused: {swapFailed}");
                    }

                    placedSlot = targetSlot;
                    equipped[equipSlot] = swapping.Item;
                    equipmentRevision++;
                    last = $"equipped {swapping.Item.Name} (stowed {worn.Name})";
                    EquipmentChanged?.Invoke(Totals);
                    Publish();
                    return last;
                }

                return Refuse($"unequip refused: slot {targetSlot} is occupied");
            }

            if (Apply([], [new SlotChange(targetSlot, worn, 1)]) is string directFailed)
            {
                return Refuse($"unequip refused: {directFailed}");
            }

            placedSlot = targetSlot;
        }
        else
        {
            if (InventorySlots.PlanTake(held, [new ItemCount(worn, 1)], avoidSlots) is not IReadOnlyList<SlotChange> given)
            {
                return Refuse($"unequip refused: no free pack slot for {worn.Name}");
            }

            if (Apply([], given) is string failed)
            {
                return Refuse($"unequip refused: {failed}");
            }

            placedSlot = given[0].Slot;
        }

        equipped.Remove(equipSlot);
        equipmentRevision++;
        last = $"unequipped {worn.Name}";
        EquipmentChanged?.Invoke(Totals);
        Publish();
        return last;
    }

    /// <summary>
    /// Takes in as many of an item as fit the carry limit and the free slots, up to a count, as one
    /// edit; returns how many came in (taking from the sled, #9473).
    /// </summary>
    internal int Receive(CatalogItem item, int count)
    {
        ulong room = ItemCatalog.CarryLimit - Math.Min(ItemCatalog.CarryLimit, Load());
        ulong maxByCarry = item.CarryCost > 0UL ? room / item.CarryCost : (ulong)Math.Max(0, count);
        for (int fits = (int)Math.Min((ulong)Math.Max(0, count), maxByCarry); fits > 0; fits--)
        {
            if (InventorySlots.PlanTake(Held(), [new ItemCount(item, fits)]) is not IReadOnlyList<SlotChange> given || Apply([], given) is not null) continue;
            last = $"took {fits} {item.Id}";
            Publish();
            return fits;
        }
        return 0;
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
        $"inventory carrying=[{Carried()}] equipped=[{EquippedSummary()}] carry={Load()}/{ItemCatalog.CarryLimit} crafted={crafted} refused={refused} leftBehind={leftBehind} caches={caches} last={last} restore={slot.RestoreOutcome} saves={slot.Saves} failure={slot.LastFailure ?? "none"}";

    private void Register() =>
        store.RegisterInventory(new InventoryState(owner, [new InventoryCapacityLimit(ItemCatalog.Carry, ItemCatalog.CarryLimit)]));

    /// <summary>Takes items in as one edit; when they do not all fit, they are left behind together and counted.</summary>
    private void Take(IReadOnlyList<ItemCount> items, string outcome)
    {
        string? failed = InventorySlots.PlanTake(Held(), items) is IReadOnlyList<SlotChange> given ? Apply([], given) : "no free slot";
        if (failed is null)
        {
            last = outcome;
            RecordPassiveOutcome(outcome, "ok");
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
    private string? Apply(IReadOnlyList<SlotChange> taken, IReadOnlyList<SlotChange> given)
    {
        try
        {
            using InventoryEdit edit = store.Prepare();
            foreach (SlotChange change in taken)
            {
                edit.Consume(owner, InventorySlots.Stack(change.Slot), (ulong)change.Count);
            }

            foreach (SlotChange change in given)
            {
                edit.Grant(owner, change.Item.Definition, InventorySlots.Stack(change.Slot), (ulong)change.Count);
            }

            edit.Publish();
            return null;
        }
        catch (MechanicsException exception)
        {
            return exception.Reason.ToString();
        }
    }

    /// <summary>What the slots would hold after some counts are taken out of them.</summary>
    private static IReadOnlyList<SlotContents> After(IReadOnlyList<SlotContents> held, IReadOnlyList<SlotChange> taken) =>
        [.. held.Select(contents => contents with { Count = contents.Count - taken.Where(change => change.Slot == contents.Slot).Sum(change => change.Count) })
            .Where(contents => contents.Count > 0)];

    private string Refuse(string outcome)
    {
        refused++;
        last = outcome;
        Publish();
        return outcome;
    }

    private void Save()
    {
        // Persist pack and equipment in one atomic schema-3 envelope; only clear dirty revisions on confirmed write (#11804 R11804-2).
        if (slot.Save(new CarriedItems(Held(), Equipped(), HasEquipment: true)))
        {
            savedRevision = store.Revision;
            savedEquipmentRevision = equipmentRevision;
            changedAtStep = long.MinValue;
        }
    }

    private ulong Load()
    {
        foreach (CapacityUsage usage in store.View(owner).Capacity)
        {
            if (usage.Metric.Equals(ItemCatalog.Carry))
            {
                return usage.Used;
            }
        }

        return 0UL;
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
                && InventorySlots.CanEquip(held, equipped, currentLoad, source)
                ? EquipmentSlots.Id(gear.Slot)
                : string.Empty;
            rules.Add(new SlotDropRule(source.Slot, move, split, equipSlot));
        }

        return rules;
    }

    private void RefreshEquipmentSnapshots(IReadOnlyList<SlotContents> held, string slotsText, ulong currentLoad)
    {
        if (equipmentSnapshotRevision == equipmentRevision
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
            if (equipped.TryGetValue(eq, out CatalogItem? item) && item.Gear is GearProfile gear)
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
        string weaponName = equipped.TryGetValue(EquipmentSlot.MainHand, out CatalogItem? main) ? main.Name : "Unarmed";
        equipmentSnapshot = slots;
        equipmentSummarySnapshot = new EquipmentSummaryUiFact(totals.Armour, totals.GuardBonus, totals.Warmth, totals.Waterproof, weaponName);
        equipmentSnapshotRevision = equipmentRevision;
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
        ulong currentLoad = Load();
        string slotsText = string.Join(";", held.Select(contents => $"{contents.Slot}|{contents.Item.Id}|{contents.Item.Name}|{contents.Count}|{UseName(contents.Item.Use)}"));

        RefreshEquipmentSnapshots(held, slotsText, currentLoad);

        if (!string.Equals(dropRulesSource, slotsText, StringComparison.Ordinal)
            || dropRulesEquipmentRevision != equipmentRevision
            || dropRulesLoad != currentLoad)
        {
            dropRulesSource = slotsText;
            dropRulesEquipmentRevision = equipmentRevision;
            dropRulesLoad = currentLoad;
            dropRulesSnapshot = BuildSlotDropRules(held, currentLoad);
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
