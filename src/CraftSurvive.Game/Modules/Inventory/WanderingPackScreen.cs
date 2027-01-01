using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actions;
using CraftSurvive.Game.Modules.Things;
using CraftSurvive.Game.Modules.Towns;
using CraftSurvive.Game.Modules.Trading;
using CraftSurvive.Game.Modules.World;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Containers;
using RustyWorlds.Handling;
using RustyWorlds.Hotbars;
using RustyWorlds.Places;
using RustyWorlds.Playing;
using RustyWorlds.Presentation;
using RustyWorlds.Walking;

namespace CraftSurvive.Game.Modules.Inventory;

/// <summary>
/// Wandering's shared Pack &amp; Hotbar screen controller backed by Rusty Worlds'
/// <see cref="Search"/>, <see cref="Gear"/>, <see cref="Wearing"/>, <see cref="PackLayout"/>,
/// <see cref="PackFilter"/>, <see cref="PackPage"/>, <see cref="Arranging"/>, and <see cref="HotbarPage"/>
/// (<c>docs/screens.md</c>, #13110).
/// <para>
/// Keeps <see cref="Holdings"/>, <see cref="InventoryModule"/>, <see cref="PlayerActionModule"/>, and
/// <see cref="WorldThingsModule"/> as the single gameplay truth owners while exposing a live,
/// zero-drift Worlds screen mirror with 2×3 worn gear places, carry-capacity swap validation (#11804),
/// category filters, carry/sled load bars, two-sided Sled &amp; world-container transfers, Pack sort
/// (leaving hotbar slots 0..8 untouched), and drag-to-hotbar arrangement.
/// </para>
/// </summary>
internal sealed class WanderingPackScreen :
    IPackWords,
    IWearRules,
    IGearRules,
    IPackUseRules,
    IContentRules,
    IUseRules,
    IActorMaker<object, object>,
    IRosterRules,
    IDisposable
{
    internal const string SledThingId = "sled";
    internal const string WorldContainerReadOnlyId = "container-ro";
    internal const string WorldContainerWritableId = "container-rw";
    internal const string ShopCounterThingId = "shop-counter";
    internal const int PackColumns = InventorySlots.HotbarSlots;
    internal const int PackPlaceCount = InventorySlots.Count;

    private const string ScreenPlace = "pack-screen";
    private const string PlayerThingId = "player";
    private const float ContainerReachMetres = 5.0f;
    private static readonly BodySize ScreenBody = new(0.35f, 1.8f);
    private static readonly Shape SideThingShape = new(new Extent(new(-0.5f, 0f, -0.5f), new(0.5f, 1.2f, 0.5f))) { Reach = 6.0f };
    private static readonly IBarrierRules OpenScreenRules = new ScreenBarrierRules();

    // Equipment classifications & slot ids matching Wandering's 6 wearable slots (#11804).
    private static readonly ItemClassificationId HeadClass = ItemClassificationId.Parse("head");
    private static readonly ItemClassificationId BodyClass = ItemClassificationId.Parse("body");
    private static readonly ItemClassificationId HandsClass = ItemClassificationId.Parse("hands");
    private static readonly ItemClassificationId FeetClass = ItemClassificationId.Parse("feet");
    private static readonly ItemClassificationId MainHandClass = ItemClassificationId.Parse("main-hand");
    private static readonly ItemClassificationId OffHandClass = ItemClassificationId.Parse("off-hand");

    private static readonly EquipmentSlotId HeadSlotId = EquipmentSlotId.Parse("head");
    private static readonly EquipmentSlotId BodySlotId = EquipmentSlotId.Parse("body");
    private static readonly EquipmentSlotId HandsSlotId = EquipmentSlotId.Parse("hands");
    private static readonly EquipmentSlotId FeetSlotId = EquipmentSlotId.Parse("feet");
    private static readonly EquipmentSlotId MainHandSlotId = EquipmentSlotId.Parse("main-hand");
    private static readonly EquipmentSlotId OffHandSlotId = EquipmentSlotId.Parse("off-hand");

    private static readonly EquipmentSlotDefinition[] EquipmentDefinitions =
    [
        new(HeadSlotId, [HeadClass]),
        new(BodySlotId, [BodyClass]),
        new(HandsSlotId, [HandsClass]),
        new(FeetSlotId, [FeetClass]),
        new(MainHandSlotId, [MainHandClass]),
        new(OffHandSlotId, [OffHandClass]),
    ];

    private static readonly GearPlace[] GearPlaces =
    [
        new(HeadSlotId, "Head", 0, 0),
        new(BodySlotId, "Body", 1, 0),
        new(HandsSlotId, "Hands", 0, 1),
        new(FeetSlotId, "Feet", 1, 1),
        new(MainHandSlotId, "Main hand", 0, 2),
        new(OffHandSlotId, "Off hand", 1, 2),
    ];

    private static readonly Dictionary<ItemDefinitionId, ItemDefinition> MirrorDefinitions = BuildMirrorDefinitions();

    // Pack verbs offered on items in the pack & gear places.
    internal static readonly Verb SearchVerb = new("search", "Looks inside.");
    internal static readonly Verb WearVerb = new("wear", "Equips wearable gear.") { Portions = true };
    internal static readonly Verb TakeOffVerb = new("take-off", "Unequips worn gear into your pack.") { Portions = true };
    internal static readonly Verb EatVerb = new("eat", "Eats food from your pack.") { Portions = true, OneAtATime = true };
    internal static readonly Verb BandageVerb = new("bandage", "Applies a bandage from your pack.") { Portions = true, OneAtATime = true };
    internal static readonly Verb PlaceTorchVerb = new("place-torch", "Places a torch.") { Portions = true, OneAtATime = true };
    internal static readonly Verb DropVerb = new("drop", "Drops items onto the ground in a bag you can pick up again.") { Portions = true };

    private static readonly IReadOnlyList<Verb> AllPackVerbs = [WearVerb, TakeOffVerb, EatVerb, BandageVerb, PlaceTorchVerb];

    private static readonly PackFilter[] PackFilters =
    [
        new("Supplies", static lot => ItemCatalog.Of(lot.Item).Use is ItemUse.Food or ItemUse.Healing),
        new("Light & Gear", static lot => ItemCatalog.Of(lot.Item).Use is ItemUse.Light or ItemUse.Equipment),
        new("Materials", static lot => ItemCatalog.Of(lot.Item).Use == ItemUse.None),
    ];

    private readonly ISpatialService spatial;
    private readonly Func<SpatialSession> currentSession;
    private readonly Holdings holdings;
    private readonly InventoryModule inventory;
    private readonly PlayerActionModule actions;
    private readonly WorldThingsModule? worldThings;
    private readonly WanderingTradeModule? trade;
    private readonly Func<bool> isSledNear;
    private readonly Func<Vector3> playerWorldFeet;
    private readonly Func<bool> onController;
    private readonly Func<int, string> hotbarKeyLabel;
    private readonly Action? onChanged;

    private readonly EntityStore screenStore = new();
    private readonly InventoryStore mirrorInventory = new();
    private readonly ItemMarks mirrorMarks = new();
    private readonly ItemContainers mirrorContainers;
    private readonly MirrorPackContainer mirrorPack;
    private readonly Container mirrorSled;
    private readonly Container mirrorWorldReadOnly;
    private readonly Container mirrorWorldWritable;
    private readonly Container mirrorShopCounter;
    private readonly PackLayout packLayout;

    private readonly Ledger<object, object> ledger;
    private readonly Roster roster;
    private readonly ActorId playerActor;
    private readonly RustyWorlds.Handling.Things screenThings;
    private readonly Contents screenContents;
    private readonly RustyWorlds.Handling.People screenPeople;
    private readonly HoldsThings playerPack;
    private readonly HoldsThings sledHolder;
    private readonly HoldsThings worldReadOnlyHolder;
    private readonly HoldsThings worldWritableHolder;
    private readonly HoldsThings shopCounterHolder;
    private readonly Wearing wearing;
    private readonly Gear gear;
    private readonly PackUses packUses;

    private readonly PackPage packPage;
    private readonly HotbarPage hotbarPage;

    // Stable entity IDs per (slot, itemCode) and (equipSlot, itemCode) so Lot.Key stays stable across redraws
    // and changes immediately if the item in a slot changes (#12779).
    private readonly Dictionary<(int Slot, int ItemCode), EntityId> packUniqueIds = [];
    private readonly Dictionary<(EquipmentSlot Slot, int ItemCode), EntityId> wornUniqueIds = [];
    private readonly Dictionary<EntityId, int> uniqueToPackSlot = [];
    private readonly Dictionary<EntityId, EquipmentSlot> uniqueToEquipSlot = [];
    private readonly Dictionary<EntityId, CatalogItem> uniqueToCatalog = [];
    private readonly Dictionary<EntityId, string> mirrorUniqueNames = [];
    private readonly Dictionary<StackPlace, string> mirrorStackNames = [];
    private readonly Dictionary<StackPlace, LotRef> mirrorWorldStackRefs = [];
    private readonly Dictionary<EntityId, LotRef> mirrorWorldUniqueRefs = [];
    private readonly List<string> warnings = [];

    private SpatialSession? boundSession;
    private Uses screenUses = null!;
    private Pointing screenPointing = null!;
    private UseKey screenUseKey = null!;
    private Search search = null!;
    private RustyWorlds.Playing.Actions screenActions = null!;
    private UseActions screenUseActions = null!;
    private PackPlaces screenPackPlaces = null!;
    private Hotbar mirrorHotbar = null!;
    private Arranging arranging = null!;

    private string? activeWorldContainerId;
    private string activeWorldContainerTitle = "Container";
    private bool activeWorldContainerTakesIn;
    private LotRef? activeWorldContainerWholeRef;
    private long pendingWorldUseId;
    private UseOutcome? lastWorldUseOutcome;
    private bool worldUseSubmittedInCall;
    private TownSite? activeShopSite;
    private string? activeShopService;
    private string activeShopTitle = "Counter";
    private Func<bool>? activeShopKeeperAtCounter;
    private Func<string?>? activeShopClosedReason;
    private string lastSaid = string.Empty;
    private bool truthMutatedInCall;
    private bool disposed;

    // Change-tracking watermark for zero-work idle syncs (keeps KeptPart revision steady on cursor moves).
    private (ulong StoreRev, ulong WornRev, long HotbarRev, ulong MarksRev, ulong HistoriesRev, ulong PurseCopper, string? OpenId, int OpenHash) syncedWatermark =
        (ulong.MaxValue, ulong.MaxValue, -1L, ulong.MaxValue, ulong.MaxValue, ulong.MaxValue, null, 0);

    internal WanderingPackScreen(
        ISpatialService spatial,
        Func<SpatialSession> currentSession,
        Holdings holdings,
        InventoryModule inventory,
        PlayerActionModule actions,
        WorldThingsModule? worldThings,
        Func<bool> isSledNear,
        Func<Vector3> playerWorldFeet,
        Func<bool>? onController = null,
        Func<int, string>? hotbarKeyLabel = null,
        Action? onChanged = null,
        WanderingTradeModule? trade = null)
    {
        this.spatial = spatial ?? throw new ArgumentNullException(nameof(spatial));
        this.currentSession = currentSession ?? throw new ArgumentNullException(nameof(currentSession));
        this.holdings = holdings ?? throw new ArgumentNullException(nameof(holdings));
        this.inventory = inventory ?? throw new ArgumentNullException(nameof(inventory));
        this.actions = actions ?? throw new ArgumentNullException(nameof(actions));
        this.worldThings = worldThings;
        this.trade = trade;
        this.isSledNear = isSledNear ?? throw new ArgumentNullException(nameof(isSledNear));
        this.playerWorldFeet = playerWorldFeet ?? throw new ArgumentNullException(nameof(playerWorldFeet));
        this.onController = onController ?? (() => false);
        this.hotbarKeyLabel = hotbarKeyLabel ?? (place => place.ToString(CultureInfo.InvariantCulture));
        this.onChanged = onChanged;

        screenStore.Register(EngineComponentTypes.Transform);
        mirrorContainers = new ItemContainers(mirrorInventory, id => MirrorDefinitions[id], marks: mirrorMarks);

        EntityId packOwner = screenStore.Create();
        EntityId sledOwner = screenStore.Create();
        EntityId worldRoOwner = screenStore.Create();
        EntityId worldRwOwner = screenStore.Create();
        EntityId shopOwner = screenStore.Create();
        mirrorPack = new MirrorPackContainer(packOwner);
        mirrorSled = new Container(sledOwner);
        mirrorWorldReadOnly = new Container(worldRoOwner);
        mirrorWorldWritable = new Container(worldRwOwner);
        mirrorShopCounter = new Container(shopOwner);
        packLayout = new PackLayout(PackColumns, PackPlaceCount) { SortsFrom = InventorySlots.HotbarSlots };

        ledger = new Ledger<object, object>(this);
        roster = new Roster(screenStore, ledger, this, now: 0d);
        ActorOrigin playerOrigin = ActorOrigin.Seeded(ScreenPlace, PlayerThingId);
        roster.Belong(ScreenPlace, [new(playerOrigin, new Spot(ScreenPlace, Vector3.Zero))]);
        roster.Step(0d);
        playerActor = ledger.Know(playerOrigin);

        screenThings = new RustyWorlds.Handling.Things(screenStore, this, warnings.Add);
        screenContents = new Contents(screenThings, ledger, roster, mirrorContainers, this)
        {
            Drop = new Use(DropVerb, "Drop"),
        };
        screenPeople = new RustyWorlds.Handling.People(roster, ScreenBody, _ => PlayerThingId);

        wearing = new Wearing(screenContents, this);
        gear = new Gear(wearing, this);
        packUses = new PackUses(screenContents, this);

        playerPack = new HoldsThings(screenContents, mirrorPack, playerActor) { Layout = packLayout };
        if (roster.TryGet(playerActor, out Actor? playerStanding) && playerStanding is not null)
        {
            // Give packUses before playerPack so Eat/Apply/Place/Wear appear before Drop as default double-click action.
            playerStanding.Give(packUses);
            playerStanding.Give(playerPack);
        }

        sledHolder = new HoldsThings(screenContents)
        {
            Look = new Use(SearchVerb, "Look on the sled"),
            IsList = true,
            TakesIn = true,
            KnownAtOnce = true,
        };
        worldReadOnlyHolder = new HoldsThings(screenContents)
        {
            Look = new Use(SearchVerb, "Look inside"),
            IsList = true,
            TakesIn = false,
            KnownAtOnce = true,
        };
        worldWritableHolder = new HoldsThings(screenContents)
        {
            Look = new Use(SearchVerb, "Look inside"),
            IsList = true,
            TakesIn = true,
            KnownAtOnce = true,
        };
        shopCounterHolder = new HoldsThings(screenContents)
        {
            Look = new Use(SearchVerb, "Browse counter"),
            IsList = true,
            TakesIn = true,
            KnownAtOnce = true,
        };

        Spot atOrigin = new(ScreenPlace, Vector3.Zero);
        screenThings.Add(SledThingId, in atOrigin, SideThingShape, actor => actor.Give(sledHolder));
        screenThings.Add(WorldContainerReadOnlyId, in atOrigin, SideThingShape, actor => actor.Give(worldReadOnlyHolder));
        screenThings.Add(WorldContainerWritableId, in atOrigin, SideThingShape, actor => actor.Give(worldWritableHolder));
        screenThings.Add(ShopCounterThingId, in atOrigin, SideThingShape, actor => actor.Give(shopCounterHolder));

        packPage = new PackPage(this);
        hotbarPage = new HotbarPage();
    }

    private static bool IsWorldContainerShowing(string? showing) =>
        showing == WorldContainerReadOnlyId || showing == WorldContainerWritableId;

    /// <summary>True when the shared Pack screen is open.</summary>
    internal bool IsOpen => search is { IsOpen: true };

    /// <summary>True when the shared Hotbar arranging overlay is actively taking focus/keys.</summary>
    internal bool IsArrangingHotbar => arranging is { IsOpen: true };

    /// <summary>Which secondary container is currently open beside the pack (<c>"sled"</c>, a world container id, a shop key, or null).</summary>
    internal string? OpenContainerId => search is not { IsOpen: true } ? null
        : search.Showing == SledThingId ? SledThingId
        : search.Showing == ShopCounterThingId && activeShopSite is not null && activeShopService is not null
            ? WanderingTradeModule.ShopKeyFor(activeShopSite.Key, activeShopService)
        : IsWorldContainerShowing(search.Showing) ? activeWorldContainerId
        : null;

    /// <summary>Underlying <see cref="RustyWorlds.Handling.Search"/> instance (for tests and inspection).</summary>
    internal Search Search { get { EnsureReady(); return search; } }

    /// <summary>Underlying <see cref="RustyWorlds.Hotbars.Arranging"/> instance (for tests and inspection).</summary>
    internal Arranging Arranging { get { EnsureReady(); return arranging; } }

    /// <summary>Underlying <see cref="PackPage"/> instance (for tests and inspection).</summary>
    internal PackPage Page => packPage;

    /// <summary>Underlying <see cref="HotbarPage"/> instance (for tests and inspection).</summary>
    internal HotbarPage HotbarUiPage => hotbarPage;

    /// <summary>Latest player-facing status or refusal sentence shown on the Pack screen.</summary>
    internal string LastSaid => lastSaid;

    /// <summary>Active pending <see cref="UseBridge"/> request id submitted from the Pack screen, or 0 when idle (#13417).</summary>
    internal long PendingWorldUseId => pendingWorldUseId;

    /// <summary>True while a world-container transfer submitted from the Pack screen is pending in live <see cref="Uses"/> (#13417).</summary>
    internal bool HasPendingWorldUse =>
        pendingWorldUseId > 0
        && worldThings is not null
        && worldThings.Bridge.TryGet(pendingWorldUseId, out UseOutcome current)
        && current.Status == UseStatus.Pending;

    /// <summary>Most recent <see cref="UseOutcome"/> returned or settled by <see cref="WorldThingsModule.Bridge"/> for a Pack screen action (#13417).</summary>
    internal UseOutcome? LastWorldUseOutcome => lastWorldUseOutcome;

    /// <summary>Explicitly cancels any currently pending world-container use submitted from the Pack screen (#13417).</summary>
    internal bool CancelPendingWorldUse()
    {
        if (pendingWorldUseId <= 0 || worldThings is null) return false;
        return worldThings.Bridge.Cancel(pendingWorldUseId);
    }

    /// <summary>Resolves the projected live world <see cref="LotRef"/> bound to a displayed mirror container lot (#13417).</summary>
    internal bool TryGetProjectedWorldLotRef(in Lot mirrorLot, out LotRef reference)
    {
        if (mirrorLot.Unique is EntityId uid && mirrorWorldUniqueRefs.TryGetValue(uid, out reference))
            return true;
        if (mirrorLot.Stack is InventoryStackId sid && mirrorWorldStackRefs.TryGetValue(new StackPlace(mirrorLot.In, sid), out reference))
            return true;
        reference = default;
        return false;
    }

    /// <summary>Opens the player's own Pack &amp; Worn Gear screen.</summary>
    internal Refusal? OpenPack()
    {
        EnsureReady();
        lastSaid = string.Empty;
        activeWorldContainerId = null;
        ClearActiveShop();
        if (search.IsOpen && search.Showing is not null)
            search.Close();
        SyncFromTruth(force: true);
        Refusal? refusal = search.ShowPack();
        if (refusal is not null) lastSaid = refusal.Why;
        onChanged?.Invoke();
        return refusal;
    }

    /// <summary>Opens the two-sided Pack screen with Sled Cargo on the left side.</summary>
    internal Refusal? OpenSled()
    {
        EnsureReady();
        lastSaid = string.Empty;
        if (!isSledNear())
        {
            lastSaid = "Stand beside the sled to transfer cargo.";
            Refusal? packRefusal = OpenPack();
            return packRefusal ?? new Refusal(RefusalKind.AgainstTheRules, lastSaid);
        }

        activeWorldContainerId = null;
        ClearActiveShop();
        SyncFromTruth(force: true);
        Refusal? refusal = screenUses.Begin(playerActor, SledThingId, SearchVerb.Name);
        if (refusal is not null) lastSaid = refusal.Why;
        else search.Update();
        onChanged?.Invoke();
        return refusal;
    }

    /// <summary>Opens the two-sided Pack screen with a town shop counter on the left side (#13113, #13422).</summary>
    internal Refusal? OpenShop(TownSite site, string service, Func<bool>? keeperAtCounter = null, Func<string?>? closedReason = null)
    {
        EnsureReady();
        lastSaid = string.Empty;
        if (trade is null || !trade.TryGetShopInfo(site, service, out ShopCounterInfo info))
        {
            lastSaid = "That counter does not trade goods.";
            return new Refusal(RefusalKind.AgainstTheRules, lastSaid);
        }

        if (ShopUnavailableReason(keeperAtCounter, closedReason) is string unavailable)
        {
            lastSaid = unavailable;
            return new Refusal(RefusalKind.AgainstTheRules, lastSaid);
        }

        activeWorldContainerId = null;
        activeShopSite = site;
        activeShopService = service;
        activeShopTitle = $"{info.PlaceName} — Counter";
        activeShopKeeperAtCounter = keeperAtCounter;
        activeShopClosedReason = closedReason;
        SyncFromTruth(force: true);
        Refusal? refusal = screenUses.Begin(playerActor, ShopCounterThingId, SearchVerb.Name);
        if (refusal is not null)
        {
            ClearActiveShop();
            lastSaid = refusal.Why;
        }
        else
        {
            search.Update();
        }
        onChanged?.Invoke();
        return refusal;
    }

    /// <summary>Opens the two-sided Pack screen with a world cache, chest, or ground bag on the left side.</summary>
    internal Refusal? OpenWorldContainer(string containerId)
    {
        EnsureReady();
        lastSaid = string.Empty;
        if (worldThings is null || !worldThings.TryGetContainerInfo(containerId, out WorldThingsModule.WorldContainerInfo info))
        {
            lastSaid = "It isn't there any more.";
            return new Refusal(RefusalKind.Changed, lastSaid);
        }

        ClearActiveShop();
        activeWorldContainerId = info.Id;
        activeWorldContainerTitle = info.Title;
        activeWorldContainerTakesIn = info.TakesIn;
        string thingId = info.TakesIn ? WorldContainerWritableId : WorldContainerReadOnlyId;
        SyncFromTruth(force: true);
        Refusal? refusal = screenUses.Begin(playerActor, thingId, SearchVerb.Name);
        if (refusal is not null)
        {
            activeWorldContainerId = null;
            lastSaid = refusal.Why;
        }
        else
        {
            search.Update();
        }
        onChanged?.Invoke();
        return refusal;
    }

    /// <summary>True when the currently open world container belongs to someone else and taking from it is minded (#13418).</summary>
    internal bool IsOpenContainerMinded => worldThings?.IsContainerOwned(activeWorldContainerId) == true;

    /// <summary>Closes any open secondary side (Sled, shop counter, or world container) while keeping the Pack open.</summary>
    internal void CloseOpenSide()
    {
        if (search is null) return;
        activeWorldContainerId = null;
        ClearActiveShop();
        if (search.IsOpen && search.Showing is not null)
        {
            search.Close();
            SyncFromTruth(force: true);
            search.ShowPack();
            onChanged?.Invoke();
        }
    }

    /// <summary>Closes both Pack and Hotbar arranging screens and drops any held item.</summary>
    internal void Close()
    {
        activeWorldContainerId = null;
        ClearActiveShop();
        lastSaid = string.Empty;
        if (arranging is { IsOpen: true }) arranging.Close();
        if (search is { IsOpen: true }) search.Close();
        onChanged?.Invoke();
    }

    private void ClearActiveShop()
    {
        activeShopSite = null;
        activeShopService = null;
        activeShopTitle = "Counter";
        activeShopKeeperAtCounter = null;
        activeShopClosedReason = null;
    }

    /// <summary>
    /// Synchronizes live truth and checks reach for any open secondary side (Sled or world container).
    /// Call on every update (live play and paused Player Menu) before publishing projection.
    /// </summary>
    internal void Update()
    {
        if (disposed || search is null) return;
        if (!search.IsOpen && !arranging.IsOpen) return;

        EnsureReady();

        if (search.Showing == SledThingId && !isSledNear())
        {
            lastSaid = "Moved too far from the sled.";
            CloseOpenSide();
            return;
        }

        if (IsWorldContainerShowing(search.Showing))
        {
            if (activeWorldContainerId is null
                || worldThings is null
                || !worldThings.IsContainerWithinReach(activeWorldContainerId, playerWorldFeet(), ContainerReachMetres)
                || !worldThings.TryGetContainerInfo(activeWorldContainerId, out _))
            {
                lastSaid = "Moved too far away.";
                CloseOpenSide();
                return;
            }
        }

        if (search.Showing == ShopCounterThingId)
        {
            if (trade is null || activeShopSite is null || activeShopService is null)
            {
                CloseOpenSide();
                return;
            }
            if (ShopUnavailableReason(activeShopKeeperAtCounter, activeShopClosedReason) is string unavailable)
            {
                lastSaid = unavailable;
                CloseOpenSide();
                return;
            }
        }

        if (pendingWorldUseId > 0 && worldThings is not null
            && worldThings.Bridge.TryGet(pendingWorldUseId, out UseOutcome polled) && polled.IsDone)
        {
            HandlePendingWorldUseComplete(polled);
        }

        if (SyncFromTruth(force: false))
        {
            search.Update();
            arranging.Update();
            onChanged?.Invoke();
        }
    }

    /// <summary>
    /// Processes incoming <c>worlds.pack</c> and <c>worlds.hotbar</c> product payload intents.
    /// Returns true if any player action (not just revision acks) ran.
    /// </summary>
    internal bool HandleInput(ReadOnlySpan<ProductInputEvent> input)
    {
        if (disposed) return false;
        bool anyHandled = false;
        bool anyRevisionAck = false;

        for (int i = 0; i < input.Length; i++)
        {
            ProductInputEvent ev = input[i];
            if (ev.ValueKind != InputValueKind.ProductPayload) continue;

            if (PackPage.Intent.Matches(ev))
            {
                EnsureReady();
                SyncFromTruth(force: false);
                bool wasOpen = search.IsOpen;
                bool wasCarrying = search.Carried is not null;
                List<SlotContents> beforeSlots = SnapshotMirrorPackSlots();
                Dictionary<int, Mark> beforeMarks = SnapshotMirrorPackMarks();
                truthMutatedInCall = false;
                worldUseSubmittedInCall = false;

                bool acted = packPage.Do(search, ev, out Refusal? refused);
                if (!acted)
                {
                    anyRevisionAck = true;
                    continue;
                }

                anyHandled = true;
                if (refused is not null)
                {
                    lastSaid = refused.Why;
                    if (search.Showing == ShopCounterThingId
                        && ShopUnavailableReason(activeShopKeeperAtCounter, activeShopClosedReason) is string closedNow)
                    {
                        lastSaid = closedNow;
                        CloseOpenSide();
                    }
                }
                else if (!truthMutatedInCall)
                {
                    if (!wasOpen && search.IsOpen)
                    {
                        lastSaid = string.Empty;
                        SyncFromTruth(force: true);
                        search.Update();
                    }
                    else if (wasOpen && !search.IsOpen)
                    {
                        lastSaid = string.Empty;
                        activeWorldContainerId = null;
                        ClearActiveShop();
                        arranging.Close();
                    }
                    else if (!SlotsEqual(beforeSlots, SnapshotMirrorPackSlots())
                        || !MarksEqual(beforeMarks, SnapshotMirrorPackMarks()))
                    {
                        CommitPackMirrorToHoldings("moved stack");
                    }
                    else if (wasCarrying && search.Carried is null && !worldUseSubmittedInCall)
                    {
                        lastSaid = string.Empty;
                    }
                }
                else
                {
                    SyncFromTruth(force: true);
                    if (search.IsOpen) search.Update();
                    EnsureOpenWorldContainerStillExists();
                }
            }
            else if (HotbarPage.Intent.Matches(ev))
            {
                EnsureReady();
                SyncFromTruth(force: false);
                bool wasArrangingOpen = arranging.IsOpen;
                bool wasArrangingCarrying = arranging.Carried is not null;
                List<SlotContents> beforeSlots = SnapshotMirrorPackSlots();
                Dictionary<int, Mark> beforeMarks = SnapshotMirrorPackMarks();
                Dictionary<int, Asked> bindingsBefore = CaptureMirrorHotbarExplicitBindings();

                bool acted = hotbarPage.Do(arranging, ev, out Refusal? refused);
                if (!acted)
                {
                    anyRevisionAck = true;
                    continue;
                }

                anyHandled = true;
                if (refused is not null)
                {
                    lastSaid = refused.Why;
                    if (search.Showing == ShopCounterThingId
                        && ShopUnavailableReason(activeShopKeeperAtCounter, activeShopClosedReason) is string closedNow)
                    {
                        lastSaid = closedNow;
                        CloseOpenSide();
                    }
                }
                else
                {
                    bool packMoved = !SlotsEqual(beforeSlots, SnapshotMirrorPackSlots())
                        || !MarksEqual(beforeMarks, SnapshotMirrorPackMarks());
                    Dictionary<int, Asked> bindingsAfter = CaptureMirrorHotbarExplicitBindings();
                    bool bindingsChanged = !BindingsEqual(bindingsBefore, bindingsAfter);
                    if (packMoved)
                        CommitPackMirrorToHoldings("arranged hotbar");
                    if (bindingsChanged)
                        actions.ApplyExplicitBindings(bindingsAfter);
                    if (packMoved || bindingsChanged)
                    {
                        lastSaid = string.Empty;
                        SyncFromTruth(force: true);
                        if (search.IsOpen) search.Update();
                        arranging.Update();
                    }
                    else if ((wasArrangingOpen && !arranging.IsOpen) || (wasArrangingCarrying && arranging.Carried is null))
                    {
                        lastSaid = string.Empty;
                    }
                }
            }
        }

        if (anyHandled || anyRevisionAck)
            onChanged?.Invoke();

        return anyHandled;
    }

    /// <summary>
    /// Handles keyboard &amp; controller pack navigation actions routed through <see cref="PlayerActionKind.PackNav"/> (#13110).
    /// Returns a refusal string when an action cannot be completed, or null on success.
    /// </summary>
    internal string? HandlePackNav(Actions.PlayerAction action)
    {
        EnsureReady();
        SyncFromTruth(force: false);
        string op = action.Name;
        string? refusal = null;

        switch (op)
        {
            case "open-sled":
                refusal = OpenSled()?.Why;
                return refusal;

            case "close-open":
                CloseOpenSide();
                return null;

            case "open-pack":
                refusal = OpenPack()?.Why;
                return refusal;

            case "arrange-open":
                if (!search.IsOpen) OpenPack();
                arranging.Open();
                onChanged?.Invoke();
                return null;

            case "arrange-bind":
                if (!search.IsOpen) OpenPack();
                if (!actions.TryResolveBindSpec(action.Other, out Asked bindAsked, out _))
                {
                    lastSaid = "Choose a formula, action, or technique to bind.";
                    onChanged?.Invoke();
                    return lastSaid;
                }
                arranging.Take(bindAsked);
                lastSaid = string.Empty;
                onChanged?.Invoke();
                return null;
        }

        if (!search.IsOpen && !arranging.IsOpen)
            return null;

        if (arranging.IsOpen)
        {
            List<SlotContents> beforeSlots = SnapshotMirrorPackSlots();
            Dictionary<int, Mark> beforeMarks = SnapshotMirrorPackMarks();
            Dictionary<int, Asked> bindingsBefore = CaptureMirrorHotbarExplicitBindings();

            switch (op)
            {
                case "go":
                    arranging.Go(action.Size1, action.Size2);
                    break;
                case "pick":
                    refusal = arranging.PickUp()?.Why;
                    break;
                case "empty":
                    refusal = arranging.Empty()?.Why;
                    break;
                case "back":
                    arranging.Back();
                    break;
            }

            if (refusal is not null)
            {
                lastSaid = refusal;
            }
            else
            {
                bool packMoved = !SlotsEqual(beforeSlots, SnapshotMirrorPackSlots())
                    || !MarksEqual(beforeMarks, SnapshotMirrorPackMarks());
                Dictionary<int, Asked> bindingsAfter = CaptureMirrorHotbarExplicitBindings();
                bool bindingsChanged = !BindingsEqual(bindingsBefore, bindingsAfter);
                if (packMoved) CommitPackMirrorToHoldings("arranged hotbar");
                if (bindingsChanged) actions.ApplyExplicitBindings(bindingsAfter);
                if (packMoved || bindingsChanged)
                {
                    lastSaid = string.Empty;
                    SyncFromTruth(force: true);
                    if (search.IsOpen) search.Update();
                    arranging.Update();
                }
            }

            onChanged?.Invoke();
            return refusal;
        }

        List<SlotContents> packBefore = SnapshotMirrorPackSlots();
        Dictionary<int, Mark> marksBefore = SnapshotMirrorPackMarks();
        truthMutatedInCall = false;
        worldUseSubmittedInCall = false;

        switch (op)
        {
            case "go":
                search.Go(action.Size1, action.Size2);
                break;
            case "turn":
                search.Turn();
                break;
            case "pick":
                refusal = search.PickUp(half: action.Count > 0)?.Why;
                break;
            case "use":
                refusal = search.Do()?.Why;
                break;
            case "another":
                search.Another(action.Count == 0 ? 1 : action.Count);
                break;
            case "filter":
                search.NextFilter(action.Count == 0 ? 1 : action.Count);
                break;
            case "sort":
                refusal = search.Sort()?.Why;
                break;
            case "more":
                search.More(action.Count == 0 ? 1 : action.Count);
                break;
            case "to-hotbar":
                refusal = arranging.Take()?.Why;
                break;
            case "back":
                search.Back();
                break;
            default:
                return $"Unknown pack action '{op}'.";
        }

        if (refusal is not null)
        {
            lastSaid = refusal;
        }
        else if (truthMutatedInCall)
        {
            SyncFromTruth(force: true);
            if (search.IsOpen) search.Update();
            EnsureOpenWorldContainerStillExists();
        }
        else if (!SlotsEqual(packBefore, SnapshotMirrorPackSlots()) || !MarksEqual(marksBefore, SnapshotMirrorPackMarks()))
        {
            CommitPackMirrorToHoldings(op == "sort" ? "sorted pack" : "moved stack");
        }

        onChanged?.Invoke();
        return refusal;
    }

    /// <summary>Writes <c>worldsPack</c> into the product's <see cref="Rusty.Engine.UiValueBuilder"/>.</summary>
    internal uint WritePack(Rusty.Engine.UiValueBuilder values)
    {
        if (disposed || search is not { IsOpen: true })
            return packPage.Write(values, null);

        string said = lastSaid.Length > 0 ? lastSaid : (search.Stayed ?? string.Empty);
        return packPage.Write(values, search, said, PackKeysHelp());
    }

    /// <summary>Writes <c>worldsHotbar</c> into the product's <see cref="Rusty.Engine.UiValueBuilder"/>.</summary>
    internal uint WriteHotbar(Rusty.Engine.UiValueBuilder values)
    {
        if (disposed || arranging is null)
            return hotbarPage.Write(values, null, shows: false, static (_, place) => place.ToString(CultureInfo.InvariantCulture));

        bool show = search is { IsOpen: true };
        string said = arranging.IsOpen ? (lastSaid.Length > 0 ? lastSaid : arranging.Said) : string.Empty;
        string keys = arranging.IsOpen ? HotbarKeysHelp() : string.Empty;
        return hotbarPage.Write(values, arranging, shows: show, (_, place) => hotbarKeyLabel(place), said, keys);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        screenStore.Dispose();
    }

    // --- IPackWords ---

    public string Title(Search _, bool own)
    {
        if (own) return "Your pack";
        if (search.Showing == SledThingId) return "On the sled";
        if (search.Showing == ShopCounterThingId) return activeShopTitle;
        if (IsWorldContainerShowing(search.Showing)) return activeWorldContainerTitle;
        return "Container";
    }

    public string Call(in SearchLine line) =>
        MirrorFollowedNameOf(line.Lot) ?? ItemCatalog.Of(line.Lot.Item).Name;

    public string? Picture(in SearchLine line) => PictureForItem(ItemCatalog.Of(line.Lot.Item));

    internal static string PictureForItem(CatalogItem item) => $"pictures/{item.Id}.png";

    public string About(in SearchLine line)
    {
        CatalogItem item = ItemCatalog.Of(line.Lot.Item);
        string baseAbout = BaseAbout(item, line.Lot.Count);

        if (search.Showing == ShopCounterThingId && activeShopSite is not null && activeShopService is not null)
        {
            bool onShopSide = false;
            foreach (Lot shopLot in shopCounterHolder.Lots)
            {
                if (shopLot.Is(line.Lot)) { onShopSide = true; break; }
            }
            if (onShopSide)
            {
                RustyWorlds.Trading.Price unitBuy = TradeCatalog.BuyPrice(item, 1, activeShopSite, activeShopService);
                string tag = line.Lot.Count > 1
                    ? $"Buy {FrontierCurrency.Format(unitBuy.Total)} ea"
                    : $"Buy {FrontierCurrency.Format(unitBuy.Total)}";
                return $"{tag} · {baseAbout}";
            }

            int slot = SlotOfMirrorLot(line.Lot);
            if (trade is not null && InventorySlots.IsSlot(slot) && trade.IsPackSlotNotYours(slot))
                return $"Not yours (can't sell) · {baseAbout}";

            RustyWorlds.Trading.Price unitSell = TradeCatalog.SellPrice(item, 1, activeShopSite, activeShopService);
            string sellTag = line.Lot.Count > 1
                ? $"Sell {FrontierCurrency.Format(unitSell.Total)} ea"
                : $"Sell {FrontierCurrency.Format(unitSell.Total)}";
            return $"{sellTag} · {baseAbout}";
        }

        if (trade is not null)
        {
            Mark lotMark = MirrorMarkOf(line.Lot);
            if (trade.IsMarkNotYours(lotMark))
                return $"Not yours · {baseAbout}";
        }

        return baseAbout;
    }

    private static string BaseAbout(CatalogItem item, ulong count)
    {
        if (item.Gear is GearProfile profile)
        {
            List<string> parts = [];
            if (profile.Armour > 0) parts.Add($"Armour +{profile.Armour}");
            if (profile.GuardBonus > 0) parts.Add($"Guard +{profile.GuardBonus}");
            if (profile.Warmth > 0d) parts.Add(string.Create(CultureInfo.InvariantCulture, $"Warmth +{Math.Round(profile.Warmth * 100d)}%"));
            if (profile.Waterproof > 0d) parts.Add(string.Create(CultureInfo.InvariantCulture, $"Waterproof +{Math.Round(profile.Waterproof * 100d)}%"));
            if (profile.WeaponId.Length > 0) parts.Add("Weapon");
            if (parts.Count > 0) return string.Join(" · ", parts);
        }

        return item.Use switch
        {
            ItemUse.Food => string.Create(CultureInfo.InvariantCulture, $"Food +{item.Value:0} · load {item.CarryCost * count}"),
            ItemUse.Healing => string.Create(CultureInfo.InvariantCulture, $"Heals +{item.Value:0} · load {item.CarryCost * count}"),
            ItemUse.Light => string.Create(CultureInfo.InvariantCulture, $"Light · load {item.CarryCost * count}"),
            _ => string.Create(CultureInfo.InvariantCulture, $"Load {item.CarryCost * count}"),
        };
    }

    public string Holds(Search _, bool own)
    {
        if (own)
        {
            return trade is not null
                ? string.Create(CultureInfo.InvariantCulture, $"{holdings.PackLoad} / {ItemCatalog.CarryLimit} · {trade.PurseText}")
                : string.Create(CultureInfo.InvariantCulture, $"{holdings.PackLoad} / {ItemCatalog.CarryLimit}");
        }
        if (search.Showing == SledThingId) return string.Create(CultureInfo.InvariantCulture, $"{holdings.SledLoad} / {ItemCatalog.SledLimit}");
        if (search.Showing == ShopCounterThingId && trade is not null && activeShopSite is not null && activeShopService is not null
            && trade.TryGetShopInfo(activeShopSite, activeShopService, out ShopCounterInfo shopInfo))
        {
            return $"Till {FrontierCurrency.Format(shopInfo.TillCopper)} · Purse {trade.PurseText}";
        }
        if (IsWorldContainerShowing(search.Showing) && activeWorldContainerId is not null
            && worldThings is not null && worldThings.TryGetContainerInfo(activeWorldContainerId, out WorldThingsModule.WorldContainerInfo info))
        {
            int total = info.Items.Sum(i => i.Count);
            return total == 1 ? "1 item" : string.Create(CultureInfo.InvariantCulture, $"{total} items");
        }
        return string.Empty;
    }

    public (double Has, double Most)? Load(Search _, bool own)
    {
        if (own) return (holdings.PackLoad, ItemCatalog.CarryLimit);
        if (search.Showing == SledThingId) return (holdings.SledLoad, ItemCatalog.SledLimit);
        return null;
    }

    public string Mark(Search _, bool own, int place) =>
        own && InventorySlots.IsHotbar(place) ? (place + 1).ToString(CultureInfo.InvariantCulture) : string.Empty;

    public IReadOnlyList<string> Wears(Search _)
    {
        EquipmentTotals totals = inventory.Totals;
        string armourLine = totals.GuardBonus > 0
            ? string.Create(CultureInfo.InvariantCulture, $"Armour {totals.Armour} (+{totals.GuardBonus} guard)")
            : string.Create(CultureInfo.InvariantCulture, $"Armour {totals.Armour}");
        string weaponName = holdings.Worn.TryGetValue(EquipmentSlot.MainHand, out CatalogItem? weapon)
            ? weapon.Name
            : "Unarmed";
        return
        [
            armourLine,
            string.Create(CultureInfo.InvariantCulture, $"Warmth {Math.Round(totals.Warmth * 100d)}%"),
            string.Create(CultureInfo.InvariantCulture, $"Waterproof {Math.Round(totals.Waterproof * 100d)}%"),
            $"Weapon {weaponName}",
        ];
    }

    public string Sort(Search _, bool own) => own ? "Sort pack" : string.Empty;

    // --- IWearRules & IGearRules ---

    public IReadOnlyList<EquipmentSlotDefinition> PlacesOf(ActorId who) => EquipmentDefinitions;

    IReadOnlyList<GearPlace> IGearRules.Places => GearPlaces;

    Verb? IGearRules.PutsOn(in Lot lot) => ItemCatalog.Of(lot.Item).IsWearable ? WearVerb : null;

    Verb IGearRules.TakesOff => TakeOffVerb;

    string? IWearRules.WhyNot(ActorId who, in Lot lot)
    {
        CatalogItem item = ItemCatalog.Of(lot.Item);
        if (item.Gear is null) return "That cannot be worn.";
        return InventorySlots.CanEquip(holdings.Worn, holdings.PackLoad, new SlotContents(0, item, 1))
            ? null
            : "Pack is too heavy to swap out what you wear.";
    }

    // Leave WhyNotOff null on IWearRules so Wearing.WhyNot permits weight-neutral swaps at 120/120;
    // standalone TakeOff checks CanFitLoadDelta directly in Offer and Do (#11804).
    string? IWearRules.WhyNotOff(ActorId who, in Lot lot) => null;

    // --- IPackUseRules ---

    IReadOnlyList<Verb> IPackUseRules.Verbs => AllPackVerbs;

    void IPackUseRules.Offer(in Asking asking, in Lot lot, List<Use> into)
    {
        CatalogItem item = ItemCatalog.Of(lot.Item);
        bool isWorn = wearing.IsWorn(lot);

        if (isWorn)
        {
            string? offWhy = !InventorySlots.CanFitLoadDelta(holdings.PackLoad, 0UL, item.CarryCost)
                ? "Your pack is too heavy to take that off."
                : wearing.WhyNotOff(lot) is Refused refused ? screenContents.Say(asking, refused) : null;
            into.Add(new Use(TakeOffVerb, "Take off") { WhyNot = offWhy });
            return;
        }

        if (item.IsWearable)
        {
            string? onWhy = wearing.WhyNot(lot, asking.What?.Worn) is Refused refused
                ? (refused.Said ?? screenContents.Say(asking, refused))
                : null;
            string verbLabel = item.Gear?.Slot is EquipmentSlot.MainHand or EquipmentSlot.OffHand ? "Wield" : "Equip";
            into.Add(new Use(WearVerb, verbLabel) { WhyNot = onWhy });
        }
        else if (item.Use == ItemUse.Food)
        {
            int slot = SlotOfMirrorLot(lot);
            string? foodWhy = actions.PackUses.WouldRefuse(item, slot)?.Why;
            into.Add(new Use(EatVerb, $"Eat {item.Name}") { WhyNot = foodWhy });
        }
        else if (item.Use == ItemUse.Healing)
        {
            int slot = SlotOfMirrorLot(lot);
            string? healWhy = actions.PackUses.WouldRefuse(item, slot)?.Why;
            into.Add(new Use(BandageVerb, $"Apply {item.Name}") { WhyNot = healWhy });
        }
        else if (item.Use == ItemUse.Light)
        {
            int slot = SlotOfMirrorLot(lot);
            string? torchWhy = actions.PackUses.WouldRefuse(item, slot)?.Why;
            into.Add(new Use(PlaceTorchVerb, "Place torch") { WhyNot = torchWhy });
        }
    }

    string? IPackUseRules.Do(in Asking asking, Verb verb, in Lot lot, ulong many)
    {
        CatalogItem item = ItemCatalog.Of(lot.Item);

        if (verb == WearVerb)
        {
            int slot = SlotOfMirrorLot(lot);
            if (!InventorySlots.IsSlot(slot)) return "It isn't there any more.";
            EquipmentSlot? target = asking.What?.Worn is EquipmentSlotId id ? ToEquipmentSlot(id) : null;
            long refusedBefore = inventory.Refused;
            string outcome = inventory.Equip(slot, target);
            if (inventory.Refused > refusedBefore)
            {
                lastSaid = outcome;
                return outcome;
            }
            truthMutatedInCall = true;
            lastSaid = outcome;
            return null;
        }

        if (verb == TakeOffVerb)
        {
            if (lot.Unique is not EntityId unique || !uniqueToEquipSlot.TryGetValue(unique, out EquipmentSlot equipSlot))
                return "You aren't wearing it.";
            if (!InventorySlots.CanFitLoadDelta(holdings.PackLoad, 0UL, item.CarryCost))
            {
                lastSaid = "Your pack is too heavy to take that off.";
                return lastSaid;
            }
            int targetSlot = asking.What?.Onto is int onto && InventorySlots.IsSlot(onto) ? onto : -1;
            long refusedBefore = inventory.Refused;
            string outcome = inventory.Unequip(equipSlot, targetSlot, out _, inventory.ReservedHotbarSlots?.Invoke());
            if (inventory.Refused > refusedBefore)
            {
                lastSaid = outcome;
                return outcome;
            }
            truthMutatedInCall = true;
            lastSaid = outcome;
            return null;
        }

        if (verb == EatVerb || verb == BandageVerb)
        {
            int slot = SlotOfMirrorLot(lot);
            long refusedBefore = inventory.Refused;
            string outcome = inventory.Use(item.Id, slot);
            if (inventory.Refused > refusedBefore)
            {
                lastSaid = outcome;
                return outcome;
            }
            truthMutatedInCall = true;
            lastSaid = outcome;
            return null;
        }

        if (verb == PlaceTorchVerb)
        {
            int slot = SlotOfMirrorLot(lot);
            PackUseResult result = actions.PackUses.Use(item, slot);
            if (!result.Succeeded)
            {
                lastSaid = result.Outcome;
                return result.Outcome;
            }
            truthMutatedInCall = true;
            lastSaid = result.Outcome;
            return null;
        }

        return $"Cannot '{verb.Name}' {item.Name}.";
    }

    // Truth owners (InventoryModule / WanderingPackUses) already consume items in Holdings;
    // SyncFromTruth refreshes mirrorInventory cleanly afterward.
    bool IPackUseRules.UsesUp(Verb verb, in Lot lot) => false;

    // --- IContentRules ---

    public Container Make(EntityId owner, string thing) => thing switch
    {
        SledThingId => mirrorSled,
        WorldContainerReadOnlyId => mirrorWorldReadOnly,
        WorldContainerWritableId => mirrorWorldWritable,
        ShopCounterThingId => mirrorShopCounter,
        _ => new Container(owner),
    };
    public string Write(Container container) => string.Empty;
    public void Read(Container container, string written) { }
    public void Gone(IReadOnlyList<EntityId> items) { }
    public string Call(in Lot lot) => ItemCatalog.Of(lot.Item).Id;
    public int Compare(in Lot left, in Lot right)
    {
        CatalogItem a = ItemCatalog.Of(left.Item);
        CatalogItem b = ItemCatalog.Of(right.Item);
        int cat = SortCategoryOrder(a.Use).CompareTo(SortCategoryOrder(b.Use));
        return cat != 0 ? cat : a.Code.CompareTo(b.Code);
    }
    public string? KindOf(in Lot lot) => ItemCatalog.Of(lot.Item).Use.ToString();
    public string Why(in Asking asking, ContainerStop stop, bool intoPack) => stop switch
    {
        ContainerStop.Slots => intoPack ? "There is no free slot in your pack." : "There is no room there.",
        ContainerStop.Limit => intoPack ? "Your pack is too heavy." : "It is full.",
        _ => stop.ToString(),
    };

    // --- IUseRules ---

    public float Reach(ActorId who, Actor actor) => 8.0f;

    public void Told(in Used used) => search?.Told(in used);

    public void Warn(string what) => warnings.Add(what);

    // --- IActorMaker<object, object> & IRosterRules ---

    public void Make(ActorId who, Actor actor, ActorOrigin origin, object? kept, object? notes) =>
        actor.Add(new Body(ScreenBody));

    public object? Read(ActorId who, Actor actor, ActorOrigin origin) => null;

    public Ground GroundAt(in Spot spot) => Ground.Ready;
    public Spot? Room(ActorId who, in Spot near, BodySize body) => near;
    public void CatchUp(ActorId who, Actor actor, in Lapse lapse) { }
    public Vector3 SceneOffset(string place) => Vector3.Zero;
    public bool Together(string place, string other) => true;
    public Spot Innermost(in Spot at) => at;
    public bool Within(string place, string around) => true;

    // --- Private wiring & sync ---

    private void EnsureReady()
    {
        SpatialSession live = currentSession();
        if (search is not null && EqualityComparer<SpatialSession>.Default.Equals(live, boundSession))
            return;

        bool wasOpen = search is { IsOpen: true };
        string? wasShowing = search?.Showing;
        int wasFilter = search?.Filter ?? -1;

        boundSession = live;
        Barriers barriers = new(spatial, live, rules: OpenScreenRules);
        screenUses = new Uses(ledger, roster, barriers, this, screenThings, screenPeople);
        screenPointing = new Pointing(screenUses, playerActor);
        search = new Search(screenUses, screenContents, playerActor, DispatchSearchAsked)
        {
            Gear = gear,
            Filters = PackFilters,
            KeepsFilter = false,
            Far = 16f,
        };
        screenUseKey = new UseKey(screenUses, screenPointing, playerActor, DispatchSearchAsked) { Search = search };

        WalkGround screenGround = new(barriers);
        Sight sight = new(new ScreenSightRules(), screenGround);
        screenActions = new RustyWorlds.Playing.Actions(sight, static _ => { }, static () => { });
        screenUseActions = new UseActions(screenActions, sight, screenUses, screenUseKey, playerActor, search);
        screenPackPlaces = new PackPlaces(screenActions, screenUseActions, screenUses, playerActor);

        mirrorHotbar = new Hotbar(InventorySlots.HotbarSlots, static _ => { }, static _ => null)
        {
            Pack = screenPackPlaces,
            OfThePack = InventorySlots.HotbarSlots,
        };
        arranging = new Arranging(new ArrangedRow("Hotbar", mirrorHotbar))
        {
            Search = search,
            Call = DescribeHotbarLaying,
            Picture = PictureForHotbarLaying,
        };

        SyncFromTruth(force: true);
        if (wasOpen)
        {
            if (wasShowing is not null)
                screenUses.Begin(playerActor, wasShowing, SearchVerb.Name);
            else
                search.ShowPack();
            if (wasFilter >= 0 && wasFilter < PackFilters.Length)
                search.Filter = wasFilter;
        }
    }

    private Refusal? DispatchSearchAsked(Asked asked)
    {
        // Route pack Drop (offered by Contents.Drop = DropVerb so Search.Request skips it for hotbar bindings)
        // directly to InventoryModule.Drop -> WorldThingsModule.DropToGround (#12779, #13108, #13110).
        if (asked.Do == DropVerb.Name)
        {
            return DispatchDropFromPack(asked);
        }

        // Route cross-side Take and Put transfers directly to Holdings (Sled) or WorldThingsModule (Cache/Chest/Bag).
        if (search.Showing is string openThing && (asked.Do == screenContents.Take.Verb.Name || asked.Do == screenContents.Put.Verb.Name))
        {
            return DispatchCrossSideTransfer(openThing, asked);
        }

        // Route pack uses (Wear, TakeOff, Eat, Bandage, PlaceTorch) through screenUseActions -> screenUses -> IPackUseRules.Do.
        return screenActions.Ask(asked);
    }

    private Refusal? DispatchDropFromPack(Asked asked)
    {
        if (!search.OnOwn || search.ChosenWorn >= 0 || search.Line is not SearchLine line)
            return new Refusal(RefusalKind.Changed, "It isn't there any more.");

        int slot = SlotOfMirrorLot(line.Lot);
        if (!InventorySlots.IsSlot(slot))
            return new Refusal(RefusalKind.Changed, "It isn't there any more.");

        CatalogItem item = ItemCatalog.Of(line.Lot.Item);
        int count = asked.Much is double much
            ? (int)Math.Clamp(Math.Round(much), 1d, line.Lot.Count)
            : (int)Math.Clamp(line.Lot.Count, 1UL, (ulong)int.MaxValue);

        long refusedBefore = inventory.Refused;
        string outcome = inventory.Drop(slot, count, item.Id);
        lastSaid = outcome;
        if (inventory.Refused > refusedBefore)
            return new Refusal(RefusalKind.AgainstTheRules, outcome);

        truthMutatedInCall = true;
        return null;
    }

    private Refusal? DispatchCrossSideTransfer(string openThing, Asked asked)
    {
        bool taking = asked.Do == screenContents.Take.Verb.Name;
        bool all = string.Equals(asked.To, "all", StringComparison.OrdinalIgnoreCase) && asked.Much is null;

        if (taking)
        {
            int targetSlot = search.Carried is not null && search.OnOwn && search.Chosen >= 0 ? search.Chosen : -1;
            if (all)
            {
                return TakeAllFromOpenSide(openThing);
            }

            Lot? lot = search.Carried ?? search.Line?.Lot;
            if (lot is not Lot takingLot)
                return new Refusal(RefusalKind.Changed, "It isn't there any more.");

            CatalogItem item = ItemCatalog.Of(takingLot.Item);
            int count = (int)Math.Clamp(search.Many, 1UL, (ulong)int.MaxValue);
            Mark sledLineMark = openThing == SledThingId ? MirrorMarkOf(takingLot) : RustyWorlds.Containers.Mark.None;
            FollowedSelection selection = FollowedSelection.FromLineName(MirrorFollowedNameOf(takingLot));

            // Owned world containers submit through live LotRef + UseBridge without stepping Uses synchronously (#13417).
            if (IsWorldContainerShowing(openThing) && worldThings is not null && activeWorldContainerId is not null
                && worldThings.IsOwnedContainer(activeWorldContainerId))
            {
                LotRef rowRef;
                if (TryGetProjectedWorldLotRef(in takingLot, out LotRef projected))
                {
                    rowRef = projected with { Onto = InventorySlots.IsSlot(targetSlot) ? targetSlot : null };
                }
                else if (!worldThings.TryGetContainerLotRef(activeWorldContainerId, item, selection, out rowRef, targetSlot))
                {
                    lastSaid = "It isn't there any more.";
                    return new Refusal(RefusalKind.Changed, lastSaid);
                }

                ulong wanted = selection.FollowedName is not null ? 1UL : (ulong)count;
                UseOutcome outcome = worldThings.SubmitLotRef(
                    in rowRef,
                    worldThings.TakeVerbName,
                    many: wanted,
                    capToAvailable: true,
                    onComplete: HandlePendingWorldUseComplete);
                return ApplyWorldUseOutcome(in outcome);
            }

            (int moved, string outcomeText) = openThing == SledThingId
                ? TakeFromSled(item, count, targetSlot, sledLineMark, selection)
                : openThing == ShopCounterThingId
                    ? BuyFromShop(item, count, targetSlot, selection)
                : worldThings is not null && activeWorldContainerId is not null
                    ? worldThings.TransferFromContainer(activeWorldContainerId, item, count, targetSlot, followedSelection: selection)
                    : (0, "It isn't there any more.");

            lastSaid = outcomeText;
            if (moved <= 0)
                return new Refusal(RefusalKind.AgainstTheRules, outcomeText);

            truthMutatedInCall = true;
            search.LetGo();
            return null;
        }
        else
        {
            if (IsWorldContainerShowing(openThing) && !activeWorldContainerTakesIn)
            {
                lastSaid = $"You cannot put things into the {activeWorldContainerTitle.ToLowerInvariant()}.";
                return new Refusal(RefusalKind.AgainstTheRules, lastSaid);
            }

            if (all)
            {
                return PutAllToOpenSide(openThing);
            }

            Lot? lot = search.Carried ?? search.Line?.Lot;
            if (lot is not Lot puttingLot)
                return new Refusal(RefusalKind.Changed, "It isn't there any more.");

            CatalogItem item = ItemCatalog.Of(puttingLot.Item);
            int count = (int)Math.Clamp(search.Many, 1UL, (ulong)int.MaxValue);

            // Allow dragging worn gear straight onto the sled or into a placed chest (unequipping cleanly first).
            if (wearing.IsWorn(puttingLot))
            {
                if (puttingLot.Unique is not EntityId unique || !uniqueToEquipSlot.TryGetValue(unique, out EquipmentSlot eqSlot))
                    return new Refusal(RefusalKind.Changed, "You aren't wearing it.");
                return PutWornToOpenSide(openThing, eqSlot, item);
            }

            int slot = SlotOfMirrorLot(puttingLot);
            if (!InventorySlots.IsSlot(slot))
                return new Refusal(RefusalKind.Changed, "It isn't there any more.");

            FollowedSelection selection = FollowedSelection.FromLineName(MirrorFollowedNameOf(puttingLot));
            if (IsWorldContainerShowing(openThing) && worldThings is not null && activeWorldContainerId is not null
                && worldThings.IsOwnedContainer(activeWorldContainerId))
            {
                UseOutcome putOutcome = worldThings.SubmitContainerPut(
                    activeWorldContainerId,
                    slot,
                    item,
                    count,
                    selection,
                    onComplete: HandlePendingWorldUseComplete);
                return ApplyWorldUseOutcome(in putOutcome);
            }

            (int moved, string outcomeText) = openThing == SledThingId
                ? PutToSled(slot, item, count, selection)
                : openThing == ShopCounterThingId
                    ? SellToShop(slot, item, count, selection)
                : worldThings is not null && activeWorldContainerId is not null
                    ? worldThings.TransferToContainer(activeWorldContainerId, slot, item, count, selection)
                    : (0, "It isn't there any more.");

            lastSaid = outcomeText;
            if (moved <= 0)
                return new Refusal(RefusalKind.AgainstTheRules, outcomeText);

            truthMutatedInCall = true;
            search.LetGo();
            return null;
        }
    }

    private (int Moved, string Outcome) TakeFromSled(CatalogItem item, int count, int targetSlot, Mark preferredMark, FollowedSelection selection)
    {
        string outcome = inventory.TransferFromSledToSlot(item, count, targetSlot, out int moved, preferredMark, followedSelection: selection);
        return (moved, outcome);
    }

    private (int Moved, string Outcome) PutToSled(int slot, CatalogItem item, int count, FollowedSelection selection = default)
    {
        string outcome = inventory.TransferSlotToSled(slot, item, count, out int moved, selection);
        return (moved, outcome);
    }

    private static string? ShopUnavailableReason(Func<bool>? keeperAtCounter, Func<string?>? closedReason)
    {
        if (closedReason?.Invoke() is { Length: > 0 } closedWhy)
            return closedWhy;
        if (keeperAtCounter is not null && !keeperAtCounter())
            return "Nobody is at the counter just now.";
        return null;
    }

    private (int Moved, string Outcome) BuyFromShop(CatalogItem item, int count, int targetSlot, FollowedSelection selection)
    {
        if (trade is null || activeShopSite is null || activeShopService is null)
            return (0, "The counter is closed.");
        TradeOutcome result = trade.Buy(activeShopSite, activeShopService, item, count, targetSlot, activeShopKeeperAtCounter, followedSelection: selection, closedReason: activeShopClosedReason);
        return (result.Moved, result.Message);
    }

    private (int Moved, string Outcome) SellToShop(int slot, CatalogItem item, int count, FollowedSelection selection = default)
    {
        if (trade is null || activeShopSite is null || activeShopService is null)
            return (0, "The counter is closed.");
        TradeOutcome result = trade.Sell(activeShopSite, activeShopService, item, count, slot, activeShopKeeperAtCounter, selection, closedReason: activeShopClosedReason);
        return (result.Moved, result.Message);
    }

    private Refusal? TakeAllFromOpenSide(string openThing)
    {
        int totalMoved = 0;
        string lastMessage = string.Empty;

        if (openThing == ShopCounterThingId)
        {
            lastSaid = "Choose an item on the counter to buy.";
            return new Refusal(RefusalKind.AgainstTheRules, lastSaid);
        }

        if (openThing == SledThingId)
        {
            List<ItemCount> snapshot = [.. holdings.SledGoods];
            if (snapshot.Count == 0)
                return new Refusal(RefusalKind.AgainstTheRules, "The sled is empty.");

            foreach (ItemCount entry in snapshot)
            {
                lastMessage = inventory.TransferFromSledToSlot(entry.Item, entry.Count, -1, out int moved);
                totalMoved += moved;
            }
        }
        else if (worldThings is not null && activeWorldContainerId is not null)
        {
            if (worldThings.IsOwnedContainer(activeWorldContainerId))
            {
                LotRef wholeRef;
                if (activeWorldContainerWholeRef is LotRef projectedWhole)
                    wholeRef = projectedWhole;
                else if (!worldThings.TryGetContainerWholeLotRef(activeWorldContainerId, out wholeRef))
                {
                    lastSaid = "It isn't there any more.";
                    return new Refusal(RefusalKind.Changed, lastSaid);
                }

                UseOutcome allOutcome = worldThings.SubmitLotRef(
                    in wholeRef,
                    worldThings.TakeVerbName,
                    everything: true,
                    onComplete: HandlePendingWorldUseComplete);
                return ApplyWorldUseOutcome(in allOutcome);
            }

            (int moved, string msg) = worldThings.TransferAllFromContainer(activeWorldContainerId);
            totalMoved = moved;
            lastMessage = msg;
        }

        if (totalMoved <= 0)
        {
            lastSaid = lastMessage.Length > 0 ? lastMessage : "The pack is full.";
            return new Refusal(RefusalKind.AgainstTheRules, lastSaid);
        }

        truthMutatedInCall = true;
        search.LetGo();
        lastSaid = totalMoved == 1 ? "Took 1 item." : string.Create(CultureInfo.InvariantCulture, $"Took {totalMoved} items.");
        return null;
    }

    private Refusal? PutAllToOpenSide(string openThing)
    {
        if (openThing == ShopCounterThingId)
        {
            lastSaid = "Choose an item in your pack to sell.";
            return new Refusal(RefusalKind.AgainstTheRules, lastSaid);
        }

        List<SlotContents> snapshot = [.. holdings.Held()];
        if (snapshot.Count == 0)
            return new Refusal(RefusalKind.AgainstTheRules, "Your pack is empty.");

        int totalMoved = 0;
        string lastMessage = string.Empty;
        foreach (SlotContents slot in snapshot)
        {
            if (slot.Count <= 0) continue;
            (int moved, string msg) = openThing == SledThingId
                ? PutToSled(slot.Slot, slot.Item, slot.Count)
                : worldThings is not null && activeWorldContainerId is not null
                    ? worldThings.TransferToContainer(activeWorldContainerId, slot.Slot, slot.Item, slot.Count)
                    : (0, "It isn't there any more.");
            totalMoved += moved;
            lastMessage = msg;
        }

        if (totalMoved <= 0)
        {
            lastSaid = lastMessage.Length > 0 ? lastMessage : "There is no room there.";
            return new Refusal(RefusalKind.AgainstTheRules, lastSaid);
        }

        truthMutatedInCall = true;
        search.LetGo();
        lastSaid = openThing == SledThingId
            ? string.Create(CultureInfo.InvariantCulture, $"Stowed {totalMoved} items on the sled.")
            : string.Create(CultureInfo.InvariantCulture, $"Put {totalMoved} items in the {activeWorldContainerTitle.ToLowerInvariant()}.");
        return null;
    }

    private Refusal? PutWornToOpenSide(string openThing, EquipmentSlot eqSlot, CatalogItem item)
    {
        if (openThing == ShopCounterThingId)
        {
            lastSaid = "Choose an item on the counter to buy.";
            return new Refusal(RefusalKind.AgainstTheRules, lastSaid);
        }

        if (openThing == SledThingId)
        {
            if (holdings.SledLoad >= ItemCatalog.SledLimit)
            {
                lastSaid = "The sled is full.";
                return new Refusal(RefusalKind.AgainstTheRules, lastSaid);
            }

            if (holdings.MoveWornToSled(eqSlot, item) is not null)
            {
                lastSaid = "The sled is full.";
                return new Refusal(RefusalKind.AgainstTheRules, lastSaid);
            }

            inventory.RefreshAfterExternalTransfer();
            holdings.Save();
            truthMutatedInCall = true;
            search.LetGo();
            lastSaid = $"Stowed {item.Name.ToLowerInvariant()} on the sled.";
            return null;
        }

        // For a placed chest, unequip into a temporary slot or transfer directly if pack has room.
        long refusedBefore = inventory.Refused;
        string unequipOutcome = inventory.Unequip(eqSlot, -1, out int placedSlot, inventory.ReservedHotbarSlots?.Invoke());
        if (inventory.Refused > refusedBefore || placedSlot < 0)
        {
            lastSaid = unequipOutcome;
            return new Refusal(RefusalKind.AgainstTheRules, unequipOutcome);
        }

        (int moved, string msg) = openThing == ShopCounterThingId
            ? SellToShop(placedSlot, item, 1)
            : worldThings is not null && activeWorldContainerId is not null
                ? worldThings.TransferToContainer(activeWorldContainerId, placedSlot, item, 1)
                : (0, "It isn't there any more.");
        lastSaid = msg;
        if (moved <= 0)
        {
            inventory.Equip(placedSlot, eqSlot);
            return new Refusal(RefusalKind.AgainstTheRules, msg);
        }

        truthMutatedInCall = true;
        search.LetGo();
        return null;
    }

    private Refusal? ApplyWorldUseOutcome(in UseOutcome outcome)
    {
        lastWorldUseOutcome = outcome;
        worldUseSubmittedInCall = true;

        if (outcome.Status == UseStatus.Refused)
        {
            lastSaid = worldThings is not null
                ? worldThings.DescribeUseOutcome(in outcome)
                : outcome.Refusal?.Why ?? "Refused.";
            return outcome.Refusal ?? new Refusal(RefusalKind.AgainstTheRules, lastSaid);
        }

        if (outcome.Status == UseStatus.Pending)
        {
            pendingWorldUseId = outcome.Id;
            lastSaid = worldThings is not null
                ? worldThings.DescribeUseOutcome(in outcome)
                : "Reaching...";
            search.LetGo();
            return null;
        }

        int moved = WorldThingsModule.CountOutcomeMoved(in outcome);
        lastSaid = worldThings is not null
            ? worldThings.DescribeUseOutcome(in outcome)
            : (moved > 0 ? $"Moved {moved}." : "Nothing moved.");
        if (moved <= 0)
            return new Refusal(RefusalKind.AgainstTheRules, lastSaid);

        truthMutatedInCall = true;
        search.LetGo();
        return null;
    }

    private void HandlePendingWorldUseComplete(UseOutcome final)
    {
        if (pendingWorldUseId == final.Id)
            pendingWorldUseId = 0L;
        lastWorldUseOutcome = final;

        lastSaid = worldThings is not null
            ? worldThings.DescribeUseOutcome(in final)
            : final.Status == UseStatus.Refused
                ? (final.Refusal?.Why ?? "Stopped before finishing.")
                : "Done.";

        if (!disposed && search is { IsOpen: true })
        {
            SyncFromTruth(force: true);
            search.Update();
            EnsureOpenWorldContainerStillExists();
        }
        onChanged?.Invoke();
    }

    private bool SyncFromTruth(bool force)
    {
        string? openId = search?.Showing == SledThingId ? SledThingId
            : search?.Showing == ShopCounterThingId && activeShopSite is not null && activeShopService is not null
                ? WanderingTradeModule.ShopKeyFor(activeShopSite.Key, activeShopService)
            : IsWorldContainerShowing(search?.Showing) ? activeWorldContainerId
            : null;
        int openHash = ComputeOpenSideHash(openId);
        ulong purseCopper = trade?.PurseCopper ?? 0UL;
        ulong marksRev = holdings.MarksRevision;
        ulong historiesRev = holdings.HistoriesRevision;
        var current = (holdings.Store.Revision, holdings.WornRevision, actions.HotbarRevision, marksRev, historiesRev, purseCopper, openId, openHash);
        if (!force && current == syncedWatermark)
            return false;

        syncedWatermark = current;
        uniqueToPackSlot.Clear();
        uniqueToEquipSlot.Clear();
        uniqueToCatalog.Clear();
        mirrorUniqueNames.Clear();
        mirrorStackNames.Clear();

        // 1. Rebuild mirrorPack from Holdings.Held() + Holdings.Worn, carrying exact ownership marks and followed names (#13113, #13247).
        List<InventoryStack> packStacks = [];
        List<ItemState> packUniques = [];
        List<EquipmentAssignment> wornAssignments = [];
        List<(InventoryStackId Id, Mark Mark)> packStackMarks = [];
        List<(EntityId Id, Mark Mark)> packUniqueMarks = [];

        foreach (SlotContents slot in holdings.Held())
        {
            if (slot.Count <= 0) continue;
            StackPlace packPlace = new(holdings.Pack.Owner, InventorySlots.Stack(slot.Slot));
            Mark slotMark = holdings.Marks.Of(packPlace);
            string? followedName = holdings.Histories.NameOf(packPlace);
            if (slot.Item.IsWearable)
            {
                EntityId id = StablePackUniqueId(slot.Slot, slot.Item.Code);
                packUniques.Add(new ItemState(id, MirrorDefinitions[slot.Item.DefinitionId]));
                uniqueToPackSlot[id] = slot.Slot;
                uniqueToCatalog[id] = slot.Item;
                packUniqueMarks.Add((id, slotMark));
                if (followedName is not null) mirrorUniqueNames[id] = followedName;
            }
            else
            {
                InventoryStackId stackId = InventorySlots.Stack(slot.Slot);
                packStacks.Add(new InventoryStack(stackId, slot.Item.DefinitionId, (ulong)slot.Count));
                if (slotMark != RustyWorlds.Containers.Mark.None)
                    packStackMarks.Add((stackId, slotMark));
                if (followedName is not null) mirrorStackNames[new StackPlace(mirrorPack.Owner, stackId)] = followedName;
            }
        }

        foreach (EquippedItem entry in holdings.Equipped())
        {
            EntityId id = StableWornUniqueId(entry.Slot, entry.Item.Code);
            packUniques.Add(new ItemState(id, MirrorDefinitions[entry.Item.DefinitionId]));
            wornAssignments.Add(new EquipmentAssignment(ToEquipmentSlotId(entry.Slot), id));
            uniqueToEquipSlot[id] = entry.Slot;
            uniqueToCatalog[id] = entry.Item;
            packUniqueMarks.Add((id, holdings.WornMarkOf(entry.Slot)));
            if (holdings.FollowedNameOfWorn(entry.Slot) is string wornName)
                mirrorUniqueNames[id] = wornName;
        }

        ReplaceContainerContents(mirrorPack, new ContainerContents(packStacks, packUniques) { Worn = wornAssignments }, []);
        foreach ((InventoryStackId stackId, Mark mark) in packStackMarks)
            mirrorMarks.Set(new StackPlace(mirrorPack.Owner, stackId), mark);
        foreach ((EntityId uid, Mark mark) in packUniqueMarks)
            mirrorMarks.Set(uid, mark);
        IReadOnlyList<Lot> restoredLots = playerPack.Lots;
        int[] savedPlaces = new int[restoredLots.Count];
        for (int i = 0; i < restoredLots.Count; i++)
        {
            Lot lot = restoredLots[i];
            if (lot.Stack is InventoryStackId stackId)
                savedPlaces[i] = InventorySlots.SlotOf(stackId);
            else if (lot.Unique is EntityId uid && uniqueToPackSlot.TryGetValue(uid, out int uSlot))
                savedPlaces[i] = uSlot;
            else
                savedPlaces[i] = -1;
        }
        packLayout.Restore(playerPack, savedPlaces);

        // 2. Rebuild mirrorSled directly from Holdings.Sled stacks so marked & honest stacks stay distinct (#13113 R13113-2).
        List<InventoryStack> sledStacks = [];
        List<ItemState> sledUniques = [];
        List<(InventoryStackId Id, Mark Mark)> sledStackMarks = [];
        List<(EntityId Id, Mark Mark)> sledUniqueMarks = [];
        int sledSeq = 0;
        int sledWearableSeq = 0;
        foreach (InventoryStack stack in holdings.Store.View(holdings.Sled.Owner).Stacks)
        {
            if (stack.Quantity == 0 || FrontierCurrency.IsCoin(stack.Definition)) continue;
            CatalogItem item = ItemCatalog.Of(stack.Definition);
            StackPlace sledPlace = new(holdings.Sled.Owner, stack.Id);
            Mark stackMark = holdings.Marks.Of(sledPlace);
            string? followedName = holdings.Histories.NameOf(sledPlace);
            if (item.IsWearable)
            {
                for (ulong i = 0; i < stack.Quantity; i++)
                {
                    EntityId id = StablePackUniqueId(10_000 + (++sledWearableSeq), item.Code);
                    sledUniques.Add(new ItemState(id, MirrorDefinitions[item.DefinitionId]));
                    uniqueToCatalog[id] = item;
                    sledUniqueMarks.Add((id, stackMark));
                    if (followedName is not null && i == 0) mirrorUniqueNames[id] = followedName;
                }
            }
            else
            {
                InventoryStackId mirrorId = InventoryStackId.Parse($"sled.{item.Code}.{++sledSeq}");
                sledStacks.Add(new InventoryStack(mirrorId, item.DefinitionId, stack.Quantity));
                if (stackMark != RustyWorlds.Containers.Mark.None)
                    sledStackMarks.Add((mirrorId, stackMark));
                if (followedName is not null)
                    mirrorStackNames[new StackPlace(mirrorSled.Owner, mirrorId)] = followedName;
            }
        }
        foreach (UniqueInventoryItem u in holdings.Store.View(holdings.Sled.Owner).UniqueItems)
        {
            if (FrontierCurrency.IsCoin(u.Definition)) continue;
            CatalogItem item = ItemCatalog.Of(u.Definition);
            Mark uniqueMark = holdings.Marks.Of(u.Entity);
            string? followedName = holdings.Histories.NameOf(u.Entity);
            if (item.IsWearable)
            {
                EntityId id = StablePackUniqueId(10_000 + (++sledWearableSeq), item.Code);
                sledUniques.Add(new ItemState(id, MirrorDefinitions[item.DefinitionId]));
                uniqueToCatalog[id] = item;
                sledUniqueMarks.Add((id, uniqueMark));
                if (followedName is not null) mirrorUniqueNames[id] = followedName;
            }
            else
            {
                InventoryStackId mirrorId = InventoryStackId.Parse($"sled.{item.Code}.{++sledSeq}");
                sledStacks.Add(new InventoryStack(mirrorId, item.DefinitionId, 1UL));
                if (uniqueMark != RustyWorlds.Containers.Mark.None)
                    sledStackMarks.Add((mirrorId, uniqueMark));
                if (followedName is not null)
                    mirrorStackNames[new StackPlace(mirrorSled.Owner, mirrorId)] = followedName;
            }
        }
        ReplaceContainerContents(mirrorSled, new ContainerContents(sledStacks, sledUniques), []);
        foreach ((InventoryStackId stackId, Mark mark) in sledStackMarks)
            mirrorMarks.Set(new StackPlace(mirrorSled.Owner, stackId), mark);
        foreach ((EntityId uid, Mark mark) in sledUniqueMarks)
            mirrorMarks.Set(uid, mark);

        // 3. Rebuild active world container mirror if a cache/chest/ground bag is open.
        List<InventoryStack> worldStacks = [];
        List<ItemState> worldUniques = [];
        activeWorldContainerWholeRef = null;
        mirrorWorldStackRefs.Clear();
        mirrorWorldUniqueRefs.Clear();
        Container targetWorldContainer = activeWorldContainerTakesIn ? mirrorWorldWritable : mirrorWorldReadOnly;
        if (activeWorldContainerId is not null && worldThings is not null
            && worldThings.TryGetContainerInfo(activeWorldContainerId, out WorldThingsModule.WorldContainerInfo info))
        {
            activeWorldContainerTitle = info.Title;
            activeWorldContainerTakesIn = info.TakesIn;
            targetWorldContainer = activeWorldContainerTakesIn ? mirrorWorldWritable : mirrorWorldReadOnly;
            if (worldThings.TryGetContainerWholeLotRef(activeWorldContainerId, out LotRef wholeRef))
                activeWorldContainerWholeRef = wholeRef;
            IReadOnlyList<(CatalogItem Item, string Name)> followedWorld = worldThings.SnapshotFollowedContainerItems(activeWorldContainerId);
            Dictionary<int, Queue<string>> followedByCode = [];
            foreach ((CatalogItem fItem, string fName) in followedWorld)
            {
                if (!followedByCode.TryGetValue(fItem.Code, out Queue<string>? q)) followedByCode[fItem.Code] = q = new();
                q.Enqueue(fName);
            }

            int seq = 0;
            foreach (ItemCount entry in info.Items)
            {
                if (entry.Count <= 0) continue;
                followedByCode.TryGetValue(entry.Item.Code, out Queue<string>? names);
                if (entry.Item.IsWearable)
                {
                    for (int i = 0; i < entry.Count; i++)
                    {
                        EntityId id = StablePackUniqueId(20_000 + (entry.Item.Code * 32) + i, entry.Item.Code);
                        worldUniques.Add(new ItemState(id, MirrorDefinitions[entry.Item.DefinitionId]));
                        uniqueToCatalog[id] = entry.Item;
                        string? fName = names is { Count: > 0 } ? names.Dequeue() : null;
                        if (fName is not null) mirrorUniqueNames[id] = fName;
                        if (worldThings.TryGetContainerLotRef(activeWorldContainerId, entry.Item, FollowedSelection.FromLineName(fName), out LotRef uRef))
                            mirrorWorldUniqueRefs[id] = uRef;
                    }
                }
                else
                {
                    int left = entry.Count;
                    while (names is { Count: > 0 } && left > 0)
                    {
                        string fName = names.Dequeue();
                        InventoryStackId fid = InventoryStackId.Parse($"world.{entry.Item.Code}.{++seq}");
                        worldStacks.Add(new InventoryStack(fid, entry.Item.DefinitionId, 1UL));
                        StackPlace fPlace = new(targetWorldContainer.Owner, fid);
                        mirrorStackNames[fPlace] = fName;
                        if (worldThings.TryGetContainerLotRef(activeWorldContainerId, entry.Item, FollowedSelection.Named(fName), out LotRef fRef))
                            mirrorWorldStackRefs[fPlace] = fRef;
                        left--;
                    }
                    if (left > 0)
                    {
                        InventoryStackId sid = InventoryStackId.Parse($"world.{entry.Item.Code}.{++seq}");
                        worldStacks.Add(new InventoryStack(sid, entry.Item.DefinitionId, (ulong)left));
                        StackPlace sPlace = new(targetWorldContainer.Owner, sid);
                        if (worldThings.TryGetContainerLotRef(activeWorldContainerId, entry.Item, FollowedSelection.UnnamedOnly, out LotRef sRef)
                            || worldThings.TryGetContainerLotRef(activeWorldContainerId, entry.Item, FollowedSelection.Any, out sRef))
                        {
                            mirrorWorldStackRefs[sPlace] = sRef;
                        }
                    }
                }
            }
        }
        ReplaceContainerContents(targetWorldContainer, new ContainerContents(worldStacks, worldUniques), []);

        // 3b. Rebuild active town shop counter mirror if a shop counter is open (#13113).
        List<InventoryStack> shopStacks = [];
        List<ItemState> shopUniques = [];
        if (trade is not null && activeShopSite is not null && activeShopService is not null
            && trade.TryGetShopInfo(activeShopSite, activeShopService, out ShopCounterInfo shopInfo))
        {
            activeShopTitle = $"{shopInfo.PlaceName} — Counter";
            IReadOnlyList<(CatalogItem Item, string Name)> followedShop = trade.SnapshotFollowedShelfItems(activeShopSite, activeShopService);
            Dictionary<int, Queue<string>> followedByCode = [];
            foreach ((CatalogItem fItem, string fName) in followedShop)
            {
                if (!followedByCode.TryGetValue(fItem.Code, out Queue<string>? q)) followedByCode[fItem.Code] = q = new();
                q.Enqueue(fName);
            }

            int seq = 0;
            foreach (ItemCount entry in shopInfo.Items)
            {
                if (entry.Count <= 0) continue;
                followedByCode.TryGetValue(entry.Item.Code, out Queue<string>? names);
                if (entry.Item.IsWearable)
                {
                    for (int i = 0; i < entry.Count; i++)
                    {
                        EntityId id = StablePackUniqueId(30_000 + (entry.Item.Code * 32) + i, entry.Item.Code);
                        shopUniques.Add(new ItemState(id, MirrorDefinitions[entry.Item.DefinitionId]));
                        uniqueToCatalog[id] = entry.Item;
                        if (names is { Count: > 0 }) mirrorUniqueNames[id] = names.Dequeue();
                    }
                }
                else
                {
                    int left = entry.Count;
                    while (names is { Count: > 0 } && left > 0)
                    {
                        InventoryStackId fid = InventoryStackId.Parse($"shop.{entry.Item.Code}.{++seq}");
                        shopStacks.Add(new InventoryStack(fid, entry.Item.DefinitionId, 1UL));
                        mirrorStackNames[new StackPlace(mirrorShopCounter.Owner, fid)] = names.Dequeue();
                        left--;
                    }
                    if (left > 0)
                        shopStacks.Add(new InventoryStack(InventoryStackId.Parse($"shop.{entry.Item.Code}.{++seq}"), entry.Item.DefinitionId, (ulong)left));
                }
            }
        }
        ReplaceContainerContents(mirrorShopCounter, new ContainerContents(shopStacks, shopUniques), []);

        // 4. Sync mirrorHotbar explicit non-item bindings for empty hotbar places (OfThePack handles pack items automatically).
        if (mirrorHotbar is not null)
        {
            Dictionary<int, Asked> explicitBindings = actions.SnapshotExplicitBindings();
            IReadOnlyList<Lot?> places = playerPack.Places;
            for (int s = 0; s < InventorySlots.HotbarSlots; s++)
            {
                int place = s + 1;
                if (s < places.Count && places[s] is Lot occupied && !wearing.IsWorn(occupied)) continue;
                Asked? want = explicitBindings.TryGetValue(s, out Asked bound) ? bound : null;
                if (!Equals(mirrorHotbar[place], want))
                    mirrorHotbar.Put(place, want);
            }
        }

        return true;
    }

    private void ReplaceContainerContents(Container container, ContainerContents contents, IEnumerable<InventoryCapacityLimit> limits)
    {
        if (mirrorInventory.TryGetInventory(container.Owner, out _))
            mirrorContainers.Retire(container);
        mirrorContainers.Restore(container, contents, limits);
    }

    private List<SlotContents> SnapshotMirrorPackSlots()
    {
        List<SlotContents> list = [];
        IReadOnlyList<Lot?> places = playerPack.Places;
        int limit = Math.Min(InventorySlots.Count, places.Count);
        for (int s = 0; s < limit; s++)
        {
            if (places[s] is Lot lot && lot.Count > 0 && !wearing.IsWorn(lot))
                list.Add(new SlotContents(s, ItemCatalog.Of(lot.Item), (int)lot.Count));
        }
        return list;
    }

    private static bool SlotsEqual(List<SlotContents> a, List<SlotContents> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    private Mark MirrorMarkOf(in Lot lot)
    {
        if (lot.Unique is EntityId uid)
            return mirrorMarks.Of(uid);
        if (lot.Stack is InventoryStackId stackId)
        {
            Mark packMark = mirrorMarks.Of(new StackPlace(mirrorPack.Owner, stackId));
            if (packMark != RustyWorlds.Containers.Mark.None) return packMark;
            return mirrorMarks.Of(new StackPlace(mirrorSled.Owner, stackId));
        }
        return RustyWorlds.Containers.Mark.None;
    }

    private Dictionary<int, Mark> SnapshotMirrorPackMarks()
    {
        Dictionary<int, Mark> result = [];
        IReadOnlyList<Lot?> places = playerPack.Places;
        int limit = Math.Min(InventorySlots.Count, places.Count);
        for (int s = 0; s < limit; s++)
        {
            if (places[s] is not Lot lot || lot.Count == 0 || wearing.IsWorn(lot)) continue;
            Mark mark = lot.Unique is EntityId uid
                ? mirrorMarks.Of(uid)
                : lot.Stack is InventoryStackId stackId
                    ? mirrorMarks.Of(new StackPlace(mirrorPack.Owner, stackId))
                    : RustyWorlds.Containers.Mark.None;
            if (mark != RustyWorlds.Containers.Mark.None)
                result[s] = mark;
        }
        return result;
    }

    private static bool MarksEqual(Dictionary<int, Mark> a, Dictionary<int, Mark> b)
    {
        if (a.Count != b.Count) return false;
        foreach (KeyValuePair<int, Mark> kv in a)
        {
            if (!b.TryGetValue(kv.Key, out Mark other) || !Equals(kv.Value, other))
                return false;
        }
        return true;
    }

    private string? MirrorFollowedNameOf(in Lot lot)
    {
        if (lot.Unique is EntityId uid && mirrorUniqueNames.TryGetValue(uid, out string? uName))
            return uName;
        if (lot.Stack is InventoryStackId stackId && mirrorStackNames.TryGetValue(new StackPlace(lot.In, stackId), out string? sName))
            return sName;
        return null;
    }

    private Dictionary<int, string> SnapshotMirrorPackNames()
    {
        Dictionary<int, string> result = [];
        IReadOnlyList<Lot?> places = playerPack.Places;
        int limit = Math.Min(InventorySlots.Count, places.Count);
        for (int s = 0; s < limit; s++)
        {
            if (places[s] is not Lot lot || lot.Count == 0 || wearing.IsWorn(lot)) continue;
            if (MirrorFollowedNameOf(lot) is string name)
                result[s] = name;
        }
        return result;
    }

    private void CommitPackMirrorToHoldings(string outcome)
    {
        List<SlotContents> nextLayout = SnapshotMirrorPackSlots();
        Dictionary<int, Mark> exactMarks = SnapshotMirrorPackMarks();
        Dictionary<int, string> exactNames = SnapshotMirrorPackNames();
        if (inventory.CommitPackLayout(nextLayout, outcome, exactMarks, exactNames) is string failed)
        {
            lastSaid = failed;
        }
        else
        {
            lastSaid = string.Empty;
        }

        SyncFromTruth(force: true);
        if (search.IsOpen) search.Update();
        arranging.Update();
    }

    private void EnsureOpenWorldContainerStillExists()
    {
        if (IsWorldContainerShowing(search.Showing) && activeWorldContainerId is not null
            && (worldThings is null || !worldThings.TryGetContainerInfo(activeWorldContainerId, out _)))
        {
            CloseOpenSide();
        }
    }

    private Dictionary<int, Asked> CaptureMirrorHotbarExplicitBindings()
    {
        Dictionary<int, Asked> result = [];
        if (mirrorHotbar is null) return result;
        IReadOnlyList<Lot?> places = playerPack.Places;
        for (int s = 0; s < InventorySlots.HotbarSlots; s++)
        {
            if (s < places.Count && places[s] is not null) continue;
            if (mirrorHotbar[s + 1] is Asked req && !string.Equals(req.Do, PackPlaces.Name, StringComparison.OrdinalIgnoreCase))
                result[s] = req;
        }
        return result;
    }

    private static bool BindingsEqual(Dictionary<int, Asked> a, Dictionary<int, Asked> b)
    {
        if (a.Count != b.Count) return false;
        foreach (KeyValuePair<int, Asked> kv in a)
        {
            if (!b.TryGetValue(kv.Key, out Asked other) || !Equals(kv.Value, other))
                return false;
        }
        return true;
    }

    private int SlotOfMirrorLot(in Lot lot)
    {
        if (lot.Stack is InventoryStackId stackId)
        {
            int slot = InventorySlots.SlotOf(stackId);
            if (slot >= 0) return slot;
        }
        if (lot.Unique is EntityId unique && uniqueToPackSlot.TryGetValue(unique, out int uniqueSlot))
            return uniqueSlot;
        IReadOnlyList<Lot?> places = playerPack.Places;
        for (int i = 0; i < places.Count; i++)
        {
            if (places[i] is Lot there && there.Is(lot)) return i;
        }
        return -1;
    }

    private EntityId StablePackUniqueId(int slotKey, int itemCode)
    {
        var key = (slotKey, itemCode);
        if (!packUniqueIds.TryGetValue(key, out EntityId id))
            packUniqueIds[key] = id = screenStore.Create();
        return id;
    }

    private EntityId StableWornUniqueId(EquipmentSlot slot, int itemCode)
    {
        var key = (slot, itemCode);
        if (!wornUniqueIds.TryGetValue(key, out EntityId id))
            wornUniqueIds[key] = id = screenStore.Create();
        return id;
    }

    private int ComputeOpenSideHash(string? openId)
    {
        if (openId is null) return 0;
        HashCode hash = new();
        hash.Add(openId, StringComparer.Ordinal);
        if (openId == SledThingId)
        {
            foreach (ItemCount item in holdings.SledGoods)
            {
                hash.Add(item.Item.Code);
                hash.Add(item.Count);
            }
        }
        else if (search?.Showing == ShopCounterThingId && trade is not null && activeShopSite is not null && activeShopService is not null
            && trade.TryGetShopInfo(activeShopSite, activeShopService, out ShopCounterInfo shopInfo))
        {
            hash.Add(shopInfo.TillCopper);
            foreach (ItemCount item in shopInfo.Items)
            {
                hash.Add(item.Item.Code);
                hash.Add(item.Count);
            }
        }
        else if (worldThings is not null && worldThings.TryGetContainerInfo(openId, out WorldThingsModule.WorldContainerInfo info))
        {
            hash.Add(info.TakesIn);
            foreach (ItemCount item in info.Items)
            {
                hash.Add(item.Item.Code);
                hash.Add(item.Count);
            }
        }
        return hash.ToHashCode();
    }

    private string DescribeHotbarLaying(Asked? asked, Lot? lot)
    {
        if (lot is Lot pile)
        {
            CatalogItem item = ItemCatalog.Of(pile.Item);
            return pile.Unique is null && pile.Count > 1
                ? string.Create(CultureInfo.InvariantCulture, $"{item.Name} ×{pile.Count}")
                : item.Name;
        }
        if (asked is Asked req)
            return actions.DescribeAskedLabel(req);
        return string.Empty;
    }

    private static string? PictureForHotbarLaying(Asked? asked, Lot? lot) =>
        lot is Lot pile ? PictureForItem(ItemCatalog.Of(pile.Item)) : null;

    private string PackKeysHelp() => onController()
        ? (search.Carried is null
            ? "D-pad: move (Up at top: toolbar) · A: pick up · LT: pick half · X: use · View: next action · Y: filter · RT: switch side · L3: sort · R3: hotbar · LB/RB: tabs · B: close"
            : "D-pad: choose place · A: put down · B: cancel")
        : (search.Carried is null
            ? "Arrows / click: move · Space / drag: pick up · H / right-click: half · E: use · Q: next action · -/+: amount · F: filter · X: switch side · Z: sort · B: hotbar · [ / ]: tabs · Esc: close"
            : "Arrows / click: choose place · Space: put down · Esc: let go");

    private string HotbarKeysHelp() => onController()
        ? (arranging.Carried is null
            ? "D-pad: choose slot · A: pick up · X: take off · B: done"
            : "D-pad: choose slot · A: place on hotbar · B: cancel")
        : (arranging.Carried is null
            ? "Arrows / click: choose slot · Space / drag: pick up · Backspace: take off · Esc: done"
            : "Arrows / click: choose slot · Space: place on hotbar · Esc: cancel");

    private static EquipmentSlotId ToEquipmentSlotId(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.Head => HeadSlotId,
        EquipmentSlot.Body => BodySlotId,
        EquipmentSlot.Hands => HandsSlotId,
        EquipmentSlot.Feet => FeetSlotId,
        EquipmentSlot.MainHand => MainHandSlotId,
        EquipmentSlot.OffHand => OffHandSlotId,
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, "Unknown equipment slot."),
    };

    private static EquipmentSlot? ToEquipmentSlot(EquipmentSlotId id) =>
        id == HeadSlotId ? EquipmentSlot.Head
        : id == BodySlotId ? EquipmentSlot.Body
        : id == HandsSlotId ? EquipmentSlot.Hands
        : id == FeetSlotId ? EquipmentSlot.Feet
        : id == MainHandSlotId ? EquipmentSlot.MainHand
        : id == OffHandSlotId ? EquipmentSlot.OffHand
        : null;

    private static ItemClassificationId ClassificationFor(EquipmentSlot slot) => slot switch
    {
        EquipmentSlot.Head => HeadClass,
        EquipmentSlot.Body => BodyClass,
        EquipmentSlot.Hands => HandsClass,
        EquipmentSlot.Feet => FeetClass,
        EquipmentSlot.MainHand => MainHandClass,
        EquipmentSlot.OffHand => OffHandClass,
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, "Unknown equipment slot."),
    };

    private static int SortCategoryOrder(ItemUse use) => use switch
    {
        ItemUse.Equipment => 0,
        ItemUse.Food => 1,
        ItemUse.Healing => 2,
        ItemUse.Light => 3,
        _ => 4,
    };

    private static Dictionary<ItemDefinitionId, ItemDefinition> BuildMirrorDefinitions()
    {
        Dictionary<ItemDefinitionId, ItemDefinition> defs = new(ItemCatalog.All.Count);
        foreach (CatalogItem item in ItemCatalog.All)
        {
            defs[item.DefinitionId] = item.Gear is GearProfile gear
                ? new ItemDefinition(
                    item.DefinitionId,
                    ItemKind.Unique,
                    1UL,
                    [ClassificationFor(gear.Slot)],
                    [],
                    new ItemEquipmentPolicy(1),
                    [])
                : new ItemDefinition(
                    item.DefinitionId,
                    ItemKind.Fungible,
                    item.MaxStack,
                    [],
                    [],
                    null,
                    []);
        }
        return defs;
    }

    private sealed class MirrorPackContainer : Container
    {
        internal MirrorPackContainer(EntityId owner) : base(owner)
        {
            Slots = [.. Enumerable.Range(0, InventorySlots.Count).Select(InventorySlots.Stack)];
            WearsApart = true;
        }
    }

    private sealed class ScreenSightRules : ISightRules
    {
        public string Self => PlayerThingId;
        public void About(List<RustyWorlds.Playing.Thing> things) { }
    }

    /// <summary>
    /// Virtual pack-screen mirror places sit at origin in <see cref="ScreenPlace"/>; real-world reach and barriers
    /// are enforced by <see cref="WorldThingsModule"/> before opening and during transfers, so unrelated world geometry
    /// at local origin (0,0,0) must not block opening the mirror UI.
    /// </summary>
    private sealed class ScreenBarrierRules : IBarrierRules
    {
        public bool Lets(Reaching what, in SpatialHit met) => true;
        public float Left(in SpatialHit first, in SpatialHit last) => 1f;
    }
}
