using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Trading;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Trading;

/// <summary>Result of a buy, sell, swap, or steal action at a town counter (#13113).</summary>
internal readonly record struct TradeOutcome(
    bool Succeeded,
    string Message,
    Price? Price = null,
    int Moved = 0);

/// <summary>Live snapshot of a town shop counter for two-sided Pack/Shop UI and readouts (#13113).</summary>
internal readonly record struct ShopCounterInfo(
    string ShopKey,
    string TownKey,
    string TownName,
    string Service,
    string PlaceName,
    ulong TillCopper,
    IReadOnlyList<ItemCount> Items);

/// <summary>
/// Single owner of Wandering Years' Goods &amp; Trade over Rusty Worlds'
/// <see cref="RustyWorlds.Trading.Pricing"/>, <see cref="RustyWorlds.Trading.Money"/>,
/// <see cref="RustyWorlds.Trading.Flows"/>, <see cref="RustyWorlds.Handling.Contents"/> (<see cref="Deal"/>/<see cref="Goes"/>),
/// and <see cref="RustyWorlds.Handling.Ownership"/>/<see cref="RustyWorlds.Handling.Belongs"/> (#13113, <c>docs/goods.md</c>).
/// <para>
/// Shares <see cref="Holdings.Containers"/> and <see cref="Holdings.Marks"/> directly with
/// <see cref="Holdings.Pack"/>, so every buy, sell, swap, steal, free town road allotment, and daily
/// shop restock happens in one atomic Engine <see cref="ContainerEdit"/>: all of it or none of it.
/// </para>
/// </summary>
internal sealed class WanderingTradeModule :
    IProductModule,
    IOwnerRules,
    IDisposable
{
    private const string TradePlace = "overworld";
    private const string PlayerPurseThingId = "player-purse";

    /// <summary>Canonical public/free owner group (wells, public boards, town commons, #13273).</summary>
    internal const string PublicOwnerGroup = "public";
    private const string PublicSuffix = "/public";
    private const string WellSuffix = "/well";
    private const string BoardSuffix = "/board";
    private const string InnSuffix = "/inn";
    private const string InnBedSuffix = "/inn/bed";
    private const string HouseSegment = "/house/";
    private const string WellThingPrefix = "well:";
    private const string BoardThingPrefix = "board:";
    private const string PublicThingPrefix = "public:";

    private sealed class ShopCounter
    {
        internal required string ShopKey { get; init; }
        internal required string TownKey { get; init; }
        internal required string TownName { get; init; }
        internal required string Service { get; init; }
        internal required string PlaceName { get; init; }
        internal required SettlementKind SettlementKind { get; init; }
        internal required Wealth Wealth { get; init; }
        internal required Fortune Fortune { get; init; }
        internal required string ShelfThingId { get; init; }
        internal required string TillThingId { get; init; }
        internal required Container ShelfContainer { get; init; }
        internal required Container TillContainer { get; init; }
        internal required HoldsThings ShelfHolder { get; init; }
        internal required HoldsThings TillHolder { get; init; }
        internal required string FlowName { get; init; }
        internal bool FlowRegistered { get; set; }
    }

    private readonly Holdings holdings;
    private readonly HoldingsProvenance provenance;
    private readonly Func<double> clockHours;
    private readonly ProductSaveSlot<TradeSaveSnapshot> slot;
    private readonly ActorId playerActor;
    private readonly Contents contents;
    private readonly Ownership ownership;
    private readonly Flows flows;

    private readonly Container purseContainer;
    private readonly HoldsThings purseHolder;
    private readonly HoldsThings playerPackHolder;

    private readonly Dictionary<string, ShopCounter> shops = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> thingToShopKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SavedShopState> savedShops = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FlowState> savedFlows = new(StringComparer.Ordinal);
    private readonly HashSet<(ActorId Who, string Group)> groupMembers = [];
    private readonly Dictionary<string, string> groupLabels = new(StringComparer.Ordinal);
    private readonly HashSet<(string TownKey, ActorId Guest)> paidInnAccess = [];
    private Func<ActorId, string, bool>? groupMembershipResolver;
    private ActorId? worldPlayerActor;

    private bool started;
    private bool dirty;
    private bool disposed;
    private ulong nextShopContainerOffset;
    private ulong savedMarksRevision;
    private double lastSettledHours = double.NegativeInfinity;

    internal WanderingTradeModule(
        IEngineContext engine,
        ProductStore saves,
        SaveIdentity identity,
        Holdings holdings,
        Func<double> clockHours)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(saves);
        this.holdings = holdings ?? throw new ArgumentNullException(nameof(holdings));
        this.clockHours = clockHours ?? throw new ArgumentNullException(nameof(clockHours));
        slot = new ProductSaveSlot<TradeSaveSnapshot>(engine, saves, SaveManifest.TownTrade, new TradeStateCodec(identity));

        // Share Holdings.Provenance's single authoritative Things/Ledger/Roster/Ownership/Contents so
        // every trade Deal records provenance in Histories seamlessly (#13247).
        provenance = holdings.Provenance;
        provenance.BindOwnership(this);
        playerActor = provenance.PlayerActor;
        ownership = provenance.Ownership;
        contents = provenance.Contents;
        playerPackHolder = provenance.PlayerPack;
        flows = new Flows(contents);

        // Dedicated player coin purse container registered in the shared provenance Things/InventoryStore.
        purseContainer = new Container(new EntityId(ProductIds.TradePurseContainer));
        purseHolder = provenance.RegisterContainer(
            PlayerPurseThingId,
            purseContainer,
            "coin purse",
            new Spot(TradePlace, Vector3.Zero),
            FollowedBindingLocation.WorldContainer,
            takesIn: true,
            isList: false,
            owner: Owner.Of(playerActor));
    }

    /// <summary>Underlying Rusty Worlds <see cref="RustyWorlds.Handling.Contents"/> sharing <see cref="Holdings.Containers"/>.</summary>
    internal Contents Contents => contents;

    /// <summary>Underlying Rusty Worlds <see cref="RustyWorlds.Handling.Ownership"/> sharing <see cref="Holdings.Marks"/>.</summary>
    internal Ownership Ownership => ownership;

    /// <summary>Underlying Rusty Worlds <see cref="RustyWorlds.Trading.Flows"/> driving daily shop restocks.</summary>
    internal Flows Flows => flows;

    /// <summary>Callback invoked whenever a trade or free allotment modifies the player's pack or purse.</summary>
    internal Action? OnTradeMutated { get; set; }

    /// <summary>Notifies shared <c>WanderingNoticingModule</c> when goods are stolen from a shop counter (#13112): (shopKey, shopLabel, worldPos, itemName, count).</summary>
    internal Action<string, string, Vector3, string, int>? OnGoodsStolen { get; set; }

    /// <summary>Notifies shared <c>WanderingNoticingModule</c> when a shop counter restocks via daily <c>Flows</c> so missing-goods traces mend (#13112).</summary>
    internal Action<string>? OnShopRestocked { get; set; }

    /// <summary>Whether unsaved trade, purse, or pack/worn/sled ownership mark changes are pending (#13113 R13113-1).</summary>
    internal bool Unsaved => dirty || holdings.MarksRevision != savedMarksRevision;

    /// <summary>Current total value of coins in the player's purse (in copper).</summary>
    internal ulong PurseCopper => started ? FrontierCurrency.Money.In(purseHolder.Lots) : 0UL;

    /// <summary>Formatted coin purse balance for HUD/Pack readouts (e.g. "2 silver 6 copper").</summary>
    internal string PurseText => FrontierCurrency.Format(PurseCopper);

    /// <summary>Exact coin counts currently in the player's purse.</summary>
    internal (ulong Crowns, ulong Silvers, ulong Coppers) PurseCoins => ReadCoins(purseContainer);

    /// <summary>Number of opened/active shop counters tracked in this session.</summary>
    internal int ActiveShopCount => shops.Count;

    /// <summary>Canonical shop key for a town settlement + service.</summary>
    internal static string ShopKeyFor(string townKey, string service) => $"{townKey}/{service}";

    /// <summary>Canonical public/free town prop owner group (wells, public boards, town commons, #13273).</summary>
    internal static string PublicGroupFor(string townKey) => $"{townKey}{PublicSuffix}";

    /// <summary>Canonical inn goods/crate owner group for <paramref name="townKey"/> (#13273).</summary>
    internal static string InnGroupFor(string townKey) => $"{townKey}{InnSuffix}";

    /// <summary>Canonical inn bed owner group (unminded once the guest pays for a room, #13273).</summary>
    internal static string InnBedGroupFor(string townKey) => $"{townKey}{InnBedSuffix}";

    /// <summary>Canonical household owner group for a town home slot or household id (#13273).</summary>
    internal static string HouseholdGroupFor(string townKey, string houseKey) => $"{townKey}{HouseSegment}{houseKey}";

    /// <summary>Extracts the leading town key from a shop, inn, household, or public owner group.</summary>
    internal static string TownOfGroup(string group)
    {
        if (string.IsNullOrEmpty(group)) return string.Empty;
        int slash = group.IndexOf('/');
        return slash > 0 ? group[..slash] : group;
    }

    /// <summary>Binds the live world player <see cref="ActorId"/> (<c>GameActors.Player</c>) alongside <see cref="HoldingsProvenance.PlayerActor"/> (#13273).</summary>
    internal void BindWorldPlayer(ActorId actor) => worldPlayerActor = actor;

    /// <summary>Binds a dynamic group-membership resolver (e.g. live <c>TownPeopleSim</c> keepers &amp; household residents, #13273).</summary>
    internal void BindGroupMembershipResolver(Func<ActorId, string, bool>? resolver) => groupMembershipResolver = resolver;

    /// <summary>Optional display name resolver for person owners (<see cref="Owner.Person"/>) in <see cref="Says"/> (#13273).</summary>
    internal Func<ActorId, string?>? ResolveOwnerName { get; set; }

    /// <summary>Explicitly marks <paramref name="who"/> as belonging to <paramref name="group"/> so <see cref="IsOf"/> grants <see cref="Leave.InTrust"/> (#13273).</summary>
    internal void RegisterGroupMember(ActorId who, string group)
    {
        if (who.Value == 0UL || string.IsNullOrWhiteSpace(group)) return;
        groupMembers.Add((who, group));
    }

    /// <summary>Removes all explicitly registered group memberships.</summary>
    internal void ClearGroupMembers() => groupMembers.Clear();

    /// <summary>Registers a readable possessive label (e.g. <c>"the inn's"</c>) for an owner group (#13273).</summary>
    internal void RegisterGroupLabel(string group, string possessiveLabel)
    {
        if (string.IsNullOrWhiteSpace(group) || string.IsNullOrWhiteSpace(possessiveLabel)) return;
        groupLabels[group] = possessiveLabel;
    }

    /// <summary>Grants <paramref name="guest"/> paid access to the inn bed in <paramref name="townKey"/> so using it is unminded (#13273).</summary>
    internal void RecordPaidInnAccess(string townKey, ActorId guest)
    {
        if (string.IsNullOrWhiteSpace(townKey) || guest.Value == 0UL) return;
        paidInnAccess.Add((townKey, guest));
    }

    /// <summary>Revokes paid inn access for <paramref name="guest"/> in <paramref name="townKey"/>.</summary>
    internal void RevokePaidInnAccess(string townKey, ActorId guest) =>
        paidInnAccess.Remove((townKey, guest));

    /// <summary>True when <paramref name="guest"/> has paid for an inn room in <paramref name="townKey"/> (#13273).</summary>
    internal bool HasPaidInnAccess(string townKey, ActorId guest) =>
        !string.IsNullOrWhiteSpace(townKey)
        && (paidInnAccess.Contains((townKey, guest))
            || (IsPlayerActor(guest)
                && (paidInnAccess.Contains((townKey, playerActor))
                    || (worldPlayerActor is ActorId wp && paidInnAccess.Contains((townKey, wp))))));

    public void Start()
    {
        if (started) return;
        started = true;
        holdings.Start();
        RestoreFromSave();
        lastSettledHours = clockHours();
    }

    public void Update(ProductStep step)
    {
        if (!started || disposed) return;
        SettleFlows(clockHours());
    }

    /// <summary>Resets player purse to starting frontier coins, clears pack theft marks, and restores fresh shops.</summary>
    public void Restart()
    {
        ClearRuntimeShops();
        savedShops.Clear();
        savedFlows.Clear();
        ClearAllPackMarks();
        RestorePurse(FrontierCurrency.StartingPurseCopper);
        lastSettledHours = clockHours();
        dirty = true;
        SaveNow();
        OnTradeMutated?.Invoke();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
    }

    /// <summary>Pays a frontier stipend (e.g. Reckoning House dispatch reward) directly into the player's coin purse (#13247).</summary>
    internal void GrantStipend(ulong copper)
    {
        if (copper == 0UL) return;
        EnsureStarted();
        RestorePurse(PurseCopper + copper);
        CommitTradeMutation();
    }

    /// <summary>Advances all registered daily shop restock <see cref="Flows"/> up to <paramref name="nowHours"/>.</summary>
    internal void SettleFlows(double nowHours)
    {
        if (!started || disposed || !double.IsFinite(nowHours)) return;
        if (flows.NextAt is double next && nowHours >= next)
        {
            flows.Settle(nowHours);
            dirty = true;
        }
        lastSettledHours = nowHours;
    }

    /// <summary>Grants or sets coins in the player's purse (tests and debug commands).</summary>
    internal void SetPurseCopper(ulong copper)
    {
        EnsureStarted();
        RestorePurse(copper);
        dirty = true;
        OnTradeMutated?.Invoke();
    }

    /// <summary>Sets exact coin denominations in the player's purse (for exact-change tests).</summary>
    internal void SetPurseCoins(ulong crowns, ulong silvers, ulong coppers)
    {
        EnsureStarted();
        RestoreCoinContainer(purseContainer, crowns, silvers, coppers, "purse");
        dirty = true;
        OnTradeMutated?.Invoke();
    }

    /// <summary>Sets exact coin denominations in a shop's till (for empty-till and exact-change tests).</summary>
    internal void SetShopTillCoins(TownSite site, string service, ulong crowns, ulong silvers, ulong coppers)
    {
        EnsureStarted();
        ShopCounter shop = EnsureShop(site, service);
        RestoreCoinContainer(shop.TillContainer, crowns, silvers, coppers, $"till.{shop.ShopKey}");
        dirty = true;
    }

    /// <summary>True when <paramref name="mark"/> represents goods owned by someone other than the player (#13113).</summary>
    internal bool IsMarkNotYours(Mark mark) =>
        started && mark != Mark.None && !ownership.IsTheirs(playerActor, mark.Of);

    /// <summary>True when the item currently worn in <paramref name="equipSlot"/> carries an unowned/stolen mark (#13113 R13113-2).</summary>
    internal bool IsWornSlotNotYours(EquipmentSlot equipSlot) =>
        started && IsMarkNotYours(holdings.WornMarkOf(equipSlot));

    /// <summary>True when the stack in player pack slot <paramref name="slot"/> carries an unowned/stolen mark.</summary>
    internal bool IsPackSlotNotYours(int slot)
    {
        if (!started || !InventorySlots.IsSlot(slot)) return false;
        Mark mark = holdings.Marks.Of(new StackPlace(holdings.Pack.Owner, InventorySlots.Stack(slot)));
        return mark != Mark.None && !ownership.IsTheirs(playerActor, mark.Of);
    }

    /// <summary>Human-readable ownership note for player pack slot <paramref name="slot"/>, or empty when it belongs to the player.</summary>
    internal string PackSlotOwnerNote(int slot)
    {
        if (!started || !InventorySlots.IsSlot(slot)) return string.Empty;
        Mark mark = holdings.Marks.Of(new StackPlace(holdings.Pack.Owner, InventorySlots.Stack(slot)));
        if (mark == Mark.None || ownership.IsTheirs(playerActor, mark.Of)) return string.Empty;
        return mark.With == Leave.No ? "Not yours" : $"Belongs to {Says(mark.Of)}";
    }

    /// <summary>Counts how many player pack slots currently hold goods marked not yours.</summary>
    internal int StolenPackSlotCount()
    {
        if (!started) return 0;
        int count = 0;
        foreach (SlotContents slotContents in holdings.Held())
        {
            if (slotContents.Count > 0 && IsPackSlotNotYours(slotContents.Slot))
                count++;
        }
        return count;
    }

    /// <summary>Returns current counter stock and till snapshot, lazily initializing the shop and settling daily restock flows.</summary>
    internal bool TryGetShopInfo(TownSite site, string service, out ShopCounterInfo info)
    {
        EnsureStarted();
        if (!TradeCatalog.IsShopService(service))
        {
            info = default;
            return false;
        }

        ShopCounter shop = EnsureShop(site, service);
        SettleFlows(clockHours());

        List<ItemCount> items = SnapshotShelfItems(shop);
        info = new ShopCounterInfo(
            shop.ShopKey,
            shop.TownKey,
            shop.TownName,
            shop.Service,
            shop.PlaceName,
            FrontierCurrency.Money.In(shop.TillHolder.Lots),
            items);
        return true;
    }

    /// <summary>
    /// Ensures the shop counter for <paramref name="site"/>/<paramref name="service"/> is live and settled,
    /// returning its authoritative <see cref="Container"/> so <c>WorldThingsModule</c> can expose the same stock
    /// directly as a world take/return target across town revisits (#13273 R13273-2).
    /// </summary>
    internal bool TryBindWorldShopShelf(
        TownSite site,
        string service,
        out string shopKey,
        out string shelfThingId,
        out string placeName,
        out Container shelfContainer)
    {
        EnsureStarted();
        if (!TradeCatalog.IsShopService(service))
        {
            shopKey = string.Empty;
            shelfThingId = string.Empty;
            placeName = string.Empty;
            shelfContainer = null!;
            return false;
        }

        ShopCounter shop = EnsureShop(site, service);
        SettleFlows(clockHours());
        RegisterGroupLabel(shop.ShopKey, $"{shop.PlaceName}'s");
        shopKey = shop.ShopKey;
        shelfThingId = shop.ShelfThingId;
        placeName = shop.PlaceName;
        shelfContainer = shop.ShelfContainer;
        return true;
    }

    /// <summary>Marks trade state dirty and persists after an external world take/return mutated a bound shop shelf (#13273 R13273-2).</summary>
    internal void MarkExternalStockMutated()
    {
        if (!started || disposed) return;
        dirty = true;
        SaveIfUnsaved();
        OnTradeMutated?.Invoke();
    }

    /// <summary>
    /// Buys <paramref name="count"/> of <paramref name="item"/> from <paramref name="site"/>'s <paramref name="service"/>
    /// counter in one atomic <see cref="Deal"/> (goods move shelf → pack, coins &amp; change move purse ↔ till),
    /// respecting explicit named/unnamed lot selection (#13247 R13247-2).
    /// </summary>
    internal TradeOutcome Buy(
        TownSite site,
        string service,
        CatalogItem item,
        int count,
        int targetPackSlot = -1,
        Func<bool>? keeperAtCounter = null,
        string? preferredFollowedName = null,
        FollowedSelection? followedSelection = null,
        Func<string?>? closedReason = null)
    {
        EnsureStarted();
        if (!TradeCatalog.IsShopService(service))
            return new TradeOutcome(false, "That counter does not trade goods.");
        if (count <= 0)
            return new TradeOutcome(false, "Choose at least one to buy.");

        ShopCounter shop = EnsureShop(site, service);
        SettleFlows(clockHours());

        if (CounterUnavailableMessage(keeperAtCounter, closedReason) is string unavailable)
            return new TradeOutcome(false, unavailable);

        FollowedSelection effective = FollowedSelection.Resolve(followedSelection, preferredFollowedName);
        List<Goes> goodsMoves = [];

        if (effective.FollowedName is string exactName)
        {
            if (count != 1 || !TryFindFollowedShelfLot(shop, item, exactName, out Lot followedLot))
                return new TradeOutcome(false, $"The counter doesn't have {exactName}.");
            Portion portion = InventorySlots.IsSlot(targetPackSlot)
                ? new Portion(followedLot, 1UL) { Onto = targetPackSlot }
                : new Portion(followedLot, 1UL);
            goodsMoves.Add(new Goes(shop.ShelfThingId, playerActor, portion)
            {
                Ends = true,
                Cause = new Cause("bought", playerActor, shop.PlaceName),
                WhenShort = $"The counter doesn't have {exactName}.",
            });
        }
        else if (effective.IsUnnamedOnly)
        {
            List<(Lot Lot, ulong Take)> selectedLots = CollectShelfLots(shop, item, (ulong)count, FollowedSelection.UnnamedOnly, out int availableUnnamed);
            if (availableUnnamed < count)
            {
                return new TradeOutcome(false, availableUnnamed == 0
                    ? $"The counter has no {item.Name.ToLowerInvariant()} left."
                    : $"The counter only has {availableUnnamed} {item.Name.ToLowerInvariant()}.");
            }

            foreach ((Lot lot, ulong take) in selectedLots)
            {
                Portion portion = InventorySlots.IsSlot(targetPackSlot)
                    ? new Portion(lot, take) { Onto = targetPackSlot }
                    : new Portion(lot, take);
                goodsMoves.Add(new Goes(shop.ShelfThingId, playerActor, portion)
                {
                    Ends = true,
                    Cause = new Cause("bought", playerActor, shop.PlaceName),
                    WhenShort = $"The counter doesn't have {count} {item.Name.ToLowerInvariant()}.",
                });
            }
        }
        else
        {
            int available = ShelfItemCount(shop, item);
            if (available < count)
            {
                return new TradeOutcome(false, available == 0
                    ? $"The counter has no {item.Name.ToLowerInvariant()} left."
                    : $"The counter only has {available} {item.Name.ToLowerInvariant()}.");
            }

            bool targetOccupied = InventorySlots.IsSlot(targetPackSlot)
                && holdings.Held().Any(c => c.Slot == targetPackSlot && c.Count > 0);
            FollowedSelection slotFilter = targetOccupied ? FollowedSelection.UnnamedOnly : FollowedSelection.Any;
            if (InventorySlots.IsSlot(targetPackSlot) && TryFindShelfLot(shop, item, slotFilter, out Lot shelfLot) && shelfLot.Count >= (ulong)count)
            {
                goodsMoves.Add(new Goes(shop.ShelfThingId, playerActor, new Portion(shelfLot, (ulong)count) { Onto = targetPackSlot })
                {
                    Ends = true,
                    Cause = new Cause("bought", playerActor, shop.PlaceName),
                    WhenShort = $"The counter doesn't have {count} {item.Name.ToLowerInvariant()}.",
                });
            }
            else
            {
                goodsMoves.Add(new Goes(shop.ShelfThingId, playerActor, item.DefinitionId, (ulong)count)
                {
                    Ends = true,
                    Cause = new Cause("bought", playerActor, shop.PlaceName),
                    WhenShort = $"The counter doesn't have {count} {item.Name.ToLowerInvariant()}.",
                });
            }
        }

        Price price = TradeCatalog.BuyPrice(item, count, site, service);
        if (FrontierCurrency.Money.Pay(
                price.Total,
                PlayerPurseThingId,
                purseHolder.Lots,
                shop.TillThingId,
                shop.TillHolder.Lots,
                out Unpaid unpaid) is not Goes[] coinMoves)
        {
            string msg = unpaid == Unpaid.NotEnough
                ? $"You need {FrontierCurrency.Format(price.Total)}, carrying {PurseText}."
                : $"The counter cannot make change for {FrontierCurrency.Format(price.Total)}.";
            return new TradeOutcome(false, msg, price);
        }

        Deal deal = new([.. goodsMoves, .. coinMoves])
        {
            Cause = new Cause("bought", playerActor, shop.PlaceName),
            Asks = (keeperAtCounter is null && closedReason is null)
                ? null
                : () => CounterUnavailableMessage(keeperAtCounter, closedReason),
        };

        if (contents.Do(deal, out Refused? refused) is null)
            return new TradeOutcome(false, DescribeRefusal(refused!.Value, intoPack: true), price);

        CommitTradeMutation();
        string itemName = effective.FollowedName ?? item.Name.ToLowerInvariant();
        return new TradeOutcome(
            true,
            $"Bought {count} {itemName} for {FrontierCurrency.Format(price.Total)} ({price}).",
            price,
            count);
    }

    /// <summary>
    /// Sells <paramref name="count"/> of <paramref name="item"/> from the player's pack to <paramref name="site"/>'s
    /// <paramref name="service"/> counter in one atomic <see cref="Deal"/>. Refuses unowned/stolen goods and empty tills cleanly,
    /// and respects explicit named/unnamed lot selection (#13247 R13247-2).
    /// </summary>
    internal TradeOutcome Sell(
        TownSite site,
        string service,
        CatalogItem item,
        int count,
        int sourcePackSlot = -1,
        Func<bool>? keeperAtCounter = null,
        FollowedSelection? followedSelection = null,
        Func<string?>? closedReason = null)
    {
        EnsureStarted();
        if (!TradeCatalog.IsShopService(service))
            return new TradeOutcome(false, "That counter does not buy goods.");
        if (count <= 0)
            return new TradeOutcome(false, "Choose at least one to sell.");

        ShopCounter shop = EnsureShop(site, service);
        SettleFlows(clockHours());

        if (CounterUnavailableMessage(keeperAtCounter, closedReason) is string unavailable)
            return new TradeOutcome(false, unavailable);

        FollowedSelection effective = followedSelection ?? FollowedSelection.Any;

        // Validate ownership and explicit named/unnamed selection: town counters never buy goods marked not yours (docs/goods.md).
        if (InventorySlots.IsSlot(sourcePackSlot))
        {
            SlotContents? atSlot = holdings.Held().FirstOrDefault(s => s.Slot == sourcePackSlot && s.Item == item) is { Count: > 0 } occ ? occ : null;
            if (atSlot is null || atSlot.Value.Count < count)
                return new TradeOutcome(false, "It isn't there any more.");
            if (!effective.IsAny && !effective.Matches(holdings.FollowedNameOfSlot(sourcePackSlot)))
                return new TradeOutcome(false, "It isn't there any more.");
            if (IsPackSlotNotYours(sourcePackSlot))
                return new TradeOutcome(false, "The keeper won't buy goods that aren't yours.");
        }
        else
        {
            int ownedCount = CountOwnedInPack(item, effective);
            int totalCount = holdings.Held()
                .Where(s => s.Item == item && effective.Matches(holdings.FollowedNameOfSlot(s.Slot)))
                .Sum(s => s.Count);
            if (totalCount < count)
                return new TradeOutcome(false, $"You don't carry {count} {(effective.FollowedName ?? item.Name.ToLowerInvariant())}.");
            if (ownedCount < count)
                return new TradeOutcome(false, "The keeper won't buy goods that aren't yours.");
        }

        Price price = TradeCatalog.SellPrice(item, count, site, service);
        ulong tillTotal = FrontierCurrency.Money.In(shop.TillHolder.Lots);
        if (FrontierCurrency.Money.Pay(
                price.Total,
                shop.TillThingId,
                shop.TillHolder.Lots,
                PlayerPurseThingId,
                purseHolder.Lots,
                out Unpaid unpaid) is not Goes[] coinMoves)
        {
            string msg = unpaid == Unpaid.NotEnough
                ? tillTotal == 0UL
                    ? "The counter's till is empty; offer a swap instead."
                    : $"The till only holds {FrontierCurrency.Format(tillTotal)}; offer a swap instead."
                : $"The till cannot make change for {FrontierCurrency.Format(price.Total)}; offer a swap instead.";
            return new TradeOutcome(false, msg, price);
        }

        List<Goes> goodsMoves = BuildSellGoodsMoves(shop, item, count, sourcePackSlot, effective);
        if (goodsMoves.Count == 0)
            return new TradeOutcome(false, "It isn't there any more.", price);

        Deal deal = new([.. goodsMoves, .. coinMoves])
        {
            Cause = new Cause("sold", playerActor, shop.PlaceName),
            Asks = (keeperAtCounter is null && closedReason is null)
                ? null
                : () => CounterUnavailableMessage(keeperAtCounter, closedReason),
        };

        if (contents.Do(deal, out Refused? refused) is null)
            return new TradeOutcome(false, DescribeRefusal(refused!.Value, intoPack: false), price);

        CommitTradeMutation();
        string itemName = effective.FollowedName ?? item.Name.ToLowerInvariant();
        return new TradeOutcome(
            true,
            $"Sold {count} {itemName} for {FrontierCurrency.Format(price.Total)} ({price}).",
            price,
            count);
    }

    /// <summary>
    /// Barters / swaps <paramref name="offerCount"/> of <paramref name="offerItem"/> from the player's pack for
    /// <paramref name="buyCount"/> of <paramref name="buyItem"/> from the counter in one atomic <see cref="Deal"/>,
    /// settling any net price difference in coins. Works even on a full pack (weight/slots leave before arriving)
    /// and even when the counter's till is empty if no coin is owed back.
    /// </summary>
    internal TradeOutcome Swap(
        TownSite site,
        string service,
        CatalogItem buyItem,
        int buyCount,
        CatalogItem offerItem,
        int offerCount,
        int offerPackSlot = -1,
        Func<bool>? keeperAtCounter = null,
        Func<string?>? closedReason = null)
    {
        EnsureStarted();
        if (!TradeCatalog.IsShopService(service))
            return new TradeOutcome(false, "That counter does not trade goods.");
        if (buyCount <= 0 || offerCount <= 0)
            return new TradeOutcome(false, "Choose what to trade and what to offer.");

        ShopCounter shop = EnsureShop(site, service);
        SettleFlows(clockHours());

        if (CounterUnavailableMessage(keeperAtCounter, closedReason) is string unavailable)
            return new TradeOutcome(false, unavailable);

        if (ShelfItemCount(shop, buyItem) < buyCount)
            return new TradeOutcome(false, $"The counter doesn't have {buyCount} {buyItem.Name.ToLowerInvariant()}.");

        if (InventorySlots.IsSlot(offerPackSlot))
        {
            SlotContents? atSlot = holdings.Held().FirstOrDefault(s => s.Slot == offerPackSlot && s.Item == offerItem) is { Count: > 0 } occ ? occ : null;
            if (atSlot is null || atSlot.Value.Count < offerCount)
                return new TradeOutcome(false, "What you offered isn't there any more.");
            if (IsPackSlotNotYours(offerPackSlot))
                return new TradeOutcome(false, "The keeper won't accept goods that aren't yours.");
        }
        else
        {
            int ownedCount = CountOwnedInPack(offerItem);
            int totalCount = holdings.Held().Where(s => s.Item == offerItem).Sum(s => s.Count);
            if (totalCount < offerCount)
                return new TradeOutcome(false, $"You don't carry {offerCount} {offerItem.Name.ToLowerInvariant()}.");
            if (ownedCount < offerCount)
                return new TradeOutcome(false, "The keeper won't accept goods that aren't yours.");
        }

        Price buyPrice = TradeCatalog.BuyPrice(buyItem, buyCount, site, service);
        Price offerPrice = TradeCatalog.SellPrice(offerItem, offerCount, site, service);

        List<Goes> parts =
        [
            BuildSellGoodsMove(shop, offerItem, offerCount, offerPackSlot),
            new Goes(shop.ShelfThingId, playerActor, buyItem.DefinitionId, (ulong)buyCount)
            {
                Ends = true,
                WhenShort = $"The counter doesn't have {buyCount} {buyItem.Name.ToLowerInvariant()}.",
            },
        ];

        string coinSummary;
        if (buyPrice.Total > offerPrice.Total)
        {
            ulong diff = buyPrice.Total - offerPrice.Total;
            if (FrontierCurrency.Money.Pay(diff, PlayerPurseThingId, purseHolder.Lots, shop.TillThingId, shop.TillHolder.Lots, out Unpaid unpaid) is not Goes[] pay)
            {
                return new TradeOutcome(false, unpaid == Unpaid.NotEnough
                    ? $"You need {FrontierCurrency.Format(diff)} more to complete that swap."
                    : $"The counter cannot make change for {FrontierCurrency.Format(diff)}.", buyPrice);
            }
            parts.AddRange(pay);
            coinSummary = $"plus {FrontierCurrency.Format(diff)}";
        }
        else if (offerPrice.Total > buyPrice.Total)
        {
            ulong diff = offerPrice.Total - buyPrice.Total;
            if (FrontierCurrency.Money.Pay(diff, shop.TillThingId, shop.TillHolder.Lots, PlayerPurseThingId, purseHolder.Lots, out Unpaid unpaid) is not Goes[] pay)
            {
                return new TradeOutcome(false, unpaid == Unpaid.NotEnough
                    ? $"The till cannot pay the {FrontierCurrency.Format(diff)} difference."
                    : $"The till cannot make change for {FrontierCurrency.Format(diff)}.", buyPrice);
            }
            parts.AddRange(pay);
            coinSummary = $"receiving {FrontierCurrency.Format(diff)} back";
        }
        else
        {
            coinSummary = "even trade";
        }

        Deal deal = new([.. parts])
        {
            Cause = new Cause("swapped", playerActor, shop.PlaceName),
            Asks = (keeperAtCounter is null && closedReason is null)
                ? null
                : () => CounterUnavailableMessage(keeperAtCounter, closedReason),
        };

        if (contents.Do(deal, out Refused? refused) is null)
            return new TradeOutcome(false, DescribeRefusal(refused!.Value, intoPack: true), buyPrice);

        CommitTradeMutation();
        return new TradeOutcome(
            true,
            $"Swapped {offerCount} {offerItem.Name.ToLowerInvariant()} for {buyCount} {buyItem.Name.ToLowerInvariant()} ({coinSummary}).",
            buyPrice,
            buyCount);
    }

    /// <summary>
    /// Takes goods off a shop shelf without paying, marking the arriving stack as stolen/unowned via
    /// <see cref="Ownership"/> and <see cref="ItemMarks"/> so it never merges with honest stacks and
    /// town keepers refuse to buy it back (<c>docs/goods.md</c>).
    /// </summary>
    internal TradeOutcome Steal(TownSite site, string service, CatalogItem item, int count)
    {
        EnsureStarted();
        if (!TradeCatalog.IsShopService(service))
            return new TradeOutcome(false, "Nothing stands on a counter here.");
        if (count <= 0)
            return new TradeOutcome(false, "Choose at least one to take.");

        ShopCounter shop = EnsureShop(site, service);
        SettleFlows(clockHours());

        if (ShelfItemCount(shop, item) < count)
            return new TradeOutcome(false, $"The counter doesn't have {count} {item.Name.ToLowerInvariant()}.");

        Mark stolenMark = new(Owner.Of(shop.ShopKey), Leave.No, playerActor);
        Goes move = new(shop.ShelfThingId, playerActor, item.DefinitionId, (ulong)count)
        {
            With = Leave.No,
            Cause = new Cause(Became.Stolen, playerActor, shop.PlaceName),
            WhenShort = $"The counter doesn't have {count} {item.Name.ToLowerInvariant()}.",
        };
        Deal deal = new(move) { Cause = new Cause(Became.Stolen, playerActor, shop.PlaceName) };

        if (contents.Do(deal, out Refused? refused) is null)
            return new TradeOutcome(false, DescribeRefusal(refused!.Value, intoPack: true));

        // Ensure stolen stack carries the shop owner mark in Holdings.Marks even if moved from fungible shelf stack.
        EnsureStolenMarkApplied(item, count, stolenMark);

        Vector3 counterWorld = new((float)site.Frame.X, (float)site.Frame.Y, (float)site.Frame.Z);
        OnGoodsStolen?.Invoke(shop.ShopKey, shop.PlaceName, counterWorld, item.Name, count);
        CommitTradeMutation();
        return new TradeOutcome(true, $"Took {count} {item.Name.ToLowerInvariant()} without paying (not yours).", null, count);
    }

    /// <summary>
    /// Routes Wandering's welcoming free frontier town road allotments (<c>services.json</c> <c>resupply</c>)
    /// through <see cref="RustyWorlds.Handling.Deal"/> (<c>Party.Nobody → playerActor</c>, <c>AsFarAsItFits = true</c>),
    /// matching <c>docs/goods.md</c> ("What its towns give away is a deal for nothing, with a limit for each visit
    /// and as much of it as fits").
    /// </summary>
    internal int GrantFreeAllotment(CatalogItem item, int wanted)
    {
        EnsureStarted();
        if (wanted <= 0) return 0;

        Goes gift = new(Party.Nobody, playerActor, item.DefinitionId, (ulong)wanted)
        {
            AsFarAsItFits = true,
            Ends = true,
            Cause = new Cause(Became.Given, playerActor, "road allotment"),
        };
        Deal deal = new(gift) { Cause = new Cause(Became.Given, playerActor, "road allotment") };
        if (contents.Do(deal, out _) is not Handover done)
            return 0;

        int moved = (int)done.Count(gift);
        if (moved > 0)
            OnTradeMutated?.Invoke();
        return moved;
    }

    /// <summary>Saves player purse, pack/worn/sled ownership marks, opened shops, and daily restock flows atomically.</summary>
    internal bool SaveNow()
    {
        if (!started) return true;
        TradeSaveSnapshot snapshot = BuildSnapshot();
        if (!slot.Save(snapshot)) return false;
        dirty = false;
        savedMarksRevision = holdings.MarksRevision;
        return true;
    }

    /// <summary>Saves trade state only when modified since last save.</summary>
    internal bool SaveIfUnsaved() => !Unsaved || SaveNow();

    /// <summary>Builds a deterministic <see cref="TradeSaveSnapshot"/> of current purse, marks, shops, and flows.</summary>
    internal TradeSaveSnapshot BuildSnapshot()
    {
        (ulong crowns, ulong silvers, ulong coppers) = ReadCoins(purseContainer);

        List<SavedPackMark> packMarks = [];
        foreach (SlotContents sc in holdings.Held())
        {
            if (sc.Count <= 0) continue;
            Mark mark = holdings.Marks.Of(new StackPlace(holdings.Pack.Owner, InventorySlots.Stack(sc.Slot)));
            if (mark != Mark.None && mark.Of.Group is string group && group.Length > 0)
                packMarks.Add(new SavedPackMark(sc.Slot, group, mark.With ?? Leave.No));
        }

        List<SavedWornMark> wornMarks = [];
        foreach (EquippedItem worn in holdings.Equipped())
        {
            Mark mark = holdings.WornMarkOf(worn.Slot);
            if (mark != Mark.None && mark.Of.Group is string group && group.Length > 0)
                wornMarks.Add(new SavedWornMark(worn.Slot, group, mark.With ?? Leave.No));
        }

        Dictionary<(int Code, string Owner, Leave Leave), int> sledMarkedCounts = [];
        foreach (InventoryStack stack in holdings.Store.View(holdings.Sled.Owner).Stacks)
        {
            if (stack.Quantity == 0 || FrontierCurrency.IsCoin(stack.Definition)) continue;
            Mark mark = holdings.Marks.Of(new StackPlace(holdings.Sled.Owner, stack.Id));
            if (mark == Mark.None || mark.Of.Group is not string group || group.Length == 0) continue;
            CatalogItem item = ItemCatalog.Of(stack.Definition);
            var key = (item.Code, group, mark.With ?? Leave.No);
            sledMarkedCounts[key] = sledMarkedCounts.TryGetValue(key, out int prev) ? prev + (int)stack.Quantity : (int)stack.Quantity;
        }
        List<SavedSledMark> sledMarks =
        [
            .. sledMarkedCounts
                .OrderBy(kv => kv.Key.Code)
                .ThenBy(kv => kv.Key.Owner, StringComparer.Ordinal)
                .ThenBy(kv => (int)kv.Key.Leave)
                .Select(kv => new SavedSledMark(kv.Key.Code, kv.Value, kv.Key.Owner, kv.Key.Leave)),
        ];

        Dictionary<string, SavedShopState> mergedShops = new(savedShops, StringComparer.Ordinal);
        foreach (ShopCounter shop in shops.Values)
        {
            (ulong tc, ulong ts, ulong tp) = ReadCoins(shop.TillContainer);
            List<SavedShopItem> stock = [];
            InventoryView view = holdings.Store.View(shop.ShelfContainer.Owner);
            Dictionary<(int Code, string Owner), int> grouped = [];
            foreach (InventoryStack stack in view.Stacks)
            {
                if (stack.Quantity == 0 || FrontierCurrency.IsCoin(stack.Definition)) continue;
                CatalogItem item = ItemCatalog.Of(stack.Definition);
                Mark mark = holdings.Marks.Of(new StackPlace(shop.ShelfContainer.Owner, stack.Id));
                string owner = mark == Mark.None ? "" : (mark.Of.Group ?? "");
                var key = (item.Code, owner);
                grouped[key] = grouped.TryGetValue(key, out int prev) ? prev + (int)stack.Quantity : (int)stack.Quantity;
            }
            foreach (UniqueInventoryItem u in view.UniqueItems)
            {
                if (FrontierCurrency.IsCoin(u.Definition)) continue;
                CatalogItem item = ItemCatalog.Of(u.Definition);
                Mark mark = holdings.Marks.Of(u.Entity);
                string owner = mark == Mark.None ? "" : (mark.Of.Group ?? "");
                var key = (item.Code, owner);
                grouped[key] = grouped.TryGetValue(key, out int prev) ? prev + 1 : 1;
            }
            foreach (KeyValuePair<(int Code, string Owner), int> kv in grouped.OrderBy(k => k.Key.Code).ThenBy(k => k.Key.Owner, StringComparer.Ordinal))
                stock.Add(new SavedShopItem(kv.Key.Code, kv.Value, kv.Key.Owner));

            mergedShops[shop.ShopKey] = new SavedShopState(shop.ShopKey, tc, ts, tp, stock);
        }

        Dictionary<string, FlowState> mergedFlows = new(savedFlows, StringComparer.Ordinal);
        foreach (FlowState state in flows.Read())
            mergedFlows[state.Name] = state;

        return new TradeSaveSnapshot(
            crowns,
            silvers,
            coppers,
            packMarks,
            [.. mergedShops.Values.OrderBy(s => s.ShopKey, StringComparer.Ordinal)],
            [.. mergedFlows.Values.OrderBy(f => f.Name, StringComparer.Ordinal)],
            wornMarks,
            sledMarks);
    }

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"purse={PurseText} ({PurseCopper} copper) stolenSlots={StolenPackSlotCount()} shops={shops.Count} restore={slot.RestoreOutcome} saves={slot.Saves}");

    /// <summary>Multi-line summary for the Goods &amp; Trade developer menu page.</summary>
    internal string DeveloperGoodsSummary(TownSite? activeSite)
    {
        List<string> lines =
        [
            $"Purse: {PurseText} ({PurseCopper} copper; crowns={PurseCoins.Crowns}, silver={PurseCoins.Silvers}, copper={PurseCoins.Coppers})",
            $"Pack items marked not yours: {StolenPackSlotCount()}",
            $"Active shop counters: {shops.Count} (saved={savedShops.Count})",
        ];

        if (activeSite is not null)
        {
            lines.Add($"Active town: {activeSite.Name} ({activeSite.Settlement.Kind}, {activeSite.Plan.Wealth}, {activeSite.Plan.Fortune})");
            foreach (string service in new[] { TradeCatalog.ProvisionerService, TradeCatalog.ButcherService, TradeCatalog.GoodsService })
            {
                if (!activeSite.ServiceNames.TryGetValue(service, out string? placeName)) continue;
                string key = ShopKeyFor(activeSite.Key, service);
                if (shops.TryGetValue(key, out ShopCounter? shop))
                {
                    ulong till = FrontierCurrency.Money.In(shop.TillHolder.Lots);
                    int stockCount = SnapshotShelfItems(shop).Sum(i => i.Count);
                    Flowed? lastFlow = flows.Last(shop.FlowName);
                    string restock = lastFlow is Flowed lf ? $"last@{lf.At:F1}h (+{lf.Went})" : "pending";
                    lines.Add($"  {service} '{placeName}': till={FrontierCurrency.Format(till)}, stock={stockCount}, restock={restock}");
                }
                else
                {
                    lines.Add($"  {service} '{placeName}': unopened (lazy)");
                }
            }
        }

        return string.Join('\n', lines);
    }

    // --- IOwnerRules ---

    public Owner Around(string thing, in Spot at) => ResolveThingOwner(thing);
    public Owner Away(string thing) => ResolveThingOwner(thing);

    public Leave May(in Asking asking, Verb verb, in Owner owner)
    {
        if (owner.IsNobody) return Leave.Free;
        if (IsPlayerActor(owner.Person) && IsPlayerActor(asking.Who)) return Leave.Free;
        if (ownership.IsTheirs(asking.Who, owner)) return Leave.InTrust;

        // Public/free town props (wells, public boards, town commons, paid inn beds) stay unminded (#13273).
        if (IsPublicOrPaidFree(asking, owner)) return Leave.Free;

        // Unpaid inn beds remain minded until the guest pays for a room.
        if (TryParseInnBedTown(owner.Group, out _)) return Leave.No;

        return verb.Name.ToLowerInvariant() switch
        {
            // Lifting an owned loose object to move it aside is not taking/theft (#13267);
            // TakingWitnesses.CheckCarriedOff handles carrying it past the owner's boundary (#13273).
            "lift" => Leave.Free,
            // Talking, trading, returning, and putting goods back are never minded.
            "talk" or "ask" or "buy" or "sell" or "give" or "put" => Leave.Free,
            // Looking inside a shop counter, stall, or inn crate is permitted; private house containers are minded.
            "inspect" or "search" => IsHouseGroup(owner.Group) ? Leave.No : Leave.Free,
            // Taking owned town goods without leave is minded (Leave.No -> Use.Minded = true, Prevented when witnessed).
            "take" or "break" or "pick" or "kick" or "pry" => Leave.No,
            // Private house doors/containers are minded to open; shop/inn/public fixtures are not.
            "open" => IsHouseGroup(owner.Group) ? Leave.No : Leave.Free,
            _ => Leave.Free,
        };
    }

    public bool IsOf(ActorId who, string group)
    {
        if (string.IsNullOrEmpty(group)) return false;
        if (groupMembers.Contains((who, group))) return true;
        return groupMembershipResolver?.Invoke(who, group) == true;
    }

    public bool IsGone(string group) => false;
    public Owner? After(in Owner owner) => null;

    public string Says(in Owner owner)
    {
        if (owner.IsNobody) return "nobody's";
        if (IsPlayerActor(owner.Person)) return "yours";
        if (owner.Person is ActorId person && ResolveOwnerName?.Invoke(person) is { Length: > 0 } personName)
            return $"{personName}'s";
        if (!string.IsNullOrEmpty(owner.Group))
        {
            if (shops.TryGetValue(owner.Group, out ShopCounter? shop))
                return $"{shop.PlaceName}'s";
            if (groupLabels.TryGetValue(owner.Group, out string? custom))
                return custom;
            if (owner.Group.EndsWith(InnBedSuffix, StringComparison.OrdinalIgnoreCase)
                || owner.Group.EndsWith(InnSuffix, StringComparison.OrdinalIgnoreCase))
                return "the inn's";
            int houseIdx = owner.Group.IndexOf(HouseSegment, StringComparison.OrdinalIgnoreCase);
            if (houseIdx >= 0)
            {
                string houseName = owner.Group[(houseIdx + HouseSegment.Length)..];
                return houseName.Length > 0 ? $"{houseName}'s" : "the house's";
            }
            int slash = owner.Group.LastIndexOf('/');
            return slash >= 0 ? $"{owner.Group[(slash + 1)..]}'s" : $"{owner.Group}'s";
        }
        return "someone's";
    }

    public string Say(string words, string owner) => $"{words} ({owner})";

    public string Say(Verb verb, string words, string whose, bool minded) =>
        Ownership.StealWords(verb, words, whose, minded);

    public string SaysNotYours(ulong total, ulong notTheirs) =>
        total == notTheirs ? "not yours" : string.Create(CultureInfo.InvariantCulture, $"{notTheirs} not yours");

    public bool AreAllAlike(ItemDefinitionId item) => FrontierCurrency.IsCoin(item);

    // --- Ownership classification helpers (#13273) ---

    private bool IsPlayerActor(ActorId? who) =>
        who is ActorId id && (id == playerActor || (worldPlayerActor is ActorId wp && id == wp));

    private bool IsPublicOrPaidFree(in Asking asking, in Owner owner)
    {
        if (owner.Group is string group)
        {
            if (IsPublicGroup(group)) return true;
            if (TryParseInnBedTown(group, out string innTown))
                return HasPaidInnAccess(innTown, asking.Who);
        }

        string thingId = asking.Of.Id;
        if (thingId.StartsWith(WellThingPrefix, StringComparison.OrdinalIgnoreCase)
            || thingId.StartsWith(BoardThingPrefix, StringComparison.OrdinalIgnoreCase)
            || thingId.StartsWith(PublicThingPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    internal static bool IsPublicGroup(string? group) =>
        !string.IsNullOrEmpty(group)
        && (string.Equals(group, PublicOwnerGroup, StringComparison.OrdinalIgnoreCase)
            || group.EndsWith(PublicSuffix, StringComparison.OrdinalIgnoreCase)
            || group.EndsWith(WellSuffix, StringComparison.OrdinalIgnoreCase)
            || group.EndsWith(BoardSuffix, StringComparison.OrdinalIgnoreCase));

    internal static bool IsShopOrInnGroup(string? group)
    {
        if (string.IsNullOrEmpty(group)) return false;
        if (group.EndsWith(InnSuffix, StringComparison.OrdinalIgnoreCase)) return true;
        int slash = group.LastIndexOf('/');
        if (slash < 0 || slash + 1 >= group.Length) return false;
        string service = group[(slash + 1)..];
        return TradeCatalog.IsShopService(service)
            || string.Equals(service, "shop", StringComparison.OrdinalIgnoreCase)
            || string.Equals(service, "stall", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsHouseGroup(string? group) =>
        !string.IsNullOrEmpty(group)
        && (group.Contains(HouseSegment, StringComparison.OrdinalIgnoreCase)
            || group.EndsWith("/house", StringComparison.OrdinalIgnoreCase));

    internal static bool TryParseInnBedTown(string? group, out string townKey)
    {
        if (!string.IsNullOrEmpty(group) && group.EndsWith(InnBedSuffix, StringComparison.OrdinalIgnoreCase))
        {
            townKey = group[..^InnBedSuffix.Length];
            return townKey.Length > 0;
        }
        townKey = string.Empty;
        return false;
    }

    // --- Private helpers ---

    private void EnsureStarted()
    {
        if (!started) Start();
    }

    private Owner ResolveThingOwner(string thing)
    {
        if (thing == PlayerPurseThingId) return Owner.Of(playerActor);
        if (thingToShopKey.TryGetValue(thing, out string? shopKey)) return Owner.Of(shopKey);
        return Owner.Nobody;
    }

    private static string? CounterUnavailableMessage(Func<bool>? keeperAtCounter, Func<string?>? closedReason)
    {
        if (closedReason?.Invoke() is { Length: > 0 } reason)
            return reason;
        if (keeperAtCounter is not null && !keeperAtCounter())
            return "Nobody is at the counter just now.";
        return null;
    }

    private ShopCounter EnsureShop(TownSite site, string service)
    {
        string shopKey = ShopKeyFor(site.Key, service);
        if (shops.TryGetValue(shopKey, out ShopCounter? existing))
            return existing;

        string placeName = site.ServiceNames.TryGetValue(service, out string? named) ? named : service;
        string shelfThingId = $"shop-shelf:{shopKey}";
        string tillThingId = $"shop-till:{shopKey}";
        ulong baseId = ProductIds.TradeShopContainerBase + nextShopContainerOffset;
        nextShopContainerOffset += 2UL;
        Container shelfContainer = new(new EntityId(baseId));
        Container tillContainer = new(new EntityId(baseId + 1UL));
        Owner shopOwner = Owner.Of(shopKey);
        Spot atTown = new(TradePlace, new Vector3((float)site.Frame.X, (float)site.Frame.Y, (float)site.Frame.Z));

        thingToShopKey[shelfThingId] = shopKey;
        thingToShopKey[tillThingId] = shopKey;

        HoldsThings shelfHolder = provenance.RegisterContainer(
            shelfThingId,
            shelfContainer,
            $"{placeName} counter",
            atTown,
            FollowedBindingLocation.ShopShelf,
            takesIn: true,
            isList: true,
            owner: shopOwner);
        HoldsThings tillHolder = provenance.RegisterContainer(
            tillThingId,
            tillContainer,
            $"{placeName} till",
            atTown,
            FollowedBindingLocation.WorldContainer,
            takesIn: true,
            isList: false,
            owner: shopOwner);

        ShopCounter shop = new()
        {
            ShopKey = shopKey,
            TownKey = site.Key,
            TownName = site.Name,
            Service = service,
            PlaceName = placeName,
            SettlementKind = site.Settlement.Kind,
            Wealth = site.Plan.Wealth,
            Fortune = site.Plan.Fortune,
            ShelfThingId = shelfThingId,
            TillThingId = tillThingId,
            ShelfContainer = shelfContainer,
            TillContainer = tillContainer,
            ShelfHolder = shelfHolder,
            TillHolder = tillHolder,
            FlowName = $"restock:{shopKey}",
        };

        shops[shopKey] = shop;

        if (savedShops.TryGetValue(shopKey, out SavedShopState? restored))
        {
            RestoreShopContents(shop, restored);
        }
        else
        {
            PopulateFreshShop(shop);
        }

        RegisterShopRestockFlow(shop);
        return shop;
    }

    private void PopulateFreshShop(ShopCounter shop)
    {
        IReadOnlyList<ShopStockLine> stock = TradeCatalog.BaseStock(shop.Service, shop.SettlementKind, shop.Wealth);
        List<InventoryStack> shelfStacks = new(stock.Count);
        int seq = 0;
        foreach (ShopStockLine line in stock)
        {
            if (line.TargetCount <= 0) continue;
            for (int left = line.TargetCount; left > 0;)
            {
                int chunk = (int)Math.Min((ulong)left, line.Item.MaxStack);
                shelfStacks.Add(new InventoryStack(InventoryStackId.Parse($"shelf.{++seq}"), line.Item.DefinitionId, (ulong)chunk));
                left -= chunk;
            }
        }
        ReplaceContainer(shop.ShelfContainer, new ContainerContents(shelfStacks, []));

        ulong openingTill = TradeCatalog.InitialTillCopper(shop.SettlementKind, shop.Wealth, shop.Fortune);
        (ulong c, ulong s, ulong p) = FrontierCurrency.DecomposeForTill(openingTill);
        RestoreCoinContainer(shop.TillContainer, c, s, p, $"till.{shop.ShopKey}");
    }

    private void RestoreShopContents(ShopCounter shop, SavedShopState saved)
    {
        List<InventoryStack> shelfStacks = new(saved.Stock.Count);
        List<(InventoryStackId Id, Mark Mark)> stackMarks = [];
        int seq = 0;
        foreach (SavedShopItem entry in saved.Stock)
        {
            if (entry.Count <= 0 || !ItemCatalog.TryFind(entry.ItemCode, out CatalogItem item)) continue;
            for (int left = entry.Count; left > 0;)
            {
                int chunk = (int)Math.Min((ulong)left, item.MaxStack);
                InventoryStackId stackId = InventoryStackId.Parse($"shelf.{++seq}");
                shelfStacks.Add(new InventoryStack(stackId, item.DefinitionId, (ulong)chunk));
                if (!string.IsNullOrEmpty(entry.OwnerGroup))
                    stackMarks.Add((stackId, new Mark(Owner.Of(entry.OwnerGroup), Leave.InTrust, null)));
                left -= chunk;
            }
        }

        provenance.RestoreContainerWithFollowedNames(shop.ShelfThingId, shop.ShelfContainer, shelfStacks, stackMarks);

        RestoreCoinContainer(shop.TillContainer, saved.TillCrowns, saved.TillSilvers, saved.TillCoppers, $"till.{shop.ShopKey}");
    }

    private void RegisterShopRestockFlow(ShopCounter shop)
    {
        if (shop.FlowRegistered) return;
        shop.FlowRegistered = true;

        IReadOnlyList<ShopStockLine> baseStock = TradeCatalog.BaseStock(shop.Service, shop.SettlementKind, shop.Wealth);
        ulong minDailyTill = TradeCatalog.MinimumDailyTillCopper(shop.SettlementKind, shop.Wealth, shop.Fortune);
        double now = clockHours();
        savedFlows.TryGetValue(shop.FlowName, out FlowState? restoredFlow);

        Flow restock = new(
            shop.FlowName,
            Flow.EachDay(TradeCatalog.DailyRestockHour, day: 24d),
            _ =>
            {
                OnShopRestocked?.Invoke(shop.ShopKey);
                return NeedsRestock(shop, baseStock, minDailyTill) ? 1UL : 0UL;
            },
            _ => BuildRestockDeal(shop, baseStock, minDailyTill));

        flows.Add(restock, now, restoredFlow);
    }

    private bool NeedsRestock(ShopCounter shop, IReadOnlyList<ShopStockLine> baseStock, ulong minDailyTill)
    {
        foreach (ShopStockLine line in baseStock)
        {
            if (ShelfItemCount(shop, line.Item) < line.TargetCount)
                return true;
        }
        return FrontierCurrency.Money.In(shop.TillHolder.Lots) < minDailyTill;
    }

    /// <summary>
    /// Builds one atomic daily restock <see cref="Deal"/> that tops up each base stock line up to its
    /// target count (never clearing player-sold goods already on the shelf) and restores a minimum till
    /// float if the till ran dry (never removing earned coins above minimum).
    /// </summary>
    private Deal BuildRestockDeal(ShopCounter shop, IReadOnlyList<ShopStockLine> baseStock, ulong minDailyTill)
    {
        List<Goes> parts = [];
        foreach (ShopStockLine line in baseStock)
        {
            int current = ShelfItemCount(shop, line.Item);
            if (current < line.TargetCount)
            {
                int needed = line.TargetCount - current;
                parts.Add(new Goes(Party.Nobody, shop.ShelfThingId, line.Item.DefinitionId, (ulong)needed)
                {
                    AsFarAsItFits = true,
                });
            }
        }

        ulong tillNow = FrontierCurrency.Money.In(shop.TillHolder.Lots);
        if (tillNow < minDailyTill)
        {
            (ulong c, ulong s, ulong p) = FrontierCurrency.DecomposeForTill(minDailyTill - tillNow);
            if (c > 0) parts.Add(new Goes(Party.Nobody, shop.TillThingId, FrontierCurrency.CrownId, c));
            if (s > 0) parts.Add(new Goes(Party.Nobody, shop.TillThingId, FrontierCurrency.SilverId, s));
            if (p > 0) parts.Add(new Goes(Party.Nobody, shop.TillThingId, FrontierCurrency.CopperId, p));
        }

        return new Deal([.. parts]) { Cause = new Cause("restocked") };
    }

    private List<Goes> BuildSellGoodsMoves(ShopCounter shop, CatalogItem item, int count, int sourcePackSlot, FollowedSelection selection)
    {
        if (InventorySlots.IsSlot(sourcePackSlot))
        {
            InventoryStackId stackId = InventorySlots.Stack(sourcePackSlot);
            Lot? match = playerPackHolder.Lots.FirstOrDefault(l => l.Stack == stackId && l.Item == item.DefinitionId);
            if (match is Lot lot && lot.Count >= (ulong)count && selection.Matches(LotFollowedName(lot)))
            {
                return
                [
                    new Goes(playerActor, shop.ShelfThingId, new Portion(lot, (ulong)count))
                    {
                        Ends = true,
                        WhenShort = $"You don't carry {count} {item.Name.ToLowerInvariant()} in that slot.",
                    },
                ];
            }
            return [];
        }

        if (!selection.IsAny)
        {
            List<Goes> moves = [];
            ulong remaining = (ulong)count;
            foreach (Lot lot in playerPackHolder.Lots)
            {
                if (remaining == 0) break;
                if (lot.Item != item.DefinitionId || lot.Count == 0) continue;
                if (lot.Stack is InventoryStackId sid && IsPackSlotNotYours(InventorySlots.SlotOf(sid))) continue;
                if (!selection.Matches(LotFollowedName(lot))) continue;
                ulong take = Math.Min(remaining, lot.Count);
                moves.Add(new Goes(playerActor, shop.ShelfThingId, new Portion(lot, take))
                {
                    Ends = true,
                    WhenShort = $"You don't carry {count} {(selection.FollowedName ?? item.Name.ToLowerInvariant())}.",
                });
                remaining -= take;
            }
            return remaining == 0 ? moves : [];
        }

        return
        [
            new Goes(playerActor, shop.ShelfThingId, item.DefinitionId, (ulong)count)
            {
                Ends = true,
                WhenShort = $"You don't carry {count} {item.Name.ToLowerInvariant()}.",
            },
        ];
    }

    private Goes BuildSellGoodsMove(ShopCounter shop, CatalogItem item, int count, int sourcePackSlot) =>
        BuildSellGoodsMoves(shop, item, count, sourcePackSlot, FollowedSelection.Any).FirstOrDefault()
        ?? new Goes(playerActor, shop.ShelfThingId, item.DefinitionId, (ulong)count)
        {
            Ends = true,
            WhenShort = $"You don't carry {count} {item.Name.ToLowerInvariant()}.",
        };

    private void EnsureStolenMarkApplied(CatalogItem item, int count, Mark stolenMark)
    {
        // Contents.Do already marks via Ownership when Leave.No is given; verify the arriving stack is marked.
        int marked = 0;
        InventoryView view = holdings.Store.View(holdings.Pack.Owner);
        foreach (InventoryStack stack in view.Stacks)
        {
            if (stack.Definition != item.DefinitionId) continue;
            Mark existing = holdings.Marks.Of(new StackPlace(holdings.Pack.Owner, stack.Id));
            if (existing != Mark.None && !ownership.IsTheirs(playerActor, existing.Of))
                marked += (int)stack.Quantity;
        }
        if (marked >= count) return;

        foreach (InventoryStack stack in view.Stacks.OrderByDescending(s => InventorySlots.SlotOf(s.Id)))
        {
            if (stack.Definition != item.DefinitionId) continue;
            StackPlace place = new(holdings.Pack.Owner, stack.Id);
            if (holdings.Marks.Of(place) == Mark.None)
            {
                holdings.Marks.Set(place, stolenMark);
                break;
            }
        }
    }

    private void RestoreFromSave()
    {
        ClearRuntimeShops();
        savedShops.Clear();
        savedFlows.Clear();

        if (slot.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: TradeSaveSnapshot restored })
        {
            RestoreCoinContainer(purseContainer, restored.PurseCrowns, restored.PurseSilvers, restored.PurseCoppers, "purse");
            ClearAllPackMarks();
            holdings.ClearWornMarks();
            InventoryView packView = holdings.Store.View(holdings.Pack.Owner);
            HashSet<InventoryStackId> presentStacks = [.. packView.Stacks.Select(s => s.Id)];
            foreach (SavedPackMark mark in restored.PackMarks)
            {
                InventoryStackId stackId = InventorySlots.Stack(mark.Slot);
                if (presentStacks.Contains(stackId))
                    holdings.Marks.Set(new StackPlace(holdings.Pack.Owner, stackId), new Mark(Owner.Of(mark.OwnerGroup), mark.Leave, playerActor));
            }
            if (restored.WornMarks is not null)
            {
                foreach (SavedWornMark wornMark in restored.WornMarks)
                {
                    if (holdings.Worn.ContainsKey(wornMark.Slot))
                        holdings.SetWornMark(wornMark.Slot, new Mark(Owner.Of(wornMark.OwnerGroup), wornMark.Leave, playerActor));
                }
            }
            if (restored.SledMarks is { Count: > 0 })
            {
                List<(CatalogItem Item, int Count, Mark Mark)> sledToRestore = [];
                foreach (SavedSledMark sm in restored.SledMarks)
                {
                    if (ItemCatalog.TryFind(sm.ItemCode, out CatalogItem item) && sm.Count > 0)
                        sledToRestore.Add((item, sm.Count, new Mark(Owner.Of(sm.OwnerGroup), sm.Leave, playerActor)));
                }
                if (sledToRestore.Count > 0)
                    holdings.ApplyRestoredSledMarks(sledToRestore);
            }
            foreach (SavedShopState shop in restored.Shops)
                savedShops[shop.ShopKey] = shop;
            foreach (FlowState flow in restored.Flows)
                savedFlows[flow.Name] = flow;
            dirty = false;
            savedMarksRevision = holdings.MarksRevision;
        }
        else
        {
            RestorePurse(FrontierCurrency.StartingPurseCopper);
            dirty = false;
            savedMarksRevision = holdings.MarksRevision;
        }
    }

    private void RestorePurse(ulong copper)
    {
        (ulong c, ulong s, ulong p) = FrontierCurrency.Decompose(copper);
        RestoreCoinContainer(purseContainer, c, s, p, "purse");
    }

    private void RestoreCoinContainer(Container container, ulong crowns, ulong silvers, ulong coppers, string prefix)
    {
        string safePrefix = SanitizePrefix(prefix);
        InventoryStack[] stacks = FrontierCurrency.BuildStacks(crowns, silvers, coppers, safePrefix);
        ReplaceContainer(container, new ContainerContents(stacks, []));
    }

    private void ReplaceContainer(Container container, ContainerContents next)
    {
        if (holdings.Store.TryGetInventory(container.Owner, out _))
            holdings.Containers.Retire(container);
        holdings.Containers.Restore(container, next, []);
    }

    private void ClearRuntimeShops()
    {
        foreach (ShopCounter shop in shops.Values)
        {
            if (shop.FlowRegistered) flows.Remove(shop.FlowName);
            provenance.RetireContainer(shop.ShelfThingId, shop.ShelfContainer);
            provenance.RetireContainer(shop.TillThingId, shop.TillContainer);
        }
        shops.Clear();
        thingToShopKey.Clear();
    }

    private void ClearAllPackMarks()
    {
        for (int s = 0; s < InventorySlots.Count; s++)
            holdings.Marks.Set(new StackPlace(holdings.Pack.Owner, InventorySlots.Stack(s)), Mark.None);
    }

    private void CommitTradeMutation()
    {
        dirty = true;
        holdings.SaveIfUnsaved();
        SaveNow();
        OnTradeMutated?.Invoke();
    }

    private string? LotFollowedName(in Lot lot) =>
        lot.Unique is EntityId uid
            ? holdings.Histories.NameOf(uid)
            : lot.Stack is InventoryStackId sid
                ? holdings.Histories.NameOf(new StackPlace(lot.In, sid))
                : null;

    private bool TryFindFollowedShelfLot(ShopCounter shop, CatalogItem item, string followedName, out Lot found)
    {
        foreach (Lot lot in shop.ShelfHolder.Lots)
        {
            if (ItemCatalog.Of(lot.Item) != item) continue;
            if (string.Equals(LotFollowedName(lot), followedName, StringComparison.Ordinal))
            {
                found = lot;
                return true;
            }
        }
        found = default;
        return false;
    }

    /// <summary>Snapshot of live followed items sitting on <paramref name="site"/>'s <paramref name="service"/> counter shelf (#13247).</summary>
    internal IReadOnlyList<(CatalogItem Item, string Name)> SnapshotFollowedShelfItems(TownSite site, string service)
    {
        EnsureStarted();
        if (!TradeCatalog.IsShopService(service)) return [];
        ShopCounter shop = EnsureShop(site, service);
        List<(CatalogItem, string)> result = [];
        InventoryView view = holdings.Store.View(shop.ShelfContainer.Owner);
        foreach (InventoryStack stack in view.Stacks)
        {
            if (holdings.Histories.NameOf(new StackPlace(shop.ShelfContainer.Owner, stack.Id)) is string name)
                result.Add((ItemCatalog.Of(stack.Definition), name));
        }
        foreach (UniqueInventoryItem u in view.UniqueItems)
        {
            if (holdings.Histories.NameOf(u.Entity) is string name)
                result.Add((ItemCatalog.Of(u.Definition), name));
        }
        return result;
    }

    private (ulong Crowns, ulong Silvers, ulong Coppers) ReadCoins(Container container)
    {
        if (!holdings.Store.TryGetInventory(container.Owner, out _))
            return (0UL, 0UL, 0UL);
        ulong crowns = 0, silvers = 0, coppers = 0;
        foreach (InventoryStack stack in holdings.Store.View(container.Owner).Stacks)
        {
            if (stack.Definition == FrontierCurrency.CrownId) crowns += stack.Quantity;
            else if (stack.Definition == FrontierCurrency.SilverId) silvers += stack.Quantity;
            else if (stack.Definition == FrontierCurrency.CopperId) coppers += stack.Quantity;
        }
        return (crowns, silvers, coppers);
    }

    private int ShelfItemCount(ShopCounter shop, CatalogItem item)
    {
        int total = 0;
        InventoryView view = holdings.Store.View(shop.ShelfContainer.Owner);
        foreach (InventoryStack stack in view.Stacks)
        {
            if (stack.Definition == item.DefinitionId) total += (int)stack.Quantity;
        }
        foreach (UniqueInventoryItem u in view.UniqueItems)
        {
            if (ItemCatalog.Of(u.Definition) == item) total++;
        }
        return total;
    }

    private bool TryFindShelfLot(ShopCounter shop, CatalogItem item, FollowedSelection selection, out Lot found)
    {
        Lot? namedFallback = null;
        foreach (Lot lot in shop.ShelfHolder.Lots)
        {
            if (lot.Item != item.DefinitionId || lot.Count == 0) continue;
            string? name = LotFollowedName(lot);
            if (!selection.Matches(name)) continue;
            if (name is null || selection.FollowedName is not null)
            {
                found = lot;
                return true;
            }
            namedFallback ??= lot;
        }
        if (namedFallback is Lot fallback)
        {
            found = fallback;
            return true;
        }
        found = default;
        return false;
    }

    private List<(Lot Lot, ulong Take)> CollectShelfLots(ShopCounter shop, CatalogItem item, ulong needed, FollowedSelection selection, out int totalAvailable)
    {
        List<(Lot Lot, ulong Take)> result = [];
        totalAvailable = 0;
        ulong left = needed;
        foreach (Lot lot in shop.ShelfHolder.Lots)
        {
            if (lot.Item != item.DefinitionId || lot.Count == 0) continue;
            if (!selection.Matches(LotFollowedName(lot))) continue;
            totalAvailable += (int)lot.Count;
            if (left > 0)
            {
                ulong take = Math.Min(left, lot.Count);
                result.Add((lot, take));
                left -= take;
            }
        }
        return result;
    }

    private List<ItemCount> SnapshotShelfItems(ShopCounter shop)
    {
        Dictionary<CatalogItem, int> counts = [];
        InventoryView view = holdings.Store.View(shop.ShelfContainer.Owner);
        foreach (InventoryStack stack in view.Stacks)
        {
            if (stack.Quantity == 0 || FrontierCurrency.IsCoin(stack.Definition)) continue;
            CatalogItem item = ItemCatalog.Of(stack.Definition);
            counts[item] = counts.TryGetValue(item, out int prev) ? prev + (int)stack.Quantity : (int)stack.Quantity;
        }
        foreach (UniqueInventoryItem u in view.UniqueItems)
        {
            if (FrontierCurrency.IsCoin(u.Definition)) continue;
            CatalogItem item = ItemCatalog.Of(u.Definition);
            counts[item] = counts.TryGetValue(item, out int prev) ? prev + 1 : 1;
        }
        return [.. counts.OrderBy(kv => kv.Key.Code).Select(kv => new ItemCount(kv.Key, kv.Value))];
    }

    private int CountOwnedInPack(CatalogItem item, FollowedSelection selection = default)
    {
        int owned = 0;
        foreach (SlotContents sc in holdings.Held())
        {
            if (sc.Item == item && sc.Count > 0 && !IsPackSlotNotYours(sc.Slot)
                && selection.Matches(holdings.FollowedNameOfSlot(sc.Slot)))
                owned += sc.Count;
        }
        return owned;
    }

    private static string DescribeRefusal(in Refused refused, bool intoPack)
    {
        if (!string.IsNullOrEmpty(refused.Said)) return refused.Said;
        return refused.Stop switch
        {
            ContainerStop.Limit => intoPack ? "Your pack is too heavy." : "There is no room on the counter.",
            ContainerStop.Slots => intoPack ? "There is no free slot in your pack." : "There is no room on the counter.",
            ContainerStop.SourceShort => "Not enough to complete that trade.",
            _ => "That trade cannot be made right now.",
        };
    }

    private static string SanitizePrefix(string raw)
    {
        char[] chars = new char[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            char ch = char.ToLowerInvariant(raw[i]);
            chars[i] = (ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '-' or '_') ? ch : '_';
        }
        return new string(chars);
    }
}
