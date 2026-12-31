using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Playing;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>
/// Single authoritative Rusty Worlds provenance bridge (<see cref="Histories"/>, <see cref="Contents"/>,
/// <see cref="Things"/>, <see cref="Ownership"/>, and <see cref="Roster"/>) shared by <see cref="Holdings"/>,
/// <c>WorldThingsModule</c>, <c>WanderingTradeModule</c>, and <c>WanderingPackUses</c> (#13247).
/// <para>
/// Because <see cref="Histories"/> binds to exactly one <see cref="Contents"/> instance for its world clock,
/// open-container net (<see cref="Histories.Look"/>), and spot lookups (<see cref="Contents.WhereIs"/>),
/// every container backed by <see cref="Holdings.Store"/> (pack, worn gear, sled, caches, chests, ground bags,
/// and town shop shelves) registers here so followed items keep unbroken provenance across deals, containers,
/// sleep, and saves without false <see cref="Became.Lost"/> alerts.
/// </para>
/// </summary>
internal sealed class HoldingsProvenance :
    IHistoryRules,
    IContentRules,
    IOwnerRules,
    IActorMaker<object, object>,
    IRosterRules,
    IDisposable
{
    internal const string OverworldPlace = "overworld";
    internal const string PlayerActorName = "player";
    internal const string SledThingId = "sled";
    internal const string WornThingId = "worn";

    private static readonly BodySize PlayerBody = new(0.35f, 1.8f);
    private static readonly Shape DefaultThingShape = new(new Extent(new(-0.5f, 0f, -0.5f), new(0.5f, 1.0f, 0.5f))) { Reach = 6f };

    private sealed class RegisteredContainer
    {
        internal required string Id { get; init; }
        internal required Container Container { get; init; }
        internal required string DisplayName { get; set; }
        internal required FollowedBindingLocation Location { get; init; }
        internal HoldsThings? Holder { get; set; }
    }

    private readonly InventoryStore inventoryStore;
    private readonly Func<ItemDefinitionId, ItemDefinition> resolveDefinition;
    private readonly ItemMarks marks;
    private readonly EntityStore entityStore = new();
    private readonly Ledger<object, object> ledger;
    private readonly Roster roster;
    private readonly ActorId playerActor;
    private readonly RustyWorlds.Handling.Things things;
    private readonly Ownership ownership;
    private readonly Histories histories;
    private readonly ItemContainers containers;
    private readonly Contents contents;
    private readonly HoldsThings playerPackHolder;

    private readonly Dictionary<string, RegisteredContainer> containersById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<SavedFollowedBinding>> pendingRestoredNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> goneThingIds = new(StringComparer.Ordinal);
    private readonly Dictionary<ActorId, string> actorNames = [];
    private readonly List<string> warnings = [];

    private IOwnerRules? externalOwnerRules;
    private Func<Spot, string?>? placeNameResolver;
    private ulong nextUniqueEntity = ProductIds.UniqueItemEntityBase;
    private double clockNow;
    private bool disposed;

    internal HoldingsProvenance(
        InventoryStore inventoryStore,
        Func<ItemDefinitionId, ItemDefinition> resolveDefinition,
        ItemMarks marks,
        Container pack,
        Container sled,
        Container worn)
    {
        this.inventoryStore = inventoryStore ?? throw new ArgumentNullException(nameof(inventoryStore));
        this.resolveDefinition = resolveDefinition ?? throw new ArgumentNullException(nameof(resolveDefinition));
        this.marks = marks ?? throw new ArgumentNullException(nameof(marks));
        ArgumentNullException.ThrowIfNull(pack);
        ArgumentNullException.ThrowIfNull(sled);
        ArgumentNullException.ThrowIfNull(worn);

        entityStore.Register(EngineComponentTypes.Transform);
        ledger = new Ledger<object, object>(this);
        roster = new Roster(entityStore, ledger, this, now: 0d);

        ActorOrigin playerOrigin = ActorOrigin.Seeded(OverworldPlace, PlayerActorName);
        roster.Belong(OverworldPlace, [new(playerOrigin, new Spot(OverworldPlace, Vector3.Zero))]);
        roster.Step(0d);
        playerActor = ledger.Know(playerOrigin);
        actorNames[playerActor] = "you";

        things = new RustyWorlds.Handling.Things(entityStore, this, warnings.Add);
        ownership = new Ownership(things, ledger, marks, this);
        histories = new Histories(this);
        containers = new ItemContainers(inventoryStore, resolveDefinition, marks: marks) { Histories = histories };
        contents = new Contents(things, ledger, roster, containers, this)
        {
            Ownership = ownership,
            JoinsWithin = 0.6f,
        };

        playerPackHolder = new HoldsThings(contents, pack, playerActor);
        if (roster.TryGet(playerActor, out Actor? playerStanding) && playerStanding is not null)
            playerStanding.Give(playerPackHolder);

        RegisterContainer(SledThingId, sled, "expedition sled", new Spot(OverworldPlace, Vector3.Zero), FollowedBindingLocation.Sled);
        RegisterContainer(WornThingId, worn, "worn gear", new Spot(OverworldPlace, Vector3.Zero), FollowedBindingLocation.WornSlot);
    }

    internal ItemContainers Containers => containers;
    internal Histories Histories => histories;
    internal Contents Contents => contents;
    internal Ownership Ownership => ownership;
    internal RustyWorlds.Handling.Things Things => things;
    internal Ledger<object, object> Ledger => ledger;
    internal Roster Roster => roster;
    internal ActorId PlayerActor => playerActor;
    internal HoldsThings PlayerPack => playerPackHolder;
    internal IReadOnlyList<string> Warnings => warnings;
    internal double ClockNow => clockNow;

    /// <summary>Optional resolver translating a world <see cref="Spot"/> into a readable frontier location name (town or landmark).</summary>
    internal Func<Spot, string?>? PlaceNameResolver { get => placeNameResolver; set => placeNameResolver = value; }

    /// <summary>Raised immediately after <see cref="EndContainer"/> permanently removes a container and ends its followed items' histories (#13247 R13247-3).</summary>
    internal event Action<string, Cause>? ContainerEnded;

    /// <summary>Binds live ownership rules (supplied by <c>WanderingTradeModule</c>) onto the shared <see cref="Ownership"/>.</summary>
    internal void BindOwnership(IOwnerRules? rules) => externalOwnerRules = rules;

    /// <summary>Creates a fresh disjoint <see cref="EntityId"/> for a unique item materialized inside <see cref="Holdings.Store"/>.</summary>
    internal EntityId AllocateUniqueItemEntity()
    {
        while (inventoryStore.TryGetItem(new EntityId(nextUniqueEntity), out _))
            nextUniqueEntity++;
        return new EntityId(nextUniqueEntity++);
    }

    /// <summary>Registers a named actor (e.g. a town keeper or Reckoner) in the provenance ledger so <see cref="Cause.By"/> carries their identity.</summary>
    internal ActorId RegisterActor(string place, string key, string displayName)
    {
        ActorOrigin origin = ActorOrigin.Seeded(place, key);
        ActorId id = ledger.Know(origin);
        actorNames[id] = displayName;
        return id;
    }

    /// <summary>Advances the provenance clock so every <see cref="Happened.At"/> timestamp matches the world clock.</summary>
    internal void StepClock(double worldSeconds)
    {
        if (!double.IsFinite(worldSeconds) || worldSeconds < clockNow) return;
        clockNow = worldSeconds;
        roster.Step(clockNow);
        contents.Step();
    }

    /// <summary>Updates the player's world position for <see cref="Happened.Where"/> provenance lines.</summary>
    internal void UpdatePlayerPosition(string place, Vector3 worldFeet, float yaw = 0f)
    {
        if (!float.IsFinite(worldFeet.X) || !float.IsFinite(worldFeet.Y) || !float.IsFinite(worldFeet.Z)) return;
        if (!string.Equals(place, OverworldPlace, StringComparison.Ordinal))
        {
            roster.Send(playerActor, Whereabouts.At(new Spot(place, worldFeet, yaw)));
            roster.Step(clockNow);
            return;
        }
        roster.Walk(playerActor, worldFeet, yaw);
        MoveContainer(WornThingId, new Spot(place, worldFeet, yaw));
    }

    /// <summary>Updates the expedition sled's world position for provenance spots.</summary>
    internal void UpdateSledPosition(Vector3 worldFeet) =>
        MoveContainer(SledThingId, new Spot(OverworldPlace, worldFeet));

    /// <summary>
    /// Registers a world or shop container with the unified provenance <see cref="Things"/> and <see cref="Contents"/>
    /// so <see cref="Histories"/> tracks items moving into, out of, or resting inside it.
    /// </summary>
    internal HoldsThings RegisterContainer(
        string id,
        Container container,
        string displayName,
        Spot spot,
        FollowedBindingLocation location,
        bool takesIn = true,
        bool isList = true,
        Owner? owner = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(container);

        // If already registered with this id, update metadata/spot cleanly.
        if (containersById.TryGetValue(id, out RegisteredContainer? existing) && ReferenceEquals(existing.Container, container) && existing.Holder is not null)
        {
            existing.DisplayName = displayName;
            things.Move(id, in spot);
            return existing.Holder;
        }

        // Preserve any pre-registered contents if the caller restored InventoryStore before calling RegisterContainer.
        // Detach Holder across Retire when an empty newly-constructed world container has pending restored followed items
        // so Histories.PutAway -> Check never flags them Became.Lost before RestoreContainerWithFollowedNames runs (#13247, #13267).
        ContainerContents? preexisting = null;
        if (inventoryStore.TryGetInventory(container.Owner, out _))
        {
            preexisting = containers.Read(container);
            Holder? priorHolder = container.Holder;
            if (pendingRestoredNames.ContainsKey(id) && preexisting.Stacks.Count == 0 && preexisting.UniqueItems.Count == 0)
                container.Holder = null;
            containers.Retire(container);
            container.Holder = priorHolder;
        }

        HoldsThings holder = new(contents)
        {
            KnownAtOnce = false,
            TakesIn = takesIn,
            IsList = isList,
        };
        RegisteredContainer entry = new()
        {
            Id = id,
            Container = container,
            DisplayName = displayName,
            Location = location,
            Holder = holder,
        };
        containersById[id] = entry;
        container.Holder = new Holder(id, null);

        // If this id was previously standing or marked Gone in Things (e.g. after a restart or rebuilt chest at same cell),
        // cleanly detach or clear any stale tombstone before adding.
        if (IsThingHere(id))
            things.Leave(id);
        if (goneThingIds.Contains(id))
            ResetGoneThingId(id);

        bool added = things.Add(id, in spot, DefaultThingShape, actor =>
        {
            actor.Give(holder);
            if (owner is Owner owned)
                actor.Give(new Belongs(ownership, owned));
        });
        if (added)
        {
            // Wake AFTER Things.Add has restored any sleeping `holds` data so Histories.Check never sees
            // an un-restored empty container before Restore() runs (#13247).
            _ = holder.Container;
        }
        else if (!inventoryStore.TryGetInventory(container.Owner, out _))
        {
            containers.Restore(container, new ContainerContents([], []));
        }

        if (preexisting is not null && (preexisting.Stacks.Count > 0 || preexisting.UniqueItems.Count > 0))
        {
            if (inventoryStore.TryGetInventory(container.Owner, out _))
                containers.Retire(container);
            containers.Restore(container, preexisting);
        }

        return holder;
    }

    /// <summary>Updates a registered container's world <see cref="Spot"/> (e.g. settled ground bag or origin rebase).</summary>
    internal void MoveContainer(string id, Spot spot)
    {
        if (containersById.ContainsKey(id) && IsThingHere(id))
            things.Move(id, in spot);
    }

    /// <summary>
    /// Puts a container away without destroying or ending the histories of items inside it
    /// (uses <see cref="ItemContainers.Retire"/> rather than emptying, #13247).
    /// </summary>
    internal void RetireContainer(string id, Container? container = null)
    {
        if (containersById.Remove(id, out RegisteredContainer? entry))
            container ??= entry.Container;

        if (IsThingHere(id))
        {
            // Leave() triggers HoldsThings.Gone() -> Contents.Retire(container) -> ItemContainers.Retire(container)
            // without ending any followed histories.
            things.Leave(id);
        }

        if (container is not null && inventoryStore.TryGetInventory(container.Owner, out _))
            containers.Retire(container);
    }

    /// <summary>
    /// Permanently removes a container from the world with an explicit <see cref="Cause"/> (broken chest,
    /// evicted ground bag, separate-space bag cleared on exit), ending every followed item inside with that
    /// cause and retiring the container through <see cref="ItemContainers.Retire"/> (#13247).
    /// </summary>
    internal void EndContainer(string id, Container? container, Cause cause)
    {
        if (containersById.Remove(id, out RegisteredContainer? entry))
            container ??= entry.Container;

        if (IsThingHere(id) || !goneThingIds.Contains(id))
        {
            // Things.Remove(id, cause) ends every followed history held by Holder(id, null) with `cause`,
            // then drops the actor -> HoldsThings.Gone() -> ItemContainers.Retire(container).
            things.Remove(id, cause);
            goneThingIds.Add(id);
        }

        if (container is not null && inventoryStore.TryGetInventory(container.Owner, out _))
            containers.Retire(container);

        ContainerEnded?.Invoke(id, cause);
    }

    /// <summary>Records restored followed-item bindings for containers that load lazily (world containers, shop shelves).</summary>
    internal void QueueRestoredBindings(IEnumerable<SavedFollowedBinding> bindings)
    {
        pendingRestoredNames.Clear();
        foreach (SavedFollowedBinding b in bindings)
        {
            if (b.Location is not (FollowedBindingLocation.WorldContainer or FollowedBindingLocation.ShopShelf))
                continue;
            if (!pendingRestoredNames.TryGetValue(b.ContainerId, out List<SavedFollowedBinding>? list))
                pendingRestoredNames[b.ContainerId] = list = [];
            list.Add(b);
        }

        // Seed sleeping entries in Things for lazily-unopened containers so Histories.Look() never
        // flags followed items resting in an unvisited shop or distant world container as Lost.
        foreach ((string containerId, List<SavedFollowedBinding> list) in pendingRestoredNames)
        {
            if (IsThingHere(containerId) || list.Count == 0) continue;
            string written = string.Join(';', list.Select((b, idx) =>
            {
                if (!ItemCatalog.TryFind(b.ItemCode, out CatalogItem item)) return string.Empty;
                return b.IsUnique
                    ? $"*,{ItemCatalog.UniqueDefinitionOf(item).Id.Value},1!{b.Name}"
                    : $"followed.{idx + 1},{item.DefinitionId.Value},1!{b.Name}";
            }).Where(s => s.Length > 0));
            if (written.Length == 0) continue;

            EntityId tempOwner = AllocateUniqueItemEntity();
            Container temp = new(tempOwner);
            Spot origin = new(OverworldPlace, Vector3.Zero);
            containersById[containerId] = new RegisteredContainer
            {
                Id = containerId,
                Container = temp,
                DisplayName = containerId.StartsWith("shop-shelf:", StringComparison.Ordinal)
                    ? containerId["shop-shelf:".Length..]
                    : containerId,
                Location = list[0].Location,
            };
            HoldsThings holder = new(contents) { KnownAtOnce = false, TakesIn = true, IsList = true };
            if (things.Add(containerId, in origin, DefaultThingShape, actor => actor.Give(holder)))
            {
                _ = holder.Container;
                Read(temp, written);
                things.Leave(containerId);
            }
            containersById.Remove(containerId);
            if (inventoryStore.TryGetInventory(temp.Owner, out _))
                containers.Retire(temp);
        }
    }

    /// <summary>
    /// Atomically replaces a registered world container or shop shelf's restored stacks/marks while re-attaching
    /// any persisted followed-item names in a single <see cref="ItemContainers.Retire"/> + <see cref="ItemContainers.Restore"/>
    /// pass (so <see cref="Histories.PutAway"/> never inspects an un-named intermediate container and flags
    /// followed items as <see cref="Became.Lost"/>, #13247).
    /// </summary>
    internal void RestoreContainerWithFollowedNames(
        string containerId,
        Container container,
        IReadOnlyList<InventoryStack> baseStacks,
        IReadOnlyList<(InventoryStackId Id, Mark Mark)>? baseMarks = null,
        IReadOnlyList<ItemState>? baseUniques = null)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(baseStacks);

        Dictionary<InventoryStackId, Mark> markByStack = [];
        if (baseMarks is not null)
        {
            foreach ((InventoryStackId id, Mark mark) in baseMarks)
                if (mark != Mark.None) markByStack[id] = mark;
        }

        List<InventoryStack> nextStacks = [];
        List<(InventoryStackId Id, Mark Mark)> nextMarks = [];
        List<(InventoryStackId Id, string Name)> nextStackNames = [];
        List<ItemState> nextUniques = baseUniques is not null ? [.. baseUniques] : [];
        List<(EntityId Entity, string Name)> nextUniqueNames = [];

        if (pendingRestoredNames.Remove(containerId, out List<SavedFollowedBinding>? list) && list.Count > 0)
        {
            int nextFollowedSeq = 1;
            Dictionary<int, int> baseDeductionsNeeded = [];
            List<SavedFollowedBinding> fungibleBindings = [];
            foreach (SavedFollowedBinding b in list)
            {
                if (histories.Of(b.Name) is not { IsOver: false }) continue;
                if (!ItemCatalog.TryFind(b.ItemCode, out CatalogItem item)) continue;
                if (b.IsUnique)
                {
                    EntityId id = AllocateUniqueItemEntity();
                    nextUniques.Add(new ItemState(id, ItemCatalog.UniqueDefinitionOf(item)));
                    nextUniqueNames.Add((id, b.Name));
                    baseDeductionsNeeded[b.ItemCode] = baseDeductionsNeeded.TryGetValue(b.ItemCode, out int uc) ? uc + 1 : 1;
                }
                else
                {
                    fungibleBindings.Add(b);
                    baseDeductionsNeeded[b.ItemCode] = baseDeductionsNeeded.TryGetValue(b.ItemCode, out int c) ? c + 1 : 1;
                }
            }

            // Deduct 1 from matching base stacks for each followed binding (fungible or unique) so total counts reconcile (#13247 R13247-1).
            foreach (InventoryStack stack in baseStacks)
            {
                ulong qty = stack.Quantity;
                if (ItemCatalog.TryFind(ItemCatalog.Of(stack.Definition).Code, out CatalogItem item)
                    && baseDeductionsNeeded.TryGetValue(item.Code, out int need) && need > 0)
                {
                    ulong take = Math.Min(qty, (ulong)need);
                    qty -= take;
                    baseDeductionsNeeded[item.Code] = need - (int)take;
                }

                if (qty > 0)
                {
                    nextStacks.Add(new InventoryStack(stack.Id, stack.Definition, qty));
                    if (markByStack.TryGetValue(stack.Id, out Mark mark))
                        nextMarks.Add((stack.Id, mark));
                }
            }

            foreach (SavedFollowedBinding b in fungibleBindings)
            {
                CatalogItem item = ItemCatalog.All.First(i => i.Code == b.ItemCode);
                InventoryStackId stackId = InventoryStackId.Parse($"followed.{nextFollowedSeq++}");
                while (nextStacks.Any(s => s.Id == stackId))
                    stackId = InventoryStackId.Parse($"followed.{nextFollowedSeq++}");
                nextStacks.Add(new InventoryStack(stackId, item.DefinitionId, 1UL));
                nextStackNames.Add((stackId, b.Name));
            }
        }
        else
        {
            foreach (InventoryStack stack in baseStacks)
            {
                if (stack.Quantity == 0) continue;
                nextStacks.Add(stack);
                if (markByStack.TryGetValue(stack.Id, out Mark mark))
                    nextMarks.Add((stack.Id, mark));
            }
        }

        if (inventoryStore.TryGetInventory(container.Owner, out _))
            containers.Retire(container);
        containers.Restore(container, new ContainerContents(nextStacks, nextUniques));
        foreach ((InventoryStackId id, Mark mark) in nextMarks)
            marks.Set(new StackPlace(container.Owner, id), mark);
        foreach ((InventoryStackId id, string name) in nextStackNames)
            histories.Set(new StackPlace(container.Owner, id), name);
        foreach ((EntityId entity, string name) in nextUniqueNames)
            histories.Set(entity, name);
    }

    /// <summary>Collects every live followed item binding across pack, worn gear, sled, world containers, and shop shelves.</summary>
    internal List<SavedFollowedBinding> CaptureBindings(
        Container pack,
        Container sled,
        Container worn,
        Func<EntityId, int> wornUniqueSlotOf)
    {
        ArgumentNullException.ThrowIfNull(wornUniqueSlotOf);
        List<SavedFollowedBinding> result = [];
        HashSet<string> captured = new(StringComparer.Ordinal);

        void Scan(
            Container container,
            FollowedBindingLocation loc,
            string containerId,
            Func<InventoryStackId, int> slotOf,
            Func<EntityId, int>? uniqueSlotOf = null)
        {
            if (!inventoryStore.TryGetInventory(container.Owner, out _)) return;
            InventoryView view = inventoryStore.View(container.Owner);
            foreach (InventoryStack stack in view.Stacks)
            {
                if (histories.NameOf(new StackPlace(container.Owner, stack.Id)) is not string name) continue;
                if (!captured.Add(name)) continue;
                int code = ItemCatalog.Of(stack.Definition).Code;
                result.Add(new SavedFollowedBinding(name, loc, containerId, slotOf(stack.Id), code, IsUnique: false));
            }
            foreach (UniqueInventoryItem item in view.UniqueItems)
            {
                if (histories.NameOf(item.Entity) is not string name) continue;
                if (!captured.Add(name)) continue;
                int code = ItemCatalog.Of(item.Definition).Code;
                int slotIndex = uniqueSlotOf?.Invoke(item.Entity) ?? -1;
                result.Add(new SavedFollowedBinding(name, loc, containerId, slotIndex, code, IsUnique: true));
            }
        }

        Scan(pack, FollowedBindingLocation.PackSlot, string.Empty, InventorySlots.SlotOf);
        Scan(worn, FollowedBindingLocation.WornSlot, WornThingId, Holdings.WornSlotOf, wornUniqueSlotOf);
        Scan(sled, FollowedBindingLocation.Sled, SledThingId, static _ => -1);

        foreach (RegisteredContainer entry in containersById.Values.OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            if (entry.Id is SledThingId or WornThingId) continue;
            Scan(entry.Container, entry.Location, entry.Id, static _ => -1);
        }

        // Keep any lazy unloaded container bindings (e.g. a shop counter never opened in this session) intact!
        foreach (List<SavedFollowedBinding> pending in pendingRestoredNames.Values)
        {
            foreach (SavedFollowedBinding b in pending)
            {
                if (histories.Of(b.Name) is { IsOver: false } && captured.Add(b.Name))
                    result.Add(b);
            }
        }

        return result;
    }

    /// <summary>Resets all histories and pending restored names (used only on full new-session restart when requested).</summary>
    internal void ClearHistories()
    {
        pendingRestoredNames.Clear();
        histories.Restore(null);
    }

    private bool IsThingHere(string id) => things.TryGet(id, out Actor? _);

    private void ResetGoneThingId(string id)
    {
        // Only forget if nothing is here with that id; Things.Restore keeps all other kept entries intact.
        ThingsState state = things.Read();
        List<ThingState> filtered = [.. state.Changed.Where(t => !string.Equals(t.Id, id, StringComparison.Ordinal))];
        if (filtered.Count != state.Changed.Count && things.Count == 0)
        {
            things.Restore(new ThingsState(state.PutDown, filtered));
            goneThingIds.Remove(id);
        }
    }

    // --- IHistoryRules ---

    public string Call(in Holder who)
    {
        if (who.Person is ActorId person)
        {
            if (actorNames.TryGetValue(person, out string? named)) return named;
            return person == playerActor ? "you" : ledger.OriginOf(person).Name;
        }

        if (who.Thing is string thing)
        {
            if (containersById.TryGetValue(thing, out RegisteredContainer? registered))
                return registered.DisplayName;
            if (thing == SledThingId) return "expedition sled";
            if (thing == WornThingId) return "worn gear";
            if (thing.StartsWith("bag:", StringComparison.Ordinal) || thing.StartsWith("sepbag:", StringComparison.Ordinal))
                return "ground bag";
            if (thing.StartsWith("chest:", StringComparison.Ordinal)) return "placed chest";
            if (thing.StartsWith("poi:", StringComparison.Ordinal)) return "supply cache";
            if (thing.StartsWith("tower-cache:", StringComparison.Ordinal)) return "tower cache";
            if (thing.StartsWith("shop-shelf:", StringComparison.Ordinal)) return thing["shop-shelf:".Length..];
            return thing;
        }

        return "nowhere";
    }

    public string? Call(in Spot where)
    {
        if (placeNameResolver?.Invoke(where) is string resolved && resolved.Length > 0)
            return resolved;
        return string.Create(CultureInfo.InvariantCulture,
            $"{where.Place} ({where.Feet.X:F0}, {where.Feet.Z:F0})");
    }

    public void Warn(string what) => warnings.Add(what);

    // --- IContentRules ---

    public Container Make(EntityId owner, string thing) =>
        containersById.TryGetValue(thing, out RegisteredContainer? entry) ? entry.Container : new Container(owner);

    public string Write(Container container)
    {
        if (!inventoryStore.TryGetInventory(container.Owner, out _)) return string.Empty;
        ContainerContents its = containers.Read(container);
        if (its.Stacks.Count == 0 && its.UniqueItems.Count == 0) return string.Empty;
        return string.Join(';',
            its.Stacks.Select(s =>
            {
                string? name = histories.NameOf(new StackPlace(container.Owner, s.Id));
                return $"{s.Id.Value},{s.Definition.Value},{s.Quantity}{(name is null ? "" : $"!{name}")}";
            })
            .Concat(its.UniqueItems.Select(u =>
            {
                string? name = histories.NameOf(u.Entity);
                return $"*,{u.Definition.Id.Value},1{(name is null ? "" : $"!{name}")}";
            })));
    }

    public void Read(Container container, string written)
    {
        if (string.IsNullOrWhiteSpace(written))
        {
            if (!inventoryStore.TryGetInventory(container.Owner, out _))
                containers.Restore(container, new ContainerContents([], []));
            return;
        }

        List<InventoryStack> stacks = [];
        List<ItemState> uniques = [];
        List<(InventoryStackId Id, string Name)> stackNames = [];
        List<(EntityId Id, string Name)> uniqueNames = [];

        foreach (string entry in written.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] split = entry.Split('!', 2);
            string[] cols = split[0].Split(',');
            if (cols.Length < 3) continue;
            string? name = split.Length > 1 && split[1].Length > 0 ? split[1] : null;
            ItemDefinitionId defId = ItemDefinitionId.Parse(cols[1]);
            if (cols[0] == "*")
            {
                EntityId id = AllocateUniqueItemEntity();
                uniques.Add(new ItemState(id, resolveDefinition(defId)));
                if (name is not null) uniqueNames.Add((id, name));
            }
            else
            {
                InventoryStackId stackId = InventoryStackId.Parse(cols[0]);
                ulong qty = ulong.Parse(cols[2], CultureInfo.InvariantCulture);
                stacks.Add(new InventoryStack(stackId, defId, qty));
                if (name is not null) stackNames.Add((stackId, name));
            }
        }

        if (inventoryStore.TryGetInventory(container.Owner, out _))
            containers.Retire(container);
        containers.Restore(container, new ContainerContents(stacks, uniques));
        foreach ((InventoryStackId id, string name) in stackNames)
            histories.Set(new StackPlace(container.Owner, id), name);
        foreach ((EntityId id, string name) in uniqueNames)
            histories.Set(id, name);
    }

    public void Gone(IReadOnlyList<EntityId> items) { }

    public string Call(in Lot lot)
    {
        if (lot.Unique is EntityId uid && histories.NameOf(uid) is string uniqueName)
            return uniqueName;
        if (lot.Stack is InventoryStackId stackId && histories.NameOf(new StackPlace(lot.In, stackId)) is string stackName)
            return stackName;
        return ItemCatalog.TryOfUnique(lot.Item, out CatalogItem uItem)
            ? uItem.Id
            : ItemCatalog.TryFind(lot.Item.Value.Replace("craftsurvive.", "", StringComparison.Ordinal), out CatalogItem fItem)
                ? fItem.Id
                : lot.Item.Value;
    }

    public int Compare(in Lot left, in Lot right) => string.CompareOrdinal(left.Item.Value, right.Item.Value);

    public string? KindOf(in Lot lot) =>
        ItemCatalog.TryOfUnique(lot.Item, out CatalogItem uItem) ? uItem.Use.ToString()
        : ItemCatalog.TryFind(lot.Item.Value.Replace("craftsurvive.", "", StringComparison.Ordinal), out CatalogItem fItem) ? fItem.Use.ToString()
        : "coin";

    public string Why(in Asking asking, ContainerStop stop, bool intoPack) => stop switch
    {
        ContainerStop.Slots => intoPack ? "There is no free slot in your pack." : "There is no room there.",
        ContainerStop.Limit => intoPack ? "Your pack is too heavy." : "There is no room there.",
        _ => stop.ToString(),
    };

    // --- IOwnerRules (delegating to WanderingTradeModule when bound) ---

    public Owner Around(string thing, in Spot at) => externalOwnerRules?.Around(thing, in at) ?? Owner.Nobody;
    public Owner Away(string thing) => externalOwnerRules?.Away(thing) ?? Owner.Nobody;
    public Leave May(in Asking asking, Verb verb, in Owner owner) => externalOwnerRules?.May(in asking, verb, in owner) ?? Leave.Free;
    public bool IsOf(ActorId who, string group) => externalOwnerRules?.IsOf(who, group) ?? false;
    public bool IsGone(string group) => externalOwnerRules?.IsGone(group) ?? false;
    public Owner? After(in Owner owner) => externalOwnerRules?.After(in owner);
    public string Says(in Owner owner) => externalOwnerRules?.Says(in owner) ?? (owner.IsNobody ? "nobody's" : "someone's");
    public string Say(string words, string owner) => externalOwnerRules?.Say(words, owner) ?? $"{words} ({owner})";
    public string Say(Verb verb, string words, string whose, bool minded) =>
        externalOwnerRules?.Say(verb, words, whose, minded) ?? Say(words, whose);
    public string SaysNotYours(ulong total, ulong notTheirs) => externalOwnerRules?.SaysNotYours(total, notTheirs) ?? (total == notTheirs ? "not yours" : $"{notTheirs} not yours");
    public bool AreAllAlike(ItemDefinitionId item) => externalOwnerRules?.AreAllAlike(item) ?? false;

    // --- IActorMaker<object, object> & IRosterRules ---

    public void Make(ActorId who, Actor actor, ActorOrigin origin, object? kept, object? notes) =>
        actor.Add(new Body(PlayerBody));

    public object? Read(ActorId who, Actor actor, ActorOrigin origin) => null;

    public Ground GroundAt(in Spot spot) => Ground.Ready;
    public Spot? Room(ActorId who, in Spot near, BodySize body) => near;
    public void CatchUp(ActorId who, Actor actor, in Lapse lapse) { }
    public Vector3 SceneOffset(string place) => Vector3.Zero;
    public bool Together(string place, string other) => true;
    public Spot Innermost(in Spot at) => at;
    public bool Within(string place, string around) => true;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        entityStore.Dispose();
    }
}
