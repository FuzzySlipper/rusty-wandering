using System.Globalization;
using System.Numerics;
using CraftSurvive.Game.Modules.Actors;
using CraftSurvive.Game.Modules.Building;
using CraftSurvive.Game.Modules.Discovery;
using CraftSurvive.Game.Modules.Dungeons;
using CraftSurvive.Game.Modules.Handling;
using CraftSurvive.Game.Modules.Inventory;
using CraftSurvive.Game.Modules.Manipulation;
using CraftSurvive.Game.Modules.Noticing;
using CraftSurvive.Game.Modules.Rpg;
using CraftSurvive.Game.Modules.Terrain;
using CraftSurvive.Game.Modules.World;
using CraftSurvive.Game.Modules.WorldGen;
using Rusty.Engine;
using Rusty.Engine.Entities;
using Rusty.Engine.Mechanics;
using Rusty.Engine.Persistence;
using RustyWorlds.Actors;
using RustyWorlds.Between;
using RustyWorlds.Commands;
using RustyWorlds.Containers;
using RustyWorlds.Developing;
using RustyWorlds.Handling;
using RustyWorlds.Holding;
using RustyWorlds.Noticing;
using RustyWorlds.Places;
using RustyWorlds.Playing;
using RustyWorlds.Presentation;
using RustyWorlds.Time;
using RustyWorlds.Walking;
using VoxelAddress = CraftSurvive.Game.Modules.Terrain.VoxelAddress;

namespace CraftSurvive.Game.Modules.Things;

/// <summary>
/// Live world interactable supplied by another gameplay domain (town keeper, boat, sled, dungeon entrance,
/// or debug-room button) and surfaced through <see cref="WorldThingsModule"/>'s unified <c>E</c> use key (#13108).
/// </summary>
internal readonly record struct DynamicWorldThing(
    string Id,
    string Action,
    string Label,
    string Detail,
    Vector3 LocalPosition,
    float ReachMetres,
    Vector3 HalfExtents,
    Func<string?> Run,
    string? Refusal = null,
    bool UnaimedFallback = false,
    bool SkipBarrierCheck = false,
    string? OwnerGroup = null,
    ActorId? KeeperActorId = null,
    Verb? CustomVerb = null,
    bool OnlyGiveBack = false,
    EndpointCollider Collider = default);

/// <summary>
/// Outcome of discovering or interacting with a partial supply cache or ground drop bag (#13108).
/// </summary>
internal readonly record struct PartialTransferOutcome(
    string CacheId,
    int TakenItems,
    int RemainingItems,
    string Summary);

/// <summary>
/// Single owner of interactive world things in Wandering Years (#13108, <c>docs/things.md</c>):
/// wraps <see cref="RustyWorlds.Handling.Things"/>, <see cref="Doorways"/>, <see cref="Contents"/>,
/// <see cref="Uses"/>, <see cref="Pointing"/>, <see cref="UseKey"/>, and <see cref="ThingsOverlay"/> over
/// the shared <see cref="WorldBarriers"/> and <see cref="Holdings.Containers"/>.
/// <list type="bullet">
/// <item>Swinging doors for built <see cref="PieceKind.Doorway"/> frames, voxel <see cref="BlockEntityKind.Door"/> cells, and one-way Buried Prime tower gates (<see cref="OpensFrom"/>).</item>
/// <item>Partial caches (<see cref="WorldContainerKind.PoiCache"/>, <see cref="WorldContainerKind.TowerCache"/>, <see cref="WorldContainerKind.PlacedContainer"/>) that keep overflow across reloads.</item>
/// <item>Ground drop bags (<see cref="WorldContainerKind.GroundBag"/>, <see cref="Loose"/>, removed when empty, indexed by 128 m world squares and rebased cleanly on origin moves).</item>
/// <item>Unified <c>E</c> prompt &amp; execution across doors, caches, ground bags, keepers, boats, sled, dungeon entrances, and debug-room buttons.</item>
/// </list>
/// </summary>
internal sealed class WorldThingsModule : IProductModule, IActorMaker<object, object>, IRosterRules, IUseRules, IContentRules
{
    internal const string PlaceName = "overworld";
    internal const string SeparatePlaceName = "separate";
    internal const int WorldSquareMetres = 128;
    internal const int MaxGroundBags = 256;
    internal const float DefaultReachMetres = 4.0f;
    internal const float BagMergeRadiusMetres = 0.6f;
    internal const float DoorSwingSeconds = 0.6f;

    private const float ActiveThingRadiusMetres = 96f;
    private const float TowerGateReachMetres = 4.5f;
    private const float ContainerReachMetres = 3.6f;
    private const float DropHandsHeightMetres = 1.1f;
    private const float DropForwardMetres = 0.7f;
    private const float DropSupportSearchMetres = 512f;
    private const float BagMergeMaxVerticalMetres = 1.2f;
    private const float BagMergeTargetLiftMetres = 0.25f;
    private const float PlayerEyeToFeetMetres = 1.62f;
    private const float DoorwayCollisionHalfThickness = 0.14f;
    private const float TowerGateFaceProtrusionMetres = 0.08f;
    internal const float DefaultTowerGateShellDepthMetres = 1.0f;
    private const string DoorBlockedMessage = "Something is in the way.";

    private static readonly BodySize PlayerBody = new(0.35f, 1.8f);

    internal const string WorldUseTimeKey = "world-using";

    internal static readonly Verb OpenVerb = new("open", "Opens it.");
    internal static readonly Verb ShutVerb = new("shut", "Shuts it.");
    internal static readonly Verb TakeVerb = new("take", "Takes what fits into your pack.");
    internal static readonly Verb InspectVerb = new("inspect", "Looks inside.");
    internal static readonly Verb UseVerb = new("interact", "Uses it.");

    private static readonly Verb ContainerTakeVerb = new("take", "Takes something along, or as many of it as you say.")
    {
        Portions = true,
        Takes = WorldUseTimeKey,
    };

    private static readonly Verb ContainerPutVerb = new("put", "Puts something from your pack into what you have open.")
    {
        Portions = true,
        Takes = WorldUseTimeKey,
    };

    internal const string PutDownActionName = "put-down";
    internal const string ReleaseActionName = "release";
    internal const string ThrowActionName = "throw";

    private const float CarryHoldOpenSeconds = 0.30f;
    private const int CarryPutDownSlot = 2;
    private const int CarryThrowSlot = 6;
    private const int CarryReleaseSlot = 7;

    /// <summary>
    /// Fixed 8-direction clock placement for thing/person use verbs on the unified radial
    /// (<see cref="Radial.OfUses"/>, #13243, #13267) so talk, inspect, open/shut/put-down, take,
    /// use/lift, enter/leave, boat/sled/throw, and pry/release keep consistent directions across every object.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, int> UseVerbPlaces = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
    {
        ["talk"] = 0,
        ["ask"] = 0,
        ["inspect"] = 1,
        ["search"] = 1,
        ["open"] = 2,
        ["shut"] = 2,
        [PutDownActionName] = CarryPutDownSlot,
        ["take"] = 3,
        ["steal"] = 3,
        ["put"] = 3,
        ["give"] = 3,
        ["interact"] = 4,
        ["use"] = 4,
        ["button"] = 4,
        ["lift"] = 4,
        ["enter"] = 5,
        ["leave"] = 5,
        ["gate"] = 5,
        ["board"] = 6,
        ["boat"] = 6,
        ["sled"] = 6,
        [ThrowActionName] = CarryThrowSlot,
        ["pry"] = 7,
        [ReleaseActionName] = CarryReleaseSlot,
    };

    private static readonly Use OpenDoorUse = new(OpenVerb, "Open door") { Carries = 6f };
    private static readonly Use ShutDoorUse = new(ShutVerb, "Shut door") { Carries = 6f };
    private static readonly Use OpenGateUse = new(OpenVerb, "Open Ancient tower gate") { Carries = 10f };

    private readonly IEngineContext engine;
    private readonly Holdings holdings;
    private readonly WorldBarriers barriers;
    private readonly WorldFrame frame;
    private readonly Func<double, double, double> groundAt;
    private readonly Func<bool> inSeparateSpace;
    private readonly ProductSaveSlot<WorldThingsSnapshot> slot;
    private readonly ProductSaveSlot<CarryState> carrySlot;
    private readonly ProductSaveSlot<UseBridgeState> useBridgeSlot;
    private readonly WorldThingsPresenter presenter;

    private readonly EntityStore store = new();
    private Ledger<object, object> ledger = null!;
    private Roster roster = null!;
    private ActorId playerActor;
    private readonly RustyWorlds.Handling.Things things;
    private readonly RustyWorlds.Handling.Things separateThings;
    private Ownership worldOwnership = null!;
    private Ownership separateOwnership = null!;
    private readonly ItemContainers localContainers;
    private Contents contents = null!;
    private Contents separateContents = null!;
    private RustyWorlds.Handling.People people = null!;

    private Barriers? walkingBarriers;
    private Doorways? doorways;
    private WanderingCarrying? carrying;
    private Barriers? boundBarriers;
    private RustyWorlds.Handling.Things? boundThings;
    private static readonly BodySize LyingBody = new(0.35f, 0.35f);

    private Uses? uses;
    private UseBridge? useBridge;
    private PlayTime? boundPlayTime;
    private PlayTime? registeredPlayTime;
    private UseBridgeState? pendingRestoredUseBridge;
    private bool useBridgeDirty;
    private int savedUseBridgePendingCount;
    private bool hasLivePlayerPose;
    private Pointing? pointing;
    private Search? worldSearch;
    private Sight? worldSight;
    private RosterThings? worldRosterThings;
    private readonly List<Happening> worldSightEvents = [];
    private Func<IEnumerable<RustyWorlds.Playing.Thing>>? mapOnlyThingsProvider;
    private RustyWorlds.Playing.Actions? worldActions;
    private UseActions? worldUseActions;
    private CarryActions? worldCarryActions;
    private UseKey? useKey;
    private CommandRing? commandRing;
    private string? ringThingId;
    private bool carryRingOpen;
    private string? carryRingObjectId;
    private bool carryUsePressed;
    private float carryHoldSeconds;
    private readonly CommandsPage commandsPage = new();
    private string lastUseSaid = string.Empty;
    private ThingsOverlay? thingsOverlay;

    private GameActors? boundActors;
    private Roster? externalActorRoster;
    private Harm? externalActorHarm;
    private ActorId? externalPlayerActor;
    private HeldHands? boundHeldHands;
    private Func<string?, HeldItemSpec>? boundHeldSpecOf;
    private Func<Doing?>? boundPlayerDoingOf;
    private Func<bool>? boundHandBusy;
    private Func<Spot, Ground>? externalGroundCheck;
    private Func<CarryHand>? playerCarryHandProvider;
    private Func<ulong>? collisionRevisionProvider;
    private Func<string>? separatePlaceNameProvider;
    private Locations? locations;
    private ActorId? locationsPlayer;
    private Action<CarryImpact>? onCarryImpact;
    private Action<ActorId, string, Spot, Spot>? onCarriedMoved;

    // Witnessing over shared WanderingNoticingModule.Knowledge via TakingWitnesses (#13273).
    private WanderingNoticingModule? noticing;
    private Uniforms? boundUniforms;
    private Func<double>? witnessClock;
    private TakingWitnesses? taking;
    private DiscoveryPolicy discoveryPolicy = WanderingTaking.DefaultPolicy;
    private Func<Spot, Spot, bool> isCarriedOff = WanderingTaking.IsCarriedOffBoundary;
    private readonly Dictionary<ActorId, TownWitnessSnapshot> witnessMetaByActor = [];
    private readonly Dictionary<ActorId, EndpointCollider> actorColliders = [];
    private readonly Dictionary<string, EndpointCollider> thingColliders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ActorId> witnessActorByThingId = new(StringComparer.Ordinal);
    private readonly HashSet<ActorId> activeWitnessActors = [];
    private readonly HashSet<ActorId> syncedTownWitnessActors = [];
    private readonly HashSet<ActorId> previousPresentTownWitnesses = [];
    private readonly HashSet<ActorId> returnedTownWitnessActors = [];
    private readonly HashSet<ActorId> manualWitnessActors = [];
    private readonly HashSet<ActorId> hiddenWitnessActors = [];
    private readonly List<ActorId> carryOffWitnesses = [];
    private readonly List<Lot> claimedPackScratch = [];
    private readonly List<Learned> reportDeedScratch = [];
    private readonly HashSet<string> reportVictimSidesScratch = new(StringComparer.Ordinal);
    private readonly Dictionary<ActorId, HoldsThings> keeperReturnDestinations = [];
    private CarriedOffState? pendingRestoredCarriedOff;
    private readonly HashSet<string> seededTowns = new(StringComparer.Ordinal);
    private long localHappeningSeq = 1L;
    private long activeToldHappening = -1L;
    private long lastCalloutHappening = -1L;
    private string lastWitnessCallout = string.Empty;
    private Action<ActorId, string, UsedHow, string>? onWitnessCallout;
    private Action<ActorId, ActorId>? onWitnessToldOwner;
    private WorldThingUsedHandler? onUsed;
    private Action? onExternalTradeShelfMutated;
    private Action? onUseBridgeSettled;

    // Persisted door open flags (survive even when the piece/tower is outside active radius).
    private readonly Dictionary<string, bool> savedDoorOpen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TrackedDoor> doorsById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TrackedContainer> containersById = new(StringComparer.Ordinal);
    private readonly Dictionary<(int X, int Z), List<string>> containersBySquare = [];
    private readonly Dictionary<string, DynamicThingHandler> dynamicHandlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Container> transferringContainers = new(StringComparer.Ordinal);
    private readonly List<string> staleDynamicIds = [];
    private readonly Dictionary<string, (ActorId Id, BodySize Body)> syncedOccupants = new(StringComparer.Ordinal);
    private readonly HashSet<string> activeOccupantKeys = new(StringComparer.Ordinal);
    private readonly List<string> staleOccupantKeys = [];
    private readonly List<(ActorId Id, BodySize Body)> addedOccupants = [];
    private readonly List<string> warnings = [];

    private long nextBagSequence = 1L;
    private long syncedPieceRevision = -1L;
    private long syncedBlockRevision = -1L;
    private bool started;
    private bool dirty;
    private bool disposed;
    private string currentPlayerPlace = PlaceName;
    private string? lastOutcome;
    private bool actedInStep;
    private bool wasUseDown;
    private Vector3 lastPlayerFeetLocal;
    private float lastPlayerYaw;
    private Vector3 lastLookForward = -Vector3.UnitZ;
    private DynamicWorldThing? unaimedFallback;
    private Action? onInventoryMutated;
    private Action<string>? onNotice;
    private Action<string>? onRefused;
    private Action<PlannedUnderground.PlacedTower>? onTowerGateOpened;
    private Func<IEnumerable<(string Key, Vector3 LocalFeet, BodySize Body)>>? liveOccupants;
    private readonly List<DrawnWorldThing> drawnBuffer = [];

    internal WorldThingsModule(
        IEngineContext engine,
        ProductStore saves,
        SaveIdentity identity,
        Holdings holdings,
        WorldBarriers barriers,
        WorldFrame frame,
        Func<double, double, double> groundAt,
        Func<bool> inSeparateSpace,
        Action? onInventoryMutated = null,
        Action<string>? onNotice = null,
        Action<PlannedUnderground.PlacedTower>? onTowerGateOpened = null)
    {
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.holdings = holdings ?? throw new ArgumentNullException(nameof(holdings));
        this.barriers = barriers ?? throw new ArgumentNullException(nameof(barriers));
        this.frame = frame ?? throw new ArgumentNullException(nameof(frame));
        this.groundAt = groundAt ?? throw new ArgumentNullException(nameof(groundAt));
        this.inSeparateSpace = inSeparateSpace ?? throw new ArgumentNullException(nameof(inSeparateSpace));
        this.onInventoryMutated = onInventoryMutated;
        this.onNotice = onNotice;
        this.onTowerGateOpened = onTowerGateOpened;

        slot = new ProductSaveSlot<WorldThingsSnapshot>(engine, saves, SaveManifest.WorldThings, new WorldThingsCodec(identity));
        carrySlot = new ProductSaveSlot<CarryState>(engine, saves, SaveManifest.WorldCarrying, new CarryStateCodec(identity));
        useBridgeSlot = new ProductSaveSlot<UseBridgeState>(engine, saves, SaveManifest.WorldUseBridge, new UseBridgeStateCodec(identity));
        presenter = new WorldThingsPresenter(engine);

        store.Register(EngineComponentTypes.Transform);
        things = new RustyWorlds.Handling.Things(store, this, warnings.Add);
        separateThings = new RustyWorlds.Handling.Things(store, this, warnings.Add);
        // Keep local radial Search Contents on a Histories-free ItemContainers wrapper over the same InventoryStore
        // so Holdings.Provenance.Contents stays the single authoritative Histories binding while radial Take/Number
        // keeps followed stacks unstacked (#13243, #13247).
        localContainers = new ItemContainers(
            holdings.Store,
            ResolveLocalDefinition,
            details: new FollowedBridgeDetails(holdings.Histories),
            marks: holdings.Marks);
        InitializeActorSpace(desiredPlayerId: null);
    }

    private void InitializeActorSpace(ActorId? desiredPlayerId)
    {
        ActorOrigin origin = ActorOrigin.Named("player");
        ledger = new Ledger<object, object>(this);
        if (desiredPlayerId is ActorId explicitId)
        {
            ledger.Restore(new LedgerState<object, object>(0,
            [
                new LedgerEntry<object, object>(explicitId, origin),
            ]));
            roster = new Roster(store, ledger, this, now: 0d);
            roster.Send(explicitId, Whereabouts.At(new Spot(PlaceName, Vector3.Zero)));
            roster.Step(0d);
            playerActor = explicitId;
        }
        else
        {
            roster = new Roster(store, ledger, this, now: 0d);
            roster.Belong(PlaceName, [new(origin, new Spot(PlaceName, Vector3.Zero))]);
            roster.Step(0d);
            playerActor = ledger.Know(origin);
        }

        worldOwnership = new Ownership(things, ledger, holdings.Marks, holdings.Provenance);
        separateOwnership = new Ownership(separateThings, ledger, holdings.Marks, holdings.Provenance);
        contents = new Contents(things, ledger, roster, localContainers, this)
        {
            JoinsWithin = BagMergeRadiusMetres,
            Ownership = worldOwnership,
            Take = new Use(ContainerTakeVerb, "Take"),
            Put = new Use(ContainerPutVerb, "Put in"),
        };
        separateContents = new Contents(separateThings, ledger, roster, localContainers, this)
        {
            JoinsWithin = BagMergeRadiusMetres,
            Ownership = separateOwnership,
            Take = new Use(ContainerTakeVerb, "Take"),
            Put = new Use(ContainerPutVerb, "Put in"),
        };
        people = new RustyWorlds.Handling.People(roster, PlayerBody, who => who == playerActor ? "player" : $"actor-{who.Value}");

        if (roster.TryGet(playerActor, out Actor? playerStanding) && playerStanding is not null)
            AttachLocalPlayerPack(playerStanding);
    }

    private void AttachLocalPlayerPack(Actor playerStanding)
    {
        if (playerStanding.Has<HoldsThings>()) return;
        Holder? provenanceHolder = holdings.Pack.Holder;
        playerStanding.Give(new HoldsThings(contents, holdings.Pack, playerActor));
        holdings.Pack.Holder = provenanceHolder;
    }

    private static ItemDefinition ResolveLocalDefinition(ItemDefinitionId item) =>
        Trading.FrontierCurrency.TryGetDefinition(item, out ItemDefinition coin) ? coin
        : ItemCatalog.TryOfUnique(item, out CatalogItem unique) ? ItemCatalog.UniqueDefinitionOf(unique)
        : ItemCatalog.Of(item).Definition;

    private ActorId LocationsPlayerActor => locationsPlayer ?? boundActors?.Player ?? externalPlayerActor ?? playerActor;

    private bool IsSeparateNow => locations is not null
        ? locations.Of(LocationsPlayerActor).InApartPlace
        : inSeparateSpace();

    /// <summary>Whether the player currently has a live resident body in the scene (false during map travel or while away, #13416).</summary>
    internal bool HasLivePlayerBody => locations is null || locations.HasLiveBody(LocationsPlayerActor);

    /// <summary>Underlying Rusty Worlds <see cref="RustyWorlds.Handling.Things"/> registry for the active space (overworld or separate).</summary>
    internal RustyWorlds.Handling.Things Things => ActiveThings;

    private RustyWorlds.Handling.Things ActiveThings => IsSeparateNow ? separateThings : things;

    /// <summary>Underlying Rusty Worlds <see cref="RustyWorlds.Playing.Sight"/> wired with <see cref="Locations"/> and <see cref="RosterThings"/> (#13416).</summary>
    internal Sight Sight { get { EnsureSessionBound(); return worldSight!; } }

    /// <summary>Underlying Rusty Worlds <see cref="RustyWorlds.Playing.RosterThings"/> wired with <see cref="Locations"/> (#13416).</summary>
    internal RosterThings RosterThings { get { EnsureSessionBound(); return worldRosterThings!; } }

    /// <summary>Underlying Rusty Worlds <see cref="RustyWorlds.Handling.Contents"/> bridge shared with <see cref="Holdings.Provenance"/> (#13247).</summary>
    internal Contents Contents => holdings.Provenance.Contents;

    /// <summary>Underlying Rusty Worlds <see cref="RustyWorlds.Handling.Uses"/> bound to the active session's <see cref="Barriers"/>.</summary>
    internal Uses Uses { get { EnsureSessionBound(); return uses!; } }

    /// <summary>Live screen-to-world <see cref="RustyWorlds.Handling.UseBridge"/> bound to <see cref="Uses"/> (#13417).</summary>
    internal UseBridge Bridge { get { EnsureSessionBound(); return useBridge!; } }

    /// <summary>Verb name used for container takes in the active space (<see cref="Contents.Take"/>).</summary>
    internal string TakeVerbName => (IsSeparateNow ? separateContents : contents).Take.Verb.Name;

    /// <summary>Verb name used for container puts in the active space (<see cref="Contents.Put"/>).</summary>
    internal string PutVerbName => (IsSeparateNow ? separateContents : contents).Put.Verb.Name;

    /// <summary>Latest player-facing outcome text from world uses or transfers.</summary>
    internal string? LastOutcome => lastOutcome;

    /// <summary>Whether tracked container <paramref name="containerId"/> is owned by another party.</summary>
    internal bool IsOwnedContainer(string containerId) =>
        containersById.TryGetValue(containerId, out TrackedContainer? entry) && IsOwnedByOther(entry);

    /// <summary>Binds the game's shared <see cref="PlayTime"/> so timed screen-to-world uses honour held-fast and waiting-world policies (#13417).</summary>
    internal void BindPlayTime(PlayTime playTime)
    {
        ArgumentNullException.ThrowIfNull(playTime);
        boundPlayTime = playTime;
        if (!ReferenceEquals(registeredPlayTime, playTime))
        {
            registeredPlayTime = playTime;
            playTime.Takes(WorldUseTimeKey, () => (uses is not null && uses.Busy(playerActor)) || HasPendingRestoredBridgeForPlayer());
        }
        if (uses is not null && !ReferenceEquals(uses.Play, playTime) && boundBarriers is not null && boundThings is not null)
            RebindSession(boundBarriers, boundThings);
    }

    /// <summary>Registers or clears an explicit <see cref="EndpointCollider"/> for actor <paramref name="who"/> (#13417).</summary>
    internal void RegisterActorCollider(ActorId who, EndpointCollider collider)
    {
        if (collider.IsSet) actorColliders[who] = collider;
        else actorColliders.Remove(who);
    }

    /// <summary>Reads the registered <see cref="EndpointCollider"/> for actor <paramref name="who"/> (#13417).</summary>
    internal EndpointCollider ColliderOfActor(ActorId who) => ResolveActorCollider(who);

    /// <summary>Registers or clears an explicit <see cref="EndpointCollider"/> for usable thing <paramref name="thingId"/> (#13417).</summary>
    internal void RegisterThingCollider(string thingId, EndpointCollider collider)
    {
        if (string.IsNullOrWhiteSpace(thingId)) return;
        if (collider.IsSet) thingColliders[thingId] = collider;
        else thingColliders.Remove(thingId);
    }

    /// <summary>Whether restored <see cref="UseBridgeState"/> is still awaiting live player pose or trade shelf binding (#13417).</summary>
    internal bool HasPendingRestoredUseBridge => pendingRestoredUseBridge is { Pending.Count: > 0 };

    /// <summary>Reads current pending screen-to-world uses as plain-value <see cref="UseBridgeState"/> (#13417).</summary>
    internal UseBridgeState ReadUseBridge() =>
        pendingRestoredUseBridge ?? ToWorldUseBridgeState(useBridge?.Read());

    /// <summary>Restores pending screen-to-world uses immediately into live <see cref="Bridge"/> (#13417).</summary>
    internal void RestoreUseBridge(UseBridgeState? saved)
    {
        EnsureSessionBound();
        pendingRestoredUseBridge = null;
        useBridge!.Restore(ToLocalUseBridgeState(saved));
        useBridgeDirty = true;
    }

    /// <summary>
    /// Resolves any deferred restored <see cref="UseBridgeState"/> once live player pose and town trade shelves
    /// have finished synchronizing on reload, allowing genuinely missing <c>shop-shelf:*</c> targets to settle
    /// cleanly as <see cref="UsedHow.BrokeOff"/> without discarding live trade-shelf takes prior to placement (#13417).
    /// </summary>
    internal void CompleteRestoredUseBridgeSync()
    {
        EnsureSessionBound();
        TryFlushRestoredUseBridge(forceMissing: true);
    }

    /// <summary>Underlying Rusty Worlds <see cref="RustyWorlds.Handling.Pointing"/> instance.</summary>
    internal Pointing Pointing { get { EnsureSessionBound(); return pointing!; } }

    /// <summary>Underlying Rusty Worlds <see cref="RustyWorlds.Handling.UseKey"/> instance.</summary>
    internal UseKey UseKey { get { EnsureSessionBound(); return useKey!; } }

    /// <summary>Underlying live container <see cref="RustyWorlds.Handling.Search"/> bound to the active space (#13243).</summary>
    internal Search Search { get { EnsureSessionBound(); return worldSearch!; } }

    /// <summary>Underlying <see cref="RustyWorlds.Handling.UseActions"/> wiring container portion verbs into <see cref="DispatchAsked"/> (#13243).</summary>
    internal UseActions UseActions { get { EnsureSessionBound(); return worldUseActions!; } }

    /// <summary>Underlying <see cref="RustyWorlds.Handling.CarryActions"/> wired into <see cref="WorldActions"/> for the active session (#13267).</summary>
    internal CarryActions CarryActions { get { EnsureSessionBound(); return worldCarryActions!; } }

    /// <summary>Underlying <see cref="RustyWorlds.Playing.Actions"/> owning session-bound use and carry actions (#13243, #13267).</summary>
    internal RustyWorlds.Playing.Actions WorldActions { get { EnsureSessionBound(); return worldActions!; } }

    /// <summary>Authoritative live <see cref="CarryHand"/> for the player (#13267).</summary>
    internal CarryHand CurrentCarryHand() => ResolvePlayerCarryHand();

    /// <summary>Underlying unified <see cref="RustyWorlds.Commands.CommandRing"/> for thing/container radials (#13243).</summary>
    internal CommandRing CommandRing { get { EnsureSessionBound(); return commandRing!; } }

    /// <summary>Marks a world container shut or open so <see cref="Search.WhyCannotTake"/> and <see cref="CommandRing.Update"/> step back cleanly (#13243).</summary>
    internal void SetContainerShut(string containerId, bool shut, string? reason = null)
    {
        if (!containersById.TryGetValue(containerId, out TrackedContainer? entry))
            return;
        entry.ShutReason = shut ? (string.IsNullOrWhiteSpace(reason) ? contents.IsShut : reason) : null;
    }

    /// <summary>Underlying Rusty Worlds <see cref="RustyWorlds.Handling.Ownership"/> for the active space (#13267).</summary>
    internal Ownership Ownership => IsSeparateNow ? separateOwnership : worldOwnership;

    /// <summary>Shared Wandering physical carrying owner over Engine Dynamics and <see cref="WorldBarriers"/> (#13267).</summary>
    internal WanderingCarrying Carrying { get { EnsureSessionBound(); return carrying!; } }

    /// <summary>The loose object currently carried by the player, or null.</summary>
    internal string? CarriedByPlayer => carrying?.CarriedByPlayer;

    /// <summary>Whether the player is currently carrying a loose physical object.</summary>
    internal bool IsCarryingPlayer => carrying?.IsPlayerCarrying == true;

    /// <summary>Hands currently occupied by carried loose physical objects.</summary>
    internal Hands PlayerOccupiedCarryHands => carrying?.PlayerOccupiedHands ?? Hands.None;

    /// <summary>Player <see cref="ActorId"/> used for use/carry calls.</summary>
    internal ActorId PlayerActor => playerActor;

    /// <summary>Resolves the deterministic <see cref="ActorId"/> for <paramref name="origin"/> in this module's <see cref="Ledger"/> (#13273).</summary>
    internal ActorId KnowOrigin(ActorOrigin origin) => ledger.Know(origin);

    /// <summary>Raised once per deduplicated significant carry impact (#13267).</summary>
    internal event Action<CarryImpact>? OnCarryImpact
    {
        add => onCarryImpact += value;
        remove => onCarryImpact -= value;
    }

    /// <summary>Raised as a carried loose object moves from its lift origin (extension point for Wave 3 #13273).</summary>
    internal event Action<ActorId, string, Spot, Spot>? OnCarriedMoved
    {
        add => onCarriedMoved += value;
        remove => onCarriedMoved -= value;
    }

    /// <summary>Callback invoked whenever <see cref="Told(in Used)"/> observes a live use event (#13418).</summary>
    internal delegate void WorldThingUsedHandler(in Used used);

    /// <summary>Raised from <see cref="Told(in Used)"/> so player-blind adapters and screens share the single <see cref="Uses"/> stream (#13418).</summary>
    internal event WorldThingUsedHandler? OnUsed
    {
        add => onUsed += value;
        remove => onUsed -= value;
    }

    /// <summary>Snapshot of one world thing or active witness for player-blind <see cref="Sight"/> projection (#13418).</summary>
    internal readonly record struct WorldThingSightSnapshot(
        string Id,
        ThingKind Kind,
        string Sort,
        Vector3 FeetLocal,
        BodySize Body,
        Placed? Stands,
        bool IsDoor,
        bool DoorOpen,
        bool DoorWaits,
        string? Label,
        bool IsOwned);

    /// <summary>Active <see cref="Contents"/> owner for the current space (overworld or separate, #13418).</summary>
    internal Contents ActiveContents => inSeparateSpace() ? separateContents : contents;

    /// <summary>Scene-aligned witness &amp; player <see cref="Roster"/> owned by this module (#13418).</summary>
    internal Roster WitnessRoster => roster;

    /// <summary>Whether any tracked door is currently swinging open or shutting (#13418).</summary>
    internal bool AnyDoorTransitioning()
    {
        foreach (TrackedDoor door in doorsById.Values)
        {
            if (door.Openable.State is Opened.Opening or Opened.Shutting)
                return true;
        }
        return false;
    }

    /// <summary>Returns the canonical Channel 2 runner name for an actor in <see cref="WitnessRoster"/> (#13418).</summary>
    internal string WitnessNameOf(ActorId id)
    {
        if (id == playerActor) return WanderingNoticingIds.PlayerId;
        return witnessMetaByActor.TryGetValue(id, out TownWitnessSnapshot meta)
            ? meta.HolderId
            : id.ToString();
    }

    /// <summary>Returns all registered witness holder identifiers in deterministic order for Channel 2 truth inspection (#13418).</summary>
    internal IReadOnlyList<string> WitnessHolderIds() =>
        [.. witnessMetaByActor.Values.Select(m => m.HolderId).Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal)];

    /// <summary>True when <paramref name="containerId"/> is an owned world container whose contents require minded taking (#13418).</summary>
    internal bool IsContainerOwned(string? containerId) =>
        !string.IsNullOrWhiteSpace(containerId)
        && containersById.TryGetValue(containerId, out TrackedContainer? entry)
        && !string.IsNullOrWhiteSpace(entry.OwnerGroup);

    /// <summary>Returns all live stock containers (player pack + active space containers) in deterministic order for Channel 2 <see cref="QaTruth.ReadStock"/> (#13418).</summary>
    internal IReadOnlyList<(string Holder, HoldsThings Container)> SnapshotStockContainers()
    {
        EnsureSessionBound();
        bool separate = inSeparateSpace();
        List<(string Holder, HoldsThings Container)> result = [];
        if (PlayerPackHolds is HoldsThings pack)
            result.Add((WanderingNoticingIds.PlayerId, pack));
        foreach (TrackedContainer entry in containersById.Values.OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            if ((entry.Ephemeral && !separate) || entry.Holds is null) continue;
            result.Add((entry.Id, entry.Holds));
        }
        return result;
    }

    private static readonly BodySize ContainerSightBody = new(0.55f, 0.95f);

    /// <summary>Gathers deterministic local-space snapshots of active doors, containers, and witnesses for player-blind <see cref="Sight"/> (#13418).</summary>
    internal void GatherSightSnapshots(List<WorldThingSightSnapshot> into)
    {
        ArgumentNullException.ThrowIfNull(into);
        EnsureSessionBound();
        bool separate = inSeparateSpace();

        if (!separate)
        {
            foreach (TrackedDoor door in doorsById.Values.OrderBy(d => d.Id, StringComparer.Ordinal))
            {
                if (!things.TryGet(door.Id, out Usable usable)) continue;
                Vector3 centerLocal = WorldToLocal(door.WorldX, door.WorldY, door.WorldZ);
                Vector3 feetLocal = centerLocal - new Vector3(0f, door.Height * 0.5f, 0f);
                into.Add(new WorldThingSightSnapshot(
                    door.Id,
                    ThingKind.Place,
                    door.Kind == DoorKind.TowerGate ? "gate" : "door",
                    feetLocal,
                    new BodySize(door.Width * 0.5f, door.Height),
                    usable.Placed,
                    IsDoor: true,
                    DoorOpen: !door.Openable.Shut,
                    DoorWaits: door.Openable.Waits,
                    Label: door.Kind == DoorKind.TowerGate ? "gate" : "door",
                    IsOwned: false));
            }
        }

        RustyWorlds.Handling.Things active = ActiveThings;
        foreach (TrackedContainer container in containersById.Values.OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            if (container.Ephemeral != separate) continue;
            if (!active.TryGet(container.Id, out Usable usable)) continue;
            Vector3 feetLocal = WorldToLocal(container.WorldX, container.WorldY, container.WorldZ);
            into.Add(new WorldThingSightSnapshot(
                container.Id,
                ThingKind.Something,
                SightSortFor(container.Kind),
                feetLocal,
                ContainerSightBody,
                usable.Placed,
                IsDoor: false,
                DoorOpen: container.Opened,
                DoorWaits: false,
                Label: container.DisplayLabel ?? ContainerDisplayName(container.Kind),
                IsOwned: !string.IsNullOrWhiteSpace(container.OwnerGroup)));
        }

        if (!separate)
        {
            foreach (ActorId id in roster.Here.OrderBy(WitnessNameOf, StringComparer.Ordinal))
            {
                if (id == playerActor) continue;
                Standing standing = roster.StandingOf(id);
                string sort = witnessMetaByActor.TryGetValue(id, out TownWitnessSnapshot meta) && !string.IsNullOrWhiteSpace(meta.Side)
                    ? "keeper"
                    : "person";
                string? label = witnessMetaByActor.TryGetValue(id, out TownWitnessSnapshot m) ? m.DisplayName : null;
                into.Add(new WorldThingSightSnapshot(
                    WitnessNameOf(id),
                    ThingKind.Someone,
                    sort,
                    standing.Feet,
                    standing.Body,
                    Stands: null,
                    IsDoor: false,
                    DoorOpen: false,
                    DoorWaits: false,
                    Label: label,
                    IsOwned: false));
            }
        }
    }

    private static string SightSortFor(WorldContainerKind kind) => kind switch
    {
        WorldContainerKind.MarketStall => "stall",
        WorldContainerKind.SupplyCrate or WorldContainerKind.HeavyCrate => "crate",
        WorldContainerKind.PlacedContainer => "chest",
        WorldContainerKind.GroundBag => "bag",
        WorldContainerKind.Keg => "keg",
        WorldContainerKind.SmallParcel => "parcel",
        WorldContainerKind.LooseGoods => "goods",
        WorldContainerKind.CampSupplies => "supplies",
        _ => "cache",
    };

    /// <summary>Produces a deterministic fingerprint of active doors, containers, player pack, and carried objects for <see cref="ITypedGame.Everything"/> (#13418).</summary>
    internal string FingerprintState()
    {
        EnsureSessionBound();
        bool separate = inSeparateSpace();
        System.Text.StringBuilder sb = new();
        sb.Append(separate ? "sep" : "over");
        if (!separate)
        {
            foreach (TrackedDoor door in doorsById.Values.OrderBy(d => d.Id, StringComparer.Ordinal))
                sb.Append("|d:").Append(door.Id).Append('=').Append(door.Openable.State).Append(':').Append(MathF.Round(door.Openable.Far, 2).ToString("0.00", CultureInfo.InvariantCulture));
        }
        if (PlayerPackHolds is HoldsThings pack)
        {
            sb.Append("|p:");
            foreach (Lot lot in pack.Lots.OrderBy(l => l.Item.Value, StringComparer.Ordinal).ThenBy(l => l.Key, StringComparer.Ordinal))
            {
                Mark m = lot.Unique is EntityId uid
                    ? holdings.Marks.Of(uid)
                    : lot.Stack is InventoryStackId sid
                        ? holdings.Marks.Of(new StackPlace(holdings.Pack.Owner, sid))
                        : Mark.None;
                sb.Append(lot.Item.Value).Append('x').Append(lot.Count).Append(':').Append(m.Of.Group ?? "").Append(',');
            }
        }
        foreach (TrackedContainer c in containersById.Values.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            if (c.Ephemeral != separate) continue;
            sb.Append("|c:").Append(c.Id).Append('=').Append(c.Opened ? '1' : '0').Append(':').Append(c.OwnerGroup ?? "");
            if (c.Holds is HoldsThings holds)
            {
                sb.Append('[');
                foreach (Lot lot in holds.Lots.OrderBy(l => l.Item.Value, StringComparer.Ordinal).ThenBy(l => l.Key, StringComparer.Ordinal))
                    sb.Append(lot.Item.Value).Append('x').Append(lot.Count).Append(',');
                sb.Append(']');
            }
        }
        if (carrying is not null)
        {
            List<CarryPose> poses = [];
            carrying.Active.ReadAll(poses);
            foreach (CarryPose pose in poses.OrderBy(p => p.Id, StringComparer.Ordinal))
            {
                sb.Append("|k:").Append(pose.Id).Append('=').Append(pose.Phase).Append(':')
                    .Append(MathF.Round(pose.Centre.X, 2).ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
                    .Append(MathF.Round(pose.Centre.Y, 2).ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
                    .Append(MathF.Round(pose.Centre.Z, 2).ToString("0.00", CultureInfo.InvariantCulture));
            }
        }
        return sb.ToString();
    }

    /// <summary>Raised immediately when a town witness speaks up about a minded reach or carry-off (#13273).</summary>
    internal event Action<ActorId, string, UsedHow, string>? OnWitnessCallout
    {
        add => onWitnessCallout += value;
        remove => onWitnessCallout -= value;
    }

    /// <summary>Discovery policy applied by <see cref="StopMinded"/> (settled default: <see cref="DiscoveryPolicy.Prevented"/>, #13273).</summary>
    internal DiscoveryPolicy DiscoveryPolicy
    {
        get => discoveryPolicy;
        set => discoveryPolicy = value;
    }

    /// <summary>Active <see cref="TakingWitnesses"/> bound to the current session's <see cref="Barriers"/> and <see cref="WanderingNoticingModule.Uniforms"/> (#13273).</summary>
    internal TakingWitnesses? Taking
    {
        get
        {
            EnsureSessionBound();
            return taking;
        }
    }

    /// <summary>Bound shared <see cref="Uniforms"/> writing deeds directly into <see cref="WanderingNoticingModule.Knowledge"/> (#13273).</summary>
    internal Uniforms? WitnessUniforms => boundUniforms;

    /// <summary>Most recent witness spoken callout emitted on a minded reach or carry-off (#13273).</summary>
    internal string LastWitnessCallout => lastWitnessCallout;

    /// <summary>Boundary predicate deciding when carrying an owned loose object crosses into a carry-off (#13273).</summary>
    internal Func<Spot, Spot, bool> IsCarriedOff
    {
        get => isCarriedOff;
        set => isCarriedOff = value ?? WanderingTaking.IsCarriedOffBoundary;
    }

    /// <summary>Player's live <see cref="HoldsThings"/> pack component on <see cref="roster"/> (#13273).</summary>
    internal HoldsThings? PlayerPackHolds =>
        roster.TryGet(playerActor, out Actor? actor) && actor is not null && actor.TryGet(out HoldsThings? pack)
            ? pack
            : null;

    /// <summary>True when the player's pack currently carries any marked item claimed by <paramref name="recipient"/> (person or group member, #13273 R13273-3).</summary>
    internal bool HasClaimedPackItemsFor(ActorId recipient) => TryGetClaimedPackOwnerGroup(recipient, out _);

    /// <summary>
    /// True when the player's pack carries any marked item claimed by <paramref name="recipient"/>, returning the first
    /// claimed item's <see cref="Owner.Group"/> (if group-owned) so returns route back to that exact group's container (#13273 R13273-3).
    /// </summary>
    internal bool TryGetClaimedPackOwnerGroup(ActorId recipient, out string? ownerGroup)
    {
        ownerGroup = null;
        if (PlayerPackHolds is not HoldsThings pack) return false;
        Ownership activeOwnership = inSeparateSpace() ? separateOwnership : worldOwnership;
        claimedPackScratch.Clear();
        activeOwnership.Claimed(recipient, pack, claimedPackScratch);
        if (claimedPackScratch.Count == 0) return false;

        for (int i = 0; i < claimedPackScratch.Count; i++)
        {
            Lot lot = claimedPackScratch[i];
            Mark mark = lot.Unique is EntityId uid
                ? holdings.Marks.Of(uid)
                : lot.Stack is InventoryStackId stackId
                    ? holdings.Marks.Of(new StackPlace(holdings.Pack.Owner, stackId))
                    : RustyWorlds.Containers.Mark.None;
            if (!string.IsNullOrWhiteSpace(mark.Of.Group))
            {
                ownerGroup = mark.Of.Group;
                break;
            }
        }
        return true;
    }

    /// <summary>Reads the live <see cref="HoldsThings"/> component of tracked container <paramref name="containerId"/> (#13273).</summary>
    internal bool TryGetContainerHolds(string containerId, out HoldsThings? holds)
    {
        if (containersById.TryGetValue(containerId, out TrackedContainer? entry) && entry.Holds is not null)
        {
            holds = entry.Holds;
            return true;
        }
        holds = null;
        return false;
    }

    /// <summary>
    /// Binds shared <see cref="WanderingNoticingModule"/> so all minded taking, carry-off, return, and tell-on
    /// witness records flow into the single <see cref="WanderingNoticingModule.Knowledge"/> store via
    /// <see cref="Uniforms.WitnessedDeed"/> (#13273).
    /// </summary>
    internal void BindWitnessing(WanderingNoticingModule noticingModule, Func<double>? clockOverride = null)
    {
        ArgumentNullException.ThrowIfNull(noticingModule);
        noticing = noticingModule;
        boundUniforms = noticingModule.Uniforms;
        witnessClock = clockOverride ?? (() => noticingModule.ClockNow);
        foreach (TownWitnessSnapshot meta in witnessMetaByActor.Values)
            noticing.RegisterHolderMeta(meta.HolderId, meta.DisplayName, meta.Side);
        if (boundBarriers is not null)
        {
            Ownership activeOwnership = IsSeparateNow ? separateOwnership : worldOwnership;
            taking = CreateTakingWitnesses(boundBarriers, activeOwnership);
        }
    }

    /// <summary>
    /// Synchronizes live town residents/keepers into <see cref="WorldThingsModule"/>'s scene-aligned witness roster
    /// so <see cref="TakingWitnesses"/> evaluates sight, facing, and hearing over exact <see cref="WorldBarriers"/> (#13273).
    /// </summary>
    internal void SyncTownWitnesses(IEnumerable<TownWitnessSnapshot> witnesses)
    {
        ArgumentNullException.ThrowIfNull(witnesses);
        EnsureSessionBound();
        bool separate = IsSeparateNow || !HasLivePlayerBody;
        HashSet<ActorId> seenActive = [];
        bool rosterMutated = false;

        foreach (TownWitnessSnapshot w in witnesses)
        {
            ActorId id = ledger.Know(w.Origin);
            witnessMetaByActor[id] = w;
            if (w.Collider.IsSet) actorColliders[id] = w.Collider;
            else actorColliders.Remove(id);
            noticing?.RegisterHolderMeta(w.HolderId, w.DisplayName, w.Side);
            if (!string.IsNullOrWhiteSpace(w.KeeperThingId))
                witnessActorByThingId[w.KeeperThingId] = id;

            bool activeHere = !separate && w.CanSeeAndHear;
            if (activeHere)
            {
                seenActive.Add(id);
                Vector3 localFeet = frame.ToLocal(w.WorldFeet);
                if (!roster.TryGet(id, out _))
                {
                    roster.Send(id, Whereabouts.At(new Spot(PlaceName, w.WorldFeet, w.FacingYawRadians)));
                    rosterMutated = true;
                }
                else
                {
                    if (hiddenWitnessActors.Remove(id))
                        roster.Show(id);
                    roster.Walk(id, localFeet, w.FacingYawRadians);
                }
            }
            else if (roster.TryGet(id, out _) && hiddenWitnessActors.Add(id))
            {
                roster.Hide(id, "unavailable");
            }
        }

        foreach (ActorId prev in syncedTownWitnessActors)
        {
            if (!seenActive.Contains(prev)
                && !manualWitnessActors.Contains(prev)
                && roster.TryGet(prev, out _)
                && hiddenWitnessActors.Add(prev))
            {
                actorColliders.Remove(prev);
                roster.Hide(prev, "unavailable");
            }
        }

        syncedTownWitnessActors.Clear();
        returnedTownWitnessActors.Clear();
        foreach (ActorId id in seenActive)
        {
            syncedTownWitnessActors.Add(id);
            if (!previousPresentTownWitnesses.Contains(id))
                returnedTownWitnessActors.Add(id);
        }
        RebuildActiveWitnessActors();

        if (rosterMutated)
        {
            roster.Step(0d);
            foreach (ActorId id in seenActive)
            {
                if (witnessMetaByActor.TryGetValue(id, out TownWitnessSnapshot w) && roster.TryGet(id, out _))
                {
                    roster.Reshape(id, new Body(w.Body));
                    roster.Walk(id, frame.ToLocal(w.WorldFeet), w.FacingYawRadians);
                }
            }
        }

        ReportWitnessedDeedsToPresentOwners(returnedTownWitnessActors);
        previousPresentTownWitnesses.Clear();
        foreach (ActorId id in seenActive)
            previousPresentTownWitnesses.Add(id);
    }

    /// <summary>
    /// Connects live town presence and returning-owner transitions to <see cref="TakingWitnesses.TellOn"/>:
    /// whenever a present conscious town witness holds a witnessed taking deed against an owner group or person,
    /// and a relevant conscious owner either just returned outdoors/to their counter in town or is within clear
    /// outdoor speaking distance (<see cref="WanderingTaking.TownReportRangeMetres"/>), the witness passes the
    /// account to the owner through <see cref="Knowledge.Hears"/> (<see cref="How.Told"/>, #13273 R13273-1).
    /// </summary>
    private void ReportWitnessedDeedsToPresentOwners(HashSet<ActorId> returnedOwners)
    {
        if (taking is null || noticing is null || IsSeparateNow || !HasLivePlayerBody || syncedTownWitnessActors.Count < 2)
            return;

        string playerMatter = noticing.Uniforms.MatterOf(WanderingNoticingIds.PlayerId);
        double now = noticing.ClockNow;
        Barriers liveBarriers = barriers.Current;

        foreach (ActorId witnessId in syncedTownWitnessActors)
        {
            if (!witnessMetaByActor.TryGetValue(witnessId, out TownWitnessSnapshot witnessMeta)
                || !witnessMeta.CanSeeAndHear
                || string.IsNullOrEmpty(witnessMeta.HolderId))
            {
                continue;
            }

            reportDeedScratch.Clear();
            noticing.Knowledge.OfMatter(witnessMeta.HolderId, playerMatter, now, reportDeedScratch);
            if (reportDeedScratch.Count == 0) continue;

            reportVictimSidesScratch.Clear();
            for (int i = 0; i < reportDeedScratch.Count; i++)
            {
                Account account = reportDeedScratch[i].Account;
                if (Uniforms.IsDeed(account) && !string.IsNullOrEmpty(account.Who))
                    reportVictimSidesScratch.Add(account.Who);
            }
            if (reportVictimSidesScratch.Count == 0) continue;

            Vector3 witnessEyeLocal = frame.ToLocal(witnessMeta.WorldFeet) + (Vector3.UnitY * MathF.Max(0.9f, witnessMeta.Body.Height * 0.85f));
            foreach (ActorId ownerId in syncedTownWitnessActors)
            {
                if (ownerId == witnessId) continue;
                if (!witnessMetaByActor.TryGetValue(ownerId, out TownWitnessSnapshot ownerMeta)
                    || !ownerMeta.CanSeeAndHear
                    || string.IsNullOrEmpty(ownerMeta.HolderId))
                {
                    continue;
                }

                if (!MatchesAnyVictimSide(ownerMeta, reportVictimSidesScratch))
                    continue;

                bool canReport = returnedOwners.Contains(ownerId);
                if (!canReport)
                {
                    float dist = Vector3.Distance(witnessMeta.WorldFeet, ownerMeta.WorldFeet);
                    if (dist <= WanderingTaking.TownReportRangeMetres)
                    {
                        Vector3 ownerEyeLocal = frame.ToLocal(ownerMeta.WorldFeet) + (Vector3.UnitY * MathF.Max(0.9f, ownerMeta.Body.Height * 0.85f));
                        EndpointCollider witnessCollider = ResolveActorCollider(witnessId);
                        EndpointCollider ownerCollider = ResolveActorCollider(ownerId);
                        canReport = !liveBarriers.Stops(Reaching.Look, witnessEyeLocal, ownerEyeLocal, in witnessCollider, in ownerCollider);
                    }
                }

                if (canReport && TellOn(witnessId, ownerId))
                    onWitnessToldOwner?.Invoke(witnessId, ownerId);
            }
        }
    }

    private static bool MatchesAnyVictimSide(in TownWitnessSnapshot candidate, HashSet<string> victimSides)
    {
        if (!string.IsNullOrEmpty(candidate.HolderId) && victimSides.Contains(candidate.HolderId))
            return true;
        if (!string.IsNullOrEmpty(candidate.Side) && victimSides.Contains(WanderingNoticingModule.NormalizeSideId(candidate.Side)))
            return true;
        if (candidate.OwnedGroups is { Count: > 0 } groups)
        {
            for (int i = 0; i < groups.Count; i++)
            {
                string group = groups[i];
                if (!string.IsNullOrEmpty(group) && victimSides.Contains(WanderingNoticingModule.NormalizeSideId(group)))
                    return true;
            }
        }
        return false;
    }

    /// <summary>Registers or updates one witness directly in the scene-aligned <see cref="TakingWitnesses"/> roster (#13273, #13417).</summary>
    internal ActorId RegisterWitness(
        ActorOrigin origin,
        string holderId,
        string displayName,
        string side,
        Vector3 worldFeet,
        float facingYawRadians,
        BodySize? body = null,
        bool canSeeAndHear = true,
        string? keeperThingId = null,
        EndpointCollider collider = default)
    {
        EnsureSessionBound();
        ActorId id = ledger.Know(origin);
        BodySize resolvedBody = body ?? PlayerBody;
        TownWitnessSnapshot snap = new(origin, holderId, displayName, side, worldFeet, facingYawRadians, resolvedBody, canSeeAndHear, keeperThingId, Collider: collider);
        witnessMetaByActor[id] = snap;
        if (collider.IsSet) actorColliders[id] = collider;
        else actorColliders.Remove(id);
        noticing?.RegisterHolderMeta(holderId, displayName, side);
        if (!string.IsNullOrWhiteSpace(keeperThingId))
        {
            witnessActorByThingId[keeperThingId] = id;
            if (collider.IsSet) thingColliders[keeperThingId] = collider;
        }

        bool separate = inSeparateSpace();
        string place = separate ? ActiveSeparatePlaceName() : PlaceName;
        Vector3 localFeet = separate ? worldFeet : frame.ToLocal(worldFeet);
        if (canSeeAndHear)
        {
            manualWitnessActors.Add(id);
            RebuildActiveWitnessActors();
            if (!roster.TryGet(id, out _))
            {
                roster.Send(id, Whereabouts.At(new Spot(place, worldFeet, facingYawRadians)));
                roster.Step(0d);
                if (roster.TryGet(id, out _))
                {
                    roster.Reshape(id, new Body(resolvedBody));
                    roster.Walk(id, localFeet, facingYawRadians);
                }
            }
            else
            {
                if (hiddenWitnessActors.Remove(id))
                    roster.Show(id);
                roster.Reshape(id, new Body(resolvedBody));
                roster.Walk(id, localFeet, facingYawRadians);
            }
        }
        else
        {
            manualWitnessActors.Remove(id);
            RebuildActiveWitnessActors();
            if (!activeWitnessActors.Contains(id) && roster.TryGet(id, out _) && hiddenWitnessActors.Add(id))
                roster.Hide(id, "unavailable");
        }

        return id;
    }

    /// <summary>Moves and turns a registered witness in world coordinates (#13273).</summary>
    internal void MoveWitness(ActorId id, Vector3 worldFeet, float facingYawRadians)
    {
        if (witnessMetaByActor.TryGetValue(id, out TownWitnessSnapshot existing))
            witnessMetaByActor[id] = existing with { WorldFeet = worldFeet, FacingYawRadians = facingYawRadians };
        if (roster.TryGet(id, out _))
            roster.Walk(id, inSeparateSpace() ? worldFeet : frame.ToLocal(worldFeet), facingYawRadians);
    }

    /// <summary>Updates whether a registered witness is present outdoors/able to see and hear without losing metadata for <see cref="TellOn"/> (#13273).</summary>
    internal void SetWitnessCanSeeAndHear(ActorId id, bool canSeeAndHear)
    {
        if (!witnessMetaByActor.TryGetValue(id, out TownWitnessSnapshot existing)) return;
        TownWitnessSnapshot updated = existing with { CanSeeAndHear = canSeeAndHear };
        witnessMetaByActor[id] = updated;
        if (canSeeAndHear)
        {
            manualWitnessActors.Add(id);
            RebuildActiveWitnessActors();
            bool separate = inSeparateSpace();
            string place = separate ? ActiveSeparatePlaceName() : PlaceName;
            Vector3 localFeet = separate ? updated.WorldFeet : frame.ToLocal(updated.WorldFeet);
            if (!roster.TryGet(id, out _))
            {
                roster.Send(id, Whereabouts.At(new Spot(place, updated.WorldFeet, updated.FacingYawRadians)));
                roster.Step(0d);
                if (roster.TryGet(id, out _))
                {
                    roster.Reshape(id, new Body(updated.Body));
                    roster.Walk(id, localFeet, updated.FacingYawRadians);
                }
            }
            else
            {
                if (hiddenWitnessActors.Remove(id))
                    roster.Show(id);
                roster.Walk(id, localFeet, updated.FacingYawRadians);
            }
        }
        else
        {
            manualWitnessActors.Remove(id);
            RebuildActiveWitnessActors();
            if (!activeWitnessActors.Contains(id) && roster.TryGet(id, out _) && hiddenWitnessActors.Add(id))
                roster.Hide(id, "unavailable");
        }
    }

    private void RebuildActiveWitnessActors()
    {
        activeWitnessActors.Clear();
        foreach (ActorId id in syncedTownWitnessActors) activeWitnessActors.Add(id);
        foreach (ActorId id in manualWitnessActors) activeWitnessActors.Add(id);
    }

    /// <summary>Has <paramref name="witness"/> tell <paramref name="listener"/> what deeds they witnessed about <paramref name="thief"/> (default: player) through <see cref="Knowledge.Hears"/> (#13273).</summary>
    internal bool TellOn(ActorId witness, ActorId listener, ActorId? thief = null)
    {
        EnsureSessionBound();
        if (taking is null) return false;
        bool told = taking.TellOn(witness, listener, thief ?? playerActor);
        if (told) noticing?.MarkUnsaved();
        return told;
    }

    /// <summary>Binds live <see cref="GameActors"/> (<see cref="Roster"/> and <see cref="Harm"/>) so thrown/falling hits flow through <see cref="Harm.Hurt(ActorId, in Blow)"/> (#13267).</summary>
    internal void BindActors(GameActors actors)
    {
        ArgumentNullException.ThrowIfNull(actors);
        boundActors = actors;
        BindActors(actors.Started ? actors.Roster : null, actors.Started ? actors.Harm : null, actors.Player);
    }

    /// <summary>Binds explicit <see cref="Roster"/>, <see cref="Harm"/>, and player <see cref="ActorId"/> for actor impact resolution (#13267).</summary>
    internal void BindActors(Roster? actorRoster, Harm? actorHarm, ActorId actorPlayer)
    {
        externalActorRoster = actorRoster;
        externalActorHarm = actorHarm;
        externalPlayerActor = actorPlayer;
        if (!started && actorPlayer != playerActor)
            AlignPlayerActorId(actorPlayer);
        if (carrying is not null && carrying.BindActors(actorRoster, actorHarm, playerActor))
        {
            ReattachCarryables();
            boundBarriers = null;
        }
        RebuildRosterThings();
    }

    /// <summary>Binds Wandering's shared <see cref="HeldHands"/> so carrying respects two-hand occupancy (#13267).</summary>
    internal void BindHeldHands(
        HeldHands? hands,
        Func<string?, HeldItemSpec>? specResolver,
        Func<Doing?>? doingResolver = null,
        Func<bool>? busyResolver = null)
    {
        boundHeldHands = hands;
        boundHeldSpecOf = specResolver;
        boundPlayerDoingOf = doingResolver;
        boundHandBusy = busyResolver;
        carrying?.BindHeldHands(hands, specResolver, doingResolver, busyResolver);
    }

    /// <summary>Binds live ground-readiness check (chunk residency) so unloaded floors freeze loose carryables cleanly (#13267).</summary>
    internal void BindGroundCheck(Func<Spot, Ground>? groundCheck)
    {
        externalGroundCheck = groundCheck;
        carrying?.BindGroundCheck(ResolveCarryGround);
    }

    /// <summary>Binds authoritative player <see cref="CarryHand"/> provider (backed by <c>FirstPersonView</c> <c>LocalGaze</c>, #13264, #13267).</summary>
    internal void BindPlayerHandProvider(Func<CarryHand>? provider) => playerCarryHandProvider = provider;

    /// <summary>Binds combined world collision revision provider (terrain edits + build pieces + shut doors) (#13267).</summary>
    internal void BindCollisionRevision(Func<ulong>? provider) => collisionRevisionProvider = provider;

    /// <summary>Binds separate-space place-name provider (matches <c>GameActors.PlaceOf</c> in dungeons/debug rooms) (#13267).</summary>
    internal void BindSeparatePlaceName(Func<string>? provider) => separatePlaceNameProvider = provider;

    /// <summary>
    /// Binds the unified <see cref="Locations"/> authority over Wandering's <c>Atlas</c>, <c>Ledger</c>, <c>Roster</c>,
    /// <c>Crossings</c>, and <c>RoadTravel</c> (#13416): feeds <see cref="RosterThings.Locations"/>,
    /// <see cref="RustyWorlds.Handling.Things.About(List{RustyWorlds.Playing.Thing}, in Location)"/>,
    /// <see cref="ISightRules.HasLiveBody"/>, zero-leak <see cref="Pointing"/>, and outermost continuation-spot saving.
    /// </summary>
    internal void BindLocations(Locations? locations, ActorId? authoritativePlayer = null)
    {
        this.locations = locations;
        locationsPlayer = authoritativePlayer;
        carrying?.BindLocations(locations, LocationsPlayerActor);
        RebuildRosterThings();
        if (!HasLivePlayerBody)
            ForgetCachedTarget();
    }

    /// <summary>Optional provider of map-only things (<see cref="RustyWorlds.Playing.Thing.OnMapOnly"/>) surfaced by <see cref="Sight"/> even while travelling off-scene (#13416).</summary>
    internal void BindMapOnlyThings(Func<IEnumerable<RustyWorlds.Playing.Thing>>? provider) => mapOnlyThingsProvider = provider;

    /// <summary>Records a scene happening for <see cref="Sight"/> listening (physical sounds are suppressed automatically while <see cref="HasLivePlayerBody"/> is false, #13416).</summary>
    internal void RecordSightHappening(Happening happening) => worldSightEvents.Add(happening);

    /// <summary>Runs <see cref="Sight.Look"/> against the live <see cref="ThingsSightRules"/> backed by <see cref="Locations"/> (#13416).</summary>
    internal void ObserveScene(in Gaze gaze, double at)
    {
        EnsureSessionBound();
        worldSight!.Look(in gaze, at);
    }

    /// <summary>True while the interactive multi-offer hold-Use or carry radial (<see cref="CommandsPage"/>) is open (#13195, #13243, #13267).</summary>
    internal bool IsUseMenuOpen =>
        (useKey?.Showing is not null && useKey.Shown.Count > 0)
        || (carryRingOpen && commandRing is { IsOpen: true });

    /// <summary>Latest refusal or status sentence shown on the interactive use menu.</summary>
    internal string LastUseSaid => lastUseSaid;

    /// <summary>Shared <see cref="ThingsOverlay"/> wrapped lazily so registration before <see cref="Start"/> never touches an unstarted spatial session.</summary>
    internal IOverlay CreateOverlay() => new Overlay(
        "things",
        "Interactive world things: reach, bounds, uses, and shut-door barriers.",
        on =>
        {
            if (!started || disposed) return;
            EnsureSessionBound();
            ((IOverlay?)thingsOverlay)?.Draw(on);
        });

    /// <summary>Latest unified HUD prompt snapshot from <see cref="Pointing"/> and <see cref="UseKey"/>.</summary>
    internal ThingsPromptSnapshot? CurrentPrompt { get; private set; }

    /// <summary>Whether unsaved world-thing mutations exist.</summary>
    internal bool Unsaved => dirty || carrying?.Unsaved == true;

    /// <summary>Number of tracked world doors.</summary>
    internal int DoorCount => doorsById.Count;

    /// <summary>Number of tracked world caches, chests, and ground bags.</summary>
    internal int ContainerCount => containersById.Count;

    /// <summary>Number of ground drop bags currently lying in the world.</summary>
    internal int GroundBagCount => containersById.Values.Count(c => c.Kind == WorldContainerKind.GroundBag);

    /// <summary>Non-fatal warnings collected by <see cref="RustyWorlds.Handling.Things"/> (<c>docs/things.md</c> Rule 8).</summary>
    internal IReadOnlyList<string> Warnings => warnings;

    /// <summary>Optional callback invoked when the player chooses <c>Look inside</c> on a cache, chest, or ground bag to open the two-sided pack screen (#13110).</summary>
    internal Func<string, bool>? OnOpenContainer { get; set; }

    /// <summary>Snapshot of a world container (cache, chest, or ground bag) for two-sided Pack transfers (#13110).</summary>
    internal readonly record struct WorldContainerInfo(
        string Id,
        string Title,
        bool TakesIn,
        bool GoesWhenEmpty,
        double WorldX,
        double WorldY,
        double WorldZ,
        bool Ephemeral,
        IReadOnlyList<ItemCount> Items);

    /// <summary>Reads current contents and metadata for <paramref name="containerId"/>, rolling a tower cache on first open (#13110).</summary>
    internal bool TryGetContainerInfo(string containerId, out WorldContainerInfo info)
    {
        if (!containersById.TryGetValue(containerId, out TrackedContainer? entry))
        {
            info = default;
            return false;
        }

        if (entry.Holds is null)
        {
            info = default;
            return false;
        }
        EnsureTowerCachePopulated(entry);
        entry.Opened = true;
        List<ItemCount> items = [];
        foreach (SavedWorldItem saved in SnapshotItems(entry))
        {
            if (saved.Count > 0 && ItemCatalog.TryFind(saved.ItemCode, out CatalogItem item))
                items.Add(new ItemCount(item, saved.Count));
        }

        bool takesIn = entry.Kind is WorldContainerKind.PlacedContainer or WorldContainerKind.MarketStall
            || (CarryableCatalog.TryGetProfile(entry.Kind, out CarryableProfile prof) && prof.TakesIn);
        info = new WorldContainerInfo(
            entry.Id,
            entry.DisplayLabel ?? ContainerDisplayName(entry.Kind),
            TakesIn: takesIn,
            GoesWhenEmpty: entry.Kind is WorldContainerKind.GroundBag or WorldContainerKind.LooseGoods,
            entry.WorldX,
            entry.WorldY,
            entry.WorldZ,
            entry.Ephemeral,
            items);
        return true;
    }

    private bool IsOwnedByOther(TrackedContainer entry)
    {
        Ownership activeOwnership = entry.Ephemeral ? separateOwnership : worldOwnership;
        Owner owner = activeOwnership.Now(activeOwnership.Of(entry.Id));
        return !owner.IsNobody && !activeOwnership.IsTheirs(playerActor, owner);
    }

    private string? FollowedNameOfContainerLot(Container container, in Lot lot)
    {
        if (lot.Stack is InventoryStackId stackId)
            return holdings.Histories.NameOf(new StackPlace(container.Owner, stackId));
        if (lot.Unique is EntityId uid)
            return holdings.Histories.NameOf(uid);
        return null;
    }

    /// <summary>Builds a whole-container <see cref="LotRef"/> for live <see cref="UseBridge"/> submission (#13417).</summary>
    internal bool TryGetContainerWholeLotRef(string containerId, out LotRef reference)
    {
        EnsureSessionBound();
        reference = default;
        if (!containersById.TryGetValue(containerId, out TrackedContainer? source) || source.Holds is null)
            return false;
        EnsureTowerCachePopulated(source);
        if (!uses!.TryGet(source.Id, out Usable usable))
            return false;
        reference = LotRef.Of(usable);
        return true;
    }

    /// <summary>Builds a row-level <see cref="LotRef"/> for one live lot inside <paramref name="containerId"/> (#13417).</summary>
    internal bool TryGetContainerLotRef(
        string containerId,
        CatalogItem item,
        FollowedSelection selection,
        out LotRef reference,
        int targetPackSlot = -1)
    {
        EnsureSessionBound();
        reference = default;
        if (!containersById.TryGetValue(containerId, out TrackedContainer? source) || source.Holds is null)
            return false;
        EnsureTowerCachePopulated(source);
        if (!uses!.TryGet(source.Id, out Usable usable))
            return false;
        if (!TryFindMatchingContainerLot(source, item, selection, out Lot match))
            return false;
        reference = LotRef.Of(usable, match) with
        {
            Onto = InventorySlots.IsSlot(targetPackSlot) ? targetPackSlot : null,
        };
        return true;
    }

    private bool TryFindMatchingContainerLot(TrackedContainer source, CatalogItem item, FollowedSelection selection, out Lot match)
    {
        match = default;
        if (source.Holds is null) return false;
        IReadOnlyList<Lot> lots = source.Holds.Lots;
        for (int i = 0; i < lots.Count; i++)
        {
            Lot candidate = lots[i];
            if (candidate.Count == 0) continue;
            bool itemMatches = candidate.Unique is not null
                ? ItemCatalog.Of(candidate.Item) == item
                : candidate.Item == item.DefinitionId;
            if (!itemMatches) continue;
            if (!selection.Matches(FollowedNameOfContainerLot(source.Container, in candidate))) continue;
            match = candidate;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Submits an ordinary world action against a projected <see cref="LotRef"/> into live <see cref="Uses"/>
    /// through <see cref="UseBridge"/> without stepping <see cref="Uses"/> synchronously (#13417).
    /// </summary>
    internal UseOutcome SubmitLotRef(
        in LotRef reference,
        string verbName,
        ulong? many = null,
        bool capToAvailable = true,
        bool everything = false,
        Action<UseOutcome>? onComplete = null)
    {
        EnsureSessionBound();
        lastOutcome = null;

        Action<UseOutcome>? wrappedComplete = outcome =>
        {
            useBridgeDirty = true;
            SyncSavedDoorStates();
            RefreshPrompt();
            onComplete?.Invoke(outcome);
        };

        UseOutcome result = useBridge!.Submit(
            playerActor,
            in reference,
            verbName,
            many: many,
            capToAvailable: capToAvailable,
            everything: everything,
            onComplete: wrappedComplete);

        if (result.Status == UseStatus.Refused && result.Refusal is Refusal refused)
        {
            lastOutcome = refused.Why;
            lastUseSaid = refused.Why;
            onRefused?.Invoke(refused.Why);
        }
        else if (result.Status == UseStatus.Pending)
        {
            useBridgeDirty = true;
        }

        SyncSavedDoorStates();
        RefreshPrompt();
        return result;
    }

    /// <summary>
    /// Submits a container take into live <see cref="Uses"/> via <see cref="LotRef"/> + <see cref="UseBridge"/>
    /// without stepping time synchronously (#13417).
    /// </summary>
    internal UseOutcome SubmitContainerTake(
        string containerId,
        CatalogItem item,
        int count,
        int targetPackSlot = -1,
        string? preferredFollowedName = null,
        FollowedSelection? followedSelection = null,
        bool capToAvailable = true,
        Action<UseOutcome>? onComplete = null)
    {
        EnsureSessionBound();
        if (count <= 0 || !containersById.TryGetValue(containerId, out TrackedContainer? source) || source.Holds is null)
            return new(0, UseStatus.Refused, new(RefusalKind.Changed, "It isn't there any more."));

        EnsureTowerCachePopulated(source);
        source.Opened = true;
        FollowedSelection effective = FollowedSelection.Resolve(followedSelection, preferredFollowedName);
        if (!TryGetContainerLotRef(containerId, item, effective, out LotRef takeRef, targetPackSlot))
            return new(0, UseStatus.Refused, new(RefusalKind.Changed, "It isn't there any more."));

        ulong wanted = effective.FollowedName is not null ? 1UL : (ulong)count;
        Contents activeContents = source.Ephemeral ? separateContents : contents;
        return SubmitLotRef(in takeRef, activeContents.Take.Verb.Name, many: wanted, capToAvailable: capToAvailable, onComplete: onComplete);
    }

    /// <summary>
    /// Submits a whole-container take-all (<see cref="Portion.Everything"/>) into live <see cref="Uses"/>
    /// via <see cref="LotRef"/> + <see cref="UseBridge"/> without stepping time synchronously (#13417).
    /// </summary>
    internal UseOutcome SubmitContainerTakeAll(string containerId, Action<UseOutcome>? onComplete = null)
    {
        EnsureSessionBound();
        if (!containersById.TryGetValue(containerId, out TrackedContainer? source) || source.Holds is null)
            return new(0, UseStatus.Refused, new(RefusalKind.Changed, "It isn't there any more."));

        EnsureTowerCachePopulated(source);
        source.Opened = true;
        string title = source.DisplayLabel ?? ContainerDisplayName(source.Kind);
        if (TotalItemCount(source) <= 0)
            return new(0, UseStatus.Refused, new(RefusalKind.Changed, $"{title} is empty."));

        if (!TryGetContainerWholeLotRef(containerId, out LotRef wholeRef))
            return new(0, UseStatus.Refused, new(RefusalKind.Changed, "It isn't there any more."));

        Contents activeContents = source.Ephemeral ? separateContents : contents;
        return SubmitLotRef(in wholeRef, activeContents.Take.Verb.Name, everything: true, onComplete: onComplete);
    }

    /// <summary>
    /// Submits a container put into live <see cref="Uses"/> via <see cref="LotRef"/> + <see cref="UseBridge"/>
    /// without stepping time synchronously (#13417).
    /// </summary>
    internal UseOutcome SubmitContainerPut(
        string containerId,
        int sourcePackSlot,
        CatalogItem item,
        int count,
        FollowedSelection? followedSelection = null,
        Action<UseOutcome>? onComplete = null)
    {
        EnsureSessionBound();
        if (count <= 0 || !containersById.TryGetValue(containerId, out TrackedContainer? target) || target.Holds is null)
            return new(0, UseStatus.Refused, new(RefusalKind.Changed, "It isn't there any more."));
        bool allowsPutIn = target.Kind is WorldContainerKind.PlacedContainer or WorldContainerKind.MarketStall
            || (CarryableCatalog.TryGetProfile(target.Kind, out CarryableProfile putProf) && putProf.TakesIn);
        if (!allowsPutIn)
            return new(0, UseStatus.Refused, new(RefusalKind.AgainstTheRules, $"You cannot put things into the {(target.DisplayLabel ?? ContainerDisplayName(target.Kind)).ToLowerInvariant()}."));
        if (!InventorySlots.IsSlot(sourcePackSlot))
            return new(0, UseStatus.Refused, new(RefusalKind.Changed, "It isn't there any more."));

        SlotContents? source = holdings.Held().FirstOrDefault(c => c.Slot == sourcePackSlot && c.Item == item) is { Count: > 0 } occ ? occ : null;
        if (source is not SlotContents existing)
            return new(0, UseStatus.Refused, new(RefusalKind.Changed, "It isn't there any more."));

        FollowedSelection effective = followedSelection ?? FollowedSelection.Any;
        if (!effective.IsAny && !effective.Matches(holdings.FollowedNameOfSlot(sourcePackSlot)))
            return new(0, UseStatus.Refused, new(RefusalKind.Changed, "It isn't there any more."));

        InventoryStackId packStackId = InventorySlots.Stack(sourcePackSlot);
        Mark packStackMark = holdings.Marks.Of(new StackPlace(holdings.Pack.Owner, packStackId));
        Ownership activeOwnership = target.Ephemeral ? separateOwnership : worldOwnership;
        Owner targetOwner = activeOwnership.Now(activeOwnership.Of(target.Id));
        if (IsOwnedByOther(target)
            && packStackMark != RustyWorlds.Containers.Mark.None
            && !activeOwnership.IsTheirs(playerActor, packStackMark.Of)
            && packStackMark.Of != targetOwner)
        {
            return new(0, UseStatus.Refused, new(RefusalKind.AgainstTheRules, "That belongs to someone else."));
        }

        if (PlayerPackHolds is not HoldsThings packHolds || !uses!.TryGet(target.Id, out Usable targetUsable))
            return new(0, UseStatus.Refused, new(RefusalKind.Changed, "It isn't there any more."));

        Lot? packLot = null;
        IReadOnlyList<Lot> packLots = packHolds.Lots;
        for (int i = 0; i < packLots.Count; i++)
        {
            Lot candidate = packLots[i];
            if (candidate.Stack == packStackId && candidate.Count > 0)
            {
                packLot = candidate;
                break;
            }
        }
        if (packLot is null)
        {
            for (int i = 0; i < packLots.Count; i++)
            {
                Lot candidate = packLots[i];
                if (candidate.Count > 0 && ItemCatalog.Of(candidate.Item) == item)
                {
                    packLot = candidate;
                    break;
                }
            }
        }
        if (packLot is not Lot resolvedLot)
            return new(0, UseStatus.Refused, new(RefusalKind.Changed, "It isn't there any more."));

        int putAmount = Math.Min(count, (int)Math.Min((ulong)existing.Count, resolvedLot.Count));
        if (putAmount <= 0)
            return new(0, UseStatus.Refused, new(RefusalKind.Changed, "It isn't there any more."));

        LotRef putRef = LotRef.Of(targetUsable, resolvedLot);
        Contents activeContents = target.Ephemeral ? separateContents : contents;
        return SubmitLotRef(in putRef, activeContents.Put.Verb.Name, many: (ulong)putAmount, capToAvailable: true, onComplete: onComplete);
    }

    internal static int CountOutcomeMoved(in UseOutcome outcome)
    {
        if (outcome.Status != UseStatus.Finished || outcome.Hands is not { Went.Count: > 0 } hands)
            return 0;
        int moved = 0;
        foreach (Handed handed in hands.Went)
            moved += (int)handed.Count;
        return moved;
    }

    internal string DescribeUseOutcome(in UseOutcome outcome)
    {
        if (outcome.Status == UseStatus.Refused)
            return outcome.Refusal?.Why ?? outcome.Used?.Why ?? "Refused.";
        if (outcome.Status == UseStatus.Pending)
            return !string.IsNullOrEmpty(lastOutcome) ? lastOutcome : "Reaching...";
        int moved = CountOutcomeMoved(in outcome);
        if (moved <= 0 && outcome.Hands is { WhyStayed.Length: > 0 } stayed)
            return stayed.WhyStayed;
        return !string.IsNullOrEmpty(lastOutcome) ? lastOutcome : (moved > 0 ? $"Moved {moved}." : "Nothing moved.");
    }

    /// <summary>
    /// Moves all items that fit from world container <paramref name="containerId"/> into <see cref="Holdings.Pack"/>,
    /// routing owned containers through <see cref="LotRef"/> + <see cref="UseBridge"/> without stepping time synchronously
    /// (#13273 R13273-4, #13417).
    /// </summary>
    internal (int Moved, string Outcome) TransferAllFromContainer(string containerId)
    {
        if (!containersById.TryGetValue(containerId, out TrackedContainer? source) || source.Holds is null)
            return (0, "It isn't there any more.");

        EnsureTowerCachePopulated(source);
        source.Opened = true;
        string title = source.DisplayLabel ?? ContainerDisplayName(source.Kind);
        if (TotalItemCount(source) <= 0)
            return (0, $"{title} is empty.");

        if (IsOwnedByOther(source))
        {
            UseOutcome outcome = SubmitContainerTakeAll(containerId);
            return (CountOutcomeMoved(in outcome), DescribeUseOutcome(in outcome));
        }

        int totalMoved = 0;
        string lastMessage = string.Empty;
        foreach (SavedWorldItem saved in SnapshotItems(source))
        {
            if (saved.Count <= 0 || !ItemCatalog.TryFind(saved.ItemCode, out CatalogItem item)) continue;
            (int moved, string msg) = TransferFromContainer(containerId, item, saved.Count, -1);
            totalMoved += moved;
            lastMessage = msg;
        }

        if (totalMoved <= 0)
            return (0, lastMessage.Length > 0 ? lastMessage : "The pack is full.");

        string summary = totalMoved == 1
            ? "Took 1 item."
            : string.Create(CultureInfo.InvariantCulture, $"Took {totalMoved} items.");
        lastOutcome = summary;
        return (totalMoved, summary);
    }

    /// <summary>True while <paramref name="containerId"/> exists in the active space and lies within <paramref name="maxMetres"/> of the player (#13110).</summary>
    internal bool IsContainerWithinReach(string containerId, Vector3 playerWorldFeet, float maxMetres = 5.0f)
    {
        if (!containersById.TryGetValue(containerId, out TrackedContainer? entry))
            return false;
        if (entry.Ephemeral != inSeparateSpace())
            return false;
        double dx = entry.WorldX - playerWorldFeet.X;
        double dy = entry.WorldY - playerWorldFeet.Y;
        double dz = entry.WorldZ - playerWorldFeet.Z;
        return (dx * dx) + (dy * dy) + (dz * dz) <= (double)maxMetres * maxMetres;
    }

    /// <summary>Snapshot of live followed items inside world container <paramref name="containerId"/> (#13247).</summary>
    internal IReadOnlyList<(CatalogItem Item, string Name)> SnapshotFollowedContainerItems(string containerId)
    {
        if (!containersById.TryGetValue(containerId, out TrackedContainer? entry) || entry.Holds is null) return [];
        EnsureTowerCachePopulated(entry);
        List<(CatalogItem, string)> result = [];
        InventoryView view = holdings.Store.View(entry.Container.Owner);
        foreach (InventoryStack stack in view.Stacks)
        {
            if (holdings.Histories.NameOf(new StackPlace(entry.Container.Owner, stack.Id)) is string name)
                result.Add((ItemCatalog.Of(stack.Definition), name));
        }
        foreach (UniqueInventoryItem u in view.UniqueItems)
        {
            if (holdings.Histories.NameOf(u.Entity) is string name)
                result.Add((ItemCatalog.Of(u.Definition), name));
        }
        return result;
    }

    /// <summary>
    /// Moves up to <paramref name="count"/> of <paramref name="item"/> from world container <paramref name="containerId"/>
    /// into <see cref="Holdings.Pack"/> (respecting <paramref name="targetPackSlot"/> and explicit <paramref name="followedSelection"/>),
    /// using <see cref="ContainerEdit.MoveStack"/> with explicit <see cref="Cause"/> so followed provenance travels intact (#13110, #13247, R13247-2).
    /// </summary>
    internal (int Moved, string Outcome) TransferFromContainer(
        string containerId,
        CatalogItem item,
        int count,
        int targetPackSlot = -1,
        string? preferredFollowedName = null,
        FollowedSelection? followedSelection = null)
    {
        if (count <= 0 || !containersById.TryGetValue(containerId, out TrackedContainer? source) || source.Holds is null)
            return (0, "It isn't there any more.");

        FollowedSelection effective = FollowedSelection.Resolve(followedSelection, preferredFollowedName);
        EnsureTowerCachePopulated(source);
        source.Opened = true;

        // Owned containers (shop counters, inn crates, household supplies) submit through LotRef + UseBridge
        // into live Uses without stepping time synchronously (#13273 R13273-4, #13417).
        if (IsOwnedByOther(source))
        {
            UseOutcome ownedOutcome = SubmitContainerTake(
                containerId,
                item,
                count,
                targetPackSlot,
                preferredFollowedName,
                followedSelection,
                capToAvailable: true);
            return (CountOutcomeMoved(in ownedOutcome), DescribeUseOutcome(in ownedOutcome));
        }

        InventoryView sourceView = holdings.Store.View(source.Container.Owner);

        Cause takeCause = new(Became.Taken, holdings.Provenance.PlayerActor);
        int moved = 0;
        int wanted;

        if (effective.FollowedName is string exactName)
        {
            wanted = 1;
            InventoryStack? exactStack = null;
            foreach (InventoryStack candidate in sourceView.Stacks)
            {
                if (candidate.Definition == item.DefinitionId && candidate.Quantity > 0
                    && string.Equals(holdings.Histories.NameOf(new StackPlace(source.Container.Owner, candidate.Id)), exactName, StringComparison.Ordinal))
                {
                    exactStack = candidate;
                    break;
                }
            }

            UniqueInventoryItem? exactUnique = null;
            if (exactStack is null)
            {
                foreach (UniqueInventoryItem candidate in sourceView.UniqueItems)
                {
                    if (ItemCatalog.Of(candidate.Definition) == item
                        && string.Equals(holdings.Histories.NameOf(candidate.Entity), exactName, StringComparison.Ordinal))
                    {
                        exactUnique = candidate;
                        break;
                    }
                }
            }

            if (exactStack is null && exactUnique is null)
                return (0, "It isn't there any more.");

            if (holdings.PackLoad + item.CarryCost > ItemCatalog.CarryLimit)
                return (0, "The pack is full.");

            if (exactStack is InventoryStack exact)
            {
                if (InventorySlots.IsSlot(targetPackSlot))
                {
                    SlotContents? occ = holdings.Held().FirstOrDefault(c => c.Slot == targetPackSlot) is { Count: > 0 } existingSlot ? existingSlot : null;
                    if (occ is not null)
                        return (0, occ.Value.Item == item ? "Named items cannot be stacked together." : "Something else lies there.");
                }

                InventoryStackId? onto = InventorySlots.IsSlot(targetPackSlot) ? InventorySlots.Stack(targetPackSlot) : null;
                using ContainerEdit edit = holdings.Containers.Edit(takeCause);
                ContainerMove move = edit.MoveStack(source.Container, holdings.Pack, exact.Id, 1UL, WhenFull.RefuseAll, onto: onto);
                if (move.Moved == 1UL && edit.Publish()) moved = 1;
                else return (0, "The pack is full.");
            }
            else if (exactUnique is UniqueInventoryItem uniqueMatch)
            {
                using ContainerEdit edit = holdings.Containers.Edit(takeCause);
                ContainerMove move = edit.MoveUnique(source.Container, holdings.Pack, uniqueMatch.Entity, WhenFull.RefuseAll);
                if (move.Moved == 1UL && edit.Publish()) moved = 1;
                else return (0, "The pack is full.");
            }
        }
        else
        {
            List<(InventoryStack Stack, string? FollowedName)> eligibleStacks =
            [
                .. sourceView.Stacks
                    .Where(s => s.Definition == item.DefinitionId && s.Quantity > 0)
                    .Select(s => (s, holdings.Histories.NameOf(new StackPlace(source.Container.Owner, s.Id))))
                    .Where(entry => effective.Matches(entry.Item2)),
            ];
            List<UniqueInventoryItem> eligibleUniques = effective.IsAny
                ? [.. sourceView.UniqueItems.Where(u => ItemCatalog.Of(u.Definition) == item)]
                : [];

            int available = eligibleStacks.Sum(e => (int)e.Stack.Quantity) + eligibleUniques.Count;
            wanted = Math.Min(count, available);
            if (wanted <= 0)
                return (0, "It isn't there any more.");

            ulong carryRoom = holdings.PackLoad >= ItemCatalog.CarryLimit ? 0UL : (ItemCatalog.CarryLimit - holdings.PackLoad) / Math.Max(1UL, item.CarryCost);
            int byWeight = (int)Math.Min((ulong)wanted, carryRoom);
            if (byWeight <= 0)
                return (0, "The pack is full.");

            if (InventorySlots.IsSlot(targetPackSlot))
            {
                SlotContents? existing = holdings.Held().FirstOrDefault(c => c.Slot == targetPackSlot) is { Count: > 0 } occ ? occ : null;
                int slotRoom = existing is null
                    ? (int)item.MaxStack
                    : existing.Value.Item == item ? Math.Max(0, (int)item.MaxStack - existing.Value.Count) : 0;
                int amount = Math.Min(byWeight, slotRoom);
                if (amount <= 0)
                    return (0, existing is not null && existing.Value.Item != item ? "Something else lies there." : "That stack is full.");

                if (existing is not null && holdings.IsFollowedSlot(targetPackSlot))
                    return (0, "Named items cannot be stacked together.");

                List<InventoryStack> matching = existing is not null
                    ? [.. eligibleStacks.Where(e => e.FollowedName is null).Select(e => e.Stack)]
                    : [.. eligibleStacks.OrderBy(e => e.FollowedName is not null).Select(e => e.Stack)];
                if (matching.Count == 0)
                    return (0, existing is not null ? "Named items cannot be stacked together." : "It isn't there any more.");

                InventoryStackId onto = InventorySlots.Stack(targetPackSlot);
                int takenHere = 0;
                string? failed = holdings.Change(edit =>
                {
                    int left = amount;
                    for (int i = 0; i < matching.Count && left > 0; i++)
                    {
                        ulong take = (ulong)Math.Min(left, (int)matching[i].Quantity);
                        ContainerMove mv = edit.MoveStack(source.Container, holdings.Pack, matching[i].Id, take, WhenFull.MoveWhatFits, onto: onto);
                        takenHere += (int)mv.Moved;
                        left -= (int)mv.Moved;
                        if (mv.Moved < take) break;
                    }
                    return takenHere > 0 ? null : "The pack is full.";
                }, takeCause);
                if (failed is not null)
                    return (0, "The pack is full.");
                moved = takenHere;
            }
            else if (effective.IsUnnamedOnly)
            {
                int takenHere = 0;
                string? failed = holdings.Change(edit =>
                {
                    int left = byWeight;
                    for (int i = 0; i < eligibleStacks.Count && left > 0; i++)
                    {
                        ulong take = (ulong)Math.Min(left, (int)eligibleStacks[i].Stack.Quantity);
                        ContainerMove mv = edit.MoveStack(source.Container, holdings.Pack, eligibleStacks[i].Stack.Id, take, WhenFull.MoveWhatFits);
                        takenHere += (int)mv.Moved;
                        left -= (int)mv.Moved;
                        if (mv.Moved < take) break;
                    }
                    return takenHere > 0 ? null : "The pack is full.";
                }, takeCause);
                if (failed is not null)
                    return (0, "The pack is full.");
                moved = takenHere;
            }
            else
            {
                using ContainerEdit edit = holdings.Containers.Edit(takeCause);
                ContainerMove mv = edit.Move(source.Container, holdings.Pack, item.DefinitionId, (ulong)wanted, WhenFull.MoveWhatFits);
                int takenHere = (int)mv.Moved;
                foreach (UniqueInventoryItem u in eligibleUniques)
                {
                    if (takenHere >= wanted) break;
                    ContainerMove uMv = edit.MoveUnique(source.Container, holdings.Pack, u.Entity, WhenFull.MoveWhatFits);
                    if (uMv.Moved == 1UL) takenHere++;
                    else break;
                }
                if (takenHere > 0 && edit.Publish()) moved = takenHere;
                if (moved <= 0)
                    return (0, "The pack is full.");
            }
        }

        bool wasHeldByPlayer = carrying?.IsHeldBy(source.Id, playerActor) == true;
        if (source.Kind == WorldContainerKind.GroundBag && TotalItemCount(source) == 0)
            RemoveContainerThing(source, new Cause(Became.ClearedAway), markDirty: !source.Ephemeral || wasHeldByPlayer);
        else if (CarryableCatalog.IsCarryable(source.Kind))
            carrying?.RefreshSpec(source.Id);

        if (source.IsExternalTradeShelf)
        {
            holdings.SaveIfUnsaved();
            onExternalTradeShelfMutated?.Invoke();
        }
        else if (!source.Ephemeral || wasHeldByPlayer)
        {
            dirty = true;
            holdings.SaveIfUnsaved();
            SaveNow();
        }
        else
        {
            holdings.SaveIfUnsaved();
        }
        onInventoryMutated?.Invoke();

        string label = ContainerDisplayName(source.Kind).ToLowerInvariant();
        string name = effective.FollowedName ?? item.Name.ToLowerInvariant();
        string outcome = moved < wanted
            ? $"Took {moved} of {wanted} {name} from the {label}; the pack is full."
            : $"Took {moved} {name} from the {label}.";
        lastOutcome = outcome;
        return (moved, outcome);
    }

    /// <summary>
    /// Moves up to <paramref name="count"/> of <paramref name="item"/> from pack slot <paramref name="sourcePackSlot"/>
    /// into a <see cref="WorldContainerKind.PlacedContainer"/> chest with explicit <see cref="Cause"/> (#13110, #13247).
    /// </summary>
    internal (int Moved, string Outcome) TransferToContainer(
        string containerId,
        int sourcePackSlot,
        CatalogItem item,
        int count,
        FollowedSelection? followedSelection = null)
    {
        if (count <= 0 || !containersById.TryGetValue(containerId, out TrackedContainer? target) || target.Holds is null)
            return (0, "It isn't there any more.");
        bool allowsPutIn = target.Kind is WorldContainerKind.PlacedContainer or WorldContainerKind.MarketStall
            || (CarryableCatalog.TryGetProfile(target.Kind, out CarryableProfile putProf) && putProf.TakesIn);
        if (!allowsPutIn)
            return (0, $"You cannot put things into the {(target.DisplayLabel ?? ContainerDisplayName(target.Kind)).ToLowerInvariant()}.");
        if (!InventorySlots.IsSlot(sourcePackSlot))
            return (0, "It isn't there any more.");

        SlotContents? source = holdings.Held().FirstOrDefault(c => c.Slot == sourcePackSlot && c.Item == item) is { Count: > 0 } occ ? occ : null;
        if (source is not SlotContents existing)
            return (0, "It isn't there any more.");

        FollowedSelection effective = followedSelection ?? FollowedSelection.Any;
        if (!effective.IsAny && !effective.Matches(holdings.FollowedNameOfSlot(sourcePackSlot)))
            return (0, "It isn't there any more.");

        InventoryStackId packStackId = InventorySlots.Stack(sourcePackSlot);
        Mark packStackMark = holdings.Marks.Of(new StackPlace(holdings.Pack.Owner, packStackId));

        // Putting goods into another party's container (shop counter, inn crate, household crate) submits
        // through LotRef + UseBridge ("put") so returning stolen goods clears marks, records "returned" deeds in
        // TakingWitnesses, and persists shop shelves cleanly (#13273 R13273-4, #13417).
        if (IsOwnedByOther(target))
        {
            UseOutcome putOutcome = SubmitContainerPut(containerId, sourcePackSlot, item, count, followedSelection);
            return (CountOutcomeMoved(in putOutcome), DescribeUseOutcome(in putOutcome));
        }

        // Placed chests do not persist per-stack ownership marks; prevent laundering stolen goods into chests (#13113 R13113-2).
        if (packStackMark != RustyWorlds.Containers.Mark.None)
            return (0, "You cannot stash goods that aren't yours in a chest.");

        int amount = Math.Min(count, existing.Count);
        string? failed = holdings.Change(edit =>
        {
            ContainerMove mv = edit.MoveStack(
                holdings.Pack,
                target.Container,
                InventorySlots.Stack(sourcePackSlot),
                (ulong)amount,
                WhenFull.RefuseAll);
            return mv.Moved == (ulong)amount ? null : "It does not fit there.";
        }, new Cause(Became.PutIn, holdings.Provenance.PlayerActor));
        if (failed is not null)
            return (0, "It does not fit there.");

        if (CarryableCatalog.IsCarryable(target.Kind))
            carrying?.RefreshSpec(target.Id);

        if (target.IsExternalTradeShelf)
        {
            holdings.SaveIfUnsaved();
            onExternalTradeShelfMutated?.Invoke();
        }
        else if (!target.Ephemeral || carrying?.IsHeldBy(target.Id, playerActor) == true)
        {
            dirty = true;
            holdings.SaveIfUnsaved();
            SaveNow();
        }
        else
        {
            holdings.SaveIfUnsaved();
        }
        onInventoryMutated?.Invoke();

        string outcome = $"Put {amount} {item.Name.ToLowerInvariant()} in the {ContainerDisplayName(target.Kind).ToLowerInvariant()}.";
        lastOutcome = outcome;
        return (amount, outcome);
    }

    internal Action? OnInventoryMutated { get => onInventoryMutated; set => onInventoryMutated = value; }
    internal Action? OnExternalTradeShelfMutated { get => onExternalTradeShelfMutated; set => onExternalTradeShelfMutated = value; }
    internal Action? OnUseBridgeSettled { get => onUseBridgeSettled; set => onUseBridgeSettled = value; }
    internal event Action<ActorId, ActorId>? OnWitnessToldOwner { add => onWitnessToldOwner += value; remove => onWitnessToldOwner -= value; }
    internal Action<string>? OnNotice { get => onNotice; set => onNotice = value; }
    internal Action<string>? OnRefused { get => onRefused; set => onRefused = value; }
    internal Action<PlannedUnderground.PlacedTower>? OnTowerGateOpened { get => onTowerGateOpened; set => onTowerGateOpened = value; }

    /// <summary>Live walking-space creature/NPC bodies synced into the doorway crowd roster every update (#13108 R13108-3).</summary>
    internal Func<IEnumerable<(string Key, Vector3 LocalFeet, BodySize Body)>>? LiveOccupants { get => liveOccupants; set => liveOccupants = value; }

    /// <summary>Whether the tracked door with <paramref name="doorId"/> is currently open.</summary>
    internal bool IsDoorOpen(string doorId) => doorsById.TryGetValue(doorId, out TrackedDoor? door) && !door.Openable.Shut;

    public void Start()
    {
        if (started) return;
        SyncBoundActors();
        started = true;
        EnsureSessionBound();
        RestoreFromSave();
    }

    public void Restart()
    {
        ClearRuntimeThings();
        savedDoorOpen.Clear();
        seededTowns.Clear();
        previousPresentTownWitnesses.Clear();
        actorColliders.Clear();
        thingColliders.Clear();
        pendingRestoredCarriedOff = null;
        pendingRestoredUseBridge = null;
        hasLivePlayerPose = false;
        useBridge?.Restore(null);
        useBridgeDirty = true;
        nextBagSequence = 1L;
        syncedPieceRevision = -1L;
        syncedBlockRevision = -1L;
        CloseCarryRing();
        carrying?.Restart();
        CurrentPrompt = null;
        dirty = true;
        SaveNow();
    }

    public void Update(ProductStep step)
    {
        if (!started || disposed) return;
        float dt = (float)Math.Clamp(step.ElapsedSeconds, 0d, 0.25d);
        EnsureSessionBound();
        if (!HasLivePlayerBody)
            ForgetCachedTarget();
        TryFlushRestoredUseBridge(forceMissing: false);
        if (liveOccupants is not null && !IsSeparateNow && HasLivePlayerBody)
            SyncLiveOccupants(liveOccupants());
        doorways!.Step(dt);
        NotifyWaitingDoors();
        things.Step(dt);
        if (IsSeparateNow) separateThings.Step(dt);
        SettleDeferredGroundBags();
        carrying?.Step(dt, ResolvePlayerCarryHand(), ResolveCollisionRevision());
        SyncCarryableContainers();
        int pendingBeforeStep = useBridge?.PendingCount ?? 0;
        uses!.Step(dt);
        int pendingAfterStep = useBridge?.PendingCount ?? 0;
        SyncSavedDoorStates();
        if (pendingAfterStep != pendingBeforeStep)
        {
            useBridgeDirty = true;
            RefreshPrompt();
            if (pendingAfterStep < pendingBeforeStep)
                onUseBridgeSettled?.Invoke();
        }
        SyncCommandRing();
        if (commandRing is { IsOpen: true } && commandRing.Update() is Refusal gone)
        {
            lastUseSaid = gone.Why;
            onRefused?.Invoke(gone.Why);
            RefreshPrompt();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        carrying?.Dispose();
        carrying = null;
        presenter.Dispose();
        store.Dispose();
    }

    /// <summary>Reprojects every active world thing into the new <see cref="WorldFrame"/> after a floating-origin rebase.</summary>
    internal void OnOriginRebased()
    {
        if (inSeparateSpace()) return;
        things.OriginMoved();
        roster.OriginMoved();
        uses?.MoveOrigin(Vector3.Zero);
    }

    /// <summary>Rebases active <see cref="Carrying"/> physics bodies with the Engine's <see cref="WorldOriginCommitReceipt"/> (#13267).</summary>
    internal void OnOriginCommitted(WorldOriginCommitReceipt receipt)
    {
        if (disposed) return;
        carrying?.RebaseOrigin(receipt);
    }

    /// <summary>Removes unheld transient ground bags/loose objects inside a dungeon or debug room when that space closes (#13108, #13247, #13267).</summary>
    internal void ClearSeparateSpaceThings()
    {
        if (disposed) return;
        List<TrackedContainer> ephemeral =
        [
            .. containersById.Values.Where(c => c.Ephemeral && carrying?.IsHeld(c.Id) != true),
        ];
        foreach (TrackedContainer entry in ephemeral)
            RemoveContainerThing(entry, new Cause(Became.GoneWithItsPlace), markDirty: false);
        if (!IsSeparateNow)
            carrying?.ClearSeparate();
    }

    /// <summary>
    /// Spawns a loose physical frontier object (<see cref="WorldContainerKind.SupplyCrate"/>,
    /// <see cref="WorldContainerKind.CampSupplies"/>, <see cref="WorldContainerKind.Keg"/>,
    /// <see cref="WorldContainerKind.HeavyCrate"/>, <see cref="WorldContainerKind.SmallParcel"/>,
    /// or <see cref="WorldContainerKind.GroundBag"/>) registered with <see cref="WanderingCarrying"/> (#13267).
    /// </summary>
    /// <summary>Whether persistent town owned loose goods have already been seeded for <paramref name="townKey"/> (#13273 R13273-2).</summary>
    internal bool HasSeededTown(string townKey) => !string.IsNullOrWhiteSpace(townKey) && seededTowns.Contains(townKey);

    /// <summary>Marks <paramref name="townKey"/> as having its persistent owned goods seeded so revisits and reloads never respawn or duplicate stock (#13273 R13273-2).</summary>
    internal void MarkTownSeeded(string townKey)
    {
        if (string.IsNullOrWhiteSpace(townKey)) return;
        if (seededTowns.Add(townKey))
            dirty = true;
    }

    /// <summary>
    /// Binds a live <c>WanderingTradeModule</c> shop shelf <see cref="Container"/> directly as an interactive
    /// world <see cref="WorldContainerKind.MarketStall"/> counter target in <see cref="Things"/> without copying or
    /// duplicating stock, so buying, selling, restocking, witnessed taking, and returning share one authoritative
    /// container persisted by <c>SaveManifest.TownTrade</c> across revisits and reloads (#13273 R13273-2).
    /// </summary>
    internal string SyncTownShopCounter(
        string shelfThingId,
        string ownerGroup,
        string placeName,
        Container shelfContainer,
        double worldX,
        double worldY,
        double worldZ,
        float yawRadians = 0f)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shelfThingId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerGroup);
        ArgumentNullException.ThrowIfNull(shelfContainer);
        EnsureSessionBound();

        Spot spot = new(PlaceName, new Vector3((float)worldX, (float)worldY, (float)worldZ), yawRadians);
        if (containersById.TryGetValue(shelfThingId, out TrackedContainer? existing)
            && ReferenceEquals(existing.BoundContainer, shelfContainer))
        {
            bool moved = Math.Abs(existing.WorldX - worldX) > 1e-3d
                || Math.Abs(existing.WorldY - worldY) > 1e-3d
                || Math.Abs(existing.WorldZ - worldZ) > 1e-3d
                || MathF.Abs(existing.YawRadians - yawRadians) > 1e-3f;
            if (moved)
            {
                (int oldSx, int oldSz) = SquareOf(existing.WorldX, existing.WorldZ);
                (int newSx, int newSz) = SquareOf(worldX, worldZ);
                if (oldSx != newSx || oldSz != newSz)
                    RemoveContainerSquare(existing);
                existing.WorldX = worldX;
                existing.WorldY = worldY;
                existing.WorldZ = worldZ;
                existing.YawRadians = yawRadians;
                if (oldSx != newSx || oldSz != newSz)
                    IndexContainerSquare(existing);
                things.Move(shelfThingId, in spot);
                holdings.Provenance.MoveContainer(shelfThingId, spot);
            }
            TryFlushRestoredUseBridge(forceMissing: false);
            return shelfThingId;
        }

        if (existing is not null)
        {
            containersById.Remove(shelfThingId);
            RemoveContainerSquare(existing);
            if (things.TryGet(shelfThingId, out Usable _))
                things.Remove(shelfThingId);
        }

        ContainerContents? savedContents = null;
        List<(InventoryStackId Id, Mark Mark)> savedMarks = [];
        List<(InventoryStackId Id, string Name)> savedStackNames = [];
        List<(EntityId Id, string Name)> savedUniqueNames = [];

        if (holdings.Store.TryGetInventory(shelfContainer.Owner, out _))
        {
            savedContents = localContainers.Read(shelfContainer);
            InventoryView view = holdings.Store.View(shelfContainer.Owner);
            foreach (InventoryStack stack in view.Stacks)
            {
                StackPlace place = new(shelfContainer.Owner, stack.Id);
                Mark mark = holdings.Marks.Of(place);
                if (mark != Mark.None) savedMarks.Add((stack.Id, mark));
                if (holdings.Histories.NameOf(place) is string sName) savedStackNames.Add((stack.Id, sName));
            }
            foreach (UniqueInventoryItem u in view.UniqueItems)
            {
                if (holdings.Histories.NameOf(u.Entity) is string uName) savedUniqueNames.Add((u.Entity, uName));
            }
            localContainers.Retire(shelfContainer);
        }

        string label = string.IsNullOrWhiteSpace(placeName) ? "Shop counter" : $"{placeName.Trim()} counter";
        TrackedContainer tracked = new(
            shelfThingId,
            WorldContainerKind.MarketStall,
            worldX,
            worldY,
            worldZ,
            yawRadians,
            opened: true,
            ephemeral: false,
            PlaceName,
            ownerGroup)
        {
            IsExternalTradeShelf = true,
            DisplayLabel = label,
        };
        HoldsThings holds = new(contents)
        {
            Look = new Use(InspectVerb, $"Look at {label}"),
            LookEmpty = new Use(InspectVerb, $"{label} (empty)"),
            TakesIn = true,
            IsList = true,
            GoesWhenEmpty = false,
            KnownAtOnce = true,
            WhyShut = _ => tracked.ShutReason,
            OpenTo = _ => tracked.ShutReason is null,
        };
        tracked.Holds = holds;
        containersById[shelfThingId] = tracked;
        IndexContainerSquare(tracked);

        Vector3 size = WorldThingsPresenter.MarketStallSize;
        Shape shape = new(new Extent(new(-size.X * 0.5f, 0f, -size.Z * 0.5f), new(size.X * 0.5f, size.Y, size.Z * 0.5f)))
        {
            Reach = ContainerReachMetres,
        };
        Owner shopOwner = Owner.Of(ownerGroup);

        transferringContainers[shelfThingId] = shelfContainer;
        try
        {
            things.Add(shelfThingId, in spot, shape, actor =>
            {
                actor.Give(holds);
                actor.Give(new Belongs(worldOwnership, shopOwner));
            });

            tracked.ContainerReady = true;
            tracked.BoundContainer = holds.Container;
            shelfContainer.Holder = new Holder(shelfThingId, null);

            if (savedContents is not null)
            {
                if (holdings.Store.TryGetInventory(shelfContainer.Owner, out _))
                    localContainers.Retire(shelfContainer);
                localContainers.Restore(shelfContainer, savedContents);
                foreach ((InventoryStackId id, Mark mark) in savedMarks)
                    holdings.Marks.Set(new StackPlace(shelfContainer.Owner, id), mark);
                foreach ((InventoryStackId id, string name) in savedStackNames)
                    holdings.Histories.Set(new StackPlace(shelfContainer.Owner, id), name);
                foreach ((EntityId id, string name) in savedUniqueNames)
                    holdings.Histories.Set(id, name);
            }
            holdings.Provenance.MoveContainer(shelfThingId, spot);
            contents.Change(shelfThingId, static (_, _) => { });
        }
        finally
        {
            transferringContainers.Remove(shelfThingId);
        }

        TryFlushRestoredUseBridge(forceMissing: false);
        return shelfThingId;
    }

    internal string SpawnLooseObject(
        string id,
        WorldContainerKind kind,
        double worldX,
        double worldY,
        double worldZ,
        float yawRadians = 0f,
        IReadOnlyList<SavedWorldItem>? initialItems = null,
        string? ownerGroup = null,
        bool? ephemeral = null,
        bool saveNow = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!CarryableCatalog.IsCarryable(kind))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "SpawnLooseObject requires a carryable loose object kind.");
        EnsureSessionBound();
        bool isEphemeral = ephemeral ?? inSeparateSpace();
        if (containersById.TryGetValue(id, out TrackedContainer? existing))
            RemoveContainerThing(existing, new Cause(Became.ClearedAway), markDirty: false);

        CreateContainerThing(
            id,
            kind,
            worldX,
            worldY,
            worldZ,
            yawRadians,
            opened: true,
            initialItems ?? [],
            ephemeral: isEphemeral,
            ownerGroup: ownerGroup);

        if (!isEphemeral)
        {
            dirty = true;
            if (saveNow) SaveNow();
        }
        return id;
    }

    /// <summary>
    /// Spawns a standalone swinging doorway (<see cref="Openable"/> + <see cref="ClosesWay"/>) at the given
    /// world floor position so overworld scenes and headless QA runs exercise real shut-door barriers (#13418).
    /// </summary>
    internal string SpawnDoor(
        string id,
        double worldX,
        double worldFloorY,
        double worldZ,
        float yawRadians = 0f,
        float width = WorldThingsPresenter.PieceDoorWidth,
        float height = WorldThingsPresenter.PieceDoorHeight)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        EnsureSessionBound();
        if (doorsById.Remove(id))
        {
            if (things.TryGet(id, out Usable _))
                things.Remove(id);
        }
        RegisterSwingingDoor(
            id,
            DoorKind.StandaloneDoor,
            worldX,
            worldFloorY + (height * 0.5d),
            worldZ,
            yawRadians,
            width,
            height,
            oneWayInsideNormal: null,
            tower: null);
        return id;
    }

    /// <summary>
    /// Spawns an owned town market stall (<see cref="WorldContainerKind.MarketStall"/>) whose stacks require minded taking
    /// (<see cref="Leave.No"/>) and accept genuine returns (<c>"put"</c>, #13273).
    /// </summary>
    internal string SpawnOwnedStall(
        string id,
        double worldX,
        double worldY,
        double worldZ,
        string ownerGroup,
        IReadOnlyList<SavedWorldItem> initialItems,
        float yawRadians = 0f,
        bool? ephemeral = null,
        bool saveNow = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerGroup);
        EnsureSessionBound();
        bool isEphemeral = ephemeral ?? inSeparateSpace();
        if (containersById.TryGetValue(id, out TrackedContainer? existing))
            RemoveContainerThing(existing, new Cause(Became.ClearedAway), markDirty: false);

        CreateContainerThing(
            id,
            WorldContainerKind.MarketStall,
            worldX,
            worldY,
            worldZ,
            yawRadians,
            opened: true,
            initialItems ?? [],
            ephemeral: isEphemeral,
            ownerGroup: ownerGroup);

        if (!isEphemeral)
        {
            dirty = true;
            if (saveNow) SaveNow();
        }
        return id;
    }

    /// <summary>
    /// Spawns an unattended owned loose good (<see cref="WorldContainerKind.LooseGoods"/>) taken whole without opening
    /// a container (<see cref="HoldsThings.Whole"/>, <c>GoesWhenEmpty = true</c>, #13273).
    /// </summary>
    internal string SpawnUnattendedGood(
        string id,
        double worldX,
        double worldY,
        double worldZ,
        string ownerGroup,
        SavedWorldItem item,
        string? displayLabel = null,
        float yawRadians = 0f,
        bool? ephemeral = null,
        bool saveNow = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerGroup);
        EnsureSessionBound();
        bool isEphemeral = ephemeral ?? inSeparateSpace();
        if (containersById.TryGetValue(id, out TrackedContainer? existing))
            RemoveContainerThing(existing, new Cause(Became.ClearedAway), markDirty: false);

        string resolvedLabel = !string.IsNullOrWhiteSpace(displayLabel)
            ? displayLabel.Trim()
            : ItemCatalog.TryFind(item.ItemCode, out CatalogItem catalogItem)
                ? catalogItem.Name.ToLowerInvariant()
                : "goods";

        CreateContainerThing(
            id,
            WorldContainerKind.LooseGoods,
            worldX,
            worldY,
            worldZ,
            yawRadians,
            opened: true,
            [item],
            ephemeral: isEphemeral,
            ownerGroup: ownerGroup,
            looseLabel: resolvedLabel);

        if (!isEphemeral)
        {
            dirty = true;
            if (saveNow) SaveNow();
        }
        return id;
    }

    /// <summary>
    /// Transfers any object currently carried by the player across a place boundary within the active session
    /// (e.g. overworld &lt;-&gt; building interior or cave) while keeping identity, contents, owner, and followed <see cref="Histories"/> intact (#13267).
    /// </summary>
    internal int CarryAcrossPlace(string targetPlace, Vector3 newCarrierWorldFeet, float newYawRadians, Vector3 newEyeLocal, Vector3 newForward)
    {
        EnsureSessionBound();
        if (carrying is null || !carrying.IsPlayerCarrying) return 0;
        Spot newSpot = new(targetPlace, newCarrierWorldFeet, newYawRadians);
        int moved = carrying.CarryAcross(playerActor, in newSpot, newEyeLocal, newForward);
        if (moved > 0)
        {
            SyncCarryableContainers();
            dirty = true;
        }
        return moved;
    }

    /// <summary>
    /// Atomic crossing commit handler invoked from <see cref="ICrossingRules.Moved"/> (#13416):
    /// transfers any object currently held by the player into the settled destination spot before
    /// <see cref="IGetsReady.Arrived"/> unloads the old spatial session, keeping identity, contents,
    /// ownership, occupied hands, and followed <see cref="Histories"/> intact.
    /// </summary>
    internal int CarryAcrossOnCrossing(Trip trip, IReadOnlyList<Arrival> arrivals, Gaze newLocalGaze)
    {
        ArgumentNullException.ThrowIfNull(trip);
        ArgumentNullException.ThrowIfNull(arrivals);
        if (arrivals.Count == 0) return 0;

        EnsureSessionBound();
        if (carrying is null) return 0;

        Spot arrival = arrivals[0].At;
        bool nowSeparate = IsSeparateNow;
        string targetPlace = nowSeparate ? ActiveSeparatePlaceName() : PlaceName;
        Spot carrySpot = new(targetPlace, arrival.Feet, arrival.Yaw);

        bool hasHeldInOtherSpace = nowSeparate
            ? carrying.Overworld.CarriedBy(playerActor) is not null
            : carrying.Separate?.CarriedBy(playerActor) is not null;

        if (hasHeldInOtherSpace)
        {
            List<string> movedIds = carrying.TransferHeldBetweenSpaces(
                playerActor,
                toSeparate: nowSeparate,
                in carrySpot,
                newLocalGaze.Eyes,
                newLocalGaze.Forward);
            if (movedIds.Count == 0) return 0;

            for (int i = 0; i < movedIds.Count; i++)
            {
                string id = movedIds[i];
                if (!containersById.TryGetValue(id, out TrackedContainer? entry)) continue;
                TransferContainerBetweenRegistries(entry, toSeparate: nowSeparate, in carrySpot);
            }

            SyncCarryableContainers();
            dirty = true;
            RefreshPrompt();
            return movedIds.Count;
        }

        if (!carrying.IsPlayerCarrying) return 0;
        int moved = carrying.CarryAcross(playerActor, in carrySpot, newLocalGaze.Eyes, newLocalGaze.Forward);
        if (moved > 0)
        {
            SyncCarryableContainers();
            dirty = true;
            RefreshPrompt();
        }
        return moved;
    }

    /// <summary>
    /// Transfers any object currently carried by the player across a <see cref="SpatialSession"/> boundary
    /// (overworld &lt;-&gt; dungeon/debug room) via <see cref="Carrying.CarryAcross"/>, preserving identity,
    /// contents, ownership, occupied hands, and followed <see cref="Histories"/> (#13267).
    /// </summary>
    internal int CarryAcrossToCurrentSpace(Vector3 newCarrierWorldFeet, Gaze newLocalGaze)
    {
        EnsureSessionBound();
        if (carrying is null) return 0;
        bool nowSeparate = IsSeparateNow;
        string targetPlace = nowSeparate ? ActiveSeparatePlaceName() : PlaceName;
        float yaw = Facing.Yaw(newLocalGaze.Forward);
        Spot newSpot = new(targetPlace, newCarrierWorldFeet, yaw);

        List<string> movedIds = carrying.TransferHeldBetweenSpaces(
            playerActor,
            toSeparate: nowSeparate,
            in newSpot,
            newLocalGaze.Eyes,
            newLocalGaze.Forward);
        if (movedIds.Count == 0) return 0;

        for (int i = 0; i < movedIds.Count; i++)
        {
            string id = movedIds[i];
            if (!containersById.TryGetValue(id, out TrackedContainer? entry)) continue;
            TransferContainerBetweenRegistries(entry, toSeparate: nowSeparate, in newSpot);
        }

        SyncCarryableContainers();
        dirty = true;
        RefreshPrompt();
        return movedIds.Count;
    }

    /// <summary>Sets down the player's carried loose object where they look (#13267).</summary>
    internal CarryResult PutDownCarried()
    {
        EnsureSessionBound();
        CarryHand hand = ResolvePlayerCarryHand();
        CarryResult res = carrying!.PutDown(in hand);
        FinishCarryAction(res, "Set it down.");
        return res;
    }

    /// <summary>Gently releases the player's carried loose object where held (#13267).</summary>
    internal CarryResult ReleaseCarried()
    {
        EnsureSessionBound();
        CarryHand hand = ResolvePlayerCarryHand();
        CarryResult res = carrying!.Release(in hand);
        FinishCarryAction(res, "Let go.");
        return res;
    }

    /// <summary>Throws the player's carried loose object along their authoritative gaze (#13267).</summary>
    internal CarryResult ThrowCarried()
    {
        EnsureSessionBound();
        CarryHand hand = ResolvePlayerCarryHand();
        CarryResult res = carrying!.Throw(in hand);
        FinishCarryAction(res, "Threw it.");
        return res;
    }

    private void FinishCarryAction(CarryResult res, string successMessage)
    {
        if (res.Succeeded)
        {
            CloseCarryRing();
            SyncCarryableContainers();
            lastOutcome = successMessage;
            lastUseSaid = string.Empty;
            onNotice?.Invoke(successMessage);
        }
        else if (!string.IsNullOrEmpty(res.WhyNot))
        {
            lastOutcome = res.WhyNot;
            lastUseSaid = res.WhyNot;
            onRefused?.Invoke(res.WhyNot);
            onNotice?.Invoke(res.WhyNot);
        }
        RefreshPrompt();
    }

    /// <summary>Breaks/destroys a world container with an explicit <see cref="Cause"/> (default <see cref="Became.BrokenToPieces"/>), ending followed items inside (#13247).</summary>
    internal bool BreakContainer(string containerId, Cause? cause = null)
    {
        if (!containersById.TryGetValue(containerId, out TrackedContainer? entry)) return false;
        bool wasHeldByPlayer = carrying?.IsHeldBy(entry.Id, playerActor) == true;
        RemoveContainerThing(entry, cause ?? new Cause(Became.BrokenToPieces, holdings.Provenance.PlayerActor), markDirty: !entry.Ephemeral || wasHeldByPlayer);
        if (!entry.Ephemeral || wasHeldByPlayer)
        {
            holdings.SaveHistoriesIfUnsaved();
            SaveNow();
        }
        return true;
    }

    /// <summary>Registers a temporary or NPC body in the doorway crowd roster (for tests or nearby actors blocking a closing door).</summary>
    internal ActorId RegisterBlockingActor(string key, Vector3 localFeet, BodySize? body = null)
    {
        ActorOrigin origin = ActorOrigin.Seeded(PlaceName, key);
        ActorId id = ledger.Know(origin);
        if (!roster.TryGet(id, out _))
        {
            roster.Belong(PlaceName, [new(origin, new Spot(PlaceName, frame.ToWorld(localFeet)))]);
            roster.Step(0d);
            if (body is BodySize custom && roster.TryGet(id, out Actor? actor) && actor is not null)
                actor.Give(new Body(custom));
        }
        else
        {
            roster.Walk(id, localFeet, 0f);
        }

        return id;
    }

    /// <summary>Moves a previously registered doorway-blocking actor.</summary>
    internal void MoveBlockingActor(ActorId id, Vector3 localFeet) => roster.Walk(id, localFeet, 0f);

    /// <summary>
    /// Syncs live walking-space creature and NPC bodies into the doorway crowd roster (#13108 R13108-3)
    /// so <see cref="Doorways"/> never closes a swinging door onto any live occupant.
    /// </summary>
    internal void SyncLiveOccupants(IEnumerable<(string Key, Vector3 LocalFeet, BodySize Body)> occupants)
    {
        if (inSeparateSpace()) return;
        EnsureSessionBound();

        activeOccupantKeys.Clear();
        addedOccupants.Clear();
        foreach ((string key, Vector3 localFeet, BodySize body) in occupants)
        {
            if (string.IsNullOrEmpty(key)) continue;
            activeOccupantKeys.Add(key);
            if (syncedOccupants.TryGetValue(key, out (ActorId Id, BodySize Body) existing))
            {
                if (!existing.Body.Equals(body) && roster.TryGet(existing.Id, out _))
                {
                    roster.Reshape(existing.Id, new Body(body));
                    syncedOccupants[key] = (existing.Id, body);
                }
                if (roster.TryGet(existing.Id, out _))
                    roster.Walk(existing.Id, localFeet, 0f);
            }
            else
            {
                ActorOrigin origin = new(OriginKind.Made, PlaceName, $"occ:{key}", 0UL);
                ActorId id = roster.Make(origin, new Spot(PlaceName, frame.ToWorld(localFeet)));
                syncedOccupants[key] = (id, body);
                addedOccupants.Add((id, body));
            }
        }

        staleOccupantKeys.Clear();
        foreach (string key in syncedOccupants.Keys)
        {
            if (!activeOccupantKeys.Contains(key))
                staleOccupantKeys.Add(key);
        }

        for (int i = 0; i < staleOccupantKeys.Count; i++)
        {
            string staleKey = staleOccupantKeys[i];
            if (syncedOccupants.Remove(staleKey, out (ActorId Id, BodySize Body) removed))
                roster.Remove(removed.Id, "left");
        }

        if (addedOccupants.Count > 0 || staleOccupantKeys.Count > 0)
            roster.Step(0d);

        for (int i = 0; i < addedOccupants.Count; i++)
        {
            (ActorId addedId, BodySize addedBody) = addedOccupants[i];
            if (roster.TryGet(addedId, out _))
                roster.Reshape(addedId, new Body(addedBody));
        }
    }

    /// <summary>Syncs swinging doors for player-built <see cref="PieceKind.Doorway"/> frames and voxel <see cref="BlockEntityKind.Door"/>/<see cref="BlockEntityKind.Container"/> cells.</summary>
    internal void SyncBuiltStructures(BuildPieceSet? pieces, BlockEntityIndex? blockEntities)
    {
        if (inSeparateSpace()) return;

        if (pieces is not null && pieces.Revision != syncedPieceRevision)
        {
            syncedPieceRevision = pieces.Revision;
            HashSet<string> expected = new(StringComparer.Ordinal);
            foreach (PlacedPiece piece in pieces.Pieces)
            {
                if (piece.Kind != PieceKind.Doorway) continue;
                string id = PieceDoorId(piece);
                expected.Add(id);
                if (!doorsById.ContainsKey(id))
                {
                    Vector3 anchor = piece.Anchor;
                    float yaw = piece.Turn * (MathF.PI * 0.5f);
                    RegisterSwingingDoor(
                        id,
                        DoorKind.PieceDoor,
                        anchor.X,
                        anchor.Y + (WorldThingsPresenter.PieceDoorHeight * 0.5f),
                        anchor.Z,
                        yaw,
                        WorldThingsPresenter.PieceDoorWidth,
                        WorldThingsPresenter.PieceDoorHeight,
                        oneWayInsideNormal: null,
                        tower: null);
                }
            }

            RemoveStaleDoors(DoorKind.PieceDoor, expected);
        }

        if (blockEntities is not null && blockEntities.Revision != syncedBlockRevision)
        {
            syncedBlockRevision = blockEntities.Revision;
            HashSet<string> expectedDoors = new(StringComparer.Ordinal);
            HashSet<string> expectedContainers = new(StringComparer.Ordinal);
            foreach (BlockEntity entity in blockEntities.All)
            {
                if (entity.Kind == BlockEntityKind.Door)
                {
                    string id = BlockDoorId(entity.Cell);
                    expectedDoors.Add(id);
                    if (!doorsById.ContainsKey(id))
                    {
                        if (!savedDoorOpen.ContainsKey(id) && entity.State != 0)
                            savedDoorOpen[id] = true;
                        RegisterSwingingDoor(
                            id,
                            DoorKind.BlockDoor,
                            entity.Cell.X + 0.5d,
                            entity.Cell.Y + (WorldThingsPresenter.BlockDoorHeight * 0.5d),
                            entity.Cell.Z + 0.5d,
                            0f,
                            WorldThingsPresenter.BlockDoorWidth,
                            WorldThingsPresenter.BlockDoorHeight,
                            oneWayInsideNormal: null,
                            tower: null);
                    }
                }
                else if (entity.Kind == BlockEntityKind.Container)
                {
                    string id = PlacedContainerId(entity.Cell);
                    expectedContainers.Add(id);
                    if (!containersById.ContainsKey(id))
                    {
                        CreateContainerThing(
                            id,
                            WorldContainerKind.PlacedContainer,
                            entity.Cell.X + 0.5d,
                            entity.Cell.Y,
                            entity.Cell.Z + 0.5d,
                            yawRadians: 0f,
                            opened: false,
                            initialItems: []);
                    }
                }
            }

            RemoveStaleDoors(DoorKind.BlockDoor, expectedDoors);
            RemoveStalePlacedContainers(expectedContainers);
        }
    }

    /// <summary>Syncs nearby Buried Prime tower one-way gates (<see cref="OpensFrom"/>) and loot caches (<see cref="WorldContainerKind.TowerCache"/>).</summary>
    internal void SyncNearbyTowers(
        PlannedUnderground? underground,
        Vector3 playerWorldFeet,
        Func<PlannedUnderground.PlacedTower, bool>? isGateShellClosed = null)
    {
        if (underground is null || inSeparateSpace()) return;

        foreach (PlannedUnderground.PlacedTower placed in underground.Towers)
        {
            TowerInterior tower = placed.Tower;
            double dx = tower.CentreX - playerWorldFeet.X;
            double dz = tower.CentreZ - playerWorldFeet.Z;
            if ((dx * dx) + (dz * dz) > (double)ActiveThingRadiusMetres * ActiveThingRadiusMetres) continue;

            // 1. One-way tower gate onto the planned underway (#11260, docs/things.md OpensFrom, R13108-7).
            if (underground.UnderwayIfPlanned(placed) is (true, TowerUnderway))
            {
                string gateId = TowerGateId(tower.Crown.Index);
                if (!doorsById.ContainsKey(gateId))
                {
                    (IReadOnlyList<(int X, int Y, int Z)> cells, (int X, int Z) outward, _) = TowerTiers.GateShell(tower);
                    if (cells.Count > 0)
                    {
                        double ox = Math.Floor(tower.OriginX);
                        double oy = Math.Floor(tower.Tiers[0].OriginY);
                        double oz = Math.Floor(tower.OriginZ);
                        double minX = cells.Min(c => c.X) + ox, maxX = cells.Max(c => c.X) + ox + 1d;
                        double minY = cells.Min(c => c.Y) + oy, maxY = cells.Max(c => c.Y) + oy + 1d;
                        double minZ = cells.Min(c => c.Z) + oz, maxZ = cells.Max(c => c.Z) + oz + 1d;
                        float width = (float)Math.Max(1.2d, outward.X != 0 ? (maxZ - minZ) : (maxX - minX));
                        float height = (float)Math.Max(2.0d, maxY - minY);
                        float shellDepth = (float)Math.Max(DefaultTowerGateShellDepthMetres, outward.X != 0 ? (maxX - minX) : (maxZ - minZ));
                        float yaw = outward.X != 0 ? MathF.PI * 0.5f : 0f;
                        // Reconcile terrain shell vs saved door open state so one can never stay invisibly shut (R13108-7).
                        bool shellClosed = isGateShellClosed?.Invoke(placed) ?? true;
                        if (!savedDoorOpen.ContainsKey(gateId) && !shellClosed)
                            savedDoorOpen[gateId] = true;
                        // OpensFrom side is in unrotated door frame: invert yaw to map world inside normal into local frame.
                        Vector3 worldInside = Vector3.Normalize(new Vector3(-outward.X, 0f, -outward.Z));
                        Vector3 localInside = Vector3.Transform(worldInside, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -yaw));
                        RegisterSwingingDoor(
                            gateId,
                            DoorKind.TowerGate,
                            (minX + maxX) * 0.5d,
                            (minY + maxY) * 0.5d,
                            (minZ + maxZ) * 0.5d,
                            yaw,
                            width,
                            height,
                            oneWayInsideNormal: localInside,
                            tower: placed,
                            shellDepth: shellDepth);
                        if (savedDoorOpen.TryGetValue(gateId, out bool savedOpen) && savedOpen && shellClosed)
                            onTowerGateOpened?.Invoke(placed);
                    }
                }
            }

            // 2. Buried Prime tower ground-floor loot cache (#11254, #13108).
            string cacheId = TowerCacheId(tower.Crown.Index);
            if (!containersById.ContainsKey(cacheId))
            {
                TowerCache cache = tower.Cache;
                TrackedContainer created = CreateContainerThing(
                    cacheId,
                    WorldContainerKind.TowerCache,
                    cache.X,
                    cache.Y,
                    cache.Z,
                    yawRadians: 0f,
                    opened: false,
                    initialItems: []);
                created.TowerCacheSeed = cache.Seed;
            }
            else if (containersById.TryGetValue(cacheId, out TrackedContainer? existing) && existing.TowerCacheSeed == 0UL)
            {
                existing.TowerCacheSeed = tower.Cache.Seed;
            }
        }
    }

    /// <summary>Syncs transient dynamic interactables (keepers, boat, sled, dungeon entrance/exit, debug-room buttons) into <see cref="Things"/>.</summary>
    internal void SyncDynamicThings(IReadOnlyList<DynamicWorldThing> live)
    {
        unaimedFallback = null;
        if (!HasLivePlayerBody)
            ForgetCachedTarget();
        bool separate = inSeparateSpace();
        string activePlace = separate ? ActiveSeparatePlaceName() : PlaceName;
        RustyWorlds.Handling.Things targetRegistry = separate ? separateThings : things;
        Ownership activeOwnership = separate ? separateOwnership : worldOwnership;
        Contents activeContents = separate ? separateContents : contents;
        HashSet<string> activeIds = new(StringComparer.Ordinal);
        for (int i = 0; i < live.Count; i++)
        {
            DynamicWorldThing spec = live[i];
            activeIds.Add(spec.Id);
            if (spec.UnaimedFallback)
                unaimedFallback = spec;

            Vector3 spotFeet = separate ? spec.LocalPosition : frame.ToWorld(spec.LocalPosition);
            if (dynamicHandlers.TryGetValue(spec.Id, out DynamicThingHandler? handler))
            {
                bool needsRebuild = handler.InSeparate != separate
                    || !string.Equals(handler.Spec.OwnerGroup, spec.OwnerGroup, StringComparison.Ordinal)
                    || handler.Spec.KeeperActorId != spec.KeeperActorId
                    || handler.Spec.OnlyGiveBack != spec.OnlyGiveBack
                    || !string.Equals(handler.Spec.CustomVerb?.Name, spec.CustomVerb?.Name, StringComparison.Ordinal);
                if (needsRebuild)
                {
                    (handler.InSeparate ? separateThings : things).Remove(spec.Id);
                    witnessActorByThingId.Remove(spec.Id);
                    thingColliders.Remove(spec.Id);
                    handler = new DynamicThingHandler(spec, separate, this);
                    dynamicHandlers[spec.Id] = handler;
                    AddDynamicThingActor(targetRegistry, activeOwnership, activeContents, spec, handler, activePlace, spotFeet, separate);
                }
                else
                {
                    handler.Update(spec, separate);
                    if (spec.Collider.IsSet) thingColliders[spec.Id] = spec.Collider;
                    else thingColliders.Remove(spec.Id);
                    Spot spot = new(activePlace, spotFeet);
                    targetRegistry.Move(spec.Id, in spot);
                }
            }
            else
            {
                DynamicThingHandler created = new(spec, separate, this);
                dynamicHandlers[spec.Id] = created;
                AddDynamicThingActor(targetRegistry, activeOwnership, activeContents, spec, created, activePlace, spotFeet, separate);
            }
        }

        staleDynamicIds.Clear();
        foreach (string id in dynamicHandlers.Keys)
        {
            if (!activeIds.Contains(id))
                staleDynamicIds.Add(id);
        }

        for (int i = 0; i < staleDynamicIds.Count; i++)
        {
            string id = staleDynamicIds[i];
            if (dynamicHandlers.Remove(id, out DynamicThingHandler? staleHandler))
            {
                witnessActorByThingId.Remove(id);
                thingColliders.Remove(id);
                (staleHandler.InSeparate ? separateThings : things).Remove(id);
            }
        }
    }

    /// <summary>
    /// Handles a first-visit POI supply cache (<c>docs/things.md</c>): spawns a persistent <see cref="WorldContainerKind.PoiCache"/>
    /// at the POI site, transfers everything that fits into <see cref="Holdings.Pack"/>, and leaves any overflow inside the cache
    /// instead of deleting it.
    /// </summary>
    internal PartialTransferOutcome ReceivePoiCache(PoiSite site, IReadOnlyList<ItemCount> items)
    {
        string id = PoiCacheId(site);
        if (!containersById.TryGetValue(id, out TrackedContainer? container))
        {
            double wy = groundAt(site.X, site.Z);
            SavedWorldItem[] initial = [.. items.Where(i => i.Count > 0).Select(i => new SavedWorldItem(i.Item.Code, i.Count))];
            container = CreateContainerThing(id, WorldContainerKind.PoiCache, site.X, wy, site.Z, 0f, opened: true, initial);
            dirty = true;
        }

        return TakeWhatFits(container, $"supply cache at the {site.Kind}");
    }

    /// <summary>
    /// Moves <paramref name="count"/> items directly from player pack slot <paramref name="sourcePackSlot"/> into a
    /// settled ground drop bag in one atomic <see cref="ContainerEdit"/> with <see cref="Became.PutDown"/> so named
    /// followed items keep unbroken provenance across drops (#13247).
    /// </summary>
    internal string DropFromPackSlot(Vector3 playerWorldFeet, float playerYawRadians, Vector3 lookForward, int sourcePackSlot, CatalogItem item, int count)
    {
        if (count <= 0 || !InventorySlots.IsSlot(sourcePackSlot)) return string.Empty;
        EnsureSessionBound();

        bool separate = inSeparateSpace();
        (double wx, double wy, double wz, Vector3 handsLocal, bool pendingSettle) = ResolveDropSpot(playerWorldFeet, playerYawRadians, lookForward, separate);
        TrackedContainer? mergeTarget = FindNearbyGroundBag(handsLocal, wx, wy, wz, BagMergeRadiusMetres, separate);
        TrackedContainer bag;
        if (mergeTarget is not null)
        {
            bag = mergeTarget;
        }
        else
        {
            if (!separate) EnforceGroundBagCap();
            string id = separate ? $"sepbag:{nextBagSequence++}" : $"bag:{nextBagSequence++}";
            bag = CreateContainerThing(id, WorldContainerKind.GroundBag, wx, wy, wz, playerYawRadians, opened: true, [], ephemeral: separate, pendingSettle: pendingSettle);
        }

        string? failed = holdings.Change(edit =>
        {
            ContainerMove mv = edit.MoveStack(holdings.Pack, bag.Container, InventorySlots.Stack(sourcePackSlot), (ulong)count, WhenFull.RefuseAll);
            return mv.Moved == (ulong)count ? null : mv.Stop.ToString();
        }, new Cause(Became.PutDown, holdings.Provenance.PlayerActor));

        if (failed is not null)
        {
            if (mergeTarget is null && TotalItemCount(bag) == 0)
                RemoveContainerThing(bag, new Cause(Became.ClearedAway), markDirty: false);
            return string.Empty;
        }

        carrying?.RefreshSpec(bag.Id);
        if (!separate)
        {
            dirty = true;
            holdings.SaveIfUnsaved();
            SaveNow();
        }
        else
        {
            holdings.SaveIfUnsaved();
        }
        return bag.Id;
    }

    private (double Wx, double Wy, double Wz, Vector3 HandsLocal, bool PendingSettle) ResolveDropSpot(
        Vector3 playerWorldFeet,
        float playerYawRadians,
        Vector3 lookForward,
        bool separate)
    {
        Vector3 feetLocal = separate ? playerWorldFeet : frame.ToLocal(playerWorldFeet);
        Vector3 handsLocal = feetLocal + (Vector3.UnitY * DropHandsHeightMetres);
        Vector3 flatForward = new(lookForward.X, 0f, lookForward.Z);
        flatForward = flatForward.LengthSquared() > 1e-6f
            ? Vector3.Normalize(flatForward)
            : Facing.Forward(playerYawRadians);
        Vector3 aheadLocal = handsLocal + (flatForward * DropForwardMetres);
        Vector3 chosenLocal = barriers.Stops(Reaching.Hand, handsLocal, aheadLocal) ? handsLocal : aheadLocal;

        float? supportLocalY = barriers.CastSupportDown(chosenLocal, DropSupportSearchMetres);
        bool pendingSettle = supportLocalY is null;
        float settledLocalY = supportLocalY ?? feetLocal.Y;

        double wx = separate ? chosenLocal.X : chosenLocal.X + frame.Origin.X;
        double wz = separate ? chosenLocal.Z : chosenLocal.Z + frame.Origin.Z;
        double wy = separate ? settledLocalY : settledLocalY + frame.Origin.Y;
        return (wx, wy, wz, handsLocal, pendingSettle);
    }

    /// <summary>
    /// Lays <paramref name="count"/> of <paramref name="item"/> onto settled ground in front of the player
    /// (stopping short of walls/shut doors via <see cref="WorldBarriers"/>), merging into a nearby bag within
    /// <see cref="BagMergeRadiusMetres"/> or creating a new <see cref="WorldContainerKind.GroundBag"/> (<c>docs/things.md</c>).
    /// </summary>
    internal string DropToGround(Vector3 playerWorldFeet, float playerYawRadians, Vector3 lookForward, CatalogItem item, int count)
    {
        if (count <= 0) return string.Empty;
        EnsureSessionBound();

        bool separate = inSeparateSpace();
        (double wx, double wy, double wz, Vector3 handsLocal, bool pendingSettle) = ResolveDropSpot(playerWorldFeet, playerYawRadians, lookForward, separate);

        TrackedContainer? mergeTarget = FindNearbyGroundBag(handsLocal, wx, wy, wz, BagMergeRadiusMetres, separate);
        if (mergeTarget is not null)
        {
            AddItemToContainer(mergeTarget, item, count);
            if (!separate)
            {
                dirty = true;
                SaveNow();
            }
            return mergeTarget.Id;
        }

        if (!separate) EnforceGroundBagCap();
        string id = separate ? $"sepbag:{nextBagSequence++}" : $"bag:{nextBagSequence++}";
        CreateContainerThing(
            id,
            WorldContainerKind.GroundBag,
            wx,
            wy,
            wz,
            playerYawRadians,
            opened: true,
            [new SavedWorldItem(item.Code, count)],
            ephemeral: separate,
            pendingSettle: pendingSettle);
        if (!separate)
        {
            dirty = true;
            SaveNow();
        }
        return id;
    }

    /// <summary>
    /// Updates player gaze in <see cref="Pointing"/>, steps <see cref="UseKey"/>, refreshes <see cref="CurrentPrompt"/>,
    /// and returns whether an interaction ran plus any outcome/refusal message.
    /// </summary>
    internal (bool Acted, string? Outcome) StepUseKey(bool isDown, float elapsedSeconds, Vector3 eyeLocal, Vector3 forward)
    {
        EnsureSessionBound();

        Vector3 lookDir = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : -Vector3.UnitZ;
        lastLookForward = lookDir;
        lastPlayerFeetLocal = eyeLocal - (Vector3.UnitY * PlayerEyeToFeetMetres);
        lastPlayerYaw = MathF.Atan2(lookDir.X, -lookDir.Z);

        if (!HasLivePlayerBody)
        {
            ForgetCachedTarget();
            wasUseDown = isDown;
            return (false, null);
        }

        roster.Walk(playerActor, lastPlayerFeetLocal, lastPlayerYaw);
        hasLivePlayerPose = true;
        TryFlushRestoredUseBridge(forceMissing: false);

        actedInStep = false;
        lastOutcome = null;

        // While carrying a loose object, tap E puts it down where you look and holding E opens
        // the unified CommandsPage carry radial ("Put down", "Let go", "Throw") (#13267).
        if (carrying?.CarriedByPlayer is string carriedId)
        {
            if (carryRingOpen && commandRing is { IsOpen: true })
            {
                if (isDown && !wasUseDown)
                {
                    actedInStep = true;
                    if (commandRing.Pointed is int slotIdx)
                    {
                        Refusal? confirmRefusal = commandRing.StartConfirm(slotIdx);
                        if (confirmRefusal is not null)
                        {
                            lastUseSaid = confirmRefusal.Why;
                            lastOutcome = confirmRefusal.Why;
                            onRefused?.Invoke(confirmRefusal.Why);
                        }
                    }
                }
            }
            else
            {
                if (isDown && !wasUseDown)
                {
                    carryUsePressed = true;
                    carryHoldSeconds = 0f;
                }
                if (isDown && carryUsePressed)
                {
                    carryHoldSeconds += MathF.Max(0f, elapsedSeconds);
                    if (carryHoldSeconds >= CarryHoldOpenSeconds)
                    {
                        OpenCarryCommandRing(carriedId);
                        carryUsePressed = false;
                        carryHoldSeconds = 0f;
                    }
                }
                else if (!isDown && wasUseDown && carryUsePressed)
                {
                    carryUsePressed = false;
                    carryHoldSeconds = 0f;
                    actedInStep = true;
                    _ = PutDownCarried();
                }
            }

            wasUseDown = isDown;
            SyncCommandRing();
            RefreshPrompt();
            return (actedInStep || carryRingOpen, lastOutcome);
        }

        carryUsePressed = false;
        carryHoldSeconds = 0f;
        if (carryRingOpen) CloseCarryRing();

        Gaze gaze = new(eyeLocal, lookDir);
        pointing!.Look(in gaze);

        Refusal? keyRefusal = useKey!.Update(isDown, MathF.Max(0f, elapsedSeconds));
        if (keyRefusal is not null && string.IsNullOrEmpty(lastOutcome))
            lastOutcome = keyRefusal.Why;

        // Unaimed fallback (seated boat dismount skips barrier check; dungeon entrance/exit obeys barriers & reach, R13108-6).
        if (!actedInStep && isDown && !wasUseDown && pointing.At is null && TryGetUsableFallback(eyeLocal) is DynamicWorldThing fallback)
        {
            actedInStep = true;
            lastOutcome = fallback.Run();
        }

        wasUseDown = isDown;
        SyncSavedDoorStates();
        SyncCommandRing();
        if (commandRing is { IsOpen: true } && commandRing.Update() is Refusal gone)
        {
            lastUseSaid = gone.Why;
            if (string.IsNullOrEmpty(lastOutcome)) lastOutcome = gone.Why;
            onRefused?.Invoke(gone.Why);
        }
        RefreshPrompt();
        return (actedInStep || useKey.Showing is not null, lastOutcome);
    }

    /// <summary>Executes the currently pointed (or carried / unaimed-fallback) world thing once, as for words <c>use</c> commands.</summary>
    internal (bool Handled, string? Outcome) UseCurrentFaced(Vector3 eyeLocal, Vector3 forward)
    {
        RefreshGaze(eyeLocal, forward);
        if (!HasLivePlayerBody)
            return (false, null);
        if (carrying?.IsPlayerCarrying == true)
        {
            CarryResult res = PutDownCarried();
            return (true, res.Succeeded ? lastOutcome : res.WhyNot);
        }

        if (pointing!.At is Usable pointed && pointing.Offered.Count > 0)
        {
            lastOutcome = null;
            Named named = pointing.Named(0);
            Refusal? refusal = uses!.Begin(playerActor, in named);
            SyncSavedDoorStates();
            RefreshPrompt();
            if (refusal is not null)
            {
                onRefused?.Invoke(refusal.Why);
                return (true, refusal.Why);
            }
            return (true, lastOutcome);
        }

        if (TryGetUsableFallback(eyeLocal) is DynamicWorldThing fallback)
        {
            string? outcome = fallback.Run();
            RefreshPrompt();
            return (true, outcome);
        }

        return (false, null);
    }

    /// <summary>Registers a one-way gate with <see cref="OpensFrom"/> (used for Buried Prime towers and tests).</summary>
    internal void RegisterTowerGate(
        string id,
        double worldX,
        double worldY,
        double worldZ,
        float yawRadians,
        float width,
        float height,
        Vector3 localInsideNormal,
        PlannedUnderground.PlacedTower? tower = null,
        float shellDepth = DefaultTowerGateShellDepthMetres) =>
        RegisterSwingingDoor(id, DoorKind.TowerGate, worldX, worldY, worldZ, yawRadians, width, height, localInsideNormal, tower, shellDepth);

    /// <summary>Refreshes <see cref="Pointing"/> and <see cref="CurrentPrompt"/> without advancing a key press (e.g. for HUD display).</summary>
    internal void RefreshGaze(Vector3 eyeLocal, Vector3 forward)
    {
        EnsureSessionBound();
        Vector3 lookDir = forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : -Vector3.UnitZ;
        lastLookForward = lookDir;
        lastPlayerFeetLocal = eyeLocal - (Vector3.UnitY * PlayerEyeToFeetMetres);
        lastPlayerYaw = MathF.Atan2(lookDir.X, -lookDir.Z);
        if (!HasLivePlayerBody)
        {
            ForgetCachedTarget();
            return;
        }
        roster.Walk(playerActor, lastPlayerFeetLocal, lastPlayerYaw);
        hasLivePlayerPose = true;
        TryFlushRestoredUseBridge(forceMissing: false);
        Gaze gaze = new(eyeLocal, lookDir);
        pointing!.Look(in gaze);
        RefreshPrompt();
    }

    /// <summary>Moves selection round the open multi-use or carry radial.</summary>
    internal void MoveHoldList(int delta)
    {
        if (!IsUseMenuOpen) return;
        SyncCommandRing();
        if (commandRing is { IsOpen: true })
            commandRing.Go(delta);
        else
            useKey?.Move(delta);
        RefreshPrompt();
    }

    /// <summary>Steers the open multi-use or carry <see cref="CommandRing"/> from <see cref="RustyWorlds.Moving.StickControl"/>'s latched <c>ScreenStick</c> (#13264).</summary>
    internal bool PushScreenStick(Vector2 screenStick)
    {
        if (!IsUseMenuOpen) return false;
        SyncCommandRing();
        if (commandRing is not { IsOpen: true }) return false;
        int? before = commandRing.Pointed;
        commandRing.Push(screenStick);
        if (commandRing.Pointed == before) return false;
        RefreshPrompt();
        return true;
    }

    /// <summary>
    /// Forgets any cached <see cref="Pointing"/> target, offers, open use/carry radial, and <see cref="CurrentPrompt"/>
    /// whenever the player has no live body (such as during map travel or while away, #13416 R13416-1).
    /// </summary>
    internal void ClearTargetIfAway()
    {
        if (!HasLivePlayerBody)
            ForgetCachedTarget();
    }

    /// <summary>Immediately forgets any cached <see cref="Pointing"/> target, offers, open use/carry radial, and <see cref="CurrentPrompt"/> (#13416 R13416-1).</summary>
    internal void ForgetTarget() => ForgetCachedTarget();

    private void ForgetCachedTarget()
    {
        wasUseDown = false;
        carryUsePressed = false;
        carryHoldSeconds = 0f;
        lastUseSaid = string.Empty;
        ringThingId = null;
        unaimedFallback = null;
        CloseCarryRing();
        commandRing?.Close();
        useKey?.LetGo();
        useKey?.Close();
        pointing?.Forget();
        CurrentPrompt = null;
    }

    /// <summary>Cancels any pending hold on focus loss or menu handoff without firing a tap; preserves an already-open use radial per <see cref="UseKey.LetGo"/> (#13195, #13243).</summary>
    internal void LetGo()
    {
        if (!HasLivePlayerBody)
        {
            ForgetCachedTarget();
            return;
        }
        wasUseDown = false;
        carryUsePressed = false;
        carryHoldSeconds = 0f;
        if (useKey is null)
        {
            CurrentPrompt = null;
            return;
        }
        useKey.LetGo();
        commandRing?.Lose();
        RefreshPrompt();
    }

    /// <summary>Closes any open multi-offer hold-Use or carry radial (e.g. when Pause, Title, Town, Map, or Pack opens).</summary>
    internal void CloseUseList()
    {
        if (!HasLivePlayerBody)
        {
            ForgetCachedTarget();
            return;
        }
        wasUseDown = false;
        carryUsePressed = false;
        carryHoldSeconds = 0f;
        lastUseSaid = string.Empty;
        ringThingId = null;
        CloseCarryRing();
        commandRing?.Close();
        if (useKey is null)
        {
            CurrentPrompt = null;
            return;
        }
        useKey.LetGo();
        useKey.Close();
        RefreshPrompt();
    }

    /// <summary>Writes <c>worldsCommands</c> projection facts via <see cref="CommandsPage"/> for <c>worlds-commands.ts</c>, or null while no radial is open (#13195, #13243).</summary>
    internal uint WriteUseMenu(Rusty.Engine.UiValueBuilder values, Func<int, string>? numberLabel = null, string keys = "", bool types = true)
    {
        if (disposed)
            return commandsPage.Write(values, null);

        SyncCommandRing();
        if (commandRing is not { IsOpen: true })
            return commandsPage.Write(values, null);

        return commandsPage.Write(values, commandRing, lastUseSaid, keys, numberLabel: numberLabel, types: types);
    }

    /// <summary>Handles incoming <c>worlds.commands</c> product payload intents (pointer, numbered 1–8, arrows/Enter/Use, Escape/Back, inline number picker, rule-9 &amp; minded hold checks, #13195, #13243).</summary>
    internal bool HandleUseInput(ReadOnlySpan<ProductInputEvent> input, out string? outcome)
    {
        outcome = null;
        if (disposed)
            return false;

        bool anyHandled = false;
        for (int i = 0; i < input.Length; i++)
        {
            ProductInputEvent ev = input[i];
            if (ev.ValueKind != InputValueKind.ProductPayload || !CommandsPage.Intent.Matches(ev))
                continue;

            EnsureSessionBound();
            SyncCommandRing();
            actedInStep = false;
            lastOutcome = null;
            if (!commandsPage.Do(commandRing, arranging: null, ev, out Refusal? refused))
                continue;

            anyHandled = true;
            if (refused is not null)
            {
                lastUseSaid = refused.Why;
                outcome = refused.Why;
                onRefused?.Invoke(refused.Why);
            }
            else
            {
                lastUseSaid = string.Empty;
                outcome = lastOutcome;
            }

            SyncCommandRing();
            SyncSavedDoorStates();
            RefreshPrompt();
        }

        return anyHandled;
    }

    private void SyncCommandRing()
    {
        if (commandRing is null)
            return;

        if (carryRingOpen)
        {
            string? heldNow = carrying?.CarriedByPlayer;
            if (heldNow is null || !string.Equals(heldNow, carryRingObjectId, StringComparison.Ordinal))
            {
                CloseCarryRing();
                return;
            }
            if (!commandRing.IsOpen)
                carryRingOpen = false;
            return;
        }

        if (useKey?.Showing is string thingId && useKey.Shown.Count > 0)
        {
            if (!commandRing.IsOpen || !string.Equals(ringThingId, thingId, StringComparison.Ordinal))
            {
                Ring useRing = Radial.OfUses(TitleForThing(thingId), useKey, out int? defaultSlot, UseVerbPlaces, WouldRefuseUse, search: worldSearch);
                string openedThingId = thingId;
                ringThingId = openedThingId;
                lastUseSaid = string.Empty;
                commandRing.Open(useRing, held: false, defaultSlot: defaultSlot, onClose: () =>
                {
                    if (string.Equals(ringThingId, openedThingId, StringComparison.Ordinal))
                    {
                        ringThingId = null;
                        if (useKey is { } activeKey && string.Equals(activeKey.Showing, openedThingId, StringComparison.Ordinal))
                            activeKey.Close();
                    }
                });
            }
        }
        else if (commandRing.IsOpen)
        {
            ringThingId = null;
            commandRing.Close();
        }
    }

    private void OpenCarryCommandRing(string carriedId)
    {
        if (commandRing is null) return;
        RingLine?[] lines = new RingLine?[8];
        lines[CarryPutDownSlot] = new RingLine("Put down", new Asked(PutDownActionName));
        lines[CarryThrowSlot] = new RingLine("Throw", new Asked(ThrowActionName));
        lines[CarryReleaseSlot] = new RingLine("Let go", new Asked(ReleaseActionName));
        Ring carryRing = new(TitleForThing(carriedId), lines);
        ringThingId = null;
        useKey?.Close();
        carryRingObjectId = carriedId;
        carryRingOpen = true;
        lastUseSaid = string.Empty;
        commandRing.Open(carryRing, held: false, defaultSlot: CarryPutDownSlot, onClose: () =>
        {
            carryRingOpen = false;
            carryRingObjectId = null;
        });
    }

    private void CloseCarryRing()
    {
        bool wasOpen = carryRingOpen;
        carryRingOpen = false;
        carryRingObjectId = null;
        if (wasOpen && commandRing is { IsOpen: true })
            commandRing.Close();
    }

    private Refusal? WouldRefuseUse(string thingId, string verbName)
    {
        if (useKey is not null && string.Equals(useKey.Showing, thingId, StringComparison.Ordinal))
        {
            for (int i = 0; i < useKey.Shown.Count; i++)
            {
                Use line = useKey.Shown[i];
                if (string.Equals(line.Verb.Name, verbName, StringComparison.OrdinalIgnoreCase))
                    return line.WhyNot is { Length: > 0 } why ? new Refusal(RefusalKind.AgainstTheRules, why) : null;
            }
        }

        if (pointing?.At is Usable pointed && string.Equals(pointed.Id, thingId, StringComparison.Ordinal))
        {
            for (int i = 0; i < pointing.Offered.Count; i++)
            {
                Use line = pointing.Offered[i];
                if (string.Equals(line.Verb.Name, verbName, StringComparison.OrdinalIgnoreCase))
                    return line.WhyNot is { Length: > 0 } why ? new Refusal(RefusalKind.AgainstTheRules, why) : null;
            }
        }

        return null;
    }

    private string TitleForThing(string thingId)
    {
        if (containersById.TryGetValue(thingId, out TrackedContainer? container))
            return container.LooseLabel is { Length: > 0 } loose ? loose : ContainerDisplayName(container.Kind);
        if (doorsById.TryGetValue(thingId, out TrackedDoor? door))
            return door.Kind == DoorKind.TowerGate ? "Ancient tower gate" : "Door";
        if (dynamicHandlers.TryGetValue(thingId, out DynamicThingHandler? dyn))
            return !string.IsNullOrEmpty(dyn.Spec.Label) ? dyn.Spec.Label : "Interact";
        return "Actions";
    }

    /// <summary>Executes a specific thing + verb directly, returning any <see cref="Refusal"/> alongside a human-readable outcome.</summary>
    internal Refusal? TryUseThing(string thingId, string? verbName, out string outcome)
    {
        EnsureSessionBound();
        if (!ActiveThings.TryGet(thingId, out Usable usable))
        {
            outcome = $"unknown thing '{thingId}'";
            return new Refusal(RefusalKind.AgainstTheRules, outcome);
        }

        if (string.Equals(verbName, TakeVerb.Name, StringComparison.OrdinalIgnoreCase)
            && containersById.TryGetValue(thingId, out TrackedContainer? directContainer)
            && directContainer.Holds is not null)
        {
            if (directContainer.ShutReason is string shutReason)
            {
                outcome = shutReason;
                return new Refusal(RefusalKind.AgainstTheRules, shutReason);
            }

            bool ownedOrWhole = !Ownership.Of(thingId).IsNobody || directContainer.Holds.Whole is not null;
            if (!ownedOrWhole)
            {
                PartialTransferOutcome transfer = TakeWhatFits(directContainer, ContainerDisplayName(directContainer.Kind).ToLowerInvariant());
                SyncSavedDoorStates();
                RefreshPrompt();
                outcome = transfer.Summary;
                return null;
            }

            lastOutcome = null;
            Refusal? takeRefusal = directContainer.Holds.Whole is not null
                ? uses!.Begin(playerActor, thingId, contents.Take.Verb.Name)
                : uses!.Begin(playerActor, thingId, contents.Take.Verb.Name, Portion.Everything);
            SyncSavedDoorStates();
            RefreshPrompt();
            if (takeRefusal is not null)
            {
                outcome = takeRefusal.Why;
                return takeRefusal;
            }
            outcome = lastOutcome ?? $"take {thingId}";
            return null;
        }

        List<Use> available = [];
        uses!.Of(playerActor, in usable, available);
        if (available.Count == 0)
        {
            outcome = $"nothing to do with '{thingId}'";
            return new Refusal(RefusalKind.AgainstTheRules, outcome);
        }

        string verb = string.IsNullOrEmpty(verbName) ? available[0].Verb.Name : verbName;
        lastOutcome = null;
        Refusal? refusal = uses.Begin(playerActor, thingId, verb);
        SyncSavedDoorStates();
        RefreshPrompt();
        if (refusal is not null)
        {
            outcome = refusal.Why;
            return refusal;
        }
        outcome = lastOutcome ?? $"{verb} {thingId}";
        return null;
    }

    /// <summary>Executes a specific thing + verb directly (for debug commands and automated tests).</summary>
    internal string UseThing(string thingId, string? verbName = null)
    {
        EnsureSessionBound();
        bool exists = ActiveThings.TryGet(thingId, out Usable _);
        Refusal? refusal = TryUseThing(thingId, verbName, out string outcome);
        if (refusal is not null && (!exists || outcome.StartsWith("nothing to do with", StringComparison.Ordinal)))
            return $"refused: {outcome}";
        return outcome;
    }

    /// <summary>Builds <see cref="AppearanceFact"/>s for all active swinging door leaves, caches, chests, and ground drop bags.</summary>
    internal AppearanceFact[] AppearanceFacts()
    {
        if (disposed) return [];
        bool separate = inSeparateSpace();
        drawnBuffer.Clear();

        if (!separate)
        {
            foreach (TrackedDoor door in doorsById.Values)
            {
                float swingAngle = door.Openable.Far * (MathF.PI * 0.5f);
                float halfWidth = door.Width * 0.5f;
                Quaternion baseRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, door.YawRadians);
                Vector3 centreLocal = WorldToLocal(door.WorldX, door.WorldY - (door.Height * 0.5d), door.WorldZ);
                // Hinge stands at the left edge (-halfWidth, 0, 0) in the door's frame.
                Vector3 hingeLocal = centreLocal + Vector3.Transform(new Vector3(-halfWidth, 0f, 0f), baseRot);
                Quaternion leafRot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, door.YawRadians - swingAngle);
                if (door.Kind == DoorKind.TowerGate)
                {
                    // Tower gate leaves render and visibly swing open with the single open transition (R13108-7).
                    drawnBuffer.Add(new DrawnWorldThing(
                        DrawnWorldThingKind.TowerGateLeaf,
                        hingeLocal,
                        leafRot,
                        new Vector3(door.Width, door.Height, 1f)));
                }
                else
                {
                    DrawnWorldThingKind kind = door.Kind == DoorKind.PieceDoor
                        ? DrawnWorldThingKind.PieceDoorLeaf
                        : DrawnWorldThingKind.BlockDoorLeaf;
                    drawnBuffer.Add(new DrawnWorldThing(kind, hingeLocal, leafRot));
                }
            }
        }

        foreach (TrackedContainer container in containersById.Values)
        {
            if (container.Ephemeral != separate) continue;
            if (container.Kind == WorldContainerKind.TowerCache) continue; // Tower cache already renders KitPiece.TowerCache.
            if (CarryableCatalog.IsCarryable(container.Kind)
                && carrying is not null
                && carrying.TryGetPose(container.Id, out CarryPose pose, preferSeparate: separate))
            {
                DrawnWorldThingKind carryKind = DrawnKindForContainer(container);
                Vector3 localPos = container.Kind == WorldContainerKind.GroundBag
                    ? pose.Centre - Vector3.Transform(new Vector3(0f, WorldThingsPresenter.BagSize.Y * 0.5f, 0f), pose.Rotation)
                    : pose.Centre;
                drawnBuffer.Add(new DrawnWorldThing(carryKind, localPos, pose.Rotation));
                continue;
            }
            Vector3 local = WorldToLocal(container.WorldX, container.WorldY, container.WorldZ);
            Quaternion rot = Quaternion.CreateFromAxisAngle(Vector3.UnitY, container.YawRadians);
            drawnBuffer.Add(new DrawnWorldThing(DrawnKindForContainer(container), local, rot));
        }

        return presenter.BuildFacts(drawnBuffer);
    }

    private DrawnWorldThingKind DrawnKindForContainer(TrackedContainer container) => container.Kind switch
    {
        WorldContainerKind.GroundBag => DrawnWorldThingKind.GroundBag,
        WorldContainerKind.SupplyCrate => DrawnWorldThingKind.SupplyCrate,
        WorldContainerKind.CampSupplies => DrawnWorldThingKind.CampSupplies,
        WorldContainerKind.Keg => DrawnWorldThingKind.Keg,
        WorldContainerKind.HeavyCrate => DrawnWorldThingKind.HeavyCrate,
        WorldContainerKind.SmallParcel => DrawnWorldThingKind.SmallParcel,
        WorldContainerKind.MarketStall => DrawnWorldThingKind.MarketStall,
        WorldContainerKind.LooseGoods => DrawnWorldThingKind.LooseGoods,
        _ => TotalItemCount(container) > 0 ? DrawnWorldThingKind.CacheStocked : DrawnWorldThingKind.CacheEmpty,
    };

    private int CurrentUseBridgePendingCount =>
        pendingRestoredUseBridge?.Pending.Count ?? useBridge?.PendingCount ?? 0;

    private bool HasUnsavedUseBridge =>
        useBridgeDirty
        || (useBridge is { PendingCount: > 0 })
        || savedUseBridgePendingCount != CurrentUseBridgePendingCount;

    /// <summary>Saves current doors, caches, chests, ground bags, physical carry state, and pending <see cref="UseBridgeState"/> under <see cref="SaveManifest.WorldThings"/>, <see cref="SaveManifest.WorldCarrying"/>, and <see cref="SaveManifest.WorldUseBridge"/>.</summary>
    internal bool SaveNow()
    {
        SyncSavedDoorStates();
        SyncCarryableContainers();
        Spot? continuationSpot = IsSeparateNow ? ResolveContinuationOverworldSpot() : null;
        WorldThingsSnapshot snapshot = BuildSnapshot(continuationSpot);
        bool ok = slot.Save(snapshot);
        if (carrying is not null)
            ok &= carrying.SaveNow(continuationSpot);
        UseBridgeState bridgeSnapshot = !IsSeparateNow
            ? ReadUseBridge()
            : new UseBridgeState(useBridge?.Read().NextId ?? pendingRestoredUseBridge?.NextId ?? 0, []);
        ok &= useBridgeSlot.Save(bridgeSnapshot);
        if (ok)
        {
            dirty = false;
            useBridgeDirty = false;
            savedUseBridgePendingCount = bridgeSnapshot.Pending.Count;
        }
        return ok;
    }

    /// <summary>Saves only when world-thing, carry, or pending use-bridge state has changed since the last save.</summary>
    internal bool SaveIfUnsaved() =>
        (!dirty && !HasUnsavedUseBridge && (carrying is null || !carrying.Unsaved)) || SaveNow();

    /// <summary>Current persisted snapshot for inspection or testing.</summary>
    internal WorldThingsSnapshot BuildSnapshot() =>
        BuildSnapshot(IsSeparateNow ? ResolveContinuationOverworldSpot() : null);

    private WorldThingsSnapshot BuildSnapshot(Spot? continuationSpot)
    {
        SyncSavedDoorStates();
        List<SavedDoorState> doors = [.. savedDoorOpen.Select(kv => new SavedDoorState(kv.Key, kv.Value)).OrderBy(d => d.Id, StringComparer.Ordinal)];
        List<SavedContainerThing> containers = [];
        foreach (TrackedContainer entry in containersById.Values.OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            if (entry.IsExternalTradeShelf) continue;
            bool heldInSeparate = entry.Ephemeral && carrying?.IsHeldBy(entry.Id, playerActor) == true;
            if (entry.Ephemeral && !heldInSeparate) continue;
            List<SavedWorldItem> items = SnapshotItems(entry);
            if (entry.Kind == WorldContainerKind.GroundBag && items.Count == 0) continue;
            double wx = heldInSeparate && continuationSpot is Spot cont ? cont.Feet.X : entry.WorldX;
            double wy = heldInSeparate && continuationSpot is Spot contY ? contY.Feet.Y : entry.WorldY;
            double wz = heldInSeparate && continuationSpot is Spot contZ ? contZ.Feet.Z : entry.WorldZ;
            float yaw = heldInSeparate && continuationSpot is Spot contYaw ? contYaw.Yaw : entry.YawRadians;
            containers.Add(new SavedContainerThing(
                entry.Id,
                entry.Kind,
                wx,
                wy,
                wz,
                yaw,
                entry.Opened,
                items,
                heldInSeparate ? false : entry.PendingSettle,
                entry.OwnerGroup));
        }

        IReadOnlyList<string> persistedCarriedOff = taking is not null
            ? taking.Read().Keys
            : pendingRestoredCarriedOff is { Keys.Count: > 0 } restored ? [.. restored.Keys] : [];
        IReadOnlyList<string> persistedSeededTowns = seededTowns.Count > 0
            ? [.. seededTowns.OrderBy(k => k, StringComparer.Ordinal)]
            : [];

        return new WorldThingsSnapshot(nextBagSequence, doors, containers, persistedCarriedOff, persistedSeededTowns);
    }

    internal string Readout() => string.Create(CultureInfo.InvariantCulture,
        $"things={things.Count} doors={doorsById.Count} shut={barriers.Shut.Colliders.Length} containers={containersById.Count} bags={GroundBagCount} prompt={CurrentPrompt?.Label ?? "none"} saves={slot.Saves} restore={slot.RestoreOutcome}");

    internal string DescribeNear(float radiusMetres = 12f)
    {
        List<Usable> near = [];
        ActiveThings.Near(lastPlayerFeetLocal, radiusMetres, near);
        if (near.Count == 0) return "none nearby";
        List<string> parts = [];
        foreach (Usable u in near.OrderBy(x => Vector3.Distance(x.Placed.At, lastPlayerFeetLocal)))
        {
            float dist = Vector3.Distance(u.Placed.At, lastPlayerFeetLocal);
            string state = doorsById.TryGetValue(u.Id, out TrackedDoor? d)
                ? (d.Openable.Shut ? "shut" : d.Openable.Waits ? "waiting" : "open")
                : containersById.TryGetValue(u.Id, out TrackedContainer? c)
                    ? $"{TotalItemCount(c)} items"
                    : "usable";
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{u.Id}({dist:F1}m,{state})"));
        }

        return string.Join(", ", parts);
    }

    // --- IActorMaker<object, object> ---
    public void Make(ActorId who, Actor actor, ActorOrigin origin, object? kept, object? notes) =>
        actor.Add(new Body(PlayerBody));

    public object? Read(ActorId who, Actor actor, ActorOrigin origin) => null;

    // --- IRosterRules ---
    public Ground GroundAt(in Spot spot) => Ground.Ready;
    public Spot? Room(ActorId who, in Spot near, BodySize body) => near;
    public void CatchUp(ActorId who, Actor actor, in Lapse lapse) { }
    public Vector3 SceneOffset(string place) =>
        WanderingCarrying.DefaultIsSeparatePlace(place) ? Vector3.Zero : frame.ToLocal(Vector3.Zero);
    public bool Together(string place, string other) =>
        string.Equals(place, other, StringComparison.Ordinal)
        || (!WanderingCarrying.DefaultIsSeparatePlace(place) && !WanderingCarrying.DefaultIsSeparatePlace(other));
    public Spot Innermost(in Spot at) => at;
    public bool Within(string place, string around) => Together(place, around);

    // --- IUseRules ---
    public float Reach(ActorId who, Actor actor) => DefaultReachMetres;

    public void Arrange(in Asking asking, List<Use> offered)
    {
        for (int i = 0; i < offered.Count; i++)
        {
            Use use = offered[i];
            if (!use.Minded || !string.Equals(use.Verb.Name, contents.Take.Verb.Name, StringComparison.Ordinal))
                continue;

            float takes = use.Takes;
            float carries = use.Carries;
            // Reaching into an owned container/stall takes a beat so witnesses can call out on UsedHow.Began
            // before anything changes hands; unattended LooseGoods (asking.What is null) resolve immediately.
            if (asking.What is not null && takes <= 0f)
                takes = WanderingTaking.MindedTakeDurationSeconds;
            if (carries <= 0f
                && containersById.TryGetValue(asking.Of.Id, out TrackedContainer? container)
                && container.Kind == WorldContainerKind.Keg)
                carries = WanderingTaking.NoisyContainerTakeCarriesMetres;

            if (takes != use.Takes || carries != use.Carries)
                offered[i] = use with { Takes = takes, Carries = carries };
        }
    }

    public void Notice(in Asking asking, in Use use, List<ActorId> by) =>
        taking?.FindWitnesses(in asking, in use, by);

    public string? StopMinded(in Asking asking, in Use use, ReadOnlySpan<ActorId> noticed) =>
        taking is null
            ? null
            : TakingWitnesses.StopIfNoticed(
                discoveryPolicy,
                in use,
                noticed,
                WanderingTaking.PreventedRefusalMessage,
                contents.Take.Verb.Name);

    public void Told(in Used used)
    {
        if (taking is not null && (used.Minded || (used.How == UsedHow.Done && used.Hands is { Went.Count: > 0 })))
        {
            Spot where = ResolveActorWorldSpot(used.Who);
            long happening = noticing?.AllocateHappening() ?? localHappeningSeq++;
            activeToldHappening = happening;
            try
            {
                taking.Record(in used, in where, happening);
            }
            finally
            {
                activeToldHappening = -1L;
            }
        }

        onUsed?.Invoke(in used);

        if (used.How is UsedHow.Failed or UsedHow.BrokeOff)
        {
            useBridgeDirty = true;
            if (!string.IsNullOrEmpty(used.Why))
            {
                lastOutcome = used.Why;
                lastUseSaid = used.Why;
                onRefused?.Invoke(used.Why);
                onNotice?.Invoke(used.Why);
                return;
            }
        }

        if (used.How == UsedHow.Done && string.Equals(used.Verb.Name, WanderingTaking.GiveBackVerb.Name, StringComparison.OrdinalIgnoreCase))
        {
            noticing?.MarkUnsaved();
            holdings.SaveIfUnsaved();
            SaveNow();
            onInventoryMutated?.Invoke();
            lastOutcome = "Returned what was theirs.";
            lastUseSaid = string.Empty;
            onNotice?.Invoke(lastOutcome);
            return;
        }

        if (doorsById.TryGetValue(used.Thing, out TrackedDoor? door))
        {
            if (used.Verb == OpenVerb && door.Kind == DoorKind.TowerGate && !door.Openable.Shut)
            {
                savedDoorOpen[door.Id] = true;
                dirty = true;
                if (door.Tower is not null)
                    onTowerGateOpened?.Invoke(door.Tower);
                SaveNow();
                lastOutcome = TowerGates.GateOpenedMessage;
                onNotice?.Invoke(lastOutcome);
            }
            else if (used.Verb == ShutVerb && door.Openable.Waits)
            {
                door.WasWaiting = true;
                lastOutcome = DoorBlockedMessage;
                onNotice?.Invoke(lastOutcome);
            }
            else if (used.Verb == OpenVerb || used.Verb == ShutVerb)
            {
                dirty = true;
            }
            return;
        }

        if (used.How == UsedHow.Done && containersById.TryGetValue(used.Thing, out TrackedContainer? container))
        {
            if (string.Equals(used.Verb.Name, Carryable.LiftVerb.Name, StringComparison.OrdinalIgnoreCase))
            {
                string label = ContainerDisplayName(container.Kind).ToLowerInvariant();
                lastOutcome = $"Lifted the {label}.";
                onNotice?.Invoke(lastOutcome);
                return;
            }

            if (string.Equals(used.Verb.Name, InspectVerb.Name, StringComparison.OrdinalIgnoreCase))
            {
                InspectContainer(container);
                return;
            }

            if (string.Equals(used.Verb.Name, contents.Put.Verb.Name, StringComparison.OrdinalIgnoreCase))
            {
                container.Opened = true;
                if (CarryableCatalog.IsCarryable(container.Kind))
                    carrying?.RefreshSpec(container.Id);
                if (container.IsExternalTradeShelf)
                {
                    holdings.SaveIfUnsaved();
                    onExternalTradeShelfMutated?.Invoke();
                }
                else if (!container.Ephemeral || carrying?.IsHeldBy(container.Id, playerActor) == true)
                {
                    dirty = true;
                    holdings.SaveIfUnsaved();
                    SaveNow();
                }
                else
                {
                    holdings.SaveIfUnsaved();
                }
                noticing?.MarkUnsaved();
                onInventoryMutated?.Invoke();
                string putLabel = container.DisplayLabel ?? ContainerDisplayName(container.Kind).ToLowerInvariant();
                lastOutcome = !string.IsNullOrWhiteSpace(container.OwnerGroup)
                    ? $"Returned goods to the {putLabel}."
                    : $"Put goods in the {putLabel}.";
                onNotice?.Invoke(lastOutcome);
                return;
            }

            if (string.Equals(used.Verb.Name, contents.Take.Verb.Name, StringComparison.OrdinalIgnoreCase))
            {
                container.Opened = true;
                string label = container.LooseLabel ?? container.DisplayLabel ?? ContainerDisplayName(container.Kind).ToLowerInvariant();
                List<(CatalogItem Item, int Count)> taken = [];
                if (used.Hands is { Went.Count: > 0 } hand)
                {
                    Dictionary<int, (CatalogItem Item, int Count)> grouped = [];
                    foreach (Handed h in hand.Went)
                    {
                        CatalogItem item = ItemCatalog.Of(h.Item);
                        grouped[item.Code] = grouped.TryGetValue(item.Code, out (CatalogItem Item, int Count) prev)
                            ? (item, prev.Count + (int)h.Count)
                            : (item, (int)h.Count);
                    }
                    taken.AddRange(grouped.OrderBy(kv => kv.Key).Select(kv => kv.Value));
                }

                int remaining = TotalItemCount(container);
                bool wasHeldByPlayer = carrying?.IsHeldBy(container.Id, playerActor) == true;
                if (remaining == 0 && container.Kind is WorldContainerKind.GroundBag or WorldContainerKind.LooseGoods)
                    RemoveContainerThing(container, markDirty: !container.Ephemeral || wasHeldByPlayer);
                else if (CarryableCatalog.IsCarryable(container.Kind))
                    carrying?.RefreshSpec(container.Id);

                if (container.IsExternalTradeShelf)
                {
                    holdings.SaveIfUnsaved();
                    onExternalTradeShelfMutated?.Invoke();
                }
                else if (!container.Ephemeral || wasHeldByPlayer)
                {
                    dirty = true;
                    holdings.SaveIfUnsaved();
                    SaveNow();
                }
                else
                {
                    holdings.SaveIfUnsaved();
                }
                onInventoryMutated?.Invoke();

                string msg = taken.Count == 0
                    ? used.Hands?.WhyStayed ?? $"The {label} is empty."
                    : used.Hands is { Stayed: > 0 } stayed
                        ? $"Took {DescribeCounts(taken)} from the {label} ({stayed.Stayed} stayed: {stayed.WhyStayed})."
                        : remaining > 0
                            ? $"Took {DescribeCounts(taken)} from the {label} ({remaining} item(s) remain)."
                            : $"Took {DescribeCounts(taken)} from the {label}.";
                lastOutcome = msg;
                onNotice?.Invoke(msg);
            }
        }
    }

    public void Warn(string what) => warnings.Add(what);

    // --- IContentRules ---
    public Container Make(EntityId entity, string id) =>
        transferringContainers.TryGetValue(id, out Container? reused) ? reused : new Container(entity);
    public string Write(Container container) => string.Empty;
    public void Read(Container container, string state) { }
    public void Gone(IReadOnlyList<EntityId> removed) { }
    public string Call(in Lot lot)
    {
        if (lot.Unique is EntityId uid && holdings.Histories.NameOf(uid) is string uName) return uName;
        if (lot.Stack is InventoryStackId sid && holdings.Histories.NameOf(new StackPlace(lot.In, sid)) is string sName) return sName;
        return ItemCatalog.Of(lot.Item).Name;
    }
    public string More(in Lot lot) => string.Empty;
    public int Compare(in Lot left, in Lot right) => ItemCatalog.Of(left.Item).Code.CompareTo(ItemCatalog.Of(right.Item).Code);
    public string KindOf(in Lot lot) => ItemCatalog.Of(lot.Item).Use.ToString();
    public string Why(in Asking asking, ContainerStop stop, bool taking) => stop switch
    {
        ContainerStop.Limit => taking ? "The pack is too heavy." : "It doesn't hold any more.",
        ContainerStop.Slots => taking ? "The pack is full." : "There is no room for it.",
        ContainerStop.NotTaken => taking ? "You can't carry that." : "That doesn't go in there.",
        ContainerStop.Kept => "It has to stay where it is.",
        ContainerStop.NotThere => "Nobody is there to deal with.",
        ContainerStop.Equipped => "It is in use.",
        _ => "There is nothing left of it.",
    };

    // --- Private helpers ---

    private void EnsureSessionBound()
    {
        bool separateNow = IsSeparateNow;
        string targetPlace = separateNow ? ActiveSeparatePlaceName() : PlaceName;
        if (!string.Equals(currentPlayerPlace, targetPlace, StringComparison.Ordinal))
        {
            currentPlayerPlace = targetPlace;
            Vector3 playerSpotFeet = separateNow ? lastPlayerFeetLocal : frame.ToWorld(lastPlayerFeetLocal);
            roster.Send(playerActor, Whereabouts.At(new Spot(targetPlace, playerSpotFeet, lastPlayerYaw)));
            roster.Step(0d);
            if (roster.TryGet(playerActor, out Actor? standing) && standing is not null)
                AttachLocalPlayerPack(standing);
        }

        SyncBoundActors();

        Barriers live = barriers.Current;
        RustyWorlds.Handling.Things active = ActiveThings;
        if (doorways is null)
        {
            walkingBarriers = barriers.Walking;
            doorways = new Doorways(barriers.Closed, things, people, walkingBarriers, PlaceName);
        }
        EnsureCarrying();
        if (separateNow)
        {
            carrying!.BindSeparate(live, separateThings);
            if (!string.Equals(targetPlace, SeparatePlaceName, StringComparison.Ordinal))
                RelocateSeparatePlace(targetPlace);
        }
        if (!ReferenceEquals(live, boundBarriers) || !ReferenceEquals(active, boundThings))
            RebindSession(live, active);
    }

    private void RelocateSeparatePlace(string targetPlace)
    {
        carrying?.RebindSeparatePlace(targetPlace);
        foreach (TrackedContainer entry in containersById.Values)
        {
            if (!entry.Ephemeral || string.Equals(entry.Place, targetPlace, StringComparison.Ordinal))
                continue;
            entry.Place = targetPlace;
            Spot updatedSpot = new(targetPlace, new Vector3((float)entry.WorldX, (float)entry.WorldY, (float)entry.WorldZ), entry.YawRadians);
            separateThings.Move(entry.Id, in updatedSpot);
            if (entry.Holds is not null)
                holdings.Provenance.MoveContainer(entry.Id, updatedSpot);
        }
    }

    private WanderingCarrying EnsureCarrying()
    {
        if (carrying is not null) return carrying;
        Barriers walkBarriers = walkingBarriers ?? barriers.Walking;
        carrying = new WanderingCarrying(
            engine.Dynamics,
            walkBarriers,
            frame,
            inSeparateSpace,
            ResolveCarrySpec,
            playerActor,
            overworldThings: things,
            actorRoster: externalActorRoster,
            actorHarm: externalActorHarm,
            groundCheck: ResolveCarryGround,
            saveSlot: carrySlot);
        if (boundHeldHands is not null && boundHeldSpecOf is not null)
            carrying.BindHeldHands(boundHeldHands, boundHeldSpecOf, boundPlayerDoingOf, boundHandBusy);
        if (locations is not null)
            carrying.BindLocations(locations, LocationsPlayerActor);
        carrying.OnImpactRecorded += impact => onCarryImpact?.Invoke(impact);
        carrying.OnCarriedMoved += HandleCarriedMoved;
        carrying.OnLostCarryNotice += (who, _, _, message) =>
        {
            if (who == playerActor && !string.IsNullOrEmpty(message))
            {
                lastOutcome = message;
                onNotice?.Invoke(message);
                CloseCarryRing();
                RefreshPrompt();
            }
        };
        carrying.OnObjectStateChanged += (id, from, to, pose) =>
        {
            if (from == CarryPhase.Held && to != CarryPhase.Held && taking is not null)
            {
                int beforeCount = taking.Read().Keys.Count;
                taking.ResetCarriedOff(id);
                if (taking.Read().Keys.Count != beforeCount)
                    dirty = true;
            }
            if (containersById.TryGetValue(id, out TrackedContainer? entry))
            {
                SyncSingleCarryable(entry, pose);
                if (entry.Ephemeral && (from == CarryPhase.Held || to == CarryPhase.Held))
                    dirty = true;
            }
        };
        return carrying;
    }

    private void RebindSession(Barriers live, RustyWorlds.Handling.Things active)
    {
        ringThingId = null;
        CloseCarryRing();
        commandRing?.Close();
        UseBridgeState? carriedBridge = ReferenceEquals(active, boundThings) && useBridge is not null
            ? useBridge.Read()
            : null;
        boundBarriers = live;
        boundThings = active;
        bool isSeparate = ReferenceEquals(active, separateThings);
        Contents activeContents = isSeparate ? separateContents : contents;
        Ownership activeOwnership = isSeparate ? separateOwnership : worldOwnership;
        taking = CreateTakingWitnesses(live, activeOwnership);
        uses = new Uses(ledger, roster, live, this, active)
        {
            Ownership = activeOwnership,
            Play = boundPlayTime,
            ColliderOf = ResolveActorCollider,
            ThingColliderOf = ResolveThingCollider,
        };
        useBridge = new UseBridge(uses);
        if (carriedBridge is { Pending.Count: > 0 } || carriedBridge is { NextId: > 0 })
        {
            useBridge.Restore(carriedBridge);
            if (useBridge.PendingCount != carriedBridge.Pending.Count)
            {
                useBridgeDirty = true;
                onUseBridgeSettled?.Invoke();
            }
        }
        pointing = new Pointing(uses, playerActor, new PointingTuning { Far = DefaultReachMetres });
        worldSearch = new Search(uses, activeContents, playerActor, DispatchAsked);
        useKey = new UseKey(uses, pointing, playerActor, DispatchAsked)
        {
            Search = worldSearch,
            WouldRefuse = WouldRefuseUse,
        };
        WalkGround worldGround = new(live);
        worldSight = new Sight(new ThingsSightRules(this), worldGround);
        RebuildRosterThings();
        worldActions = new RustyWorlds.Playing.Actions(worldSight, static _ => { }, static () => { });
        worldUseActions = new UseActions(worldActions, worldSight, uses, useKey, playerActor, worldSearch);
        Carrying activeCarrying = isSeparate ? carrying!.BindSeparate(live, separateThings) : carrying!.Overworld;
        worldCarryActions = new CarryActions(
            worldActions,
            activeCarrying,
            playerActor,
            ResolvePlayerCarryHand,
            placeName: PutDownActionName,
            releaseName: ReleaseActionName,
            throwName: ThrowActionName,
            tell: why =>
            {
                lastOutcome = why;
                lastUseSaid = why;
                onRefused?.Invoke(why);
                onNotice?.Invoke(why);
            },
            includeRelease: true,
            includeThrow: true,
            placeRadial: new RadialPlace("Carry", Words: "Put down") { When = _ => carrying?.IsPlayerCarrying == true },
            releaseRadial: new RadialPlace("Carry", Words: "Let go") { When = _ => carrying?.IsPlayerCarrying == true },
            throwRadial: new RadialPlace("Carry", Words: "Throw") { When = _ => carrying?.IsPlayerCarrying == true });
        commandRing = new CommandRing(
            new Ring("Actions", (RingLine?)null),
            asked => _ = DispatchAsked(asked),
            WouldRefuseAsked)
        {
            OnPoint = tag =>
            {
                if (useKey is { Showing: not null } key && tag is >= 0 and int idx && idx < key.Shown.Count && idx != key.Chosen)
                    key.Move(idx - key.Chosen);
            },
        };
        thingsOverlay = new ThingsOverlay(uses, () => playerActor, reach: 12f);
    }

    private void NotifyWaitingDoors()
    {
        foreach (TrackedDoor door in doorsById.Values)
        {
            bool waiting = door.Openable.Waits;
            if (waiting && !door.WasWaiting)
            {
                lastOutcome = DoorBlockedMessage;
                onNotice?.Invoke(DoorBlockedMessage);
            }
            door.WasWaiting = waiting;
        }
    }

    private Refusal? WouldRefuseAsked(Asked asked)
    {
        if (worldActions is not null
            && (string.Equals(asked.Do, PutDownActionName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(asked.Do, ReleaseActionName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(asked.Do, ThrowActionName, StringComparison.OrdinalIgnoreCase)))
        {
            return worldActions.WouldRefuse(asked);
        }
        return null;
    }

    private Refusal? DispatchAsked(Asked asked)
    {
        actedInStep = true;
        if (worldActions is not null
            && (string.Equals(asked.Do, PutDownActionName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(asked.Do, ReleaseActionName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(asked.Do, ThrowActionName, StringComparison.OrdinalIgnoreCase)))
        {
            lastOutcome = null;
            Refusal? carryRefusal = worldActions.Ask(asked);
            if (carryRefusal is not null)
            {
                lastOutcome = carryRefusal.Why;
                lastUseSaid = carryRefusal.Why;
                onRefused?.Invoke(carryRefusal.Why);
                onNotice?.Invoke(carryRefusal.Why);
                RefreshPrompt();
                return carryRefusal;
            }
            if (!string.IsNullOrEmpty(lastUseSaid))
            {
                RefreshPrompt();
                return new Refusal(RefusalKind.AgainstTheRules, lastUseSaid);
            }
            string successMsg = string.Equals(asked.Do, PutDownActionName, StringComparison.OrdinalIgnoreCase)
                ? "Set it down."
                : string.Equals(asked.Do, ReleaseActionName, StringComparison.OrdinalIgnoreCase)
                    ? "Let go."
                    : "Threw it.";
            CloseCarryRing();
            SyncCarryableContainers();
            lastOutcome = successMsg;
            lastUseSaid = string.Empty;
            onNotice?.Invoke(successMsg);
            RefreshPrompt();
            return null;
        }

        // Container portion actions (such as Radial `Take ›` / `Number…` via `Search.TakeFrom`) omit Id and
        // route through `UseActions` so `Search.Find` resolves the exact pointed pile and count (#13243).
        if (string.IsNullOrEmpty(asked.Id) && worldActions is not null)
        {
            Refusal? actionRefusal = worldActions.Ask(asked);
            if (actionRefusal is not null) onRefused?.Invoke(actionRefusal.Why);
            return actionRefusal;
        }

        string targetId = !string.IsNullOrEmpty(asked.Id) ? asked.Id : (asked.To ?? string.Empty);
        if (string.IsNullOrEmpty(targetId))
            return new Refusal(RefusalKind.AgainstTheRules, "Nothing to use.");

        // Rule 2 (docs/things.md): prefer exact Named from Pointing so stale prompts refuse cleanly if state changed.
        Refusal? refusal = null;
        if (pointing!.At is Usable pointed && string.Equals(pointed.Id, targetId, StringComparison.Ordinal))
        {
            for (int i = 0; i < pointing.Offered.Count; i++)
            {
                if (string.Equals(pointing.Offered[i].Verb.Name, asked.Do, StringComparison.OrdinalIgnoreCase))
                {
                    Named named = pointing.Named(i);
                    refusal = uses!.Begin(playerActor, in named);
                    if (refusal is not null) onRefused?.Invoke(refusal.Why);
                    return refusal;
                }
            }
        }

        refusal = uses!.Begin(playerActor, targetId, asked.Do);
        if (refusal is not null) onRefused?.Invoke(refusal.Why);
        return refusal;
    }

    private void RefreshPrompt()
    {
        if (!HasLivePlayerBody)
        {
            ForgetCachedTarget();
            return;
        }
        if (useKey is null || pointing is null)
        {
            CurrentPrompt = null;
            return;
        }
        if (carryRingOpen && commandRing is { IsOpen: true } && carryRingObjectId is string activeCarryId)
        {
            IReadOnlyList<ShownLine?> radial = commandRing.Shown();
            List<ThingsPromptChoice> choices = [];
            int chosenIdx = 0;
            for (int i = 0; i < radial.Count; i++)
            {
                if (radial[i] is not ShownLine line) continue;
                if (commandRing.Pointed == i) chosenIdx = choices.Count;
                string verb = line.Asks is Asked asks ? asks.Do : PutDownActionName;
                choices.Add(new ThingsPromptChoice(verb, line.Words, line.WhyNot));
            }
            if (choices.Count > 0)
            {
                ThingsPromptChoice chosen = choices[Math.Clamp(chosenIdx, 0, choices.Count - 1)];
                CurrentPrompt = new ThingsPromptSnapshot(
                    ThingId: activeCarryId,
                    Action: chosen.VerbId,
                    Label: chosen.Label,
                    Detail: "1–8 / Arrows / D-pad: choose · Enter / E / A: act",
                    Refusal: chosen.Refusal,
                    ShowingList: true,
                    Choices: choices,
                    ChosenIndex: chosenIdx);
                return;
            }
        }

        if (carrying?.CarriedByPlayer is string heldThingId)
        {
            CarryHand hand = ResolvePlayerCarryHand();
            string? putWhy = carrying.WouldRefuseAct(in hand, CarryAction.PutDown, heldThingId);
            string label = TitleForThing(heldThingId).ToLowerInvariant();
            CurrentPrompt = new ThingsPromptSnapshot(
                ThingId: heldThingId,
                Action: PutDownActionName,
                Label: $"Put down {label}",
                Detail: putWhy ?? "Hold E: Let go / Throw · Right-click: Throw",
                Refusal: putWhy,
                ShowingList: false,
                Choices: [],
                ChosenIndex: 0);
            return;
        }

        if (useKey.Showing is string listThingId && useKey.Shown.Count > 0)
        {
            if (commandRing is { IsOpen: true })
            {
                IReadOnlyList<ShownLine?> radial = commandRing.Shown();
                List<ThingsPromptChoice> choices = [];
                int chosenIdx = 0;
                for (int i = 0; i < radial.Count; i++)
                {
                    if (radial[i] is not ShownLine line) continue;
                    if (commandRing.Pointed == i) chosenIdx = choices.Count;
                    string verb = line.Asks is Asked asks ? asks.Do : (line.Opens ? "open-ring" : "use");
                    choices.Add(new ThingsPromptChoice(verb, line.Words, line.WhyNot));
                }

                if (choices.Count > 0)
                {
                    ThingsPromptChoice chosen = choices[Math.Clamp(chosenIdx, 0, choices.Count - 1)];
                    CurrentPrompt = new ThingsPromptSnapshot(
                        ThingId: listThingId,
                        Action: ActionFor(listThingId, chosen.VerbId),
                        Label: chosen.Label,
                        Detail: "1–8 / Arrows / D-pad: choose · Enter / E / A: act",
                        Refusal: chosen.Refusal,
                        ShowingList: true,
                        Choices: choices,
                        ChosenIndex: chosenIdx);
                    return;
                }
            }

            List<ThingsPromptChoice> fallbackChoices = new(useKey.Shown.Count);
            for (int i = 0; i < useKey.Shown.Count; i++)
            {
                Use u = useKey.Shown[i];
                fallbackChoices.Add(new ThingsPromptChoice(u.Verb.Name, u.Words, u.WhyNot));
            }

            Use fallbackChosen = useKey.Shown[Math.Clamp(useKey.Chosen, 0, useKey.Shown.Count - 1)];
            CurrentPrompt = new ThingsPromptSnapshot(
                ThingId: listThingId,
                Action: ActionFor(listThingId, fallbackChosen.Verb.Name),
                Label: fallbackChosen.Words,
                Detail: "Wheel / Arrows / D-pad: choose · Press E to act",
                Refusal: fallbackChosen.WhyNot,
                ShowingList: true,
                Choices: fallbackChoices,
                ChosenIndex: useKey.Chosen);
            return;
        }

        if (pointing.At is Usable target && pointing.Offered.Count > 0)
        {
            Use primary = pointing.Offered[0];
            string detail = BuildPromptDetail(target.Id, primary, pointing.Offered.Count);
            CurrentPrompt = new ThingsPromptSnapshot(
                ThingId: target.Id,
                Action: ActionFor(target.Id, primary.Verb.Name),
                Label: primary.Words,
                Detail: detail,
                Refusal: primary.WhyNot,
                ShowingList: false,
                Choices: [],
                ChosenIndex: 0);
            return;
        }

        Vector3 eyeLocal = lastPlayerFeetLocal + (Vector3.UnitY * PlayerEyeToFeetMetres);
        if (TryGetUsableFallback(eyeLocal) is DynamicWorldThing fallback)
        {
            CurrentPrompt = new ThingsPromptSnapshot(
                ThingId: fallback.Id,
                Action: fallback.Action,
                Label: fallback.Label,
                Detail: fallback.Detail,
                Refusal: fallback.Refusal,
                ShowingList: false,
                Choices: [],
                ChosenIndex: 0);
            return;
        }

        CurrentPrompt = null;
    }

    private DynamicWorldThing? TryGetUsableFallback(Vector3 eyeLocal)
    {
        if (unaimedFallback is not DynamicWorldThing fallback)
            return null;
        if (fallback.SkipBarrierCheck)
            return fallback;
        float reach = MathF.Max(0.5f, fallback.ReachMetres);
        if (Vector3.DistanceSquared(eyeLocal, fallback.LocalPosition) > reach * reach)
            return null;
        if (barriers.Stops(Reaching.Hand, eyeLocal, fallback.LocalPosition, default, fallback.Collider))
            return null;
        return fallback;
    }

    private string ActionFor(string thingId, string verbName)
    {
        if (dynamicHandlers.TryGetValue(thingId, out DynamicThingHandler? dyn))
            return dyn.Spec.Action;
        if (doorsById.ContainsKey(thingId))
            return "door";
        if (containersById.TryGetValue(thingId, out TrackedContainer? container))
            return container.Kind == WorldContainerKind.GroundBag ? "bag" : "cache";
        return verbName;
    }

    private string BuildPromptDetail(string thingId, Use primary, int offerCount)
    {
        if (!string.IsNullOrEmpty(primary.WhyNot))
            return primary.WhyNot;
        if (doorsById.TryGetValue(thingId, out TrackedDoor? door) && door.Openable.Waits)
            return DoorBlockedMessage;
        if (dynamicHandlers.TryGetValue(thingId, out DynamicThingHandler? dyn) && !string.IsNullOrEmpty(dyn.Spec.Detail))
            return dyn.Spec.Detail;
        if (offerCount > 1 || (worldSearch is not null && worldSearch.HasTakeOptions(thingId)))
            return "Hold for more";
        return string.Empty;
    }

    private void RegisterSwingingDoor(
        string id,
        DoorKind kind,
        double worldX,
        double worldY,
        double worldZ,
        float yawRadians,
        float width,
        float height,
        Vector3? oneWayInsideNormal,
        PlannedUnderground.PlacedTower? tower,
        float shellDepth = 0f)
    {
        bool beginsOpen = savedDoorOpen.TryGetValue(id, out bool saved) && saved;
        EnsureSessionBound();
        // Tower gates wrap the solid masonry shell with slight face protrusion so straight picks target the gate face
        // before hitting the shell stone (R13108-7).
        float halfThickness = kind == DoorKind.TowerGate
            ? MathF.Max(DoorwayCollisionHalfThickness, (MathF.Max(DefaultTowerGateShellDepthMetres, shellDepth) * 0.5f) + TowerGateFaceProtrusionMetres)
            : DoorwayCollisionHalfThickness;
        Vector3 half = new(width * 0.5f, height * 0.5f, halfThickness);
        Shape closedShape = new(new Extent(-half, half)) { Reach = kind == DoorKind.TowerGate ? TowerGateReachMetres : DefaultReachMetres };
        Shape openShape = closedShape.Swung(new Vector3(-width * 0.5f, 0f, 0f), right: true);

        Openable openable = kind == DoorKind.TowerGate
            ? new Openable(doorways!, OpenGateUse, shut: null) { Takes = DoorSwingSeconds, Begins = beginsOpen, WhenOpen = openShape, Blocked = DoorBlockedMessage }
            : new Openable(doorways!, OpenDoorUse, ShutDoorUse) { Takes = DoorSwingSeconds, Begins = beginsOpen, WhenOpen = openShape, Blocked = DoorBlockedMessage };

        Spot spot = new(PlaceName, new Vector3((float)worldX, (float)worldY, (float)worldZ), yawRadians);
        things.Add(id, in spot, closedShape, actor =>
        {
            actor.Give(openable).Give(new ClosesWay(doorways!));
            if (oneWayInsideNormal is Vector3 side)
                actor.Give(new OpensFrom(side, TowerGates.OutsideGateRefusal));
        });

        TrackedDoor tracked = new(id, kind, worldX, worldY, worldZ, yawRadians, width, height, openable, tower);
        doorsById[id] = tracked;
        savedDoorOpen[id] = beginsOpen;
    }

    private TrackedContainer CreateContainerThing(
        string id,
        WorldContainerKind kind,
        double worldX,
        double worldY,
        double worldZ,
        float yawRadians,
        bool opened,
        IReadOnlyList<SavedWorldItem> initialItems,
        bool ephemeral = false,
        bool pendingSettle = false,
        string? ownerGroup = null,
        string? looseLabel = null)
    {
        Contents activeContents = ephemeral ? separateContents : contents;
        Ownership activeOwnership = ephemeral ? separateOwnership : worldOwnership;
        string displayName = ContainerDisplayName(kind);
        bool isCarryable = CarryableCatalog.TryGetProfile(kind, out CarryableProfile profile);
        bool isLooseGood = kind == WorldContainerKind.LooseGoods;
        bool hasHolds = !isCarryable || profile.CanHoldItems;
        string place = ephemeral ? ActiveSeparatePlaceName() : PlaceName;
        string? effectiveLooseLabel = isLooseGood
            ? (!string.IsNullOrWhiteSpace(looseLabel)
                ? looseLabel.Trim()
                : initialItems.Count > 0 && ItemCatalog.TryFind(initialItems[0].ItemCode, out CatalogItem firstItem)
                    ? firstItem.Name.ToLowerInvariant()
                    : "goods")
            : null;

        TrackedContainer tracked = new(id, kind, worldX, worldY, worldZ, yawRadians, opened, ephemeral, place, ownerGroup)
        {
            PendingSettle = pendingSettle,
            LooseLabel = effectiveLooseLabel,
        };
        HoldsThings? holds = null;
        if (hasHolds)
        {
            bool takesIn = kind is WorldContainerKind.PlacedContainer or WorldContainerKind.MarketStall
                || (isCarryable && profile.TakesIn);
            holds = isLooseGood
                ? new HoldsThings(activeContents)
                {
                    Whole = new Use(activeContents.Take.Verb, $"Take the {effectiveLooseLabel}"),
                    TakesIn = false,
                    GoesWhenEmpty = false,
                    KnownAtOnce = true,
                    WhyShut = _ => tracked.ShutReason,
                    OpenTo = _ => tracked.ShutReason is null,
                }
                : new HoldsThings(activeContents)
                {
                    Look = new Use(InspectVerb, $"Look inside {displayName.ToLowerInvariant()}"),
                    LookEmpty = new Use(InspectVerb, $"{displayName} (empty)"),
                    TakesIn = takesIn,
                    GoesWhenEmpty = false,
                    KnownAtOnce = true,
                    WhyShut = _ => tracked.ShutReason,
                    OpenTo = _ => tracked.ShutReason is null,
                };
            tracked.Holds = holds;
        }
        containersById[id] = tracked;
        IndexContainerSquare(tracked);

        Vector3 size = isCarryable
            ? profile.Size
            : kind switch
            {
                WorldContainerKind.MarketStall => WorldThingsPresenter.MarketStallSize,
                WorldContainerKind.LooseGoods => WorldThingsPresenter.LooseGoodsSize,
                _ => WorldThingsPresenter.CacheSize,
            };
        Shape shape = new(new Extent(new(-size.X * 0.5f, 0f, -size.Z * 0.5f), new(size.X * 0.5f, size.Y, size.Z * 0.5f)))
        {
            Reach = ContainerReachMetres,
        };
        Spot spot = new(place, new Vector3((float)worldX, (float)worldY, (float)worldZ), yawRadians);
        Carrying? targetCarrying = null;
        if (isCarryable)
        {
            WanderingCarrying owner = EnsureCarrying();
            targetCarrying = ephemeral ? owner.BindSeparate(barriers.Current, separateThings) : owner.Overworld;
        }
        Owner? resolvedOwner = !string.IsNullOrWhiteSpace(ownerGroup) ? Owner.Of(ownerGroup) : null;

        (ephemeral ? separateThings : things).Add(id, in spot, shape, actor =>
        {
            if (isCarryable)
                actor.Give(new Loose(TooHeavy: profile.BaseMassKg > CarryableCatalog.MaxLiftMassKg));
            else if (isLooseGood)
                actor.Give(new Loose());
            if (isCarryable && profile.CarryablePrimary && targetCarrying is not null)
                actor.Give(new Carryable(targetCarrying, ResolveCarryHand));
            if (holds is not null)
                actor.Give(holds);
            if (isCarryable && !profile.CarryablePrimary && targetCarrying is not null)
                actor.Give(new Carryable(targetCarrying, ResolveCarryHand));
            if (resolvedOwner is Owner owned)
                actor.Give(new Belongs(activeOwnership, owned));
        });

        tracked.ContainerReady = true;
        if (holds is not null)
        {
            tracked.BoundContainer = holds.Container;
            List<InventoryStack> stacks = [];
            for (int i = 0; i < initialItems.Count; i++)
            {
                SavedWorldItem item = initialItems[i];
                if (item.Count <= 0 || !ItemCatalog.TryFind(item.ItemCode, out CatalogItem catalogItem)) continue;
                stacks.Add(new InventoryStack(InventoryStackId.Parse($"stack.{i + 1}"), catalogItem.DefinitionId, (ulong)item.Count));
            }

            Spot provenanceSpot = new(place, new Vector3((float)worldX, (float)worldY, (float)worldZ), yawRadians);
            holdings.Provenance.RegisterContainer(
                id,
                holds.Container,
                (effectiveLooseLabel ?? displayName.ToLowerInvariant()),
                provenanceSpot,
                FollowedBindingLocation.WorldContainer,
                takesIn: kind is WorldContainerKind.PlacedContainer or WorldContainerKind.MarketStall
                    || (isCarryable && profile.TakesIn),
                isList: true,
                owner: resolvedOwner);
            holdings.Provenance.RestoreContainerWithFollowedNames(id, holds.Container, stacks);

            if (opened)
                activeContents.Change(id, static (_, _) => { });
        }

        if (isCarryable)
            carrying?.RefreshSpec(id);

        return tracked;
    }

    private void AddItemToContainer(TrackedContainer target, CatalogItem item, int count)
    {
        if (target.Holds is null) return;
        using ContainerEdit edit = holdings.Containers.Edit();
        edit.Add(target.Container, item.DefinitionId, (ulong)count, WhenFull.MoveWhatFits);
        edit.Publish();
        if (CarryableCatalog.IsCarryable(target.Kind))
            carrying?.RefreshSpec(target.Id);
    }

    private PartialTransferOutcome TakeWhatFits(TrackedContainer source, string label)
    {
        if (source.Holds is null)
            return new PartialTransferOutcome(source.Id, 0, 0, $"The {label} cannot be opened.");
        EnsureTowerCachePopulated(source);
        source.Opened = true;

        InventoryView sourceView = holdings.Store.View(source.Container.Owner);
        List<InventoryStack> snapshot = [.. sourceView.Stacks];
        List<UniqueInventoryItem> uniqueSnapshot = [.. sourceView.UniqueItems];
        if (snapshot.Count == 0 && uniqueSnapshot.Count == 0)
        {
            string emptyMsg = $"The {label} is empty.";
            lastOutcome = emptyMsg;
            onNotice?.Invoke(emptyMsg);
            return new PartialTransferOutcome(source.Id, 0, 0, emptyMsg);
        }

        List<(CatalogItem Item, int Count)> taken = [];
        int totalTaken = 0;
        int totalRemaining = 0;
        using (ContainerEdit edit = holdings.Containers.Edit(new Cause(Became.Taken, holdings.Provenance.PlayerActor)))
        {
            Container destPack = holdings.PackFor(holdings.ReservedHotbarSlots?.Invoke());
            foreach (InventoryStack stack in snapshot)
            {
                CatalogItem item = ItemCatalog.Of(stack.Definition);
                int available = (int)stack.Quantity;
                ContainerMove moved = edit.MoveStack(source.Container, destPack, stack.Id, stack.Quantity, WhenFull.MoveWhatFits);
                if (moved.Moved > 0)
                {
                    taken.Add((item, (int)moved.Moved));
                    totalTaken += (int)moved.Moved;
                }

                int left = available - (int)moved.Moved;
                if (left > 0) totalRemaining += left;
            }

            foreach (UniqueInventoryItem u in uniqueSnapshot)
            {
                CatalogItem item = ItemCatalog.Of(u.Definition);
                ContainerMove moved = edit.MoveUnique(source.Container, destPack, u.Entity, WhenFull.MoveWhatFits);
                if (moved.Moved > 0)
                {
                    taken.Add((item, 1));
                    totalTaken++;
                }
                else
                {
                    totalRemaining++;
                }
            }

            edit.Publish();
        }

        bool wasHeldByPlayer = carrying?.IsHeldBy(source.Id, playerActor) == true;
        if (totalRemaining == 0 && source.Kind == WorldContainerKind.GroundBag)
            RemoveContainerThing(source, new Cause(Became.ClearedAway), markDirty: !source.Ephemeral || wasHeldByPlayer);
        else if (CarryableCatalog.IsCarryable(source.Kind))
            carrying?.RefreshSpec(source.Id);

        if (source.IsExternalTradeShelf)
        {
            holdings.SaveIfUnsaved();
            onExternalTradeShelfMutated?.Invoke();
        }
        else if (!source.Ephemeral || wasHeldByPlayer)
        {
            dirty = true;
            // Persist pack and world container together so stopping mid-transfer can neither dupe nor lose items (#12510, #13108).
            holdings.SaveIfUnsaved();
            SaveNow();
        }
        else
        {
            holdings.SaveIfUnsaved();
        }
        onInventoryMutated?.Invoke();

        string msg;
        if (totalTaken == 0)
        {
            msg = source.Kind == WorldContainerKind.GroundBag
                ? "Pack is full — items stay in the ground bag."
                : $"Pack is full — {totalRemaining} item(s) remain in the {label}.";
        }
        else if (totalRemaining > 0)
        {
            msg = $"Took {DescribeCounts(taken)} from the {label} ({totalRemaining} item(s) remain).";
        }
        else
        {
            msg = $"Took {DescribeCounts(taken)} from the {label}.";
        }

        lastOutcome = msg;
        onNotice?.Invoke(msg);
        return new PartialTransferOutcome(source.Id, totalTaken, totalRemaining, msg);
    }

    private string InspectContainer(TrackedContainer source)
    {
        if (source.Holds is null)
            return $"The {ContainerDisplayName(source.Kind).ToLowerInvariant()} is sealed shut.";
        EnsureTowerCachePopulated(source);
        source.Opened = true;
        if (OnOpenContainer is { } openHandler && openHandler(source.Id))
        {
            string titleOpen = source.DisplayLabel ?? ContainerDisplayName(source.Kind);
            lastOutcome = $"Opened {titleOpen.ToLowerInvariant()}.";
            return lastOutcome;
        }

        List<SavedWorldItem> items = SnapshotItems(source);
        string title = source.DisplayLabel ?? ContainerDisplayName(source.Kind);
        string msg = items.Count == 0
            ? $"{title} is empty."
            : $"{title} holds: {string.Join(", ", items.Select(i => ItemCatalog.TryFind(i.ItemCode, out CatalogItem it) ? $"{i.Count} {it.Name}" : $"{i.Count} item"))}.";
        lastOutcome = msg;
        onNotice?.Invoke(msg);
        return msg;
    }

    private void EnsureTowerCachePopulated(TrackedContainer source)
    {
        if (source.Kind != WorldContainerKind.TowerCache || source.Opened || source.TowerCacheSeed == 0UL)
            return;

        source.Opened = true;
        ulong seed = source.TowerCacheSeed;
        ItemCount[] rolled =
        [
            new(ItemCatalog.Bandage, KeyedDraws.Draw(seed, "tower-cache:bandage", 1, 3)),
            new(ItemCatalog.Ration, KeyedDraws.Draw(seed, "tower-cache:ration", 2, 4)),
            new(ItemCatalog.Oil, KeyedDraws.Draw(seed, "tower-cache:oil", 1, 3)),
            new(ItemCatalog.Cloth, KeyedDraws.Draw(seed, "tower-cache:cloth", 1, 3)),
        ];
        using ContainerEdit edit = holdings.Containers.Edit();
        foreach (ItemCount entry in rolled)
            edit.Add(source.Container, entry.Item.DefinitionId, (ulong)entry.Count, WhenFull.MoveWhatFits);
        edit.Publish();
        dirty = true;
    }

    private void RestoreFromSave()
    {
        if (slot.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: WorldThingsSnapshot saved })
        {
            nextBagSequence = Math.Max(1L, saved.NextBagSequence);
            foreach (SavedDoorState door in saved.Doors)
                savedDoorOpen[door.Id] = door.Open;

            foreach (SavedContainerThing container in saved.Containers)
            {
                if (container.Kind is WorldContainerKind.GroundBag or WorldContainerKind.LooseGoods && container.Items.Count == 0) continue;
                CreateContainerThing(
                    container.Id,
                    container.Kind,
                    container.WorldX,
                    container.WorldY,
                    container.WorldZ,
                    container.YawRadians,
                    container.Opened,
                    container.Items,
                    pendingSettle: container.PendingSettle,
                    ownerGroup: container.OwnerGroup);
            }

            pendingRestoredCarriedOff = saved.CarriedOff is { Count: > 0 } savedCarried
                ? new CarriedOffState([.. savedCarried])
                : null;
            seededTowns.Clear();
            if (saved.SeededTowns is { Count: > 0 } savedSeeded)
            {
                for (int i = 0; i < savedSeeded.Count; i++)
                    seededTowns.Add(savedSeeded[i]);
            }
            if (taking is not null)
            {
                taking.Restore(pendingRestoredCarriedOff);
                pendingRestoredCarriedOff = null;
            }
        }

        // Restore physical CarryState AFTER containers/carryables have populated so held, airborne,
        // settling, and settled phases plus impact deduplication resume identically (#13267).
        if (EnsureCarrying().RestoreFromSave() == SaveRestoreOutcome.Restored)
            SyncCarryableContainers();

        // Restore saved UseBridgeState: NextId-only empty states restore immediately; pending entries defer into
        // pendingRestoredUseBridge until player pose and targets are ready (without firing a duplicate UsedHow.Began, #13417).
        savedUseBridgePendingCount = 0;
        if (useBridgeSlot.Restore() is { Outcome: SaveRestoreOutcome.Restored, State: UseBridgeState savedBridge })
        {
            savedUseBridgePendingCount = savedBridge.Pending.Count;
            if (savedBridge.Pending.Count > 0)
            {
                pendingRestoredUseBridge = savedBridge;
                if (hasLivePlayerPose)
                    TryFlushRestoredUseBridge(forceMissing: false);
            }
            else if (savedBridge.NextId > 0)
            {
                useBridge?.Restore(ToLocalUseBridgeState(savedBridge));
            }
        }
    }

    private void TryFlushRestoredUseBridge(bool forceMissing)
    {
        if (pendingRestoredUseBridge is null || useBridge is null || IsSeparateNow)
            return;
        if (!hasLivePlayerPose || !HasLivePlayerBody)
            return;

        if (!forceMissing)
        {
            for (int i = 0; i < pendingRestoredUseBridge.Pending.Count; i++)
            {
                string thingId = pendingRestoredUseBridge.Pending[i].Thing;
                if (thingId.StartsWith("shop-shelf:", StringComparison.Ordinal) && !things.TryGet(thingId, out Usable _))
                    return;
            }
        }

        UseBridgeState toRestore = pendingRestoredUseBridge;
        pendingRestoredUseBridge = null;
        useBridge.Restore(ToLocalUseBridgeState(toRestore));
        if (useBridge.PendingCount != toRestore.Pending.Count)
        {
            useBridgeDirty = true;
            RefreshPrompt();
            onUseBridgeSettled?.Invoke();
        }
    }

    private bool HasPendingRestoredBridgeForPlayer()
    {
        if (pendingRestoredUseBridge is not { Pending.Count: > 0 }) return false;
        for (int i = 0; i < pendingRestoredUseBridge.Pending.Count; i++)
            if (pendingRestoredUseBridge.Pending[i].Who == playerActor) return true;
        return false;
    }

    private UseBridgeState ToWorldUseBridgeState(UseBridgeState? state)
    {
        if (state is null) return new UseBridgeState(0, []);
        if (state.Pending.Count == 0 || IsSeparateNow) return state;
        List<PendingUseState> converted = new(state.Pending.Count);
        for (int i = 0; i < state.Pending.Count; i++)
        {
            PendingUseState one = state.Pending[i];
            converted.Add(one with { Where = frame.ToWorld(one.Where) });
        }
        return new UseBridgeState(state.NextId, converted);
    }

    private UseBridgeState? ToLocalUseBridgeState(UseBridgeState? state)
    {
        if (state is null || state.Pending.Count == 0 || IsSeparateNow) return state;
        List<PendingUseState> converted = new(state.Pending.Count);
        for (int i = 0; i < state.Pending.Count; i++)
        {
            PendingUseState one = state.Pending[i];
            converted.Add(one with { Where = frame.ToLocal(one.Where) });
        }
        return new UseBridgeState(state.NextId, converted);
    }

    private void SyncSavedDoorStates()
    {
        foreach (TrackedDoor door in doorsById.Values)
        {
            bool open = !door.Openable.Shut;
            if (!savedDoorOpen.TryGetValue(door.Id, out bool prev) || prev != open)
            {
                savedDoorOpen[door.Id] = open;
                dirty = true;
            }
        }
    }

    private void MoveThingToWorld(string id, string place, double wx, double wy, double wz, float yaw)
    {
        Spot spot = new(place, new Vector3((float)wx, (float)wy, (float)wz), yaw);
        (WanderingCarrying.DefaultIsSeparatePlace(place) ? separateThings : things).Move(id, in spot);
    }

    private Vector3 WorldToLocal(double wx, double wy, double wz) =>
        inSeparateSpace()
            ? new Vector3((float)wx, (float)wy, (float)wz)
            : frame.ToLocal(wx, wy, wz);

    private void IndexContainerSquare(TrackedContainer entry)
    {
        (int sx, int sz) = SquareOf(entry.WorldX, entry.WorldZ);
        if (!containersBySquare.TryGetValue((sx, sz), out List<string>? list))
        {
            list = [];
            containersBySquare[(sx, sz)] = list;
        }
        list.Add(entry.Id);
    }

    private void RemoveContainerThing(TrackedContainer entry, Cause? cause = null, bool markDirty = true)
    {
        containersById.Remove(entry.Id);
        RemoveContainerSquare(entry);

        bool hadItems = false;
        if (entry.BoundContainer is Container container)
        {
            bool stillRegistered = holdings.Store.TryGetInventory(container.Owner, out _);
            hadItems = stillRegistered && TotalItemCount(entry) > 0;
            if (!stillRegistered)
                localContainers.Restore(container, new ContainerContents([], []));
            holdings.Provenance.EndContainer(entry.Id, container, cause ?? new Cause(Became.ClearedAway));
            if (!holdings.Store.TryGetInventory(container.Owner, out _))
                localContainers.Restore(container, new ContainerContents([], []));
        }
        carrying?.Remove(entry.Id, suppressLostCarry: false);
        RustyWorlds.Handling.Things registry = entry.Ephemeral ? separateThings : things;
        if (registry.TryGet(entry.Id, out Usable _))
            registry.Remove(entry.Id);
        if (markDirty) dirty = true;
        if (hadItems) onInventoryMutated?.Invoke();
    }

    private void RemoveContainerSquare(TrackedContainer entry)
    {
        (int sx, int sz) = SquareOf(entry.WorldX, entry.WorldZ);
        if (containersBySquare.TryGetValue((sx, sz), out List<string>? list))
        {
            list.Remove(entry.Id);
            if (list.Count == 0) containersBySquare.Remove((sx, sz));
        }
    }

    private void SettleDeferredGroundBags()
    {
        bool separate = inSeparateSpace();
        foreach (TrackedContainer entry in containersById.Values)
        {
            if (!entry.PendingSettle || entry.Kind != WorldContainerKind.GroundBag || entry.Ephemeral != separate)
                continue;
            Vector3 currentLocal = WorldToLocal(entry.WorldX, entry.WorldY, entry.WorldZ);
            float? supportLocalY = barriers.CastSupportDown(currentLocal + (Vector3.UnitY * DropHandsHeightMetres), DropSupportSearchMetres);
            if (supportLocalY is not float hitY)
                continue;

            entry.WorldY = separate ? hitY : hitY + frame.Origin.Y;
            entry.PendingSettle = false;
            Spot settledSpot = new(entry.Place, new Vector3((float)entry.WorldX, (float)entry.WorldY, (float)entry.WorldZ), entry.YawRadians);
            MoveThingToWorld(entry.Id, entry.Place, entry.WorldX, entry.WorldY, entry.WorldZ, entry.YawRadians);
            carrying?.RelocateSettled(entry.Id, in settledSpot, entry.Ephemeral);
            if (entry.Holds is not null)
                holdings.Provenance.MoveContainer(entry.Id, settledSpot);
            if (!separate)
            {
                dirty = true;
                SaveNow();
            }
        }
    }

    private TrackedContainer? FindNearbyGroundBag(Vector3 dropOriginLocal, double wx, double wy, double wz, float radiusMetres, bool ephemeral)
    {
        (int cx, int cz) = SquareOf(wx, wz);
        double radiusSq = (double)radiusMetres * radiusMetres;
        for (int ox = -1; ox <= 1; ox++)
        {
            for (int oz = -1; oz <= 1; oz++)
            {
                if (!containersBySquare.TryGetValue((cx + ox, cz + oz), out List<string>? ids)) continue;
                for (int i = 0; i < ids.Count; i++)
                {
                    if (!containersById.TryGetValue(ids[i], out TrackedContainer? candidate)) continue;
                    if (candidate.Kind != WorldContainerKind.GroundBag || candidate.Ephemeral != ephemeral) continue;
                    double dx = candidate.WorldX - wx;
                    double dy = candidate.WorldY - wy;
                    double dz = candidate.WorldZ - wz;
                    if (Math.Abs(dy) > BagMergeMaxVerticalMetres) continue;
                    if ((dx * dx) + (dy * dy) + (dz * dz) > radiusSq) continue;
                    // Never merge across a wall, floor, or shut door leaf (R13108-4).
                    Vector3 candidateLocal = WorldToLocal(candidate.WorldX, candidate.WorldY, candidate.WorldZ) + (Vector3.UnitY * BagMergeTargetLiftMetres);
                    if (barriers.Stops(Reaching.Hand, dropOriginLocal, candidateLocal)) continue;
                    return candidate;
                }
            }
        }

        return null;
    }

    private void EnforceGroundBagCap()
    {
        List<TrackedContainer> bags = [.. containersById.Values.Where(c => c.Kind == WorldContainerKind.GroundBag && !c.Ephemeral)];
        if (bags.Count < MaxGroundBags) return;
        TrackedContainer oldest = bags.OrderBy(b => BagSequenceOf(b.Id)).First();
        RemoveContainerThing(oldest, new Cause(Became.ClearedAway));
    }

    private void RemoveStaleDoors(DoorKind kind, HashSet<string> expected)
    {
        List<string> stale = [.. doorsById.Values.Where(d => d.Kind == kind && !expected.Contains(d.Id)).Select(d => d.Id)];
        foreach (string id in stale)
        {
            doorsById.Remove(id);
            savedDoorOpen.Remove(id);
            things.Remove(id);
            dirty = true;
        }
    }

    private void RemoveStalePlacedContainers(HashSet<string> expected)
    {
        List<TrackedContainer> stale = [.. containersById.Values.Where(c => c.Kind == WorldContainerKind.PlacedContainer && !expected.Contains(c.Id))];
        foreach (TrackedContainer entry in stale)
            RemoveContainerThing(entry, new Cause(Became.BrokenToPieces));
    }

    private void ClearRuntimeThings()
    {
        foreach (string id in doorsById.Keys.ToArray()) things.Remove(id);
        foreach (TrackedContainer entry in containersById.Values.ToArray())
        {
            if (entry.BoundContainer is Container container && !entry.IsExternalTradeShelf)
            {
                holdings.Provenance.RetireContainer(entry.Id, container);
                if (!holdings.Store.TryGetInventory(container.Owner, out _))
                    localContainers.Restore(container, new ContainerContents([], []));
            }
            carrying?.Remove(entry.Id, suppressLostCarry: true);
            RustyWorlds.Handling.Things registry = entry.Ephemeral ? separateThings : things;
            if (registry.TryGet(entry.Id, out Usable _))
                registry.Remove(entry.Id);
        }
        foreach (KeyValuePair<string, DynamicThingHandler> kv in dynamicHandlers.ToArray())
            (kv.Value.InSeparate ? separateThings : things).Remove(kv.Key);
        foreach ((ActorId id, _) in syncedOccupants.Values) roster.Remove(id, "reset");
        foreach (ActorId witnessId in activeWitnessActors)
            if (roster.TryGet(witnessId, out _)) roster.Remove(witnessId, "reset");
        doorsById.Clear();
        containersById.Clear();
        containersBySquare.Clear();
        dynamicHandlers.Clear();
        syncedOccupants.Clear();
        activeWitnessActors.Clear();
        syncedTownWitnessActors.Clear();
        manualWitnessActors.Clear();
        hiddenWitnessActors.Clear();
        witnessMetaByActor.Clear();
        witnessActorByThingId.Clear();
        keeperReturnDestinations.Clear();
        pendingRestoredCarriedOff = null;
        taking?.Restore(null);
        lastWitnessCallout = string.Empty;
        lastCalloutHappening = -1L;
    }

    private List<SavedWorldItem> SnapshotItems(TrackedContainer entry)
    {
        if (entry.BoundContainer is not Container container || !holdings.Store.TryGetInventory(container.Owner, out _)) return [];
        Dictionary<int, int> counts = [];
        InventoryView view = holdings.Store.View(container.Owner);
        foreach (InventoryStack stack in view.Stacks)
        {
            int code = ItemCatalog.Of(stack.Definition).Code;
            counts[code] = counts.TryGetValue(code, out int existing) ? existing + (int)stack.Quantity : (int)stack.Quantity;
        }
        foreach (UniqueInventoryItem u in view.UniqueItems)
        {
            int code = ItemCatalog.Of(u.Definition).Code;
            counts[code] = counts.TryGetValue(code, out int existing) ? existing + 1 : 1;
        }

        return [.. counts.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key).Select(kv => new SavedWorldItem(kv.Key, kv.Value))];
    }

    private int TotalItemCount(TrackedContainer entry)
    {
        if (entry.BoundContainer is not Container container || !holdings.Store.TryGetInventory(container.Owner, out _)) return 0;
        InventoryView view = holdings.Store.View(container.Owner);
        int total = view.UniqueItems.Count;
        foreach (InventoryStack stack in view.Stacks)
            total += (int)stack.Quantity;
        return total;
    }

    private ulong ContentsLoadUnits(TrackedContainer entry)
    {
        if (!entry.ContainerReady || entry.BoundContainer is not Container container || !holdings.Store.TryGetInventory(container.Owner, out _)) return 0UL;
        InventoryView view = holdings.Store.View(container.Owner);
        ulong load = 0UL;
        foreach (InventoryStack stack in view.Stacks)
            load += ItemCatalog.Of(stack.Definition).CarryCost * stack.Quantity;
        foreach (UniqueInventoryItem u in view.UniqueItems)
            load += ItemCatalog.Of(u.Definition).CarryCost;
        return load;
    }

    private CarrySpec ResolveCarrySpec(string id) =>
        containersById.TryGetValue(id, out TrackedContainer? entry)
            ? CarryableCatalog.ComputeSpec(entry.Kind, ContentsLoadUnits(entry))
            : CarryableCatalog.DefaultFallbackSpec;

    private CarryHand ResolvePlayerCarryHand()
    {
        if (playerCarryHandProvider is not null)
            return playerCarryHandProvider();
        Vector3 eye = lastPlayerFeetLocal + (Vector3.UnitY * PlayerEyeToFeetMetres);
        Vector3 forward = lastLookForward.LengthSquared() > 1e-6f ? Vector3.Normalize(lastLookForward) : -Vector3.UnitZ;
        return new CarryHand(playerActor, eye, forward, lastPlayerFeetLocal, Facing.Yaw(forward), Alive: true, Interrupted: false);
    }

    private CarryHand ResolveCarryHand(ActorId who)
    {
        if (who == playerActor)
            return ResolvePlayerCarryHand();
        if (externalActorRoster is not null && externalActorRoster.TryGet(who, out _))
        {
            Standing s = externalActorRoster.StandingOf(who);
            return new CarryHand(who, s.Feet + (Vector3.UnitY * (s.Body.Height * 0.9f)), Facing.Forward(s.Yaw), s.Feet, s.Yaw, s.Fate == Fate.Alive);
        }
        return ResolvePlayerCarryHand() with { Carrier = who };
    }

    private Ground ResolveCarryGround(Spot spot)
    {
        foreach (TrackedContainer entry in containersById.Values)
        {
            if (!entry.PendingSettle) continue;
            if (Math.Abs(entry.WorldX - spot.Feet.X) < 0.25d
                && Math.Abs(entry.WorldZ - spot.Feet.Z) < 0.25d
                && Math.Abs(entry.WorldY - spot.Feet.Y) < 0.5d)
                return Ground.Elsewhere;
        }
        return externalGroundCheck?.Invoke(spot) ?? Ground.Ready;
    }

    private ulong ResolveCollisionRevision() =>
        collisionRevisionProvider is not null
            ? collisionRevisionProvider()
            : barriers.Revision;

    private void RebuildRosterThings()
    {
        if (boundActors is { Started: true } liveActors)
        {
            worldRosterThings = new RosterThings(
                liveActors.Ledger,
                liveActors.Roster,
                liveActors.Player,
                LyingBody,
                (who, _) => DescribeExternalActor(liveActors.Ledger, who))
            {
                Locations = locations,
            };
            return;
        }

        worldRosterThings = new RosterThings(
            ledger,
            roster,
            playerActor,
            LyingBody,
            (who, _) => DescribeLocalActor(who))
        {
            Locations = locations,
        };
    }

    private static RustyWorlds.Playing.Thing DescribeExternalActor(Ledger activeLedger, ActorId who)
    {
        ActorOrigin origin = activeLedger.OriginOf(who);
        string id = $"actor:{who.Value}";
        string sort = origin.Kind == OriginKind.Born ? "creature" : "person";
        return new RustyWorlds.Playing.Thing(id, ThingKind.Someone, Vector3.Zero, default)
        {
            Sort = sort,
            Name = origin.Name,
        };
    }

    private RustyWorlds.Playing.Thing DescribeLocalActor(ActorId who)
    {
        if (witnessMetaByActor.TryGetValue(who, out TownWitnessSnapshot snap))
        {
            return new RustyWorlds.Playing.Thing(snap.HolderId, ThingKind.Someone, Vector3.Zero, default)
            {
                Sort = "person",
                Name = snap.DisplayName,
            };
        }
        return new RustyWorlds.Playing.Thing($"actor:{who.Value}", ThingKind.Someone, Vector3.Zero, default)
        {
            Sort = "someone",
        };
    }

    private string ActiveSeparatePlaceName()
    {
        if (locations is not null && locations.Of(LocationsPlayerActor) is { InApartPlace: true, PlaceName: string placeName })
            return placeName;
        if (separatePlaceNameProvider is not null)
        {
            string resolved = separatePlaceNameProvider();
            if (!string.IsNullOrWhiteSpace(resolved)) return resolved;
        }
        return SeparatePlaceName;
    }

    private Spot ResolveContinuationOverworldSpot()
    {
        if (locations is not null && locations.ContinuationSpotOf(LocationsPlayerActor) is Spot resolved)
            return new Spot(PlaceName, resolved.Feet, resolved.Yaw);
        return new Spot(PlaceName, frame.ToWorld(lastPlayerFeetLocal), lastPlayerYaw);
    }

    private void SyncCarryableContainers()
    {
        if (carrying is null) return;
        foreach (TrackedContainer entry in containersById.Values)
        {
            if (!CarryableCatalog.IsCarryable(entry.Kind)) continue;
            if (!carrying.TryGetPose(entry.Id, out CarryPose pose, preferSeparate: entry.Ephemeral)) continue;
            SyncSingleCarryable(entry, pose);
        }
    }

    private void SyncSingleCarryable(TrackedContainer entry, in CarryPose pose)
    {
        if (entry.PendingSettle && pose.Phase == CarryPhase.Settled) return;
        double nextX = pose.Spot.Feet.X;
        double nextY = pose.Spot.Feet.Y;
        double nextZ = pose.Spot.Feet.Z;
        float nextYaw = pose.Spot.Yaw;
        bool placeChanged = !string.Equals(entry.Place, pose.Spot.Place, StringComparison.Ordinal);
        bool posChanged = Math.Abs(entry.WorldX - nextX) > 1e-3d
            || Math.Abs(entry.WorldY - nextY) > 1e-3d
            || Math.Abs(entry.WorldZ - nextZ) > 1e-3d
            || MathF.Abs(entry.YawRadians - nextYaw) > 1e-3f;
        if (!placeChanged && !posChanged) return;

        (int oldSx, int oldSz) = SquareOf(entry.WorldX, entry.WorldZ);
        (int newSx, int newSz) = SquareOf(nextX, nextZ);
        if (oldSx != newSx || oldSz != newSz)
            RemoveContainerSquare(entry);

        entry.WorldX = nextX;
        entry.WorldY = nextY;
        entry.WorldZ = nextZ;
        entry.YawRadians = nextYaw;
        entry.Place = pose.Spot.Place;
        if (pose.Phase != CarryPhase.Settled)
            entry.PendingSettle = false;

        if (oldSx != newSx || oldSz != newSz)
            IndexContainerSquare(entry);

        if (entry.Holds is not null)
            holdings.Provenance.MoveContainer(entry.Id, new Spot(entry.Place, pose.Spot.Feet, nextYaw));
        if (!entry.Ephemeral)
            dirty = true;
    }

    private void TransferContainerBetweenRegistries(TrackedContainer entry, bool toSeparate, in Spot newSpot)
    {
        RustyWorlds.Handling.Things sourceRegistry = entry.Ephemeral ? separateThings : things;
        RustyWorlds.Handling.Things targetRegistry = toSeparate ? separateThings : things;
        Contents targetContents = toSeparate ? separateContents : contents;
        Ownership targetOwnership = toSeparate ? separateOwnership : worldOwnership;

        Container? existingContainer = entry.Holds?.Container;
        ContainerContents? savedContents = null;
        List<(InventoryStackId Id, Mark Mark)> savedMarks = [];
        List<(InventoryStackId Id, string Name)> savedStackNames = [];
        List<(EntityId Id, string Name)> savedUniqueNames = [];

        if (existingContainer is not null && holdings.Store.TryGetInventory(existingContainer.Owner, out _))
        {
            savedContents = localContainers.Read(existingContainer);
            InventoryView view = holdings.Store.View(existingContainer.Owner);
            foreach (InventoryStack stack in view.Stacks)
            {
                StackPlace place = new(existingContainer.Owner, stack.Id);
                Mark mark = holdings.Marks.Of(place);
                if (mark != Mark.None) savedMarks.Add((stack.Id, mark));
                if (holdings.Histories.NameOf(place) is string sName) savedStackNames.Add((stack.Id, sName));
            }
            foreach (UniqueInventoryItem u in view.UniqueItems)
            {
                if (holdings.Histories.NameOf(u.Entity) is string uName) savedUniqueNames.Add((u.Entity, uName));
            }
        }

        // Preserve container identity, contents, marks, and followed histories across registries via Leave() (never EndContainer or Gone).
        entry.ContainerReady = false;
        sourceRegistry.Leave(entry.Id);

        entry.Ephemeral = toSeparate;
        entry.Place = newSpot.Place;
        entry.WorldX = newSpot.Feet.X;
        entry.WorldY = newSpot.Feet.Y;
        entry.WorldZ = newSpot.Feet.Z;
        entry.YawRadians = newSpot.Yaw;

        CarryableProfile profile = CarryableCatalog.ProfileOf(entry.Kind);
        Carrying targetCarrying = toSeparate ? carrying!.BindSeparate(barriers.Current, separateThings) : carrying!.Overworld;
        HoldsThings? holds = null;
        if (existingContainer is not null)
        {
            string displayName = ContainerDisplayName(entry.Kind);
            holds = new HoldsThings(targetContents)
            {
                Look = new Use(InspectVerb, $"Look inside {displayName.ToLowerInvariant()}"),
                LookEmpty = new Use(InspectVerb, $"{displayName} (empty)"),
                TakesIn = profile.TakesIn,
                GoesWhenEmpty = false,
                KnownAtOnce = true,
                WhyShut = _ => entry.ShutReason,
                OpenTo = _ => entry.ShutReason is null,
            };
            entry.Holds = holds;
            transferringContainers[entry.Id] = existingContainer;
        }

        Vector3 size = profile.Size;
        Shape shape = new(new Extent(new(-size.X * 0.5f, 0f, -size.Z * 0.5f), new(size.X * 0.5f, size.Y, size.Z * 0.5f)))
        {
            Reach = ContainerReachMetres,
        };
        Owner? resolvedOwner = !string.IsNullOrWhiteSpace(entry.OwnerGroup) ? Owner.Of(entry.OwnerGroup) : null;

        try
        {
            targetRegistry.Add(entry.Id, in newSpot, shape, actor =>
            {
                actor.Give(new Loose(TooHeavy: profile.BaseMassKg > CarryableCatalog.MaxLiftMassKg));
                if (profile.CarryablePrimary)
                    actor.Give(new Carryable(targetCarrying, ResolveCarryHand));
                if (holds is not null)
                    actor.Give(holds);
                if (!profile.CarryablePrimary)
                    actor.Give(new Carryable(targetCarrying, ResolveCarryHand));
                if (resolvedOwner is Owner owned)
                    actor.Give(new Belongs(targetOwnership, owned));
            });

            if (holds is not null && existingContainer is not null)
            {
                entry.ContainerReady = true;
                entry.BoundContainer = holds.Container;
                existingContainer.Holder = new Holder(entry.Id, null);
                if (savedContents is not null)
                {
                    if (holdings.Store.TryGetInventory(existingContainer.Owner, out _))
                        localContainers.Retire(existingContainer);
                    localContainers.Restore(existingContainer, savedContents);
                    foreach ((InventoryStackId id, Mark mark) in savedMarks)
                        holdings.Marks.Set(new StackPlace(existingContainer.Owner, id), mark);
                    foreach ((InventoryStackId id, string name) in savedStackNames)
                        holdings.Histories.Set(new StackPlace(existingContainer.Owner, id), name);
                    foreach ((EntityId id, string name) in savedUniqueNames)
                        holdings.Histories.Set(id, name);
                }
                holdings.Provenance.MoveContainer(entry.Id, newSpot);
            }
        }
        finally
        {
            transferringContainers.Remove(entry.Id);
        }
    }

    private void ReattachCarryables()
    {
        if (carrying is null) return;
        foreach (TrackedContainer entry in containersById.Values)
        {
            if (!CarryableCatalog.IsCarryable(entry.Kind)) continue;
            RustyWorlds.Handling.Things registry = entry.Ephemeral ? separateThings : things;
            if (!registry.TryGet(entry.Id, out Actor? actor) || actor is null) continue;
            Carrying? target = entry.Ephemeral ? carrying.Separate : carrying.Overworld;
            if (target is null) continue;
            Carryable carryable = new(target, ResolveCarryHand);
            actor.Give(carryable);
            if (registry.TryGet(entry.Id, out Usable usable))
                ((IStands)carryable).Stood(in usable);
        }
    }

    private void SyncBoundActors()
    {
        if (boundActors is { Started: true } liveActors
            && (!ReferenceEquals(externalActorRoster, liveActors.Roster)
                || !ReferenceEquals(externalActorHarm, liveActors.Harm)
                || externalPlayerActor != liveActors.Player))
        {
            BindActors(liveActors.Roster, liveActors.Harm, liveActors.Player);
        }
    }

    private void AlignPlayerActorId(ActorId desired)
    {
        if (desired == playerActor) return;
        roster.Remove(playerActor, "realign");
        roster.Step(0d);
        InitializeActorSpace(desired);
    }

    private static (int X, int Z) SquareOf(double wx, double wz) =>
        ((int)Math.Floor(wx / WorldSquareMetres), (int)Math.Floor(wz / WorldSquareMetres));

    private static long BagSequenceOf(string id) =>
        id.StartsWith("bag:", StringComparison.Ordinal) && long.TryParse(id.AsSpan(4), NumberStyles.Integer, CultureInfo.InvariantCulture, out long seq)
            ? seq
            : long.MaxValue;

    private static string DescribeCounts(IReadOnlyList<(CatalogItem Item, int Count)> items) =>
        string.Join(", ", items.Select(i => $"{i.Count} {i.Item.Name}"));

    private static string ContainerDisplayName(WorldContainerKind kind) => kind switch
    {
        WorldContainerKind.PoiCache => "Supply cache",
        WorldContainerKind.TowerCache => "Ancient cache",
        WorldContainerKind.PlacedContainer => "Chest",
        WorldContainerKind.SupplyCrate => "Supply crate",
        WorldContainerKind.CampSupplies => "Camp supplies",
        WorldContainerKind.Keg => "Keg",
        WorldContainerKind.HeavyCrate => "Iron-bound crate",
        WorldContainerKind.SmallParcel => "Parcel",
        WorldContainerKind.MarketStall => "Market stall",
        WorldContainerKind.LooseGoods => "Goods",
        _ => "Ground bag",
    };

    private TakingWitnesses? CreateTakingWitnesses(Barriers live, Ownership activeOwnership)
    {
        if (boundUniforms is null) return null;
        CarriedOffState? keptCarriedOff = taking is not null
            ? taking.Read()
            : pendingRestoredCarriedOff;
        TakingWitnesses next = new(
            roster,
            live,
            boundUniforms,
            ResolveWitnessHolderId,
            ResolveOwnerSide,
            () => witnessClock?.Invoke() ?? 0d,
            ownership: activeOwnership,
            personOf: ResolvePersonByThingId,
            canWitness: CanActorWitness,
            onWitnessed: HandleWitnessedUse,
            tuning: WanderingTaking.DefaultTuning,
            colliderOf: ResolveActorCollider,
            thingColliderOf: ResolveThingCollider);
        if (keptCarriedOff is { Keys.Count: > 0 })
            next.Restore(keptCarriedOff);
        pendingRestoredCarriedOff = null;
        return next;
    }

    private EndpointCollider ResolveActorCollider(ActorId who) =>
        actorColliders.TryGetValue(who, out EndpointCollider collider) ? collider : default;

    private EndpointCollider ResolveThingCollider(string thingId)
    {
        if (thingColliders.TryGetValue(thingId, out EndpointCollider collider))
            return collider;
        if (witnessActorByThingId.TryGetValue(thingId, out ActorId actor)
            && actorColliders.TryGetValue(actor, out EndpointCollider actorCollider))
            return actorCollider;
        return default;
    }

    private void AddDynamicThingActor(
        RustyWorlds.Handling.Things targetRegistry,
        Ownership activeOwnership,
        Contents activeContents,
        DynamicWorldThing spec,
        DynamicThingHandler handler,
        string activePlace,
        Vector3 spotFeet,
        bool separate)
    {
        Shape shape = new(new Extent(-spec.HalfExtents, spec.HalfExtents)) { Reach = spec.ReachMetres };
        Spot spot = new(activePlace, spotFeet);
        if (spec.KeeperActorId is ActorId keeperId)
            witnessActorByThingId[spec.Id] = keeperId;
        if (spec.Collider.IsSet)
            thingColliders[spec.Id] = spec.Collider;
        else
            thingColliders.Remove(spec.Id);

        targetRegistry.Add(spec.Id, in spot, shape, actor =>
        {
            if (!spec.OnlyGiveBack)
                actor.Give(handler);
            if (!string.IsNullOrWhiteSpace(spec.OwnerGroup))
                actor.Give(new Belongs(activeOwnership, Owner.Of(spec.OwnerGroup)));
            if (spec.KeeperActorId is ActorId keeper)
            {
                actor.Give(new TownTakesBackPart(
                    keeper,
                    activeOwnership,
                    activeContents,
                    () => ResolveKeeperReturnDestination(keeper, spec.OwnerGroup, separate),
                    () => OnKeeperGoodsReturned(keeper)));
            }
        });
    }

    private HoldsThings? ResolveKeeperReturnDestination(ActorId keeperActor, string? ownerGroup, bool separate)
    {
        if (!string.IsNullOrWhiteSpace(ownerGroup))
        {
            foreach (TrackedContainer entry in containersById.Values)
            {
                if (entry.Ephemeral == separate
                    && entry.Holds is { TakesIn: true } holds
                    && string.Equals(entry.OwnerGroup, ownerGroup, StringComparison.Ordinal))
                    return holds;
            }
        }

        if (!keeperReturnDestinations.TryGetValue(keeperActor, out HoldsThings? sink))
        {
            EntityId sinkEntity = store.Create();
            Container sinkContainer = new(sinkEntity);
            localContainers.Restore(sinkContainer, new ContainerContents([], []));
            Contents activeContents = separate ? separateContents : contents;
            sink = new HoldsThings(activeContents, sinkContainer, keeperActor);
            keeperReturnDestinations[keeperActor] = sink;
        }
        return sink;
    }

    private void OnKeeperGoodsReturned(ActorId keeperActor)
    {
        dirty = true;
        noticing?.MarkUnsaved();
        onExternalTradeShelfMutated?.Invoke();
    }

    private string? ResolveWitnessHolderId(ActorId who)
    {
        if (who == playerActor) return WanderingNoticingIds.PlayerId;
        return witnessMetaByActor.TryGetValue(who, out TownWitnessSnapshot snap) ? snap.HolderId : null;
    }

    private bool CanActorWitness(ActorId watcher, ActorId actor) =>
        watcher != playerActor
        && activeWitnessActors.Contains(watcher)
        && (locations is null || locations.HasLiveBody(LocationsPlayerActor));

    private string? ResolveOwnerSide(Owner owner)
    {
        if (!string.IsNullOrWhiteSpace(owner.Group)) return WanderingNoticingModule.NormalizeSideId(owner.Group);
        return owner.Person is ActorId person ? ResolveWitnessHolderId(person) : null;
    }

    private ActorId? ResolvePersonByThingId(string thingId) =>
        witnessActorByThingId.TryGetValue(thingId, out ActorId actor) ? actor : null;

    private Spot ResolveActorWorldSpot(ActorId who)
    {
        if (roster.TryGet(who, out _))
        {
            Standing s = roster.StandingOf(who);
            return new Spot(s.Place, roster.InPlace(s.Place, s.Feet), s.Yaw);
        }
        return inSeparateSpace()
            ? new Spot(currentPlayerPlace, lastPlayerFeetLocal, lastPlayerYaw)
            : new Spot(PlaceName, frame.ToWorld(lastPlayerFeetLocal), lastPlayerYaw);
    }

    private void HandleWitnessedUse(ActorId witness, Used used, Learned? learned)
    {
        if (learned is not null)
            noticing?.MarkUnsaved();

        if (used.Who != playerActor) return;
        bool shouldCallOut = used.How == UsedHow.Began || (used.How == UsedHow.Failed && !used.Begun);
        if (!shouldCallOut) return;
        if (activeToldHappening >= 0 && lastCalloutHappening == activeToldHappening) return;
        if (activeToldHappening >= 0) lastCalloutHappening = activeToldHappening;

        string witnessName = witnessMetaByActor.TryGetValue(witness, out TownWitnessSnapshot snap)
            ? snap.DisplayName
            : "Someone";
        string line = WanderingTaking.HandsOffCallout(witnessName);
        lastWitnessCallout = line;
        if (used.How == UsedHow.Began)
        {
            lastOutcome = line;
            lastUseSaid = line;
        }
        onNotice?.Invoke(line);
        onWitnessCallout?.Invoke(witness, used.Thing, used.How, line);
    }

    private void HandleCarriedMoved(ActorId who, string id, Spot from, Spot now)
    {
        if (taking is not null)
        {
            Ownership activeOwnership = inSeparateSpace() ? separateOwnership : worldOwnership;
            Owner owner = activeOwnership.Now(activeOwnership.Of(id));
            if (!owner.IsNobody)
            {
                long happening = noticing?.AllocateHappening() ?? localHappeningSeq++;
                int recorded = taking.CheckCarriedOff(who, id, in from, in now, in owner, isCarriedOff, carryOffWitnesses, happening);
                if (recorded > 0)
                {
                    dirty = true;
                    noticing?.MarkUnsaved();
                    if (who == playerActor && carryOffWitnesses.Count > 0)
                    {
                        ActorId speaker = carryOffWitnesses[0];
                        string speakerName = witnessMetaByActor.TryGetValue(speaker, out TownWitnessSnapshot snap)
                            ? snap.DisplayName
                            : "Someone";
                        string callout = WanderingTaking.PutThatBackCallout(speakerName);
                        lastWitnessCallout = callout;
                        lastOutcome = callout;
                        lastUseSaid = callout;
                        onNotice?.Invoke(callout);
                        onWitnessCallout?.Invoke(speaker, id, UsedHow.Done, callout);
                    }
                }
            }
        }

        onCarriedMoved?.Invoke(who, id, from, now);
    }

    internal static string PieceDoorId(PlacedPiece piece) =>
        string.Create(CultureInfo.InvariantCulture, $"door:piece:{piece.X},{piece.Y},{piece.Z},{piece.Turn}");

    internal static string BlockDoorId(VoxelAddress cell) =>
        string.Create(CultureInfo.InvariantCulture, $"door:block:{cell.X},{cell.Y},{cell.Z}");

    internal static string TowerGateId(int crownIndex) =>
        string.Create(CultureInfo.InvariantCulture, $"door:tower:{crownIndex}");

    internal static string PoiCacheId(PoiSite site) =>
        string.Create(CultureInfo.InvariantCulture, $"cache:poi:{site.CellX},{site.CellZ}");

    internal static string TowerCacheId(int crownIndex) =>
        string.Create(CultureInfo.InvariantCulture, $"cache:tower:{crownIndex}");

    internal static string PlacedContainerId(VoxelAddress cell) =>
        string.Create(CultureInfo.InvariantCulture, $"container:{cell.X},{cell.Y},{cell.Z}");

    private enum DoorKind : byte
    {
        PieceDoor,
        BlockDoor,
        TowerGate,
        StandaloneDoor,
    }

    private sealed class TrackedDoor(
        string id,
        DoorKind kind,
        double worldX,
        double worldY,
        double worldZ,
        float yawRadians,
        float width,
        float height,
        Openable openable,
        PlannedUnderground.PlacedTower? tower)
    {
        internal string Id { get; } = id;
        internal DoorKind Kind { get; } = kind;
        internal double WorldX { get; } = worldX;
        internal double WorldY { get; } = worldY;
        internal double WorldZ { get; } = worldZ;
        internal float YawRadians { get; } = yawRadians;
        internal float Width { get; } = width;
        internal float Height { get; } = height;
        internal Openable Openable { get; } = openable;
        internal PlannedUnderground.PlacedTower? Tower { get; } = tower;
        internal bool WasWaiting { get; set; }
    }

    private sealed class TrackedContainer(
        string id,
        WorldContainerKind kind,
        double worldX,
        double worldY,
        double worldZ,
        float yawRadians,
        bool opened,
        bool ephemeral,
        string place,
        string? ownerGroup)
    {
        internal string Id { get; } = id;
        internal WorldContainerKind Kind { get; } = kind;
        internal double WorldX { get; set; } = worldX;
        internal double WorldY { get; set; } = worldY;
        internal double WorldZ { get; set; } = worldZ;
        internal float YawRadians { get; set; } = yawRadians;
        internal bool Opened { get; set; } = opened;
        internal bool PendingSettle { get; set; }
        internal HoldsThings? Holds { get; set; }
        internal Container? BoundContainer { get; set; }
        internal bool ContainerReady { get; set; }
        internal Container Container => BoundContainer ?? Holds!.Container;
        internal string? ShutReason { get; set; }
        internal bool Ephemeral { get; set; } = ephemeral;
        internal string Place { get; set; } = place;
        internal string? OwnerGroup { get; } = ownerGroup;
        internal string? LooseLabel { get; set; }
        internal string? DisplayLabel { get; init; }
        internal bool IsExternalTradeShelf { get; init; }
        internal ulong TowerCacheSeed { get; set; }
    }

    private sealed class DynamicThingHandler(DynamicWorldThing spec, bool inSeparate, WorldThingsModule owner) : IOffersUses
    {
        private readonly Verb verb = spec.CustomVerb ?? UseVerb;
        internal DynamicWorldThing Spec { get; private set; } = spec;
        internal bool InSeparate { get; private set; } = inSeparate;
        public IReadOnlyList<Verb> Verbs => [verb];

        internal void Update(DynamicWorldThing next, bool nextInSeparate)
        {
            Spec = next;
            InSeparate = nextInSeparate;
        }

        public void Offer(in Asking asking, List<Use> uses)
        {
            uses.Add(new Use(verb, Spec.Label) { WhyNot = Spec.Refusal });
        }

        public string? Do(in Asking asking, Verb invoked)
        {
            if (invoked != verb) return null;
            string? outcome = Spec.Run();
            if (!string.IsNullOrEmpty(outcome))
            {
                owner.lastOutcome = outcome;
                owner.onNotice?.Invoke(outcome);
            }

            return null;
        }
    }

    private sealed class ThingsSightRules(WorldThingsModule owner) : ISightRules
    {
        public string Self => "player";

        public bool HasLiveBody => owner.HasLivePlayerBody;

        public void About(List<RustyWorlds.Playing.Thing> things)
        {
            if (owner.mapOnlyThingsProvider is not null)
            {
                foreach (RustyWorlds.Playing.Thing pin in owner.mapOnlyThingsProvider())
                    things.Add(pin);
            }

            if (owner.locations is Locations loc)
            {
                Location observer = loc.Of(owner.LocationsPlayerActor);
                if (!observer.HasLiveBody) return;
                owner.ActiveThings.About(things, observer);
                owner.worldRosterThings?.About(things);
                return;
            }

            owner.ActiveThings.About(things, owner.IsSeparateNow ? owner.ActiveSeparatePlaceName() : PlaceName);
            owner.worldRosterThings?.About(things);
        }

        public Vector3? BeginningOf(string place)
        {
            if (owner.locations is Locations loc)
            {
                Location observer = loc.Of(owner.LocationsPlayerActor);
                if (!observer.HasLiveBody || observer.Spot is not Spot at) return null;
                return owner.Together(place, at.Place) ? owner.SceneOffset(place) : null;
            }

            string active = owner.IsSeparateNow ? owner.ActiveSeparatePlaceName() : PlaceName;
            return owner.Together(place, active) ? owner.SceneOffset(place) : null;
        }

        public void HappenedSince(long number, List<Happening> happenings)
        {
            for (int i = 0; i < owner.worldSightEvents.Count; i++)
            {
                Happening one = owner.worldSightEvents[i];
                if (one.Number > number) happenings.Add(one);
            }
        }
    }

    /// <summary>Keeps Histories-followed stacks unstacked and preserves names across radial Take moves on <see cref="localContainers"/> (#13247).</summary>
    private sealed class FollowedBridgeDetails(Histories histories) : IItemDetails
    {
        public bool CanJoin(DetailsSource moving, DetailsSource onto)
        {
            if (moving.Stack is StackPlace a && histories.NameOf(a) is not null) return false;
            if (onto.Stack is StackPlace b && histories.NameOf(b) is not null) return false;
            return true;
        }

        public void Carry(IReadOnlyList<(DetailsSource From, StackPlace To)> made, IReadOnlyCollection<StackPlace> gone)
        {
            List<(StackPlace From, StackPlace To, string Name)> moved = [];
            foreach ((DetailsSource from, StackPlace to) in made)
            {
                if (from.Stack is StackPlace src && histories.NameOf(src) is string name)
                    moved.Add((src, to, name));
            }
            foreach ((StackPlace src, _, _) in moved)
                histories.Set(src, null);
            foreach ((_, StackPlace dst, string name) in moved)
                histories.Set(dst, name);
        }
    }
}
